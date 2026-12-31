using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace WindowManager.Tests;

/// <summary>Uses real windows far outside the screen. None of them takes the keyboard.</summary>
public class OrderTests
{
    [DllImport("user32")] private static extern bool BringWindowToTop(nint hwnd);

    private static nint Open(List<Window> open, Window? owner = null, bool top = false)
    {
        var w = new Window { Title = "order test", Left = -20000, Top = -20000, Width = 400, Height = 300, ShowActivated = false, ShowInTaskbar = false, Topmost = top, Owner = owner };
        open.Add(w);
        w.Show();
        return new WindowInteropHelper(w).Handle;
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        for (var next = Native.GetWindow(upper, 2 /* below */); next != 0; next = Native.GetWindow(next, 2)) if (next == lower) return true;
        return false;
    }

    private static void WithWindows(Action<List<Window>> test) => CanvasTests.OnUiThread(() =>
    {
        var open = new List<Window>();
        try { test(open); }
        finally { foreach (var w in Enumerable.Reverse(open)) w.Close(); }
    });

    [Fact]
    public void A_window_that_pulls_itself_to_the_front_stays_covered_while_the_user_writes_in_it() => WithWindows(open =>
    {
        var (window, host) = (Open(open), Open(open));
        BringWindowToTop(window);
        Assert.True(IsAbove(window, host)); // The flicker in Spotify: without cover it comes in front.

        DirectInput.Cover(host, window);
        Assert.True(IsAbove(host, window));
        BringWindowToTop(window);
        Assert.True(IsAbove(host, window));
        Native.SetWindowPos(window, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Assert.True(IsAbove(host, window));

        DirectInput.Uncover(host, window);
        Assert.False(DirectInput.IsOnTop(host));
    });

    [Fact]
    public void A_click_on_the_picture_does_not_bring_such_a_window_in_front() => WithWindows(open =>
    {
        var (jumper, host) = (new Jumper("order test", -20000, -20000, 400, 300), Open(open));
        try
        {
            for (var i = 0; i < 3; i++)
            {
                if (i > 0) DirectInput.Cover(host, jumper.Handle);
                _ = new DirectInput.Touch(jumper.Handle, new Point(0.5, 0.5), MouseButton.Left, 1, 0).Release(new Point(0.5, 0.5));
                var until = Environment.TickCount64 + 2000;
                while (jumper.Clicks <= i && Environment.TickCount64 < until) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.Equal(i + 1, jumper.Clicks);
                Assert.Equal(i > 0, IsAbove(host, jumper.Handle)); // The first one shows the problem.
            }
        }
        finally { jumper.Close(); }
    });

    [Fact]
    public void A_dialog_comes_in_front_of_the_manager_but_its_window_does_not() => WithWindows(open =>
    {
        var (window, host) = (Open(open), Open(open));
        DirectInput.Cover(host, window);
        var popups = new Popups(window, host, p => p);
        try
        {
            var dialog = Open(open, open[0]);
            var until = Environment.TickCount64 + 2000;
            while (!IsAbove(dialog, host) && Environment.TickCount64 < until) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.True(popups.HasDialog);
            Assert.True(IsAbove(dialog, host));
            Assert.True(IsAbove(host, window));
            open[^1].Close();
            open.RemoveAt(open.Count - 1);
            Assert.False(popups.HasDialog);
        }
        finally { popups.Dispose(); }
    });

    [Fact]
    public void Dialogs_of_dotnet_programs_belong_to_their_window() => WithWindows(open =>
    {
        var window = Open(open);
        var (dialog, other) = (Open(open, open[0]), Open(open));
        Assert.True(Native.BelongsTo(dialog, window));
        Assert.Equal(window, Native.MainWindowOf(dialog));
        Assert.True(Native.BelongsTo(window, window));
        Assert.False(Native.BelongsTo(window, dialog));
        Assert.False(Native.BelongsTo(other, window));
        Assert.False(Native.BelongsTo(0, window));
    });

    [Fact]
    public void Windows_that_are_always_on_top_stay_above_the_manager() => WithWindows(open =>
    {
        var (video, window, host) = (Open(open, top: true), Open(open), Open(open));
        DirectInput.Cover(host, window);
        Assert.True(IsAbove(video, host));
        Assert.True(IsAbove(host, window));
        DirectInput.Uncover(host, window);
        Assert.True(IsAbove(video, host));

        // Such a window cannot be covered, so the manager does not try.
        DirectInput.Cover(host, video);
        Assert.False(DirectInput.IsOnTop(host));
    });

    [Fact]
    public void The_manager_becomes_an_ordinary_window_again_when_the_window_is_gone() => WithWindows(open =>
    {
        var (window, host) = (Open(open), Open(open));
        DirectInput.Cover(host, window);
        Assert.True(DirectInput.IsOnTop(host));
        open[0].Close();
        open.RemoveAt(0);
        DirectInput.Uncover(host, window);
        Assert.False(DirectInput.IsOnTop(host));
    });
}

/// <summary>A plain window that takes clicks as messages, as Chromium programs do, and pulls itself to the front on each one like Spotify.</summary>
internal sealed class Jumper
{
    private delegate nint WndProc(nint hwnd, uint msg, nint w, nint l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS { public uint Style; public WndProc Proc; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public string? Menu; public string Name; }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WNDCLASS c);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] private static extern nint DefWindowProcW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);

    private readonly WndProc _proc;
    public nint Handle { get; }
    public int Clicks { get; private set; }

    public Jumper(string title, int x, int y, int width, int height, Action<uint>? onMessage = null)
    {
        _proc = (h, msg, w, l) =>
        {
            if (msg == 0x201 /* left button down */) { Clicks++; if (onMessage is not null) SetForegroundWindow(h); BringWindowToTop(h); }
            onMessage?.Invoke(msg);
            return DefWindowProcW(h, msg, w, l);
        };
        var c = new WNDCLASS { Proc = _proc, Name = "Chrome_WidgetWin_Test" + Guid.NewGuid().ToString("N"), Background = 6 };
        RegisterClassW(ref c);
        Handle = CreateWindowExW(0, c.Name, title, 0x10CF0000 /* ordinary and visible */ & ~0x10000000u, x, y, width, height, 0, 0, 0, 0);
        Native.ShowWindowAsync(Handle, 8 /* visible, without taking the keyboard */);
    }

    public void Close() => DestroyWindow(Handle);
}
