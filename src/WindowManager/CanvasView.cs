using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WindowManager;

/// <summary>
/// The zoomable canvas. All rectangles here are in physical screen pixels relative to the canvas corner, because the
/// window pictures are positioned in physical pixels and must line up exactly with the frames drawn around them.
/// Nothing is redrawn while nothing moves.
/// </summary>
public sealed class CanvasView : FrameworkElement
{
    public const double MinZoom = 0.04, MaxZoom = 2;
    public const string DragFormat = "WindowManager.Window";
    private const double HeaderMax = 34;

    private enum Mode { None, Pan, PressCard, DragCards, PressGroup, DragGroup, Select, PressButton, PressPicture, Touch, Resize, Widen }
    private enum Part { None, Card, Note, Close, Fold, Mark, Write, Edge, Group, GroupNumber, GroupFold, GroupOpen }
    private readonly record struct Hit(Part Part, Item? Item = null, Group? Group = null, Edges Edges = Edges.None)
    {
        public Card? Card => Item as Card;
        public Note? Note => Item as Note;
    }

    private readonly record struct CardShape(Rect Full, Rect Header, Rect Preview, double Button)
    {
        public Rect ButtonAt(int fromRight) => new(Header.Right - Button * fromRight, Header.Top, Button, Header.Height);
    }

    private static readonly Typeface Regular = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Strong = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly DrawingVisual _visual = new();
    private readonly HashSet<Item> _selected = [];
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Mouse };
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<Card, (string Text, double Size, double Width, Brush Brush, FormattedText Label)> _labels = [];

    private Workspace _space = null!;
    private Settings _settings = null!;
    private double _x, _y, _zoom = 0.25, _dpi = 1;
    private Func<double, bool>? _motion;
    private double _zoomTarget;
    private (double X, double Y, double Zoom)? _overview, _flight;
    private TimeSpan _lastFrame;
    private bool _queued;

    private Mode _mode;
    private Point _down, _mouse;
    private Hit _pressed, _hover;
    private Dictionary<Item, Point> _dragStart = [];
    private ItemDrag? _drag;
    private Rect _marquee;
    private Group? _dropTarget;
    private Card? _stickTarget;
    private double _widthBefore;
    private Popup? _editor;
    private Note? _writing;

    /// <summary>The group the user jumped to, the view that shows it, and the one from before.</summary>
    private (Group Group, (double X, double Y, double Zoom) There, (double X, double Y, double Zoom) Back)? _jump;
    private string _filter = "";
    private bool _menuOpen;

    private Sizing? _sizing;
    private Card? _typing, _clickedAway;
    private nint _typingAbove;
    private bool _typingMinimised, _handingOver;
    private bool _clickWrites, _panned, _middleClick;

    /// <summary>True for as long as the clicks of one double-click arrive whose first click started the writing.</summary>
    private bool _clickStarted;

    /// <summary>True when the canvas went to a window by itself and can return to <see cref="_overview"/>.</summary>
    private bool _wentThere;
    private long _jumpedAt = long.MinValue / 2;
    private Card? _jumpedFor;

    private DirectInput.Touch? _touch;
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
    private bool _mouseWaits;

    /// <summary>Raised when the zoom level or the selection changes, so the toolbar can follow.</summary>
    public event Action? ViewChanged;
    public event Action<string>? Message;

    /// <summary>Raised when the user starts or stops writing in a window from the canvas.</summary>
    public event Action? TypingChanged;

    public CanvasView()
    {
        AddVisualChild(_visual);
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        AllowDrop = true;
        UseLayoutRounding = true;
        _tip.PlacementTarget = this;
        TextOptions.SetTextFormattingMode(_tip, TextFormattingMode.Display);
        _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); if (!_menuOpen && _tip.Content is string { Length: > 0 }) _tip.IsOpen = true; };
        _mouseTimer.Tick += (_, _) => { _mouseTimer.Stop(); if (_mouseWaits) PassMouseOn(); };
        Palette.Changed += RequestFrame;
    }

    public void Attach(Workspace space, Settings settings)
    {
        (_space, _settings) = (space, settings);
        _space.Changed += () =>
        {
            _selected.RemoveWhere(i => !_space.Items.Contains(i));
            if (_typing is not null && !_space.Cards.Contains(_typing)) StopTyping();
            foreach (var gone in _labels.Keys.Where(c => !_space.Cards.Contains(c)).ToList()) _labels.Remove(gone);
            RequestFrame();
            ViewChanged?.Invoke();
        };
        _space.AlertsChanged += RequestFrame;
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _visual;
    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); RequestFrame(); }
    protected override void OnDpiChanged(DpiScale old, DpiScale now) { base.OnDpiChanged(old, now); _labels.Clear(); RequestFrame(); }

    // ---- Camera ----

    public double Zoom => _zoom;
    public double[] Camera => (_overview ?? Now) is var c ? [c.X, c.Y, c.Zoom] : [];

    /// <summary>What the user sees, or will see as soon as the canvas has finished moving there.</summary>
    private (double X, double Y, double Zoom) Now => _flight ?? (_x, _y, _zoom);

    /// <summary>The part of the canvas that belongs to <see cref="Now"/>.</summary>
    internal Rect View => Now is var n ? new Rect(n.X, n.Y, ViewWidth / n.Zoom, ViewHeight / n.Zoom) : default;
    public IReadOnlyCollection<Item> Selected => _selected;
    public double Aspect => ActualHeight > 0 ? ActualWidth / ActualHeight : 16.0 / 9;
    public Point Center => ToWorld(new Point(ViewWidth / 2, ViewHeight / 2));

    private double ViewWidth => ActualWidth * _dpi;
    private double ViewHeight => ActualHeight * _dpi;
    private Point ToWorld(Point p) => new(_x + p.X / _zoom, _y + p.Y / _zoom);

    public void SetCamera(double[]? camera)
    {
        if (camera is not [var x, var y, var zoom] || !camera.All(double.IsFinite)) { FitAll(false); return; }
        StopMotion();
        _overview = null;
        (_x, _y, _zoom) = (x, y, Math.Clamp(zoom, MinZoom, MaxZoom));
        if (IsAlmostExact(_zoom))
        {
            // Keeps the middle of the view where it is.
            (_x, _y) = (_x + ViewWidth / 2 * (1 / _zoom - 1), _y + ViewHeight / 2 * (1 / _zoom - 1));
            _zoom = 1;
        }
        RequestFrame();
        ViewChanged?.Invoke();
    }

    /// <summary>
    /// Only at exactly 100 % every pixel of a window is shown as it is. Slightly beside it Windows has to blend all of them,
    /// which costs two thirds of the sharpness, for a difference in size that nobody sees.
    /// </summary>
    private static bool IsAlmostExact(double zoom) => zoom != 1 && Math.Abs(Math.Log(zoom)) < 0.045;

    /// <summary>
    /// Zooms by a factor, keeping the given point (or the middle of the view) still. A step that passes 100 % or comes close
    /// to it goes exactly there.
    /// </summary>
    public void ZoomBy(double factor, Point? at = null)
    {
        var from = _motion is null || _zoomTarget == 0 ? _zoom : _zoomTarget;
        var to = from * factor;
        ZoomTo((from - 1) * (to - 1) < 0 || Math.Abs(Math.Log(to)) <= Math.Abs(Math.Log(factor)) / 2 ? 1 : to, at);
    }

    public void ZoomTo(double zoom, Point? at = null)
    {
        _overview = null;
        var p = at ?? new Point(ViewWidth / 2, ViewHeight / 2);
        var world = ToWorld(p);
        _zoomTarget = Math.Clamp(zoom, MinZoom, MaxZoom);
        Animate(dt =>
        {
            var done = !SystemParameters.ClientAreaAnimation || Math.Abs(Math.Log(_zoomTarget / _zoom)) < 0.002;
            _zoom = done ? _zoomTarget : _zoom * Math.Pow(_zoomTarget / _zoom, 1 - Math.Exp(-dt * 24));
            (_x, _y) = (world.X - p.X / _zoom, world.Y - p.Y / _zoom);
            if (done && IsAlmostExact(_zoom)) { _zoomTarget = 1; return true; }
            if (done) _zoomTarget = 0;
            return !done;
        });
    }

    public void FitAll(bool animate = true) => Fit(_space.Bounds(), animate, 0.5);
    public void Reveal(Card card) { _overview = null; Fit(card.Group is { Folded: true } g ? _space.RectOf(g) : Workspace.RectOf(card), true, 0.6); Select([card]); }

    /// <param name="exact">What the area takes up at 100 %, where titles are smaller. If that fits, it is shown at exactly 100 %.</param>
    private void Fit(Rect world, bool animate, double maxZoom, Rect? exact = null)
    {
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (world.IsEmpty || ViewWidth < 1) { RequestFrame(); return; }
        var zoom = FitZoom(world, maxZoom);
        if (maxZoom >= 1 && zoom < 1 && exact is { } full && full.Width <= ViewWidth && full.Height <= ViewHeight) (world, zoom) = (full, 1);
        FlyTo(world.X + world.Width / 2 - ViewWidth / 2 / zoom, world.Y + world.Height / 2 - ViewHeight / 2 / zoom, zoom, animate);
    }

    /// <summary>The largest zoom, up to a limit, at which an area is completely visible.</summary>
    private double FitZoom(Rect world, double maxZoom)
    {
        var margin = 40 * _dpi;
        return Math.Clamp(Math.Min((ViewWidth - 2 * margin) / world.Width, (ViewHeight - 2 * margin) / world.Height), MinZoom, maxZoom);
    }

    private Task FlyTo(double x, double y, double zoom, bool animate = true)
    {
        var done = new TaskCompletionSource();
        _zoomTarget = 0;
        var (x0, y0, w0) = (_x, _y, ViewWidth / _zoom);
        var w1 = ViewWidth / zoom;
        var time = animate && SystemParameters.ClientAreaAnimation ? 0.0 : 1;
        Animate(dt =>
        {
            time = Math.Min(1, time + dt / 0.24);
            var t = 1 - Math.Pow(1 - time, 3);
            if (time >= 1) { (_x, _y, _zoom, _flight) = (x, y, zoom, null); done.TrySetResult(); return false; }
            (_x, _y, _zoom) = (x0 + (x - x0) * t, y0 + (y - y0) * t, ViewWidth / (w0 + (w1 - w0) * t));
            return true;
        }, () => { _flight = null; done.TrySetCanceled(); });
        _flight = (x, y, zoom);
        return done.Task;
    }

    /// <summary>Returns to the view from before a window was opened. False when there is nothing to return to.</summary>
    public bool BackToOverview()
    {
        if (_overview is not { } o) return false;
        _overview = null;
        FlyTo(o.X, o.Y, o.Zoom);
        return true;
    }

    /// <summary>
    /// Shows a whole group. The same key once more returns to the view from before, also after going from group to group.
    /// </summary>
    public void JumpTo(int key)
    {
        CloseEditor();
        if (_space.GroupWithKey(key) is not { } g) { Message?.Invoke($"No group has the number {key}."); return; }
        CancelDrag();
        var here = _overview ?? Now;
        if (_jump is { } last && last.Group == g && Now == last.There)
        {
            (_jump, _overview, _wentThere) = (null, null, false);
            FlyTo(last.Back.X, last.Back.Y, last.Back.Zoom);
            Message?.Invoke("Back to where you were.");
            return;
        }
        if (_jump is { } before && here == before.There) here = before.Back;
        if (g.Folded) _space.ToggleFold(g);
        (_overview, _wentThere) = (null, false);
        var frame = _space.RectOf(g);
        var inset = GroupInset(1);
        Fit(frame, true, 1, new Rect(frame.X, frame.Y + inset, frame.Width, frame.Height - inset));
        _jump = (g, Now, here);
        // Enter, W and the key for the next window go on from here.
        var cards = Layout.InReadingOrder(_space.Members(g).OfType<Card>(), c => Workspace.RectOf(c)).ToList();
        Select((cards.FirstOrDefault(c => c.Alert) ?? cards.FirstOrDefault()) is { } first ? [first] : []);
        Message?.Invoke($"“{g.Name}”  ·  {_settings.GroupKey(key)} once more goes back  ·  {_settings.NextHotkey} writes in its first window");
    }

    private void PanBy(double dx, double dy) { _overview = null; StopMotion(); _x -= dx / _zoom; _y -= dy / _zoom; RequestFrame(); }

    // ---- Frames ----

    private Action? _cancelled;

    private void Animate(Func<double, bool> step, Action? cancelled = null)
    {
        StopMotion();
        (_motion, _cancelled) = (step, cancelled);
        RequestFrame();
    }

    private void StopMotion() { var c = _cancelled; (_motion, _cancelled) = (null, null); c?.Invoke(); }

    /// <summary>Asks for one redraw. Frames keep coming only while an animation runs.</summary>
    public void RequestFrame()
    {
        if (_queued || _space is null) return;
        _queued = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        var dt = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        var before = _zoom;
        var motion = _motion;
        var more = motion?.Invoke(dt) ?? false;
        if (!more && _motion == motion) (_motion, _cancelled) = (null, null);
        Draw();
        PlaceThumbnails();
        if (before != _zoom || !more) ViewChanged?.Invoke();
        if (_motion is not null) return;
        CompositionTarget.Rendering -= OnFrame;
        _queued = false;
        // The canvas may have moved a different part of the picture under the mouse.
        if (_typing is not null) PassMouseOn();
    }

    // ---- Shapes on screen ----

    private Rect ToView(Rect w)
    {
        double l = Math.Round((w.Left - _x) * _zoom), t = Math.Round((w.Top - _y) * _zoom);
        return new Rect(l, t, Math.Max(0, Math.Round((w.Right - _x) * _zoom) - l), Math.Max(0, Math.Round((w.Bottom - _y) * _zoom) - t));
    }

    /// <summary>Like <see cref="ToView"/>, but the size does not depend on the place. At 100 % it is exactly the real size.</summary>
    private Rect Sized(Rect w) => new(ToView(w).TopLeft, new Size(Math.Round(w.Width * _zoom), Math.Round(w.Height * _zoom)));

    /// <summary>What a card takes up on the canvas at some zoom. Its title never gets larger than on the screen.</summary>
    private Rect Outline(Card c, double zoom)
    {
        var r = Workspace.RectOf(c);
        var cut = c.Folded ? 0 : Math.Max(0, Workspace.Header - HeaderMax * _dpi / zoom);
        return new Rect(r.X, r.Y + cut, r.Width, r.Height - cut);
    }

    private CardShape Shape(Card c)
    {
        var full = Sized(Workspace.RectOf(c));
        var preview = c.Folded ? Rect.Empty : Sized(Workspace.PreviewOf(c));
        if (!c.Folded) full = new Rect(full.X, full.Y, full.Width, Math.Max(0, preview.Bottom - full.Y));
        var top = Math.Round((c.Y + Workspace.Header - _y) * _zoom);
        var height = Math.Clamp(top - full.Top, 1, Math.Round(HeaderMax * _dpi));
        var header = new Rect(full.Left, top - height, full.Width, height);
        full = new Rect(full.Left, header.Top, full.Width, Math.Max(height, full.Bottom - header.Top));
        return new CardShape(full, header, preview, height >= 16 * _dpi && full.Width >= 6 * height ? height : 0);
    }

    private Rect ShapeOf(Note n) => ToView(Workspace.RectOf(n));

    /// <summary>The side length of a note's two buttons, or 0 when the note is too small for them.</summary>
    private double ButtonOf(Rect note) => Math.Min(26 * _dpi, note.Height) is var side && side >= 16 * _dpi && note.Width >= 4 * side ? side : 0;

    private static Rect NoteButton(Rect note, double side, int fromRight) => new(note.Right - side * fromRight, note.Top, side, side);

    private double GroupHeaderAt(double zoom) => Math.Clamp(Math.Round((Workspace.GroupHeader - 10) * zoom), 1, Math.Round((HeaderMax + 4) * _dpi));
    private double GroupInset(double zoom) => Math.Max(0, Math.Round(Workspace.GroupHeader * zoom) - GroupHeaderAt(zoom) - Math.Round(6 * _dpi));

    private (Rect Frame, Rect Header, double Button) Shape(Group g)
    {
        var frame = ToView(_drag is { } drag ? _space.FrameDuring(drag, g, ToWorld(_mouse)) : _space.RectOf(g));
        var height = GroupHeaderAt(_zoom);
        // At high zoom the header sits right above the cards instead of far up at the frame's edge.
        var inset = GroupInset(_zoom);
        frame = new Rect(frame.X, frame.Y + inset, frame.Width, Math.Max(height, frame.Height - inset));
        return (frame, new Rect(frame.X, frame.Y, frame.Width, height), height >= 16 * _dpi ? height : 0);
    }

    /// <summary>The field with the number on a group's title, or an empty rectangle when it shows none.</summary>
    private Rect NumberOf(Group g, Rect header)
    {
        if (g.Key is not > 0 || _settings.GroupKeys == GroupKeyChoice.Off) return Rect.Empty;
        var side = Math.Round(header.Height * 0.62);
        return new Rect(Math.Round(header.Left + header.Height * 0.224), Math.Round(header.Top + (header.Height - side) / 2), side, side);
    }

    private bool IsHidden(Item c) => c.Group is { Folded: true } && !(_mode == Mode.DragCards && _dragStart.ContainsKey(c));
    private bool IsDragged(Item c) => _mode is Mode.DragCards or Mode.DragGroup && _dragStart.ContainsKey(c) || _sizing?.Card == c;
    private bool Matches(Note n) => _filter.Length == 0 || n.Text.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);
    private bool Matches(Card c) => _filter.Length == 0 || c.Label.Contains(_filter, StringComparison.CurrentCultureIgnoreCase) || c.Window.Title.Contains(_filter, StringComparison.CurrentCultureIgnoreCase) || c.Window.AppName.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);
    private bool ShowsPicture(Card c, CardShape s) => (_settings.LivePreviews || c == _typing) && !c.Folded && s.Preview.Width >= 48 * _dpi && s.Preview.Height >= 1;

    public string Filter { set { _filter = value.Trim(); RequestFrame(); } }

    private void PlaceThumbnails()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource { RootVisual: { } root }) return;
        var corner = TransformToAncestor(root).Transform(new Point());
        var origin = new Vector(Math.Round(corner.X * _dpi), Math.Round(corner.Y * _dpi));
        var view = new Rect(0, 0, ViewWidth, ViewHeight);
        var above = _space.Cards.Where(IsDragged).Select(c => Shape(c).Full).ToList();
        var notes = _space.Notes.Where(IsDragged).Select(ShapeOf).ToList();
        foreach (var c in _space.Cards)
        {
            var shape = Shape(c);
            if (c.Thumbnail is not { } picture) continue;
            if (IsHidden(c) || !ShowsPicture(c, shape)) { picture.Hide(); continue; }
            // Pictures always sit on top of what the app draws, so cut away whatever a dragged card covers.
            var visible = Rect.Intersect(shape.Preview, view);
            if (!IsDragged(c)) foreach (var r in above) if (!visible.IsEmpty) visible = Layout.Subtract(visible, r);
            if (visible.IsEmpty) { picture.Hide(); continue; }
            // A note is small and would disappear behind the picture, so the picture lets it shine through.
            var under = !IsDragged(c) && notes.Any(shape.Preview.IntersectsWith);
            picture.Show(Rect.Offset(shape.Preview, origin), Rect.Offset(visible, origin), c.Border, !Matches(c) ? (byte)50 : under ? (byte)90 : (byte)255);
        }
    }

    // ---- Drawing ----

    private void Draw()
    {
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var p = Palette.Current;
        using var dc = _visual.RenderOpen();
        var all = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(p.Canvas, null, all);
        if (ActualWidth < 1) return;
        DrawDots(dc, p, all);
        // From here on, coordinates are physical pixels.
        dc.PushTransform(new ScaleTransform(1 / _dpi, 1 / _dpi));
        var view = new Rect(0, 0, ViewWidth, ViewHeight);

        foreach (var g in _space.Groups) if (_space.Members(g).Any()) DrawGroup(dc, p, g, view);
        foreach (var c in _space.Cards) if (!IsDragged(c) && !IsHidden(c)) DrawCard(dc, p, c, view);
        foreach (var n in _space.Notes) if (!IsDragged(n) && !IsHidden(n)) DrawNote(dc, p, n, view);
        foreach (var c in _space.Cards) if (IsDragged(c) && !IsHidden(c)) DrawCard(dc, p, c, view);
        foreach (var n in _space.Notes) if (IsDragged(n) && !IsHidden(n)) DrawNote(dc, p, n, view);

        if (_mode == Mode.Select) dc.DrawRectangle(Faded(p.Accent, 0.15), new Pen(p.Accent, _dpi), _marquee);
        dc.Pop();
    }

    private void DrawDots(DrawingContext dc, Palette p, Rect all)
    {
        var step = 200 * _zoom / _dpi;
        while (step < 26) step *= 2;
        while (step > 52) step /= 2;
        var dot = new GeometryDrawing(p.Dot, null, new EllipseGeometry(new Point(step / 2, step / 2), 1.2, 1.2));
        var origin = new Point(-_x * _zoom / _dpi % step, -_y * _zoom / _dpi % step);
        dc.DrawRectangle(new DrawingBrush(dot)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, step, step), Viewport = new Rect(origin, new Size(step, step)),
        }, null, all);
    }

    private void DrawGroup(DrawingContext dc, Palette p, Group g, Rect view)
    {
        var (frame, header, button) = Shape(g);
        if (frame.IsEmpty || !frame.IntersectsWith(view)) return;
        var color = Palette.MarkBrush(g.Color);
        var active = _dropTarget == g;
        if (g.Folded && _space.Members(g).OfType<Card>().Any(c => c.Alert)) (color, active) = (p.Alert, true);
        var radius = Math.Min(8 * _dpi, header.Height / 3);
        dc.DrawRoundedRectangle(Faded(color, active ? 0.28 : p.IsDark ? 0.13 : 0.16), new Pen(active ? color : Faded(color, 0.7), (active ? 2 : 1) * _dpi), Snapped(frame), radius, radius);
        if (header.Height < 11 * _dpi) return;

        var pad = header.Height * 0.32;
        var x = header.Left + pad;
        var middle = header.Top + header.Height / 2;
        var size = Math.Min(14 * _dpi, header.Height * 0.46);
        if (NumberOf(g, header) is { IsEmpty: false } cap)
        {
            var round = cap.Width * 0.22;
            if (_hover == new Hit(Part.GroupNumber, null, g)) dc.DrawRoundedRectangle(p.Text, null, Rect.Inflate(cap, 2 * _dpi, 2 * _dpi), round + 2 * _dpi, round + 2 * _dpi);
            dc.DrawRoundedRectangle(color, null, cap, round, round);
            var digit = Text(g.Key.ToString()!, Strong, size, p.OnAlert, cap.Width);
            dc.DrawText(digit, Whole(cap.X + (cap.Width - digit.Width) / 2, middle - digit.Height / 2));
            x = cap.Right + pad * 0.8;
        }
        else
        {
            dc.DrawEllipse(color, null, new Point(x + header.Height * 0.14, middle), header.Height * 0.14, header.Height * 0.14);
            x += header.Height * 0.28 + pad;
        }
        var count = _space.Members(g).OfType<Card>().Count();
        var room = header.Right - 2 * button - pad - x;
        if (room < 10 * _dpi) return;
        var text = Text($"{g.Name}   {count}", Strong, size, p.Text, room);
        if (text.Text.Length > g.Name.Length) text.SetForegroundBrush(p.Muted, g.Name.Length, text.Text.Length - g.Name.Length);
        dc.DrawText(text, Whole(x, middle - text.Height / 2));
        if (button == 0) return;
        DrawButton(dc, p, new Rect(header.Right - button, header.Top, button, button), g.Folded ? Glyph.Unfold : Glyph.Fold, _hover == new Hit(Part.GroupFold, null, g));
        DrawButton(dc, p, new Rect(header.Right - 2 * button, header.Top, button, button), Glyph.OpenAll, _hover == new Hit(Part.GroupOpen, null, g));
    }

    private void DrawCard(DrawingContext dc, Palette p, Card c, Rect view)
    {
        var s = Shape(c);
        if (!s.Full.IntersectsWith(view)) return;
        var selected = _selected.Contains(c);
        var mark = c.Mark > 0 ? Palette.MarkBrush(c.Mark) : null;
        if (!Matches(c)) dc.PushOpacity(0.25);

        var radius = Math.Min(6 * _dpi, s.Header.Height / 3);
        dc.DrawRoundedRectangle(p.CardHeader, new Pen(mark ?? p.Line, (mark is null ? 1 : 2) * _dpi), Snapped(s.Full), radius, radius);
        if (!c.Folded) dc.DrawRectangle(p.CardBody, null, new Rect(s.Full.Left + 1, s.Header.Bottom, Math.Max(0, s.Full.Width - 2), Math.Max(0, s.Full.Bottom - s.Header.Bottom - 1)));
        if (selected || c == _stickTarget) dc.DrawRoundedRectangle(null, new Pen(p.Accent, (c == _stickTarget ? 4 : 2) * _dpi), Rect.Inflate(Snapped(s.Full), 2.5 * _dpi, 2.5 * _dpi), radius + 2, radius + 2);
        if (c == _typing)
        {
            dc.DrawRoundedRectangle(null, new Pen(p.Accent, 4 * _dpi), Rect.Inflate(Snapped(s.Full), 3 * _dpi, 3 * _dpi), radius + 2, radius + 2);
            dc.DrawRoundedRectangle(Faded(p.Accent, 0.3), null, s.Header, radius, radius);
        }
        if (c.Alert)
        {
            dc.DrawRoundedRectangle(null, new Pen(p.Alert, 4 * _dpi), Rect.Inflate(Snapped(s.Full), 3 * _dpi, 3 * _dpi), radius + 2, radius + 2);
            dc.DrawRoundedRectangle(Faded(p.Alert, 0.3), null, s.Header, radius, radius);
        }
        if (mark is not null) dc.DrawRoundedRectangle(mark, null, new Rect(s.Header.Left, s.Header.Top, Math.Max(3 * _dpi, s.Header.Height * 0.16), s.Header.Height), radius / 2, radius / 2);

        if (!c.Folded && !ShowsPicture(c, s))
        {
            var side = Math.Min(48 * _dpi, Math.Min(s.Preview.Width, s.Preview.Height) * 0.5);
            if (c.Window.Icon is { } big && side >= 6)
                dc.DrawImage(big, new Rect(s.Preview.Left + (s.Preview.Width - side) / 2, s.Preview.Top + (s.Preview.Height - side) / 2, side, side));
        }

        if (s.Header.Height >= 9 * _dpi)
        {
            var pad = s.Header.Height * 0.3;
            var x = s.Header.Left + pad + (mark is null ? 0 : s.Header.Height * 0.1);
            var icon = Math.Round(s.Header.Height * 0.5);
            if (c.Window.Icon is { } image) dc.DrawImage(image, new Rect(Math.Round(x), Math.Round(s.Header.Top + (s.Header.Height - icon) / 2), icon, icon));
            x += icon + pad;
            var room = s.Header.Right - 4 * s.Button - pad - x;
            var size = Math.Min(13 * _dpi, s.Header.Height * 0.46);
            if (c.Alert && Text("New", Strong, size * 0.85, p.OnAlert, 100 * _dpi) is var badge && room > badge.Width + 2 * pad)
            {
                var pill = new Rect(x, Math.Round(s.Header.Top + (s.Header.Height - badge.Height) / 2), badge.Width + pad, badge.Height);
                dc.DrawRoundedRectangle(p.Alert, null, pill, pill.Height / 2, pill.Height / 2);
                dc.DrawText(badge, Whole(x + pad / 2, pill.Top));
                x += pill.Width + pad;
                room -= pill.Width + pad;
            }
            if (room > 12 * _dpi)
            {
                var text = Label(c, c.Minimised ? c.Label + "  (minimised)" : c.Label, size, room, c.Minimised ? p.Muted : p.Text);
                dc.DrawText(text, Whole(x, s.Header.Top + (s.Header.Height - text.Height) / 2));
            }
            if (s.Button > 0)
            {
                DrawButton(dc, p, s.ButtonAt(1), Glyph.Close, _hover == new Hit(Part.Close, c));
                DrawButton(dc, p, s.ButtonAt(2), c.Folded ? Glyph.Unfold : Glyph.Fold, _hover == new Hit(Part.Fold, c));
                DrawButton(dc, p, s.ButtonAt(3), Glyph.Mark, _hover == new Hit(Part.Mark, c), mark);
                DrawButton(dc, p, s.ButtonAt(4), Glyph.Write, _hover == new Hit(Part.Write, c) || c == _typing);
            }
        }
        if (!Matches(c)) dc.Pop();
    }

    private void DrawNote(DrawingContext dc, Palette p, Note n, Rect view)
    {
        var r = ShapeOf(n);
        if (n == _writing || !r.IntersectsWith(view) || r.Width < 1 || r.Height < 1) return;
        if (!Matches(n)) dc.PushOpacity(0.25);
        var radius = Math.Min(5 * _dpi, r.Height / 4);
        var paper = p.Paper(n.Mark);
        dc.DrawRoundedRectangle(paper, new Pen(n.Mark > 0 ? Faded(Palette.MarkBrush(n.Mark), 0.7) : p.Line, _dpi), Snapped(r), radius, radius);
        if (_selected.Contains(n)) dc.DrawRoundedRectangle(null, new Pen(p.Accent, 2 * _dpi), Rect.Inflate(Snapped(r), 2.5 * _dpi, 2.5 * _dpi), radius + 2, radius + 2);
        if (Note.TextSize * _zoom >= 3 * _dpi)
        {
            // The text is laid out once and only scaled, so it never wraps differently while zooming.
            dc.PushClip(new RectangleGeometry(r));
            dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, r.X, r.Y));
            dc.DrawText(n.Shown(p.Text), new Point(Note.Padding, Note.Padding));
            dc.Pop();
            dc.Pop();
        }
        if (ButtonOf(r) is > 0 and var side && _mode == Mode.None && (_hover.Item == n || _selected.Contains(n)))
        {
            // The buttons only show up when needed and cover what lies below them.
            dc.DrawRoundedRectangle(paper, null, new Rect(r.Right - 2 * side - 1, r.Top + 1, 2 * side, side), radius, radius);
            DrawButton(dc, p, NoteButton(r, side, 1), Glyph.Close, _hover == new Hit(Part.Close, n));
            DrawButton(dc, p, NoteButton(r, side, 2), Glyph.Mark, _hover == new Hit(Part.Mark, n), n.Mark > 0 ? Palette.MarkBrush(n.Mark) : null);
        }
        if (!Matches(n)) dc.Pop();
    }

    private enum Glyph { Close, Fold, Unfold, Mark, Write, OpenAll }

    private void DrawButton(DrawingContext dc, Palette p, Rect r, Glyph glyph, bool hover, Brush? fill = null)
    {
        var inset = r.Height * 0.12;
        if (hover) dc.DrawRoundedRectangle(p.Hover, null, Rect.Inflate(r, -inset, -inset), 4 * _dpi, 4 * _dpi);
        var pen = new Pen(hover ? p.Text : p.Muted, Math.Max(1, 1.2 * _dpi)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var m = new Point(Math.Round(r.X + r.Width / 2) + 0.5, Math.Round(r.Y + r.Height / 2) + 0.5);
        var d = Math.Round(r.Height * 0.14);
        switch (glyph)
        {
            case Glyph.Close:
                dc.DrawLine(pen, new Point(m.X - d, m.Y - d), new Point(m.X + d, m.Y + d));
                dc.DrawLine(pen, new Point(m.X - d, m.Y + d), new Point(m.X + d, m.Y - d));
                break;
            case Glyph.Fold: dc.DrawLine(pen, new Point(m.X - d, m.Y), new Point(m.X + d, m.Y)); break;
            case Glyph.Unfold: dc.DrawRectangle(null, pen, new Rect(m.X - d, m.Y - d, 2 * d, 2 * d)); break;
            case Glyph.Mark: dc.DrawEllipse(fill, fill is null ? pen : null, m, d + 0.5, d + 0.5); break;
            case Glyph.Write:
                // A text cursor.
                dc.DrawLine(pen, new Point(m.X, m.Y - d - 1), new Point(m.X, m.Y + d + 1));
                dc.DrawLine(pen, new Point(m.X - d * 0.6, m.Y - d - 1), new Point(m.X + d * 0.6, m.Y - d - 1));
                dc.DrawLine(pen, new Point(m.X - d * 0.6, m.Y + d + 1), new Point(m.X + d * 0.6, m.Y + d + 1));
                break;
            case Glyph.OpenAll:
                dc.DrawRectangle(null, pen, new Rect(m.X - d - 1, m.Y - d + 2, 2 * d - 1, 2 * d - 1));
                dc.DrawLine(pen, new Point(m.X - d + 2, m.Y - d - 1), new Point(m.X + d + 1, m.Y - d - 1));
                dc.DrawLine(pen, new Point(m.X + d + 1, m.Y - d - 1), new Point(m.X + d + 1, m.Y + d - 2));
                break;
        }
    }

    private FormattedText Label(Card c, string text, double size, double width, Brush brush)
    {
        if (_labels.TryGetValue(c, out var cached) && cached.Text == text && cached.Size == size && cached.Width == width && cached.Brush == brush) return cached.Label;
        var label = Text(text, Regular, size, brush, width);
        _labels[c] = (text, size, width, brush, label);
        return label;
    }

    private static FormattedText Text(string text, Typeface face, double size, Brush brush, double width) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, null, TextFormattingMode.Display, 1) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    /// <summary>Text between two pixels looks washed out.</summary>
    private static Point Whole(double x, double y) => new(Math.Round(x), Math.Round(y));
    private static Rect Snapped(Rect r) => new(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
    private static Brush Faded(SolidColorBrush b, double opacity) { var f = new SolidColorBrush(b.Color) { Opacity = opacity }; f.Freeze(); return f; }

    // ---- Selection ----

    public void Select(IEnumerable<Item> items)
    {
        _selected.Clear();
        _selected.UnionWith(items);
        RequestFrame();
        ViewChanged?.Invoke();
    }

    /// <summary>Selects every visible card and note that touches an area of the screen.</summary>
    internal void SelectInside(Rect area) => Select(_space.Items.Where(i => !IsHidden(i) && (i is Card c ? Shape(c).Full : ShapeOf((Note)i)).IntersectsWith(area)).ToList());

    // ---- Mouse ----

    private Point At(MouseEventArgs e) { var p = e.GetPosition(this); return new Point(p.X * _dpi, p.Y * _dpi); }

    private Hit HitTest(Point p)
    {
        foreach (var n in _space.Notes.AsEnumerable().Reverse())
        {
            var r = ShapeOf(n);
            if (IsHidden(n) || !Rect.Inflate(r, 4 * _dpi, 0).Contains(p)) continue;
            if (ButtonOf(r) is > 0 and var side && r.Contains(p))
            {
                if (NoteButton(r, side, 1).Contains(p)) return new Hit(Part.Close, n);
                if (NoteButton(r, side, 2).Contains(p)) return new Hit(Part.Mark, n);
            }
            var edge = r.Width < 60 * _dpi ? Edges.None : p.X >= r.Right - 5 * _dpi ? Edges.Right : p.X <= r.Left + 5 * _dpi ? Edges.Left : Edges.None;
            if (edge != Edges.None) return new Hit(Part.Edge, n, null, edge);
            if (r.Contains(p)) return new Hit(Part.Note, n);
        }
        foreach (var c in _space.Cards.Reverse())
        {
            if (IsHidden(c)) continue;
            var s = Shape(c);
            if (!s.Full.Contains(p)) continue;
            if (s.Button > 0 && s.Header.Contains(p))
            {
                if (s.ButtonAt(1).Contains(p)) return new Hit(Part.Close, c);
                if (s.ButtonAt(2).Contains(p)) return new Hit(Part.Fold, c);
                if (s.ButtonAt(3).Contains(p)) return new Hit(Part.Mark, c);
                if (s.ButtonAt(4).Contains(p)) return new Hit(Part.Write, c);
            }
            return EdgesAt(c, s, p) is not Edges.None and var inner ? new Hit(Part.Edge, c, null, inner) : new Hit(Part.Card, c);
        }
        foreach (var c in _space.Cards.Reverse())
            if (!IsHidden(c) && EdgesAt(c, Shape(c), p) is not Edges.None and var outer) return new Hit(Part.Edge, c, null, outer);
        foreach (var g in _space.Groups)
        {
            var (frame, header, button) = Shape(g);
            if (frame.IsEmpty || !header.Contains(p)) continue;
            if (p.X > header.Right - button) return new Hit(Part.GroupFold, null, g);
            if (p.X > header.Right - 2 * button) return new Hit(Part.GroupOpen, null, g);
            return new Hit(button > 0 && NumberOf(g, header).Contains(p) ? Part.GroupNumber : Part.Group, null, g);
        }
        return default;
    }

    private Edges EdgesAt(Card c, CardShape s, Point p) =>
        c.Folded || s.Full.Width < 60 * _dpi || s.Full.Height < 40 * _dpi || !Sizing.Allowed(c.Window.Handle) ? Edges.None : Layout.EdgesAt(s.Full, p, 3 * _dpi, 6 * _dpi);

    private static Cursor? CursorFor(Hit hit) => hit.Part != Part.Edge ? null : hit.Edges switch
    {
        Edges.Left or Edges.Right => Cursors.SizeWE,
        Edges.Top or Edges.Bottom => Cursors.SizeNS,
        Edges.Left | Edges.Top or Edges.Right | Edges.Bottom => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW,
    };

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_mode == Mode.None && _typing is { } c && (HeldKeys & Native.MK_CONTROL) == 0 && PictureAt(At(e)) == c)
            _ = DirectInput.Scroll(c.Window.Handle, _space.Host, OnPicture(c, At(e)), e.Delta, HeldKeys);
        else if (_mode is Mode.None or Mode.DragCards or Mode.DragGroup) ZoomBy(Math.Pow(1.25, e.Delta / 120.0), At(e));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        HideTip();
        if (_mode != Mode.None) return;
        var p = At(e);
        if (e.ChangedButton == MouseButton.Left && IsEcho(p))
        {
            // The user meant what lay under the mouse before the canvas moved: a double-click on a title opens the window.
            if (_jumpedFor is { } titled && titled != _typing) Use(titled);
            _jumpedAt = long.MinValue / 2;
            return;
        }
        _down = _mouse = p;
        _pressed = HitTest(_down);
        if (e.ClickCount == 1) _clickStarted = false;
        if (_pressed.Card is { } touched) _space.Seen(touched);
        if (_typing is { } writing && PictureAt(_down) is { } picture)
        {
            // While writing, clicks belong to the windows. Taking the focus here would take the keyboard away from them.
            if (picture != writing) { if (e.ChangedButton == MouseButton.Left) Begin(Mode.PressPicture); return; }
            if (_handingOver) return;
            // A middle click goes to the window, and dragging with that button still moves the canvas.
            if (e.ChangedButton == MouseButton.Middle) { _middleClick = true; Begin(Mode.Pan); return; }
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
            _touch = new DirectInput.Touch(writing.Window.Handle, OnPicture(writing, _down), e.ChangedButton, e.ClickCount - (_clickStarted ? 1 : 0), HeldKeys);
            Begin(Mode.Touch);
            return;
        }
        Focus();
        if (e.ChangedButton == MouseButton.Middle) { Begin(Mode.Pan); return; }
        if (e.ChangedButton != MouseButton.Left) return;

        var extend = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        switch (_pressed.Part)
        {
            case Part.None when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): _marquee = new Rect(_down, _down); Begin(Mode.Select); break;
            case Part.None: Begin(Mode.Pan); break;
            case Part.Card when e.ClickCount == 2 && !extend: Use(_pressed.Card!); break;
            case Part.Edge when _pressed.Note is { } note: _widthBefore = note.Width; Select([note]); _space.Checkpoint(); Begin(Mode.Widen); break;
            case Part.Edge: _sizing = null; Select([_pressed.Card!]); Begin(Mode.Resize); break;
            case Part.Note when e.ClickCount == 2 && !extend: _ = Write(_pressed.Note!); break;
            case Part.Card or Part.Note:
                if (extend) { if (!_selected.Remove(_pressed.Item!)) _selected.Add(_pressed.Item!); ViewChanged?.Invoke(); }
                else if (!_selected.Contains(_pressed.Item!)) Select([_pressed.Item!]);
                _clickWrites = _settings.ClickToWrite && !extend && _pressed.Card is { } card && PictureAt(_down) == card;
                Begin(Mode.PressCard);
                break;
            case Part.Group when e.ClickCount == 2: Rename(_pressed.Group!); break;
            case Part.Group or Part.GroupNumber: Select(_space.Members(_pressed.Group!)); Begin(Mode.PressGroup); break;
            default: Begin(Mode.PressButton); break;
        }
        RequestFrame();
    }

    private void Begin(Mode mode) { (_mode, _panned) = (mode, false); CaptureMouse(); Cursor = mode == Mode.Pan ? Cursors.SizeAll : CursorFor(_pressed); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = At(e);
        var moved = p - _mouse;
        if (moved == default) return;
        _mouse = p;
        switch (_mode)
        {
            case Mode.None: UpdateHover(HitTest(p)); PassMouseOn(); break;
            case Mode.Touch: PassMouseOn(); break;
            case Mode.Pan:
                // A click on empty space returns to the view from before. A hand that shakes a little must not stop that.
                if (!_panned && (p - _down).Length <= 5 * _dpi) break;
                _panned = true;
                PanBy(moved.X, moved.Y);
                break;
            case Mode.Select: _marquee = new Rect(_down, p); RequestFrame(); break;
            case Mode.Widen: Widen(_pressed.Note!, _pressed.Edges, (p.X - _down.X) / _zoom); break;
            case Mode.Resize when _sizing is null && (p - _down).Length > 2 * _dpi: StartSizing(_pressed.Card!, _pressed.Edges); break;
            case Mode.PressCard or Mode.PressGroup or Mode.PressPicture when (p - _down).Length > 5 * _dpi:
                if (_mode == Mode.PressPicture) { Select([_pressed.Card!]); _mode = Mode.PressCard; }
                _space.Checkpoint();
                if (_mode == Mode.PressCard && !_selected.Contains(_pressed.Item!)) _selected.Add(_pressed.Item!);
                _drag = _mode == Mode.PressCard ? _space.StartDrag(_pressed.Item!, _selected) : null;
                _dragStart = (_drag?.Items ?? _space.Members(_pressed.Group!)).ToDictionary(i => i, i => new Point(i.X, i.Y));
                _dragFrom = ToWorld(_down);
                _mode = _mode == Mode.PressCard ? Mode.DragCards : Mode.DragGroup;
                Drag(p);
                break;
            case Mode.DragCards or Mode.DragGroup: Drag(p); break;
        }
    }

    private Point _dragFrom;

    private void Drag(Point p)
    {
        var by = ToWorld(p) - _dragFrom;
        foreach (var (c, start) in _dragStart) (c.X, c.Y) = (start.X + by.X, start.Y + by.Y);

        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var box = _drag is { } moving ? _space.BlockOf(moving.Pressed) : _space.RectOf(_pressed.Group!);
            var others = _space.Items.Where(i => !_dragStart.ContainsKey(i) && !IsHidden(i)).Select(i => Workspace.RectOf(i));
            if (_mode == Mode.DragGroup) others = others.Concat(_space.Groups.Where(g => g != _pressed.Group).Select(g => _space.RectOf(g)).Where(r => !r.IsEmpty));
            var snap = Layout.Snap(box, others, Workspace.Gap, 8 * _dpi / _zoom);
            foreach (var c in _dragStart.Keys) { c.X += snap.X; c.Y += snap.Y; }
        }
        _dropTarget = _drag is { } drag ? _space.Destination(drag, drag.Pressed, ToWorld(p)) : null;
        _stickTarget = _drag is { } notes && Sticks ? _space.StickTarget(notes, ToWorld(p)) : null;
        if (_stickTarget is not null) _dropTarget = _stickTarget.Group;
        RequestFrame();
    }

    /// <summary>With Alt held, nothing snaps into line and notes do not stick to windows.</summary>
    private static bool Sticks => !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);

    private void Widen(Note n, Edges edge, double by)
    {
        var right = n.X + n.Width;
        n.Width = _widthBefore + (edge == Edges.Right ? by : -by);
        if (edge == Edges.Left) n.X = right - n.Width;
        if (n.Owner is { } card) _space.Dock(card);
        RequestFrame();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        var p = At(e);
        if (e.ChangedButton == MouseButton.Right && _mode == Mode.None) { ShowMenu(HitTest(p)); return; }
        if (_mode == Mode.Touch) { if (e.ChangedButton == _touch?.Button) { _mouse = p; LiftOff(); End(); } return; }
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        var mode = _mode;
        var click = (p - _down).Length <= 5 * _dpi;
        var (drag, middle) = (_drag, _middleClick && e.ChangedButton == MouseButton.Middle);
        End();
        switch (mode)
        {
            case Mode.Pan when middle && !_panned && _typing is { } c:
                _touch = new DirectInput.Touch(c.Window.Handle, OnPicture(c, p), MouseButton.Middle, 1, HeldKeys);
                LiftOff();
                break;
            case Mode.Pan when !_panned && e.ChangedButton == MouseButton.Left: Select([]); GoBack(); break;
            case Mode.Select: SelectInside(_marquee); break;
            case Mode.PressCard when _pressed.Note is { } note: if (Keyboard.Modifiers == ModifierKeys.None) Select([note]); break;
            case Mode.PressCard when Keyboard.Modifiers == ModifierKeys.None:
                Select([_pressed.Card!]);
                if (_clickWrites) WriteByClick(_pressed.Card!); else GoTo(_pressed.Card!, true);
                break;
            case Mode.PressGroup when _pressed.Part == Part.GroupNumber: Show(NumberMenu(_pressed.Group!)); break;
            case Mode.DragCards: _space.Drop(drag!, ToWorld(p), Sticks); break;
            case Mode.DragGroup: _space.Drop(_pressed.Group!); break;
            case Mode.PressButton when HitTest(p) == _pressed: Press(_pressed); break;
            case Mode.PressPicture when click: WriteByClick(_pressed.Card!); break;
            case Mode.Resize: StopSizing(false); break;
            case Mode.Widen when _pressed.Note is { } widened: if (widened.Width == _widthBefore) _space.DiscardCheckpoint(); else _space.Resized(widened); break;
        }
        _dragStart = [];
        RequestFrame();
    }

    private void End()
    {
        (_mode, _drag, _dropTarget, _stickTarget, _middleClick, Cursor) = (Mode.None, null, null, null, false, CursorFor(_hover));
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { if (_mode != Mode.None) CancelDrag(); }

    private bool CancelDrag()
    {
        if (_mode == Mode.None) return false;
        if (_mode is Mode.DragCards or Mode.DragGroup)
        {
            foreach (var (c, start) in _dragStart) (c.X, c.Y) = (start.X, start.Y);
            _space.DiscardCheckpoint();
        }
        if (_mode == Mode.Resize) StopSizing(true);
        if (_mode == Mode.Widen) { Widen(_pressed.Note!, _pressed.Edges, 0); _space.DiscardCheckpoint(); }
        if (_mode == Mode.Touch) LiftOff();
        _dragStart = [];
        End();
        RequestFrame();
        return true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_mode != Mode.None) return;
        _mouse = new Point(-1, -1);
        UpdateHover(default);
        PassMouseOn();
    }

    private void Press(Hit hit)
    {
        switch (hit.Part)
        {
            case Part.Close: _space.Remove([hit.Item!]); break;
            case Part.Fold: _space.ToggleFold([hit.Card!]); break;
            case Part.Mark: Show(MarkMenu(_selected.Contains(hit.Item!) ? [.. _selected] : [hit.Item!])); break;
            case Part.Write: if (hit.Card != _clickedAway) _ = StartTyping(hit.Card!); break;
            case Part.GroupFold: _space.ToggleFold(hit.Group!); break;
            case Part.GroupOpen: OpenAll(hit.Group!); break;
        }
        // The card the user was writing in is done with, so show the canvas as it was before.
        if (hit.Card is { } card && card == _clickedAway && hit.Part is Part.Write or Part.Close or Part.Fold) GoBack();
        UpdateHover(HitTest(_mouse));
    }

    private void UpdateHover(Hit hit)
    {
        if (hit == _hover) return;
        _hover = hit;
        Cursor = CursorFor(hit);
        HideTip();
        _tip.Content = hit.Part switch
        {
            Part.Close when hit.Note is not null => "Delete this note",
            Part.Note => "Double-click to write. Drop it on a window, and it stays with that window.",
            Part.Close => "Take off the canvas (the window stays open)",
            Part.Fold => hit.Card!.Folded ? "Unfold: show the window picture" : "Fold: show only the title",
            Part.Mark => "Mark with a colour",
            Part.Write => hit.Card == _typing ? "Stop writing here" : "Write here: type, click and scroll in this window without opening it",
            Part.GroupFold => hit.Group!.Folded ? "Unfold the group" : "Fold the group into one bar",
            Part.GroupOpen => "Bring all windows of this group to the front",
            Part.Group => "Drag to move the group. Double-click to rename it." + (KeyOf(hit.Group!) is { } key ? $"\n{key} takes you here." : ""),
            Part.GroupNumber => $"{KeyOf(hit.Group!)} takes you to this group.\nClick to choose another number.",
            Part.Card when _typing is not null => null,
            Part.Card => $"{hit.Card!.Window.Title}\n{hit.Card.Window.AppName}\n{Advice(hit.Card)}",
            _ => null,
        };
        if (hit.Part != Part.None) { _tipTimer.Interval = TimeSpan.FromMilliseconds(hit.Part is Part.Card or Part.Note ? 900 : 450); _tipTimer.Start(); }
        RequestFrame();
    }

    private string Advice(Card c) =>
        _settings.ClickToWrite && PictureAt(_mouse) == c ? "Click to use it from here. This first click presses nothing in the window."
        : _settings.OpenMode == OpenMode.Write ? "Double-click to write in it from here"
        : "Double-click to open it, or press W to write in it from here";

    private void HideTip() { _tipTimer.Stop(); _tip.IsOpen = false; }

    // ---- Keyboard ----

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var step = 80 * _dpi;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape: if (!CancelDrag() && !BackToOverview()) Select([]); break;
            case Key.Enter or Key.F2 when OnlyNote is { } note: _ = Write(note); break;
            case Key.Enter when OnlyCard is { } card: Use(card); break;
            case Key.W when OnlyCard is { } card && !ctrl: _ = StartTyping(card); break;
            case Key.N when !ctrl: AddNote(); break;
            case Key.Delete: _space.Remove(_selected.ToList()); break;
            case Key.F2 when OnlyCard is { } card: Rename(card); break;
            case Key.Space: _space.ToggleFold(_selected.ToList()); break;
            case Key.A when ctrl: Select(_space.Items.ToList()); break;
            case >= Key.D0 and <= Key.D6 when !ctrl: _space.SetMark(_selected.ToList(), e.Key - Key.D0); break;
            case Key.Left: PanBy(step, 0); break;
            case Key.Right: PanBy(-step, 0); break;
            case Key.Up: PanBy(0, step); break;
            case Key.Down: PanBy(0, -step); break;
            default: e.Handled = false; break;
        }
    }

    private Card? OnlyCard => _selected.Count == 1 ? _selected.First() as Card : null;
    private Note? OnlyNote => _selected.Count == 1 ? _selected.First() as Note : null;

    // ---- Dropping windows from the list ----

    protected override void OnDragOver(DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }

    protected override void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not AppWindow window) return;
        var p = e.GetPosition(this);
        AddAt([window], ToWorld(new Point(p.X * _dpi, p.Y * _dpi)));
    }

    public void AddAt(IReadOnlyCollection<AppWindow> windows, Point center)
    {
        var empty = !_space.Items.Any();
        var added = _space.Add(windows, center, Aspect);
        if (added.Count == 0) return;
        Select(added);
        var view = new Rect(0, 0, ViewWidth, ViewHeight);
        if (empty || added.Any(c => !IsHidden(c) && !view.Contains(Shape(c).Full))) FitAll();
    }

    /// <summary>True when a screen point is over the canvas. Used when a real window is dropped on it.</summary>
    internal bool Covers(Native.POINT screen, out Point world)
    {
        var o = PointToScreen(new Point());
        var p = new Point(screen.X - o.X, screen.Y - o.Y);
        world = ToWorld(p);
        return new Rect(0, 0, ViewWidth, ViewHeight).Contains(p);
    }

    // ---- Resizing ----

    private void StartSizing(Card c, Edges edges)
    {
        _space.Checkpoint(c);
        var sizing = _sizing = new Sizing(c, edges, _space.Host);
        var from = ToWorld(_down);
        Animate(_ =>
        {
            if (_sizing != sizing) return false;
            sizing.Drag(ToWorld(_mouse) - from);
            _space.Dock(c);
            return true;
        });
    }

    private async void StopSizing(bool cancel)
    {
        if (_sizing is not { } sizing) return;
        if (cancel) { sizing.Cancel(); _space.DiscardCheckpoint(); } else sizing.Drag(ToWorld(_mouse) - ToWorld(_down), true);
        // Give the program a moment to take its last size before the neighbours make room for it.
        for (var i = 0; i < 6 && _sizing == sizing; i++) { await Task.Delay(25); sizing.Settle(); RequestFrame(); }
        sizing.Finish();
        if (_sizing == sizing) _sizing = null;
        _space.Resized(sizing.Card);
    }

    // ---- Writing in a window from the canvas ----

    /// <summary>Whether Shift and Ctrl were held at the last click or wheel turn. WPF does not know while another window has the keyboard.</summary>
    internal int HeldKeys { get; set; }

    /// <summary>The card whose window has the keyboard right now, or null.</summary>
    public Card? Typing => _typing;

    /// <summary>
    /// Gives the keyboard to a window but leaves it behind the manager, so the user can write in it, click and scroll
    /// while looking at its picture. Ends when the user clicks anywhere else. The canvas moves to the card when it is too
    /// small to read or not completely visible.
    /// </summary>
    public async Task<bool> StartTyping(Card c, bool clicked = false)
    {
        var h = c.Window.Handle;
        if (c == _typing) return true;
        if (_handingOver || !Native.IsWindow(h)) return false;
        if (Native.IsHungAppWindow(h)) { Message?.Invoke($"{c.Window.AppName} is not responding right now."); return false; }
        HideTip();
        CloseEditor();
        CancelDrag();
        if (IsHidden(c)) _space.ToggleFold(c.Group!);
        if (c.Folded) _space.ToggleFold([c]);
        LetGo();
        (_typing, _typingAbove, _typingMinimised) = (c, DirectInput.WindowAbove(h, _space.Host), Native.IsIconic(h));
        if (_typingMinimised) c.WasMinimised = true;
        Select([c]);
        TypingChanged?.Invoke();
        bool worked;
        _handingOver = true;
        try { worked = await DirectInput.GiveKeyboard(h, _space.Host); }
        finally { _handingOver = false; }
        if (!worked)
        {
            StopTyping();
            Message?.Invoke($"Windows did not let {c.Window.AppName} take the keyboard. Double-click it to open it instead.");
            return false;
        }
        _space.Seen(c);
        if (_typing != c) return false;
        DirectInput.Popups = new Popups(h, _space.Host, spot => OnCanvas(c, spot));
        GoTo(c, clicked);
        PassMouseOn();
        _ = StayAbove(c);
        return true;
    }

    /// <summary>Goes on in the next (1) or previous (-1) window. See <see cref="Workspace.InTurn"/> for the order.</summary>
    public async void WriteInNext(int step)
    {
        if (_handingOver) return;
        var turn = _space.InTurn(_typing ?? OnlyCard, step, _typing is not null);
        if (turn.Count == 0) Message?.Invoke(_typing is null ? "Put a window on the canvas first." : "There is no other window to switch to.");
        foreach (var c in turn) if (await StartTyping(c)) return;
    }

    /// <summary>
    /// The best zoom for reading: 100 %, where pictures are perfectly sharp. More only when this screen enlarges things and
    /// the window's own one does not, because its text would be tiny here.
    /// </summary>
    private double RealSize(Card c) => Math.Clamp(_dpi / Native.ScaleOfMonitor(c.Window.Handle), 1, MaxZoom);

    /// <summary>True when the text is hard to read and zooming in would help.</summary>
    private bool IsTooSmall(Card c) =>
        _settings.ZoomToWrite && Now.Zoom < 0.75 * RealSize(c) && FitZoom(Workspace.RectOf(c), RealSize(c)) > 1.15 * Now.Zoom;

    /// <summary>
    /// Moves the canvas so a window is completely visible and easy to read. Does nothing when it is already, or when the
    /// user turned this off in Settings. <see cref="GoBack"/> returns to the view from before.
    /// </summary>
    internal void GoTo(Card c, bool clicked)
    {
        if (c.Folded && !clicked) return;
        var (card, now, seen) = (Workspace.RectOf(c), Now, View);
        var visible = seen.Contains(Outline(c, now.Zoom));
        if (!_settings.ZoomToWrite)
        {
            if (!clicked && !(visible && ShowsPicture(c, Shape(c)))) Fit(card, true, ShowsPicture(c, Shape(c)) ? now.Zoom : 0.6);
            return;
        }
        var small = !c.Folded && IsTooSmall(c);
        if (visible && !small) return;
        // Someone who clicks in a window that fills the view zoomed in that far on purpose.
        if (clicked && !small && Rect.Intersect(seen, card) is { IsEmpty: false } part && part.Width * part.Height >= 0.8 * seen.Width * seen.Height) return;
        var back = _overview ?? now;
        (_jumpedAt, _jumpedFor) = (Environment.TickCount64, c);
        Fit(card, true, clicked && !small ? now.Zoom : RealSize(c), Outline(c, 1));
        (_overview, _wentThere) = (back, true);
    }

    internal void GoBack()
    {
        if (_wentThere) BackToOverview();
        _wentThere = false;
    }

    /// <summary>
    /// True for the second click of a double-click whose first one made the canvas move. By then something else lies
    /// under the mouse, which the user did not mean to click.
    /// </summary>
    private bool IsEcho(Point p) => Environment.TickCount64 - _jumpedAt < Native.GetDoubleClickTime() && (p - _down).Length <= 5 * _dpi;

    internal bool IsEcho(Native.POINT screen) => IsEcho(ToCanvas(screen));

    private Point ToCanvas(Native.POINT screen) { var o = PointToScreen(new Point()); return new Point(screen.X - o.X, screen.Y - o.Y); }

    /// <summary>With <paramref name="back"/>, the canvas returns to the view from before it zoomed in for writing.</summary>
    public void StopTyping(bool back = true)
    {
        if (_typing is null) return;
        LetGo();
        TypingChanged?.Invoke();
        if (back) GoBack();
        RequestFrame();
    }

    /// <summary>
    /// Stops because of a click outside the pictures. False when the user was not writing. When that click is on the card's
    /// own button, it only stops and does not start again. Where the click goes decides whether the view returns.
    /// </summary>
    internal bool StopTypingByClick()
    {
        _clickedAway = _typing;
        StopTyping(false);
        return _clickedAway is not null;
    }

    /// <summary>Called when another window comes to the front. Writing ends as soon as the window loses the keyboard.</summary>
    public void CheckTyping()
    {
        if (_typing is not { } c || _handingOver) return;
        var window = c.Window.Handle;
        if (!DirectInput.HasKeyboard(window))
        {
            // When a window closes or gets minimised, Windows brings some other one to the front. The user is still here.
            var gone = !Native.IsWindowVisible(window) || Native.IsIconic(window);
            var next = Native.GetForegroundWindow();
            StopTyping();
            if (!gone) return;
            Native.TakeForeground(_space.Host);
            DirectInput.StayAbove(_space.Host, next);
            return;
        }
        // After a dialog closes, its window comes to the front.
        if (Native.GetForegroundWindow() != window) return;
        if (DirectInput.Popups is not { HasDialog: true }) DirectInput.Cover(_space.Host, window);
        DirectInput.StayAbove(_space.Host, window);
        _ = StayAbove(c);
    }

    /// <summary>
    /// Puts the window back to where it was among the others. One that was minimised stays open below all others, because
    /// minimising and restoring it on every click would be restless. <see cref="Workspace.MinimiseAgain"/> does it later.
    /// </summary>
    private void LetGo()
    {
        if (_mode == Mode.Touch) { LiftOff(); End(); }
        DirectInput.Leave();
        DirectInput.Popups?.Dispose();
        DirectInput.Popups = null;
        if (_typing is not { } c) return;
        _typing = null;
        DirectInput.Uncover(_space.Host, c.Window.Handle);
        if (!Native.IsWindow(c.Window.Handle)) return;
        if (_typingMinimised) DirectInput.PutLast(c.Window.Handle); else DirectInput.PutBelow(c.Window.Handle, _typingAbove);
    }

    private async Task StayAbove(Card c)
    {
        await Task.Delay(150);
        if (_typing == c && Native.GetForegroundWindow() == c.Window.Handle) DirectInput.StayAbove(_space.Host, c.Window.Handle);
    }

    /// <summary>The first click on a picture only starts the writing. It never presses anything in the window.</summary>
    private void WriteByClick(Card c)
    {
        _clickStarted = true;
        _ = StartTyping(c, true);
    }

    /// <summary>
    /// Tells the window that has the keyboard where the mouse is on its picture, or that it is not there. Without that,
    /// buttons that only show up under the mouse would never appear. At most about 60 times a second.
    /// </summary>
    private void PassMouseOn()
    {
        _mouseWaits = _mouseTimer.IsEnabled;
        if (_mouseWaits || _handingOver) return;
        if (_typing is { } c && _mode == Mode.Touch) _touch?.Move(OnPicture(c, _mouse));
        else if (_typing is { } over && _mode == Mode.None && !_menuOpen && PictureAt(_mouse) == over) DirectInput.Hover(over.Window.Handle, OnPicture(over, _mouse));
        else { DirectInput.Leave(); return; }
        _mouseTimer.Start();
    }

    /// <summary>Lets go of the button that was pressed on a picture.</summary>
    private async void LiftOff()
    {
        if (_touch is not { } touch || _typing is not { } c) return;
        _touch = null;
        var moved = (_mouse - _down).Length > 5 * _dpi;
        await touch.Release(OnPicture(c, _mouse));
        if (!touch.Accepted) Message?.Invoke($"Windows does not let this app click in {c.Window.AppName}, probably because it runs as administrator.");
        else if (touch.OnlyClicks && (moved || touch.Button != MouseButton.Left)) Message?.Invoke($"{c.Window.AppName} only takes simple clicks from here. Double-click its title to open it for the rest.");
        _ = StayAbove(c);
    }

    /// <summary>
    /// True when a click at a screen point belongs to a window's picture instead of the manager. Only a left click may
    /// switch to another window. The other buttons do something in the window the user is writing in.
    /// </summary>
    internal bool ClickGoesThrough(Native.POINT screen, bool left) => _typing is not null && !_menuOpen && PictureAt(ToCanvas(screen)) is { } c && (left || c == _typing);

    /// <summary>The place on a card's picture that shows a spot of the real window. Both are screen pixels.</summary>
    private Point? OnCanvas(Card c, Point real)
    {
        if (c != _typing || !_space.Cards.Contains(c)) return null;
        var (frame, now) = (Native.Frame(c.Window.Handle), Now);
        var (picture, o) = (Workspace.PreviewOf(c), PointToScreen(new Point()));
        return new Point(
            o.X + (picture.X + (real.X - frame.Left) / Math.Max(1, frame.Width) * picture.Width - now.X) * now.Zoom,
            o.Y + (picture.Y + (real.Y - frame.Top) / Math.Max(1, frame.Height) * picture.Height - now.Y) * now.Zoom);
    }

    private Card? PictureAt(Point p) => HitTest(p) is { Part: Part.Card, Card: { } c } && Shape(c) is var s && ShowsPicture(c, s) && s.Preview.Contains(p) && new Rect(0, 0, ViewWidth, ViewHeight).Contains(p) ? c : null;

    /// <summary>A point on a card's picture as a fraction of the window's width and height.</summary>
    private Point OnPicture(Card c, Point p) { var r = Shape(c).Preview; return new Point((p.X - r.X) / r.Width, (p.Y - r.Y) / r.Height); }

    // ---- Using the real windows ----

    /// <summary>Does what the user chose in Settings for a double-click.</summary>
    private void Use(Card c) { if (_settings.OpenMode == OpenMode.Write) _ = StartTyping(c); else _ = Open(c); }

    /// <summary>
    /// Zooms to 100 % and lays the real window exactly over its picture, so it feels like working inside the canvas.
    /// Maximised or oversized windows simply come to the front where they are.
    /// </summary>
    public async Task Open(Card c)
    {
        var h = c.Window.Handle;
        if (Native.IsHungAppWindow(h)) { Message?.Invoke($"{c.Window.AppName} is not responding right now."); return; }
        HideTip();
        CancelDrag();

        var placement = new Native.WINDOWPLACEMENT { Length = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
        Native.GetWindowPlacement(h, ref placement);
        var maximised = Native.IsZoomed(h) || Native.IsIconic(h) && (placement.Flags & 2 /* WPF_RESTORETOMAXIMIZED */) != 0;
        var work = Native.WorkArea(_space.Host);
        if (_settings.OpenMode == OpenMode.InPlace || maximised || c.Folded || IsHidden(c) || c.Size.Width > work.Width || c.Size.Height > work.Height) { BringForward(h); return; }

        var origin = PointToScreen(new Point());
        var x = Math.Round(Math.Clamp(origin.X + (ViewWidth - c.Size.Width) / 2, work.Left, work.Right - c.Size.Width));
        var y = Math.Round(Math.Clamp(origin.Y + (ViewHeight - c.Size.Height + HeaderMax * _dpi) / 2, work.Top, work.Bottom - c.Size.Height));
        var preview = Workspace.PreviewOf(c);
        var back = _overview ?? Now;
        try { await FlyTo(preview.X - (x - origin.X), preview.Y - (y - origin.Y), 1); }
        catch (TaskCanceledException) { return; }
        (_overview, _wentThere) = (back, false);

        if (Native.IsIconic(h))
        {
            Native.ShowWindowAsync(h, Native.SW_RESTORE);
            for (var i = 0; i < 25 && Native.IsIconic(h); i++) await Task.Delay(20);
        }
        Native.GetWindowRect(h, out var outer);
        var frame = Native.Frame(h);
        c.Original ??= Native.OwnRect(h);
        if (!Native.SetWindowPos(h, 0, (int)x - (frame.Left - outer.Left), (int)y - (frame.Top - outer.Top), 0, 0, Native.SWP_NOSIZE))
            Message?.Invoke($"Windows does not let this app move {c.Window.AppName}, probably because it runs as administrator.");
        BringForward(h);

        // A window changes size when it lands on a monitor with different scaling, so line the card up with the result.
        await Task.Delay(120);
        SyncWithWindow(c);
    }

    /// <summary>Lines a card up with its real window after the window was moved or resized on the canvas.</summary>
    public void SyncWithWindow(Card c)
    {
        var h = c.Window.Handle;
        if (_zoom != 1 || !Native.IsWindow(h) || Native.IsIconic(h) || Native.IsZoomed(h)) return;
        var frame = Native.Frame(h);
        c.Original ??= Native.OwnRect(h);
        c.Placed = Native.OwnRect(h);
        var o = PointToScreen(new Point());
        var world = new Rect(_x + frame.Left - o.X, _y + frame.Top - o.Y, frame.Width, frame.Height);
        if (world != Workspace.PreviewOf(c)) _space.Follow(c, world);
    }

    private static void BringForward(nint h)
    {
        if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
        Native.SetForegroundWindow(h);
    }

    private void OpenAll(Group g)
    {
        foreach (var c in _space.Members(g).OfType<Card>().Reverse().ToList()) if (!Native.IsHungAppWindow(c.Window.Handle)) BringForward(c.Window.Handle);
    }

    // ---- Menus and renaming ----

    private void ShowMenu(Hit hit)
    {
        HideTip();
        if (hit.Item is { } item && !_selected.Contains(item)) Select([item]);
        if (hit.Note is { } note)
        {
            var menu = new ContextMenu();
            var chosen = _selected.ToList();
            if (chosen.Count == 1) menu.Items.Add(Item("Write", () => _ = Write(note), "Enter"));
            menu.Items.Add(new MenuItem { Header = "Colour", ItemsSource = MarkItems(chosen) });
            AddMoveItems(menu, chosen);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(chosen.Count == 1 ? "Delete the note" : "Take these off the canvas", () => _space.Remove(chosen), "Del"));
            Show(menu);
        }
        else if (hit.Card is { } card)
        {
            var cards = _selected.ToList();
            var many = cards.Count > 1;
            var menu = new ContextMenu();
            if (!many) menu.Items.Add(Item("Open this window", () => _ = Open(card), _settings.OpenMode == OpenMode.Write ? null : "Enter"));
            if (!many) menu.Items.Add(Item("Write here without opening it", () => _ = StartTyping(card), "W"));
            if (!many) menu.Items.Add(Item("Rename…", () => Rename(card), "F2"));
            menu.Items.Add(new MenuItem { Header = "Mark", ItemsSource = MarkItems(cards) });
            if (!many) menu.Items.Add(Item("Add a note", () => AddNote(card, null, default), "N"));
            menu.Items.Add(Item(cards.OfType<Card>().Any(c => !c.Folded) ? "Fold" : "Unfold", () => _space.ToggleFold(cards), "Space"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(many ? "Group these" : "New group with this window", GroupSelected, "Ctrl+G"));
            AddMoveItems(menu, cards);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Take off the canvas", () => _space.Remove(cards), "Del"));
            if (!many) menu.Items.Add(Item($"Close {card.Window.AppName} window", () => Native.PostMessage(card.Window.Handle, Native.WM_CLOSE, 0, 0)));
            Show(menu);
        }
        else if (hit.Group is { } g)
        {
            var menu = new ContextMenu();
            if (KeyOf(g) is { } keys) menu.Items.Add(Item("Go there", () => JumpTo(g.Key!.Value), keys));
            menu.Items.Add(Item("Bring all to the front", () => OpenAll(g)));
            menu.Items.Add(Item("Add a note", () => AddNote(null, g, default)));
            menu.Items.Add(Item("Rename…", () => Rename(g)));
            menu.Items.Add(new MenuItem { Header = "Colour", ItemsSource = Palette.Marks.Select((m, i) => Item(m.Name, () => _space.SetColor(g, i + 1), null, Palette.MarkBrush(i + 1))).ToList() });
            if (_settings.GroupKeys != GroupKeyChoice.Off) menu.Items.Add(new MenuItem { Header = "Number", ItemsSource = NumberItems(g) });
            menu.Items.Add(Item(g.Folded ? "Unfold" : "Fold", () => _space.ToggleFold(g)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Ungroup (keep the windows)", () => _space.Ungroup(g)));
            menu.Items.Add(Item("Take all off the canvas", () => _space.Remove(_space.Members(g).ToList())));
            Show(menu);
        }
        else
        {
            var menu = new ContextMenu();
            var at = ToWorld(_mouse);
            menu.Items.Add(Item("New note here", () => AddNote(null, _space.Groups.FirstOrDefault(g => _space.RectOf(g).Contains(at)), at), "N"));
            menu.Items.Add(Item("Add all open windows", () => AddAt(_space.Others.ToList(), Center)));
            menu.Items.Add(Item("Tidy up", TidyUp, "Ctrl+T"));
            menu.Items.Add(Item("Show everything", () => FitAll(), "Ctrl+0"));
            menu.Items.Add(Item("Undo", _space.Undo, "Ctrl+Z"));
            Show(menu);
        }
    }

    private void AddMoveItems(ContextMenu menu, List<Item> items)
    {
        var others = _space.Groups.Where(g => _space.Members(g).Any() && items.Any(i => i.Group != g)).ToList();
        if (others.Count > 0) menu.Items.Add(new MenuItem { Header = "Move to group", ItemsSource = others.Select(g => Item(g.Name, () => _space.MoveInto(items, g), null, Palette.MarkBrush(g.Color))).ToList() });
    }

    /// <summary>The shortcut that leads to a group, or null when it has none.</summary>
    private string? KeyOf(Group g) => g.Key is > 0 and { } key ? _settings.GroupKey(key) : null;

    public ContextMenu NumberMenu(Group g) => new() { ItemsSource = NumberItems(g) };

    private List<MenuItem> NumberItems(Group g) =>
    [
        .. Enumerable.Range(1, Workspace.GroupKeys).Select(k => Item(
            _space.GroupWithKey(k) is not { } owner ? $"{k}" : owner == g ? $"{k}  (this group)" : $"{k}  (swap with {owner.Name})", () => _space.SetKey(g, k), _settings.GroupKey(k))),
        Item("No number", () => _space.SetKey(g, 0)),
    ];

    // ---- Notes ----

    /// <summary>
    /// Adds a note to what is selected: next to a single window, or into the group when several of its windows are selected.
    /// Otherwise it goes to the middle of the view.
    /// </summary>
    public void AddNote()
    {
        var card = OnlyCard ?? OnlyNote?.Owner;
        var groups = _selected.Select(i => i.Group).Distinct().ToList();
        var group = card is null && groups is [{ } only] ? only : null;
        AddNote(card, group, group is null ? Center : default);
    }

    private void AddNote(Card? card, Group? group, Point at)
    {
        CloseEditor();
        CancelDrag();
        if ((card?.Group ?? group) is { Folded: true } folded) _space.ToggleFold(folded);
        if (group is not null && at == default) at = _space.RectOf(group) is var r ? new Point(r.X + r.Width / 2, r.Y + r.Height / 2) : at;
        var note = _space.AddNote(card, group, at);
        Select([note]);
        _ = Write(note, true);
    }

    /// <summary>Lets the user write in a note. A click anywhere else or Esc finishes. What was written is always kept.</summary>
    private async Task Write(Note note, bool fresh = false)
    {
        HideTip();
        // The menu or button that led here takes the focus back while it closes.
        await Dispatcher.Yield(DispatcherPriority.Background);
        var world = Workspace.RectOf(note);
        if (!View.Contains(world))
        {
            // Show the window it belongs to as well, if there is room.
            var both = note.Owner is { } card ? Rect.Union(world, Workspace.RectOf(card)) : world;
            _overview = null;
            Fit(both, true, Now.Zoom);
            for (var i = 0; i < 30 && _flight is not null; i++) await Task.Delay(20);
        }
        if (!_space.Notes.Contains(note)) return;

        var shape = ShapeOf(note);
        double width = Math.Clamp(shape.Width / _dpi, 260, Math.Max(260, ActualWidth - 20)), most = Math.Max(120, ActualHeight - 60);
        var left = Math.Clamp(shape.Left / _dpi, 0, Math.Max(0, ActualWidth - width));
        var box = new TextBox
        {
            Text = note.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = Note.LongestText, MinHeight = Math.Min(most, Math.Max(76, shape.Height / _dpi)), MaxHeight = most,
            FontSize = Math.Clamp(Note.TextSize * _zoom / _dpi, 14, 30), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            Foreground = Palette.Current.Text, CaretBrush = Palette.Current.Text,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "Note");
        foreach (var state in new[] { "", "PointerOver", "Focused" }) box.Resources["TextControlBackground" + state] = Brushes.Transparent;
        var hint = new TextBlock { Text = "Click anywhere else when you are done", Margin = new Thickness(10, 3, 10, 5), FontSize = 11, Foreground = Palette.Current.Muted };
        var popup = new Popup
        {
            Child = new Border
            {
                Width = width, Background = Palette.Current.Paper(note.Mark), BorderBrush = Palette.Current.Accent, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(5),
                Child = new StackPanel { Children = { box, hint } },
            },
            PlacementTarget = this, Placement = PlacementMode.Relative, StaysOpen = false, AllowsTransparency = true,
            HorizontalOffset = SystemParameters.MenuDropAlignment ? left + width : left, VerticalOffset = Math.Clamp(shape.Top / _dpi, 0, Math.Max(0, ActualHeight - 120)),
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape && !(e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)) return;
            e.Handled = true;
            popup.IsOpen = false;
        };
        popup.Closed += (_, _) => { if (_editor == popup) _editor = null; if (_writing == note) _writing = null; _space.SetText(note, box.Text, fresh); RequestFrame(); Focus(); };
        popup.Opened += (_, _) => { box.Focus(); Keyboard.Focus(box); box.CaretIndex = box.Text.Length; };
        CloseEditor();
        (_editor, _writing) = (popup, note);
        RequestFrame();
        popup.IsOpen = true;
    }

    /// <summary>Finishes writing in a note or a name, for example because the canvas is about to move.</summary>
    private void CloseEditor() { if (_editor is { } open) open.IsOpen = false; }

    public void TidyUp() { _space.Tidy(Aspect); FitAll(); }

    public void GroupSelected()
    {
        CloseEditor();
        if (_selected.Count == 0) { Message?.Invoke("Select windows first: Ctrl+click them, or Shift+drag a box around them."); return; }
        if (_space.CreateGroup(_selected.ToList(), 1.6) is { } g) Rename(g);
    }

    public ContextMenu MarkMenu(IReadOnlyCollection<Item> cards) => new() { ItemsSource = MarkItems(cards) };

    private List<MenuItem> MarkItems(IReadOnlyCollection<Item> cards) =>
    [
        .. Palette.Marks.Select((m, i) => Item(m.Name, () => _space.SetMark(cards, i + 1), (i + 1).ToString(), Palette.MarkBrush(i + 1))),
        Item(cards.All(c => c is Note) ? "No colour" : "No mark", () => _space.SetMark(cards, 0), "0"),
    ];

    private static MenuItem Item(string text, Action action, string? keys = null, Brush? dot = null)
    {
        var item = new MenuItem { Header = text.Replace("_", "__"), InputGestureText = keys ?? "" };
        if (dot is not null) item.Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = dot };
        item.Click += (_, _) => action();
        return item;
    }

    private void Show(ContextMenu menu)
    {
        HideTip();
        TextOptions.SetTextFormattingMode(menu, TextFormattingMode.Display);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (this, PlacementMode.MousePoint, true);
    }

    private void Rename(Card c) => Edit(c.Label, Shape(c).Header, text => _space.Rename(c, text == c.Window.Title ? null : text), "Leave empty to use the window's own title");
    private void Rename(Group g) => Dispatcher.BeginInvoke(() => Edit(g.Name, Shape(g).Header, text => _space.Rename(g, text), "Name this group, for example after a feature"), DispatcherPriority.Background);

    private void Edit(string text, Rect header, Action<string> accept, string hint)
    {
        const double width = 280;
        var left = Math.Clamp(header.Left / _dpi, 0, Math.Max(0, ActualWidth - width));
        var box = new TextBox { Text = text, Width = width, ToolTip = hint };
        var popup = new Popup
        {
            Child = new Border { Child = box, Background = Palette.Current.CardHeader, CornerRadius = new CornerRadius(4) },
            PlacementTarget = this, Placement = PlacementMode.Relative, StaysOpen = false, AllowsTransparency = true,
            // When Windows is set up for left-opening menus, popups hang from their right edge instead of their left one.
            HorizontalOffset = SystemParameters.MenuDropAlignment ? left + width : left, VerticalOffset = Math.Clamp(header.Top / _dpi, 0, Math.Max(0, ActualHeight - 40)),
        };
        var cancelled = false;
        box.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            cancelled = e.Key == Key.Escape;
            popup.IsOpen = false;
            e.Handled = true;
        };
        popup.Closed += (_, _) => { if (_editor == popup) _editor = null; if (!cancelled && box.Text != text) accept(box.Text); Focus(); };
        popup.Opened += (_, _) => { box.Focus(); Keyboard.Focus(box); box.SelectAll(); };
        CloseEditor();
        _editor = popup;
        popup.IsOpen = true;
    }
}
