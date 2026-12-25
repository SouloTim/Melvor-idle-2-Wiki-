using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Linq;

namespace TimQoL;

/// <summary>
/// Read-only item catalogue (id -> name + acquisition hints) generated from the game's
/// MelvorBase.json data package. Lives beside the mod DLL as item_catalog.json.
/// </summary>
public sealed class ItemCatalog
{
    public sealed class Hint
    {
        public string z { get; set; } = "";
        public string e { get; set; } = "";
    }
    public sealed class Entry
    {
        public string z { get; set; } = "";
        public string e { get; set; } = "";
        public List<Hint> s { get; set; } = new();
    }
    private sealed class Root
    {
        public Dictionary<string, Entry> items { get; set; } = new();
        public int count { get; set; }
    }

    readonly Dictionary<string, Entry> _items = new(StringComparer.OrdinalIgnoreCase);
    public int Count => _items.Count;
    public bool Loaded { get; private set; }

    public static ItemCatalog Load(string path)
    {
        var c = new ItemCatalog();
        try
        {
            if (!File.Exists(path)) return c;
            var root = JsonSerializer.Deserialize<Root>(File.ReadAllText(path));
            if (root?.items != null)
                foreach (var kv in root.items) c._items[kv.Key] = kv.Value;
            c.Loaded = c._items.Count > 0;
        }
        catch { }
        return c;
    }

    /// <summary>Short id is the part after ':' in the game's full id (e.g. "MelvorBase:Stone" -> "Stone").</summary>
    public static string ShortId(string fullId)
    {
        int i = fullId.IndexOf(':');
        return i >= 0 ? fullId[(i + 1)..] : fullId;
    }

    public bool TryGet(string shortId, out Entry entry) => _items.TryGetValue(shortId, out entry!);
}
