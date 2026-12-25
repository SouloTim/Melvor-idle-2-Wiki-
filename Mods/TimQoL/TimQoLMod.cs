using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;
using Godot;
using MelvorModLoader;

namespace TimQoL;

/// <summary>
/// Tim's QoL Suite — self-contained, no dependency on other mods.
///   F8  : status panel + god mode + speed + character stat tools + language switch.
///   God mode / speed / combat boost: per-character toggles stored in settings.json, applied through
///         the game's own modifier/tick systems on each character load (nothing written into saves).
///   Stat tools (skills / currency): use the game's own APIs on the loaded character.
/// </summary>
public class TimQoLMod : IMod
{
    // Four user-facing presets. Fast=64x, Turbo=200x (background default), Lightspeed=300x.
    // GameSpeed caps per-frame tick work with a CPU budget so 300x stays responsive.
    const double DefaultSpeed = 200;
    static readonly (double Value, string Zh, string En)[] SpeedPresets =
    {
        (1,             "正常", "Normal"),
        (64,            "快速", "Fast"),
        (200,           "极速", "Turbo"),
        (300,           "光速", "Lightspeed")
    };
    const long BigMoney = 2_100_000_000L;
    const double BigXp = 1e9;

    ModContext _ctx = null!;
    ModWindow _window = null!;
    CanvasLayer? _layer;
    Label? _title;
    Label? _foundInfo;
    Button? _godBtn;
    Button? _boostBtn;
    Button? _healthBtn;
    Button? _ranchBtn;
    Label? _ranchLabel;
    Label? _speedLabel;
    Button[] _speedBtns = Array.Empty<Button>();
    VBoxContainer? _statEditorBox;
    readonly Dictionary<string, LineEdit> _statInputs = new();
    // unified F8 shell
    Button? _backBtn;
    Button[] _tabBtns = Array.Empty<Button>();
    Control[] _pages = Array.Empty<Control>();
    int _currentTab;
    bool _itemBuilt, _idleBuilt;
    int _frame;
    int _ranchFrame;
    bool _didFoundInjectOnce;
    bool _autoOpenDebugOnce = true;
    bool _bound;
    bool _sessionFirstBind = true;
    string _settingsPath = "";

    // Per-character settings (God mode + game speed + combat boost).
    Dictionary<string, charSettings> _all = new();
    class charSettings
    {
        // Toggles default to ON for every character, and game speed defaults to Turbo (200x).
        // All are persistent (settings.json) and re-applied on every load.
        public bool God { get; set; } = true;
        public bool FullHealth { get; set; } = true;
        public double Speed { get; set; } = TimQoLMod.DefaultSpeed;
        public bool Boost { get; set; } = true;
        public bool RanchAuto { get; set; } = true;
        public Dictionary<string, double> Stats { get; set; } = new();
    }
    string _character = "";
    charSettings _cur = new();

    // ---- localization helpers ----
    static string L(string zh, string en) => L10n.T(zh, en);

    public void OnLoad(ModContext ctx)
    {
        _ctx = ctx;
        _settingsPath = Path.Combine(ctx.Directory, "settings.json");
        _all = LoadSettings();
        // Toggles are ON and speed is Turbo by default for every character (persistent across
        // sessions). Force existing saves' stored values so the default applies to old characters
        // too. Speed is set as soon as the character binds, i.e. in the background.
        foreach (var kv in _all)
        {
            kv.Value.God = true;
            kv.Value.FullHealth = true;
            kv.Value.Boost = true;
            kv.Value.RanchAuto = true;
            kv.Value.Speed = DefaultSpeed;
        }
        try { File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        _window = ctx.AddWindow("Tim QoL", Toggle, Key.F8);
        // Probe the Multitask bridge once at load time (logs link status; harmless if absent).
        _ = F8BridgeProxy.Available;
        ctx.Frame += OnFrame;
        ctx.Tree.PhysicsFrame += GameSpeed.OnPhysicsFrame;
        L10n.Changed += OnLanguageChanged;
        // Restore the game's normal pace if the process is closed while a speed is active.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        _ctx.Log(L("就绪。", "Ready.") + $" {_window.KeyLabel} " + L("打开面板。", "opens panel."));
        _ctx.Log("DebugMenu: " + DebugMenuLauncher.EnsureHotkey());
    }

    void OnLanguageChanged()
    {
        if (_layer != null)
        {
            bool visible = _layer.Visible;
            int tab = _currentTab;
            F8BridgeProxy.Close();
            _layer.QueueFree();
            _layer = null;
            _pages = Array.Empty<Control>();
            _tabBtns = Array.Empty<Button>();
            _itemBuilt = false;
            _idleBuilt = false;
            if (visible) { OpenPanel(); ShowTab(tab); }
        }
    }

    void OnProcessExit(object? sender, EventArgs e)
    {
        // Clear the runtime tick multiplier of the terminating process, but keep the persistent
        // preset at the always-on default so the next session starts at Turbo (200x) again.
        try
        {
            GameSpeed.Set(1);
            foreach (var kv in _all) kv.Value.Speed = DefaultSpeed;
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true }));
            _ctx.Log(L("退出：已清除运行时加速，速度档位保持默认极速（200x）。", "Exit: runtime speed cleared; preset kept at default Turbo (200x)."));
        }
        catch { }
    }

    void OnFrame()
    {
        try
        {
            if (Input.IsActionJustPressed(DebugMenuLauncher.ActionName))
                _ctx.Log("DebugMenu open -> " + DebugMenuLauncher.Open(_ctx.Tree));
        }
        catch { }

        Game? game = GameAccess.CurrentGame;
        if (game is { IsSaveLoaded: true })
        {
            // Detect a character being opened or switched.
            if (_character != game.CharacterName)
            {
                // Embedded item/idle content belongs to the previous character. Drop it and
                // return the panel to Overview so the next build uses the new game.
                if (_itemBuilt || _idleBuilt) { F8BridgeProxy.Close(); _itemBuilt = false; _idleBuilt = false; }
                if (_layer is { Visible: true }) ShowTab(0);
                // A previous character may have been closed at speed > 1: nothing to do here,
                // the exit reset already covers process shutdown; binding re-applies this one.
                _character = game.CharacterName;
                if (!_all.TryGetValue(_character, out _cur)) _all[_character] = _cur = new charSettings();
                // A fresh game session always starts Turbo (200x) in the background, even if a
                // prior session was force-killed or the character was left on another preset.
                if (_sessionFirstBind)
                {
                    _sessionFirstBind = false;
                    if (_cur.Speed != DefaultSpeed) { _cur.Speed = DefaultSpeed; SaveSettings(); }
                }
                GodMode.Bind(game);
                GodMode.Set(_cur.God);
                FullHealth.Bind(game);
                FullHealth.Set(_cur.FullHealth);
                StatBoost.Bind(game);
                StatBoost.Set(_cur.Boost);
                StatEditor.Bind(game);
                StatEditor.Apply(_cur.Stats);
                GameSpeed.Bind(game, _ctx.Tree);
                GameSpeed.Set(_cur.Speed);
                RanchAuto.Bind(game);
                _bound = true;
                _ctx.Log($"{L("角色", "Character")} '{_character}': " + L("无敌", "God") + $"={(_cur.God ? "ON" : "off")}, " + L("满血", "Full HP") + $"={(_cur.FullHealth ? "ON" : "off")}, " + L("战斗强化", "Boost") + $"={(_cur.Boost ? "ON" : "off")}, " + L("畜牧自动", "Ranch auto") + $"={(_cur.RanchAuto ? "ON" : "off")}, speed=x{_cur.Speed:0.#}");
                if (_autoOpenDebugOnce)
                {
                    _autoOpenDebugOnce = false;
                    _ctx.Log("DebugMenu auto-open -> " + DebugMenuLauncher.Open(_ctx.Tree));
                }
                // Official DebugMenu's Item dropdown is empty in the 0.11.9 release build,
                // so inject the missing items once via the same AddQuantity(..., Found) path.
                if (!_didFoundInjectOnce)
                {
                    _didFoundInjectOnce = true;
                    try { InjectMissingFound(); }
                    catch (Exception e) { _ctx.Log("FoundInject auto error: " + e.GetType().Name + ": " + e.Message); }
                }
            }

        }
        else if (_bound)
        {
            // Character closed: restore normal pace and clear runtime state so the next one binds fresh.
            GameSpeed.Set(1);
            FullHealth.Set(false);
            RanchAuto.Clear();
            if (_itemBuilt || _idleBuilt) { F8BridgeProxy.Close(); _itemBuilt = false; _idleBuilt = false; }
            if (_layer is { Visible: true }) ShowTab(0);
            _bound = false;
            _character = "";
        }

        // Ranching automation: every 30 frames (~0.5s at 60fps), pet all animals and
        // repair all enclosures. Both game methods guard internally (only needy/affordable
        // actions), so repeated calls are safe and never waste materials.
        if (_bound && _cur.FullHealth) FullHealth.Tick();
        if (_bound && _cur.RanchAuto && ++_ranchFrame % 30 == 0) RanchAuto.Run();

        if (_layer is { Visible: true } && ++_frame % 15 == 0) Refresh();
    }

    void Toggle()
    {
        if (_layer is { Visible: true }) { ClosePanel(); return; }
        OpenPanel();
    }

    void ClosePanel()
    {
        if (_layer != null) _layer.Visible = false;
        F8BridgeProxy.Hide();
    }

    /// <summary>0=Overview (home) 1=Items 2=Idle 3=Settings. Back from a sub-tab returns to Overview; Back on Overview closes the panel.</summary>
    void ShowTab(int index)
    {
        _currentTab = index;
        for (int i = 0; i < _pages.Length; i++)
            if (_pages[i] != null) _pages[i].Visible = (i == index);
        for (int i = 0; i < _tabBtns.Length; i++)
        {
            var b = _tabBtns[i];
            if (b == null || !Godot.GodotObject.IsInstanceValid(b)) continue;
            b.Modulate = i == index ? new Color(1f, 1f, 1f) : new Color(0.62f, 0.62f, 0.66f);
            b.Disabled = i == index;
        }
        if (_backBtn != null)
            _backBtn.Text = index == 0 ? L("关闭界面", "Close panel") : L("返回概览", "Back to Overview");

        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) return;

        // Hide embedded content of the tabs we are leaving.
        if (index != 1) F8BridgeProxy.Hide();
        if (index == 1 && _pages.Length > 1)
        {
            UpdateFoundInfo();
            if (!_itemBuilt)
            {
                var host = _pages[1].GetNodeOrNull("Host");
                if (host is Control hc) _itemBuilt = F8BridgeProxy.BuildItemTab(_ctx.Tree, game, hc);
                if (!_itemBuilt && host is Control hc2)
                    hc2.AddChild(new Label { Text = L("物品总览不可用：请先启用 Multitask 模组。", "Item Overview unavailable: enable the Multitask mod first.") });
            }
            else
            {
                F8BridgeProxy.ShowItem();
                F8BridgeProxy.RefreshItem();
            }
        }
        if (index == 2 && _pages.Length > 2)
        {
            if (!_idleBuilt)
            {
                var host = _pages[2].GetNodeOrNull("Host");
                if (host is Control hc) _idleBuilt = F8BridgeProxy.BuildIdleTab(_ctx.Tree, game, hc);
                if (!_idleBuilt && host is Control hc2)
                    hc2.AddChild(new Label { Text = L("挂机面板不可用：请先启用 Multitask 模组。", "Idle panel unavailable: enable the Multitask mod first.") });
            }
            else F8BridgeProxy.ShowIdle();
        }
    }

    void OnBack()
    {
        if (_currentTab == 0) ClosePanel();
        else ShowTab(0);
    }

    void OpenPanel()
    {
        if (GameAccess.CurrentGame is not { IsSaveLoaded: true })
        {
            _ctx.Log(L("请先打开一个角色。", "Open a character first."));
            return;
        }
        bool rebuilt = _layer == null;
        if (rebuilt) BuildPanel();
        Refresh();
        _layer!.Visible = true;
        // Restore the current tab's embedded content: ClosePanel() hid it via F8Bridge.Hide(),
        // and reopening must show it again (otherwise the Items tab looks empty).
        if (!rebuilt) ShowTab(_currentTab);
    }

    void BuildPanel()
    {
        var theme = CheatMenu.Style.Build();
        var scr = CheatMenu.Style.WindowSize(1040, 740);
        _layer = new CanvasLayer { Layer = 118, Name = "TimQoL", Visible = false };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.58f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) ClosePanel(); };
        _layer.AddChild(shade);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(center);

        var panel = new PanelContainer { Theme = theme, CustomMinimumSize = scr };
        var box = CheatMenu.Style.Box(CheatMenu.Style.Window, 10, CheatMenu.Style.Accent, 2, 20, 16);
        box.ShadowColor = new Color(0, 0, 0, 0.5f);
        box.ShadowSize = 18;
        panel.AddThemeStyleboxOverride("panel", box);
        center.AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 12);
        panel.AddChild(column);

        // ---- header: title + language + back/close (semantics follow the tab) ----
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 12);
        _title = new Label();
        _title.AddThemeFontSizeOverride("font_size", CheatMenu.Style.FontTitle);
        _title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(_title);
        var langBtn = new Button { Text = L("🌐 中文", "🌐 English"), TooltipText = L("切换所有模组界面的语言", "Switch the language of all mod interfaces"), CustomMinimumSize = new Vector2(0, 38) };
        langBtn.Pressed += () => L10n.Toggle();
        head.AddChild(langBtn);
        _backBtn = new Button { Text = L("关闭界面", "Close panel"), CustomMinimumSize = new Vector2(130, 38) };
        _backBtn.Pressed += OnBack;
        head.AddChild(_backBtn);
        column.AddChild(head);

        // ---- tab bar: Overview / Items / Idle / Settings ----
        string[] tabNames = { L("概览", "Overview"), L("物品", "Items"), L("挂机", "Idle"), L("设置", "Settings") };
        string[] tabTips =
        {
            L("角色状态、无敌/满血/强化/畜牧、游戏速度", "Character status, god/full HP/boost/ranch, game speed"),
            L("物品总览：三清单合一，状态/技能/来源筛选", "Item Overview: three lists merged, status/skill/source filters"),
            L("多开槽位与非战斗技能一键启停", "Multitask slots and one-click non-combat skills"),
            L("角色属性工具与属性编辑", "Character stat tools and editor")
        };
        _tabBtns = new Button[tabNames.Length];
        var tabBar = new HBoxContainer();
        tabBar.AddThemeConstantOverride("separation", 8);
        for (int i = 0; i < tabNames.Length; i++)
        {
            int idx = i;
            var tb = new Button { Text = tabNames[i], TooltipText = tabTips[i], CustomMinimumSize = new Vector2(120, 40) };
            tb.Pressed += () => ShowTab(idx);
            _tabBtns[i] = tb;
            tabBar.AddChild(tb);
        }
        column.AddChild(tabBar);
        column.AddChild(new HSeparator());

        // ---- page area: overview/settings scroll when the window is small; embedded tabs keep ExpandFill ----
        var pages = new VBoxContainer();
        pages.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        pages.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        pages.AddThemeConstantOverride("separation", 8);
        column.AddChild(pages);
        _pages = new Control[4];

        // ===== Page 0: Overview (home) =====
        var overviewScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        pages.AddChild(overviewScroll);
        _pages[0] = overviewScroll;
        var overview = new VBoxContainer();
        overview.AddThemeConstantOverride("separation", 12);
        overview.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        overviewScroll.AddChild(overview);

        // Toggles card (2x2)
        var toggleCard = new PanelContainer();
        toggleCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 12));
        var toggleBox = new VBoxContainer();
        toggleBox.AddThemeConstantOverride("separation", 10);
        toggleBox.AddChild(CheatMenu.Style.Label(L("角色开关（默认开启，进入角色自动生效）", "Character toggles (on by default, applied on character load)"), CheatMenu.Style.Accent, CheatMenu.Style.FontSubtitle));
        var toggleGrid = new GridContainer { Columns = 2 };
        toggleGrid.AddThemeConstantOverride("h_separation", 14);
        toggleGrid.AddThemeConstantOverride("v_separation", 10);

        void AddToggleCol(out Button btn, out Label? status, bool withStatus, string zh, string en, Action onClick, string noteZh, string noteEn)
        {
            var col = new VBoxContainer();
            col.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            col.AddThemeConstantOverride("separation", 4);
            btn = new Button { Text = L(zh, en), CustomMinimumSize = new Vector2(0, 40) };
            btn.Pressed += onClick;
            col.AddChild(btn);
            status = withStatus ? new Label() : null;
            if (status != null)
            {
                status.AddThemeFontSizeOverride("font_size", CheatMenu.Style.FontSmall);
                status.Modulate = CheatMenu.Style.Muted;
                col.AddChild(status);
            }
            var note = CheatMenu.Style.Label(L(noteZh, noteEn), CheatMenu.Style.Muted, CheatMenu.Style.FontSmall);
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            col.AddChild(note);
            toggleGrid.AddChild(col);
        }

        AddToggleCol(out _godBtn, out _, false, "无敌", "God mode", () =>
        {
            _cur.God = !_cur.God;
            GodMode.Set(_cur.God);
            SaveSettings();
            RefreshTweaks();
        }, "免疫全部战斗伤害，不影响资源与经验。", "Immune to all combat damage; resources and XP unaffected.");

        AddToggleCol(out _healthBtn, out _, false, "满血", "Full health", () =>
        {
            _cur.FullHealth = !_cur.FullHealth;
            FullHealth.Set(_cur.FullHealth);
            SaveSettings();
            RefreshTweaks();
        }, "按角色当前最大生命实时补满，无需吃食物。", "Keeps HP equal to the character's own Max HP, no food needed.");

        AddToggleCol(out _boostBtn, out _, false, "战斗强化", "Combat boost", () =>
        {
            _cur.Boost = !_cur.Boost;
            StatBoost.Set(_cur.Boost);
            SaveSettings();
            RefreshTweaks();
        }, "大幅强化伤害、命中、防御、暴击等战斗属性。", "Greatly boosts damage, accuracy, defence and crit.");

        AddToggleCol(out _ranchBtn, out _ranchLabel, true, "畜牧自动", "Ranch auto", () =>
        {
            _cur.RanchAuto = !_cur.RanchAuto;
            SaveSettings();
            RefreshTweaks();
        }, "每 0.5 秒自动抚摸动物、修理围栏。", "Auto-pets animals and repairs enclosures every 0.5s.");

        toggleBox.AddChild(toggleGrid);
        toggleCard.AddChild(toggleBox);
        overview.AddChild(toggleCard);

        // Speed card
        var speedCard = new PanelContainer();
        speedCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 12));
        var speedBox = new VBoxContainer();
        speedBox.AddThemeConstantOverride("separation", 8);
        speedBox.AddChild(CheatMenu.Style.Label(L("游戏速度", "Game speed"), CheatMenu.Style.Accent, CheatMenu.Style.FontSubtitle));
        var speedRow = new HBoxContainer();
        speedRow.AddThemeConstantOverride("separation", 8);
        _speedBtns = new Button[SpeedPresets.Length];
        int speedIndex = 0;
        foreach (var preset in SpeedPresets)
        {
            int idx = speedIndex++;
            double v = preset.Value;
            var b = new Button { Text = L(preset.Zh, preset.En), CustomMinimumSize = new Vector2(120, 40) };
            b.Pressed += () =>
            {
                _cur.Speed = v;
                GameSpeed.Set(v);
                SaveSettings();
                _ctx.Log("Game speed -> " + L(preset.Zh, preset.En) + " (" + v.ToString("0.#") + "x)");
                RefreshTweaks();
            };
            _speedBtns[idx] = b;
            speedRow.AddChild(b);
        }
        speedBox.AddChild(speedRow);
        _speedLabel = new Label();
        _speedLabel.AddThemeFontSizeOverride("font_size", CheatMenu.Style.FontSmall);
        speedBox.AddChild(_speedLabel);
        var speedNote = CheatMenu.Style.Label(
            L("后台默认极速（200 倍），进入角色即自动生效。正常=原速，快速=64 倍，极速=200 倍，光速=300 倍；自动限制单帧耗时以保证界面流畅，不写入存档。",
              "Turbo (200x) is the always-on background default. Normal = game pace, Fast = 64x, Turbo = 200x, Lightspeed = 300x; per-frame CPU is capped to keep the UI responsive. Nothing is written to the save."),
            CheatMenu.Style.Muted, CheatMenu.Style.FontSmall);
        speedNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        speedBox.AddChild(speedNote);
        speedCard.AddChild(speedBox);
        overview.AddChild(speedCard);

        // ===== Page 1: Items (embedded Item Overview from Multitask) =====
        var items = new VBoxContainer();
        items.Name = "ItemsPage";
        items.AddThemeConstantOverride("separation", 6);
        items.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        items.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        pages.AddChild(items);
        _pages[1] = items;
        // Precise DebugMenu-equivalent injection: only undiscovered items, via AddQuantity(..., Found).
        var foundCard = new PanelContainer();
        foundCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 8));
        var foundRow = new HBoxContainer();
        foundRow.AddThemeConstantOverride("separation", 10);
        _foundInfo = new Label();
        _foundInfo.AddThemeFontSizeOverride("font_size", CheatMenu.Style.FontSmall);
        _foundInfo.Modulate = CheatMenu.Style.Good;
        _foundInfo.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _foundInfo.VerticalAlignment = VerticalAlignment.Center;
        foundRow.AddChild(_foundInfo);
        var foundBtn = new Button
        {
            Text = L("补入未发现物品", "Add missing items"),
            TooltipText = L("按官方 DebugMenu 的入库路径，只补未点亮物品",
                            "Uses the official DebugMenu add-to-bank path for undiscovered items only"),
            CustomMinimumSize = new Vector2(0, 36)
        };
        foundBtn.Pressed += InjectMissingFound;
        foundRow.AddChild(foundBtn);
        foundCard.AddChild(foundRow);
        items.AddChild(foundCard);
        var itemHost = new VBoxContainer { Name = "Host", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        items.AddChild(itemHost);

        // ===== Page 2: Idle (embedded SlotWindow from Multitask) =====
        var idle = new VBoxContainer();
        idle.Name = "IdlePage";
        idle.AddThemeConstantOverride("separation", 6);
        idle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        idle.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        pages.AddChild(idle);
        _pages[2] = idle;
        var idleHost = new VBoxContainer { Name = "Host", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        idle.AddChild(idleHost);

        // ===== Page 3: Settings (stat tools + editor) =====
        var settingsScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        pages.AddChild(settingsScroll);
        _pages[3] = settingsScroll;
        var settings = new VBoxContainer();
        settings.Name = "SettingsPage";
        settings.AddThemeConstantOverride("separation", 10);
        settings.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        settingsScroll.AddChild(settings);

        var toolsCard = new PanelContainer();
        toolsCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 12));
        var toolsBox = new VBoxContainer();
        toolsBox.AddThemeConstantOverride("separation", 10);
        toolsBox.AddChild(CheatMenu.Style.Label(L("角色属性工具（作用于当前角色）", "Character stat tools (current character)"), CheatMenu.Style.Accent, CheatMenu.Style.FontSubtitle));
        var statRow = new HBoxContainer();
        statRow.AddThemeConstantOverride("separation", 8);
        var skillsBtn = new Button { Text = L("技能经验 / 等级拉满", "Max all skill XP / levels"), CustomMinimumSize = new Vector2(0, 38), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        skillsBtn.Pressed += MaxSkills;
        statRow.AddChild(skillsBtn);
        var moneyBtn = new Button { Text = L("货币拉满", "Max all currencies"), CustomMinimumSize = new Vector2(0, 38), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        moneyBtn.Pressed += MaxMoney;
        statRow.AddChild(moneyBtn);

        var debugBtn = new Button
        {
            Text = L("打开官方 DebugMenu (F9)", "Open official DebugMenu (F9)"),
            TooltipText = L("游戏内置调试菜单：单项添加物品等功能；请谨慎使用任务/等级/统计按钮",
                            "Built-in debug menu: specific-item add etc.; use quest/level/stat buttons with care"),
            CustomMinimumSize = new Vector2(0, 38),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        debugBtn.Pressed += () => _ctx.Log("DebugMenu open -> " + DebugMenuLauncher.Open(_ctx.Tree));
        statRow.AddChild(debugBtn);
        toolsBox.AddChild(statRow);
        toolsCard.AddChild(toolsBox);
        settings.AddChild(toolsCard);

        var statToggle = new Button { Text = L("▶ 角色属性修改（展开）", "▶ Edit combat stats (expand)"), CustomMinimumSize = new Vector2(0, 38) };
        settings.AddChild(statToggle);
        _statEditorBox = new VBoxContainer();
        _statEditorBox.AddThemeConstantOverride("separation", 8);
        _statEditorBox.Visible = false;
        settings.AddChild(_statEditorBox);
        statToggle.Pressed += () =>
        {
            _statEditorBox!.Visible = !_statEditorBox.Visible;
            statToggle.Text = _statEditorBox.Visible
                ? L("▼ 角色属性修改（收起）", "▼ Edit combat stats (collapse)")
                : L("▶ 角色属性修改（展开）", "▶ Edit combat stats (expand)");
        };

        _statInputs.Clear();
        var statGrid = new GridContainer { Columns = 4 };
        statGrid.AddThemeConstantOverride("h_separation", 10);
        statGrid.AddThemeConstantOverride("v_separation", 6);
        foreach (var (stat, zh, en, pct) in StatEditor.Catalog)
        {
            string label = L(zh, en) + (pct ? " (%)" : "");
            var statLabel = CheatMenu.Style.Label(label, CheatMenu.Style.Text, CheatMenu.Style.FontSmall);
            statLabel.CustomMinimumSize = new Vector2(160, 0);
            statGrid.AddChild(statLabel);
            var input = new LineEdit { PlaceholderText = "0", CustomMinimumSize = new Vector2(110, 36) };
            input.Text = _cur.Stats.TryGetValue(stat, out double cur) ? cur.ToString("0.####", CultureInfo.InvariantCulture) : "";
            _statInputs[stat] = input;
            statGrid.AddChild(input);
        }
        var statCard = new PanelContainer();
        statCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 12));
        statCard.AddChild(statGrid);
        _statEditorBox.AddChild(statCard);

        var statActionsCard = new PanelContainer();
        statActionsCard.AddThemeStyleboxOverride("panel", CheatMenu.Style.Box(CheatMenu.Style.Card, 6, null, 0, 14, 10));
        var statActionsBox = new VBoxContainer();
        statActionsBox.AddThemeConstantOverride("separation", 8);
        var statActions = new HBoxContainer();
        statActions.AddThemeConstantOverride("separation", 8);
        var applyStatsBtn = new Button { Text = L("应用数值", "Apply values"), CustomMinimumSize = new Vector2(0, 38) };
        applyStatsBtn.Pressed += ApplyStatsFromInputs;
        statActions.AddChild(applyStatsBtn);
        var maxStatsBtn = new Button { Text = L("一键拉满", "Max all"), CustomMinimumSize = new Vector2(0, 38) };
        maxStatsBtn.Pressed += MaxAllStats;
        statActions.AddChild(maxStatsBtn);
        var clearStatsBtn = new Button { Text = L("清除全部", "Clear all"), CustomMinimumSize = new Vector2(0, 38) };
        clearStatsBtn.Pressed += ClearAllStats;
        statActions.AddChild(clearStatsBtn);
        statActionsBox.AddChild(statActions);

        var statNote = CheatMenu.Style.Label(
            L("说明：数值存入 Mod 配置，每次进角色自动生效；百分比项填 50 表示 +50%。这些是实时派生属性，无法直接写进存档。",
              "Note: values are stored in mod config and re-applied on each character load; percent fields use 50 = +50%. Derived stats cannot be written into the save."),
            CheatMenu.Style.Muted, CheatMenu.Style.FontSmall);
        statNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statActionsBox.AddChild(statNote);
        statActionsCard.AddChild(statActionsBox);
        _statEditorBox.AddChild(statActionsCard);

        var hint = CheatMenu.Style.Label($"{_window.KeyLabel} / " + L("点击外部关闭", "click outside to close"), CheatMenu.Style.Muted, CheatMenu.Style.FontSmall);
        column.AddChild(hint);

        _ctx.Tree.Root.AddChild(_layer);
        ShowTab(0);
    }

    void Refresh()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { if (_layer != null) _layer.Visible = false; return; }

        string bankLine = "";
        if (game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) && entity is BankEntity bank)
            bankLine = $"   |   " + L("银行", "Bank") + $" {bank.Inventory.Stacks.Count(s => s.Quantity > 0)}/{bank.Inventory.MaxStacks}";
        _title!.Text = game.CharacterName + bankLine;
        RefreshTweaks();
    }

    void RefreshTweaks()
    {
        string on = L("开启", "ON"), off = L("关闭", "OFF");
        Color onColor = CheatMenu.Style.Good;
        Color offColor = CheatMenu.Style.Bad;
        if (_godBtn != null)
        {
            _godBtn.Text = L("无敌", "God mode") + ": " + (_cur.God ? on : off);
            _godBtn.Modulate = _cur.God ? onColor : offColor;
        }
        if (_healthBtn != null)
        {
            _healthBtn.Text = L("满血", "Full health") + ": " + (_cur.FullHealth ? on : off);
            _healthBtn.Modulate = _cur.FullHealth ? onColor : offColor;
        }
        if (_boostBtn != null)
        {
            _boostBtn.Text = L("战斗强化", "Combat boost") + ": " + (_cur.Boost ? on : off);
            _boostBtn.Modulate = _cur.Boost ? onColor : offColor;
        }
        if (_ranchBtn != null)
        {
            _ranchBtn.Text = L("畜牧自动", "Ranch auto") + ": " + (_cur.RanchAuto ? on : off);
            _ranchBtn.Modulate = _cur.RanchAuto ? onColor : offColor;
        }
        if (_ranchLabel != null)
        {
            _ranchLabel.Text = _cur.RanchAuto
                ? L("运行中：每 0.5 秒抚摸 / 修理；待抚摸动物 ", "Running: pet / repair every 0.5s; animals wanting pets ")
                  + RanchAuto.AnimalsWantingPets
                : L("已关闭", "Off");
        }
        // Highlight the active speed preset: current = green with a filled dot, others = dimmed.
        for (int i = 0; i < _speedBtns.Length && i < SpeedPresets.Length; i++)
        {
            var sb = _speedBtns[i];
            if (sb == null || !Godot.GodotObject.IsInstanceValid(sb)) continue;
            var sp = SpeedPresets[i];
            bool active = Math.Abs(sp.Value - _cur.Speed) < 0.01;
            sb.Text = (active ? "● " : "") + L(sp.Zh, sp.En);
            sb.Modulate = active ? onColor : new Color(0.62f, 0.62f, 0.66f);
            sb.TooltipText = active
                ? L("当前速度档位", "Current speed preset")
                : L("点击切换到此速度档位", "Click to switch to this speed preset");
        }
        if (_speedLabel != null)
        {
            var preset = SpeedPresets.FirstOrDefault(p => Math.Abs(p.Value - _cur.Speed) < 0.01);
            string label = preset != default ? L(preset.Zh, preset.En) : L("自定义", "Custom");
            _speedLabel.Text = L("当前速度：", "Current speed:") + "● " + label + $" (x{_cur.Speed:0.#})"
                + L("  ·  所有技能、战斗与计时器同步加速", "  ·  skills, combat and timers all sped up");
            _speedLabel.Modulate = onColor;
        }
    }

    // ---- precise DebugMenu-equivalent item injection ----

    void UpdateFoundInfo()
    {
        if (_foundInfo == null || !Godot.GodotObject.IsInstanceValid(_foundInfo)) return;
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true })
        {
            _foundInfo.Text = L("请先打开一个角色。", "Open a character first.");
            return;
        }
        int missing = FoundInjector.CountMissing(game);
        _foundInfo.Text = missing < 0
            ? L("无法读取完成度组件。", "Could not read item completion.")
            : L("未点亮物品：", "Undiscovered items:") + " " + missing
              + L("  ·  官方入库路径，不碰任务/等级/统计", "  ·  official add-to-bank path, no quests/levels/stats");
    }

    void InjectMissingFound()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        var rep = FoundInjector.Run(game);
        _ctx.Log(L("补入未发现物品：候选 ", "Undiscovered injection: candidates ") + rep.Candidates
                 + L("，点亮 ", ", found ") + rep.Added
                 + L("，失败 ", ", failed ") + rep.Failed);
        foreach (var id in rep.AddedIds) _ctx.Log("  + " + id);
        foreach (var err in rep.Errors) _ctx.Log("  ! " + err);
        UpdateFoundInfo();
        F8BridgeProxy.RefreshItem();
    }

    // ---- character stat tools ----

    void MaxSkills()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        int n = 0;
        try
        {
            foreach (var skill in game.LeveledEntities)
            {
                var exp = skill.Experience;
                exp.SetXp(BigXp);
                n++;
            }
            _ctx.Log(L($"技能经验已拉满：{n} 个技能。", $"Maxed skill XP: {n} skills."));
        }
        catch (Exception e) { _ctx.Log(L("技能经验修改失败：", "Skill XP failed: ") + e.Message); }
    }

    void MaxMoney()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        try
        {
            if (game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) && entity is BankEntity bank)
            {
                var wallet = bank.Wallet;
                wallet.AddAllCurrencies(BigMoney);
                wallet.AddGoldPieces(BigMoney);
                _ctx.Log(L($"货币已拉满：每种 +{BigMoney}。", $"Maxed currencies: +{BigMoney} each."));
            }
            else
            {
                _ctx.Log(L("货币修改失败：未找到银行实体。", "Currency failed: bank entity not found."));
            }
        }
        catch (Exception e) { _ctx.Log(L("货币修改失败：", "Currency failed: ") + e.Message); }
    }

    void ApplyStatsFromInputs()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        int n = 0;
        foreach (var (stat, _, _, _) in StatEditor.Catalog)
        {
            if (!_statInputs.TryGetValue(stat, out LineEdit? input)) continue;
            string text = input.Text.Trim();
            if (string.IsNullOrEmpty(text)) { _cur.Stats.Remove(stat); continue; }
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                _ctx.Log(L($"「{stat}」数值无效，已跳过。", $"Invalid value for {stat}, skipped."));
                continue;
            }
            _cur.Stats[stat] = v;
            n++;
        }
        StatEditor.Apply(_cur.Stats);
        SaveSettings();
        _ctx.Log(L($"角色属性已应用：{n} 项，已保存配置。", $"Stat edits applied: {n}, config saved."));
    }

    void MaxAllStats()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        foreach (var (stat, _, _, pct) in StatEditor.Catalog)
        {
            double v = StatEditor.IsLowerBetter(stat) ? -99
                : pct ? 10000
                : 2_100_000_000;
            _cur.Stats[stat] = v;
            if (_statInputs.TryGetValue(stat, out LineEdit? input))
                input.Text = v.ToString("0.####", CultureInfo.InvariantCulture);
        }
        StatEditor.Apply(_cur.Stats);
        SaveSettings();
        _ctx.Log(L("角色属性已全部拉满并保存，请重新打开属性面板查看。", "All stats maxed and saved; reopen the stats panel to see changes."));
    }

    void ClearAllStats()
    {
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        _cur.Stats.Clear();
        foreach (LineEdit? input in _statInputs.Values) input.Text = "";
        StatEditor.Apply(_cur.Stats);
        SaveSettings();
        _ctx.Log(L("角色属性修改已全部清除。", "All stat edits cleared."));
    }

    Dictionary<string, charSettings> LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, charSettings>>(File.ReadAllText(_settingsPath));
                if (raw != null) return raw;
            }
        }
        catch (Exception e) { _ctx.Log("Load settings error: " + e.Message); }
        return new Dictionary<string, charSettings>();
    }

    void SaveSettings()
    {
        try
        {
            _all[_character] = _cur;
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { _ctx.Log("Save settings error: " + e.Message); }
    }
}
