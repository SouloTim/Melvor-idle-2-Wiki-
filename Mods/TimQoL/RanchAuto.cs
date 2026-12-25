using System;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Ranching;

namespace TimQoL;

/// <summary>
/// Ranching automation: calls the game's own "Pet All Animals" and "Repair All Enclosures"
/// actions on a timer. Both game methods already guard internally:
///   - only purchased lands / active enclosures are considered
///   - PetAllAnimals only pets animals with WantsPets
///   - RepairAllEnclosures only repairs enclosures with Maintenance &lt; 1.0 and only if
///     the repair transaction is affordable (ActiveRanchingEnclosure.Repair returns early
///     when Maintenance >= 1.0 or the player cannot pay).
/// So calling them repeatedly never wastes materials; nothing is written into the save directly.
/// </summary>
public static class RanchAuto
{
    static RanchingPassiveComponent? _passive;

    /// <summary>Bind to the loaded character's Ranching passive component.</summary>
    public static void Bind(Game game)
    {
        _passive = null;
        try
        {
            var re = game.Entities.GetAllObjects().OfType<RanchingEntity>().FirstOrDefault();
            _passive = re?.Passive;
        }
        catch { }
    }

    public static void Clear() => _passive = null;

    /// <summary>True when bound to a ranching component.</summary>
    public static bool Ready => _passive != null;

    /// <summary>Number of animals currently wanting pets (for UI status).</summary>
    public static int AnimalsWantingPets
    {
        get { try { return _passive?.GetAnimalsRequiringPets() ?? 0; } catch { return 0; } }
    }

    /// <summary>Run one automation pass. Safe to call every frame.</summary>
    public static void Run()
    {
        var p = _passive;
        if (p == null) return;
        try { p.PetAllAnimals(); } catch { }
        try { p.RepairAllEnclosures(); } catch { }
    }
}
