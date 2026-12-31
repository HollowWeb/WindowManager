using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace WindowManager;

[Flags]
public enum Edges { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

/// <summary>
/// Resizes a real window while the user drags an edge of its card. The card always shows the size the window really has,
/// because many programs have a smallest size of their own.
/// </summary>
internal sealed class Sizing
{
    private const int MinWidth = 200, MinHeight = 120, Pause = 25;

    private readonly Edges _edges;
    private readonly nint _host;
    private readonly Rect _card;
    private readonly Size _size;
    private bool _asked, _ready;
    private Native.RECT _outer, _own, _frame, _work;
    private Size _sent;
    private long _sentAt;

    public Card Card { get; }

    public Sizing(Card card, Edges edges, nint host)
    {
        (Card, _edges, _host, _card, _size) = (card, edges, host, Workspace.RectOf(card), card.Size);
    }

    /// <summary>False for windows with a fixed size, such as many dialogs.</summary>
    public static bool Allowed(nint window) => ((long)Native.GetWindowLongPtr(window, Native.GWL_STYLE) & Native.WS_THICKFRAME) != 0;

    /// <summary>Follows the mouse. <paramref name="by"/> is how far the edge was dragged, in canvas units.</summary>
    public void Drag(Vector by, bool last = false)
    {
        if (_ready || Prepare()) Send(Layout.Stretch(_size, _edges, by), last);
        Settle();
    }

    /// <summary>Goes back to the size from before the drag.</summary>
    public void Cancel() => Drag(default, true);

    /// <summary>Reads the window's real size and keeps the edges that are not being dragged where they are.</summary>
    public bool Settle()
    {
        var changed = Card.Measure();
        var now = Workspace.RectOf(Card);
        Card.X = _edges.HasFlag(Edges.Left) ? _card.Right - now.Width : _card.X;
        Card.Y = _edges.HasFlag(Edges.Top) ? _card.Bottom - now.Height : _card.Y;
        return changed;
    }

    /// <summary>Remembers the new size, so the window keeps it when the manager later moves it back to its old place.</summary>
    public void Finish()
    {
        if (!_ready || !Native.IsWindow(Card.Window.Handle)) return;
        var now = Native.OwnRect(Card.Window.Handle);
        if (Card.Placed is { } placed && placed.Left == _own.Left && placed.Top == _own.Top) Card.Placed = now;
        if (Card.Original is { } o) Card.Original = new Native.RECT { Left = o.Left, Top = o.Top, Right = o.Left + now.Width, Bottom = o.Top + now.Height };
    }

    private bool Prepare()
    {
        var h = Card.Window.Handle;
        if (Native.IsIconic(h) || Native.IsZoomed(h))
        {
            // Minimised and maximised windows cannot have another size, so they become normal windows first.
            if (!_asked) Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE);
            _asked = true;
            return false;
        }
        if (_asked) Native.SetWindowPos(h, _host, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNC);
        Native.GetWindowRect(h, out _outer);
        _own = Native.OwnRect(h);
        _frame = Native.Frame(h);
        _work = Native.WorkArea(h);
        return _ready = true;
    }

    private void Send(Size wanted, bool now)
    {
        var width = Math.Round(Math.Clamp(wanted.Width, MinWidth, Math.Max(_work.Width, _frame.Width)));
        var height = Math.Round(Math.Clamp(wanted.Height, MinHeight, Math.Max(_work.Height, _frame.Height)));
        if (_sent == new Size(width, height) || !now && Environment.TickCount64 - _sentAt < Pause) return;
        (_sent, _sentAt) = (new Size(width, height), Environment.TickCount64);
        // A window that was completely on the screen stays completely on it.
        var x = _frame.Right <= _work.Right ? Math.Max(Math.Min(_frame.Left, _work.Left), Math.Min(_frame.Left, _work.Right - width)) : _frame.Left;
        var y = _frame.Bottom <= _work.Bottom ? Math.Max(Math.Min(_frame.Top, _work.Top), Math.Min(_frame.Top, _work.Bottom - height)) : _frame.Top;
        var scale = _own.Width / (double)Math.Max(1, _outer.Width);
        Native.SetOwnRect(Card.Window.Handle, _own.Left + (x - _frame.Left) * scale, _own.Top + (y - _frame.Top) * scale,
            (width + _outer.Width - _frame.Width) * scale, (height + _outer.Height - _frame.Height) * scale, Native.SWP_ASYNC);
    }
}

/// <summary>
/// Lets the user work in a window that stays behind the manager. The window really has the keyboard, so every key, shortcut
/// and language works. Clicks and scrolling are sent to the spot that matches the one on its picture.
/// </summary>
internal static class DirectInput
{
    private const uint Still = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
    private static bool _scrolling;

    /// <summary>
    /// Hands the keyboard to a window without letting it come in front of <paramref name="host"/>. The host stays covering it
    /// until <see cref="Uncover"/>.
    /// </summary>
    public static async Task<bool> GiveKeyboard(nint window, nint host)
    {
        Cover(host, window);
        if (Native.IsIconic(window)) await Native.ShowQuietly(window, Native.SW_RESTORE);
        Native.SetForegroundWindow(window);
        for (var i = 0; i < 12 && Native.GetForegroundWindow() != window; i++)
        {
            if (i == 3) Native.TakeForeground(window);
            await Task.Delay(15);
        }
        return Native.GetForegroundWindow() == window;
    }

    /// <summary>
    /// Some programs, such as Spotify, pull themselves to the front on every click. Putting them back afterwards is visible as
    /// a flicker, so the host lies above all ordinary windows while the user writes. It stays below everything that is
    /// always on top, such as a small video window. A window that is always on top itself cannot be covered.
    /// </summary>
    public static void Cover(nint host, nint window)
    {
        if (IsOnTop(host) || IsOnTop(window)) return;
        nint lowest = 0;
        Native.EnumWindows((h, _) => { if (IsOnTop(h) && Native.IsWindowVisible(h) && !Native.BelongsTo(h, host)) lowest = h; return true; }, 0);
        if (lowest != 0) Native.SetWindowPos(host, lowest, 0, 0, 0, 0, Still | Native.SWP_NOOWNERZORDER);
        if (!IsOnTop(host)) Native.SetWindowPos(host, Native.HWND_TOPMOST, 0, 0, 0, 0, Still);
    }

    /// <summary>
    /// Makes the host an ordinary window again. When the user went on to another program, that one belongs in front.
    /// </summary>
    public static void Uncover(nint host, nint window)
    {
        if (!IsOnTop(host)) return;
        // When a window closes or gets minimised, Windows brings some other one to the front. The user is still here.
        var gone = !Native.IsWindowVisible(window) || Native.IsIconic(window);
        var next = gone ? 0 : FirstBelow(host);
        // The desktop and the taskbar get the keyboard too, but they do not come to the front.
        if (next != 0 && next != window && next == Native.MainWindowOf(Native.GetForegroundWindow())) Native.SetWindowPos(host, next, 0, 0, 0, 0, Still);
        if (IsOnTop(host)) Native.SetWindowPos(host, Native.HWND_NOTOPMOST, 0, 0, 0, 0, Still);
    }

    /// <summary>The highest ordinary window below another one. For a dialog, the window it belongs to.</summary>
    private static nint FirstBelow(nint window)
    {
        for (var next = Native.GetWindow(window, 2 /* below */); next != 0; next = Native.GetWindow(next, 2))
            if (!IsOnTop(next) && Native.IsWindowVisible(next) && !Native.IsIconic(next) && !Native.IsCloaked(next)) return Native.MainWindowOf(next);
        return 0;
    }

    /// <summary>True while the window, or a dialog that belongs to it, has the keyboard.</summary>
    public static bool HasKeyboard(nint window)
    {
        var current = Native.GetForegroundWindow();
        return current == 0 || Native.BelongsTo(current, window);
    }

    /// <summary>
    /// Some programs pull themselves to the front when they get the keyboard. This puts them back below the manager. The other
    /// way round does not work, because Windows lets no program rise above the one that has the keyboard. Windows that are
    /// always on top stay there, as they would lose that for good.
    /// </summary>
    public static void StayAbove(nint host, nint window)
    {
        if (IsOnTop(window) && Native.GetWindow(window, 4 /* owner */) == 0) return;
        for (var next = Native.GetWindow(host, 2 /* below */); next != 0; next = Native.GetWindow(next, 2)) if (next == window) return;
        Native.SetWindowPos(window, host, 0, 0, 0, 0, Still | Native.SWP_ASYNC);
    }

    /// <summary>The ordinary window lying above this one, so it can be put back below it later. 0 when there is none.</summary>
    public static nint WindowAbove(nint window, nint host)
    {
        for (var next = Native.GetWindow(window, 3 /* above */); next != 0; next = Native.GetWindow(next, 3))
        {
            if (next == host || !Native.IsWindowVisible(next) || Native.IsIconic(next) || Native.IsCloaked(next)) continue;
            return IsOnTop(next) ? 0 : next;
        }
        return 0;
    }

    internal static bool IsOnTop(nint window) => ((long)Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;

    public static void PutBelow(nint window, nint above)
    {
        if (above != 0 && Native.IsWindow(above)) Native.SetWindowPos(window, above, 0, 0, 0, 0, Still | Native.SWP_ASYNC);
    }

    public static void PutLast(nint window) => Native.SetWindowPos(window, Native.HWND_BOTTOM, 0, 0, 0, 0, Still | Native.SWP_ASYNC);

    /// <summary>Where the mouse was last passed on to, as a real screen pixel.</summary>
    public static Point Last { get; private set; }

    private static (nint Target, nint Place) _hovered;

    /// <summary>Moves the mouse over a spot, given as a fraction of the window's width and height.</summary>
    public static void Hover(nint window, Point at)
    {
        var spot = Locate(window, at);
        Last = spot.Screen;
        if (_hovered.Target != spot.Target) Leave();
        var kind = Native.ClassName(spot.Target);
        if (NeedsAutomation(kind)) return;
        Native.PostMessage(spot.Target, Native.WM_MOUSEMOVE, Staying(kind), spot.OwnClient);
        _hovered = (spot.Target, spot.OwnClient);
    }

    /// <summary>Tells the window that the mouse is gone. After an ordinary move, Windows notices by itself that the mouse is elsewhere.</summary>
    public static void Leave()
    {
        if (_hovered.Target != 0) Native.PostMessage(_hovered.Target, Native.WM_MOUSEMOVE, 0, _hovered.Place);
        _hovered = default;
    }

    /// <summary>
    /// Chromium (browsers, Spotify, Discord and so on) asks Windows to report when the mouse leaves. The real mouse is over
    /// the manager, so that report comes at once, and buttons that only show up under the mouse vanish before they can be
    /// clicked. It does not ask during a move with a button held, so these moves claim to hold the hardly used forward button.
    /// </summary>
    private static int Staying(string kind) => kind.StartsWith("Chrome_WidgetWin") ? Native.MK_XBUTTON2 : 0;

    /// <summary>A mouse button pressed on a window's picture, until it comes up again.</summary>
    internal sealed class Touch
    {
        private enum Way { Message, ButtonByName, Automation, Command, Menu, Nothing }

        private static readonly Dictionary<MouseButton, (int Down, int Up, int Held)> Codes = new()
        {
            [MouseButton.Left] = (Native.WM_LBUTTONDOWN, Native.WM_LBUTTONUP, Native.MK_LBUTTON),
            [MouseButton.Right] = (Native.WM_RBUTTONDOWN, Native.WM_RBUTTONUP, Native.MK_RBUTTON),
            [MouseButton.Middle] = (Native.WM_MBUTTONDOWN, Native.WM_MBUTTONUP, Native.MK_MBUTTON),
        };

        private readonly nint _window, _command;
        private readonly Spot _spot;
        private readonly Way _way;
        private readonly int _keys;

        public MouseButton Button { get; }

        /// <summary>False when Windows does not let this app send clicks to the window.</summary>
        public bool Accepted { get; private set; } = true;

        /// <summary>True for programs that can only be clicked by name. They take plain left clicks and nothing else.</summary>
        public bool OnlyClicks => _way == Way.Automation;

        public Touch(nint window, Point at, MouseButton button, int count, int keys)
        {
            (_window, _keys, Button, _spot) = (window, keys, button, Locate(window, at));
            Last = _spot.Screen;
            var kind = Native.ClassName(_spot.Target);
            var part = _spot.Target == _spot.Window ? PartAt(_spot) : 1;
            _command = part switch { 20 => 0xF060 /* close */, 8 => 0xF020 /* minimise */, 9 => Native.IsZoomed(_spot.Window) ? 0xF120 /* restore */ : 0xF030 /* maximise */, _ => 0 };
            _way = part != 1 && button != MouseButton.Left ? Way.Nothing
                : _command != 0 ? Way.Command
                : part == 5 ? Way.Menu
                : part != 1 ? Way.Nothing
                : NeedsAutomation(kind) ? Way.Automation
                // Windows Forms buttons check what lies under the real mouse, which is the manager, so they are pressed by name.
                : button == MouseButton.Left && kind.Contains(".BUTTON.", StringComparison.OrdinalIgnoreCase) ? Way.ButtonByName
                : Way.Message;
            if (_way != Way.Message) return;
            var (down, _, held) = Codes[button];
            if (button == MouseButton.Left && count % 2 == 0) down = Native.WM_LBUTTONDBLCLK;
            Accepted = Native.PostMessage(_spot.Target, Native.WM_MOUSEMOVE, keys | Staying(kind), _spot.OwnClient) && Native.PostMessage(_spot.Target, down, keys | held, _spot.OwnClient);
            _hovered = (_spot.Target, _spot.OwnClient);
        }

        /// <summary>Moves the mouse while the button is held, as for sliders, scroll bars and marking text.</summary>
        public void Move(Point at)
        {
            var own = Follow(at);
            if (_way == Way.Message) Native.PostMessage(_spot.Target, Native.WM_MOUSEMOVE, _keys | Codes[Button].Held, InControl(own));
        }

        public async Task Release(Point at)
        {
            var own = Follow(at);
            // Moving away before letting go calls a click off, as everywhere in Windows.
            var stayed = (Last - _spot.Screen).Length <= 12;
            switch (_way)
            {
                case Way.Message:
                    Native.PostMessage(_spot.Target, Codes[Button].Up, _keys, InControl(own));
                    _hovered = (_spot.Target, InControl(own));
                    break;
                case Way.ButtonByName when stayed: Accepted = Native.PostMessage(_spot.Target, 0xF5 /* BM_CLICK */, 0, 0); break;
                case Way.Automation when stayed && Button == MouseButton.Left: await Task.Run(() => Try(() => Press(PathTo(_spot.Window, _spot.Screen)))); break;
                case Way.Command when stayed: Accepted = Native.PostMessage(_spot.Window, Native.WM_SYSCOMMAND, _command, _spot.OwnScreen); break;
                case Way.Menu when stayed: OpenMenu(own); break;
            }
        }

        /// <summary>Opens a classic menu with the keyboard. A click there would bring the window to the front.</summary>
        private void OpenMenu(Native.POINT own)
        {
            var bar = Native.GetMenu(_spot.Window);
            var item = Enumerable.Range(0, Math.Max(0, Native.GetMenuItemCount(bar))).FirstOrDefault(i =>
                Native.InUnitsOf(_spot.Window, () => Native.GetMenuItemRect(_spot.Window, bar, i, out var r) && own.X >= r.Left && own.X < r.Right && own.Y >= r.Top && own.Y < r.Bottom), -1);
            if (item < 0) return;
            Native.PostMessage(_spot.Window, Native.WM_SYSCOMMAND, 0xF100 /* menu by key */, 0);
            for (var i = 0; i < item; i++) Native.PostMessage(_spot.Window, Native.WM_KEYDOWN, 0x27 /* right */, 1);
            Native.PostMessage(_spot.Window, Native.WM_KEYDOWN, 0x28 /* down */, 1);
        }

        private Native.POINT Follow(Point at)
        {
            var real = Real(_window, at);
            Last = new Point(real.X, real.Y);
            return Own(_spot.Window, real);
        }

        private nint InControl(Native.POINT own) => Native.InUnitsOf(_spot.Window, () => { Native.ScreenToClient(_spot.Target, ref own); return Pack(own.X, own.Y); });

        /// <summary>Which part of a window lies at a spot: 1 its content, 5 its menu bar, 8, 9 and 20 the buttons at the top right, 0 anything else.</summary>
        private static nint PartAt(Spot spot)
        {
            const uint wait = 2; // give up if it hangs
            var x = (short)(spot.OwnScreen & 0xFFFF);
            var y = (short)(spot.OwnScreen >> 16 & 0xFFFF);
            var inside = Native.InUnitsOf(spot.Window, () =>
            {
                Native.GetClientRect(spot.Window, out var content);
                var p = new Native.POINT { X = x, Y = y };
                Native.ScreenToClient(spot.Window, ref p);
                return p.X >= 0 && p.Y >= 0 && p.X < content.Right && p.Y < content.Bottom;
            });
            var part = Native.SendMessageTimeout(spot.Window, Native.WM_NCHITTEST, 0, spot.OwnScreen, wait, 100, out var found) != 0 ? found : 0;
            // Browsers and the like draw their own title bar as part of their content and know best where its buttons are.
            if (inside) return part is 8 or 9 or 20 ? part : 1;
            if (part == 5) return part;
            // For an ordinary title bar the answer above still means the narrower buttons of older Windows versions.
            var bar = new Native.TITLEBARINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.TITLEBARINFOEX>() };
            if (Native.SendMessageTimeout(spot.Window, Native.WM_GETTITLEBARINFOEX, 0, ref bar, wait, 100, out _) == 0) return 0;
            bool On(Native.RECT r) => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
            const uint cannot = 0x8000 | 1; // hidden or greyed out
            if ((bar.MinimiseState & cannot) == 0 && On(bar.Minimise)) return 8;
            if ((bar.MaximiseState & cannot) == 0 && On(bar.Maximise)) return 9;
            return (bar.CloseState & cannot) == 0 && On(bar.Close) ? 20 : 0;
        }
    }

    public static async Task Scroll(nint window, nint host, Point at, int delta, int keys)
    {
        var (over, target, screen, place, _) = Locate(window, at);
        var kind = Native.ClassName(target);
        if (!NeedsAutomation(kind))
        {
            nint wheel = delta << 16 | keys;
            if (target == over || !kind.StartsWith("Chrome_WidgetWin")) { Native.PostMessage(target, Native.WM_MOUSEWHEEL, wheel, place); return; }
            // A browser inside another program (Teams, WhatsApp and so on) ignores the wheel when a different window lies over
            // that spot. So the mouse sees through the manager for the moment, about a millisecond, in which it checks that.
            var style = Native.GetWindowLongPtr(host, Native.GWL_EXSTYLE);
            Native.SetWindowLongPtr(host, Native.GWL_EXSTYLE, style | Native.WS_EX_TRANSPARENT);
            try { Native.SendMessageTimeout(target, Native.WM_MOUSEWHEEL, wheel, place, 2 /* give up if it hangs */, 100, out _); }
            finally { Native.SetWindowLongPtr(host, Native.GWL_EXSTYLE, style); }
            return;
        }
        if (_scrolling) return;
        _scrolling = true;
        try { await Task.Run(() => Try(() => Turn(PathTo(over, screen), delta))); }
        finally { _scrolling = false; }
    }

    /// <summary>A spot: the window there, which can also be a menu or dialog of the one asked for, the control that would receive the mouse, the real screen pixel, and the same place as the control itself counts it.</summary>
    private readonly record struct Spot(nint Window, nint Target, Point Screen, nint OwnScreen, nint OwnClient);

    /// <summary>The menus and dialogs of the window the user is writing in.</summary>
    public static Popups? Popups { get; set; }

    private static Native.POINT Real(nint window, Point at)
    {
        var frame = Native.Frame(window);
        return new Native.POINT { X = frame.Left + (int)(at.X * frame.Width), Y = frame.Top + (int)(at.Y * frame.Height) };
    }

    /// <summary>A screen pixel as a window counts it. Older programs that Windows enlarges count in their own, smaller pixels.</summary>
    private static Native.POINT Own(nint window, Native.POINT real)
    {
        Native.GetWindowRect(window, out var outer);
        var own = Native.OwnRect(window);
        return new Native.POINT
        {
            X = own.Left + (int)((real.X - outer.Left) * (double)own.Width / Math.Max(1, outer.Width)),
            Y = own.Top + (int)((real.Y - outer.Top) * (double)own.Height / Math.Max(1, outer.Height)),
        };
    }

    private static Spot Locate(nint window, Point at)
    {
        var real = Real(window, at);
        if (Popups?.At(real) is { } popup) window = popup;
        var own = Own(window, real);
        return Native.InUnitsOf(window, () =>
        {
            var target = window;
            while (true)
            {
                var p = own;
                Native.ScreenToClient(target, ref p);
                var child = Native.ChildWindowFromPointEx(target, p, 1 | 2 /* skip hidden and disabled */);
                if (child == 0 || child == target) break;
                target = child;
            }
            // Chromium puts an empty helper window over its content; the one around it handles the mouse.
            while (target != window && Native.ClassName(target) is "Chrome_RenderWidgetHostHWND" or "Intermediate D3D Window") target = Native.GetAncestor(target, 1 /* parent */);
            var client = own;
            Native.ScreenToClient(target, ref client);
            return new Spot(window, target, new Point(real.X, real.Y), Pack(own.X, own.Y), Pack(client.X, client.Y));
        });
    }

    private static nint Pack(int x, int y) => (nint)(y << 16 | x & 0xFFFF);

    // ---- Programs that ignore sent mouse clicks (WPF and Store apps) are used through Windows' accessibility interface ----

    private static bool NeedsAutomation(string kind) =>
        kind.StartsWith("HwndWrapper[") || kind.StartsWith("Windows.UI.") || kind.StartsWith("Microsoft.UI.") || kind is "ApplicationFrameWindow" or "ApplicationFrameInputSinkWindow" or "WinUIDesktopWin32WindowClass";

    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException or System.Runtime.InteropServices.COMException or TimeoutException) { }
    }

    /// <summary>All elements at a spot, from the window down to the innermost one. Windows itself only looks at the topmost window.</summary>
    private static List<AutomationElement> PathTo(nint window, Point screen)
    {
        var path = new List<AutomationElement> { AutomationElement.FromHandle(window) };
        var cache = new CacheRequest();
        cache.Add(AutomationElement.BoundingRectangleProperty);
        using (cache.Activate())
            while (path.Count < 60)
            {
                AutomationElement? next = null;
                foreach (AutomationElement child in path[^1].FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition))
                    if (child.Cached.BoundingRectangle is { IsEmpty: false } r && r.Contains(screen)) next = child;
                if (next is null) break;
                path.Add(next);
            }
        return path;
    }

    private static void Press(List<AutomationElement> path)
    {
        for (var i = path.Count - 1; i > 0; i--)
        {
            var e = path[i];
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) { ((InvokePattern)invoke).Invoke(); return; }
            if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) { ((TogglePattern)toggle).Toggle(); return; }
            if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var list) && list is ExpandCollapsePattern { Current.ExpandCollapseState: not ExpandCollapseState.LeafNode and var state } expand)
            {
                if (state == ExpandCollapseState.Expanded) expand.Collapse(); else expand.Expand();
                return;
            }
            if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var item)) { ((SelectionItemPattern)item).Select(); return; }
            if (e.Current.IsKeyboardFocusable) { e.SetFocus(); return; }
        }
    }

    private static void Turn(List<AutomationElement> path, int delta)
    {
        for (var i = path.Count - 1; i > 0; i--)
        {
            if (!path[i].TryGetCurrentPattern(ScrollPattern.Pattern, out var found) || found is not ScrollPattern { Current.VerticallyScrollable: true } scroll) continue;
            for (var n = 0; n < 3; n++) scroll.ScrollVertical(delta > 0 ? ScrollAmount.SmallDecrement : ScrollAmount.SmallIncrement);
            return;
        }
    }
}

/// <summary>
/// The menus, lists and dialogs of the window the user is writing in. Windows draws most menus and lists into the window's
/// picture, at the right spot and in the right size. So they stay with their window, this keeps them behind the manager, and
/// the mouse reaches them through the picture like the window itself. Dialogs and classic menus are missing in the picture.
/// They come to the matching spot in front of the manager, where they are ordinary windows.
/// </summary>
internal sealed class Popups : IDisposable
{
    private readonly nint _window, _host;
    private readonly Func<Point, Point?> _toCanvas;
    private readonly Native.WinEventProc _onShow;
    private readonly List<nint> _hooks = [], _open = [], _moved = [], _dialogs = [];

    /// <param name="toCanvas">Turns a spot in the real window into the same spot on its picture. Both are screen pixels.</param>
    public Popups(nint window, nint host, Func<Point, Point?> toCanvas)
    {
        (_window, _host, _toCanvas, _onShow) = (window, host, toCanvas, OnShow);
        // A program with a browser inside gets its menus from that browser's own process.
        var programs = new HashSet<uint>();
        Native.GetWindowThreadProcessId(window, out var own);
        programs.Add(own);
        Native.EnumChildWindows(window, (child, _) => { Native.GetWindowThreadProcessId(child, out var pid); programs.Add(pid); return true; }, 0);
        foreach (var pid in programs) _hooks.Add(Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_SHOW, 0, _onShow, pid, 0, 0));
        var before = new List<nint>();
        Native.EnumWindows((h, _) => { if (Belongs(h)) before.Add(h); return true; }, 0);
        before.Reverse();
        foreach (var h in before) Take(h);
    }

    /// <summary>True while a dialog of the window is open. It lies in front of the manager, which then must not cover it.</summary>
    public bool HasDialog => _dialogs.Any(Native.IsWindowVisible);

    public void Dispose() { foreach (var hook in _hooks) Native.UnhookWinEvent(hook); _hooks.Clear(); }

    /// <summary>The menu or dialog at a screen pixel, or null when the window itself is there.</summary>
    public nint? At(Native.POINT p)
    {
        foreach (var h in _open)
            if (Native.IsWindowVisible(h) && Native.GetWindowRect(h, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return h;
        return null;
    }

    private bool Belongs(nint h) => h != _window && Native.IsWindowVisible(h) && Native.BelongsTo(h, _window) && !Native.IsCloaked(h);

    private void OnShow(nint hook, uint ev, nint popup, int obj, int child, uint thread, uint time)
    {
        if (_hooks.Count == 0 || obj != 0 || child != 0 || Native.GetAncestor(popup, 2 /* root */) != popup) return;
        // Classic menus and lists have no owner. Their shadows follow them by themselves.
        if (Native.ClassName(popup) is "#32768" or "ComboLBox") MoveToCanvas(popup, false); else if (Belongs(popup)) Take(popup);
    }

    private void Take(nint popup)
    {
        Native.GetWindowRect(popup, out var r);
        if (r.Width <= 0 || r.Height <= 0) return;
        var frame = Native.Frame(_window);
        var dialog = ((long)Native.GetWindowLongPtr(popup, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION;
        if (dialog || r.Width > frame.Width || r.Height > frame.Height) { MoveToCanvas(popup, dialog); return; }
        // Hints only get in the way of the mouse.
        if (((long)Native.GetWindowLongPtr(popup, Native.GWL_EXSTYLE) & (long)Native.WS_EX_TRANSPARENT) == 0)
        {
            _open.RemoveAll(h => h == popup || !Native.IsWindow(h));
            _open.Insert(0, popup);
        }
        // The picture ends where the window ends, so nothing may stick out.
        KeepBehind(popup, Math.Clamp(r.Left, frame.Left, frame.Right - r.Width), Math.Clamp(r.Top, frame.Top, frame.Bottom - r.Height));
    }

    private async void KeepBehind(nint popup, int x, int y)
    {
        Native.SetWindowPos(popup, _host, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_ASYNC);
        // One that takes the keyboard comes to the front once more.
        foreach (var pause in new[] { 60, 200 })
        {
            await Task.Delay(pause);
            if (_hooks.Count == 0 || !Native.IsWindowVisible(popup)) return;
            DirectInput.StayAbove(_host, _window);
            DirectInput.StayAbove(_host, popup);
        }
    }

    /// <summary>For everything that is missing in the picture or does not fit in it.</summary>
    private async void MoveToCanvas(nint popup, bool dialog)
    {
        Native.GetWindowRect(popup, out var r);
        if (r.Width <= 0 || r.Height <= 0) return;
        // A submenu opens beside its menu, which has been moved already.
        var follows = _moved.Any(s => s != popup && Native.IsWindowVisible(s) && Touches(s, r));
        _moved.RemoveAll(s => s == popup || !Native.IsWindow(s));
        _moved.Add(popup);
        if (follows) return;

        var frame = Native.Frame(_window);
        // The spot that stays in place: the middle for a dialog, otherwise the one closest to the mouse, such as the corner of a menu.
        var pin = dialog ? new Point(r.Left + r.Width / 2.0, r.Top + r.Height / 2.0)
            : new Point(Math.Clamp(DirectInput.Last.X, r.Left, r.Right), Math.Clamp(DirectInput.Last.Y, r.Top, r.Bottom));
        if (_toCanvas(dialog ? new Point(frame.Left + frame.Width / 2.0, frame.Top + frame.Height / 2.0) : pin) is not { } spot) return;
        var area = Native.WorkArea(_host);
        var x = Math.Clamp(spot.X - (pin.X - r.Left), area.Left, Math.Max(area.Left, area.Right - r.Width));
        var y = Math.Clamp(spot.Y - (pin.Y - r.Top), area.Top, Math.Max(area.Top, area.Bottom - r.Height));
        const uint still = Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_ASYNC;
        if (dialog)
        {
            _dialogs.RemoveAll(h => h == popup || !Native.IsWindow(h));
            _dialogs.Add(popup);
            DirectInput.Uncover(_host, _window);
        }
        var covered = !dialog && DirectInput.IsOnTop(_host) && !DirectInput.IsOnTop(popup);
        Native.SetWindowPos(popup, covered ? Native.HWND_TOPMOST : Native.HWND_TOP, (int)Math.Round(x), (int)Math.Round(y), 0, 0, still | (dialog || covered ? 0 : Native.SWP_NOZORDER));
        // A dialog that takes the keyboard pulls its window to the front with it. Only the dialog should be there.
        if (dialog)
            foreach (var pause in new[] { 60, 200 })
            {
                await Task.Delay(pause);
                if (_hooks.Count == 0 || !Native.IsWindowVisible(popup)) return;
                DirectInput.StayAbove(_host, _window);
                Native.SetWindowPos(popup, Native.HWND_TOP, 0, 0, 0, 0, still | Native.SWP_NOMOVE);
            }
    }

    private static bool Touches(nint other, Native.RECT r)
    {
        const int near = 24;
        Native.GetWindowRect(other, out var o);
        return r.Left <= o.Right + near && r.Right >= o.Left - near && r.Top <= o.Bottom + near && r.Bottom >= o.Top - near;
    }
}
