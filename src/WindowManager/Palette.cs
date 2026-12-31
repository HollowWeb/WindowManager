using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace WindowManager;

/// <summary>The app's light and dark colours.</summary>
public sealed class Palette
{
    public static readonly (string Name, Color Color)[] Marks =
    [
        ("Red", Hex("#E5534B")), ("Orange", Hex("#E0823D")), ("Yellow", Hex("#D4A72C")),
        ("Green", Hex("#57AB5A")), ("Blue", Hex("#539BF5")), ("Purple", Hex("#A279E8")),
    ];

    private static readonly SolidColorBrush[] MarkBrushes = [.. Marks.Select(m => Solid(m.Color))];

    public static readonly Palette Dark = new(true, "#202225", "#17191C", "#2E3136", "#2C2F34", "#212327", "#3B3F46", "#EDEEF0", "#A0A5AE", "#1AFFFFFF", "#2BFFFFFF", "#6CB0FF");
    public static readonly Palette Light = new(false, "#F7F8F9", "#E7E9EC", "#C6CAD0", "#FFFFFF", "#F2F3F5", "#C3C8CF", "#1B1D21", "#5A616B", "#12000000", "#22000000", "#1866D1");

    public static Palette Current { get; private set; } = Dark;
    public static event Action? Changed;

    public bool IsDark { get; }
    public SolidColorBrush Chrome { get; }
    public SolidColorBrush Canvas { get; }
    public SolidColorBrush Dot { get; }
    public SolidColorBrush CardHeader { get; }
    public SolidColorBrush CardBody { get; }
    public SolidColorBrush Line { get; }
    public SolidColorBrush Text { get; }
    public SolidColorBrush Muted { get; }
    public SolidColorBrush Hover { get; }
    public SolidColorBrush Pressed { get; }
    public SolidColorBrush Accent { get; }

    /// <summary>For windows that want attention, and the text on that colour. The same in both themes.</summary>
    public SolidColorBrush Alert { get; } = Brush("#FFB224");
    public SolidColorBrush OnAlert { get; } = Brush("#1B1D21");

    private Palette(bool dark, string chrome, string canvas, string dot, string header, string body, string line, string text, string muted, string hover, string pressed, string accent)
    {
        IsDark = dark;
        (Chrome, Canvas, Dot, CardHeader, CardBody, Line) = (Brush(chrome), Brush(canvas), Brush(dot), Brush(header), Brush(body), Brush(line));
        (Text, Muted, Hover, Pressed, Accent) = (Brush(text), Brush(muted), Brush(hover), Brush(pressed), Brush(accent));
    }

    private readonly Dictionary<int, SolidColorBrush> _paper = [];

    /// <summary>The background of a note: a calm shade of its colour that text is easy to read on.</summary>
    public SolidColorBrush Paper(int mark)
    {
        if (mark <= 0) return CardHeader;
        if (_paper.TryGetValue(mark, out var known)) return known;
        var (from, to, share) = (CardHeader.Color, MarkBrush(mark).Color, IsDark ? 0.26 : 0.30);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
        return _paper[mark] = Solid(Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B)));
    }

    public static SolidColorBrush MarkBrush(int mark) => MarkBrushes[Math.Clamp(mark, 1, MarkBrushes.Length) - 1];

    public static void Apply(ThemeChoice choice)
    {
        var dark = choice == ThemeChoice.Dark || choice == ThemeChoice.System && WindowsUsesDark();
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        Current = dark ? Dark : Light;
        var r = Application.Current.Resources;
        foreach (var p in typeof(Palette).GetProperties().Where(p => p.PropertyType == typeof(SolidColorBrush))) r["App" + p.Name] = p.GetValue(Current);
        Changed?.Invoke();
    }

    private static bool WindowsUsesDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    private static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);
    private static SolidColorBrush Brush(string s) => Solid(Hex(s));
    private static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
