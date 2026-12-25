using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Characters;
using GamesByMalcs.Melvor2.Components.CombatEffects;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Localization;
using GamesByMalcs.Melvor2.Modifiers;
using Godot;
using MelvorModLoader;

namespace TimQoL;

/// <summary>
/// God mode: writes two combat stats through the game's own modifier system (the same one items,
/// prayers and pets use). Nothing is written into the save; the bonus is re-applied from the mod's
/// settings each time a character is opened. Same mechanism as the community CheatMenu's "God mode".
/// </summary>
static class GodMode
{
    sealed class Source(string name) : INamedObject
    {
        public ILocalizedString DisplayName { get; } = new LocalizedString(name);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Modifiers")]
    static extern ModifierSystem GetModifiers(Game game);

    static Game? s_game;
    static ModifierSystem? s_mods;
    static Source? s_source;
    static ModifierValues? s_values;
    static bool s_applied;

    /// <summary>Bind to the current character. Drops any bonus from a previously open character.</summary>
    public static void Bind(Game game)
    {
        if (ReferenceEquals(s_game, game)) return;
        Off();
        s_game = game;
        s_mods = GetModifiers(game);
        s_source = null;
        s_values = null;
    }

    /// <summary>Turn the bonus on or off and remember the state for Bind().</summary>
    public static void Set(bool enabled)
    {
        if (enabled) On(); else Off();
    }

    static ComponentModifierValue Component(Game game, string stat, double unit)
    {
        string json = "{\"Stat\": {\"StatsType\": \"MelvorBase:Character\", \"Name\": \"" + stat + "\"}, \"Value\": "
            + unit.ToString("R", CultureInfo.InvariantCulture)
            + ", \"LocalContext\": {\"Component\": {\"Entity\": \"MelvorBase:Combat\", \"Component\": \"Player\"}, \"FromContext\": null, \"Condition\": null, \"Scaling\": null}}";
        return new ComponentModifierValue(game.Data, JsonDocument.Parse(json).RootElement);
    }

    static void On()
    {
        Game? game = s_game;
        if (game is not { IsSaveLoaded: true }) return;
        try
        {
            s_mods ??= GetModifiers(game);
            if (s_source == null)
            {
                s_source = new Source("Tim's QoL: God mode");
                s_values = new ModifierValues(
                    new List<GlobalModifierValue>(),
                    new List<ComponentModifierValue>
                    {
                        Component(game, "AttackDamageNegationChance", 1),   // 100% chance to take no attack damage
                        Component(game, "PercentDamageTaken", -1),          // -100% damage taken
                    },
                    new List<CombatEffectModifierValue>());
            }
            if (!s_applied)
            {
                s_mods.Add(s_source, s_values!, 1);
                s_applied = true;
            }
        }
        catch (Exception e) { MelvorModLoader.Log.Write("[TimQoL] God mode ON failed: " + e.Message); }
    }

    static void Off()
    {
        if (s_mods != null && s_source != null && s_applied)
        {
            try { s_mods.Remove(s_source); }
            catch (Exception e) { MelvorModLoader.Log.Write("[TimQoL] God mode OFF failed: " + e.Message); }
        }
        s_applied = false;
    }
}

/// <summary>
/// Whole-game speed: runs extra game ticks on every physics frame while the game ticks itself,
/// using a debt accumulator so any倍率 works. Same mechanism as the community CheatMenu's "Game speed".
/// Nothing is written into the save.
/// </summary>
static class GameSpeed
{
    static GameDriver? s_driver;
    static double s_debt;
    static Game? s_game;
    static SceneTree? s_tree;
    static double s_speed = 1;

    public static double Speed => s_speed;

    public static void Bind(Game game, SceneTree tree)
    {
        s_game = game;
        s_tree = tree;
    }

    public static void Set(double speed)
    {
        s_speed = speed < 1 ? 1 : speed;
        if (s_speed <= 1) s_debt = 0;
    }

    public static void OnPhysicsFrame()
    {
        Game? game = s_game;
        if (game is not { IsSaveLoaded: true }) return;
        double speed = s_speed;
        if (speed <= 1) { s_debt = 0; return; }

        // Offline progress ticks the game on its own thread and pauses the scene tree; stay out.
        if (s_tree is { Paused: true }) { s_debt = 0; return; }

        if (s_driver == null || !GodotObject.IsInstanceValid(s_driver))
            s_driver = GameAccess.FindNode<GameDriver>();
        if (s_driver == null || !s_driver.IsPhysicsProcessing()) return;

        s_debt += speed - 1;
        if (s_debt < 1) return;
        // Frame budget: at 200x/300x a single physics frame runs 199/299 extra ticks. Cap the CPU
        // time spent on them so the UI and rendering stay responsive even with many skills running;
        // any leftover debt is dropped instead of snowballing into the next frame.
        const long BudgetMs = 10;
        const int MaxTicks = 320;
        double budget = BudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int done = 0;
        try
        {
            while (s_debt >= 1 && done < MaxTicks)
            {
                game.PropagateTick();
                s_debt -= 1;
                done++;
                if ((done & 3) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() - started > budget)
                {
                    s_debt = 0;
                    break;
                }
            }
        }
        catch (Exception e)
        {
            s_debt = 0;
            MelvorModLoader.Log.Write("[TimQoL] Game speed tick failed: " + e.Message);
        }
    }
}

/// <summary>
/// Full health: keeps the player's current HP equal to the character's own (modifier-adjusted) Max HP,
/// using the game's CharacterHealth.Set API. No food consumption, no scripted timer, no save edits.
/// </summary>
static class FullHealth
{
    static ICharacterHealth? s_health;
    static bool s_enabled;
    static bool s_warned;

    public static double Max => s_health?.Max ?? 0;

    public static void Bind(Game game)
    {
        s_health = null;
        s_warned = false;
        if (!game.Entities.TryGetObjectById("MelvorBase:Combat", out GameEntity? combat)) return;
        foreach (var component in combat.Components.Values)
        {
            if (component.GetType().Name != "PlayerComponent") continue;
            object? health = component.GetType().GetProperty("Health")?.GetValue(component);
            if (health is ICharacterHealth typed) { s_health = typed; break; }
        }
    }

    public static void Set(bool enabled)
    {
        s_enabled = enabled;
        if (enabled) Tick();
    }

    public static void Tick()
    {
        if (!s_enabled) return;
        try
        {
            ICharacterHealth? health = s_health;
            if (health is { IsFull: false }) health.Set(health.Max);
        }
        catch (Exception e)
        {
            if (!s_warned)
            {
                s_warned = true;
                MelvorModLoader.Log.Write("[TimQoL] Full health failed: " + e.Message);
            }
        }
    }
}

/// <summary>
/// Combat boost: a bundle of offensive/defensive stats applied through the game's own modifier
/// system (the same mechanism as God mode and as equipment/prayers). Nothing is written into the
/// save; the bonus is re-applied from settings each time a character is opened. Toggleable.
/// </summary>
static class StatBoost
{
    sealed class Source(string name) : INamedObject
    {
        public ILocalizedString DisplayName { get; } = new LocalizedString(name);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Modifiers")]
    static extern ModifierSystem GetModifiers(Game game);

    static Game? s_game;
    static ModifierSystem? s_mods;
    static Source? s_source;
    static ModifierValues? s_values;
    static bool s_applied;

    // (stat name, unit value) — generous but bounded. Stat names come from the game's
    // CharacterStats; ComponentModifierValue resolves them against the Player component.
    static readonly (string, double)[] Boosts =
    {
        ("PercentDamageDealt", 10000),       // +10000% damage dealt
        ("FlatMaxHit", 200000),              // +200000 flat max hit
        ("PercentAccuracyRating", 10000),    // +10000% accuracy (FlatAccuracyRating does not exist)
        ("FlatMaxHitpoints", 200000),        // +200000 max HP
        ("FlatCriticalHitChance", 1),        // +100% crit chance
        ("FlatCriticalHitMultiplier", 200),  // +200x crit multiplier
        ("FlatProtectionRating", 200000),    // +200000 protection (FlatArmour does not exist)
        ("FlatMinHit", 100000),              // +100000 min hit
        ("PercentAttackInterval", -0.9),     // -90% attack interval (faster)
    };

    public static void Bind(Game game)
    {
        if (ReferenceEquals(s_game, game)) return;
        Off();
        s_game = game;
        s_mods = GetModifiers(game);
        s_source = null;
        s_values = null;
    }

    public static void Set(bool enabled) { if (enabled) On(); else Off(); }

    static ComponentModifierValue Component(Game game, string stat, double unit)
    {
        string json = "{\"Stat\": {\"StatsType\": \"MelvorBase:Character\", \"Name\": \"" + stat + "\"}, \"Value\": "
            + unit.ToString("R", CultureInfo.InvariantCulture)
            + ", \"LocalContext\": {\"Component\": {\"Entity\": \"MelvorBase:Combat\", \"Component\": \"Player\"}, \"FromContext\": null, \"Condition\": null, \"Scaling\": null}}";
        return new ComponentModifierValue(game.Data, JsonDocument.Parse(json).RootElement);
    }

    static void On()
    {
        Game? game = s_game;
        if (game is not { IsSaveLoaded: true }) return;
        try
        {
            s_mods ??= GetModifiers(game);
            if (s_source == null)
            {
                s_source = new Source("Tim's QoL: Combat boost");
                var comps = new List<ComponentModifierValue>();
                foreach ((string stat, double value) in Boosts) comps.Add(Component(game, stat, value));
                s_values = new ModifierValues(new List<GlobalModifierValue>(), comps, new List<CombatEffectModifierValue>());
            }
            if (!s_applied)
            {
                s_mods.Add(s_source, s_values!, 1);
                s_applied = true;
            }
        }
        catch (Exception e) { MelvorModLoader.Log.Write("[TimQoL] Combat boost ON failed: " + e.Message); }
    }

    static void Off()
    {
        if (s_mods != null && s_source != null && s_applied)
        {
            try { s_mods.Remove(s_source); }
            catch (Exception e) { MelvorModLoader.Log.Write("[TimQoL] Combat boost OFF failed: " + e.Message); }
        }
        s_applied = false;
    }
}
