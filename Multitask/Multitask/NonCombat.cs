using System;
using System.Collections.Generic;
using System.Linq;
using ActionQueue;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.ItemCompletion;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;
using MelvorModLoader;

namespace Multitask;

/// <summary>
/// One-click launcher for the 15 non-combat skills the action queue supports. It starts each
/// skill through the game's own action code (Targets.StartBeside), so the game's ActionStarted
/// event fires and Multitask keeps every one of them running in its own slot. StartAll opens
/// enough extra slots first so starting the next skill never pushes the previous one out.
/// Agriculture and Ranching are excluded: they have no standard ActionComponent (Ranching has
/// its own auto-pet/repair feature, Agriculture has no auto action yet).
/// </summary>
public static class NonCombat
{
    /// <summary>The 15 auto-runnable non-combat skills, in four-column display order. Id is the entity id's suffix.</summary>
    public static readonly (string Id, string Zh, string En)[] Skills =
    {
        ("Woodcutting",  "伐木",     "Woodcutting"),
        ("Firemaking",   "生火",     "Firemaking"),
        ("Fishing",      "钓鱼",     "Fishing"),
        ("Cooking",      "烹饪",     "Cooking"),
        ("Mining",       "采矿",     "Mining"),
        ("Smithing",     "锻造",     "Smithing"),
        ("Fletching",    "弓匠",     "Fletching"),
        ("Crafting",     "制造",     "Crafting"),
        ("Runecrafting", "符文制造", "Runecrafting"),
        ("Beastcrafting","猎物加工", "Beastcrafting"),
        ("Herblore",     "草药学",   "Herblore"),
        ("Thieving",     "偷窃",     "Thieving"),
        ("Agility",      "敏捷",     "Agility"),
        ("Astrology",    "星象学",   "Astrology"),
        ("Hunting",      "狩猎",     "Hunting"),
    };

    public static Action<string> Log { get; set; } = _ => { };

    /// <summary>Find the entity/action for a skill by its id suffix.</summary>
    public static (GameEntity Entity, ActionComponent Action)? FindAction(Game game, string shortId)
    {
        foreach (var (entity, action) in Targets.Skills(game))
            if (entity.Id.EndsWith(":" + shortId, StringComparison.OrdinalIgnoreCase))
                return (entity, action);
        return null;
    }

    static (GameEntity Entity, ActionComponent Action)? Find(Game game, string shortId) => FindAction(game, shortId);

    /// <summary>The game's own item-completion component (the source the completion log uses).</summary>
    public static ItemCompletionComponent? GetCompletion(Game game)
    {
        if (game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? e) && e is BankEntity bank)
            return bank.Inventory.ItemCompletion;
        return null;
    }

    static bool IsRunning(Game game, string shortId)
    {
        var found = FindAction(game, shortId);
        return found != null && found.Value.Action.IsStarted;
    }

    /// <summary>
    /// Start one skill. Keeps its current target when one is set; otherwise tries every target the game
    /// currently allows until one actually starts (the first allowed recipe may still lack materials).
    /// </summary>
    public static string StartOne(Game game, string shortId)
    {
        var found = Find(game, shortId);
        if (found == null) return shortId + ": " + L10n.T("技能不存在", "skill not found");
        var action = found.Value.Action;
        try
        {
            var targets = new List<Target>();
            Target? current = Targets.Current(action);
            if (current != null) targets.Add(current);
            foreach (var t in Targets.All(action))
                if (!targets.Any(c => c.Id == t.Id && c.Extra == t.Extra)) targets.Add(t);

            string lastProblem = L10n.T("无可用目标", "no available target");
            foreach (var target in targets)
            {
                if (!Targets.CanStart(action, target, out string why)) { lastProblem = why; continue; }
                if (Targets.StartBeside(game, action, target, out string problem) && action.IsStarted)
                    return shortId + ": " + L10n.T("已启动", "started");
                lastProblem = string.IsNullOrEmpty(problem) ? L10n.T("无法启动", "could not start") : problem;
            }
            return shortId + ": " + lastProblem;
        }
        catch (Exception e) { return shortId + ": " + e.Message; }
    }

    /// <summary>
    /// Open all extra slots and start all 15 non-combat skills, with a second pass for anything
    /// that did not stick on the first pass. Returns (actually running count, per-skill messages).
    /// </summary>
    public static (int Started, string[] Messages) StartAll(Game game)
    {
        if (Slots.Extra < Slots.Count) Slots.SetExtra(Slots.Count);
        var messages = new string[Skills.Length];
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < Skills.Length; i++)
            {
                var s = Skills[i];
                if (IsRunning(game, s.Id))
                {
                    messages[i] = s.Zh + ": " + L10n.T("已在运行", "already running");
                    continue;
                }
                messages[i] = StartOne(game, s.Id);
            }
            if (Skills.All(s => IsRunning(game, s.Id))) break;
        }
        int started = Skills.Count(s => IsRunning(game, s.Id));
        Log(L10n.T($"非战斗功能：实际运行 {started}/{Skills.Length} 个技能。", $"Non-combat: {started}/{Skills.Length} skills running.") + " " + string.Join(" | ", messages));
        return (started, messages.ToArray());
    }

    /// <summary>Stop the 11 non-combat skills that are currently running. Returns (stopped count, messages).</summary>
    public static (int Stopped, string[] Messages) StopAll(Game game)
    {
        int stopped = 0;
        var messages = new List<string>();
        foreach (var s in Skills)
        {
            var found = FindAction(game, s.Id);
            if (found == null) continue;
            var action = found.Value.Action;
            try
            {
                // Drop from the multitask list first, otherwise Slots.Restore may auto-restart it.
                string suffix = ":" + s.Id;
                for (int i = Slots.Recent.Count - 1; i >= 0; i--)
                    if (Slots.Recent[i].Entity.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        Slots.Drop(i);
                bool wasRunning = action.IsStarted;
                if (wasRunning && !action.TryStop(force: true))
                    messages.Add(s.Zh + ": " + L10n.T("无法停止", "could not stop"));
                else
                {
                    if (wasRunning) stopped++;
                    messages.Add(s.Zh + ": " + L10n.T("已停止", "stopped"));
                }
            }
            catch (Exception e) { messages.Add(s.Zh + ": " + e.Message); }
        }
        Log(L10n.T($"非战斗功能：已停止 {stopped} 个技能，已从多开列表移除。", $"Non-combat: stopped {stopped} skills and removed them from the multitask list.") + " " + string.Join(" | ", messages));
        return (stopped, messages.ToArray());
    }

}
