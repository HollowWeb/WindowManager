using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindowManager;

public partial class MainWindow : Window
{
    private const int ShowKey = 1, AddKey = 2, NextKey = 3, PreviousKey = 4, GroupKey = 10 /* 11 to 19 lead to the groups */;
    private readonly Settings _settings;
    private readonly Workspace _space;
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _message = new() { Interval = TimeSpan.FromSeconds(7) };
    private readonly Native.WinEventProc _onMoveSize, _onForeground;
    private readonly Native.SubclassProc _keepLayered;
    private readonly ICollectionView _managed, _others;
    private nint _handle, _hook, _foregroundHook;
    private Native.RECT _dragStart;
    private int _shellMessage;
    private readonly HashSet<int> _groupKeys = [];
    private bool _syncingZoom, _switchKeys;

    public MainWindow(Settings settings)
    {
        _settings = settings;
        _space = new Workspace(settings);
        InitializeComponent();
        Canvas.Attach(_space, settings);
        _onMoveSize = OnWindowMoved;
        _onForeground = (_, _, window, _, _, _, _) =>
        {
            Canvas.CheckTyping();
            _space.Seen(window);
            if (Canvas.Typing?.Window.Handle != window) _space.KeepOpen(window);
        };
        _keepLayered = KeepLayered;

        _managed = CollectionViewSource.GetDefaultView(_space.Cards);
        _others = CollectionViewSource.GetDefaultView(_space.Others);
        _managed.Filter = o => o is Card c && (Found(c.Label) || Found(c.Window.Title) || Found(c.Window.AppName));
        _others.Filter = o => o is AppWindow w && (Found(w.Title) || Found(w.AppName));
        (ManagedList.ItemsSource, OtherList.ItemsSource) = (_managed, _others);

        _space.Changed += () => { _save.Start(); UpdateState(); };
        _space.Others.CollectionChanged += (_, _) => UpdateState();
        _space.Message += ShowMessage;
        Canvas.Message += ShowMessage;
        Canvas.ViewChanged += UpdateView;
        Canvas.TypingChanged += () => { ApplyWindowStyle(); UpdateSwitchKeys(); _message.Stop(); StatusText.Text = Idle; };
        _follow.Tick += (_, _) => { FollowWindows(); LookForNotifications(); };
        _save.Tick += (_, _) => { _save.Stop(); _space.Save(Canvas.Camera); };
        _message.Tick += (_, _) => { _message.Stop(); StatusText.Text = Idle; };
        StatusText.Text = Idle;
        Sidebar.Visibility = settings.SidebarOpen ? Visibility.Visible : Visibility.Collapsed;
        PreviewKeyDown += OnShortcut;
        // After a mouse click on a button or list entry, keys such as Del and 1 to 6 should act on the canvas again.
        // Not for the Mark button: moving the focus would close the menu it just opened.
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource != MarkButton && InputManager.Current.MostRecentInputDevice is MouseDevice) Canvas.Focus(); }));
        StateChanged += (_, _) =>
        {
            var hidden = WindowState == WindowState.Minimized;
            _follow.Interval = TimeSpan.FromSeconds(hidden ? 4 : 1);
            if (hidden) { Canvas.StopTyping(); _ = _space.MinimiseAgain(); }
        };
        Activated += (_, _) => { if (_handle == 0) return; UpdateSwitchKeys(); FollowWindows(); };
        Deactivated += (_, _) => UpdateSwitchKeys();
        RestoreBounds();
    }

    private bool Found(string text) => SearchBox.Text.Trim() is var q && (q.Length == 0 || text.Contains(q, StringComparison.CurrentCultureIgnoreCase));

    // ---- Start and exit ----

    private new void RestoreBounds()
    {
        if (_settings.WindowBounds is [var x, var y, var w, var h] && w >= MinWidth && h >= MinHeight &&
            new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight).Contains(new Rect(x + 60, y + 10, w / 3, 40)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (x, y, w, h);
        }
        if (_settings.Maximised) WindowState = WindowState.Maximized;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        _space.Host = _handle;
        HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
        Native.SetWindowSubclass(_handle, _keepLayered, 1, 0);
        _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MOVESIZESTART, Native.EVENT_SYSTEM_MOVESIZEEND, 0, _onMoveSize, 0, 0, 2 /* skip own process */);
        _foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, 0, _onForeground, 0, 0, 0);
        // Windows tells the taskbar, and any window that asks, when a program wants attention.
        _shellMessage = Native.RegisterWindowMessage("SHELLHOOK");
        Native.RegisterShellHookWindow(_handle);
        ApplySettings();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Canvas.SetCamera(_space.Load());
        UpdateState();
        _follow.Start();
        Canvas.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _follow.Stop();
        SaveAll();
        Native.UnhookWinEvent(_hook);
        Native.UnhookWinEvent(_foregroundHook);
        Native.DeregisterShellHookWindow(_handle);
        Canvas.StopTyping();
        _space.Release();
    }

    public void SaveBeforeShutdown() { SaveAll(); _space.Freeze(); }

    private void SaveAll()
    {
        _settings.Maximised = WindowState == WindowState.Maximized;
        var b = base.RestoreBounds;
        if (!b.IsEmpty) _settings.WindowBounds = [b.X, b.Y, b.Width, b.Height];
        Store.Save("settings.json", _settings);
        _space.Save(Canvas.Camera);
    }

    /// <summary>Applies everything the settings window can change. Returns shortcuts Windows refused.</summary>
    public List<string> ApplySettings()
    {
        ApplyWindowStyle();
        var refused = new List<string>();
        // The switching keys are tried too, to find out whether they are free.
        foreach (var (id, keys) in new[] { (ShowKey, _settings.ShowHotkey), (AddKey, _settings.AddHotkey), (NextKey, _settings.NextHotkey), (PreviousKey, _settings.PreviousHotkey) })
            if (!Register(id, keys)) refused.Add(keys);
        foreach (var key in _groupKeys) Native.UnregisterHotKey(_handle, GroupKey + key);
        _groupKeys.Clear();
        refused.AddRange(UpdateGroupKeys(true));
        _switchKeys = true;
        UpdateSwitchKeys();
        if (!_settings.Alerts) foreach (var c in _space.Cards) _space.Seen(c);
        if (refused.Count > 0) ShowMessage($"{string.Join(" and ", refused)} is already used by another app. Pick a different shortcut in Settings.");
        Canvas.RequestFrame();
        UpdateState();
        return refused;
    }

    private bool Register(int id, string keys)
    {
        Native.UnregisterHotKey(_handle, id);
        return !Shortcut.TryParse(keys, out var modifiers, out var key) || Native.RegisterHotKey(_handle, id, modifiers | 0x4000 /* no repeat */, key);
    }

    /// <summary>
    /// The keys for switching windows only belong to the manager while the user is in it or writes from it. Other programs,
    /// such as code editors, use the same keys for something else.
    /// </summary>
    private void UpdateSwitchKeys()
    {
        var wanted = IsActive || Canvas.Typing is not null;
        UpdateGroupKeys();
        if (wanted == _switchKeys) return;
        _switchKeys = wanted;
        foreach (var (id, keys) in new[] { (NextKey, _settings.NextHotkey), (PreviousKey, _settings.PreviousHotkey) })
            if (wanted) Register(id, keys); else Native.UnregisterHotKey(_handle, id);
    }

    /// <summary>
    /// Takes the keys of the groups on the canvas, under the same condition as the keys above, and gives all others back.
    /// Returns the ones that Windows refused.
    /// </summary>
    private List<string> UpdateGroupKeys(bool always = false)
    {
        var refused = new List<string>();
        for (var key = 1; key <= Workspace.GroupKeys; key++)
        {
            var keys = _settings.GroupKey(key);
            var wanted = (always || IsActive || Canvas.Typing is not null) && keys is not null && _space.GroupWithKey(key) is not null;
            if (wanted == _groupKeys.Contains(key)) continue;
            if (!wanted) { Native.UnregisterHotKey(_handle, GroupKey + key); _groupKeys.Remove(key); }
            else if (Register(GroupKey + key, keys!)) _groupKeys.Add(key);
            else refused.Add(keys!);
        }
        return refused;
    }

    private bool SeeThrough => _settings.KeepCoveredLive || Canvas.Typing is not null;

    /// <summary>
    /// Browsers stop drawing when an opaque window covers them completely. One step below opaque keeps them going.
    /// That is always needed while the user writes in a window that lies behind this one. During that time a click on this
    /// window must not take the keyboard either, and Windows only respects that when it is part of the window's style.
    /// </summary>
    private void ApplyWindowStyle()
    {
        var style = (long)Native.GetWindowLongPtr(_handle, Native.GWL_EXSTYLE);
        var wanted = style & ~(Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE);
        if (SeeThrough) wanted |= Native.WS_EX_LAYERED;
        if (Canvas.Typing is not null) wanted |= Native.WS_EX_NOACTIVATE;
        if (wanted != style) Native.SetWindowLongPtr(_handle, Native.GWL_EXSTYLE, (nint)wanted);
        if (SeeThrough) Native.SetLayeredWindowAttributes(_handle, 0, 254, 2 /* LWA_ALPHA */);
    }

    // ---- Real windows ----

    private void FollowWindows() => _space.Refresh(WindowState != WindowState.Minimized);

    private NotificationWatch? _notifications;
    private bool _looking;
    private int _ticks;

    /// <summary>Many apps only show a Windows notification when they want something. Every second tick is often enough to look.</summary>
    private async void LookForNotifications()
    {
        if (!_settings.Alerts || !_settings.WatchNotifications) { _notifications = null; return; }
        if (_looking || ++_ticks % 2 != 0) return;
        _looking = true;
        var watch = _notifications ??= new NotificationWatch();
        try { foreach (var (id, name) in await Task.Run(watch.News)) _space.Notified(id, name); }
        finally { _looking = false; }
    }

    /// <summary>
    /// WPF removes the layered flag from every style change, because it only expects it on its own transparent windows.
    /// This runs around WPF's handling and puts the flag back while it is needed.
    /// </summary>
    private nint KeepLayered(nint hwnd, int msg, nint w, nint l, nuint id, nuint data)
    {
        var result = Native.DefSubclassProc(hwnd, msg, w, l);
        if (msg == Native.WM_STYLECHANGING && (int)w == Native.GWL_EXSTYLE && SeeThrough)
            Marshal.WriteInt32(l, 4, Marshal.ReadInt32(l, 4) | (int)Native.WS_EX_LAYERED);
        return result;
    }

    private nint OnMessage(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_MOUSEWHEEL)
        {
            // While another window has the keyboard, the message itself does not always know about Shift and Ctrl.
            Canvas.HeldKeys = (int)w & (Native.MK_SHIFT | Native.MK_CONTROL);
            if (Native.GetAsyncKeyState(0x10) < 0) Canvas.HeldKeys |= Native.MK_SHIFT;
            if (Native.GetAsyncKeyState(0x11) < 0) Canvas.HeldKeys |= Native.MK_CONTROL;
        }
        // While writing in a window, a click on a picture is passed on. A click anywhere else means the user wants the manager.
        if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_NCLBUTTONDOWN or Native.WM_NCRBUTTONDOWN)
        {
            var (onCanvas, left) = (msg is not (Native.WM_NCLBUTTONDOWN or Native.WM_NCRBUTTONDOWN), msg == Native.WM_LBUTTONDOWN);
            var passOn = onCanvas && Native.GetCursorPos(out var cursor) && (left && Canvas.IsEcho(cursor) || Canvas.ClickGoesThrough(cursor, left));
            if (!passOn && Canvas.StopTypingByClick()) ComeForward();
        }
        if (msg == _shellMessage && (int)w == Native.HSHELL_FLASH) _space.Alert(l);
        // Letting go of Alt after a shortcut would otherwise open the window's menu, which then swallows the next key.
        if (msg == Native.WM_SYSCOMMAND && ((int)w & 0xFFF0) == 0xF100 /* menu by key */ && l == 0) handled = true;
        if (msg != Native.WM_HOTKEY) return 0;
        handled = true;
        if (w is NextKey or PreviousKey) Canvas.WriteInNext(w == NextKey ? 1 : -1);
        else if (w > GroupKey && w <= GroupKey + Workspace.GroupKeys)
        {
            if (Canvas.StopTypingByClick()) ComeForward();
            Canvas.JumpTo((int)w - GroupKey);
        }
        else if (w == ShowKey)
        {
            // While writing, another window has the keyboard, but the user is still looking at the manager.
            if (Canvas.Typing is not null) { Canvas.StopTyping(); Native.TakeForeground(_handle); }
            else if (!IsActive) { ComeForward(); Canvas.BackToOverview(); return 0; }
            WindowState = WindowState.Minimized;
        }
        else if (w == AddKey)
        {
            var target = Native.GetForegroundWindow();
            if (_space.IsManaged(target)) { ComeForward(); Canvas.Reveal(_space.Cards.First(c => c.Window.Handle == target)); }
            else if (_space.Find(target) is { } window) { ComeForward(); Canvas.AddAt([window], Canvas.Center); }
        }
        return 0;
    }

    public void ComeForward()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Native.TakeForeground(_handle);
        Activate();
        // Windows finishes switching a little later, which would undo a focus set right now.
        Dispatcher.BeginInvoke(FocusUnderMouse, DispatcherPriority.Background);
    }

    /// <summary>Lets the next key press go to the box the user clicked, otherwise to the canvas.</summary>
    private void FocusUnderMouse()
    {
        // An open menu or a pressed button holds the mouse and must keep the focus.
        if (!IsActive || Mouse.Captured is { } holder && holder != Canvas && holder is not TextBoxBase) return;
        for (var e = Mouse.DirectlyOver as Visual; e is not null; e = VisualTreeHelper.GetParent(e) as Visual)
            if (e is TextBoxBase box) { box.Focus(); return; }
        Canvas.Focus();
    }

    /// <summary>Notices when the user finishes dragging any window, to catch ones dropped on the canvas.</summary>
    private void OnWindowMoved(nint hook, uint ev, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (obj != 0 || WindowState == WindowState.Minimized) return;
        if (ev == Native.EVENT_SYSTEM_MOVESIZESTART) { Native.GetWindowRect(hwnd, out _dragStart); return; }

        Native.GetWindowRect(hwnd, out var now);
        Native.GetCursorPos(out var cursor);
        if (!Canvas.Covers(cursor, out var world) || !IsDirectlyBelow(hwnd, cursor)) return;
        if (_space.Cards.FirstOrDefault(c => c.Window.Handle == hwnd) is { } card) { if (card.Placed is not null) Canvas.SyncWithWindow(card); return; }
        var moved = now.Left != _dragStart.Left || now.Top != _dragStart.Top;
        var resized = now.Width != _dragStart.Width || now.Height != _dragStart.Height;
        if (!_settings.AddByDragging || !moved || resized || _space.Find(hwnd) is not { } window) return;
        Canvas.AddAt([window], world);
        if (_space.IsManaged(hwnd)) ComeForward();
    }

    /// <summary>True when nothing but the dragged window lies between the cursor and this window.</summary>
    private bool IsDirectlyBelow(nint hwnd, Native.POINT p)
    {
        for (var next = Native.GetWindow(hwnd, 2 /* next below */); next != 0; next = Native.GetWindow(next, 2))
        {
            if (next == _handle) return true;
            if (!Native.IsWindowVisible(next) || Native.IsIconic(next) || Native.IsCloaked(next)) continue;
            var r = Native.Frame(next);
            if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return false;
        }
        return false;
    }

    // ---- What the window shows ----

    private void UpdateState()
    {
        var count = _space.Cards.Count;
        CountText.Text = $"{count} of {_settings.MaxWindows}";
        EmptyState.Visibility = _space.Items.Any() ? Visibility.Collapsed : Visibility.Visible;
        AddAllButton.IsEnabled = EmptyAdd.IsEnabled = _space.Others.Count > 0;
        TidyButton.IsEnabled = _space.Items.Any();
        UpdateGroupKeys();
        var searching = SearchBox.Text.Trim().Length > 0;
        ManagedEmpty.Text = !_managed.IsEmpty ? "" : searching ? "No match" : "Nothing here yet";
        OtherEmpty.Text = !_others.IsEmpty ? "" : searching ? "No match" : "Every open window is on the canvas";
        ManagedEmpty.Visibility = _managed.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        OtherEmpty.Visibility = _others.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        UpdateView();
    }

    private static readonly double ZoomRange = Math.Log(CanvasView.MaxZoom / CanvasView.MinZoom);

    private void UpdateView()
    {
        GroupButton.IsEnabled = MarkButton.IsEnabled = _space.Items.Any();
        ZoomText.Content = $"{Canvas.Zoom * 100:0} %";
        _syncingZoom = true;
        if (!ZoomSlider.IsMouseCaptureWithin) ZoomSlider.Value = Math.Log(Canvas.Zoom / CanvasView.MinZoom) / ZoomRange;
        _syncingZoom = false;
    }

    private string Idle => Canvas.Typing is { } c ? $"Writing in “{c.Label}”  ·  {_settings.NextHotkey} for the next window  ·  Click another picture to switch, or empty space to stop"
        : _settings.ClickToWrite ? $"Click a picture to write in it  ·  {(_settings.OpenMode == OpenMode.Write ? "" : "Double-click a title to open the window  ·  ")}Drag to move  ·  Scroll to zoom  ·  Drag an edge to resize"
        : $"Drag empty space to move around  ·  Scroll to zoom  ·  Double-click a window to {(_settings.OpenMode == OpenMode.Write ? "write in it from here" : "open it  ·  W to write in it from here")}  ·  Drag an edge to resize";

    private void ShowMessage(string text)
    {
        StatusText.Text = text;
        _message.Stop();
        _message.Start();
    }

    // ---- Toolbar, list and shortcuts ----

    private void OnSidebar(object s, RoutedEventArgs e) => ToggleSidebar();
    private void OnAddAll(object s, RoutedEventArgs e) => Canvas.AddAt([.. _space.Others], Canvas.Center);
    private void OnGroup(object s, RoutedEventArgs e) => Canvas.GroupSelected();
    private void OnNote(object s, RoutedEventArgs e) => Canvas.AddNote();
    private void OnTidy(object s, RoutedEventArgs e) => Canvas.TidyUp();
    private void OnFit(object s, RoutedEventArgs e) => Canvas.FitAll();
    private void OnZoomIn(object s, RoutedEventArgs e) => Canvas.ZoomBy(1.25);
    private void OnZoomOut(object s, RoutedEventArgs e) => Canvas.ZoomBy(0.8);
    private void OnZoomFull(object s, RoutedEventArgs e) => Canvas.ZoomTo(1);
    private void OnZoomSlider(object s, RoutedPropertyChangedEventArgs<double> e) { if (!_syncingZoom && IsLoaded) Canvas.ZoomTo(CanvasView.MinZoom * Math.Exp(e.NewValue * ZoomRange)); }
    private void OnSettings(object s, RoutedEventArgs e) => OpenSettings();

    private void OnMark(object s, RoutedEventArgs e)
    {
        if (Canvas.Selected.Count == 0) { ShowMessage("Click a window first to select it, then choose a colour. The circle on each card works too."); Canvas.Focus(); return; }
        var menu = Canvas.MarkMenu([.. Canvas.Selected]);
        menu.Closed += (_, _) => Canvas.Focus();
        (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (MarkButton, PlacementMode.Bottom, true);
    }

    private void ToggleSidebar()
    {
        _settings.SidebarOpen = !_settings.SidebarOpen;
        Sidebar.Visibility = _settings.SidebarOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSettings()
    {
        new SettingsWindow(_settings, ApplySettings) { Owner = this }.ShowDialog();
        Store.Save("settings.json", _settings);
        if (!_message.IsEnabled) StatusText.Text = Idle;
        Canvas.Focus();
    }

    private void OnManagedClick(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is Card c) Canvas.Reveal(c); }
    private void OnManagedDoubleClick(object s, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left && ((FrameworkElement)s).DataContext is Card c) _ = Canvas.Open(c); }
    private void OnOtherClick(object s, RoutedEventArgs e) { if (((FrameworkElement)s).DataContext is AppWindow w) Canvas.AddAt([w], Canvas.Center); }

    private Point _listDown;
    private void OnOtherDown(object s, MouseButtonEventArgs e) => _listDown = e.GetPosition(this);

    private void OnOtherMove(object s, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(this) - _listDown).Length < 6 || ((FrameworkElement)s).DataContext is not AppWindow w) return;
        ((UIElement)s).ReleaseMouseCapture();
        DragDrop.DoDragDrop((DependencyObject)s, new DataObject(CanvasView.DragFormat, w), DragDropEffects.Copy);
    }

    private void OnSearch(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _managed.Refresh();
        _others.Refresh();
        Canvas.Filter = SearchBox.Text;
        UpdateState();
    }

    private void OnSearchKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Text = ""; Canvas.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && _managed.Cast<Card>().FirstOrDefault() is { } hit) { Canvas.Reveal(hit); e.Handled = true; }
    }

    private void OnShortcut(object s, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || (SearchBox.IsKeyboardFocused && e.Key is Key.Z)) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F: if (!_settings.SidebarOpen) ToggleSidebar(); SearchBox.Focus(); SearchBox.SelectAll(); break;
            case Key.B: ToggleSidebar(); break;
            case Key.G: Canvas.GroupSelected(); break;
            case Key.T: Canvas.TidyUp(); break;
            case Key.Z: _space.Undo(); break;
            case Key.D0 or Key.NumPad0: Canvas.FitAll(); break;
            case Key.D1 or Key.NumPad1: Canvas.ZoomTo(1); break;
            case Key.OemPlus or Key.Add: Canvas.ZoomBy(1.25); break;
            case Key.OemMinus or Key.Subtract: Canvas.ZoomBy(0.8); break;
            case Key.OemComma: OpenSettings(); break;
            default: e.Handled = false; break;
        }
    }
}

/// <summary>Turns a card's mark number into the coloured dot in the list.</summary>
public sealed class MarkConverter : IValueConverter
{
    public static readonly MarkConverter Instance = new();
    public object Convert(object value, Type target, object parameter, CultureInfo culture) => value is int mark and > 0 ? Palette.MarkBrush(mark) : Brushes.Transparent;
    public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Reads and writes shortcuts such as "Ctrl+Alt+W".</summary>
public static class Shortcut
{
    public static bool TryParse(string text, out uint modifiers, out uint key)
    {
        (modifiers, key) = (0, 0);
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        foreach (var part in parts[..^1])
            switch (part)
            {
                case "Alt": modifiers |= 1; break;
                case "Ctrl": modifiers |= 2; break;
                case "Shift": modifiers |= 4; break;
                case "Win": modifiers |= 8; break;
                default: return false;
            }
        if (!Enum.TryParse<Key>(parts[^1].Length == 1 && char.IsAsciiDigit(parts[^1][0]) ? "D" + parts[^1] : parts[^1], out var parsed)) return false;
        key = (uint)KeyInterop.VirtualKeyFromKey(parsed);
        return key != 0 && modifiers != 0;
    }

    /// <summary>Describes a key press, or null while only modifiers are held or none is.</summary>
    public static string? Describe(ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.DeadCharProcessed) return null;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0) return null;
        var text = "";
        if (modifiers.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
        if (modifiers.HasFlag(ModifierKeys.Alt)) text += "Alt+";
        if (modifiers.HasFlag(ModifierKeys.Shift)) text += "Shift+";
        if (modifiers.HasFlag(ModifierKeys.Windows)) text += "Win+";
        return text + (key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString() : key.ToString());
    }
}
