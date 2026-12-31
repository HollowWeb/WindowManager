using System.Windows;
using Xunit;

namespace WindowManager.Tests;

public class LayoutTests
{
    private const double Gap = 48;

    [Fact]
    public void NearestFree_leaves_a_free_box_alone() =>
        Assert.Equal(new Point(500, 500), Layout.NearestFree(new Rect(500, 500, 100, 100), [new Rect(0, 0, 100, 100)], Gap));

    [Fact]
    public void NearestFree_moves_the_shortest_way()
    {
        // Overlaps the right edge slightly, so it should slide right and keep its height.
        var p = Layout.NearestFree(new Rect(90, 10, 100, 100), [new Rect(0, 0, 100, 100)], Gap);
        Assert.Equal(new Point(148, 10), p);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void NearestFree_never_covers_anything_and_beats_a_brute_force_search(int seed)
    {
        var random = new Random(seed);
        var placed = new List<Rect>();
        for (var i = 0; i < 40; i++)
        {
            var box = new Rect(random.Next(3000), random.Next(3000), 200 + random.Next(800), 100 + random.Next(600));
            var p = Layout.NearestFree(box, placed, Gap);
            var result = new Rect(p, box.Size);
            Assert.DoesNotContain(placed, o => Layout.Overlaps(result, o, Gap));

            var distance = (p - box.TopLeft).Length;
            for (var angle = 0.0; angle < Math.PI * 2; angle += 0.05)
                for (var r = 0.0; r < distance - 5; r += Math.Max(10, distance / 40))
                {
                    var closer = Rect.Offset(box, Math.Cos(angle) * r, Math.Sin(angle) * r);
                    Assert.Contains(placed, o => Layout.Overlaps(closer, o, Gap));
                }
            placed.Add(result);
        }
    }

    [Theory]
    [InlineData(1, 1.78)] [InlineData(7, 1.78)] [InlineData(20, 2.39)] [InlineData(60, 0.6)]
    public void Pack_never_overlaps_and_uses_the_view(int count, double aspect)
    {
        var random = new Random(count);
        var sizes = Enumerable.Range(0, count).Select(_ => new Size(720 + random.Next(2000), 500 + random.Next(1200))).ToList();
        var rects = Layout.Pack(sizes, Gap, aspect).Select((p, i) => new Rect(p, sizes[i])).ToList();
        for (var i = 0; i < rects.Count; i++)
            for (var j = i + 1; j < rects.Count; j++) Assert.False(Layout.Overlaps(rects[i], rects[j], Gap));

        if (count < 5) return;
        var all = rects.Aggregate(Rect.Empty, Rect.Union);
        var scale = Math.Min(aspect / all.Width, 1 / all.Height);
        Assert.True(rects.Sum(r => r.Width * r.Height) * scale * scale / aspect > 0.35, "the arrangement wastes too much space");
    }

    [Fact]
    public void Snap_aligns_close_edges_and_ignores_far_ones()
    {
        Rect[] others = [new(0, 0, 100, 100)];
        Assert.Equal(new Vector(-3, 4), Layout.Snap(new Rect(3, 144, 100, 100), others, Gap, 8));
        Assert.Equal(new Vector(0, 0), Layout.Snap(new Rect(1000, 1000, 100, 100), others, Gap, 8));
    }

    [Fact]
    public void Subtract_keeps_the_largest_visible_part()
    {
        Assert.Equal(new Rect(40, 0, 60, 100), Layout.Subtract(new Rect(0, 0, 100, 100), new Rect(-10, 20, 50, 200)));
        Assert.Equal(new Rect(0, 0, 100, 100), Layout.Subtract(new Rect(0, 0, 100, 100), new Rect(200, 0, 50, 50)));
        var gone = Layout.Subtract(new Rect(10, 10, 20, 20), new Rect(0, 0, 100, 100));
        Assert.Equal(0, gone.Width * gone.Height);
    }

    [Theory]
    [InlineData("Ctrl+Alt+W", true)] [InlineData("Ctrl+Shift+1", true)] [InlineData("Win+F9", true)]
    [InlineData("W", false)] [InlineData("Ctrl+Nonsense", false)] [InlineData("", false)]
    public void Shortcut_text_is_understood(string text, bool valid) => Assert.Equal(valid, Shortcut.TryParse(text, out _, out _));

    [Theory]
    [InlineData(100, 200, Edges.Left)]
    [InlineData(94, 200, Edges.Left)]
    [InlineData(500, 200, Edges.Right)]
    [InlineData(300, 405, Edges.Bottom)]
    [InlineData(300, 101, Edges.Top)]
    [InlineData(499, 399, Edges.Right | Edges.Bottom)]
    [InlineData(480, 404, Edges.Right | Edges.Bottom)]
    [InlineData(98, 103, Edges.Left | Edges.Top)]
    [InlineData(300, 250, Edges.None)]
    [InlineData(80, 200, Edges.None)]
    public void Edges_can_be_grabbed_slightly_inside_and_outside(double x, double y, Edges expected) =>
        Assert.Equal(expected, Layout.EdgesAt(new Rect(100, 100, 400, 300), new Point(x, y), 3, 6));

    [Fact]
    public void Reading_order_goes_by_rows_even_when_cards_are_not_level()
    {
        Rect[] cards = [new(1200, 95, 1000, 800), new(0, 105, 900, 700), new(2400, 300, 900, 700), new(1000, 1000, 900, 900), new(0, 1010, 900, 300)];
        Assert.Equal([cards[1], cards[0], cards[2], cards[4], cards[3]], Layout.InReadingOrder(cards, r => r));
    }

    [Fact]
    public void Stretching_changes_only_the_dragged_sides()
    {
        var size = new Size(800, 600);
        Assert.Equal(new Size(850, 600), Layout.Stretch(size, Edges.Right, new Vector(50, 70)));
        Assert.Equal(new Size(750, 530), Layout.Stretch(size, Edges.Left | Edges.Top, new Vector(50, 70)));
        Assert.Equal(new Size(0, 600), Layout.Stretch(size, Edges.Left, new Vector(5000, 0)));
    }
}
