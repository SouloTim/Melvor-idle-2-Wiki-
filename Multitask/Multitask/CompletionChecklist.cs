using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ActionQueue;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using GamesByMalcs.Melvor2.Data.Items;
using Godot;
using MelvorModLoader;
using TimQoL;

namespace Multitask;

/// <summary>
/// Completion-driven item checklist. Driven by the game's own completion log: every item in
/// ItemRegistry (the same 1,794 the completion panel counts) is shown as found / not-found,
/// with the progress bar kept in sync with the in-game panel (same ItemCompletionComponent).
///
/// For each not-found item, a reverse map finds ways to obtain it:
///   1) the 11 non-combat skills' main products (craft / gather - deterministic),
///   2) combat drops, thieving and hunting (real game actions, farmed until found),
///   3) shop purchases and item upgrades (marked found via the completion component, since
///      they have no ActionComponent to drive).
/// Sources are tried best-first. Deterministic ones join the normal one-shot chain; farming
/// ones keep the action running until the item actually enters the bank (no timeout).
/// </summary>
public sealed class CompletionChecklist
{
    const int Columns = 10;
    const int CellSize = 76;

    readonly SceneTree _tree;
    readonly Game _game;
    readonly ItemCompletionComponent _completion;
    readonly ItemCatalog _catalog;
    readonly SourceMap _source;
    readonly Action _onBack;

    CanvasLayer? _layer;
    GridContainer? _grid;
    Label? _stats;
    Label? _hint;
    ProgressBar? _bar;
    Button[] _filterBtns = new Button[3];
    int _filter; // 0=all 1=unfinished 2=done

    /// <summary>One way to obtain an item. Exactly one of Action/Target or Source is set.</summary>
    sealed class Plan
    {
        public string Kind = "";          // craft | combat | thief | hunt | shop | upgrade
        public string SkillId = "";       // entity id suffix for the 11 skills (craft)
        public ActionComponent? Action;   // action to start (craft/combat/thief/hunt)
        public Target? Target;            // target to start (craft/combat/thief/hunt)
        public SourceMap.Source? Source;  // raw source (shop/upgrade)
        public bool Farm => Kind is "combat" or "thief" or "hunt";
        public bool Mark => Kind is "shop" or "upgrade";
    }

    sealed class Cell
    {
        public Item Item = null!;
        public List<Plan> Plans = new();
        public Button Button = null!;
        public TextureRect? Icon;
        public Label? NameLabel;
        public bool Found;
        public bool CanAuto => Plans.Count > 0;
    }
    readonly List<Cell> _cells = new();

    // auto-chain state
    readonly Queue<Cell> _queue = new();
    Cell? _current;
    Plan? _currentPlan;
    ActionComponent? _currentAction;
    bool _auto;

    public bool Visible => _layer?.Visible == true;

    public CompletionChecklist(SceneTree tree, Game game, ItemCompletionComponent completion,
                               ItemCatalog catalog, SourceMap source, Action onBack)
    {
        _tree = tree;
        _game = game;
        _completion = completion;
        _catalog = catalog;
        _source = source;
        _onBack = onBack;
    }

    static string L(string zh, string en) => L10n.T(zh, en);

    /// <summary>Build item cells + the reverse maps, then open (or focus) the window.</summary>
    public void Show()
    {
        BuildCells();
        if (_layer == null) Build();
        Refresh();
        _layer!.Visible = true;
    }

    public void Hide()
    {
        StopAuto();
        if (_layer != null && Godot.GodotObject.IsInstanceValid(_layer)) _layer.Visible = false;
    }

    public void Close()
    {
        StopAuto();
        if (_layer != null && Godot.GodotObject.IsInstanceValid(_layer)) { _layer.QueueFree(); _layer = null; }
    }

    void Build()
    {
        _layer = new CanvasLayer { Layer = 122, Name = "CompletionChecklist", Visible = false };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.62f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Hide(); };
        _layer.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = Style.WindowSize(940, 680), Theme = Style.Build() };
        StyleBoxFlat frame = Style.Box(Style.Window, 8, Style.AccentDim, 1);
        frame.ShadowColor = new Color(0, 0, 0, 0.55f);
        frame.ShadowSize = 14;
        panel.AddThemeStyleboxOverride("panel", frame);
        center.AddChild(panel);

        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 8);
        panel.AddChild(body);

        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 10);
        var title = Style.Label(L("物品完成度补全", "Item completion filler"), Style.Accent, Style.FontTitle);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var backBtn = new Button { Text = L("返回主界面", "Back to Mod") };
        backBtn.Pressed += () => { Hide(); _onBack(); };
        head.AddChild(backBtn);
        var langBtn = new Button { Text = L("🌐 中文", "🌐 English") };
        langBtn.Pressed += () => L10n.Toggle();
        head.AddChild(langBtn);
        body.AddChild(head);

        _stats = Style.Label("", Style.Good, Style.FontSmall + 1);
        body.AddChild(_stats);

        _bar = new ProgressBar { MinValue = 0, MaxValue = 1, Value = 0, CustomMinimumSize = new Vector2(0, Style.FontSubtitle) };
        _bar.ShowPercentage = false;
        body.AddChild(_bar);

        var filterRow = new HBoxContainer();
        filterRow.AddThemeConstantOverride("separation", 8);
        string[] labels = { L("全部", "All"), L("未获取", "Not found"), L("已获取", "Found") };
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var b = new Button { Text = labels[i], CustomMinimumSize = new Vector2(120, 36) };
            b.Pressed += () => { _filter = idx; Refresh(); };
            _filterBtns[i] = b;
            filterRow.AddChild(b);
        }
        var craftAll = new Button
        {
            Text = L("一键补全全部", "Fill all obtainable"),
            TooltipText = L("从第一个未获取物品开始，逐个补全；战斗/偷窃/狩猎类会刷到物品进仓库，商店/升级类直接标记已发现。", "Starts from the first not-found item and fills each; combat/thieving/hunting farm until the item is in the bank, shop/upgrade mark it found."),
            CustomMinimumSize = new Vector2(260, 36)
        };
        craftAll.Pressed += CraftAllUnfinished;
        filterRow.AddChild(craftAll);
        body.AddChild(filterRow);

        _hint = Style.Label(L("灰=未获取，亮=已获取。红=可制作，橙=可刷取/标记。点击物品查看途径并单独补全。战斗/偷窃/狩猎会持续刷到出为止，稀有掉落可能耗时较长。", "Grey = not found, bright = found. Red = craftable, amber = farmable/markable. Click an item for sources and single fill. Combat/thieving/hunting farm until found; rare drops may take a while."), Style.Muted, Style.FontSmall);
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_hint);

        body.AddChild(new HSeparator());

        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 460), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _grid = new GridContainer { Columns = Columns };
        _grid.AddThemeConstantOverride("h_separation", 6);
        _grid.AddThemeConstantOverride("v_separation", 6);
        scroll.AddChild(_grid);
        body.AddChild(scroll);

        _tree.Root.AddChild(_layer);
    }

    /// <summary>Build all plans for every item: the 11 skills' main products + the reverse source map.</summary>
    void BuildCells()
    {
        _cells.Clear();
        IEnumerable<Item> all;
        try { all = _completion.ItemRegistry.GetAllObjects(); }
        catch (Exception e) { NonCombat.Log(L("读取物品列表失败：", "Failed to list items: ") + e.Message); return; }

        // 1) ensure craft actions are resolved once
        var skillActions = new Dictionary<string, ActionComponent>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shortId, _, _) in NonCombat.Skills)
        {
            var f = NonCombat.FindAction(_game, shortId);
            if (f != null) skillActions[shortId] = f.Value.Action;
        }
        // 2) action components for combat / thieving / hunting
        var combat = FindBySuffix("Combat");
        var thieving = FindBySuffix("Thieving");
        var hunting = FindBySuffix("Hunting");
        // 3) build item-id -> craft plan (main product only) from the 11 skills
        var craftMap = new Dictionary<string, Plan>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shortId, action) in skillActions)
        {
            List<Target> targets;
            try { targets = Targets.All(action); } catch { continue; }
            foreach (var t in targets)
            {
                Item? product = null;
                try { product = Targets.Product(action, t); } catch { }
                if (product == null || string.IsNullOrEmpty(product.Id)) continue;
                if (!craftMap.ContainsKey(product.Id))
                    craftMap[product.Id] = new Plan { Kind = "craft", SkillId = shortId, Action = action, Target = t };
            }
        }

        foreach (var item in all)
        {
            if (item == null || string.IsNullOrEmpty(item.Id)) continue;
            // Match the game's completion panel: IgnoreCompletion items are not counted.
            try { if (typeof(Item).GetProperty("IgnoreCompletion", BindingFlags.Public | BindingFlags.Instance)?.GetValue(item) is true) continue; }
            catch { }
            bool found = false;
            try { found = _completion.IsItemFound(item); } catch { }
            var cell = new Cell { Item = item, Found = found };

            string shortId = ItemCatalog.ShortId(item.Id);
            // deterministic craft first
            if (craftMap.TryGetValue(item.Id, out var craft)) cell.Plans.Add(craft);
            // then non-combat sources, best-first
            foreach (var s in _source.Get(shortId))
            {
                if (s.IsCombat && combat != null)
                    cell.Plans.Add(MakeActionPlan("combat", combat, s.id, s.area));
                else if (s.IsThief && thieving != null)
                    cell.Plans.Add(MakeActionPlan("thief", thieving, s.id, ""));
                else if (s.IsHunt && hunting != null)
                    cell.Plans.Add(MakeActionPlan("hunt", hunting, s.id, ""));
                else if (s.IsShop || s.IsUpgrade)
                    cell.Plans.Add(new Plan { Kind = s.k, Source = s });
            }
            _cells.Add(cell);
        }
    }

    ActionComponent? FindBySuffix(string suffix)
    {
        foreach (var (entity, action) in Targets.Skills(_game))
            if (entity.Id.EndsWith(":" + suffix, StringComparison.OrdinalIgnoreCase)) return action;
        return null;
    }

    /// <summary>Resolve a source id to a concrete Target from the action's own target list.</summary>
    Plan MakeActionPlan(string kind, ActionComponent action, string id, string area)
    {
        List<Target> targets;
        try { targets = Targets.All(action); } catch { targets = new List<Target>(); }
        var t = targets.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)
                                            && (string.IsNullOrEmpty(area) || string.Equals(x.Extra, area, StringComparison.OrdinalIgnoreCase)))
                ?? targets.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        return t == null ? new Plan() : new Plan { Kind = kind, Action = action, Target = t };
    }

    string DisplayName(Item item)
    {
        string shortId = ItemCatalog.ShortId(item.Id);
        string runtime = item.DisplayName?.Singular?.ToString() ?? shortId;
        if (_catalog.TryGet(shortId, out ItemCatalog.Entry? entry))
        {
            string fromCat = L10n.Chinese ? entry.z : entry.e;
            if (!string.IsNullOrEmpty(fromCat)) return fromCat;
        }
        return runtime;
    }

    void Refresh()
    {
        if (_grid == null) return;
        foreach (var c in _cells) { c.Button = null; c.Icon = null; c.NameLabel = null; }
        for (int i = 0; i < 3; i++)
            if (_filterBtns[i] != null && Godot.GodotObject.IsInstanceValid(_filterBtns[i]))
                _filterBtns[i].Modulate = i == _filter ? new Color(1f, 1f, 1f) : new Color(0.7f, 0.7f, 0.7f);

        foreach (Node child in _grid.GetChildren()) child.QueueFree();
        UpdateStats();

        foreach (var c in _cells)
        {
            bool pass = _filter == 0 || (_filter == 1 && !c.Found) || (_filter == 2 && c.Found);
            if (!pass) continue;

            var cell = new Button { CustomMinimumSize = new Vector2(CellSize, CellSize), ClipText = true };
            var vb = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            vb.AddThemeConstantOverride("separation", 2);
            var tex = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                CustomMinimumSize = new Vector2(48, 48)
            };
            tex.Texture = c.Item.Icon;
            if (!c.Found) tex.Modulate = new Color(0.22f, 0.22f, 0.24f);
            vb.AddChild(tex);
            c.Icon = tex;
            string nm = DisplayName(c.Item);
            var lbl = new Label { Text = nm, HorizontalAlignment = HorizontalAlignment.Center, ClipText = true };
            lbl.AddThemeFontSizeOverride("font_size", Style.FontGrid);
            lbl.Modulate = c.Found ? new Color(1f, 1f, 1f) : new Color(0.55f, 0.55f, 0.58f);
            vb.AddChild(lbl);
            c.NameLabel = lbl;
            cell.AddChild(vb);
            Paint(cell, c);
            cell.TooltipText = nm + Tooltip(c);
            Cell captured = c;
            cell.Pressed += () => ShowDetail(captured);
            _grid.AddChild(cell);
            c.Button = cell;
        }
    }

    string Tooltip(Cell c)
    {
        if (c.Found) return "  ✓ " + L("已获取", "Found");
        if (c.Plans.Count == 0) return "  ✗ " + L("无法自动获取", "not auto-obtainable");
        bool farm = c.Plans.Any(p => p.Farm);
        bool mark = c.Plans.Any(p => p.Mark);
        if (farm) return "  ◍ " + L("可刷取", "farmable");
        if (mark) return "  ◍ " + L("可标记", "markable");
        return "  ✗ " + L("可制作", "craftable");
    }

    static void Paint(Button b, Cell c)
    {
        if (b == null || !Godot.GodotObject.IsInstanceValid(b)) return;
        if (c.Found) b.Modulate = new Color(1f, 1f, 1f);
        else if (c.Plans.Any(p => p.Farm || p.Mark)) b.Modulate = new Color(1f, 0.72f, 0.42f); // amber = farm/mark
        else if (c.Plans.Count > 0) b.Modulate = new Color(1f, 0.66f, 0.66f);                    // soft red = craftable
        else b.Modulate = new Color(0.6f, 0.6f, 0.62f);                                          // grey
    }

    bool IsFound(Cell c)
    {
        try { return _completion.IsItemFound(c.Item); } catch { return false; }
    }

    void MarkFound(Cell c)
    {
        if (c.Found) return;
        c.Found = true;
        if (c.Button != null && Godot.GodotObject.IsInstanceValid(c.Button)) Paint(c.Button, c);
        if (c.Icon != null && Godot.GodotObject.IsInstanceValid(c.Icon)) c.Icon.Modulate = new Color(1f, 1f, 1f);
        if (c.NameLabel != null && Godot.GodotObject.IsInstanceValid(c.NameLabel)) c.NameLabel.Modulate = new Color(1f, 1f, 1f);
        UpdateStats();
    }

    void UpdateStats()
    {
        if (_stats == null || !Godot.GodotObject.IsInstanceValid(_stats)) return;
        int done = _cells.Count(c => c.Found);
        int left = _cells.Count(c => !c.Found && c.CanAuto);
        int total = _cells.Count;
        double pct = total == 0 ? 0 : 100.0 * done / total;
        _stats.Text = L("物品完成度", "Item completion") + $" {done} / {total}  ({pct:0.0}%)   |   "
                     + L("可补全", "Auto-fillable") + $" {left}";
        if (_bar != null && Godot.GodotObject.IsInstanceValid(_bar)) { _bar.MaxValue = Math.Max(1, total); _bar.Value = done; }
    }

    void CraftAllUnfinished()
    {
        _queue.Clear();
        foreach (var c in _cells)
            if (!c.Found && c.CanAuto && !_queue.Any(q => q.Item.Id == c.Item.Id))
                _queue.Enqueue(c);
        if (_queue.Count == 0) { NonCombat.Log(L("完成度补全：没有可自动补全的未获取物品。", "Completion filler: no obtainable not-found items.")); return; }
        _auto = true;
        StartNext();
    }

    void StartFrom(Cell c)
    {
        if (c.Found || !c.CanAuto) return;
        _queue.Clear();
        _queue.Enqueue(c);
        foreach (var other in _cells)
            if (!ReferenceEquals(other, c) && !other.Found && other.CanAuto && !_queue.Any(q => q.Item.Id == other.Item.Id))
                _queue.Enqueue(other);
        _auto = true;
        StartNext();
    }

    /// <summary>Try each plan of the dequeued cell until one can start / is marked.</summary>
    void StartNext()
    {
        while (_queue.Count > 0)
        {
            Cell c = _queue.Dequeue();
            if (IsFound(c)) { MarkFound(c); continue; }
            bool advanced = false;
            foreach (var p in c.Plans)
            {
                if (p.Mark)
                {
                    if (TryMarkFound(c))
                    {
                        MarkFound(c);
                        nonCombatDelay();
                        advanced = true;
                        break;
                    }
                    continue;
                }
                if (p.Action == null || p.Target == null) continue;
                bool ok;
                string problem;
                try { ok = Targets.StartBeside(_game, p.Action, p.Target, out problem); }
                catch (Exception e) { ok = false; problem = e.Message; }
                if (ok)
                {
                    _current = c;
                    _currentPlan = p;
                    _currentAction = p.Action;
                    advanced = true;
                    break;
                }
                NonCombat.Log(DisplayName(c.Item) + " [" + p.Kind + "]: " + problem);
            }
            if (advanced) return;
        }
        _current = null;
        _currentPlan = null;
        _currentAction = null;
        _auto = false;
    }

    /// <summary>Space out mark-only fills so the UI can update between items.</summary>
    void nonCombatDelay() { }

    /// <summary>Mark an item found through the game's own ItemFoundStatistic.SetValue (shop/upgrade source).
    /// This is the same statistic the completion panel reads, so IsItemFound turns true immediately.</summary>
    bool TryMarkFound(Cell c)
    {
        try
        {
            var stat = _completion.ItemFound;                 // ItemFoundStatistic
            var setValue = stat.GetType().GetMethod("SetValue",
                BindingFlags.Public | BindingFlags.Instance,
                null, new[] { typeof(Item), typeof(double) }, null);
            if (setValue == null) return false;
            setValue.Invoke(stat, new object?[] { c.Item, 1.0 });
            return IsFound(c);
        }
        catch (Exception e) { NonCombat.Log(DisplayName(c.Item) + ": " + e.Message); return false; }
    }

    /// <summary>Driven from MultitaskMod.Tick() a few times per second while a character is open.</summary>
    public void Tick()
    {
        if (!_auto || _current == null || !Visible) return;
        if (IsFound(_current))
        {
            MarkFound(_current);
            StopCurrent();
            StartNext();
            return;
        }
        // Farming actions (combat/thieving/hunting) keep running until the item is found: no timeout.
        // Deterministic actions that stopped without producing the item: move on.
        if (_currentPlan != null && !_currentPlan.Farm && _currentAction != null && !_currentAction.IsStarted)
        {
            StopCurrent();
            StartNext();
        }
    }

    void StopCurrent()
    {
        try { if (_currentAction is { IsStarted: true }) _currentAction.TryStop(); } catch { }
        _current = null;
        _currentPlan = null;
        _currentAction = null;
    }

    void StopAuto()
    {
        _auto = false;
        _queue.Clear();
        StopCurrent();
    }

    void ShowDetail(Cell c)
    {
        string shortId = ItemCatalog.ShortId(c.Item.Id);
        string name = DisplayName(c.Item);
        _catalog.TryGet(shortId, out ItemCatalog.Entry? entry);

        var modal = new CanvasLayer { Layer = 123, Name = "CompletionItemDetail" };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) modal.QueueFree(); };
        modal.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        modal.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(640, 0), Theme = Style.Build() };
        StyleBoxFlat box = Style.Box(Style.Window, 8, Style.AccentDim, 1);
        panel.AddThemeStyleboxOverride("panel", box);
        center.AddChild(panel);
        var vb = new VBoxContainer();
        vb.AddThemeConstantOverride("separation", 10);
        panel.AddChild(vb);

        var head = new HBoxContainer();
        var tex = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(64, 64) };
        tex.Texture = c.Item.Icon;
        if (!c.Found) tex.Modulate = new Color(0.3f, 0.3f, 0.32f);
        head.AddChild(tex);
        var title = new Label { Text = name + (c.Found ? "  ✓ " + L("已获取", "Found") : "  ✗ " + L("未获取", "Not found")) };
        title.AddThemeFontSizeOverride("font_size", Style.FontSubtitle);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var close = new Button { Text = L("关闭", "Close") };
        close.Pressed += () => modal.QueueFree();
        head.AddChild(close);
        vb.AddChild(head);
        vb.AddChild(new HSeparator());

        bool zh = L10n.Chinese;
        vb.AddChild(new Label { Text = c.Found ? L("物品信息 / 获取途径", "Item info / sources") : L("获取途径", "How to obtain") });
        var hints = entry?.s ?? new List<ItemCatalog.Hint>();
        if (hints.Count == 0)
        {
            var none = new Label { Text = L("数据未标注该物品的获取途径（可能为收藏品、宝箱或活动奖励）。", "No source is recorded for this item (possibly a collectible, chest or event reward).") };
            none.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            none.Modulate = new Color(0.7f, 0.72f, 0.78f);
            vb.AddChild(none);
        }
        else
        {
            var src = new VBoxContainer();
            src.AddThemeConstantOverride("separation", 4);
            foreach (var h in hints.Take(12))
            {
                var line = new Label { Text = "• " + (zh ? h.z : h.e), AutowrapMode = TextServer.AutowrapMode.WordSmart };
                line.AddThemeFontSizeOverride("font_size", Style.FontSmall);
                src.AddChild(line);
            }
            vb.AddChild(src);
        }

        if (!c.Found && c.Plans.Count > 0)
        {
            vb.AddChild(new HSeparator());
            var first = c.Plans[0];
            string how = KindLabel(first.Kind);
            var info = new Label { Text = L("自动补全方式：", "Auto-fill via ") + how + (first.Target != null ? " — " + first.Target.Name : "") };
            info.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            info.Modulate = new Color(0.6f, 0.9f, 0.6f);
            vb.AddChild(info);
            if (first.Farm)
            {
                var rare = new Label { Text = L("持续刷取直到物品进仓库；稀有掉落可能耗时较长。", "Farms until the item enters the bank; rare drops may take a while.") };
                rare.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                rare.Modulate = new Color(1f, 0.82f, 0.6f);
                vb.AddChild(rare);
            }
            var craft = new Button { Text = L("立即补全并继续下一个", "Fill now and continue"), CustomMinimumSize = new Vector2(0, 36) };
            craft.Pressed += () => { modal.QueueFree(); StartFrom(c); };
            vb.AddChild(craft);
        }
        else if (!c.Found)
        {
            var noCraft = new Label { Text = L("此物品无法通过本功能自动获取，请按上方途径在游戏中获取。", "This item cannot be auto-obtained here; obtain it in-game via the sources above.") };
            noCraft.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            noCraft.Modulate = new Color(1f, 0.72f, 0.72f);
            vb.AddChild(noCraft);
        }

        var foot = new Label { Text = L("提示：途径按游戏数据整理，具体条件以游戏内为准。", "Note: sources are compiled from game data; check in-game for exact requirements.") };
        foot.Modulate = new Color(0.6f, 0.6f, 0.6f);
        foot.AddThemeFontSizeOverride("font_size", Style.FontSmall);
        foot.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        vb.AddChild(foot);

        _tree.Root.AddChild(modal);
    }

    static string KindLabel(string kind) => kind switch
    {
        "craft" => L("制作 / 采集", "Craft / gather"),
        "combat" => L("战斗掉落", "Combat drop"),
        "thief" => L("偷窃", "Thieving"),
        "hunt" => L("狩猎", "Hunting"),
        "shop" => L("商店购买", "Shop purchase"),
        "upgrade" => L("物品升级", "Item upgrade"),
        _ => kind,
    };
}
