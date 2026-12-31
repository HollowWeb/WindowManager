using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WindowManager;

/// <summary>Every change takes effect immediately, so there is nothing to confirm.</summary>
public partial class SettingsWindow : Window
{
    private readonly Settings _settings;
    private readonly Func<List<string>> _apply;
    private readonly bool _ready;
    private readonly (TextBox Box, Func<string> Get, Action<string> Set)[] _keys;

    public SettingsWindow(Settings settings, Func<List<string>> apply)
    {
        (_settings, _apply) = (settings, apply);
        InitializeComponent();
        ThemeBox.SelectedIndex = (int)settings.Theme;
        (LimitSlider.Minimum, LimitSlider.Maximum, LimitSlider.Value) = (Settings.LowestLimit, Settings.HighestLimit, settings.MaxWindows);
        LiveBox.IsChecked = settings.LivePreviews;
        CoveredBox.IsChecked = settings.KeepCoveredLive;
        CoveredBox.IsEnabled = settings.LivePreviews;
        OpenBox.SelectedIndex = (int)settings.OpenMode;
        (ClickBox.IsChecked, ZoomBox.IsChecked) = (settings.ClickToWrite, settings.ZoomToWrite);
        (AlertBox.IsChecked, NoticeBox.IsChecked, NoticeBox.IsEnabled) = (settings.Alerts, settings.WatchNotifications, settings.Alerts);
        DragBox.IsChecked = settings.AddByDragging;
        GroupBox.SelectedIndex = (int)settings.GroupKeys;
        _keys =
        [
            (ShowKeys, () => settings.ShowHotkey, k => settings.ShowHotkey = k),
            (AddKeys, () => settings.AddHotkey, k => settings.AddHotkey = k),
            (NextKeys, () => settings.NextHotkey, k => settings.NextHotkey = k),
            (PreviousKeys, () => settings.PreviousHotkey, k => settings.PreviousHotkey = k),
        ];
        foreach (var (box, get, _) in _keys) box.Text = get();
        LimitText.Text = settings.MaxWindows.ToString();
        Areas.SelectedIndex = 0;
        _ready = true;
        CheckPermission();
    }

    private void OnArea(object sender, SelectionChangedEventArgs e)
    {
        // Lists inside the pages report their changes here too.
        if (e.OriginalSource != Areas) return;
        for (var i = 0; i < Pages.Children.Count; i++) Pages.Children[i].Visibility = i == Areas.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    /// <summary>Says so when Windows itself keeps notifications from apps.</summary>
    private async void CheckPermission()
    {
        if (await Task.Run(() => NotificationWatch.Access) != NotificationWatch.Permission.Allowed)
            NoticeAbout.Text = "Windows does not allow this right now. In Windows Settings, open Privacy & security, Notifications, and let apps access your notifications.";
    }

    private void OnLimit(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _settings.MaxWindows = (int)Math.Round(LimitSlider.Value);
        LimitText.Text = _settings.MaxWindows.ToString();
        _apply();
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var theme = (ThemeChoice)ThemeBox.SelectedIndex;
        if (theme != _settings.Theme) { _settings.Theme = theme; Palette.Apply(theme); }
        _settings.LivePreviews = LiveBox.IsChecked == true;
        _settings.KeepCoveredLive = CoveredBox.IsChecked == true;
        CoveredBox.IsEnabled = _settings.LivePreviews;
        _settings.OpenMode = (OpenMode)OpenBox.SelectedIndex;
        (_settings.ClickToWrite, _settings.ZoomToWrite) = (ClickBox.IsChecked == true, ZoomBox.IsChecked == true);
        (_settings.Alerts, _settings.WatchNotifications) = (AlertBox.IsChecked == true, NoticeBox.IsChecked == true);
        NoticeBox.IsEnabled = _settings.Alerts;
        _settings.AddByDragging = DragBox.IsChecked == true;
        var (before, chosen) = (_settings.GroupKeys, (GroupKeyChoice)GroupBox.SelectedIndex);
        _settings.GroupKeys = chosen;
        var refused = _apply();
        if (before != chosen) Tell(refused.FirstOrDefault(k => Enumerable.Range(1, Workspace.GroupKeys).Any(n => _settings.GroupKey(n) == k)) is { } taken ? $"{taken} is already used by another app, so it does not lead to its group." : null);
    }

    private void OnKeys(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
        e.Handled = true;
        if (Shortcut.Describe(Keyboard.Modifiers, key) is not { } text) return;

        var (box, get, set) = _keys.First(k => k.Box == sender);
        if (_keys.Any(k => k.Box != sender && k.Get() == text)) { Complain($"{text} is already used for another shortcut here."); return; }
        var before = get();
        set(text);
        if (_apply().Contains(text))
        {
            set(before);
            _apply();
            Complain($"{text} is already used by another app. Kept {before}.");
            return;
        }
        box.Text = text;
        Problem.Visibility = Visibility.Collapsed;
    }

    private void Complain(string text) => Tell(text);
    private void Tell(string? problem) { Problem.Text = problem; Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible; }
}
