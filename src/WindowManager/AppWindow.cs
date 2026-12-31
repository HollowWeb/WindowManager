using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowManager;

/// <summary>A window belonging to another program.</summary>
public sealed class AppWindow(nint handle, uint pid, string path, string appName, string className) : INotifyPropertyChanged
{
    private string _title = "";
    private ImageSource? _icon;

    public nint Handle { get; } = handle;
    public uint Pid { get; } = pid;
    public string Path { get; } = path;
    public string AppName { get; } = appName;
    public string ClassName { get; } = className;

    /// <summary>The name under which Windows knows the app, for example in its notifications. Not every app has one.</summary>
    public string? AppId { get; init; }

    public bool IsApp(string id, string name) =>
        AppId is not null && AppId.Equals(id, StringComparison.OrdinalIgnoreCase) || name.Length > 0 && AppName.Equals(name, StringComparison.CurrentCultureIgnoreCase);

    public string Title
    {
        get => _title;
        set { if (_title != value) { _title = value; Raise(nameof(Title)); } }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set { if (_icon != value) { _icon = value; Raise(nameof(Icon)); } }
    }

    /// <summary>The number of unread messages many chat and mail programs write in their title, as in "(3) WhatsApp". 0 without one.</summary>
    public static int Unread(string title) => UnreadPattern.Match(title) is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan) : 0;

    private static readonly Regex UnreadPattern = new(@"(?<!\S)\(([0-9]{1,4})\+?\)(?!\S)");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Finds the windows a user would recognise as open: roughly what the taskbar and Alt+Tab show.</summary>
public sealed class WindowCatalog
{
    private static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow"];

    private readonly Dictionary<nint, AppWindow> _known = [];
    private readonly Dictionary<string, string> _names = [];
    private readonly uint _self = (uint)Environment.ProcessId;

    public AppWindow? Find(nint hwnd)
    {
        if (!IsUserWindow(hwnd)) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (_known.TryGetValue(hwnd, out var known) && known.Pid == pid) { known.Title = Native.Title(hwnd); return known; }

        var className = Native.ClassName(hwnd);
        var (path, appId) = Native.ProcessInfo(className == "ApplicationFrameWindow" ? HostedProcess(hwnd, pid) : pid);
        var window = new AppWindow(hwnd, pid, path, NameOf(path), className) { Title = Native.Title(hwnd), AppId = Native.AppIdOfWindow(hwnd) ?? appId };
        _known[hwnd] = window;
        LoadIcon(window, appId);
        return window;
    }

    public List<AppWindow> List()
    {
        var result = new List<AppWindow>();
        Native.EnumWindows((hwnd, _) => { if (Find(hwnd) is { } w) result.Add(w); return true; }, 0);
        foreach (var gone in _known.Keys.Where(h => !Native.IsWindow(h)).ToList()) _known.Remove(gone);
        return result;
    }

    private bool IsUserWindow(nint hwnd)
    {
        if (!Native.IsWindowVisible(hwnd)) return false;
        var style = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        var forced = (style & Native.WS_EX_APPWINDOW) != 0;
        if (!forced && ((style & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0 || Native.GetWindow(hwnd, 4 /* GW_OWNER */) != 0)) return false;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        return pid != _self && !Native.IsCloaked(hwnd) && Native.Title(hwnd).Length > 0 && !ShellClasses.Contains(Native.ClassName(hwnd));
    }

    /// <summary>Store apps live inside a shared host window; the real program owns a child window.</summary>
    private static uint HostedProcess(nint frame, uint hostPid)
    {
        var result = hostPid;
        Native.EnumChildWindows(frame, (child, _) =>
        {
            Native.GetWindowThreadProcessId(child, out var pid);
            if (pid == hostPid) return true;
            result = pid;
            return false;
        }, 0);
        return result;
    }

    private string NameOf(string path)
    {
        if (path.Length == 0) return "Unknown app";
        if (_names.TryGetValue(path, out var name)) return name;
        try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return _names[path] = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name.Trim();
    }

    /// <summary>Icons are fetched in the background because a busy program can take a while to answer.</summary>
    private static async void LoadIcon(AppWindow window, string? appId) =>
        window.Icon = await Task.Run(() => PackagedIcon(appId) ?? WindowIcon(window.Handle) ?? FileIcon(window.Path));

    private static ImageSource? WindowIcon(nint hwnd)
    {
        foreach (var kind in new nint[] { 1 /* big */, 2 /* small2 */, 0 /* small */ })
            if (Native.SendMessageTimeout(hwnd, Native.WM_GETICON, kind, 0, 2 /* ABORTIFHUNG */, 200, out var icon) != 0 && icon != 0)
                return FromIcon(icon);
        foreach (var index in new[] { -14 /* GCLP_HICON */, -34 /* GCLP_HICONSM */ })
            if (Native.GetClassLongPtr(hwnd, index) is var icon and not 0) return FromIcon(icon);
        return null;
    }

    private static ImageSource? FromIcon(nint icon)
    {
        try { return Frozen(Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException) { return null; }
    }

    private static ImageSource? PackagedIcon(string? appId) => appId is null ? null : ShellIcon("shell:AppsFolder\\" + appId);
    private static ImageSource? FileIcon(string path) => path.Length == 0 ? null : ShellIcon(path);

    private static ImageSource? ShellIcon(string item)
    {
        nint bitmap = 0;
        try
        {
            Native.SHCreateItemFromParsingName(item, 0, typeof(Native.IShellItemImageFactory).GUID, out var factory);
            if (factory.GetImage(new Native.SIZE { Width = 32, Height = 32 }, 4 /* SIIGBF_ICONONLY */, out bitmap) != 0) return null;
            return Frozen(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or ArgumentException) { return null; }
        finally { if (bitmap != 0) Native.DeleteObject(bitmap); }
    }

    private static BitmapSource Frozen(BitmapSource source) { source.Freeze(); return source; }
}
