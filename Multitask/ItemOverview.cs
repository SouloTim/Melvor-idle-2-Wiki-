using System;
using System.Collections.Generic;
using System.Linq;
using ActionQueue;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Data.Items;
using Godot;
using MelvorModLoader;
using TimQoL;

namespace Multitask;

/// <summary>
/// The single "Item Overview" window: the three old lists (ItemListView / RecipeChecklist /
/// CompletionChecklist) merged into one. Data comes solely from ItemViewRepository; the UI
/// never reads the completion component or the maps directly.
///
/// Features: progress bar, three filter dimensions (status / skill / source) plus live
/// name/source search, a two-column list (icon + name + found/not-found + source summary),
/// a '?' popover for the colour legend, a detail panel with obtain hints + one-click actions,
/// and the validated auto-chain that farms deterministic first, then combat/thief/hunt until
/// found, then marks shop/upgrade.
/// </summary>
public sealed class ItemOverview
{
    const int Columns = 2;

    readonly SceneTree _tree;
    readonly Game _game;
    readonly ItemViewRepository _repo;
    readonly ItemCatalog _catalog;
    readonly Action _onBack;

    CanvasLayer? _layer;
    PanelContainer? _panel;
    Control? _embed;
    GridContainer? _grid;
    Label? _stats;
    ProgressBar? _bar;
    Button[] _statusBtns = Array.Empty<Button>();
    Button? _skillBtn, _sourceBtn;
    Button? _helpBtn;
    LineEdit? _search;
    Control? _legend;
    string _skill = "";    // "" = all
    string _source = "";   // "" = all
    ItemViewRepository.StatusFilter _status = ItemViewRepository.StatusFilter.Obtainable;

    // UI cells mirror the data views in _repo.Items; one Button per visible view.
    sealed class CellUI
    {
        public ItemView View = null!;
        public Button Button = null!;
        public TextureRect? Icon;
        public Label? NameLabel;
        public Label? StatusLabel;
    }
    readonly List<CellUI> _cells = new();

    // auto-chain state
    readonly Queue<ItemView> _queue = new();
    ItemView? _current;
    ItemView.Plan? _currentPlan;
    ActionComponent? _currentAction;
    bool _auto;

    public bool Visible => _embed != null
        ? _panel != null && Godot.GodotObject.IsInstanceValid(_panel) && _panel.Visible
        : _layer != null && Godot.GodotObject.IsInstanceValid(_layer) && _layer.Visible;

    public ItemOverview(SceneTree tree, Game game, ItemViewRepository repo, ItemCatalog catalog, Action onBack, Control? embed = null)
    {
        _tree = tree;
        _game = game;
        _repo = repo;
        _catalog = catalog;
        _onBack = onBack;
        _embed = embed;
    }

    static string L(string zh, string en) => L10n.T(zh, en);

    public void Show()
    {
        if (!_repo.Built) _repo.Build();
        if (_embed != null)
        {
            if (_panel == null || !Godot.GodotObject.IsInstanceValid(_panel)) Build();
        }
        else if (_layer == null || !Godot.GodotObject.IsInstanceValid(_layer)) Build();
        Refresh();
        if (_embed != null) { if (_panel != null && Godot.GodotObject.IsInstanceValid(_panel)) _panel.Visible = true; }
        else if (_layer != null && Godot.GodotObject.IsInstanceValid(_layer)) _layer.Visible = true;
    }

    /// <summary>Re-read the game's completion state and repaint. Called every time the Items tab is entered so the panel never shows a stale snapshot.</summary>
    public void RefreshData()
    {
        _repo.RefreshFound();
        Refresh();
    }

    public void Hide()
    {
        StopAuto();
        if (_embed != null) { if (_panel != null && Godot.GodotObject.IsInstanceValid(_panel)) _panel.Visible = false; }
        else if (_layer != null && Godot.GodotObject.IsInstanceValid(_layer)) _layer.Visible = false;
    }

    public void Close()
    {
        StopAuto();
        if (_embed != null)
        {
            if (_panel != null && Godot.GodotObject.IsInstanceValid(_panel)) _panel.QueueFree();
            _panel = null;
        }
        else
        {
            if (_layer != null && Godot.GodotObject.IsInstanceValid(_layer)) _layer.QueueFree();
            _layer = null;
        }
        ClearUI();
    }

    /// <summary>Rebuild popups after a language switch while keeping the window open.</summary>
    public void RebuildOnLanguageChange()
    {
        if (_embed != null)
        {
            bool embedVisible = Visible;
            if (_panel != null && Godot.GodotObject.IsInstanceValid(_panel)) _panel.QueueFree();
            _panel = null;
            ClearUI();
            if (embedVisible) Show();
            return;
        }
        if (_layer == null || !Godot.GodotObject.IsInstanceValid(_layer)) return;
        bool visible = _layer.Visible;
        _layer.QueueFree();
        _layer = null;
        ClearUI();
        if (visible) Show();
    }

    void ClearUI()
    {
        foreach (var c in _cells) { c.Button = null!; c.Icon = null; c.NameLabel = null; }
        _cells.Clear();
        _statusBtns = Array.Empty<Button>();
        _skillBtn = null; _sourceBtn = null; _helpBtn = null; _legend = null;
        _grid = null; _stats = null; _bar = null;
    }

    void Build()
    {
        PanelContainer panel;
        if (_embed != null)
        {
            // Embedded into the unified F8 panel: no CanvasLayer / shade / centering.
            panel = new PanelContainer { Theme = Style.Build(), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            StyleBoxFlat frameE = Style.Box(Style.Window, 8, Style.AccentDim, 1);
            panel.AddThemeStyleboxOverride("panel", frameE);
            _embed.AddChild(panel);
            _panel = panel;
        }
        else
        {
            _layer = new CanvasLayer { Layer = 121, Name = "ItemOverview", Visible = false };
            var shade = new ColorRect { Color = new Color(0, 0, 0, 0.55f), MouseFilter = Control.MouseFilterEnum.Stop };
            shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Back(); };
            _layer.AddChild(shade);

            var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _layer.AddChild(center);

            panel = new PanelContainer { CustomMinimumSize = Style.WindowSize(960, 660), Theme = Style.Build() };
            StyleBoxFlat frame = Style.Box(Style.Window, 8, Style.AccentDim, 1);
            panel.AddThemeStyleboxOverride("panel", frame);
            center.AddChild(panel);
        }

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 8);
        panel.AddChild(root);

        // ---- header: title + language + back
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 10);
        var title = Style.Label(L("物品总览", "Item Overview"), Style.Text);
        title.AddThemeFontSizeOverride("font_size", Style.FontTitle);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var langBtn = new Button { Text = L10n.T("🌐 中文", "🌐 English") };
        langBtn.Pressed += () => L10n.Toggle();
        head.AddChild(langBtn);
        var back = new Button { Text = L("返回概览", "Back to Overview") };
        back.Pressed += Back;
        back.Visible = _embed == null;
        head.AddChild(back);
        root.AddChild(head);

        // ---- progress
        _stats = Style.Label("", Style.Text);
        root.AddChild(_stats);
        _bar = new ProgressBar { MinValue = 0, MaxValue = 1, Value = 0, CustomMinimumSize = new Vector2(0, 16) };
        root.AddChild(_bar);

        // ---- filter row: status / skill / source + help(?)
        var filter = new HBoxContainer();
        filter.AddThemeConstantOverride("separation", 6);
        filter.AddChild(Style.Label(L("状态", "Status") + ":", Style.Muted));
        string[] statusLabels = { L("全部", "All"), L("已获取", "Found"), L("未获取+可补全", "Not found + fillable") };
        _statusBtns = new Button[statusLabels.Length];
        for (int i = 0; i < statusLabels.Length; i++)
        {
            int idx = i;
            var b = new Button { Text = statusLabels[i], CustomMinimumSize = new Vector2(100, 36) };
            b.Pressed += () => { _status = (ItemViewRepository.StatusFilter)idx; Refresh(); };
            _statusBtns[i] = b;
            filter.AddChild(b);
        }
        filter.AddChild(new VSeparator());
        _skillBtn = new Button { Text = L("技能：全部", "Skill: all") };
        _skillBtn.Pressed += ShowSkillMenu;
        filter.AddChild(_skillBtn);
        _sourceBtn = new Button { Text = L("来源：全部", "Source: all") };
        _sourceBtn.Pressed += ShowSourceMenu;
        filter.AddChild(_sourceBtn);
        _helpBtn = new Button { Text = "?", CustomMinimumSize = new Vector2(34, 36), TooltipText = L("颜色图例", "Colour legend") };
        _helpBtn.Pressed += ToggleLegend;
        filter.AddChild(_helpBtn);
        _search = new LineEdit
        {
            PlaceholderText = L("搜索名称 / 来源", "Search name / source"),
            CustomMinimumSize = new Vector2(180, 36),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _search.TextChanged += _ => Refresh();
        filter.AddChild(_search);
        root.AddChild(filter);

        // legend popover (hidden by default; the '?' toggles it)
        _legend = new PanelContainer { Theme = Style.Build(), Visible = false };
        StyleBoxFlat lb = Style.Box(Style.Sidebar, 6, Style.Line, 1);
        _legend.AddThemeStyleboxOverride("panel", lb);
        var legendBox = new VBoxContainer();
        legendBox.AddThemeConstantOverride("separation", 4);
        _legend.AddChild(legendBox);
        legendBox.AddChild(Style.Label(L("颜色图例", "Colour legend"), Style.Text));
        legendBox.AddChild(Style.Label("●  " + L("绿 = 已获取", "Green = found"), Style.Text));
        legendBox.AddChild(Style.Label("●  " + L("橙 = 可补全（制作 / 刷取 / 标记）", "Amber = fillable (craft / farm / mark)"), Style.Text));
        legendBox.AddChild(Style.Label("●  " + L("灰 = 仅提示（暂无自动途径）", "Grey = hint only (no auto source)"), Style.Text));
        filter.AddChild(_legend);

        root.AddChild(new HSeparator());

        // ---- two-column item list
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 420), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _grid = new GridContainer { Columns = Columns, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _grid.AddThemeConstantOverride("h_separation", 10);
        _grid.AddThemeConstantOverride("v_separation", 8);
        scroll.AddChild(_grid);
        root.AddChild(scroll);

        // ---- footer: one-click all + back
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 8);
        var fillAll = new Button { Text = L("一键补全全部可制作", "Fill all craftable") };
        fillAll.Pressed += FillAll;
        foot.AddChild(fillAll);
        var back2 = new Button { Text = L("返回概览", "Back to Overview") };
        back2.Pressed += Back;
        back2.Visible = _embed == null;
        foot.AddChild(back2);
        root.AddChild(foot);

        if (_embed == null) _tree.Root.AddChild(_layer!);
    }

    void Back()
    {
        Hide();
        _onBack?.Invoke();
    }

    void ToggleLegend()
    {
        if (_legend != null && Godot.GodotObject.IsInstanceValid(_legend)) _legend.Visible = !_legend.Visible;
    }

    void ShowSkillMenu() => ShowChoiceMenu(
        L("按技能筛选", "Filter by skill"),
        new[] { "" }.Concat(NonCombat.Skills.Select(s => s.Id)).ToArray(),
        new[] { L("全部", "All") }.Concat(NonCombat.Skills.Select(s => L10n.T(s.Zh, s.En))).ToArray(),
        chosen => { _skill = chosen; _skillBtn!.Text = string.IsNullOrEmpty(chosen) ? L("技能：全部", "Skill: all") : L("技能", "Skill") + ": " + chosen; Refresh(); });

    void ShowSourceMenu()
    {
        string[] kinds = { "", ItemView.KindCraft, ItemView.KindCombat, ItemView.KindThief, ItemView.KindHunt, ItemView.KindShop, ItemView.KindUpgrade };
        string[] names = { L("全部", "All"), L("制作 / 采集", "Craft / gather"), L("战斗掉落", "Combat drop"), L("偷窃", "Thieving"), L("狩猎", "Hunting"), L("商店购买", "Shop purchase"), L("物品升级", "Item upgrade") };
        ShowChoiceMenu(L("按来源筛选", "Filter by source"), kinds, names,
            chosen => { _source = chosen; _sourceBtn!.Text = string.IsNullOrEmpty(chosen) ? L("来源：全部", "Source: all") : L("来源", "Source") + ": " + ItemViewRepository.KindLabel(chosen); Refresh(); });
    }

    void ShowChoiceMenu(string title, string[] values, string[] labels, Action<string> onPick)
    {
        var modal = new CanvasLayer { Layer = 124, Name = "ItemFilterMenu" };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.5f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) modal.QueueFree(); };
        modal.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        modal.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(300, 0), Theme = Style.Build() };
        center.AddChild(panel);
        var vb = new VBoxContainer();
        vb.AddThemeConstantOverride("separation", 4);
        panel.AddChild(vb);
        vb.AddChild(Style.Label(title, Style.Text));
        for (int i = 0; i < values.Length; i++)
        {
            string v = values[i];
            var b = new Button { Text = labels[i] };
            b.Pressed += () => { modal.QueueFree(); onPick(v); };
            vb.AddChild(b);
        }
        _tree.Root.AddChild(modal);
    }

    void Refresh()
    {
        if (_grid == null || !Godot.GodotObject.IsInstanceValid(_grid)) return;
        ClearCells();
        for (int i = 0; i < _statusBtns.Length; i++)
            if (_statusBtns[i] != null && Godot.GodotObject.IsInstanceValid(_statusBtns[i]))
                _statusBtns[i].Modulate = i == (int)_status ? new Color(1f, 1f, 1f) : new Color(0.7f, 0.7f, 0.7f);

        var shown = ItemViewRepository.SortDefault(_repo.Filter(_status, _skill, _source));
        string q = _search?.Text?.Trim() ?? "";
        if (q.Length > 0) shown = shown.Where(v => MatchesSearch(v, q)).ToList();
        foreach (var v in shown)
        {
            var cell = new Button
            {
                CustomMinimumSize = new Vector2(0, 62),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                ClipText = false
            };
            cell.AddThemeStyleboxOverride("normal", Style.Box(Style.Card, 7, Style.Line, 1, 10, 8));
            // Button is not a Container: anchor its child row to the button rect so the row
            // expands with the column width instead of collapsing to its minimum size.
            var row = new HBoxContainer
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            row.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            row.OffsetLeft = 10; row.OffsetRight = -10; row.OffsetTop = 6; row.OffsetBottom = -6;
            row.AddThemeConstantOverride("separation", 10);
            var tex = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(44, 44)
            };
            tex.Texture = v.Item.Icon;
            if (!v.Found) tex.Modulate = new Color(0.28f, 0.28f, 0.30f);
            row.AddChild(tex);

            var info = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            info.AddThemeConstantOverride("separation", 3);
            var lbl = new Label { Text = v.DisplayName, ClipText = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            lbl.AddThemeFontSizeOverride("font_size", Style.FontBody);
            info.AddChild(lbl);

            var src = new Label { Text = SourceSummary(v), ClipText = true, Modulate = Style.Muted, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            src.AddThemeFontSizeOverride("font_size", Style.FontBody);
            info.AddChild(src);
            row.AddChild(info);

            var status = new Label
            {
                Text = v.Found ? L("已获取", "Found") : L("未获取", "Not found"),
                Modulate = v.Found ? Style.Good : new Color(0.95f, 0.62f, 0.30f),
                CustomMinimumSize = new Vector2(64, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            status.AddThemeFontSizeOverride("font_size", Style.FontBody);
            row.AddChild(status);
            cell.AddChild(row);
            Paint(cell, v);
            cell.TooltipText = v.DisplayName + Tooltip(v);
            var ui = new CellUI { View = v, Button = cell, Icon = tex, NameLabel = lbl, StatusLabel = status };
            ItemView captured = v;
            cell.Pressed += () => ShowDetail(captured);
            _grid.AddChild(cell);
            _cells.Add(ui);
        }
        UpdateStats(shown.Count);
    }

    void ClearCells()
    {
        foreach (var c in _cells) { c.Button = null!; c.Icon = null; c.NameLabel = null; }
        _cells.Clear();
        foreach (Node child in _grid!.GetChildren()) child.QueueFree();
    }

    static string Tooltip(ItemView v)
    {
        if (v.Found) return "  ✓ " + L("已获取", "Found");
        if (!v.CanAuto) return "  ✗ " + L("无法自动获取", "not auto-obtainable");
        if (v.IsFarmable) return "  ◍ " + L("可刷取", "farmable");
        if (v.IsMarkable) return "  ◍ " + L("可标记", "markable");
        return "  ◍ " + L("可制作", "craftable");
    }

    static void Paint(Button b, ItemView v)
    {
        if (b == null || !Godot.GodotObject.IsInstanceValid(b)) return;
        // Keep row text readable; colour is carried by the icon and status badge.
        b.Modulate = v.Tier switch
        {
            0 => new Color(1f, 1f, 1f),
            1 => new Color(0.98f, 0.92f, 0.85f),
            _ => new Color(0.78f, 0.78f, 0.80f),
        };
    }

    string SourceSummary(ItemView v)
    {
        _catalog.TryGet(v.ShortId, out ItemCatalog.Entry? entry);
        var hints = entry?.s;
        if (hints == null || hints.Count == 0)
            return L("数据未标注（收藏品 / 宝箱 / 活动）", "No source recorded (collectible / chest / event)");
        // Direct acquisition first (gather / combat / thief / hunt / shop), crafting last.
        var ordered = hints.OrderBy(h => (h.z ?? "").StartsWith("制作") || (h.e ?? "").StartsWith("Artisan") ? 1 : 0).ToList();
        string text = string.Join(" · ", ordered.Take(2).Select(h => L10n.Chinese ? h.z : h.e));
        if (ordered.Count > 2) text += $"  +{ordered.Count - 2} " + L("条", "more");
        return text;
    }

    bool MatchesSearch(ItemView v, string q)
    {
        if (v.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        _catalog.TryGet(v.ShortId, out ItemCatalog.Entry? entry);
        if (entry == null) return false;
        if (entry.z.Contains(q, StringComparison.OrdinalIgnoreCase) || entry.e.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var h in entry.s)
            if (h.z.Contains(q, StringComparison.OrdinalIgnoreCase) || h.e.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    void UpdateStats(int shown)
    {
        if (_stats != null && Godot.GodotObject.IsInstanceValid(_stats))
        {
            int done = _repo.FoundCount, total = _repo.Total;
            double pct = total == 0 ? 0 : 100.0 * done / total;
            _stats.Text = L("物品完成度", "Item completion") + $" {done} / {total}  ({pct:0.0}%)   |   "
                         + L("显示", "Shown") + $" {shown}";
        }
        if (_bar != null && Godot.GodotObject.IsInstanceValid(_bar))
        {
            _bar.MaxValue = Math.Max(1, _repo.Total);
            _bar.Value = _repo.FoundCount;
        }
    }

    // ---- auto-chain (validated pattern from CompletionChecklist) ----

    void FillAll()
    {
        _queue.Clear();
        foreach (var v in _repo.Items)
            if (!v.Found && v.CanAuto && !_queue.Any(q => q.Id == v.Id))
                _queue.Enqueue(v);
        if (_queue.Count == 0) { NonCombat.Log(L("物品总览：没有可自动补全的未获取物品。", "Item Overview: no obtainable not-found items.")); return; }
        _auto = true;
        StartNext();
    }

    void StartFrom(ItemView v)
    {
        if (!v.CanAuto) return;
        _queue.Clear();
        _queue.Enqueue(v);
        foreach (var other in _repo.Items)
            if (!ReferenceEquals(other, v) && !other.Found && other.CanAuto && !_queue.Any(q => q.Id == other.Id))
                _queue.Enqueue(other);
        _auto = true;
        StartNext();
    }

    void StartNext()
    {
        int markedDirect = 0;
        var samples = new List<string>();
        while (_queue.Count > 0)
        {
            ItemView v = _queue.Dequeue();
            if (_repo.IsFound(v)) { MarkFound(v); continue; }
            bool advanced = false;
            foreach (var p in v.Plans)
            {
                if (p.Mark)
                {
                    _repo.MarkFound(v);
                    if (_repo.IsFound(v)) { MarkFound(v); advanced = true; break; }
                    continue;
                }
                if (p.Action == null || p.Target == null) continue;
                bool ok;
                string problem;
                try { ok = Targets.StartBeside(_game, p.Action, p.Target, out problem); }
                catch (Exception e) { ok = false; problem = e.Message; }
                if (ok)
                {
                    _current = v; _currentPlan = p; _currentAction = p.Action;
                    advanced = true; break;
                }
                if (samples.Count < 10) samples.Add(v.DisplayName + " [" + p.Kind + "]: " + problem);
            }
            if (advanced)
            {
                FlushFillLog(samples, markedDirect);
                return;
            }
            // 所有途径都启动失败（典型情况：配方的 DisplayRequirements 未满足，游戏拒绝开始制作）。
            // 回退到游戏自身的 ItemFoundStatistic，与 shop/upgrade 途径完全一致 —— 完成度照常推进，且不解锁任何任务。
            _repo.MarkFound(v);
            if (_repo.IsFound(v)) { MarkFound(v); markedDirect++; }
        }
        FlushFillLog(samples, markedDirect);
        _current = null; _currentPlan = null; _currentAction = null; _auto = false;
    }

    void FlushFillLog(List<string> samples, int markedDirect)
    {
        if (samples.Count > 0)
            NonCombat.Log(L("物品总览：部分途径无法启动，样例：", "Item Overview: some sources could not start, e.g.: ") + string.Join(" | ", samples));
        if (markedDirect > 0)
            NonCombat.Log(L("物品总览：已直接标记 ", "Item Overview: marked found directly: ") + markedDirect + L(" 件（配方显示条件未满足）。", " item(s) (recipe display requirements not met)."));
    }

    int _syncFrame;
    public void Tick()
    {
        // Keep completion state fresh while the Items tab is visible (even without auto-chain),
        // so items gained through normal play are reflected within ~1 second.
        if (Visible && ++_syncFrame % 60 == 0) RefreshData();
        if (!_auto || _current == null || !Visible) return;
        if (_repo.IsFound(_current))
        {
            MarkFound(_current);
            StopCurrent();
            StartNext();
            return;
        }
        if (_currentPlan != null && !_currentPlan.Farm && _currentAction != null && !_currentAction.IsStarted)
        {
            StopCurrent();
            StartNext();
        }
    }

    void MarkFound(ItemView v)
    {
        v.Found = true;
        var ui = _cells.FirstOrDefault(c => ReferenceEquals(c.View, v));
        if (ui != null)
        {
            if (ui.Button != null && Godot.GodotObject.IsInstanceValid(ui.Button)) Paint(ui.Button, v);
            if (ui.Icon != null && Godot.GodotObject.IsInstanceValid(ui.Icon)) ui.Icon.Modulate = new Color(1f, 1f, 1f);
            if (ui.NameLabel != null && Godot.GodotObject.IsInstanceValid(ui.NameLabel)) ui.NameLabel.Modulate = new Color(1f, 1f, 1f);
            if (ui.StatusLabel != null && Godot.GodotObject.IsInstanceValid(ui.StatusLabel))
            {
                ui.StatusLabel.Text = L("已获取", "Found");
                ui.StatusLabel.Modulate = Style.Good;
            }
        }
        UpdateStats(_cells.Count);
    }

    void StopCurrent()
    {
        try { if (_currentAction is { IsStarted: true }) _currentAction.TryStop(); } catch { }
        _current = null; _currentPlan = null; _currentAction = null;
    }

    void StopAuto()
    {
        _auto = false;
        _queue.Clear();
        StopCurrent();
    }

    void ShowDetail(ItemView v)
    {
        string shortId = v.ShortId;
        _catalog.TryGet(shortId, out ItemCatalog.Entry? entry);

        var modal = new CanvasLayer { Layer = 125, Name = "ItemOverviewDetail" };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) modal.QueueFree(); };
        modal.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        modal.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(620, 0), Theme = Style.Build() };
        center.AddChild(panel);
        var vb = new VBoxContainer();
        vb.AddThemeConstantOverride("separation", 10);
        panel.AddChild(vb);

        var head = new HBoxContainer();
        var tex = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(64, 64) };
        tex.Texture = v.Item.Icon;
        if (!v.Found) tex.Modulate = new Color(0.3f, 0.3f, 0.32f);
        head.AddChild(tex);
        var title = Style.Label(v.DisplayName + (v.Found ? "  ✓ " + L("已获取", "Found") : "  ✗ " + L("未获取", "Not found")), Style.Text);
        title.AddThemeFontSizeOverride("font_size", Style.FontSubtitle);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var close = new Button { Text = L("关闭", "Close") };
        close.Pressed += () => modal.QueueFree();
        head.AddChild(close);
        vb.AddChild(head);
        vb.AddChild(new HSeparator());

        vb.AddChild(Style.Label(v.Found ? L("物品信息 / 获取途径", "Item info / sources") : L("获取途径", "How to obtain"), Style.Text));
        var hints = entry?.s ?? new List<ItemCatalog.Hint>();
        if (hints.Count == 0)
            vb.AddChild(Style.Label(L("数据未标注该物品的获取途径（可能为收藏品、宝箱或活动奖励）。", "No source recorded (possibly a collectible, chest or event reward)."), Style.Muted));
        else
            foreach (var h in hints.Take(12))
                vb.AddChild(Style.Label("• " + (L10n.Chinese ? h.z : h.e), Style.Text));

        if (!v.Found && v.Plans.Count > 0)
        {
            vb.AddChild(new HSeparator());
            var first = v.Plans[0];
            vb.AddChild(Style.Label(L("自动补全方式：", "Auto-fill via ") + ItemViewRepository.KindLabel(first.Kind) + (first.Target != null ? " — " + first.Target.Name : ""), Style.Text));
            if (first.Farm)
                vb.AddChild(Style.Label(L("持续刷取直到物品进仓库；稀有掉落可能耗时较长。", "Farms until the item enters the bank; rare drops may take a while."), Style.Muted));
            var fill = new Button { Text = L("立即补全并继续下一个", "Fill now and continue") };
            fill.Pressed += () => { modal.QueueFree(); StartFrom(v); };
            vb.AddChild(fill);
        }
        else if (!v.Found)
            vb.AddChild(Style.Label(L("此物品无法通过本功能自动获取，请按上方途径在游戏中获取。", "Not auto-obtainable here; obtain it in-game via the sources above."), Style.Muted));

        vb.AddChild(Style.Label(L("提示：途径按游戏数据整理，具体条件以游戏内为准。", "Note: sources are compiled from game data; check in-game for exact requirements."), Style.Muted));
        _tree.Root.AddChild(modal);
    }
}
