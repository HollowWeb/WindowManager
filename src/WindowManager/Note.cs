using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WindowManager;

/// <summary>Where a note sticks to its window.</summary>
public enum Side { Right, Left, Below, Above }

/// <summary>A text note on the canvas. It can stick to a window, lie in a group, or lie on its own.</summary>
public sealed class Note() : Item(new Size(DefaultWidth, MinHeight))
{
    public const double DefaultWidth = 560, MinWidth = 320, MaxWidth = 1600, MinHeight = 130, Padding = 30, TextSize = 34;
    public const int DefaultMark = 3, LongestText = 4000;

    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private string _text = "";
    private FormattedText? _shown;

    public string Text { get => _text; set { _text = value; Measure(); } }

    /// <summary>The user chooses the width. The height follows from the text, so nothing is ever cut off.</summary>
    public double Width { get => Size.Width; set { Size = new Size(Math.Clamp(value, MinWidth, MaxWidth), Size.Height); Measure(); } }

    /// <summary>The window this note sticks to, or null.</summary>
    public Card? Owner { get; internal set; }

    /// <summary>Remembers the window even after it closed, so the note returns to it when it opens again.</summary>
    internal string? OwnerId { get; set; }
    public Side Side { get; internal set; }

    /// <summary>A note that sticks to a window is always in the same group as that window.</summary>
    public override Group? Group { get => Owner is { } o ? o.Group : base.Group; set => base.Group = value; }

    /// <summary>The text in canvas units, ready to draw.</summary>
    internal FormattedText Shown(Brush brush)
    {
        _shown ??= Format();
        _shown.SetForegroundBrush(brush);
        return _shown;
    }

    private FormattedText Format() => new(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, TextSize, Brushes.Black, 1) { MaxTextWidth = Size.Width - 2 * Padding };

    private void Measure()
    {
        _shown = Format();
        Size = new Size(Size.Width, Math.Max(MinHeight, Math.Ceiling(_shown.Height + 2 * Padding)));
    }
}
