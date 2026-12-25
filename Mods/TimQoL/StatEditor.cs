using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.CombatEffects;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Localization;
using GamesByMalcs.Melvor2.Modifiers;
using MelvorModLoader;

namespace TimQoL;

/// <summary>
/// Editable character combat stats. Values are persisted per character in settings.json and
/// re-applied through the game's own modifier system whenever that character is opened, so the
/// effect is permanent across sessions without touching the save binary. These stats are derived
/// at runtime (PlayerCombatStats in the save is empty), so there is no save field to write.
/// </summary>
static class StatEditor
{
    // (stat, zh, en, isPercent). Names verified against MelvorBase.json's
    // ComponentModifierDescriptions where StatsType == MelvorBase:Character.
    // isPercent: the input is a percentage (50 = 50%); internally divided by 100.
    public static readonly (string stat, string zh, string en, bool pct)[] Catalog =
    {
        ("FlatMinHit",                "最小伤害",   "Min Hit",           false),
        ("FlatMaxHit",                "最大伤害",   "Max Hit",           false),
        ("PercentAccuracyRating",     "精准值",     "Accuracy",          true),
        ("FlatPowerRating",           "战力",       "Power Rating",      false),
        ("PercentDamageDealt",        "造成伤害",   "Damage Dealt",      true),
        ("PercentDamageTaken",        "受到伤害",   "Damage Taken",      true),
        ("FlatEvasionRating",         "躲避值",     "Evasion Rating",    false),
        ("FlatProtectionRating",      "防护",       "Protection Rating", false),
        ("AttackDamageNegationChance", "免伤几率",  "Damage Negation",   true),
        ("PercentAttackInterval",     "回合周期",   "Turn Interval",     true),
        ("FlatMaxHitpoints",          "最大生命",   "Max Hitpoints",     false),
        ("FlatCriticalHitChance",     "暴击几率",   "Crit Chance",       true),
        ("FlatCriticalHitMultiplier", "暴击伤害",   "Crit Multiplier",   false),
        ("PercentAttackReflect",      "攻击反射",   "Attack Reflect",    true),
        ("FlatLight",                 "光明",       "Light",             false),
        ("PercentDarkness",           "黑暗",       "Darkness",          true),
        ("FlatCombatLevel",           "战斗等级",   "Combat Level",      false),
        ("DoubleWardDamageChance",    "双倍Ward伤害", "Double Ward Dmg", true),
        ("MinHitBasedOnMaxHit",       "最小伤害占比", "Min Hit from Max", true),
    };

    // "lower is better" stats: max-out means a large negative percentage.
    public static bool IsLowerBetter(string stat) =>
        stat == "PercentDamageTaken" || stat == "PercentAttackInterval";

    sealed class Source(string name) : INamedObject
    {
        public ILocalizedString DisplayName { get; } = new LocalizedString(name);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Modifiers")]
    static extern ModifierSystem GetModifiers(Game game);

    static Game? s_game;
    static ModifierSystem? s_mods;
    static Source? s_source;
    static bool s_applied;

    public static void Bind(Game game)
    {
        if (ReferenceEquals(s_game, game)) return;
        Off();
        s_game = game;
        s_mods = GetModifiers(game);
    }

    static ComponentModifierValue Component(Game game, string stat, double unit)
    {
        string json = "{\"Stat\": {\"StatsType\": \"MelvorBase:Character\", \"Name\": \"" + stat + "\"}, \"Value\": "
            + unit.ToString("R", CultureInfo.InvariantCulture)
            + ", \"LocalContext\": {\"Component\": {\"Entity\": \"MelvorBase:Combat\", \"Component\": \"Player\"}, \"FromContext\": null, \"Condition\": null, \"Scaling\": null}}";
        return new ComponentModifierValue(game.Data, JsonDocument.Parse(json).RootElement);
    }

    /// <summary>Rebuild and apply the full set of stat modifiers from the given values.</summary>
    public static void Apply(Dictionary<string, double> values)
    {
        Game? game = s_game;
        if (game is not { IsSaveLoaded: true }) return;
        Off();
        try
        {
            s_mods ??= GetModifiers(game);
            var comps = new List<ComponentModifierValue>();
            var ok = new List<string>();
            foreach (var (stat, _, _, pct) in Catalog)
            {
                if (!values.TryGetValue(stat, out double raw) || Math.Abs(raw) < 1e-12) continue;
                double unit = pct ? raw / 100.0 : raw;
                try
                {
                    comps.Add(Component(game, stat, unit));
                    ok.Add(stat);
                }
                catch (Exception e) { Log.Write("[TimQoL] 属性 " + stat + " 跳过: " + e.Message); }
            }
            if (comps.Count == 0) return;
            s_source = new Source("Tim's QoL: Stat editor");
            var valuesObj = new ModifierValues(
                new List<GlobalModifierValue>(),
                comps,
                new List<CombatEffectModifierValue>());
            s_mods.Add(s_source, valuesObj, 1);
            s_applied = true;
            Log.Write("[TimQoL] 属性修改已应用 " + comps.Count + " 项: " + string.Join(", ", ok));
        }
        catch (Exception e) { Log.Write("[TimQoL] 属性修改应用失败: " + e.Message); }
    }

    public static void Off()
    {
        if (s_mods != null && s_source != null && s_applied)
        {
            try { s_mods.Remove(s_source); }
            catch (Exception e) { Log.Write("[TimQoL] 属性修改移除失败: " + e.Message); }
        }
        s_applied = false;
        s_source = null;
    }
}
