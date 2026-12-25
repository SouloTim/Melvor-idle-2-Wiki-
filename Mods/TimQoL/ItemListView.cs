using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using Godot;
using MelvorModLoader;

namespace TimQoL;

/// <summary>
/// Item checklist window: a 10-column grid of every item, filterable by found / not-found.
/// Found state comes from the game's own ItemCompletionComponent (the same source the
/// in-game completion log uses); acquisition hints come from the generated ItemCatalog.
/// </summary>
public sealed class ItemListView
{
    const int Columns = 10;
    const int CellSize = 74;

    readonly ModContext _ctx;
    readonly ItemCatalog _catalog;
    readonly Action? _onBack;
    CanvasLayer? _layer;
    PanelContainer? _panel;
    VBoxContainer? _body;
    GridContainer? _grid;
    Label? _stats;
    Button[] _filterBtns = new Button[3];
    Label? _hint;
    int _filter; // 0=all 1=found 2=not found
    readonly List<(Item item, Button btn)> _cells = new();

    public bool Visible => _layer?.Visible == true;

    public ItemListView(ModContext ctx, ItemCatalog catalog, Action? onBack = null)
    {
        _ctx = ctx;
        _catalog = catalog;
        _onBack = onBack;
    }

    static string L(string zh, string en) => L10n.T(zh, en);

    /// <summary>Prefer the catalogue name (localised via the game's PO file), fall back to the runtime name.</summary>
    string DisplayName(Item item, string shortId)
    {
        string runtime = item.DisplayName?.Singular?.ToString() ?? shortId;
        if (_catalog.TryGet(shortId, out ItemCatalog.Entry? entry))
        {
            string fromCat = L10n.Chinese ? entry.z : entry.e;
            if (!string.IsNullOrEmpty(fromCat)) return fromCat;
        }
        return runtime;
    }

    public void Toggle()
    {
        if (!GameAccess.CurrentGame.IsSaveLoaded) { _ctx.Log(L("请先打开一个角色。", "Open a character first.")); return; }
        if (_layer == null) { Build(); Refresh(); _layer!.Visible = true; return; }
        bool show = !_layer.Visible;
        _layer.Visible = show;
        if (show) Refresh();
    }

    public void Close() { if (_layer != null) _layer.Visible = false; }

    public void RebuildOnLanguageChange()
    {
        if (_layer == null) return;
        bool visible = _layer.Visible;
        _layer.QueueFree();
        _layer = null;
        if (visible) { Build(); Refresh(); _layer!.Visible = true; }
    }

    void Build()
    {
        _layer = new CanvasLayer { Layer = 119, Name = "TimQoLItems", Visible = false };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.55f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Close(); };
        _layer.AddChild(shade);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(center);

        _panel = new PanelContainer { CustomMinimumSize = new Vector2(900, 620) };
        var box = new StyleBoxFlat { BgColor = new Color(0.08f, 0.09f, 0.11f, 0.99f), BorderColor = new Color(0.9f, 0.75f, 0.35f) };
        box.SetBorderWidthAll(2); box.SetCornerRadiusAll(8); box.SetContentMarginAll(16);
        _panel.AddThemeStyleboxOverride("panel", box);
        center.AddChild(_panel);

        _body = new VBoxContainer();
        _body.AddThemeConstantOverride("separation", 10);
        _panel.AddChild(_body);

        // header
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 12);
        var title = new Label { Text = L("物品清单", "Item Checklist") };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var langBtn = new Button { Text = L("🌐 中文", "🌐 English"), TooltipText = L("切换界面语言", "Switch language") };
        langBtn.Pressed += () => L10n.Toggle();
        head.AddChild(langBtn);
        var closeBtn = new Button { Text = _onBack != null ? L("返回主界面", "Back to Mod") : L("关闭", "Close") };
        closeBtn.Pressed += () => { Close(); _onBack?.Invoke(); };
        head.AddChild(closeBtn);
        _body.AddChild(head);

        _stats = new Label();
        _stats.AddThemeFontSizeOverride("font_size", 13);
        _stats.Modulate = new Color(0.55f, 0.85f, 0.55f);
        _body.AddChild(_stats);

        // filter row
        var filterRow = new HBoxContainer();
        filterRow.AddThemeConstantOverride("separation", 8);
        string[] labels = { L("全部", "All"), L("已获取到", "Found"), L("未获取到", "Not found") };
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var b = new Button { Text = labels[i], CustomMinimumSize = new Vector2(100, 32) };
            b.Pressed += () => { _filter = idx; Refresh(); };
            _filterBtns[i] = b;
            filterRow.AddChild(b);
        }
        _body.AddChild(filterRow);

        _hint = new Label { Text = L("点击未获取的物品图标查看获取途径。", "Click a not-found item icon to see how to obtain it.") };
        _hint.Modulate = new Color(0.7f, 0.72f, 0.78f);
        _hint.AddThemeFontSizeOverride("font_size", 11);
        _body.AddChild(_hint);

        _body.AddChild(new HSeparator());

        // scrollable grid
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 460), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _grid = new GridContainer { Columns = Columns };
        _grid.AddThemeConstantOverride("h_separation", 6);
        _grid.AddThemeConstantOverride("v_separation", 6);
        scroll.AddChild(_grid);
        _body.AddChild(scroll);

        _ctx.Tree.Root.AddChild(_layer);
    }

    void Refresh()
    {
        if (_grid == null) return;
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true }) return;

        // highlight active filter
        for (int i = 0; i < 3; i++)
            if (_filterBtns[i] != null)
                _filterBtns[i].Modulate = i == _filter ? new Color(1f, 1f, 1f) : new Color(0.7f, 0.7f, 0.7f);

        foreach (var (_, btn) in _cells) btn.QueueFree();
        _cells.Clear();

        var completion = GetCompletion(game);
        if (completion == null)
        {
            _stats!.Text = L("无法读取物品完成度组件。", "Could not read the item completion component.");
            return;
        }

        int foundCount = 0, shown = 0;
        // Enumerate all items from the game's registry.
        IEnumerable<Item> all;
        try { all = completion.ItemRegistry.GetAllObjects(); }
        catch (Exception e) { _stats!.Text = L("读取物品列表失败：", "Failed to list items: ") + e.Message; return; }

        var list = all.ToList();
        foreach (var item in list)
        {
            bool found;
            try { found = completion.IsItemFound(item); }
            catch { found = false; }
            if (found) foundCount++;

            bool pass = _filter == 0 || (_filter == 1 && found) || (_filter == 2 && !found);
            if (!pass) continue;

            var cell = new Button { CustomMinimumSize = new Vector2(CellSize, CellSize), ClipText = true };
            var vb = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            vb.AddThemeConstantOverride("separation", 2);
            var tex = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(48, 48) };
            tex.Texture = item.Icon;
            vb.AddChild(tex);
            string nm = DisplayName(item, ItemCatalog.ShortId(item.Id));
            var lbl = new Label { Text = nm, HorizontalAlignment = HorizontalAlignment.Center };
            lbl.AddThemeFontSizeOverride("font_size", 9);
            lbl.Modulate = found ? new Color(1f, 1f, 1f) : new Color(0.55f, 0.55f, 0.55f);
            vb.AddChild(lbl);
            cell.AddChild(vb);
            if (!found) cell.Modulate = new Color(0.62f, 0.62f, 0.62f);
            cell.TooltipText = nm + (found ? "  ✓" : "  ✗");
            Item captured = item;
            cell.Pressed += () => ShowDetail(captured, found);
            _grid.AddChild(cell);
            _cells.Add((item, cell));
            shown++;
        }

        _stats!.Text = L("已获取", "Found") + $" {foundCount} / {list.Count}   |   " + L("显示", "Shown") + $" {shown}";
    }

    static ItemCompletionComponent? GetCompletion(Game game)
    {
        if (game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) && entity is BankEntity bank)
            return bank.Inventory.ItemCompletion;
        return null;
    }

    void ShowDetail(Item item, bool found)
    {
        string shortId = ItemCatalog.ShortId(item.Id);
        string name = DisplayName(item, shortId);
        _catalog.TryGet(shortId, out ItemCatalog.Entry? entry);

        var modal = new CanvasLayer { Layer = 120, Name = "TimQoLItemDetail" };
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.6f), MouseFilter = Control.MouseFilterEnum.Stop };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        shade.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) modal.QueueFree(); };
        modal.AddChild(shade);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        modal.AddChild(center);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(620, 0) };
        var box = new StyleBoxFlat { BgColor = new Color(0.09f, 0.1f, 0.13f, 0.99f), BorderColor = new Color(0.9f, 0.75f, 0.35f) };
        box.SetBorderWidthAll(2); box.SetCornerRadiusAll(8); box.SetContentMarginAll(18);
        panel.AddThemeStyleboxOverride("panel", box);
        center.AddChild(panel);
        var vb = new VBoxContainer();
        vb.AddThemeConstantOverride("separation", 10);
        panel.AddChild(vb);

        var head = new HBoxContainer();
        var tex = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.FitWidthProportional, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(64, 64) };
        tex.Texture = item.Icon;
        head.AddChild(tex);
        var title = new Label { Text = name + (found ? "  ✓ " + L("已获取", "Found") : "  ✗ " + L("未获取", "Not found")) };
        title.AddThemeFontSizeOverride("font_size", 18);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(title);
        var close = new Button { Text = L("关闭", "Close") };
        close.Pressed += () => modal.QueueFree();
        head.AddChild(close);
        vb.AddChild(head);
        vb.AddChild(new HSeparator());

        bool zh = L10n.Chinese;
        string hintTitle = found ? L("物品信息 / 获取途径", "Item info / sources") : L("获取途径", "How to obtain");
        vb.AddChild(new Label { Text = hintTitle });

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
                line.AddThemeFontSizeOverride("font_size", 12);
                src.AddChild(line);
            }
            vb.AddChild(src);
        }

        var foot = new Label { Text = L("提示：途径按游戏数据整理，具体条件以游戏内为准。", "Note: sources are compiled from game data; check in-game for exact requirements.") };
        foot.Modulate = new Color(0.6f, 0.6f, 0.6f);
        foot.AddThemeFontSizeOverride("font_size", 11);
        foot.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        vb.AddChild(foot);

        _ctx.Tree.Root.AddChild(modal);
    }
}
