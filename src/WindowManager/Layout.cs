using System.Windows;

namespace WindowManager;

/// <summary>Pure geometry for arranging cards. No window or UI code, so it can be tested on its own.</summary>
public static class Layout
{
    private const double Epsilon = 0.01;

    public static bool Overlaps(Rect a, Rect b, double gap) =>
        a.Left < b.Right + gap - Epsilon && b.Left < a.Right + gap - Epsilon &&
        a.Top < b.Bottom + gap - Epsilon && b.Top < a.Bottom + gap - Epsilon;

    /// <summary>
    /// The top-left position closest to where <paramref name="box"/> already is that keeps <paramref name="gap"/>
    /// to every obstacle. The closest free spot always lines up with the original position or an obstacle edge on
    /// each axis, so only those coordinates need checking. A <paramref name="sideways"/> above 1 prefers left and right
    /// over up and down, which suits wide screens.
    /// </summary>
    public static Point NearestFree(Rect box, IReadOnlyList<Rect> obstacles, double gap, double sideways = 1)
    {
        if (!obstacles.Any(o => Overlaps(box, o, gap))) return box.TopLeft;

        var xs = new List<double> { box.X };
        var ys = new List<double> { box.Y };
        foreach (var o in obstacles)
        {
            xs.Add(o.Left - gap - box.Width); xs.Add(o.Right + gap);
            ys.Add(o.Top - gap - box.Height); ys.Add(o.Bottom + gap);
        }
        xs.Sort((a, b) => Math.Abs(a - box.X).CompareTo(Math.Abs(b - box.X)));
        ys.Sort((a, b) => Math.Abs(a - box.Y).CompareTo(Math.Abs(b - box.Y)));

        var best = box.TopLeft;
        var bestDistance = double.MaxValue;
        foreach (var x in xs)
        {
            var dx = (x - box.X) * (x - box.X);
            if (dx >= bestDistance) break;
            foreach (var y in ys)
            {
                var distance = dx + (y - box.Y) * (y - box.Y) * sideways * sideways;
                if (distance >= bestDistance) break;
                var candidate = new Rect(x, y, box.Width, box.Height);
                if (obstacles.Any(o => Overlaps(candidate, o, gap))) continue;
                best = candidate.TopLeft;
                bestDistance = distance;
                break;
            }
        }
        return best;
    }

    /// <summary>
    /// Arranges boxes in rows, keeping their order, with the row width chosen so the result fills a view of the
    /// given aspect ratio (width / height) as well as possible.
    /// </summary>
    public static Point[] Pack(IReadOnlyList<Size> sizes, double gap, double aspect)
    {
        if (sizes.Count == 0) return [];
        var widest = sizes.Max(s => s.Width);
        var total = sizes.Sum(s => s.Width + gap) - gap;
        Point[] best = [];
        var bestScale = -1.0;
        const int steps = 40;
        for (var i = 0; i <= steps; i++)
        {
            var (points, size) = Rows(sizes, gap, widest + (total - widest) * i / steps);
            var scale = Math.Min(aspect / size.Width, 1 / size.Height);
            if (scale <= bestScale * (1 + 1e-9)) continue;
            (best, bestScale) = (points, scale);
        }
        return best;
    }

    private static (Point[] Points, Size Size) Rows(IReadOnlyList<Size> sizes, double gap, double limit)
    {
        var points = new Point[sizes.Count];
        double x = 0, y = 0, rowHeight = 0, width = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            if (x > 0 && x + sizes[i].Width > limit + Epsilon) { x = 0; y += rowHeight + gap; rowHeight = 0; }
            points[i] = new Point(x, y);
            width = Math.Max(width, x + sizes[i].Width);
            rowHeight = Math.Max(rowHeight, sizes[i].Height);
            x += sizes[i].Width + gap;
        }
        return (points, new Size(width, y + rowHeight));
    }

    /// <summary>How far to nudge a dragged box so its edges line up with nearby ones, or zero when nothing is close.</summary>
    public static Vector Snap(Rect box, IEnumerable<Rect> others, double gap, double reach)
    {
        double dx = double.MaxValue, dy = double.MaxValue;
        foreach (var o in others)
        {
            if (box.Top < o.Bottom + 4 * gap && o.Top < box.Bottom + 4 * gap)
                foreach (var d in new[] { o.Left - box.Left, o.Right - box.Right, o.Right + gap - box.Left, o.Left - gap - box.Right })
                    if (Math.Abs(d) < Math.Abs(dx)) dx = d;
            if (box.Left < o.Right + 4 * gap && o.Left < box.Right + 4 * gap)
                foreach (var d in new[] { o.Top - box.Top, o.Bottom - box.Bottom, o.Bottom + gap - box.Top, o.Top - gap - box.Bottom })
                    if (Math.Abs(d) < Math.Abs(dy)) dy = d;
        }
        return new Vector(Math.Abs(dx) <= reach ? dx : 0, Math.Abs(dy) <= reach ? dy : 0);
    }

    /// <summary>
    /// Row by row, each from left to right. Things count as one row when their top lies above the middle of the row's
    /// highest one, because cards placed by hand are never at exactly the same height.
    /// </summary>
    public static IEnumerable<T> InReadingOrder<T>(IEnumerable<T> items, Func<T, Rect> rectOf)
    {
        var rest = items.Select(i => (Item: i, Rect: rectOf(i))).OrderBy(i => i.Rect.Top).ToList();
        while (rest.Count > 0)
        {
            var middle = rest[0].Rect.Top + rest[0].Rect.Height / 2;
            var row = rest.TakeWhile(i => i.Rect.Top <= middle).ToList();
            foreach (var (item, _) in row.OrderBy(i => i.Rect.Left)) yield return item;
            rest.RemoveRange(0, row.Count);
        }
    }

    /// <summary>
    /// The new positions when two boxes swap places. Boxes of different sizes still end up side by side with the same gap,
    /// because each one moves to the opposite end of the space both take up together.
    /// </summary>
    public static (Point A, Point B) Swap(Rect a, Rect b)
    {
        static (double A, double B) Along(double a, double aLength, double b, double bLength) =>
            a + aLength <= b ? (b + bLength - aLength, a) : b + bLength <= a ? (b, a + aLength - bLength) : (b, a);
        var (x, y) = (Along(a.X, a.Width, b.X, b.Width), Along(a.Y, a.Height, b.Y, b.Height));
        return (new Point(x.A, y.A), new Point(x.B, y.B));
    }

    /// <summary>How much of <paramref name="r"/> lies inside <paramref name="area"/>: 0 for nothing, 1 for all of it.</summary>
    public static double ShareInside(Rect r, Rect area)
    {
        var part = Rect.Intersect(r, area);
        return part.IsEmpty || r.Width * r.Height <= 0 ? 0 : part.Width * part.Height / (r.Width * r.Height);
    }

    /// <summary>How far a point is away from a rectangle, 0 when it lies inside.</summary>
    public static double Distance(Rect r, Point p) =>
        new Vector(Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right)), Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom))).Length;

    /// <summary>The largest rectangle left of <paramref name="r"/> after cutting out <paramref name="hole"/>.</summary>
    public static Rect Subtract(Rect r, Rect hole)
    {
        var cut = Rect.Intersect(r, hole);
        if (cut.IsEmpty || cut.Width <= 0 || cut.Height <= 0) return r;
        Rect[] parts =
        [
            new(r.Left, r.Top, cut.Left - r.Left, r.Height),
            new(cut.Right, r.Top, r.Right - cut.Right, r.Height),
            new(r.Left, r.Top, r.Width, cut.Top - r.Top),
            new(r.Left, cut.Bottom, r.Width, r.Bottom - cut.Bottom),
        ];
        return parts.MaxBy(p => p.Width * p.Height);
    }

    /// <summary>The size something gets when some of its edges are dragged. The other edges stay where they are.</summary>
    public static Size Stretch(Size size, Edges edges, Vector by) => new(
        Math.Max(0, size.Width + (edges.HasFlag(Edges.Right) ? by.X : edges.HasFlag(Edges.Left) ? -by.X : 0)),
        Math.Max(0, size.Height + (edges.HasFlag(Edges.Bottom) ? by.Y : edges.HasFlag(Edges.Top) ? -by.Y : 0)));

    /// <summary>The edges of <paramref name="r"/> a point is close enough to grab.</summary>
    public static Edges EdgesAt(Rect r, Point p, double inside, double outside)
    {
        if (!Rect.Inflate(r, outside, outside).Contains(p)) return Edges.None;
        // Corners are easier to hit when they reach a little further along the sides.
        var x = p.X <= r.Left + inside ? Edges.Left : p.X >= r.Right - inside ? Edges.Right : Edges.None;
        var y = p.Y <= r.Top + inside ? Edges.Top : p.Y >= r.Bottom - inside ? Edges.Bottom : Edges.None;
        var corner = 3 * (inside + outside);
        if (y != Edges.None && x == Edges.None) x = p.X <= r.Left + corner ? Edges.Left : p.X >= r.Right - corner ? Edges.Right : Edges.None;
        else if (x != Edges.None && y == Edges.None) y = p.Y <= r.Top + corner ? Edges.Top : p.Y >= r.Bottom - corner ? Edges.Bottom : Edges.None;
        return x | y;
    }
}
