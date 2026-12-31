using System.Windows;

namespace WindowManager;

/// <summary>
/// A live picture of another window, drawn by the Windows desktop compositor straight from the GPU surface it
/// already has. The app never copies pixels, which is what keeps many previews cheap.
/// </summary>
public sealed class Thumbnail : IDisposable
{
    private const int Destination = 1, Source = 2, OpacityFlag = 4, VisibleFlag = 8, ClientFlag = 16;

    private nint _handle;
    private Native.THUMBNAIL _last;
    private bool _sent;

    public Thumbnail(nint host, nint window)
    {
        if (Native.DwmRegisterThumbnail(host, window, out _handle) != 0) _handle = 0;
    }

    /// <summary>Size of the window in real pixels. Stays correct while it is minimised.</summary>
    public Size SourceSize =>
        _handle != 0 && Native.DwmQueryThumbnailSourceSize(_handle, out var s) == 0 && s.Width > 0 && s.Height > 0
            ? new Size(s.Width, s.Height) : Size.Empty;

    /// <summary>
    /// Shows the part of the picture inside <paramref name="visible"/>. Both rectangles are in pixels of the host window.
    /// <paramref name="border"/> is the window's invisible resize border: Windows leaves it out of the reported size but
    /// still counts it when choosing which part of the picture to show.
    /// </summary>
    public void Show(Rect full, Rect visible, Vector border, byte opacity)
    {
        var source = SourceSize;
        if (visible.IsEmpty || visible.Width < 1 || visible.Height < 1 || source.IsEmpty) { Hide(); return; }
        var kx = source.Width / full.Width;
        var ky = source.Height / full.Height;
        Send(new Native.THUMBNAIL
        {
            Flags = Destination | Source | OpacityFlag | VisibleFlag | ClientFlag,
            Destination = ToRect(visible.Left, visible.Top, visible.Right, visible.Bottom),
            Source = ToRect(border.X + (visible.Left - full.Left) * kx, border.Y + (visible.Top - full.Top) * ky, border.X + (visible.Right - full.Left) * kx, border.Y + (visible.Bottom - full.Top) * ky),
            Opacity = opacity,
            Visible = true,
        });
    }

    public void Hide()
    {
        if (_sent && _last.Visible) Send(new Native.THUMBNAIL { Flags = VisibleFlag });
    }

    private void Send(Native.THUMBNAIL props)
    {
        if (_handle == 0 || (_sent && _last.Equals(props))) return;
        Native.DwmUpdateThumbnailProperties(_handle, ref props);
        (_last, _sent) = (props, true);
    }

    private static Native.RECT ToRect(double l, double t, double r, double b) =>
        new() { Left = (int)Math.Round(l), Top = (int)Math.Round(t), Right = (int)Math.Round(r), Bottom = (int)Math.Round(b) };

    public void Dispose()
    {
        if (_handle != 0) Native.DwmUnregisterThumbnail(_handle);
        _handle = 0;
    }
}
