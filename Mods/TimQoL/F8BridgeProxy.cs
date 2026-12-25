using System;
using System.Linq;
using System.Reflection;
using GamesByMalcs.Melvor2;
using Godot;

namespace TimQoL;

/// <summary>
/// Reflection-only access to Multitask.F8Bridge. The two mods cannot reference each other
/// (ItemCatalog.cs is link-compiled into both, so a project reference would create duplicate
/// types). Only Godot/game framework types cross this boundary, never a mod-defined type.
/// All calls are best-effort: if Multitask is not installed, the tabs simply show a hint.
/// </summary>
internal static class F8BridgeProxy
{
    static Type? _bridge;
    static bool _logged;

    static Type? Bridge()
    {
        // Re-probe until found: loader order is Multitask -> TimQoL, but keep it robust
        // if assembly load order ever changes (a null result is not cached).
        if (_bridge != null) return _bridge;
        try
        {
            _bridge = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Multitask.F8Bridge"))
                .FirstOrDefault(t => t != null);
        }
        catch { }
        if (_bridge != null && !_logged)
        {
            _logged = true;
            try { MelvorModLoader.Log.Write("[TimQoL] F8 bridge linked (Multitask.F8Bridge found)."); } catch { }
        }
        return _bridge;
    }

    public static bool Available => Bridge() != null;

    static object? Call(string name, params object?[] args)
    {
        var t = Bridge();
        if (t == null) return null;
        try
        {
            var m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
            return m?.Invoke(null, args);
        }
        catch (Exception e)
        {
            try { MelvorModLoader.Log.Write("[TimQoL] F8Bridge." + name + ": " + e.InnerException?.Message + " / " + e.Message); } catch { }
            return null;
        }
    }

    public static bool BuildItemTab(SceneTree tree, Game game, Control host)
        => Call("BuildItemTab", tree, game, host) is bool b && b;

    public static bool BuildIdleTab(SceneTree tree, Game game, Control host)
        => Call("BuildIdleTab", tree, game, host) is bool b && b;

    public static void Hide() => Call("Hide");
    public static void ShowItem() => Call("ShowItem");
    public static void RefreshItem() => Call("RefreshItem");
    public static void ShowIdle() => Call("ShowIdle");
    public static void Tick() => Call("Tick");
    public static void RebuildLanguage() => Call("RebuildLanguage");
    public static void Close() => Call("Close");
}
