using System.Windows;
using Xunit;

namespace WindowManager.Tests;

/// <summary>Uses made-up window handles: the workspace only does geometry here and never touches a real window.</summary>
public class WorkspaceTests
{
    private readonly Workspace _space = new(new Settings());

    private Card Card(double x, double y, double w = 1400, double h = 900)
    {
        var card = new Card(new AppWindow(-1, 1, "", "Test", "Test") { Title = $"{x},{y}" }) { X = x, Y = y, Size = new Size(w, h) };
        _space.Cards.Add(card);
        return card;
    }

    private void AssertNothingOverlaps()
    {
        var items = _space.Cards.Where(c => c.Group is null).Select(Workspace.RectOf).Concat(_space.Groups.Select(g => _space.RectOf(g))).ToList();
        foreach (var g in _space.Groups) AssertApart(_space.Members(g).Select(Workspace.RectOf).ToList());
        AssertApart(items);
    }

    private static void AssertApart(List<Rect> rects)
    {
        for (var i = 0; i < rects.Count; i++)
            for (var j = i + 1; j < rects.Count; j++) Assert.False(Layout.Overlaps(rects[i], rects[j], Workspace.Gap), $"{rects[i]} covers {rects[j]}");
    }

    [Fact]
    public void Dropping_on_another_card_finds_a_free_spot()
    {
        var a = Card(0, 0); var b = Card(300, 200);
        Drop([b], new Vector(0, 0));
        Assert.Equal(new Point(0, 0), new Point(a.X, a.Y));
        AssertNothingOverlaps();
    }

    [Fact]
    public void Dragging_into_and_out_of_a_group_changes_membership()
    {
        var a = Card(0, 0); var b = Card(2000, 0); var c = Card(9000, 9000);
        var group = _space.CreateGroup([a, b], 1.6)!;
        var frame = _space.RectOf(group);
        Drop([c], new Vector(frame.X + 100 - c.X, frame.Y + 100 - c.Y));
        Assert.Same(group, c.Group);
        AssertNothingOverlaps();

        Drop([c], new Vector(20000, 20000));
        Assert.Null(c.Group);
        Assert.Equal(2, _space.Members(group).Count());
        AssertNothingOverlaps();
    }

    [Fact]
    public void Moving_every_member_moves_the_group()
    {
        var a = Card(0, 0); var b = Card(2000, 0);
        var group = _space.CreateGroup([a, b], 1.6)!;
        Drop([a, b], new Vector(9000, 0));
        Assert.Same(group, a.Group);
        Assert.Same(group, b.Group);
    }

    [Theory]
    [InlineData(300, 0)]        // a little to the side
    [InlineData(-2400, 0)]      // past its neighbour, to swap places
    [InlineData(-1300, 0)]      // right on top of its neighbour
    [InlineData(0, 600)]        // partly below the frame, to start a second row
    [InlineData(700, 300)]
    public void Moving_a_card_inside_its_group_keeps_it_there(double x, double y)
    {
        var a = Card(0, 0); var b = Card(2000, 0); var outside = Card(9000, 0);
        var group = _space.CreateGroup([a, b], 3)!;
        Assert.True(b.X > a.X);
        Drop([b], new Vector(x, y));
        Assert.Same(group, b.Group);
        Assert.Same(group, a.Group);
        Assert.Null(outside.Group);
        AssertNothingOverlaps();
    }

    [Fact]
    public void Swapping_two_cards_leaves_the_group_where_it_was()
    {
        var a = Card(0, 0); var b = Card(2000, 0); var right = Card(4000, 0);
        var group = _space.CreateGroup([a, b], 3)!;
        var (before, place) = (_space.RectOf(group), new Point(right.X, right.Y));
        Assert.True(a.X < b.X);
        Drop([a], new Vector(b.X - a.X, 0));
        Assert.True(b.X < a.X);
        Assert.Equal(before, _space.RectOf(group));
        Assert.Equal(place, new Point(right.X, right.Y));
        AssertNothingOverlaps();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    public void Dropping_a_card_on_another_one_of_its_group_swaps_them(int from, int to)
    {
        var cards = new[] { Card(0, 0), Card(2000, 0, 900, 700), Card(4000, 0, 1400, 1000) };
        var group = _space.CreateGroup(cards, 9)!;
        var order = Layout.InReadingOrder(cards, Workspace.RectOf).ToList();
        var target = order[to];
        Drop([order[from]], new Vector(0.8 * (target.X - order[from].X), 30));

        (order[from], order[to]) = (order[to], order[from]);
        Assert.Equal(order, cards.OrderBy(c => c.X));
        Assert.All(cards, c => Assert.Same(group, c.Group));
        AssertNothingOverlaps();
    }

    [Fact]
    public void A_card_leaves_only_when_it_is_clearly_outside()
    {
        var a = Card(0, 0); var b = Card(2000, 0);
        var group = _space.CreateGroup([a, b], 3)!;
        var start = _space.RectOf(group);
        var drag = _space.StartDrag(b, [b]);
        var grab = new Vector(200, 50);

        // Four fifths outside, with the mouse outside too: gone, and the frame closes around the rest.
        var far = new Point(start.Right - Workspace.RectOf(b).Width / 5, b.Y);
        b.X = far.X;
        var mouse = new Point(start.Right + 10, far.Y);
        Assert.Null(_space.Destination(drag, b, mouse));
        Assert.True(_space.FrameDuring(drag, group, mouse).Width < start.Width);

        // Half outside: still a member, and the frame reaches around it.
        b.X = start.Right - Workspace.RectOf(b).Width / 2;
        Assert.Same(group, _space.Destination(drag, b, mouse));
        Assert.True(_space.FrameDuring(drag, group, mouse).Contains(start));
        Assert.True(_space.FrameDuring(drag, group, mouse).Contains(Workspace.RectOf(b)));

        // The other way round, a big card that is held inside the frame stays as well.
        Assert.Same(group, _space.Destination(drag, b, b.X + grab.X < start.Right ? new Point(b.X, b.Y) + grab : start.TopLeft));
    }

    [Fact]
    public void Dragging_a_mixed_selection_changes_no_groups()
    {
        var a = Card(0, 0); var b = Card(2000, 0); var loose = Card(6000, 0);
        var group = _space.CreateGroup([a, b], 3)!;
        Drop([b, loose], new Vector(100, 80));
        Assert.Same(group, b.Group);
        Assert.Null(loose.Group);
        Drop([loose, b], new Vector(100, 80));
        Assert.Same(group, b.Group);
        Assert.Null(loose.Group);
        AssertNothingOverlaps();
    }

    [Fact]
    public void Cards_can_go_from_one_group_straight_into_another()
    {
        var a = Card(0, 0); var b = Card(2000, 0); var c = Card(9000, 0); var d = Card(11000, 0);
        var (one, two) = (_space.CreateGroup([a, b], 3)!, _space.CreateGroup([c, d], 3)!);
        Drop([b], new Point(c.X + 100, c.Y + 100) - new Point(b.X, b.Y));
        Assert.Same(two, b.Group);
        Assert.Same(one, a.Group);
        _space.MoveInto([b, d], one);
        Assert.All([a, b, d], x => Assert.Same(one, x.Group));
        Assert.Same(two, c.Group);
        AssertNothingOverlaps();
    }

    /// <summary>Drags cards the way the canvas does. The mouse holds the first one near its top left corner.</summary>
    private void Drop(Card[] cards, Vector by)
    {
        var drag = _space.StartDrag(cards[0], cards);
        foreach (var c in cards) { c.X += by.X; c.Y += by.Y; }
        _space.Drop(drag, new Point(cards[0].X + 20, cards[0].Y + 20));
    }

    [Fact]
    public void Unfolding_makes_room()
    {
        var a = Card(0, 0);
        _space.ToggleFold([a]);
        Card(0, 200); Card(0, 1400);
        _space.ToggleFold([a]);
        Assert.Equal(new Point(0, 0), new Point(a.X, a.Y));
        AssertNothingOverlaps();
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void A_long_session_of_random_changes_never_overlaps(int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < 25; i++) { var c = Card(random.Next(8000), random.Next(8000), 320 + random.Next(3000), 300 + random.Next(1100)); Drop([c], default); }
        for (var i = 0; i < 80; i++)
        {
            var some = _space.Cards.OrderBy(_ => random.Next()).Take(1 + random.Next(4)).ToList();
            switch (random.Next(6))
            {
                case 0: _space.CreateGroup(some, 1.6); break;
                case 1: _space.ToggleFold(some); break;
                case 2 when _space.Groups.Count > 0: _space.ToggleFold(_space.Groups[random.Next(_space.Groups.Count)]); break;
                case 3 when _space.Groups.Count > 0: _space.Ungroup(_space.Groups[random.Next(_space.Groups.Count)]); break;
                case 4: _space.Tidy(1.8); break;
                default: Drop([.. some], new Vector(random.Next(-4000, 4000), random.Next(-4000, 4000))); break;
            }
            AssertNothingOverlaps();
        }
    }
}
