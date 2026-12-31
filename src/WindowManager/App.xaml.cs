using System.Windows;
using Microsoft.Win32;

namespace WindowManager;

public partial class App : Application
{
    private const string InstanceName = @"Local\WindowManager.Canvas";
    private EventWaitHandle? _signal;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // "--profile name" runs a separate manager with its own canvas and settings, for example for testing.
        var profile = e.Args is ["--profile", var name] && name.All(char.IsAsciiLetterOrDigit) ? name : "";
        if (profile.Length > 0) Store.UseProfile(profile);
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + profile, out var first);
        if (!first)
        {
            // Already running: let that instance come to the front instead of opening a second canvas.
            Native.AllowSetForegroundWindow(-1);
            _signal.Set();
            Shutdown();
            return;
        }

        var settings = Store.Load<Settings>("settings.json");
        settings.MaxWindows = Math.Clamp(settings.MaxWindows, Settings.LowestLimit, Settings.HighestLimit);
        Palette.Apply(settings.Theme);
        SystemEvents.UserPreferenceChanged += (_, change) =>
        {
            if (change.Category == UserPreferenceCategory.General && settings.Theme == ThemeChoice.System) Dispatcher.BeginInvoke(() => Palette.Apply(settings.Theme));
        };

        var window = new MainWindow(settings);
        MainWindow = window;
        SessionEnding += (_, _) => window.SaveBeforeShutdown();
        ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => Dispatcher.BeginInvoke(() => window.ComeForward()), null, -1, false);
        window.Show();
    }
}
