using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;

namespace TimQoL;

/// <summary>
/// Opens the game's own built-in DebugMenu (GamesByMalcs.Melvor2.GameMenus.DebugPopup.DebugMenu).
/// Uses three fallbacks in order: GameView.DebugPopup, any DebugMenu node in the scene tree,
/// and the game's own InputMap action "open_debug_menu". Also binds F9 to that action.
/// </summary>
public static class DebugMenuLauncher
{
    public const string ActionName = "open_debug_menu";

    public static string EnsureHotkey()
    {
        try
        {
            if (!InputMap.HasAction(ActionName)) InputMap.AddAction(ActionName);
            var events = InputMap.ActionGetEvents(ActionName);
            bool hasF9 = false;
            foreach (var ev in events)
                if (ev is InputEventKey k && (k.Keycode == Key.F9 || k.PhysicalKeycode == Key.F9)) { hasF9 = true; break; }
            if (!hasF9)
                InputMap.ActionAddEvent(ActionName, new InputEventKey { Keycode = Key.F9, PhysicalKeycode = Key.F9 });
            return $"action={ActionName}, events={InputMap.ActionGetEvents(ActionName).Count}, F9={(hasF9 ? "existing" : "added")}";
        }
        catch (Exception e) { return "hotkey-error:" + e.GetType().Name + ":" + e.Message; }
    }

    public static string Open(SceneTree tree)
    {
        try
        {
            // 1) GameView.DebugPopup is the game's own bound DebugMenu node.
            foreach (var node in Walk(tree.Root))
            {
                if (node.GetType().Name != "GameView") continue;
                var prop = node.GetType().GetProperty("DebugPopup", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                object? val = null;
                try { val = prop?.GetValue(node); } catch { }
                if (val is Node popup) { ShowPopup(popup); return "GameView.DebugPopup -> " + popup.GetType().Name; }
            }
            // 2) Any DebugMenu node in the tree.
            foreach (var node in Walk(tree.Root))
            {
                if (!node.GetType().Name.Contains("DebugMenu")) continue;
                if (node is Control || node is Popup) { ShowPopup(node); return "scene:DebugMenu -> " + node.GetType().Name; }
            }
            // 3) Trigger the game's own InputMap action.
            if (InputMap.HasAction(ActionName))
            {
                Input.ActionPress(ActionName);
                return "Input.ActionPress(" + ActionName + ")";
            }
            return "no-debugmenu-found";
        }
        catch (Exception e) { return "open-error:" + e.GetType().Name + ":" + e.Message; }
    }

    static void ShowPopup(Node n)
    {
        if (n is Popup p) p.Popup();
        else if (n is Control c) c.Show();
        if (n is CanvasItem item) item.MoveToFront();
    }

    static IEnumerable<Node> Walk(Node n)
    {
        yield return n;
        foreach (Node child in n.GetChildren())
            foreach (var d in Walk(child)) yield return d;
    }
}
