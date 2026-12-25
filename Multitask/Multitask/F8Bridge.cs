using System;
using System.IO;
using GamesByMalcs.Melvor2;
using Godot;
using MelvorModLoader;
using TimQoL;

namespace Multitask;

/// <summary>
/// Reflection-facing bridge. TimQoL's unified F8 panel lives in a different assembly (the two
/// mods cannot reference each other: ItemCatalog.cs is link-compiled into both). TimQoL calls
/// these static methods through reflection, passing only Godot/game framework types, so no
/// cross-assembly type is ever exposed. Returns plain Godot controls that TimQoL mounts into
/// its tab container.
/// </summary>
public static class F8Bridge
{
    static ItemOverview? _item;
    static SlotWindow? _idle;
    static SceneTree? _tree;

    static string L(string zh, string en) => L10n.T(zh, en);

    static void EnsureData()
    {
        if (MultitaskMod.Instance == null) return;
        Slots.Dir = MultitaskMod.Instance.CtxDirectory;
        Slots.Log = MultitaskMod.Instance.CtxLog;
        Progress.Log = MultitaskMod.Instance.CtxLog;
        ActionQueue.Targets.Log = MultitaskMod.Instance.CtxLog;
        NonCombat.Log = MultitaskMod.Instance.CtxLog;
    }

    /// <summary>Build the item-overview control into <paramref name="host"/>. Returns true on success.</summary>
    public static bool BuildItemTab(SceneTree tree, Game game, Control host)
    {
        try
        {
            EnsureData();
            _tree = tree;
            var completion = NonCombat.GetCompletion(game);
            if (completion == null) return false;
            string modsDir = Path.GetDirectoryName(MultitaskMod.Instance?.CtxDirectory ?? "") ?? "";
            string timDir = Path.Combine(modsDir, "TimQoL");
            var catalog = ItemCatalog.Load(Path.Combine(timDir, "item_catalog.json"));
            var source = new SourceMap(Path.Combine(timDir, "source_map.json"));
            var repo = new ItemViewRepository(game, completion, catalog, source);
            repo.Build();
            _item?.Close();
            _item = new ItemOverview(tree, game, repo, catalog, () => { }, embed: host);
            _item.Show();
            return true;
        }
        catch (Exception e) { NonCombat.Log("F8Bridge.BuildItemTab: " + e.Message); return false; }
    }

    /// <summary>Build the idle/multitask control into <paramref name="host"/>. Returns true on success.</summary>
    public static bool BuildIdleTab(SceneTree tree, Game game, Control host)
    {
        try
        {
            EnsureData();
            _tree = tree;
            _idle?.Close();
            var idle = new SlotWindow(tree, embed: host);
            idle.Show(game);
            _idle = idle;
            return true;
        }
        catch (Exception e) { NonCombat.Log("F8Bridge.BuildIdleTab: " + e.Message); return false; }
    }

    /// <summary>Hide the embedded item/idle content (called when leaving their tabs).</summary>
    public static void Hide()
    {
        _item?.Hide();
        _idle?.Hide();
    }

    /// <summary>Show the embedded item-overview again (returns to the Items tab).</summary>
    public static void ShowItem()
    {
        _item?.Show();
    }

    /// <summary>Re-read completion state and repaint the item grid (called on every entry to the Items tab).</summary>
    public static void RefreshItem()
    {
        _item?.RefreshData();
    }

    /// <summary>Show the embedded idle content again (returns to the Idle tab).</summary>
    public static void ShowIdle()
    {
        if (_idle != null && Godot.GodotObject.IsInstanceValid(_idle.Panel)) _idle.Panel.Visible = true;
    }

    /// <summary>Drive item auto-chain and the idle tab's recipe/completion popups. Safe no-op when nothing runs.</summary>
    public static void Tick()
    {
        _item?.Tick();
        _idle?.TickRecipe();
        _idle?.TickCompletion();
        _idle?.TickOverview();
    }

    /// <summary>Rebuild embedded content after a language switch.</summary>
    public static void RebuildLanguage()
    {
        _item?.RebuildOnLanguageChange();
    }

    /// <summary>Tear down all embedded content (character closed / language switch).</summary>
    public static void Close()
    {
        _item?.Close(); _item = null;
        _idle?.Close(); _idle = null;
    }

    /// <summary>True when an embedded item overview is live (auto-chain may be running).</summary>
    public static bool HasItems => _item != null;
}
