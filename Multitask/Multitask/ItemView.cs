using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ActionQueue;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using GamesByMalcs.Melvor2.Data.Items;
using MelvorModLoader;
using TimQoL;

namespace Multitask;

/// <summary>
/// Unified read-only data model for the single "Item Overview" window.
///
/// It replaces the three overlapping item lists (ItemListView / RecipeChecklist /
/// CompletionChecklist) with ONE ItemView per game item, carrying everything those
/// three windows each computed separately:
///   - Found state, from the game's own ItemCompletionComponent (same source as the in-game completion log)
///   - Localised display name + acquisition hints, from item_catalog.json
///   - A best-first list of obtain plans (craft / combat / thief / hunt / shop / upgrade)
///   - A three-tier status: 0 = found (green), 1 = obtainable (amber), 2 = hint only (grey)
///
/// This file is data-only: no Godot UI types here, so the model and its filters can be
/// built and verified headlessly. The window layer consumes ItemViewRepository.Items and
/// the Filter()/Sort() helpers; it never re-reads the completion component or the maps.
/// </summary>
public sealed class ItemView
{
    public const string KindCraft = "craft";
    public const string KindCombat = "combat";
    public const string KindThief = "thief";
    public const string KindHunt = "hunt";
    public const string KindShop = "shop";
    public const string KindUpgrade = "upgrade";

    /// <summary>One way to obtain an item. Exactly one of (Action,Target) or Source is set.</summary>
    public sealed class Plan
    {
        public string Kind = "";          // craft | combat | thief | hunt | shop | upgrade
        public string SkillId = "";       // entity id suffix for a craft plan
        public ActionComponent? Action;   // action to start (craft/combat/thief/hunt)
        public Target? Target;            // target to start (craft/combat/thief/hunt)
        public SourceMap.Source? Source;  // raw source (shop/upgrade)
        public bool Farm => Kind is KindCombat or KindThief or KindHunt;
        public bool Mark => Kind is KindShop or KindUpgrade;
    }

    public Item Item = null!;
    public string Id = "";                // full game id (MelvorBase:...)
    public string ShortId = "";
    public string DisplayName = "";
    public bool Found;
    public IReadOnlyList<ItemCatalog.Hint> Hints = Array.Empty<ItemCatalog.Hint>();

    /// <summary>Best-first obtain plans. Empty when the item has no automatable source.</summary>
    public List<Plan> Plans = new();

    public bool CanAuto => Plans.Count > 0;
    public bool IsCraftable => Plans.Any(p => p.Kind == KindCraft);
    public bool IsFarmable => Plans.Any(p => p.Farm);
    public bool IsMarkable => Plans.Any(p => p.Mark);

    /// <summary>0 = found (green) / 1 = obtainable (amber) / 2 = hint only (grey).</summary>
    public int Tier => Found ? 0 : (CanAuto ? 1 : 2);

    /// <summary>All source kinds, used by the source filter.</summary>
    public IEnumerable<string> Kinds => Plans.Select(p => p.Kind).Distinct();

    /// <summary>All skill ids this item can be crafted through, used by the skill filter.</summary>
    public IEnumerable<string> SkillIds => Plans.Where(p => p.Kind == KindCraft).Select(p => p.SkillId).Distinct();
}

/// <summary>
/// Builds the single ItemView list from the game's completion component plus the two
/// generated data files. One Build() per character entry; the window only reads Items.
/// </summary>
public sealed class ItemViewRepository
{
    readonly Game _game;
    readonly ItemCompletionComponent _completion;
    readonly ItemCatalog _catalog;
    readonly SourceMap _source;

    // Items flagged IgnoreCompletion are excluded by the game's own completion panel
    // (17 of 1,811 in 0.11.9 -> 1,794 counted). Match that denominator exactly.
    static readonly PropertyInfo? IgnoreCompletionProp =
        typeof(Item).GetProperty("IgnoreCompletion", BindingFlags.Public | BindingFlags.Instance);

    static bool IsIgnored(Item item)
    {
        if (IgnoreCompletionProp == null) return false;
        try { return IgnoreCompletionProp.GetValue(item) is true; }
        catch { return false; }
    }

    public readonly List<ItemView> Items = new();
    public int Total => Items.Count;
    public int FoundCount => Items.Count(i => i.Found);
    public int GreenCount => Items.Count(i => i.Tier == 0);
    public int AmberCount => Items.Count(i => i.Tier == 1);
    public int GreyCount => Items.Count(i => i.Tier == 2);
    public bool Built { get; private set; }
    public string? LastError { get; private set; }

    public ItemViewRepository(Game game, ItemCompletionComponent completion, ItemCatalog catalog, SourceMap source)
    {
        _game = game;
        _completion = completion;
        _catalog = catalog;
        _source = source;
    }

    static string L(string zh, string en) => L10n.T(zh, en);

    /// <summary>Rebuild every item view. Returns false (with LastError) if the registry cannot be read.</summary>
    public bool Build()
    {
        Items.Clear();
        Built = false;
        LastError = null;

        IEnumerable<Item> all;
        try { all = _completion.ItemRegistry.GetAllObjects(); }
        catch (Exception e) { LastError = L("读取物品列表失败：", "Failed to list items: ") + e.Message; return false; }

        // 1) craft plans: one per main product of each non-combat skill action.
        var craftMap = new Dictionary<string, ItemView.Plan>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shortId, action) in ResolveSkillActions())
        {
            List<Target> targets;
            try { targets = Targets.All(action); } catch { continue; }
            foreach (var t in targets)
            {
                Item? product = null;
                try { product = Targets.Product(action, t); } catch { }
                if (product == null || string.IsNullOrEmpty(product.Id)) continue;
                if (!craftMap.ContainsKey(product.Id))
                    craftMap[product.Id] = new ItemView.Plan { Kind = ItemView.KindCraft, SkillId = shortId, Action = action, Target = t };
            }
        }

        // 2) action components for the non-craft obtain kinds.
        var combat = FindBySuffix("Combat");
        var thieving = FindBySuffix("Thieving");
        var hunting = FindBySuffix("Hunting");

        // 3) one ItemView per registry item.
        foreach (var item in all)
        {
            if (item == null || string.IsNullOrEmpty(item.Id)) continue;
            if (IsIgnored(item)) continue;
            string id = item.Id;
            string shortId = ItemCatalog.ShortId(id);

            bool found = false;
            try { found = _completion.IsItemFound(item); } catch { }

            var view = new ItemView
            {
                Item = item,
                Id = id,
                ShortId = shortId,
                DisplayName = DisplayNameOf(item, shortId),
                Found = found,
            };
            if (_catalog.TryGet(shortId, out ItemCatalog.Entry? entry)) view.Hints = entry.s ?? new List<ItemCatalog.Hint>();

            // deterministic craft first
            if (craftMap.TryGetValue(id, out var craft)) view.Plans.Add(craft);
            // then non-craft sources, best-first from the pre-sorted map
            foreach (var s in _source.Get(shortId))
            {
                if (s.IsCombat && combat != null) view.Plans.Add(MakePlan(ItemView.KindCombat, combat, s));
                else if (s.IsThief && thieving != null) view.Plans.Add(MakePlan(ItemView.KindThief, thieving, s));
                else if (s.IsHunt && hunting != null) view.Plans.Add(MakePlan(ItemView.KindHunt, hunting, s));
                else if (s.IsShop || s.IsUpgrade) view.Plans.Add(new ItemView.Plan { Kind = s.k, Source = s });
            }
            Items.Add(view);
        }

        Built = true;
        return true;
    }

    /// <summary>Live check against the game's completion component (used by the auto-chain poll).</summary>
    public bool IsFound(ItemView view)
    {
        try { return _completion.IsItemFound(view.Item); } catch { return false; }
    }

    /// <summary>Refresh the Found flag for every view in place (called after an obtain action completes).</summary>
    public void RefreshFound()
    {
        foreach (var v in Items)
        {
            try { v.Found = _completion.IsItemFound(v.Item); } catch { }
        }
    }

    public void MarkFound(ItemView view)
    {
        try { _completion.ItemFound.SetValue(view.Item, 1.0); view.Found = true; } catch { }
    }

    IEnumerable<(string ShortId, ActionComponent Action)> ResolveSkillActions()
    {
        foreach (var (shortId, _, _) in NonCombat.Skills)
        {
            var f = NonCombat.FindAction(_game, shortId);
            if (f != null) yield return (shortId, f.Value.Action);
        }
    }

    ActionComponent? FindBySuffix(string suffix) =>
        Targets.Skills(_game).FirstOrDefault(s => s.Entity.Id.EndsWith(":" + suffix, StringComparison.OrdinalIgnoreCase)).Action;

    ItemView.Plan MakePlan(string kind, ActionComponent action, SourceMap.Source s)
    {
        List<Target> targets;
        try { targets = Targets.All(action); } catch { targets = new List<Target>(); }
        var t = targets.FirstOrDefault(x => string.Equals(x.Id, s.id, StringComparison.OrdinalIgnoreCase)
                                            && (string.IsNullOrEmpty(s.area) || string.Equals(x.Extra, s.area, StringComparison.OrdinalIgnoreCase)))
                ?? targets.FirstOrDefault(x => string.Equals(x.Id, s.id, StringComparison.OrdinalIgnoreCase));
        return t == null ? new ItemView.Plan() : new ItemView.Plan { Kind = kind, Action = action, Target = t };
    }

    string DisplayNameOf(Item item, string shortId)
    {
        string runtime = item.DisplayName?.Singular?.ToString() ?? shortId;
        if (_catalog.TryGet(shortId, out ItemCatalog.Entry? entry))
        {
            string fromCat = L10n.Chinese ? entry.z : entry.e;
            if (!string.IsNullOrEmpty(fromCat)) return fromCat;
        }
        return runtime;
    }

    // ---- filtering / sorting (data only; no UI) ----

    public enum StatusFilter { All, Found, NotFound, Obtainable }

    /// <summary>Apply status / skill / source dimensions. An empty skill or kind means "all".</summary>
    public List<ItemView> Filter(StatusFilter status = StatusFilter.All, string skillId = "", string kind = "")
    {
        if (!Built) return new List<ItemView>();
        var q = Items.AsEnumerable();
        q = status switch
        {
            StatusFilter.Found => q.Where(i => i.Found),
            StatusFilter.NotFound => q.Where(i => !i.Found),
            StatusFilter.Obtainable => q.Where(i => !i.Found && i.CanAuto),
            _ => q,
        };
        if (!string.IsNullOrEmpty(skillId)) q = q.Where(i => i.SkillIds.Contains(skillId, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(kind)) q = q.Where(i => i.Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase));
        return q.ToList();
    }

    /// <summary>Default order: obtainable-not-found first, then hint-only, then found; alpha within tier.</summary>
    public static List<ItemView> SortDefault(IEnumerable<ItemView> source) =>
        source.OrderBy(i => i.Tier == 1 ? 0 : i.Tier == 2 ? 1 : 2)
              .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
              .ToList();

    /// <summary>Short, localised status label for the detail panel.</summary>
    public static string KindLabel(string kind) => kind switch
    {
        ItemView.KindCraft => L("制作 / 采集", "Craft / gather"),
        ItemView.KindCombat => L("战斗掉落", "Combat drop"),
        ItemView.KindThief => L("偷窃", "Thieving"),
        ItemView.KindHunt => L("狩猎", "Hunting"),
        ItemView.KindShop => L("商店购买", "Shop purchase"),
        ItemView.KindUpgrade => L("物品升级", "Item upgrade"),
        _ => kind,
    };
}
