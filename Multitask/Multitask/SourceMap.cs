using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Multitask;

/// <summary>
/// Reverse map from an item (short id) to every non-crafting source that can produce it,
/// generated at build time from the game's MelvorBase.json: combat drops (with the area the
/// monster lives in), thieving recipes, hunting animals, shop purchases and item upgrades.
/// Sources are pre-sorted (guaranteed/fixed drops first, then by drop weight) so the first
/// usable one is the quickest to obtain. Lives beside the mod as TimQoL/source_map.json.
/// </summary>
public sealed class SourceMap
{
    /// <summary>One way to obtain an item. k = combat|thief|hunt|shop|upgrade, id = target id,
    /// area = combat area id (combat only), w = weight (sort key), fixed = guaranteed drop.</summary>
    public sealed class Source
    {
        public string k { get; set; } = "";
        public string id { get; set; } = "";
        public string area { get; set; } = "";
        public int w { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("fixed")]
        public bool fixedDrop { get; set; }

        public bool IsCombat => k == "combat";
        public bool IsThief => k == "thief";
        public bool IsHunt => k == "hunt";
        public bool IsShop => k == "shop";
        public bool IsUpgrade => k == "upgrade";
    }

    private sealed class Root
    {
        public Dictionary<string, List<Source>> items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly Dictionary<string, List<Source>> _items;
    public int Count => _items.Count;
    public bool Loaded { get; private set; }

    public SourceMap(string path)
    {
        _items = new Dictionary<string, List<Source>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return;
            var root = JsonSerializer.Deserialize<Root>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (root?.items != null)
                foreach (var kv in root.items)
                    _items[kv.Key] = kv.Value ?? new List<Source>();
            Loaded = _items.Count > 0;
        }
        catch { }
    }

    /// <summary>Sources for an item, already sorted best-first. Empty when the item has no
    /// non-crafting source (or when the map is not loaded).</summary>
    public IReadOnlyList<Source> Get(string shortId) =>
        _items.TryGetValue(shortId, out var list) ? list : Array.Empty<Source>();

    public static string ShortId(string fullId)
    {
        int i = fullId.IndexOf(':');
        return i >= 0 ? fullId[(i + 1)..] : fullId;
    }
}
