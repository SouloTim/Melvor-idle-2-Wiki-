using System;
using System.Reflection;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.GameMenus;
using GamesByMalcs.Melvor2.GameMenus.Pages;
using Godot;
using MelvorModLoader;

namespace Multitask;

/// <summary>
/// F5 (or the loader's Mods menu) opens the Multitask window. With a slot switched on, the action before the latest
/// one keeps running.
/// </summary>
public class MultitaskMod : IMod
{
    public static MultitaskMod? Instance { get; private set; }

    ModContext _ctx = null!;
    SlotWindow? _window;
    Game? _game;
    int _frame;
    ulong _lastTick;

    public SlotWindow? Window => _window;
    /// <summary>The mod's own directory (mods/Multitask); used to locate sibling mods' data files.</summary>
    public string CtxDirectory => _ctx?.Directory ?? "";
    /// <summary>Shared logger, exposed for the F8 bridge so embedded content logs under Multitask.</summary>
    public Action<string> CtxLog => message => _ctx?.Log(message);
    /// <summary>The standalone F5 window was removed: Multitask now lives solely in the F8 panel's Idle tab.</summary>
    public string KeyLabel => "";

    public void OnLoad(ModContext ctx)
    {
        Instance = this;
        _ctx = ctx;
        Slots.Dir = ctx.Directory;
        Slots.Log = ctx.Log;
        Progress.Log = ctx.Log;
        ActionQueue.Targets.Log = ctx.Log;
        NonCombat.Log = ctx.Log;
        // No standalone window: the F8 panel's Idle tab is the only entry point now.
        ctx.Frame += Tick;
        L10n.Changed += OnLanguageChanged;
        ctx.Log(L10n.T("就绪。多开功能在 F8 面板的「挂机」标签中使用。", "Ready. Multitasking is in the F8 panel's Idle tab."));
    }

    void Tick()
    {
        // The game is computing offline progress on its own thread: hands off.
        if (_ctx.Tree.Paused) return;

        // Notice a character being opened or closed a couple of times per second.
        // (more often while none is open, so a start in a character's first moments already finds its slots, 0.8.0)
        if (++_frame % (_game == null ? 6 : 30) == 0)
        {
            Game? game = GameAccess.CurrentGame;
            _game = game is { IsSaveLoaded: true } ? game : null;
            if (_game != null) Slots.Bind(_game);
            else
            {
                Slots.Unbind();
                if (_window is { Visible: true })
                {
                    _window.Hide();
                    _window.CloseRecipe();
                    _window.CloseCompletion();
                    _window.CloseOverview();
                }
                F8Bridge.Close();
            }
        }

        // Which page is on screen, a few times per second: the bottom bar follows it.
        if (_game != null && _frame % 6 == 0) Slots.Watch(_game, OpenPage());

        ulong now = Time.GetTicksMsec();
        if (Slots.TakeLookSoon() || now - _lastTick >= 500)
        {
            _lastTick = now;
            if (_game != null)
            {
                Slots.Tick(_game, now / 1000.0);
                _window?.TickRecipe();
                _window?.TickCompletion();
                _window?.TickOverview();
                F8Bridge.Tick();
            }
        }
    }

    static readonly PropertyInfo? s_currentPage = typeof(GameView).GetProperty("CurrentPage", BindingFlags.Instance | BindingFlags.NonPublic);
    GameView? _view;

    /// <summary>The skill (entity id) whose page is open, or "" for any other page.</summary>
    string OpenPage()
    {
        try
        {
            if (_view == null || !GodotObject.IsInstanceValid(_view)) _view = GameAccess.FindGameView();
            if (_view == null || s_currentPage == null) return "";
            // (GamePage Data, ActiveGamePage Active)?: boxed as the tuple itself, or null
            object? page = s_currentPage.GetValue(_view);
            return page is System.Runtime.CompilerServices.ITuple { Length: > 0 } t && t[0] is EntityPage entityPage ? entityPage.Entity.Id : "";
        }
        catch { return ""; }
    }

    void OnLanguageChanged()
    {
        if (_window is { Visible: true })
        {
            _window.CloseRecipe();
            _window.CloseCompletion();
            _window.CloseOverview();
            _window.Close();
            _window = null;
            Game? game = GameAccess.CurrentGame;
            if (game is { IsSaveLoaded: true }) { _window = new SlotWindow(_ctx.Tree); _window.Show(game); }
        }
        // Embedded F8 content belongs to TimQoL's panel; drop it so TimQoL rebuilds cleanly.
        F8Bridge.Close();
    }

    public void ToggleWindow()
    {
        if (_window is { Visible: true }) { _window.Hide(); return; }
        Game? game = GameAccess.CurrentGame;
        if (game is not { IsSaveLoaded: true })
        {
            _ctx.Log(L10n.T("多开：请先打开一个角色（主菜单下窗口不可用）。", "Multitask: open a character first (the window does not work on the main menu)."));
            return;
        }
        _game = game;
        Slots.Bind(game);
        _window ??= new SlotWindow(_ctx.Tree);
        _window.Show(game);
    }
}
