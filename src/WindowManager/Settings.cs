using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowManager;

public enum ThemeChoice { System, Light, Dark }
public enum OpenMode { OnCard, InPlace, Write }

/// <summary>What to hold down together with a group's number.</summary>
public enum GroupKeyChoice { Alt, CtrlShift, Off }

public sealed class Settings
{
    public const int LowestLimit = 1, HighestLimit = 60;

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public int MaxWindows { get; set; } = 20;
    public bool LivePreviews { get; set; } = true;
    public bool KeepCoveredLive { get; set; }
    public OpenMode OpenMode { get; set; } = OpenMode.OnCard;
    public bool ClickToWrite { get; set; } = true;
    public bool ZoomToWrite { get; set; } = true;
    public bool Alerts { get; set; } = true;
    public bool WatchNotifications { get; set; } = true;
    public bool AddByDragging { get; set; } = true;
    public string ShowHotkey { get; set; } = "Ctrl+Alt+W";
    public string AddHotkey { get; set; } = "Ctrl+Alt+A";
    public string NextHotkey { get; set; } = "Ctrl+Alt+Right";
    public string PreviousHotkey { get; set; } = "Ctrl+Alt+Left";
    public GroupKeyChoice GroupKeys { get; set; } = GroupKeyChoice.Alt;

    /// <summary>The shortcut for a group's number key, or null when these keys are turned off.</summary>
    public string? GroupKey(int key) => GroupKeys switch { GroupKeyChoice.Alt => $"Alt+{key}", GroupKeyChoice.CtrlShift => $"Ctrl+Shift+{key}", _ => null };

    public bool SidebarOpen { get; set; } = true;
    public double[]? WindowBounds { get; set; }
    public bool Maximised { get; set; }
}

/// <summary>Reads and writes the app's two small JSON files in %APPDATA%\WindowManager.</summary>
public static class Store
{
    public static string Folder { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowManager");

    public static void UseProfile(string name) => Folder = Path.Combine(Folder, "profiles", name);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static T Load<T>(string name) where T : new()
    {
        var path = Path.Combine(Folder, name);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T() : new T(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Keep the unreadable file for inspection instead of silently overwriting it on the next save.
            try { File.Copy(path, path + ".unreadable", true); } catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
            return new T();
        }
    }

    public static void Save<T>(string name, T value)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, name);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Options));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e); }
    }
}
