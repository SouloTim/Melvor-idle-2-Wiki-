using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;

namespace TimQoL;

/// <summary>
/// Adds only undiscovered items through the game's own DebugMenu path:
///   bank.Inventory.AddQuantity(item, 1, AddItemFlags.Found)
/// This is the same call used by DebugMenu.AllItemsButtonPressedHandler / SpecificItemButtonPressedHandler,
/// so the game itself registers the item in ItemFoundStatistic (completion panel) and keeps
/// Bank.Statistics consistent. No quests, enemies, dungeons, skills or levels are touched.
/// </summary>
public static class FoundInjector
{
    public sealed class Result
    {
        public int Candidates;
        public int Added;
        public int Failed;
        public readonly List<string> AddedIds = new();
        public readonly List<string> FailedIds = new();
        public readonly List<string> Errors = new();
    }

    static readonly PropertyInfo? IgnoreCompletionProp =
        typeof(Item).GetProperty("IgnoreCompletion", BindingFlags.Public | BindingFlags.Instance);

    public static ItemCompletionComponent? GetCompletion(Game game)
    {
        if (game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) && entity is BankEntity bank)
            return bank.Inventory.ItemCompletion;
        return null;
    }

    public static int CountMissing(Game game)
    {
        var completion = GetCompletion(game);
        if (completion == null) return -1;
        try
        {
            int n = 0;
            foreach (var item in completion.ItemRegistry.GetAllObjects())
            {
                if (IsIgnored(item)) continue;
                try { if (!completion.IsItemFound(item)) n++; }
                catch { }
            }
            return n;
        }
        catch { return -1; }
    }

    static bool IsIgnored(Item item)
    {
        if (IgnoreCompletionProp == null) return false;
        try { return IgnoreCompletionProp.GetValue(item) is true; }
        catch { return false; }
    }

    public static Result Run(Game game)
    {
        var rep = new Result();
        if (!game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? entity) || entity is not BankEntity bank)
        {
            rep.Errors.Add("bank-entity-not-found");
            return rep;
        }

        var completion = bank.Inventory.ItemCompletion;
        if (completion == null) { rep.Errors.Add("item-completion-null"); return rep; }

        List<Item> all;
        try { all = completion.ItemRegistry.GetAllObjects().ToList(); }
        catch (Exception e) { rep.Errors.Add("enumerate:" + e.Message); return rep; }

        foreach (var item in all)
        {
            if (IsIgnored(item)) continue;
            bool found;
            try { found = completion.IsItemFound(item); }
            catch { continue; }
            if (found) continue;

            rep.Candidates++;
            string id = item.Id ?? item.GetType().Name;
            try
            {
                // AddItemFlags.Found == 1: credits the item in ItemFoundStatistic as well as adding to bank.
                int added = bank.Inventory.AddQuantity(item, 1, AddItemFlags.Found);
                bool nowFound = completion.IsItemFound(item);
                if (nowFound)
                {
                    rep.Added++;
                    rep.AddedIds.Add(id);
                }
                else
                {
                    rep.Failed++;
                    rep.FailedIds.Add(id);
                    rep.Errors.Add($"not-found-after-add:{id} (AddQuantity={added})");
                }
            }
            catch (Exception e)
            {
                rep.Failed++;
                rep.FailedIds.Add(id);
                if (rep.Errors.Count < 20) rep.Errors.Add($"add:{id}:{e.GetType().Name}:{e.Message}");
            }
        }
        return rep;
    }
}
