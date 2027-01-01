using System.Text.Json;
using System.Windows;
using Xunit;

namespace WindowManager.Tests;

public class NoteTests
{
    private readonly Workspace _space = new(new Settings());

    private Card Card(double x, double y, double w = 1400, double h = 900)
    {
        var card = new Card(new AppWindow(-1, 1, "", "Test", "Test") { Title = $"{x},{y}" }) { X = x, Y = y, Size = new Size(w, h) };
        _space.Cards.Add(card);
        return card;
    }

    private Note Note(string text, Card? card = null, Group? group = null, Point at = default)
    {
        var note = _space.AddNote(card, group, at);
        _space.SetText(note, text, true);
        return note;
    }

    /// <summary>Drags things the way the canvas does. The mouse holds the first one in its top left corner.</summary>
    private void Drop(Item[] items, Vector by, bool stick = true)
    {
        var drag = _space.StartDrag(items[0], items);
        foreach (var i in drag.Items) { i.X += by.X; i.Y += by.Y; }
        _space.Drop(drag, new Point(items[0].X + 20, items[0].Y + 20), stick);
    }

    private void AssertNothingOverlaps()
    {
        static bool Free(Item i) => i is not WindowManager.Note { Owner: not null };
        void Apart(List<Rect> rects, double gap)
        {
            for (var i = 0; i < rects.Count; i++)
                for (var j = i + 1; j < rects.Count; j++) Assert.False(Layout.Overlaps(rects[i], rects[j], gap), $"{rects[i]} covers {rects[j]}");
        }
        Apart([.. _space.Items.Where(i => Free(i) && i.Group is null).Select(_space.BlockOf), .. _space.Groups.Select(g => _space.RectOf(g))], Workspace.Gap);
        foreach (var g in _space.Groups) Apart(_space.Members(g).Where(Free).Select(_space.BlockOf).ToList(), Workspace.Gap);
        foreach (var c in _space.Cards) Apart([Workspace.RectOf(c), .. _space.Notes.Where(n => n.Owner == c).Select(n => Workspace.RectOf(n))], Workspace.NoteGap);
    }

    private static Point At(Item i) => new(i.X, i.Y);

    [Fact]
    public void Notes_line_up_next_to_their_window_and_push_neighbours_away()
    {
        var card = Card(0, 0); var neighbour = Card(1400 + Workspace.Gap, 0);
        var (one, two) = (Note("one", card), Note("two", card));
        var r = Workspace.RectOf(card);
        Assert.Equal(new Point(r.Right + Workspace.NoteGap, r.Top + Workspace.Header), At(one));
        Assert.Equal(new Point(one.X, one.Y + one.Size.Height + Workspace.NoteGap), At(two));
        Assert.Equal(new Point(0, 0), At(card));
        Assert.NotEqual(1400 + Workspace.Gap, neighbour.X);
        AssertNothingOverlaps();
    }

    [Fact]
    public void A_longer_text_makes_the_note_higher_and_moves_the_ones_below()
    {
        var card = Card(0, 0);
        var (one, two) = (Note("one", card), Note("two", card));
        var before = two.Y;
        _space.SetText(one, string.Join("\n", Enumerable.Repeat("a line", 8)), false);
        Assert.True(one.Size.Height > 8 * WindowManager.Note.TextSize);
        Assert.True(two.Y > before);
        one.Width = 5;
        Assert.Equal(WindowManager.Note.MinWidth, one.Width);
        AssertNothingOverlaps();
    }

    [Fact]
    public void A_note_comes_along_with_its_window()
    {
        var a = Card(0, 0); var b = Card(9000, 0); var c = Card(11000, 0);
        var note = Note("text", a);
        var offset = At(note) - At(a);
        Drop([a], new Vector(500, 3000));
        Assert.Equal(offset, At(note) - At(a));

        // Into a group and out of it again.
        var group = _space.CreateGroup([b, c], 3)!;
        Drop([a], At(b) + new Vector(100, 100) - At(a));
        Assert.Same(group, a.Group);
        Assert.Same(group, note.Group);
        Assert.Equal(offset, At(note) - At(a));
        Assert.True(_space.RectOf(group).Contains(Workspace.RectOf(note)));
        AssertNothingOverlaps();
        _space.Ungroup(group);
        Assert.Null(note.Group);

        _space.Tidy(1.8);
        Assert.Equal(offset, At(note) - At(a));
        AssertNothingOverlaps();
    }

    [Fact]
    public void A_note_stays_next_to_a_window_that_changes_its_size()
    {
        var card = Card(0, 0);
        var note = Note("text", card);
        card.Size = new Size(2400, 900);
        _space.Resized(card);
        Assert.Equal(Workspace.RectOf(card).Right + Workspace.NoteGap, note.X);
        _space.ToggleFold([card]);
        Assert.Equal(Workspace.RectOf(card).Right + Workspace.NoteGap, note.X);
        AssertNothingOverlaps();
    }

    [Theory]
    [InlineData(1480, 300, Side.Right)]
    [InlineData(-600, 300, Side.Left)]
    [InlineData(300, 1090, Side.Below)]
    [InlineData(300, -190, Side.Above)]
    [InlineData(1000, 400, Side.Right)]     // dropped on the picture, closest to the right edge
    public void A_note_dropped_at_a_window_sticks_to_that_side(double x, double y, Side side)
    {
        var card = Card(0, 0);
        var note = Note("text", at: new Point(0, 6000));
        Assert.Null(note.Owner);
        Drop([note], new Point(x, y) - At(note));
        Assert.Same(card, note.Owner);
        Assert.Equal(side, note.Side);
        AssertNothingOverlaps();
    }

    [Fact]
    public void A_note_can_be_pulled_off_its_window()
    {
        var a = Card(0, 0); var b = Card(3000, 0);
        var note = Note("text", a);
        Drop([note], new Vector(0, 5000));
        Assert.Null(note.Owner);
        Assert.Null(note.Group);

        // With Alt held it does not stick, however close it is.
        Drop([note], new Point(1500, 200) - At(note), false);
        Assert.Null(note.Owner);
        AssertNothingOverlaps();

        // In a group it stays in the group.
        var inside = Note("inside", b);
        var group = _space.CreateGroup([a, b], 9)!;
        Assert.Same(group, inside.Group);
        Drop([inside], new Vector(0, 300), false);
        Assert.Null(inside.Owner);
        Assert.Same(group, inside.Group);
        AssertNothingOverlaps();
    }

    [Fact]
    public void Taking_a_window_away_never_loses_its_note()
    {
        var card = Card(0, 0);
        var group = _space.CreateGroup([card], 1.6)!;
        var note = Note("important", card);
        _space.Remove([card]);
        Assert.Contains(note, _space.Notes);
        Assert.Null(note.Owner);
        Assert.Same(group, note.Group);
        Assert.Contains(group, _space.Groups);
        // The group goes with the last thing in it.
        _space.Remove([note]);
        Assert.Empty(_space.Groups);
    }

    [Fact]
    public void Undo_brings_notes_back_and_an_empty_new_one_leaves_no_trace()
    {
        var card = Card(0, 0); var neighbour = Card(1400 + Workspace.Gap, 0);
        var place = At(neighbour);
        var draft = _space.AddNote(card, null, default);
        Assert.NotEqual(place, At(neighbour));
        _space.SetText(draft, "  \n ", true);
        Assert.Empty(_space.Notes);

        var note = Note("first", card);
        _space.SetText(note, "second", false);
        _space.SetMark([note], 5);
        _space.Remove([note]);
        Assert.Empty(_space.Notes);
        _space.Undo();
        note = Assert.Single(_space.Notes);
        Assert.Equal(("second", 5), (note.Text, note.Mark));
        Assert.Same(card, note.Owner);
        _space.Undo();
        _space.Undo();
        Assert.Equal(("first", WindowManager.Note.DefaultMark), (note.Text, note.Mark));
        // The first text is part of adding the note.
        _space.Undo();
        Assert.Empty(_space.Notes);
    }

    [Fact]
    public void Files_from_older_versions_can_still_be_read()
    {
        var file = JsonSerializer.Deserialize<LayoutFile>("""{"Cards":[{"Handle":5,"Title":"a","X":1,"Group":"g"}],"Groups":[{"Id":"g","Name":"Old","Color":2,"Folded":false}],"Camera":[0,0,1]}""")!;
        Assert.Empty(file.Notes);
        Assert.Null(file.Cards[0].Id);
        Assert.Null(file.Groups[0].Key);
    }

    [Fact]
    public void Every_group_gets_the_lowest_free_key()
    {
        var groups = Enumerable.Range(0, 11).Select(i => _space.CreateGroup([Card(i * 4000, 0)], 1)!).ToList();
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 0], groups.Select(g => g.Key!.Value));
        Assert.Same(groups[2], _space.GroupWithKey(3));

        // Choosing a key that is taken swaps the two.
        _space.SetKey(groups[0], 3);
        Assert.Same(groups[0], _space.GroupWithKey(3));
        Assert.Same(groups[2], _space.GroupWithKey(1));
        _space.SetKey(groups[10], 3);
        Assert.Equal(0, groups[0].Key);
        _space.SetKey(groups[1], 0);
        Assert.Null(_space.GroupWithKey(2));

        _space.Remove(_space.Members(groups[4]).ToList());
        Assert.Equal(2, _space.CreateGroup([Card(90000, 0)], 1)!.Key);
        Assert.Equal(5, _space.CreateGroup([Card(95000, 0)], 1)!.Key);
    }

    /// <summary>Starts with groups whose windows are all closed, one for each key.</summary>
    private Group[] Remembered(params int?[] keys)
    {
        var groups = keys.Select(k => new Group { Name = "Closed", Key = k }).ToArray();
        _space.Load(new LayoutFile { Groups = [.. groups], Cards = [.. groups.Select(g => new LayoutFile.CardEntry { Path = "closed.exe", Group = g.Id, Seen = DateTime.UtcNow })] });
        Assert.Equal(groups, _space.Groups);
        return groups;
    }

    [Fact]
    public void A_group_whose_windows_are_closed_does_not_keep_its_number_from_a_new_one()
    {
        var closed = Remembered(2)[0];
        var one = _space.CreateGroup([Card(0, 0)], 1)!;
        var three = _space.CreateGroup([Card(4000, 0)], 1)!;
        _space.SetKey(three, 3);
        closed.Key = 2;

        var fresh = _space.CreateGroup([Card(8000, 0)], 1)!;
        Assert.Equal(2, fresh.Key);
        Assert.Same(fresh, _space.GroupWithKey(2));
        Assert.Null(closed.Key);

        // Its window is back. The others keep their numbers.
        Card(12000, 0).Group = closed;
        _space.Tidy(1.6);
        _space.Ungroup(three);
        Assert.Equal((1, 2, 3), (one.Key, fresh.Key, closed.Key));
    }

    [Fact]
    public void A_number_that_nobody_sees_in_use_can_be_chosen_without_swapping()
    {
        var closed = Remembered(2)[0];
        var group = _space.CreateGroup([Card(0, 0)], 1)!;
        _space.SetKey(group, 2);
        Assert.Equal(2, group.Key);
        Assert.Null(closed.Key);
        _space.Undo();
        Assert.Equal(2, _space.Groups.Single(g => g.Id == closed.Id).Key);
    }

    [Fact]
    public void A_group_that_comes_back_leaves_the_numbers_of_the_closed_ones_alone()
    {
        // After a restart: every group is only remembered until its window opens.
        var groups = Remembered(1, null, 2);
        Card(0, 0).Group = groups[1];
        _space.Remove([Card(4000, 0)]);
        Assert.Equal([1, 3, 2], groups.Select(g => g.Key!.Value));
    }

    [Fact]
    public void Ungrouping_forgets_a_group_even_when_closed_windows_belonged_to_it()
    {
        var group = Remembered(1)[0];
        Card(0, 0).Group = group;
        _space.Ungroup(group);
        Assert.Empty(_space.Groups);
        _space.Undo();
        Assert.Equal(1, Assert.Single(_space.Groups).Key);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void A_long_session_with_notes_never_overlaps(int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < 14; i++) { var c = Card(random.Next(8000), random.Next(8000), 320 + random.Next(3000), 300 + random.Next(1100)); Drop([c], default); }
        for (var i = 0; i < 160; i++)
        {
            var some = _space.Items.OrderBy(_ => random.Next()).Take(1 + random.Next(4)).ToList();
            var group = _space.Groups.Count > 0 ? _space.Groups[random.Next(_space.Groups.Count)] : null;
            var note = _space.Notes.Count > 0 ? _space.Notes[random.Next(_space.Notes.Count)] : null;
            switch (random.Next(13))
            {
                case 0: _space.CreateGroup(some, 1.6); break;
                case 1: _space.ToggleFold(some); break;
                case 2 when group is not null: _space.ToggleFold(group); break;
                case 3 when group is not null: _space.Ungroup(group); break;
                case 4: _space.Tidy(1.8); break;
                case 5 when group is not null: _space.MoveInto(some, group); break;
                case 6: Note("a note", _space.Cards[random.Next(_space.Cards.Count)]); break;
                case 7: Note("a note", null, group is { Folded: false } ? group : null, new Point(random.Next(8000), random.Next(8000))); break;
                case 8 when note is not null: _space.SetText(note, string.Join("\n", Enumerable.Repeat("line", 1 + random.Next(20))), false); break;
                case 9 when note is not null: note.Width = random.Next(2000); _space.Resized(note); break;
                case 10 when note is not null:
                    var target = _space.Cards[random.Next(_space.Cards.Count)];
                    Drop([note], At(target) + new Vector(random.Next(-700, 2000), random.Next(-400, 1500)) - At(note));
                    break;
                case 11 when _space.Notes.Count > 12: _space.Remove([note!]); break;
                default: Drop([.. some], new Vector(random.Next(-4000, 4000), random.Next(-4000, 4000))); break;
            }
            AssertNothingOverlaps();
            Assert.All(_space.Notes, n => Assert.True(n.Owner is null || n.Group == n.Owner.Group));
        }
        Assert.NotEmpty(_space.Notes);
    }
}
