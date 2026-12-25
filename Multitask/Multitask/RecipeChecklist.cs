using System;
using System.Collections.Generic;
using System.Linq;
using ActionQueue;
using CheatMenu;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;
using Godot;
using MelvorModLoader;

namespace Multitask;

/// <summary>
/// One skill's recipe checklist. A 10-column grid of every target the skill can do (a recipe for
/// crafting skills, a tree/rock/fish/animal for gathering skills). Green = the target's main
/// product has been found (the game's own ItemCompletion, the same source as the item checklist);
/// red = not found yet. Clicking a cell starts that target and, while the auto-chain is on, moves
/// to the next unfinished one as soon as its product is found. "Back" returns to the F5 window.
/// </summary>
public sealed class RecipeChecklist
{
    const int Columns = 10;
    const int CellSize = 76;
    const int TimeoutTicks = 120;   // at 2 ticks/s = 60s, then move on even if the product never registers

    readonly SceneTree _tree;
    readonly Game _game;
    readonly string _skillId, _skillName;
    readonly ActionComponent _action;
    readonly ItemCompletionComponent _completion;
    readonly Action _onBack;

    CanvasLayer? _layer;
    GridContainer? _grid;
    Label? _stats;
    Label? _hint;
    Button[] _filterBtns = new Button[3];
    int _filter;                    // 0=all 1=unfinished 2=done

    sealed class Cell
    {
        public Target Target = null!;
        public Item? Product;
        public Button Button = null!;
        public bool Found;
    }
    readonly List<Cell> _cells = new();

    // auto-chain state
    readonly Queue<Target> _queue = new();
    Target? _current;
    int _waitTicks;
    bool _auto;

    public bool Visible => _layer?.Visible == true;

    public RecipeChecklist(SceneTree tree, Game game, string skillId, string skillName,
                           ActionComponent action, ItemCompletionComponent completion, Action onBack)
    {
        _tree = tree;
        _game = game;
        _skillId = skillId;
        _skillName = skillName;
        _action = action;
        _completion = completion;
        _onBack = onBack;
    }

    static string L(string zh, string en) => L10n.T(zh, en);

    /// <summary>Open (or focus) this skill's checklist.</summary>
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
        if (_layer != null) _layer.Visible = false;
    }

    public void Close()
    {
        StopAuto();
        if (_layer != null) { _layer.QueueFree(); _layer = null; }
    }

    void Build()
    {
        _layer = new CanvasLayer { Layer = 121, Name = "RecipeChecklist", Visible = false };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = Style.WindowSize(900, 640), Theme = Style.Build() };
        StyleBoxFlat frame = Style.Box(Style.Window, 8, Style.AccentDim, 1);
        frame.ShadowColor = new Color(0, 0, 0, 0.55f);
        frame.ShadowSize = 14;
        panel.AddThemeStyleboxOverride("panel", frame);
        center.AddChild(panel);

        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 8);
        panel.AddChild(body);

        // header: title + back / close
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 10);
        var title = Style.Label(_skillName + "  -  " + L("配方清单", "Recipe Checklist"), Style.Accent, Style.FontTitle);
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

        // filter row + auto craft
        var filterRow = new HBoxContainer();
        filterRow.AddThemeConstantOverride("separation", 8);
        string[] labels = { L("全部", "All"), L("未完成", "Unfinished"), L("已完成", "Done") };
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
            Text = L("一键制作全部未完成", "Craft all unfinished"),
            TooltipText = L("从第一个未完成配方开始，完成一个自动进入下一个；材料不足的会跳过。", "Starts at the first unfinished recipe and moves on as each product is found; ones without materials are skipped."),
            CustomMinimumSize = new Vector2(240, 36)
        };
        craftAll.Pressed += CraftAllUnfinished;
        filterRow.AddChild(craftAll);
        body.AddChild(filterRow);

        _hint = Style.Label(L("点击红色配方开始制作；产物获得后自动变绿并进入下一个。绿色=已获得。", "Click a red recipe to craft it; once its product is found it turns green and the next one starts. Green = already found."), Style.Muted, Style.FontSmall);
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(_hint);

        body.AddChild(new HSeparator());

        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 440), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _grid = new GridContainer { Columns = Columns };
        _grid.AddThemeConstantOverride("h_separation", 6);
        _grid.AddThemeConstantOverride("v_separation", 6);
        scroll.AddChild(_grid);
        body.AddChild(scroll);

        _tree.Root.AddChild(_layer);
    }

    void BuildCells()
    {
        _cells.Clear();
        List<Target> targets;
        try { targets = Targets.All(_action); }
        catch (Exception e) { NonCombat.Log(_skillId + ": " + L("读取配方失败：", "Failed to list recipes: ") + e.Message); return; }

        foreach (var t in targets)
        {
            Item? product = null;
            try { product = Targets.Product(_action, t); } catch { }
            bool found = false;
            if (product != null)
                try { found = _completion.IsItemFound(product); } catch { }
            _cells.Add(new Cell { Target = t, Product = product, Found = found });
        }
    }

    string CellName(Cell c)
    {
        if (c.Product != null)
        {
            string nm = c.Product.DisplayName?.Singular?.ToString() ?? "";
            if (!string.IsNullOrEmpty(nm)) return nm;
        }
        return c.Target.Name;
    }

    void Refresh()
    {
        if (_grid == null) return;
        for (int i = 0; i < 3; i++)
            if (_filterBtns[i] != null)
                _filterBtns[i].Modulate = i == _filter ? new Color(1f, 1f, 1f) : new Color(0.7f, 0.7f, 0.7f);

        foreach (var c in _cells) if (c.Button != null) c.Button.QueueFree();
        // GridContainer owns all children; removing them is enough.
        foreach (Node child in _grid.GetChildren()) child.QueueFree();

        int done = _cells.Count(c => c.Found);
        _stats!.Text = L("已获得", "Found") + $" {done} / {_cells.Count}   |   " + L("未获得", "Unfinished") + $" {_cells.Count - done}";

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
            if (c.Product != null) tex.Texture = c.Product.Icon;
            vb.AddChild(tex);
            string nm = CellName(c);
            var lbl = new Label { Text = nm, HorizontalAlignment = HorizontalAlignment.Center, ClipText = true };
            lbl.AddThemeFontSizeOverride("font_size", Style.FontGrid);
            lbl.Modulate = c.Found ? new Color(1f, 1f, 1f) : new Color(0.55f, 0.55f, 0.55f);
            vb.AddChild(lbl);
            cell.AddChild(vb);
            Paint(cell, c.Found);
            cell.TooltipText = nm + (c.Found ? "  ✓" : "  ✗");
            Cell captured = c;
            cell.Pressed += () => StartFrom(captured);
            _grid.AddChild(cell);
            c.Button = cell;
        }
    }

    static void Paint(Button b, bool found) => b.Modulate = found ? new Color(0.55f, 1f, 0.55f) : new Color(1f, 0.5f, 0.5f);

    /// <summary>Click a single cell: turn it green when done, then continue the chain with the next unfinished one.</summary>
    void StartFrom(Cell c)
    {
        if (c.Found) return;
        _queue.Clear();
        _queue.Enqueue(c.Target);
        foreach (var other in _cells)
            if (!ReferenceEquals(other, c) && !other.Found && !_queue.Any(t => t.Id == other.Target.Id))
                _queue.Enqueue(other.Target);
        _auto = true;
        StartNext();
    }

    /// <summary>Top button: craft every unfinished recipe of the skill, in list order.</summary>
    void CraftAllUnfinished()
    {
        _queue.Clear();
        foreach (var c in _cells)
            if (!c.Found && !_queue.Any(t => t.Id == c.Target.Id))
                _queue.Enqueue(c.Target);
        if (_queue.Count == 0) { NonCombat.Log(_skillId + ": " + L("全部已完成。", "All done.")); return; }
        _auto = true;
        StartNext();
    }

    void StartNext()
    {
        while (_queue.Count > 0)
        {
            Target t = _queue.Dequeue();
            // Already found (maybe by an earlier craft that yields this product): mark green and skip.
            Cell? cell = _cells.FirstOrDefault(c => c.Target.Id == t.Id);
            if (cell != null && IsFound(cell))
            {
                MarkFound(cell);
                continue;
            }
            bool ok;
            string problem;
            try { ok = Targets.StartBeside(_game, _action, t, out problem); }
            catch (Exception e) { ok = false; problem = e.Message; }
            if (ok)
            {
                _current = t;
                _waitTicks = 0;
                return;
            }
            NonCombat.Log(_skillId + " / " + t.Name + ": " + problem);
        }
        _current = null;
        _auto = false;
    }

    bool IsFound(Cell c)
    {
        if (c.Product == null) return false;
        try { return _completion.IsItemFound(c.Product); } catch { return false; }
    }

    void MarkFound(Cell c)
    {
        if (c.Found) return;
        c.Found = true;
        if (c.Button != null) Paint(c.Button, true);
        _stats!.Text = L("已获得", "Found") + $" {_cells.Count(x => x.Found)} / {_cells.Count}   |   " + L("未获得", "Unfinished") + $" {_cells.Count(x => !x.Found)}";
    }

    /// <summary>Driven from MultitaskMod.Tick(), a few times per second while a character is open.</summary>
    public void Tick()
    {
        if (!_auto || _current == null || !Visible) return;
        Cell? cell = _cells.FirstOrDefault(c => c.Target.Id == _current.Id);
        if (cell == null) { _current = null; StartNext(); return; }

        if (!_action.IsStarted || IsFound(cell))
        {
            if (IsFound(cell)) MarkFound(cell);
            try { _action.TryStop(); } catch { }
            _current = null;
            StartNext();
            return;
        }
        if (++_waitTicks >= TimeoutTicks)
        {
            NonCombat.Log(_skillId + " / " + cell.Target.Name + ": " + L("超时跳过。", "timed out, skipped."));
            try { _action.TryStop(); } catch { }
            _current = null;
            StartNext();
        }
    }

    void StopAuto()
    {
        _auto = false;
        _queue.Clear();
        _current = null;
        try { if (_action.IsStarted) _action.TryStop(); } catch { }
    }
}
