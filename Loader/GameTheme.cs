using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace MelvorModLoader;

/// <summary>
/// Captures the game's own typography (font family, language fallbacks and body size) so mod
/// windows read exactly like the game. Only typography is shared: each mod keeps its own colours.
/// </summary>
public static class GameTheme
{
    static readonly string[] s_controlTypes =
    {
        "Button", "Label", "CheckBox", "LineEdit", "OptionButton", "MenuButton",
        "PopupMenu", "ProgressBar", "Tree", "ItemList", "TextEdit", "SpinBox",
        "TooltipLabel", "RichTextLabel", "TabContainer"
    };

    static Font? s_font;
    static int s_body = 14;
    static bool s_fromTree;

    /// <summary>The font the game uses, incl. its SC/TC fallbacks and weight variations.</summary>
    public static Font? GameFont => s_font;
    /// <summary>The game's body font size (14 in 0.11.9-alpha.7).</summary>
    public static int BodySize => s_body;
    public static int SubtitleSize => s_body + 3;
    public static int TitleSize => s_body + 8;

    /// <summary>
    /// Called once at loader start, before any mod UI exists. Reads the live game scene tree so the
    /// exact font (and its language fallbacks) comes from the game itself rather than a hardcoded path.
    /// </summary>
    public static void Init(SceneTree tree)
    {
        try
        {
            var fonts = new Dictionary<string, (int Count, Font Font)>();
            var sizes = new Dictionary<int, int>();
            void Walk(Node node)
            {
                if (node is Control c && !node.Name.ToString().Contains("MelvorModLoader"))
                {
                    Font? f = c.GetThemeFont("font");
                    if (f != null)
                    {
                        string key = string.IsNullOrEmpty(f.ResourcePath) ? f.GetType().Name : f.ResourcePath;
                        fonts[key] = fonts.TryGetValue(key, out var prev)
                            ? (prev.Count + 1, prev.Font) : (1, f);
                    }
                    int sz = c.GetThemeFontSize("font_size");
                    if (sz >= 10 && sz <= 24)
                        sizes[sz] = sizes.TryGetValue(sz, out int n) ? n + 1 : 1;
                }
                foreach (Node child in node.GetChildren()) Walk(child);
            }
            Walk(tree.Root);

            if (fonts.Count > 0)
            {
                var top = System.Linq.Enumerable.OrderByDescending(fonts, kv => kv.Value.Count).First();
                s_font = top.Value.Font;
                s_fromTree = true;
            }
            if (sizes.Count > 0)
                s_body = System.Linq.Enumerable.OrderByDescending(sizes, kv => kv.Value).First().Key;
        }
        catch (Exception e) { Log.Write("GameTheme: " + e.Message); }

        if (s_font == null)
        {
            foreach (string path in new[]
            {
                "res://Assets/Fonts/Default/DefaultVariableFont.ttf",
                "res://Assets/Fonts/Default/Static/Default_Regular.ttf"
            })
            {
                var f = GD.Load<Font>(path);
                if (f != null) { s_font = f; break; }
            }
        }
        if (s_font == null) Log.Write("GameTheme: game font not found, using Godot default.");
        else Log.Write($"GameTheme: font={s_font.ResourcePath} body={s_body} fromTree={s_fromTree}");
    }

    /// <summary>A fresh Theme with the game's font applied to every common control type; no colours set.</summary>
    public static Theme MakeBase()
    {
        var t = new Theme();
        if (s_font != null)
        {
            t.DefaultFont = s_font;
            foreach (string type in s_controlTypes)
                t.SetFont("font", type, s_font);
        }
        t.DefaultFontSize = s_body;
        foreach (string type in s_controlTypes)
            t.SetFontSize("font_size", type, s_body);
        return t;
    }
}
