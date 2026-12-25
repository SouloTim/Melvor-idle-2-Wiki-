using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2;
using Godot;
using MelvorModLoader;
using TimQoL;

namespace Multitask;

/// <summary>The F5 window: how many extra slots are on (0 to 15), and a list of what is running together right now.</summary>
public sealed class SlotWindow
{
    readonly CanvasLayer _layer = new() { Layer = 118, Name = "Multitask", Visible = false };
    readonly Label _status = Style.Label("", Style.Muted);
    readonly List<Label> _lines = new();
    readonly List<Button> _drops = new();
    readonly List<Button> _locks = new();
    readonly List<HBoxContainer> _rows = new();
    readonly Label _summary = Style.Label("", Style.Text);
    Button _close = null!, _minus = null!, _plus = null!;
    Label _count = null!;
    GridContainer _grid = null!;
    CheckBox _wait = null!;
    Game? _game;
    readonly SceneTree _tree;
    readonly Control? _embed;
    bool _closed;
    RecipeChecklist? _recipe;
    CompletionChecklist? _completion;
    ItemOverview? _overview;
    ItemCatalog? _catalog;
    SourceMap? _source;

    /// <summary>Open the completion-driven item checklist (all 1794 items) from the F5 window.</summary>
    public void OpenCompletion()
    {
        if (_game == null) { NonCombat.Log(L10n.T("完成度补全：请先打开角色。", "Completion filler: open a character first.")); return; }
        var completion = NonCombat.GetCompletion(_game);
        if (completion == null) { NonCombat.Log(L10n.T("完成度补全：无法读取完成度组件。", "Completion filler: could not read the completion component.")); return; }
        if (_catalog == null || _source == null)
        {
            string modsDir = Path.GetDirectoryName(MultitaskMod.Instance?.CtxDirectory ?? "") ?? "";
            string timDir = Path.Combine(modsDir, "TimQoL");
            _catalog ??= ItemCatalog.Load(Path.Combine(timDir, "item_catalog.json"));
            _source ??= new SourceMap(Path.Combine(timDir, "source_map.json"));
        }
        _completion?.Close();
        _completion = new CompletionChecklist(_tree, _game, completion, _catalog ?? new ItemCatalog(), _source ?? new SourceMap(""), () => Show(_game));
        _completion.Show();
    }

    /// <summary>Drive the completion-checklist auto-chain from the mod's frame tick.</summary>
    public void TickCompletion() => _completion?.Tick();

    /// <summary>Close the completion checklist when the character is closed.</summary>
    public void CloseCompletion()
    {
        _completion?.Close();
        _completion = null;
    }

    /// <summary>Open the single unified Item Overview (three lists merged, data-layer driven).</summary>
    public void OpenOverview()
    {
        if (_game == null) { NonCombat.Log(L10n.T("物品总览：请先打开角色。", "Item Overview: open a character first.")); return; }
        var completion = NonCombat.GetCompletion(_game);
        if (completion == null) { NonCombat.Log(L10n.T("物品总览：无法读取完成度组件。", "Item Overview: could not read the completion component.")); return; }
        if (_catalog == null || _source == null)
        {
            string modsDir = Path.GetDirectoryName(MultitaskMod.Instance?.CtxDirectory ?? "") ?? "";
            string timDir = Path.Combine(modsDir, "TimQoL");
            _catalog ??= ItemCatalog.Load(Path.Combine(timDir, "item_catalog.json"));
            _source ??= new SourceMap(Path.Combine(timDir, "source_map.json"));
        }
        var repo = new ItemViewRepository(_game, completion, _catalog ?? new ItemCatalog(), _source ?? new SourceMap(""));
        repo.Build();
        _overview?.Close();
        _overview = new ItemOverview(_tree, _game, repo, _catalog ?? new ItemCatalog(), () => Show(_game));
        _overview.Show();
    }

    /// <summary>Drive the unified overview auto-chain from the mod's frame tick.</summary>
    public void TickOverview() => _overview?.Tick();

    /// <summary>Close the unified overview on language change / character close.</summary>
    public void CloseOverview()
    {
        _overview?.Close();
        _overview = null;
    }

    /// <summary>Rebuild the unified overview's popups after a language switch.</summary>
    public void RebuildOverviewLanguage() => _overview?.RebuildOnLanguageChange();

    /// <summary>Open a skill's recipe checklist from the F5 window.</summary>
    public void OpenRecipe(string shortId)
    {
        if (_game == null) { NonCombat.Log(L10n.T("配方清单：请先打开角色。", "Recipe checklist: open a character first.")); return; }
        var found = NonCombat.FindAction(_game, shortId);
        if (found == null) { NonCombat.Log(shortId + ": " + L10n.T("技能不存在", "skill not found")); return; }
        var completion = NonCombat.GetCompletion(_game);
        if (completion == null) { NonCombat.Log(L10n.T("配方清单：无法读取完成度组件。", "Recipe checklist: could not read the completion component.")); return; }

        string zh = NonCombat.Skills.FirstOrDefault(s => s.Id == shortId).Zh ?? shortId;
        string en = NonCombat.Skills.FirstOrDefault(s => s.Id == shortId).En ?? shortId;
        string name = L10n.T(zh, en);
        _recipe?.Close();
        _recipe = new RecipeChecklist(_tree, _game, shortId, name, found.Value.Action, completion, () => Show(_game));
        _recipe.Show();
    }

    /// <summary>Drive the recipe-checklist auto-chain from the mod's frame tick.</summary>
    public void TickRecipe() => _recipe?.Tick();

    /// <summary>Close the recipe checklist when the character is closed.</summary>
    public void CloseRecipe()
    {
        _recipe?.Close();
        _recipe = null;
    }

    static string CloseText => L10n.T("关闭", "Close");
    public string CloseLabel => _close.Text;

    public bool Visible => _embed != null
        ? Godot.GodotObject.IsInstanceValid(Panel) && Panel.Visible
        : _layer.Visible;
    public Control Panel { get; }

    public SlotWindow(SceneTree tree, Control? embed = null)
    {
        _tree = tree;
        _embed = embed;
        PanelContainer panel;
        if (embed != null)
        {
            // Embedded into the unified F8 panel: mount the panel directly into the host.
            panel = new PanelContainer { Theme = Style.Build(), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            StyleBoxFlat frameE = Style.Box(Style.Window, 8, Style.AccentDim, 1);
            panel.AddThemeStyleboxOverride("panel", frameE);
            embed.AddChild(panel);
        }
        else
        {
            var shade = new ColorRect { Color = new Color(0, 0, 0, 0.25f), MouseFilter = Control.MouseFilterEnum.Ignore };
            shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _layer.AddChild(shade);
            var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _layer.AddChild(center);
            panel = new PanelContainer { CustomMinimumSize = new Vector2(Style.WindowSize(900, 620).X, 0), Theme = Style.Build() };
            StyleBoxFlat frame = Style.Box(Style.Window, 8, Style.AccentDim, 1);
            frame.ShadowColor = new Color(0, 0, 0, 0.55f);
            frame.ShadowSize = 14;
            panel.AddThemeStyleboxOverride("panel", frame);
            center.AddChild(panel);
        }
        Panel = panel;

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 0);
        panel.AddChild(root);

        // ---- header
        StyleBoxFlat headBox = Style.Box(Style.Sidebar, 0, null, 0, 18, 12);
        headBox.CornerRadiusTopLeft = headBox.CornerRadiusTopRight = 7;
        headBox.BorderColor = Style.Line;
        headBox.BorderWidthBottom = 1;
        var head = new PanelContainer();
        head.AddThemeStyleboxOverride("panel", headBox);
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        header.AddChild(Style.Label(L10n.T("多开", "MULTITASK"), Style.Accent, Style.FontTitle));
        Label hint = Style.Label(L10n.T("开始新动作时，你正在进行的动作会继续运行。", "Start something new and what you were doing keeps running."), Style.Muted);
        hint.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.SizeFlagsVertical = Control.SizeFlags.Fill;
        hint.ClipText = true;
        header.AddChild(hint);
        _close = new Button { Text = CloseText };
        _close.Pressed += Hide;
        _close.Visible = embed == null;
        header.AddChild(_close);
        head.AddChild(header);
        root.AddChild(head);

        // ---- body
        var margin = new MarginContainer();
        foreach (string m in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            margin.AddThemeConstantOverride(m, 16);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 10);
        margin.AddChild(body);
        root.AddChild(margin);

        // -- the switches
        var switchCard = new PanelContainer();
        switchCard.AddThemeStyleboxOverride("panel", Style.Box(Style.Card, 5, null, 0, 12, 10));
        var switchRow = new HBoxContainer();
        switchRow.AddThemeConstantOverride("separation", 8);
        Label slotsLabel = Style.Label(L10n.T("额外槽位", "Extra slots"), Style.Text);
        slotsLabel.VerticalAlignment = VerticalAlignment.Center;
        switchRow.AddChild(slotsLabel);
        _minus = new Button { Text = "-", CustomMinimumSize = new Vector2(36, 0), TooltipText = L10n.T("减少一个槽位：停止最早保留的动作。", "One slot less: the oldest of your kept actions is stopped.") };
        _minus.Pressed += () => Slots.SetExtra(Slots.Extra - 1);
        switchRow.AddChild(_minus);
        _count = Style.Label("0", Style.Accent, 18);
        _count.CustomMinimumSize = new Vector2(34, 0);
        _count.HorizontalAlignment = HorizontalAlignment.Center;
        _count.VerticalAlignment = VerticalAlignment.Center;
        switchRow.AddChild(_count);
        _plus = new Button { Text = "+", CustomMinimumSize = new Vector2(36, 0), TooltipText = L10n.T("增加一个槽位：让更多最近的动作继续运行。", "One slot more: one more of your recent actions keeps running.") };
        _plus.Pressed += () => Slots.SetExtra(Slots.Extra + 1);
        switchRow.AddChild(_plus);
        switchRow.AddChild(new Control { CustomMinimumSize = new Vector2(6, 0) });
        foreach ((string text, int extra, string tip) in new[]
                 {
                     (L10n.T("关闭", "Off"), 0, L10n.T("无额外槽位：同时进行一个动作，原版游戏。", "No extra slot: one action at a time, the plain game.")),
                     ("2", 2, L10n.T("两个额外槽位：最近三个动作同时运行。", "Two extra slots: your last three actions run together.")),
                     (L10n.T($"全部（{Slots.Count}）", $"All ({Slots.Count})"), Slots.Count, L10n.T("全部槽位：你开始的每个动作都同时保持运行。", "Every slot: every action you start keeps running, all of them at once.")),
                 })
        {
            var preset = new Button { Text = text, TooltipText = tip };
            preset.Pressed += () => Slots.SetExtra(extra);
            switchRow.AddChild(preset);
        }
        _summary.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _summary.HorizontalAlignment = HorizontalAlignment.Right;
        switchRow.AddChild(_summary);
        switchCard.AddChild(switchRow);
        body.AddChild(switchCard);

        // -- what runs together now
        var listCard = new PanelContainer();
        listCard.AddThemeStyleboxOverride("panel", Style.Box(Style.Card, 5, null, 0, 12, 10));
        var list = new VBoxContainer();
        list.AddThemeConstantOverride("separation", 6);
        list.AddChild(Style.Label(L10n.T("当前同时运行（最近的在前）：", "Running together right now (your latest first):"), Style.Muted, Style.FontSmall));
        // Always two columns, matching the unified F8 card layout.
        _grid = new GridContainer { Columns = 2 };
        _grid.AddThemeConstantOverride("h_separation", 12);
        _grid.AddThemeConstantOverride("v_separation", 6);
        for (int i = 0; i < Slots.Count + 1; i++)
        {
            var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 6);
            Label line = Style.Label("", Style.Text);
            line.ClipText = true;
            line.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            line.VerticalAlignment = VerticalAlignment.Center;
            int index = i;
            var drop = new Button { Text = "x", CustomMinimumSize = new Vector2(30, 0), TooltipText = L10n.T("从列表移除该动作：停止且不再重新开始。", "Take this action off the list. It stops and is not started again.") };
            drop.Pressed += () => Slots.Drop(index);
            var lockButton = new Button
            {
                Text = L10n.T("锁定", "Lock"), CustomMinimumSize = new Vector2(66, 0), ToggleMode = true,
                TooltipText = L10n.T("锁定后：开始新动作不会把该动作挤出槽位，始终留一个空槽用于切换。\n" +
                              "它自己的停止按钮和 x 仍可停止它。动作队列只在未锁定的槽位运行步骤。", "Locked: starting something new never pushes this action out of its slot. One slot always stays free for switching.\n" +
                              "Its own Stop button and the x still stop it. The Action Queue runs its steps only in the slots that are not locked."),
            };
            lockButton.Toggled += on => { if (!Slots.SetLocked(index, on)) lockButton.SetPressedNoSignal(false); };
            row.AddChild(line);
            row.AddChild(lockButton);
            row.AddChild(drop);
            _lines.Add(line);
            _drops.Add(drop);
            _locks.Add(lockButton);
            _rows.Add(row);
            _grid.AddChild(row);
        }
        list.AddChild(_grid);
        _wait = new CheckBox
        {
            Text = L10n.T("材料耗尽时仍保留动作（材料恢复后自动继续）", "Keep an action on the list when its materials run out (it goes on when there are some again)"),
            TooltipText = L10n.T("关闭时：材料耗尽的动作（如没有鱼了还继续烹饪）会离开列表，相当于按下停止。", "Off: an action that runs out of materials (cooking with no fish left...) leaves the list, as if you pressed Stop.")
        };
        _wait.Toggled += on => Slots.SetWaitForMaterials(on);
        list.AddChild(_wait);
        listCard.AddChild(list);
        body.AddChild(listCard);

        Label note = Style.Label(
            L10n.T(
            "这里无需选择。照常游玩：当你开始新动作时，之前的动作会在旁边继续运行。\n" +
            $"每个额外槽位让更多最近的动作保持运行：1 个槽位=最近两个，2 个=最近三个，{Slots.Count} 个=全部。当槽位已满时，材料耗尽的动作会先让位。\n" +
            "要移除某个动作，点这里它旁边的 x，或游戏内它自己的停止按钮。一个技能一次只能做一件事：选择别的矿石或配方只会切换过去。\n" +
            "锁定动作可把它固定在槽位里：新动作只在未锁定的槽位间交换，这样你可以快速切换而不会误停它（始终留一个空槽）。\n" +
            "材料耗尽时动作会等待，材料恢复后继续（除非取消勾选上面的选项）。角色死亡时战斗会被移除。",
            "Nothing to pick here. Play as usual: when you start a new action, the one before it keeps going next to it.\n" +
            $"Each extra slot keeps one more of your recent actions running: 1 slot = your last two, 2 = your last three, {Slots.Count} = all of them. When there is no room, an action whose materials ran out makes room first.\n" +
            "To drop an action, press the x next to it here, or its own Stop button in the game. A skill can only do one thing: choose another rock or recipe and it just switches.\n" +
            "Lock an action to keep it in its slot: new actions then swap only among the slots that are not locked, so you can switch quickly without stopping it by mistake (one slot always stays free).\n" +
            "An action waits when its materials run out and goes on when there are some again (unless you untick the box above). A fight is dropped if your character dies.") +
            // Players looked for "lanes" here; they live in the Action Queue window, when that mod is installed.
            (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ActionQueue")
                ? "\n" + L10n.T("想按固定顺序执行步骤（先砍后烧；先钓后煮）？打开动作队列（F6 或模组按钮），给步骤设置队列 1、队列 2…：每条队列各自按顺序并行运行。",
                    "Want steps in a set order (cut, then burn; fish, then cook)? Open Action Queue (F6, or the Mods button) and give steps Lane 1, Lane 2...: every lane runs its own steps in order, side by side.")
                : ""),
            Style.Muted, Style.FontSmall);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        note.Visible = false;
        var noteToggle = new Button { Text = L10n.T("▸ 使用说明", "▸ How it works") };
        noteToggle.Pressed += () =>
        {
            note.Visible = !note.Visible;
            noteToggle.Text = note.Visible ? L10n.T("▼ 使用说明（收起）", "▼ How it works (hide)") : L10n.T("▸ 使用说明", "▸ How it works");
        };
        body.AddChild(noteToggle);
        body.AddChild(note);

        // ---- non-combat one-click launcher ----
        var ncCard = new PanelContainer();
        ncCard.AddThemeStyleboxOverride("panel", Style.Box(Style.Card, 5, null, 0, 14, 12));
        var ncBox = new VBoxContainer();
        ncBox.AddThemeConstantOverride("separation", 8);
        ncBox.AddChild(Style.Label(L10n.T("非战斗功能：一键启停", "Non-combat: start / stop all"), Style.Accent, Style.FontSubtitle));

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 10);
        var startAll = new Button
        {
            Text = L10n.T($"一键全部启动（{NonCombat.Skills.Length} 项技能）", $"Start all ({NonCombat.Skills.Length} skills)"),
            TooltipText = L10n.T($"开够槽位并同时启动全部 {NonCombat.Skills.Length} 个非战斗技能；自动跳过不可启动的目标并尝试可用配方。", $"Opens enough slots and starts all {NonCombat.Skills.Length} non-combat skills; skips unavailable targets and tries usable recipes."),
            CustomMinimumSize = new Vector2(0, 40),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        startAll.Pressed += () =>
        {
            if (_game == null) { NonCombat.Log(L10n.T("非战斗功能：请先打开角色。", "Non-combat: open a character first.")); return; }
            NonCombat.StartAll(_game);
        };
        actionRow.AddChild(startAll);

        var stopAll = new Button
        {
            Text = L10n.T($"一键全部停止（{NonCombat.Skills.Length} 项技能）", $"Stop all ({NonCombat.Skills.Length} skills)"),
            TooltipText = L10n.T("停止并从多开列表移除全部非战斗技能，避免自动恢复。", "Stops and removes all non-combat skills from the multitask list so they do not restart."),
            CustomMinimumSize = new Vector2(0, 40),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        stopAll.Pressed += () =>
        {
            if (_game == null) { NonCombat.Log(L10n.T("非战斗功能：请先打开角色。", "Non-combat: open a character first.")); return; }
            NonCombat.StopAll(_game);
        };
        actionRow.AddChild(stopAll);
        ncBox.AddChild(actionRow);

        var chips = new GridContainer { Columns = 5 };
        chips.AddThemeConstantOverride("h_separation", 6);
        chips.AddThemeConstantOverride("v_separation", 6);
        foreach (var sk in NonCombat.Skills)
        {
            var chip = new PanelContainer();
            chip.AddThemeStyleboxOverride("panel", Style.Box(Style.Field, 4, Style.Line, 1, 6, 3));
            var c = Style.Label(L10n.T(sk.Zh, sk.En), Style.Muted, Style.FontGrid);
            c.HorizontalAlignment = HorizontalAlignment.Center;
            c.ClipText = true;
            chip.AddChild(c);
            chips.AddChild(chip);
        }
        ncBox.AddChild(chips);
        ncCard.AddChild(ncBox);
        body.AddChild(ncCard);

        // ---- footer
        StyleBoxFlat footBox = Style.Box(Style.Sidebar, 0, null, 0, 18, 8);
        footBox.CornerRadiusBottomLeft = footBox.CornerRadiusBottomRight = 7;
        footBox.BorderColor = Style.Line;
        footBox.BorderWidthTop = 1;
        var foot = new PanelContainer();
        foot.AddThemeStyleboxOverride("panel", footBox);
        _status.ClipText = true;
        _status.CustomMinimumSize = new Vector2(0, 26);
        foot.AddChild(_status);
        root.AddChild(foot);

        Slots.Changed += Repaint;
        if (embed == null) tree.Root.AddChild(_layer);
    }

    public void Show(Game game)
    {
        _game = game;
        _close.Text = CloseText;
        Repaint();
        if (_embed != null) Panel.Visible = true;
        else _layer.Visible = true;
    }

    public void Hide()
    {
        if (_embed != null) Panel.Visible = false;
        else _layer.Visible = false;
    }

    /// <summary>Dispose the embedded window and unsubscribe from Slots.Changed.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Slots.Changed -= Repaint;
        if (_embed != null)
        {
            if (Godot.GodotObject.IsInstanceValid(Panel)) Panel.QueueFree();
        }
        else if (Godot.GodotObject.IsInstanceValid(_layer)) _layer.QueueFree();
    }

    /// <summary>For tests: press a slot's switch the way a click does, and read what the window shows.</summary>
    /// Slot N "on" means N or more extra slots (see <see cref="Slots.SetOn"/>).
    public void PressSwitch(int slot) => Slots.SetOn(slot, !Slots.IsOn(slot));
    public string SwitchText(int slot) => Slots.IsOn(slot) ? "ON" : "OFF";
    public void PressPlus() => _plus.EmitSignal(BaseButton.SignalName.Pressed);
    public void PressMinus() => _minus.EmitSignal(BaseButton.SignalName.Pressed);
    public string CountText => _count.Text;
    public int Columns => _grid.Columns;
    public string LineText(int index) => _lines[index].Text;
    public bool LineShown(int index) => _rows[index].Visible;
    public bool DropShown(int index) => _rows[index].Visible && _drops[index].Visible;
    public void PressDrop(int index) => _drops[index].EmitSignal(BaseButton.SignalName.Pressed);
    /// <summary>For tests: click a row's Lock the way a click does (it toggles).</summary>
    public void PressLock(int index) => _locks[index].ButtonPressed = !_locks[index].ButtonPressed;
    public bool LockShown(int index) => _rows[index].Visible && _locks[index].Visible;
    public string LockText(int index) => _locks[index].Text;
    public void SetWait(bool on) => _wait.ButtonPressed = on;
    public bool WaitTicked => _wait.ButtonPressed;
    public string StatusText => _status.Text;

    void Repaint()
    {
        _count.Text = Slots.Extra.ToString();
        _minus.Disabled = Slots.Extra == 0;
        _plus.Disabled = Slots.Extra == Slots.Count;

        int room = Slots.Capacity;
        _grid.Columns = 2;
        _summary.Text = room == 1 ? L10n.T("一次一个动作（原版游戏）。", "One action at a time (the plain game).") : L10n.T($"最多同时 {room} 个动作。", $"Up to {room} actions at the same time.");
        _summary.AddThemeColorOverride("font_color", room == 1 ? Style.Muted : Style.Good);

        _wait.SetPressedNoSignal(Slots.WaitForMaterials);
        IReadOnlyList<Kept> recent = Slots.Recent;
        for (int i = 0; i < _lines.Count; i++)
        {
            Label line = _lines[i];
            _rows[i].Visible = i < room;
            _drops[i].Visible = i < recent.Count;
            _locks[i].Visible = i < recent.Count && Slots.Extra > 0 && !recent[i].ByQueue;
            if (i < recent.Count)
            {
                _locks[i].SetPressedNoSignal(recent[i].Locked);
                _locks[i].Text = recent[i].Locked ? L10n.T("已锁定", "Locked") : L10n.T("锁定", "Lock");
            }
            if (i >= recent.Count)
            {
                line.Text = i == 0 ? L10n.T("1.  （暂无：在游戏中开始一个动作）", "1.  (nothing yet: start an action in the game)")
                          : _grid.Columns > 1 ? $"{i + 1}.  " + L10n.T("（空闲）", "(free)")
                          : $"{i + 1}.  " + L10n.T("（空闲：你下一个动作之前的动作会到这里）", "(free: the action before your next one will go here)");
                line.AddThemeColorOverride("font_color", Style.Muted);
                continue;
            }
            Kept kept = recent[i];
            string state = DisplayState(kept.State);
            line.Text = $"{(kept.State == "running" ? "● " : "")}{i + 1}.  {(kept.Locked ? L10n.T("[已锁定]", "[locked]") + "  " : "")}{kept.Title}   -   {state}";
            line.AddThemeColorOverride("font_color", kept.State == "running" ? Style.Good : kept.State.StartsWith("waiting") ? Style.Accent : Style.Text);
        }

        int running = recent.Count(k => k.State == "running");
        _status.Text = Slots.Note != "" ? DisplayState(Slots.Note)
            : room == 1 ? L10n.T("无额外槽位：一次一个动作。", "No extra slot: one action at a time.")
            : running <= 1 ? L10n.T("在游戏中开始另一个动作：你当前正在做的动作会继续运行。", "Start another action in the game: the one you are doing now will keep running.")
            : L10n.T($"{running} 个动作正在同时运行。", $"{running} actions are running together.") + (Slots.LockedCount > 0 ? " " + L10n.T($"{Slots.LockedCount} 个已锁定。", $"{Slots.LockedCount} locked.") : "");
    }

    /// <summary>
    /// Translate the runtime status/notice strings produced by Slots.cs. Those strings are kept in
    /// English internally (the colour logic compares them), so translation happens only at display.
    /// The action title ({0}) is inserted after translation to keep the game's own localized name.
    /// </summary>
    static string DisplayState(string s)
    {
        if (L10n.Chinese == false || string.IsNullOrEmpty(s)) return s;
        // Split the leading action title (before " was " / " is ") from the message tail.
        int cut = s.IndexOf(" was ", StringComparison.Ordinal);
        if (cut < 0) cut = s.IndexOf(" is ", StringComparison.Ordinal);
        string title = cut >= 0 ? s.Substring(0, cut) : "";
        string tail = cut >= 0 ? s.Substring(cut) : s;
        string zh = tail switch
        {
            " was dropped: its materials ran out." => " 已移除：材料耗尽。",
            " was taken off the list." => " 已从列表移除。",
            " is no longer locked: there are fewer slots now." => " 已解锁：槽位变少了。",
            " is locked: new actions will not push it out." => " 已锁定：新动作不会挤出它。",
            " is unlocked." => " 已解锁。",
            " is an Action Queue step: the queue decides when it runs." => " 是动作队列的步骤：由队列决定何时运行。",
            _ => ""
        };
        if (zh != "") return title + zh;
        // Generic states without a leading title.
        return s switch
        {
            "starting..." => "启动中…",
            "running" => "运行中",
            "waiting: this skill is doing something else" => "等待中：该技能正在做别的事",
            "waiting: the materials have run out" => "等待中：材料已耗尽",
            "waiting: collecting materials" => "等待中：收集材料",
            "Switch on an extra slot first: a lock keeps an action running next to your next one." => "请先开启一个额外槽位：锁定可让动作在下一个动作旁边继续运行。",
            _ => s.StartsWith("waiting: collecting materials (", StringComparison.Ordinal) ? "等待中：收集材料" + s.Substring(s.LastIndexOf('('))
               : s.StartsWith("waiting: ", StringComparison.Ordinal) ? "等待中：" + s.Substring(9)
               : s
        };
    }
}
