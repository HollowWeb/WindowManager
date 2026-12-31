using System.Runtime.InteropServices;
using System.Text;

namespace WindowManager;

/// <summary>Thin P/Invoke layer over the Win32 and DWM calls the app needs.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct TITLEBARINFOEX
    {
        public int Size;
        public RECT Bar;
        public uint BarState, Unused, MinimiseState, MaximiseState, HelpState, CloseState;
        public RECT BarAgain, UnusedPlace, Minimise, Maximise, Help, Close;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int Length, Flags, ShowCmd;
        public POINT Min, Max;
        public RECT Normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct THUMBNAIL
    {
        public int Flags;
        public RECT Destination, Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool ClientOnly;
    }

    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    public const long WS_THICKFRAME = 0x40000, WS_CAPTION = 0xC00000, WS_EX_TOPMOST = 8;
    public const nint WS_EX_TRANSPARENT = 0x20;
    public const int MK_LBUTTON = 1, MK_RBUTTON = 2, MK_SHIFT = 4, MK_CONTROL = 8, MK_MBUTTON = 0x10, MK_XBUTTON2 = 0x40;
    public const nint HWND_TOP = 0, HWND_BOTTOM = 1, HWND_TOPMOST = -1, HWND_NOTOPMOST = -2;
    public const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    public const int SW_SHOWNORMAL = 1, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_MINIMIZE = 6, SW_SHOWMINNOACTIVE = 7, SW_RESTORE = 9;
    public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200, SWP_ASYNC = 0x4000;
    public const int WM_CLOSE = 0x10, WM_STYLECHANGING = 0x7C, WM_HOTKEY = 0x312, WM_GETICON = 0x7F, WM_NCHITTEST = 0x84, WM_GETTITLEBARINFOEX = 0x33F, WM_KEYDOWN = 0x100, WM_SYSCOMMAND = 0x112;
    public const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_NCLBUTTONDOWN = 0xA1, WM_NCRBUTTONDOWN = 0xA4, WM_MOUSEWHEEL = 0x20A;
    public const int HSHELL_FLASH = 0x8006;
    public const uint EVENT_SYSTEM_FOREGROUND = 3, EVENT_SYSTEM_MOVESIZESTART = 0xA, EVENT_SYSTEM_MOVESIZEEND = 0xB, EVENT_OBJECT_SHOW = 0x8002;

    public delegate bool EnumProc(nint hwnd, nint param);
    public delegate void WinEventProc(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32")] public static extern bool EnumWindows(EnumProc proc, nint param);
    [DllImport("user32")] public static extern bool EnumChildWindows(nint parent, EnumProc proc, nint param);
    [DllImport("user32")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] public static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] public static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32")] public static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32", EntryPoint = "GetClassLongPtrW")] public static extern nint GetClassLongPtr(nint hwnd, int index);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder text, int max);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] public static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32")] public static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32")] public static extern bool GetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32")] public static extern bool SetWindowPlacement(nint hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32", SetLastError = true)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] public static extern bool ShowWindowAsync(nint hwnd, int cmd);
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32")] public static extern bool PostMessage(nint hwnd, int msg, nint w, nint l);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW")] public static extern nint SendMessageTimeout(nint hwnd, int msg, nint w, nint l, uint flags, uint ms, out nint result);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW")] public static extern nint SendMessageTimeout(nint hwnd, int msg, nint w, ref TITLEBARINFOEX info, uint flags, uint ms, out nint result);
    [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(nint hwnd, int key, byte alpha, int flags);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32")] public static extern bool ScreenToClient(nint hwnd, ref POINT pt);
    [DllImport("user32")] public static extern nint ChildWindowFromPointEx(nint parent, POINT pt, uint flags);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] public static extern nint GetMenu(nint hwnd);
    [DllImport("user32")] public static extern int GetMenuItemCount(nint menu);
    [DllImport("user32")] public static extern bool GetMenuItemRect(nint hwnd, nint menu, int item, out RECT rect);
    [DllImport("user32")] public static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32")] public static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport("user32")] public static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] public static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("user32")] public static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32", SetLastError = true)] public static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32")] public static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] public static extern uint GetDoubleClickTime();
    [DllImport("user32")] public static extern bool RegisterShellHookWindow(nint hwnd);
    [DllImport("user32")] public static extern bool DeregisterShellHookWindow(nint hwnd);
    [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")] public static extern int RegisterWindowMessage(string name);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("gdi32")] public static extern bool DeleteObject(nint obj);

    public delegate nint SubclassProc(nint hwnd, int msg, nint w, nint l, nuint id, nuint data);
    [DllImport("comctl32")] public static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32")] public static extern nint DefSubclassProc(nint hwnd, int msg, nint w, nint l);

    [DllImport("dwmapi")] public static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumb);
    [DllImport("dwmapi")] public static extern int DwmUnregisterThumbnail(nint thumb);
    [DllImport("dwmapi")] public static extern int DwmUpdateThumbnailProperties(nint thumb, ref THUMBNAIL props);
    [DllImport("dwmapi")] public static extern int DwmQueryThumbnailSourceSize(nint thumb, out SIZE size);
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")] public static extern int DwmGetRect(nint hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi", EntryPoint = "DwmGetWindowAttribute")] public static extern int DwmGetInt(nint hwnd, int attribute, out int value, int size);

    [DllImport("kernel32")] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32")] public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(nint process, ref int length, StringBuilder? id);

    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out nint bitmap); }

    /// <summary>
    /// Brings a window to the front even though the user last clicked in another program, for example the manager after
    /// a window was dropped on the canvas. Windows only allows this while both share their input state.
    /// </summary>
    public static void TakeForeground(nint window)
    {
        // After a click or key press Windows allows this without any tricks. Joining the input of both programs, as below,
        // can leave this one unaware that it is active again: grey title, no shortcuts, text boxes that close at once.
        if (GetForegroundWindow() == window || SetForegroundWindow(window) && GetForegroundWindow() == window) return;
        var current = GetForegroundWindow();
        var other = GetWindowThreadProcessId(current, out _);
        var self = GetCurrentThreadId();
        var attached = other != 0 && other != self && !IsHungAppWindow(current) && AttachThreadInput(self, other, true);
        try { SetWindowPos(window, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE); SetForegroundWindow(window); }
        finally { if (attached) AttachThreadInput(self, other, false); }
    }

    /// <summary>Minimises or restores a window without Windows' flying animation, which would play across the manager.</summary>
    public static async Task ShowQuietly(nint hwnd, int command)
    {
        const int NoTransitions = 3;
        var before = IsIconic(hwnd);
        DwmSetWindowAttribute(hwnd, NoTransitions, 1, sizeof(int));
        try
        {
            ShowWindowAsync(hwnd, command);
            for (var i = 0; i < 50 && IsIconic(hwnd) == before; i++) await Task.Delay(20).ConfigureAwait(false);
        }
        finally { DwmSetWindowAttribute(hwnd, NoTransitions, 0, sizeof(int)); }
    }

    /// <summary>
    /// Runs something in the pixel units a window uses itself. Windows enlarges older programs on monitors with scaling and
    /// lets them count in smaller pixels. Mixing both units gives wrong sizes, most of all between two monitors.
    /// </summary>
    public static T InUnitsOf<T>(nint hwnd, Func<T> action)
    {
        var before = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
        try { return action(); }
        finally { if (before != 0) SetThreadDpiAwarenessContext(before); }
    }

    /// <summary>A window's outline in its own units.</summary>
    public static RECT OwnRect(nint hwnd) => InUnitsOf(hwnd, () => { GetWindowRect(hwnd, out var r); return r; });

    /// <summary>Moves and resizes a window, in its own units.</summary>
    public static void SetOwnRect(nint hwnd, double x, double y, double width, double height, uint flags) =>
        InUnitsOf(hwnd, () => SetWindowPos(hwnd, 0, (int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(width), (int)Math.Round(height), flags | SWP_NOZORDER | SWP_NOACTIVATE));

    public static string Title(nint hwnd)
    {
        var text = new StringBuilder(512);
        GetWindowTextW(hwnd, text, text.Capacity);
        return text.ToString();
    }

    public static string ClassName(nint hwnd)
    {
        var text = new StringBuilder(256);
        GetClassNameW(hwnd, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>The visible outline of a window, without the invisible resize borders GetWindowRect includes.</summary>
    public static RECT Frame(nint hwnd)
    {
        if (DwmGetRect(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var rect, Marshal.SizeOf<RECT>()) != 0)
            GetWindowRect(hwnd, out rect);
        return rect;
    }

    /// <summary>True for windows Windows keeps hidden, such as suspended Store apps or ones on another virtual desktop.</summary>
    public static bool IsCloaked(nint hwnd) => DwmGetInt(hwnd, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0;

    public static RECT WorkArea(nint hwnd)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info);
        return info.Work;
    }

    /// <summary>
    /// True for a window itself and for its dialogs and menus. Windows' own "root owner" misses the dialogs of .NET programs,
    /// because those are not marked as pop-ups.
    /// </summary>
    public static bool BelongsTo(nint hwnd, nint window)
    {
        for (var h = GetAncestor(hwnd, 2 /* root */); h != 0; h = GetWindow(h, 4 /* owner */)) if (h == window) return true;
        return false;
    }

    /// <summary>The visible window that a dialog or menu belongs to in the end, or the window itself.</summary>
    public static nint MainWindowOf(nint hwnd)
    {
        var main = GetAncestor(hwnd, 2 /* root */);
        while (GetWindow(main, 4 /* owner */) is var owner && owner != 0 && IsWindowVisible(owner)) main = owner;
        return main;
    }

    /// <summary>How much Windows enlarges things on the monitor a window is on: 1.5 for 150 %.</summary>
    public static double ScaleOfMonitor(nint hwnd) =>
        GetDpiForMonitor(MonitorFromWindow(hwnd, 2 /* nearest */), 0 /* effective */, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;

    [DllImport("shell32")] private static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid iid, out nint store);
    [DllImport("ole32")] private static extern int PropVariantClear(nint value);

    /// <summary>The app id a window carries itself, as browsers and web apps do.</summary>
    public static unsafe string? AppIdOfWindow(nint hwnd)
    {
        if (SHGetPropertyStoreForWindow(hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out var store) != 0) return null;
        var key = stackalloc byte[20];
        *(Guid*)key = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3");
        *(int*)(key + 16) = 5;
        var value = stackalloc byte[24];
        new Span<byte>(value, 24).Clear();
        try { return Method<nint, nint>(store, 5 /* GetValue */)(store, (nint)key, (nint)value) == 0 && *(short*)value == 31 /* text */ ? Marshal.PtrToStringUni(*(nint*)(value + 8)) : null; }
        finally { PropVariantClear((nint)value); Marshal.Release(store); }
    }

    /// <summary>A method of a COM object by its place in the object's table.</summary>
    public static unsafe delegate* unmanaged<nint, A, B, int> Method<A, B>(nint obj, int slot) where A : unmanaged where B : unmanaged =>
        (delegate* unmanaged<nint, A, B, int>)(*(nint**)obj)[slot];

    /// <summary>Path of the program file and, for packaged (Store) apps, the app id used to look up its icon.</summary>
    public static (string Path, string? AppId) ProcessInfo(uint pid)
    {
        var process = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == 0) return ("", null);
        try
        {
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, path, ref size)) path.Clear();
            var length = 0;
            string? id = null;
            GetApplicationUserModelId(process, ref length, null);
            if (length > 0)
            {
                var text = new StringBuilder(length);
                if (GetApplicationUserModelId(process, ref length, text) == 0) id = text.ToString();
            }
            return (path.ToString(), id);
        }
        finally { CloseHandle(process); }
    }
}
