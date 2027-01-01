using System.Windows;
using Xunit;

namespace WindowManager.Tests;

public class CanvasTests
{
    /// <summary>WPF controls need a single-threaded apartment, which xunit does not provide.</summary>
    internal static void OnUiThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void A_box_selects_the_cards_it_touches_and_skips_folded_groups() => OnUiThread(() =>
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        Card Card(double x) { var c = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = x, Size = new Size(1000, 600) }; space.Cards.Add(c); return c; }
        var (a, b, hidden) = (Card(0), Card(2000), Card(4000));
        hidden.Group = new Group { Folded = true };
        space.Groups.Add(hidden.Group);

        var canvas = new CanvasView();
        canvas.Attach(space, settings);
        canvas.Arrange(new Rect(0, 0, 1600, 800));
        canvas.SetCamera([0, 0, 0.25]);

        canvas.SelectInside(new Rect(100, 50, 20, 20));
        Assert.Equal([a], canvas.Selected);
        canvas.SelectInside(new Rect(100, 50, 1400, 100));
        Assert.Equal(new HashSet<Item> { a, b }, canvas.Selected.ToHashSet());
        canvas.SelectInside(new Rect(300, 50, 50, 50));
        Assert.Empty(canvas.Selected);
    });

    /// <summary>Uses a real window, because the size comes from Windows. It lies outside the screen and never takes the focus.</summary>
    [Fact]
    public void Dragging_an_edge_resizes_the_real_window() => OnUiThread(() =>
    {
        var window = new Window { Title = "resize test", Left = -20000, Top = -20000, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        try
        {
            var space = new Workspace(new Settings());
            var card = new Card(new AppWindow(handle, (uint)Environment.ProcessId, "", "Test", "Test")) { X = 1000, Y = 1000 };
            card.Measure();
            var neighbour = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = 1000 + card.Size.Width + Workspace.Gap, Y = 1000, Size = new Size(900, 600) };
            space.Cards.Add(card);
            space.Cards.Add(neighbour);
            var before = card.Size;

            space.Checkpoint(card);
            var sizing = new Sizing(card, Edges.Right | Edges.Bottom, 0);
            sizing.Drag(new Vector(200, 100), true);
            Wait(() => { sizing.Settle(); return card.Size != before; });
            sizing.Finish();
            space.Resized(card);
            Assert.Equal(new Size(before.Width + 200, before.Height + 100), card.Size);
            Assert.Equal(new Point(1000, 1000), new Point(card.X, card.Y));
            Assert.False(Layout.Overlaps(Workspace.RectOf(card), Workspace.RectOf(neighbour), Workspace.Gap));

            var right = Workspace.RectOf(card).Right;
            var left = new Sizing(card, Edges.Left, 0);
            left.Drag(new Vector(150, 0), true);
            Wait(() => { left.Settle(); return card.Size.Width < before.Width + 200; });
            Assert.Equal(before.Width + 50, card.Size.Width);
            Assert.Equal(right, Workspace.RectOf(card).Right);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Going_to_a_window_shows_all_of_it_and_empty_space_returns_to_the_view_from_before() => OnUiThread(() =>
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        Card Card(double x, double width, double height) { var c = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = x, Size = new Size(width, height) }; space.Cards.Add(c); return c; }
        var (small, wide) = (Card(0, 1000, 500), Card(1100, 3840, 2000));
        var canvas = new CanvasView();
        canvas.Attach(space, settings);
        canvas.Arrange(new Rect(0, 0, 1600, 800));

        // Only the left edge of the wide window is in view, and it does not fit at this zoom.
        canvas.SetCamera([-100, -100, 1]);
        var before = canvas.View;
        canvas.GoTo(small, true);
        Assert.Equal(before, canvas.View);
        canvas.GoTo(wide, true);
        Assert.True(canvas.View.Contains(Workspace.RectOf(wide)));
        // Going on to another window still returns to where the user was.
        canvas.GoTo(small, true);
        Assert.True(canvas.View.Contains(Workspace.RectOf(small)));
        canvas.GoBack();
        Assert.Equal(before, canvas.View);

        // Someone who zoomed into a window until it fills the view stays there.
        canvas.SetCamera([2000, 500, 1]);
        var inside = canvas.View;
        canvas.GoTo(wide, true);
        Assert.Equal(inside, canvas.View);
        // Not when writing starts with a key.
        canvas.GoTo(wide, false);
        Assert.True(canvas.View.Contains(Workspace.RectOf(wide)));

        // Too small to read: zooms in, unless the user turned that off.
        canvas.SetCamera([-3000, -3000, 0.05]);
        canvas.GoTo(small, true);
        Assert.True(canvas.View.Width < 6000);
        settings.ZoomToWrite = false;
        canvas.SetCamera([-3000, -3000, 0.05]);
        var far = canvas.View;
        canvas.GoTo(small, true);
        Assert.Equal(far, canvas.View);
    });

    [Fact]
    public void A_key_leads_to_its_group_and_back() => OnUiThread(() =>
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        Card Card(double x) { var c = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = x, Size = new Size(1000, 600) }; space.Cards.Add(c); return c; }
        var (a, b, c) = (Card(0), Card(2000), Card(9000));
        var (one, two) = (space.CreateGroup([b, a], 3)!, space.CreateGroup([c], 3)!);
        var canvas = new CanvasView();
        canvas.Attach(space, settings);
        canvas.Arrange(new Rect(0, 0, 1600, 800));
        canvas.SetCamera([-3000, -3000, 0.05]);
        var before = canvas.View;

        canvas.JumpTo(1);
        var there = canvas.View;
        Assert.True(there.Contains(space.RectOf(one)));
        Assert.Equal([a], canvas.Selected);
        // A window in it, then empty space, and the user is back at the group.
        canvas.SetCamera([there.X, there.Y, 1600 / there.Width]);
        canvas.JumpTo(1);
        canvas.JumpTo(1);
        Assert.Equal(there.X, canvas.View.X, 6);

        // From one group to the next, and from there back to the start.
        canvas.SetCamera([-3000, -3000, 0.05]);
        canvas.JumpTo(1);
        canvas.JumpTo(2);
        Assert.True(canvas.View.Contains(space.RectOf(two)));
        canvas.JumpTo(2);
        Assert.Equal(before, canvas.View);

        // A folded group opens, and a key without a group does nothing.
        space.ToggleFold(two);
        canvas.JumpTo(2);
        Assert.False(two.Folded);
        var now = canvas.View;
        canvas.JumpTo(7);
        Assert.Equal(now, canvas.View);
    });

    [Fact]
    public void The_number_menu_offers_free_numbers_and_swaps_only_with_groups_on_the_canvas() => OnUiThread(() =>
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        var closed = new Group { Name = "Closed", Key = 2 };
        space.Load(new LayoutFile { Groups = [closed], Cards = [new() { Path = "closed.exe", Group = closed.Id, Seen = DateTime.UtcNow }] });
        Group Group(double x) { var c = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = x, Size = new Size(1000, 600) }; space.Cards.Add(c); return space.CreateGroup([c], 1)!; }
        var (one, other) = (Group(0), Group(4000));
        space.SetKey(other, 3);
        closed.Key = 2;
        var canvas = new CanvasView();
        canvas.Attach(space, settings);

        System.Windows.Controls.MenuItem[] Menu() => [.. canvas.NumberMenu(one).Items.Cast<System.Windows.Controls.MenuItem>()];
        Assert.Equal(["1  (this group)", "2", $"3  (swap with {other.Name})", "4", "5", "6", "7", "8", "9", "No number"], Menu().Select(m => m.Header));
        Menu()[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        Assert.Equal((2, 3), (one.Key, other.Key));
        Menu()[2].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
        Assert.Equal((3, 2), (one.Key, other.Key));
    });

    [Fact]
    public void A_notification_lights_up_the_windows_of_that_app()
    {
        var space = new Workspace(new Settings());
        Card Card(nint handle, string? id, string name) { var c = new Card(new AppWindow(handle, 1, "", name, "Test") { AppId = id, Title = name }); space.Cards.Add(c); return c; }
        var (claude, discord, notes) = (Card(-1, "Claude_abc!Claude", "Claude"), Card(-2, null, "Discord"), Card(-3, null, ""));
        space.Notified("claude_abc!claude", "Something else");
        Assert.Equal([claude], space.Cards.Where(c => c.Alert));
        space.Notified("com.squirrel.Discord.Discord", "Discord");
        Assert.Equal([claude, discord], space.Cards.Where(c => c.Alert));
        space.Notified("Unknown", "");
        Assert.False(notes.Alert);
    }

    /// <summary>Asks the real Windows. Which notifications there are does not matter, only that old ones do not count as new.</summary>
    [Fact]
    public void Notifications_from_before_are_not_news()
    {
        Assert.True(Enum.IsDefined(NotificationWatch.Access));
        Assert.Empty(new NotificationWatch().News());
    }

    [Fact]
    public void A_window_that_only_came_back_for_writing_is_minimised_again() => OnUiThread(() =>
    {
        var window = new Window { Title = "minimise test", Left = -20000, Top = -20000, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        try
        {
            var space = new Workspace(new Settings());
            var card = new Card(new AppWindow(handle, (uint)Environment.ProcessId, "", "Test", "Test"));
            space.Cards.Add(card);
            _ = space.MinimiseAgain();
            Wait(() => false, 10);
            Assert.False(Native.IsIconic(handle));

            card.WasMinimised = true;
            space.KeepOpen(handle);
            Assert.False(card.WasMinimised);

            card.WasMinimised = true;
            _ = space.MinimiseAgain();
            Wait(() => Native.IsIconic(handle));
            Assert.True(Native.IsIconic(handle));
            Assert.False(card.WasMinimised);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Switching_goes_along_the_canvas_and_stays_in_the_group()
    {
        var space = new Workspace(new Settings());
        Card Card(string title, double x, double y, Group? group = null)
        {
            var c = new Card(new AppWindow(-1, 1, "", "Test", "Test") { Title = title }) { X = x, Y = y, Size = new Size(1000, 600), Group = group };
            space.Cards.Add(c);
            return c;
        }
        var chats = new Group();
        space.Groups.Add(chats);
        var d = Card("d", 0, 2000);
        var (b, a, c) = (Card("b", 1200, 0), Card("a", 0, 0), Card("c", 2400, 0));
        var (two, one) = (Card("two", 6200, 0, chats), Card("one", 5000, 0, chats));
        var folded = Card("folded", 3600, 0);
        folded.Folded = true;

        Assert.Equal([b, c, d], space.InTurn(a, 1, true));
        Assert.Equal([d, c, b], space.InTurn(a, -1, true));
        Assert.Equal([a, b, c, d], space.InTurn(a, 1, false));
        Assert.Equal([one], space.InTurn(two, 1, true));
        Assert.Equal([a, b, c, one, two, d], space.InTurn(null, 1, false));

        // Whoever wants attention comes first, wherever it is.
        two.Alert = true;
        Assert.Equal([two, b, c, d], space.InTurn(a, 1, true));
        Assert.Equal([d, c, b], space.InTurn(a, -1, true));
        space.Seen(two);
        Assert.Equal([b, c, d], space.InTurn(a, 1, true));

        // That includes folded cards and members of a folded group.
        (chats.Folded, one.Alert, folded.Alert) = (true, true, true);
        Assert.Equal([folded, one, b, c, d], space.InTurn(a, 1, true));
    }

    [Fact]
    public void Alerts_can_be_turned_off()
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        var card = new Card(new AppWindow(-1, 1, "", "Test", "Test") { Title = "Chat" });
        space.Cards.Add(card);
        settings.Alerts = false;
        space.Alert(-1);
        Assert.False(card.Alert);
        settings.Alerts = true;
        space.Alert(-1);
        Assert.True(card.Alert);
        space.Seen(-1);
        Assert.False(card.Alert);
    }

    [Theory]
    [InlineData("(3) WhatsApp", 3)]
    [InlineData("Inbox (12) - me - Gmail", 12)]
    [InlineData("● (99+) Discord", 99)]
    [InlineData("WhatsApp", 0)]
    [InlineData("Report (1).docx - Word", 0)]
    [InlineData("Main(2) - Code", 0)]
    [InlineData("() (abc) (20260101)", 0)]
    public void Unread_messages_are_read_from_the_title(string title, int expected) => Assert.Equal(expected, AppWindow.Unread(title));

    private static void Wait(Func<bool> done, int times = 100)
    {
        for (var i = 0; i < times && !done(); i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Close_to_100_percent_the_canvas_goes_exactly_there_because_only_then_pictures_are_sharp() => OnUiThread(() =>
    {
        var settings = new Settings();
        var space = new Workspace(settings);
        Card Card(double x, double width, double height) { var c = new Card(new AppWindow(-1, 1, "", "Test", "Test")) { X = x, Size = new Size(width, height) }; space.Cards.Add(c); return c; }
        var (fits, large) = (Card(0, 1590, 700), Card(5000, 3000, 1500));
        var canvas = new CanvasView();
        canvas.Attach(space, settings);
        canvas.Arrange(new Rect(0, 0, 1600, 800));

        // A saved view keeps its middle.
        canvas.SetCamera([100, 200, 0.986]);
        Assert.Equal(1, canvas.Zoom);
        Assert.Equal(100 + 800 / 0.986, canvas.View.X + canvas.View.Width / 2, 3);
        Assert.Equal(200 + 400 / 0.986, canvas.View.Y + canvas.View.Height / 2, 3);
        canvas.SetCamera([100, 200, 0.9]);
        Assert.Equal(0.9, canvas.Zoom);

        // A window that just fits is shown at 100 %, a larger one completely.
        canvas.SetCamera([-3000, -3000, 0.1]);
        canvas.GoTo(fits, false);
        Assert.Equal(new Size(1600, 800), canvas.View.Size);
        canvas.GoTo(large, false);
        Assert.True(canvas.View.Contains(Workspace.RectOf(large)));
    });
}
