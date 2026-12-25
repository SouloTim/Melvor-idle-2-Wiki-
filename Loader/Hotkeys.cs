using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace MelvorModLoader;

/// <summary>A key, with or without Ctrl / Shift / Alt. <see cref="Key.None"/> = no key.</summary>
public readonly record struct KeyChord(Key Key, bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    public static readonly KeyChord None = new(Key.None);
    public bool IsNone => Key == Key.None;

    /// <summary>"F8", "Ctrl+M", or "" for no key.</summary>
    public override string ToString() => IsNone ? ""
        : (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + OS.GetKeycodeString(Key);

    public static KeyChord Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)) return None;
        bool ctrl = false, shift = false, alt = false;
        Key key = Key.None;
        foreach (string part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "shift": shift = true; break;
                case "alt": alt = true; break;
                default: key = OS.FindKeycodeFromString(part); break;
            }
        }
        return key == Key.None ? None : new KeyChord(key, ctrl, shift, alt);
    }
}

/// <summary>
/// A mod window known to the loader: it is listed in the loader's Mods menu (top-bar "Mods" button) and opened
/// by its key, which the player can change or switch off there. Made with <see cref="ModContext.AddWindow"/>.
/// </summary>
public sealed class ModWindow
{
    internal ModWindow(string id, string mod, string title, Action toggle, KeyChord defaultKey)
    {
        Id = id; Mod = mod; Title = title; Toggle = toggle; DefaultKey = defaultKey; Key = defaultKey;
    }

    /// <summary>"ModName:Title", the name it is saved under in mods\hotkeys.json.</summary>
    public string Id { get; }
    public string Mod { get; }
    public string Title { get; }
    public KeyChord DefaultKey { get; }
    public KeyChord Key { get; internal set; }
    internal Action Toggle { get; }
    internal bool WasDown;

    /// <summary>The key as text ("F8", "Ctrl+M"), or "" when the player switched it off. Show it in your window's
    /// title or Close button, and listen to <see cref="Changed"/> to update it.</summary>
    public string KeyLabel => Key.ToString();

    /// <summary>Raised (on the main thread) after the player changed this window's key.</summary>
    public event Action? Changed;
    internal void RaiseChanged() { try { Changed?.Invoke(); } catch (Exception e) { Log.Write($"[{Mod}] key change handler: {e.Message}"); } }

    /// <summary>Opens or closes the window, as its key would.</summary>
    public void Press()
    {
        try { Toggle(); } catch (Exception e) { Log.Write($"[{Mod}] opening '{Title}' failed: {e}"); }
    }
}

/// <summary>
/// The shared keys of every mod window, the Mods menu (top-bar button) and mods\hotkeys.json.
/// Keys are checked once per frame. Letter and number keys are ignored while a text box has the keyboard,
/// F keys always work.
/// </summary>
public static class Hotkeys
{
    static readonly List<ModWindow> s_windows = new();
    static Dictionary<string, string> s_saved = new();
    static ModWindow? s_capturing;
    static Key s_ignoreUntilUp = Key.None;
    static MenuView? s_menu;
    static Button? s_topButton;
    static int s_frame;
    static bool s_escapeWasDown;

    public static IReadOnlyList<ModWindow> Windows => s_windows;
    public static bool MenuVisible => s_menu is { Visible: true };
    /// <summary>The window whose new key is being waited for ("Press a key..."), or null.</summary>
    public static ModWindow? Capturing => s_capturing;

    static string FilePath => Path.Combine(Bootstrap.ModsDir, "hotkeys.json");

    internal static void Start()
    {
        try { if (File.Exists(FilePath)) s_saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) { Log.Write("hotkeys.json could not be read, default keys are used: " + e.Message); s_saved = new(); }
        if (s_saved.Remove("MelvorModLoader:Mods")) Save();   // legacy entry from before the menu's own key was removed
        L10n.Changed += () => { s_menu?.RebuildLanguage(); UpdateButton(); };
    }

    internal static ModWindow Add(string mod, string title, Action toggle, KeyChord defaultKey)
    {
        string id = $"{mod}:{title}";
        ModWindow? old = s_windows.FirstOrDefault(w => w.Id == id);
        if (old != null) s_windows.Remove(old);
        var window = new ModWindow(id, mod, title, toggle, defaultKey);
        if (s_saved.TryGetValue(id, out string? saved)) window.Key = KeyChord.Parse(saved);
        s_windows.Add(window);
        foreach (ModWindow other in s_windows.Where(w => w != window && !w.Key.IsNone && w.Key == window.Key))
            Log.Write($"Key {window.KeyLabel} is used by both '{other.Title}' ({other.Mod}) and '{window.Title}' ({window.Mod}). Change one in the Mods menu.");
        s_menu?.Rebuild();
        return window;
    }

    /// <summary>Gives a window a new key (<see cref="KeyChord.None"/> switches it off) and saves the choice.</summary>
    public static void SetKey(ModWindow window, KeyChord key)
    {
        window.Key = key;
        window.WasDown = true;   // the press that chose it must not also open it
        if (key == window.DefaultKey) s_saved.Remove(window.Id); else s_saved[window.Id] = key.IsNone ? "None" : key.ToString();
        Save();
        window.RaiseChanged();
        s_menu?.Rebuild();
    }

    /// <summary>Every key back to what its mod chose.</summary>
    public static void ResetAll()
    {
        s_capturing = null;
        foreach (ModWindow w in s_windows.Where(w => w.Key != w.DefaultKey).ToList())
        {
            w.Key = w.DefaultKey;
            w.RaiseChanged();
        }
        s_saved.Clear();
        Save();
        s_menu?.Rebuild();
    }

    /// <summary>The windows whose key is also used by another window in the list.</summary>
    public static IEnumerable<ModWindow> SharingKey(ModWindow window) =>
        window.Key.IsNone ? Enumerable.Empty<ModWindow>() : s_windows.Where(w => w != window && w.Key == window.Key);

    /// <summary>Starts waiting for a key for this window (the menu shows "Press a key..."). Escape cancels.</summary>
    public static void BeginCapture(ModWindow window)
    {
        s_capturing = window;
        s_menu?.Rebuild();
    }

    public static void CancelCapture()
    {
        s_capturing = null;
        s_ignoreUntilUp = Key.Escape;
        s_menu?.Rebuild();
    }

    static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(s_saved, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception e) { Log.Write("hotkeys.json could not be saved: " + e.Message); }
    }

    public static void ToggleMenu()
    {
        if (s_menu is { Visible: true }) { s_menu.Close(); return; }
        s_menu ??= new MenuView();
        s_menu.Open();
    }

    // ---- once per frame (from the loader, before the mods' own frame handlers)

    internal static void OnFrame(SceneTree tree)
    {
        if (++s_frame % 60 == 0) PlaceButton(tree);
        if (s_capturing != null) { Capture(); return; }
        if (s_ignoreUntilUp != Key.None)
        {
            if (Input.IsKeyPressed(s_ignoreUntilUp)) return;
            s_ignoreUntilUp = Key.None;
        }
        bool escape = Input.IsKeyPressed(Key.Escape);
        if (escape && !s_escapeWasDown && s_menu is { Visible: true }) s_menu.Close();
        s_escapeWasDown = escape;
        bool typing = tree.Root.GuiGetFocusOwner() is LineEdit or TextEdit;
        bool ctrl = Input.IsKeyPressed(Key.Ctrl), shift = Input.IsKeyPressed(Key.Shift), alt = Input.IsKeyPressed(Key.Alt);
        // a copy: opening a window may make a mod add one
        foreach (ModWindow w in s_windows.ToList())
        {
            if (w.Key.IsNone) { w.WasDown = false; continue; }
            bool down = Input.IsKeyPressed(w.Key.Key) && w.Key.Ctrl == ctrl && w.Key.Shift == shift && w.Key.Alt == alt;
            bool pressed = down && !w.WasDown;
            w.WasDown = down;
            if (!pressed) continue;
            if (typing && !IsFunctionKey(w.Key.Key) && !w.Key.Ctrl && !w.Key.Alt) continue;
            w.Press();
        }
    }

    static bool IsFunctionKey(Key key) => key >= Key.F1 && key <= Key.F35;

    /// <summary>The keys a window can be given (modifiers come on top).</summary>
    static readonly Key[] s_choosable = BuildChoosable();
    static Key[] BuildChoosable()
    {
        var keys = new List<Key>();
        for (Key k = Key.F1; k <= Key.F12; k++) keys.Add(k);
        for (Key k = Key.A; k <= Key.Z; k++) keys.Add(k);
        for (Key k = Key.Key0; k <= Key.Key9; k++) keys.Add(k);
        for (Key k = Key.Kp0; k <= Key.Kp9; k++) keys.Add(k);
        keys.AddRange(new[] { Key.Insert, Key.Delete, Key.Home, Key.End, Key.Pageup, Key.Pagedown, Key.Pause, Key.Scrolllock,
            Key.Quoteleft, Key.Minus, Key.Equal, Key.Bracketleft, Key.Bracketright, Key.Backslash, Key.Semicolon,
            Key.Apostrophe, Key.Comma, Key.Period, Key.Slash, Key.KpAdd, Key.KpSubtract, Key.KpMultiply, Key.KpDivide });
        return keys.ToArray();
    }

    static void Capture()
    {
        if (s_ignoreUntilUp != Key.None)
        {
            if (Input.IsKeyPressed(s_ignoreUntilUp)) return;
            s_ignoreUntilUp = Key.None;
        }
        if (Input.IsKeyPressed(Key.Escape)) { CancelCapture(); return; }
        foreach (Key k in s_choosable)
        {
            if (!Input.IsKeyPressed(k)) continue;
            ModWindow window = s_capturing!;
            s_capturing = null;
            s_ignoreUntilUp = k;
            SetKey(window, new KeyChord(k, Input.IsKeyPressed(Key.Ctrl), Input.IsKeyPressed(Key.Shift), Input.IsKeyPressed(Key.Alt)));
            return;
        }
    }

    // ---- the "Mods" button in the game's top bar (only while a character is open)

    static void PlaceButton(SceneTree tree)
    {
        try
        {
            if (s_topButton != null && GodotObject.IsInstanceValid(s_topButton) && s_topButton.IsInsideTree()) { UpdateButton(); return; }
            s_topButton = null;
            // Next to the game's Guide button; otherwise at the end of the row that holds the Bank button.
            Control? guide = tree.Root.FindChild("GuideNavigationButton", true, false) as Control;
            if (guide?.GetParent() is not BoxContainer)
                guide = tree.Root.FindChild("BankNavigationButton", true, false) is Control bank && bank.GetParent() is BoxContainer bankRow
                    ? bankRow.GetChildren().OfType<Control>().LastOrDefault(c => c.Visible) : null;
            if (guide == null || guide.GetParent() is not BoxContainer row) return;
            if (row.FindChild("ModsNavigationButton", false, false) is Button old) { row.RemoveChild(old); old.QueueFree(); }
            LabelSettings? letters = (guide.FindChild("Title", true, false) as Label)?.LabelSettings;
            var button = new Button
            {
                Name = "ModsNavigationButton", Flat = true, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(56, 36),
                SizeFlagsVertical = guide.SizeFlagsVertical, MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            };
            var hover = new StyleBoxFlat { BgColor = new Color(1, 1, 1, 0.07f) };
            hover.SetCornerRadiusAll(4);
            button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
            button.AddThemeStyleboxOverride("hover", hover);
            button.AddThemeStyleboxOverride("pressed", hover);
            var column = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
            column.AddThemeConstantOverride("separation", 0);
            column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            // four little tiles: "many mods" (no picture for it in the game)
            var icon = new Control { CustomMinimumSize = new Vector2(24, 24), SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore };
            icon.Draw += () =>
            {
                var gold = new Color(0.93f, 0.75f, 0.35f);
                var dark = new Color(0.15f, 0.13f, 0.11f);
                foreach (var (x, y) in new[] { (3, 3), (13, 3), (3, 13), (13, 13) })
                {
                    icon.DrawRect(new Rect2(x, y, 8, 8), dark);
                    icon.DrawRect(new Rect2(x, y, 8, 8), gold, false, 1.5f);
                }
            };
            column.AddChild(icon);
            var title = new Label { Text = L10n.T("模组", "Mods"), Name = "Title", HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
            if (letters != null) title.LabelSettings = letters;
            column.AddChild(title);
            button.AddChild(column);
            button.Pressed += ToggleMenu;
            row.AddChild(button);
            row.MoveChild(button, guide.GetIndex() + 1);
            s_topButton = button;
            UpdateButton();
        }
        catch { }
    }

    static void UpdateButton()
    {
        if (s_topButton == null) return;
        bool clash = s_windows.Any(w => SharingKey(w).Any());
        if (s_topButton.FindChild("Title", true, false) is Label title)
            title.Text = L10n.T("模组", "Mods");
        s_topButton.TooltipText = L10n.T("模组", "Mods") + "\n"
            + L10n.T("打开任意模组窗口，或修改/关闭其快捷键。", "Open any mod window, or change or switch off its key.")
            + (clash ? "\n" + L10n.T("两个模组使用了同一个按键，打开此处修改。", "Two mods use the same key: open this to fix it.") : "");
        s_topButton.Modulate = clash ? new Color(1f, 0.8f, 0.5f) : Colors.White;
    }

    // ---- the menu window

    sealed class MenuView
    {
        static readonly Color Back = new(0.078f, 0.090f, 0.110f);
        static readonly Color Card = new(0.106f, 0.125f, 0.161f);
        static readonly Color Ctl = new(0.137f, 0.165f, 0.204f);
        static readonly Color CtlHover = new(0.173f, 0.204f, 0.259f);
        static readonly Color Line = new(0.165f, 0.196f, 0.243f);
        static readonly Color Text = new(0.929f, 0.941f, 0.961f);
        static readonly Color Muted = new(0.561f, 0.604f, 0.659f);
        static readonly Color Accent = new(0.788f, 0.635f, 0.290f);
        static readonly Color AccentBg = new(0.227f, 0.196f, 0.122f);
        static readonly Color AccentText = new(0.957f, 0.886f, 0.706f);
        static readonly Color Warn = new(0.949f, 0.600f, 0.290f);
        static readonly Color WarnBg = new(0.141f, 0.114f, 0.094f);
        static readonly Color GoodBg = new(0.090f, 0.212f, 0.165f);
        static readonly Color GoodText = new(0.361f, 0.878f, 0.627f);
        static readonly Color ChipBg = new(0.125f, 0.149f, 0.188f);
        static readonly Color ChipBorder = new(0.200f, 0.235f, 0.286f);

        readonly CanvasLayer _layer;
        readonly PanelContainer _panel, _summary;
        readonly VBoxContainer _rows;
        readonly Label _title, _sub, _note, _summaryText;
        readonly Button _close, _reset, _noteToggle;
        public bool Visible => _layer.Visible;

        public MenuView()
        {
            var tree = (SceneTree)Engine.GetMainLoop();
            _layer = new CanvasLayer { Layer = 110, Name = "MelvorModLoaderMods", Visible = false };
            var dim = new ColorRect { Color = new Color(0, 0, 0, 0.45f), MouseFilter = Control.MouseFilterEnum.Stop };
            dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            dim.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true }) Close(); };
            _layer.AddChild(dim);

            _panel = new PanelContainer { Theme = BuildTheme(), CustomMinimumSize = new Vector2(620, 0) };
            _panel.AddThemeStyleboxOverride("panel", Box(Back, 10, Line, 1, 18, 16));
            _layer.AddChild(_panel);

            var body = new VBoxContainer();
            body.AddThemeConstantOverride("separation", 12);
            _panel.AddChild(body);

            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 12);
            var headLeft = new VBoxContainer();
            headLeft.AddThemeConstantOverride("separation", 3);
            _title = new Label { Text = L10n.T("模组", "MODS"), VerticalAlignment = VerticalAlignment.Center };
            _title.AddThemeColorOverride("font_color", Accent);
            _title.AddThemeFontSizeOverride("font_size", GameTheme.TitleSize);
            headLeft.AddChild(_title);
            _sub = new Label { Text = L10n.T("打开模组窗口，或修改其快捷键。", "Open a mod window, or change its key."), VerticalAlignment = VerticalAlignment.Center };
            _sub.AddThemeColorOverride("font_color", Muted);
            _sub.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            headLeft.AddChild(_sub);
            head.AddChild(headLeft);

            var headRight = new HBoxContainer();
            headRight.AddThemeConstantOverride("separation", 8);
            _summaryText = new Label { VerticalAlignment = VerticalAlignment.Center };
            _summaryText.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            _summary = new PanelContainer();
            _summary.AddThemeStyleboxOverride("panel", Box(GoodBg, 10, GoodText, 1, 8, 3));
            _summary.AddChild(_summaryText);
            headRight.AddChild(_summary);
            _close = new Button { Text = L10n.T("关闭", "Close") };
            _close.Pressed += Close;
            headRight.AddChild(_close);
            head.AddChild(headRight);
            body.AddChild(head);

            var card = new PanelContainer();
            card.AddThemeStyleboxOverride("panel", Box(Card, 8, Line, 1, 12, 10));
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 120), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            _rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _rows.AddThemeConstantOverride("separation", 8);
            scroll.AddChild(_rows);
            card.AddChild(scroll);
            body.AddChild(card);

            var foot = new PanelContainer();
            foot.AddThemeStyleboxOverride("panel", Box(Card, 8, Line, 1, 12, 10));
            var footBox = new VBoxContainer();
            footBox.AddThemeConstantOverride("separation", 8);
            _noteToggle = new Button { Text = L10n.T("▸ 使用说明", "▸ How it works"), Flat = true };
            _noteToggle.AddThemeColorOverride("font_color", Accent);
            _noteToggle.AddThemeColorOverride("font_hover_color", AccentText);
            _noteToggle.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            _noteToggle.Pressed += ToggleNote;
            footBox.AddChild(_noteToggle);
            _note = new Label { Text = NoteText(), Visible = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _note.AddThemeColorOverride("font_color", Muted);
            _note.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            footBox.AddChild(_note);
            _reset = new Button { Text = L10n.T("重置所有按键", "Reset all keys"), TooltipText = L10n.T("所有按键恢复为模组默认设置。", "Every key back to what its mod uses by default."), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            _reset.Pressed += ResetAll;
            footBox.AddChild(_reset);
            foot.AddChild(footBox);
            body.AddChild(foot);

            tree.Root.AddChild(_layer);
        }

        static string NoteText() => L10n.T(
            "点击按键进行修改，然后按下新按键（可带 Ctrl / Shift / Alt；Esc 取消）。\n"
            + "“关闭”释放该按键，窗口仍可从这里打开。保存在 mods\\hotkeys.json。",
            "Click a key to change it, then press the new key (Ctrl, Shift or Alt can come with it; Esc cancels).\n"
            + "\"Off\" frees the key, the window still opens from here. Saved in mods\\hotkeys.json.");

        /// <summary>Rebuild static labels after a language change triggered elsewhere (e.g. Tim QoL).</summary>
        public void RebuildLanguage()
        {
            _title.Text = L10n.T("模组", "MODS");
            _note.Text = NoteText();
            _noteToggle.Text = _note.Visible
                ? L10n.T("▼ 使用说明（收起）", "▼ How it works (hide)")
                : L10n.T("▸ 使用说明", "▸ How it works");
            _reset.Text = L10n.T("重置所有按键", "Reset all keys");
            _reset.TooltipText = L10n.T("所有按键恢复为模组默认设置。", "Every key back to what its mod uses by default.");
            Rebuild();
        }

        void ToggleNote()
        {
            _note.Visible = !_note.Visible;
            _noteToggle.Text = _note.Visible
                ? L10n.T("▼ 使用说明（收起）", "▼ How it works (hide)")
                : L10n.T("▸ 使用说明", "▸ How it works");
        }

        public void Open()
        {
            Rebuild();
            _layer.Visible = true;
            Place();
        }

        public void Close()
        {
            s_capturing = null;
            _layer.Visible = false;
        }

        void Place()
        {
            Vector2 screen = _layer.GetViewport().GetVisibleRect().Size;
            float list = Math.Min(screen.Y - 260, s_windows.Count * 74 + 4);
            if (_rows.GetParent() is ScrollContainer scroll) scroll.CustomMinimumSize = new Vector2(0, Math.Max(120, list));
            _panel.CustomMinimumSize = new Vector2(Math.Min(700, screen.X - 32), 0);
            _panel.ResetSize();
            _panel.Position = ((screen - _panel.Size) / 2).Round();
        }

        public void Rebuild()
        {
            foreach (Node child in _rows.GetChildren()) { _rows.RemoveChild(child); child.QueueFree(); }
            _close.Text = L10n.T("关闭", "Close");
            var ordered = s_windows
                .OrderBy(w => w.DefaultKey.IsNone ? 1 : 0).ThenBy(w => w.DefaultKey.Key).ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase);
            foreach (ModWindow w in ordered) _rows.AddChild(Row(w));
            if (s_windows.Count == 0)
            {
                var none = new Label { Text = L10n.T("目前还没有模组提供窗口。", "No mod has a window here yet."), HorizontalAlignment = HorizontalAlignment.Center };
                none.AddThemeColorOverride("font_color", Muted);
                _rows.AddChild(none);
            }
            UpdateSummary();
            UpdateButton();
        }

        void UpdateSummary()
        {
            int total = s_windows.Count;
            int bound = s_windows.Count(w => !w.Key.IsNone);
            int clashes = s_windows.Count(w => SharingKey(w).Any());
            bool capturing = s_capturing != null;
            string text, sub;
            Color bg, border, fg;
            if (capturing)
            {
                text = L10n.T("正在捕获按键…", "Capturing a key...");
                sub = L10n.T("按下新按键（可带 Ctrl / Shift / Alt；Esc 取消）", "Press the new key (Ctrl, Shift or Alt allowed; Esc cancels)");
                bg = WarnBg; border = Warn; fg = Warn;
            }
            else if (clashes > 0)
            {
                text = L10n.T($"{total} 个窗口 · {clashes} 处冲突", $"{total} window(s) · {clashes} clash(es)");
                sub = L10n.T("检测到按键冲突，请修改标橙的窗口。", "Key clash detected: edit the highlighted row(s).");
                bg = WarnBg; border = Warn; fg = Warn;
            }
            else if (total == 0)
            {
                text = L10n.T("0 个窗口", "0 windows");
                sub = L10n.T("打开模组窗口，或修改其快捷键。", "Open a mod window, or change its key.");
                bg = ChipBg; border = ChipBorder; fg = Muted;
            }
            else
            {
                text = L10n.T($"{total} 个窗口 · {bound} 个已绑定 · 无冲突", $"{total} window(s) · {bound} bound · no clash");
                sub = L10n.T("打开模组窗口，或修改其快捷键。", "Open a mod window, or change its key.");
                bg = GoodBg; border = GoodText; fg = GoodText;
            }
            _summaryText.Text = text;
            _summaryText.AddThemeColorOverride("font_color", fg);
            _summary.AddThemeStyleboxOverride("panel", Box(bg, 10, border, 1, 8, 3));
            _sub.Text = sub;
        }

        static PanelContainer Badge(string text, Color bg, Color border, Color fg)
        {
            var box = new PanelContainer();
            box.AddThemeStyleboxOverride("panel", Box(bg, 10, border, 1, 8, 3));
            var lb = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
            lb.AddThemeColorOverride("font_color", fg);
            lb.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            box.AddChild(lb);
            return box;
        }

        Control Row(ModWindow w)
        {
            var clash = SharingKey(w).ToList();
            bool waiting = s_capturing == w;
            bool hasKey = !w.Key.IsNone;

            var row = new PanelContainer();
            row.AddThemeStyleboxOverride("panel", Box(Card, 8, Line, 1, 0, 0));
            var wrap = new HBoxContainer();
            wrap.AddThemeConstantOverride("separation", 0);
            var stripe = new ColorRect { Color = clash.Count > 0 ? Warn : hasKey ? Accent : Line, CustomMinimumSize = new Vector2(3, 0), MouseFilter = Control.MouseFilterEnum.Ignore };
            wrap.AddChild(stripe);
            var pad = new MarginContainer();
            pad.AddThemeConstantOverride("margin_left", 13);
            pad.AddThemeConstantOverride("margin_right", 13);
            pad.AddThemeConstantOverride("margin_top", 11);
            pad.AddThemeConstantOverride("margin_bottom", 11);
            var h = new HBoxContainer();
            h.AddThemeConstantOverride("separation", 10);
            pad.AddChild(h);
            wrap.AddChild(pad);
            row.AddChild(wrap);

            var info = new VBoxContainer();
            info.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            info.AddThemeConstantOverride("separation", 4);
            var nameRow = new HBoxContainer();
            nameRow.AddThemeConstantOverride("separation", 8);
            var open = new Button
            {
                Text = w.Title, Alignment = HorizontalAlignment.Left, Flat = true,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TooltipText = L10n.T($"打开 {w.Title}（{w.Mod}）", $"Open {w.Title} ({w.Mod})"),
            };
            open.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            open.AddThemeColorOverride("font_color", Text);
            open.AddThemeColorOverride("font_hover_color", AccentText);
            open.Pressed += () => { Close(); w.Press(); };
            nameRow.AddChild(open);
            nameRow.AddChild(Badge(w.Mod, ChipBg, ChipBorder, Muted));
            string statusZh = clash.Count > 0 ? "冲突" : waiting ? "捕获中" : hasKey ? "已绑定" : "无按键";
            string statusEn = clash.Count > 0 ? "Clash" : waiting ? "Capturing" : hasKey ? "Bound" : "No key";
            nameRow.AddChild(Badge(L10n.T(statusZh, statusEn),
                clash.Count > 0 ? WarnBg : hasKey ? GoodBg : ChipBg,
                clash.Count > 0 ? Warn : hasKey ? GoodText : ChipBorder,
                clash.Count > 0 ? Warn : hasKey ? GoodText : Muted));
            info.AddChild(nameRow);

            var sub = new Label { Text = L10n.T("点击左侧名称打开窗口 · 点击右侧按键可重新绑定", "Click the name to open · click the key to rebind") };
            sub.AddThemeColorOverride("font_color", Muted);
            sub.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
            info.AddChild(sub);
            if (clash.Count > 0)
            {
                var warn = new Label { Text = L10n.T("⚠ 也被使用：", "⚠ also used by ") + string.Join(", ", clash.Select(c => c.Title)) };
                warn.AddThemeColorOverride("font_color", Warn);
                warn.AddThemeFontSizeOverride("font_size", GameTheme.BodySize);
                info.AddChild(warn);
            }
            h.AddChild(info);

            var acts = new HBoxContainer();
            acts.AddThemeConstantOverride("separation", 6);
            var key = new Button
            {
                Text = waiting ? L10n.T("请按一个按键…", "Press a key...") : hasKey ? w.KeyLabel : L10n.T("无按键", "no key"),
                CustomMinimumSize = new Vector2(96, 34),
                TooltipText = waiting ? L10n.T("现在按下新按键，Esc 取消。", "Press the new key now. Esc cancels.")
                    : L10n.T("点击后按下新按键。", "Click, then press the new key.") + (w.DefaultKey.IsNone ? "" : L10n.T($" 默认：{w.DefaultKey}。", $" Default: {w.DefaultKey}.")),
            };
            if (waiting || hasKey && clash.Count == 0)
            {
                key.AddThemeStyleboxOverride("normal", Box(AccentBg, 6, Accent, 1, 10, 5));
                key.AddThemeStyleboxOverride("hover", Box(AccentBg, 6, AccentText, 1, 10, 5));
                key.AddThemeColorOverride("font_color", AccentText);
            }
            else if (!hasKey && !waiting) key.AddThemeColorOverride("font_color", Muted);
            if (clash.Count > 0 && !waiting) key.AddThemeColorOverride("font_color", Warn);
            key.Pressed += () => { if (s_capturing == w) CancelCapture(); else BeginCapture(w); };
            acts.AddChild(key);
            var off = new Button { Text = L10n.T("关闭", "Off"), Disabled = !hasKey, CustomMinimumSize = new Vector2(62, 34), TooltipText = L10n.T("该窗口不设按键。", "No key for this window.") };
            off.Pressed += () => { s_capturing = null; SetKey(w, KeyChord.None); };
            acts.AddChild(off);
            h.AddChild(acts);
            return row;
        }

        static StyleBoxFlat Box(Color bg, int radius, Color? border = null, int width = 0, int padX = 0, int padY = 0)
        {
            var b = new StyleBoxFlat { BgColor = bg };
            b.SetCornerRadiusAll(radius);
            if (border is { } c && width > 0) { b.BorderColor = c; b.SetBorderWidthAll(width); }
            b.ContentMarginLeft = b.ContentMarginRight = padX;
            b.ContentMarginTop = b.ContentMarginBottom = padY;
            return b;
        }

        static Theme BuildTheme()
        {
            var t = GameTheme.MakeBase();
            t.SetStylebox("normal", "Button", Box(Ctl, 6, Line, 1, 12, 5));
            t.SetStylebox("hover", "Button", Box(CtlHover, 6, Accent, 1, 12, 5));
            t.SetStylebox("pressed", "Button", Box(AccentBg, 6, Accent, 1, 12, 5));
            t.SetStylebox("hover_pressed", "Button", Box(AccentBg, 6, Accent, 1, 12, 5));
            t.SetStylebox("disabled", "Button", Box(ChipBg, 6, ChipBg, 1, 12, 5));
            t.SetStylebox("focus", "Button", new StyleBoxEmpty());
            t.SetColor("font_color", "Button", Text);
            t.SetColor("font_hover_color", "Button", Colors.White);
            t.SetColor("font_pressed_color", "Button", Colors.White);
            t.SetColor("font_hover_pressed_color", "Button", Colors.White);
            t.SetColor("font_focus_color", "Button", Text);
            t.SetColor("font_disabled_color", "Button", Muted);
            t.SetColor("font_color", "Label", Text);
            t.SetStylebox("panel", "TooltipPanel", Box(Card, 5, Line, 1, 8, 5));
            t.SetColor("font_color", "TooltipLabel", Text);
            var rail = Box(new Color(0, 0, 0, 0), 4);
            t.SetStylebox("scroll", "VScrollBar", rail);
            t.SetStylebox("grabber", "VScrollBar", Box(Line, 4));
            t.SetStylebox("grabber_highlight", "VScrollBar", Box(Muted, 4));
            t.SetStylebox("grabber_pressed", "VScrollBar", Box(Accent, 4));
            return t;
        }
    }
}
