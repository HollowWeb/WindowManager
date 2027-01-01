using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows;

namespace WindowManager;

/// <summary>Something that lies on the canvas. Positions and sizes are in canvas units: one unit is one real pixel at 100 % zoom.</summary>
public abstract class Item(Size size) : INotifyPropertyChanged
{
    private int _mark;

    public string Id { get; internal set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public Size Size { get; set; } = size;
    public virtual Group? Group { get; set; }

    /// <summary>Colour mark: 0 is none, otherwise an index into <see cref="Palette.Marks"/> plus one.</summary>
    public int Mark { get => _mark; set { _mark = value; Raise(nameof(Mark)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A window placed on the canvas. Its size is that of the window picture, without the title above it.</summary>
public sealed class Card(AppWindow window) : Item(new Size(1280, 800))
{
    private string? _name;
    private bool _minimised, _alert;

    public AppWindow Window { get; } = window;
    public Thumbnail? Thumbnail { get; set; }

    /// <summary>Invisible resize border to the left of and above the visible window.</summary>
    public Vector Border { get; private set; }
    public bool Folded { get; set; }

    /// <summary>The user's own name for this window, or null to show its title.</summary>
    public string? Name { get => _name; set { _name = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); Raise(nameof(Name)); Raise(nameof(Label)); } }
    public bool Minimised { get => _minimised; set { if (_minimised != value) { _minimised = value; Raise(nameof(Minimised)); } } }
    public string Label => _name ?? Window.Title;

    /// <summary>True while the window wants attention, for example because of a new message.</summary>
    public bool Alert { get => _alert; internal set { if (_alert != value) { _alert = value; Raise(nameof(Alert)); } } }
    internal int Unread { get; set; } = AppWindow.Unread(window.Title);

    /// <summary>Where the window was before the manager first moved it, and where the manager last put it. In the window's own units.</summary>
    internal Native.RECT? Original { get; set; }

    /// <summary>True when the window only came back from the taskbar so the user could write in it from the canvas.</summary>
    internal bool WasMinimised { get; set; }
    internal Native.RECT? Placed { get; set; }

    /// <summary>Reads the window's current size. Returns true when it changed.</summary>
    internal bool Measure()
    {
        var h = Window.Handle;
        if (Native.IsIconic(h))
        {
            // A minimised window has no real size, but its picture still does.
            if (_measured || Thumbnail?.SourceSize is not { IsEmpty: false } last) return false;
            Size = last;
            return true;
        }
        var frame = Native.Frame(h);
        if (frame.Width <= 0 || frame.Height <= 0 || !Native.GetWindowRect(h, out var outer)) return false;
        _measured = true;
        var (size, border) = (new Size(frame.Width, frame.Height), new Vector(frame.Left - outer.Left, frame.Top - outer.Top));
        if (size == Size && border == Border) return false;
        (Size, Border) = (size, border);
        return true;
    }

    private bool _measured;
}

public sealed class Group
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public int Color { get; set; } = 1;
    public bool Folded { get; set; }

    /// <summary>The number key that leads to this group: 1 to 9, 0 for none, or null when it still has to get one.</summary>
    public int? Key { get; set; }

    internal Group Copy() => new() { Id = Id, Name = Name, Color = Color, Folded = Folded, Key = Key };
}

public sealed class LayoutFile
{
    public sealed class CardEntry
    {
        public string? Id { get; set; }
        public long Handle { get; set; }
        public uint Pid { get; set; }
        public string Path { get; set; } = "";
        public string Title { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Folded { get; set; }
        public int Mark { get; set; }
        public string? Name { get; set; }
        public string? Group { get; set; }
        public DateTime Seen { get; set; }
    }

    public sealed class NoteEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Text { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; } = Note.DefaultWidth;
        public int Mark { get; set; }
        public string? Group { get; set; }

        /// <summary>The card of the window this note sticks to.</summary>
        public string? Owner { get; set; }
        public Side Side { get; set; }
    }

    public List<CardEntry> Cards { get; set; } = [];
    public List<NoteEntry> Notes { get; set; } = [];
    public List<Group> Groups { get; set; } = [];

    /// <summary>For undo: the window whose size was about to change.</summary>
    [JsonIgnore] public nint Resized { get; set; }
    public double[]? Camera { get; set; }
}

/// <summary>Things on the move: the one under the mouse and where it was, all of them, and the frames of the groups they are being moved in or out of.</summary>
public sealed record ItemDrag(Item Pressed, Rect Start, IReadOnlyCollection<Item> Items, IReadOnlyDictionary<Group, Rect> Homes);

/// <summary>Everything on the canvas and the operations on it.</summary>
public sealed class Workspace(Settings settings)
{
    public const double Header = 130, MinCardWidth = 720, FoldedWidth = 1040, Gap = 48, GroupHeader = 150, GroupMinWidth = 1100, NoteGap = 24;
    public const int GroupKeys = 9;

    private readonly WindowCatalog _catalog = new();
    private readonly Stack<LayoutFile> _undo = new();
    private List<LayoutFile.CardEntry> _waiting = [];
    private bool _frozen;

    public ObservableCollection<Card> Cards { get; } = [];
    public List<Note> Notes { get; } = [];
    public IEnumerable<Item> Items => Cards.Concat<Item>(Notes);
    public ObservableCollection<AppWindow> Others { get; } = [];
    public List<Group> Groups { get; } = [];
    public nint Host { get; set; }

    /// <summary>Raised after anything on the canvas changed.</summary>
    public event Action? Changed;
    public event Action<string>? Message;

    /// <summary>Raised when a card lights up or goes dark again.</summary>
    public event Action? AlertsChanged;

    // ---- Geometry ----

    public static Rect RectOf(Item i)
    {
        if (i is not Card c) return new Rect(new Point(i.X, i.Y), i.Size);
        var width = Math.Max(c.Size.Width, MinCardWidth);
        return c.Folded ? new Rect(c.X, c.Y, Math.Min(width, FoldedWidth), Header) : new Rect(c.X, c.Y, width, Header + c.Size.Height);
    }

    /// <summary>Where the window picture sits on its card. Narrow windows are centred.</summary>
    public static Rect PreviewOf(Card c)
    {
        var card = RectOf(c);
        return new Rect(card.X + (Math.Max(c.Size.Width, MinCardWidth) - c.Size.Width) / 2, card.Y + Header, c.Size.Width, c.Size.Height);
    }

    public IEnumerable<Item> Members(Group g) => Items.Where(i => i.Group == g);
    private IEnumerable<Note> NotesOf(Item i) => Notes.Where(n => n.Owner is { } owner && owner == i);

    /// <summary>What moves on its own: everything but the notes that stick to a window. They come along with it.</summary>
    private static bool IsFree(Item i) => i is not Note { Owner: not null };
    private static Item FreeOne(Item i) => i is Note { Owner: { } owner } ? owner : i;

    /// <summary>The space a thing takes up together with the notes that stick to it.</summary>
    public Rect BlockOf(Item i)
    {
        var r = RectOf(i);
        foreach (var n in NotesOf(i)) r.Union(RectOf(n));
        return r;
    }

    private Dictionary<object, Rect> Blocks(IEnumerable<Item> items) => items.Where(IsFree).ToDictionary(i => (object)i, BlockOf);

    /// <summary>Lines the notes of a window up along its sides, in the order they already have.</summary>
    public void Dock(Card card)
    {
        var r = RectOf(card);
        foreach (var side in NotesOf(card).GroupBy(n => n.Side).OrderBy(s => s.Key))
        {
            var upright = side.Key is Side.Right or Side.Left;
            // Next to the picture, not to the title: the title shrinks when the user zooms in.
            var next = !upright ? r.Left : card.Folded ? r.Top : r.Top + Header;
            foreach (var n in side.OrderBy(n => upright ? n.Y + n.Size.Height / 2 : n.X + n.Size.Width / 2).ToList())
            {
                (n.X, n.Y) = side.Key switch
                {
                    Side.Right => (r.Right + NoteGap, next),
                    Side.Left => (r.Left - NoteGap - n.Size.Width, next),
                    Side.Below => (next, r.Bottom + NoteGap),
                    _ => (next, r.Top - NoteGap - n.Size.Height),
                };
                next += NoteGap + (upright ? n.Size.Height : n.Size.Width);
                // A long column on the right reaches down to where a long row below comes from the left.
                if (side.Key == Side.Below)
                    foreach (var other in NotesOf(card).Where(o => o.Side == Side.Right).OrderBy(o => o.Y))
                        if (Layout.Overlaps(RectOf(n), RectOf(other), NoteGap)) n.Y = RectOf(other).Bottom + NoteGap;
            }
        }
    }

    /// <summary>Frame around a group's windows and notes, or an empty rectangle when nothing is left.</summary>
    public Rect RectOf(Group g, IEnumerable<Item>? except = null)
    {
        var r = Rect.Empty;
        foreach (var i in Members(g)) if (except is null || !except.Contains(i)) r.Union(RectOf(i));
        if (r.IsEmpty) return r;
        r = new Rect(r.X - Gap, r.Y - GroupHeader, Math.Max(r.Width + 2 * Gap, GroupMinWidth), r.Height + GroupHeader + Gap);
        return g.Folded ? new Rect(r.X, r.Y, GroupMinWidth, GroupHeader) : r;
    }

    public Rect Bounds()
    {
        var r = Rect.Empty;
        foreach (var rect in TopLevel().Values) r.Union(rect);
        return r;
    }

    private Dictionary<object, Rect> TopLevel()
    {
        var items = Blocks(Items.Where(i => i.Group is null));
        foreach (var g in Groups) if (RectOf(g) is { IsEmpty: false } r) items[g] = r;
        return items;
    }

    private void Shift(object item, Vector by)
    {
        foreach (var i in item is Group g ? Members(g).ToList() : [(Item)item, .. NotesOf((Item)item)]) { i.X += by.X; i.Y += by.Y; }
    }

    /// <summary>Slides an item to the closest spot where it covers nothing.</summary>
    private void Place(object item, Dictionary<object, Rect> all, double sideways = 1)
    {
        var rect = all[item];
        var free = Layout.NearestFree(rect, all.Where(p => p.Key != item).Select(p => p.Value).ToList(), Gap, sideways);
        Shift(item, free - rect.TopLeft);
        all[item] = new Rect(free, rect.Size);
    }

    /// <summary>Keeps <paramref name="anchor"/> where it is and moves anything it now covers out of the way.</summary>
    private void MakeRoom(object anchor)
    {
        foreach (var c in Cards) Dock(c);
        if (anchor is Item item)
        {
            anchor = item = FreeOne(item);
            if (item.Group is { } group)
            {
                PushAway(item, Blocks(Members(group)));
                anchor = group;
            }
        }
        PushAway(anchor, TopLevel());
    }

    private void PushAway(object anchor, Dictionary<object, Rect> all)
    {
        if (!all.TryGetValue(anchor, out var fixedRect)) return;
        var covered = all.Where(p => p.Key != anchor && Layout.Overlaps(p.Value, fixedRect, Gap)).Select(p => p.Key).ToList();
        foreach (var item in covered) Place(item, all);
    }

    // ---- Adding and removing ----

    public bool IsManaged(nint hwnd) => Cards.Any(c => c.Window.Handle == hwnd);
    public AppWindow? Find(nint hwnd) => _catalog.Find(hwnd);

    /// <summary>Puts windows on the canvas around <paramref name="center"/>, up to the limit. Returns the new cards.</summary>
    public List<Card> Add(IEnumerable<AppWindow> windows, Point center, double aspect)
    {
        var wanted = windows.Where(w => Native.IsWindow(w.Handle) && !IsManaged(w.Handle)).ToList();
        var room = Math.Max(0, settings.MaxWindows - Cards.Count);
        if (wanted.Count == 0) return [];
        if (room == 0)
        {
            Message?.Invoke($"The canvas is full ({settings.MaxWindows} windows). Remove one, or raise the limit in Settings.");
            return [];
        }

        Checkpoint();
        var first = Cards.Count == 0;
        var added = wanted.Take(room).Select(w => Attach(w)).ToList();
        if (first) Arrange(added.OrderBy(c => c.Window.AppName).ThenBy(c => c.Window.Title), center, aspect);
        else
            foreach (var c in added)
            {
                Centre(c, center);
                var all = TopLevel();
                foreach (var later in added.SkipWhile(a => a != c).Skip(1)) all.Remove(later);
                Place(c, all, aspect);
            }

        Message?.Invoke(wanted.Count > room
            ? $"Added {room} of {wanted.Count} windows. The limit is {settings.MaxWindows}; you can raise it in Settings."
            : added.Count == 1 ? $"Added “{Short(added[0].Label)}”." : $"Added {added.Count} windows.");
        Commit();
        return added;
    }

    private void Centre(Item item, Point center)
    {
        var r = BlockOf(item);
        Shift(item, new Vector(center.X - r.X - r.Width / 2, center.Y - r.Y - r.Height / 2));
    }

    private Card Attach(AppWindow window)
    {
        var card = new Card(window) { Thumbnail = new Thumbnail(Host, window.Handle), Minimised = Native.IsIconic(window.Handle) };
        card.Measure();
        window.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppWindow.Title)) card.Raise(nameof(Card.Label)); if (Cards.Contains(card)) Changed?.Invoke(); };
        Cards.Add(card);
        Others.Remove(window);
        return card;
    }

    private void Detach(Card card)
    {
        card.Thumbnail?.Dispose();
        // What the user wrote stays, even when the window is gone.
        foreach (var n in NotesOf(card).ToList()) { Loosen(n); n.OwnerId = card.Id; }
        Cards.Remove(card);
        PutBack(card);
        _ = MinimiseAgain(card);
    }

    /// <summary>Minimises the windows again that were minimised before the user wrote in them, so the desktop looks as before.</summary>
    public Task MinimiseAgain() => Task.WhenAll(Cards.Select(MinimiseAgain).ToList());

    private static async Task MinimiseAgain(Card card)
    {
        var h = card.Window.Handle;
        if (!card.WasMinimised) return;
        card.WasMinimised = false;
        if (Native.IsWindowVisible(h) && !Native.IsIconic(h) && !Native.IsHungAppWindow(h)) await Native.ShowQuietly(h, Native.SW_SHOWMINNOACTIVE).ConfigureAwait(false);
    }

    /// <summary>The user went to a window without the manager. So it is meant to be open now.</summary>
    public void KeepOpen(nint hwnd) { if (Cards.FirstOrDefault(c => c.Window.Handle == hwnd) is { } card) card.WasMinimised = false; }

    /// <summary>Returns a window to where it was before the manager moved it, unless the user has moved it since.</summary>
    private static void PutBack(Card card)
    {
        var h = card.Window.Handle;
        if (card is not { Original: { } original, Placed: { } placed } || !Native.IsWindow(h) || Native.IsIconic(h) || Native.IsZoomed(h) || Native.IsHungAppWindow(h)) return;
        var now = Native.OwnRect(h);
        if (now.Left != placed.Left || now.Top != placed.Top) return;
        var sizeKept = now.Width == placed.Width && now.Height == placed.Height;
        Native.SetOwnRect(h, original.Left, original.Top, original.Width, original.Height, sizeKept ? 0 : Native.SWP_NOSIZE);
        card.Original = card.Placed = null;
    }

    public void Remove(IReadOnlyCollection<Item> items)
    {
        if (items.Count == 0) return;
        Checkpoint();
        var (cards, notes) = (items.OfType<Card>().ToList(), items.OfType<Note>().ToList());
        foreach (var n in notes) Notes.Remove(n);
        foreach (var c in cards) Detach(c);
        var (it, them) = (items.Count == 1 ? "it" : "them", notes.Count == 1 ? "the note" : $"{notes.Count} notes");
        if (cards.Count == 0) Message?.Invoke($"Deleted {them}. Ctrl+Z brings {it} back.");
        else
        {
            var label = cards.Count == 1 ? $"“{Short(cards[0].Label)}”" : $"{cards.Count} windows";
            Message?.Invoke($"Took {label} off the canvas{(notes.Count > 0 ? $" and deleted {them}" : "")}. The window{(cards.Count == 1 ? " is" : "s are")} still open. Ctrl+Z brings {it} back.");
        }
        Prune();
        Commit();
    }

    // ---- Notes ----

    /// <summary>
    /// Puts an empty note next to a window, into a group, or at a free spot, whichever is given. It belongs together with
    /// the <see cref="SetText"/> that follows, so one undo removes it again.
    /// </summary>
    public Note AddNote(Card? card, Group? group, Point center)
    {
        Checkpoint();
        var note = new Note { Mark = Note.DefaultMark };
        note.Text = "";
        Notes.Add(note);
        if (card is not null)
        {
            // Below the others that are there already.
            (note.X, note.Y) = (card.X, card.Y + 1e6);
            Stick(note, card, Side.Right);
        }
        else
        {
            Centre(note, center);
            note.Group = group;
            Place(note, group is null ? TopLevel() : Blocks(Members(group)));
        }
        MakeRoom(note);
        Commit();
        return note;
    }

    /// <summary>Changes what a note says. One without text goes away. With <paramref name="fresh"/>, that is part of adding it.</summary>
    public void SetText(Note note, string text, bool fresh)
    {
        text = text.TrimEnd();
        if (!Notes.Contains(note)) return;
        if (text.Length == 0) { if (fresh) Revert(); else Remove([note]); return; }
        if (text == note.Text) return;
        if (!fresh) Checkpoint();
        note.Text = text;
        MakeRoom(note);
        Commit();
    }

    /// <summary>Finishes changing a note's width: whatever it covers now moves out of the way.</summary>
    public void Resized(Note note) { MakeRoom(note); Commit(); }

    private static void Stick(Note note, Card card, Side side) => (note.Owner, note.OwnerId, note.Side) = (card, card.Id, side);

    /// <summary>Takes a note off its window. It stays in the group it was in.</summary>
    private static void Loosen(Note note)
    {
        var group = note.Group;
        (note.Owner, note.OwnerId) = (null, null);
        note.Group = group;
    }

    /// <summary>The window a dragged note would stick to if it was let go now: the one under the mouse, or a very close one.</summary>
    public Card? StickTarget(ItemDrag drag, Point mouse)
    {
        if (!drag.Items.All(i => i is Note)) return null;
        var note = RectOf(drag.Pressed);
        double Distance(Card c) => Layout.Distance(RectOf(c), new Point(note.X + note.Width / 2, note.Y + note.Height / 2));
        return Cards.Where(c => c.Group is not { Folded: true } && (RectOf(c).Contains(mouse) || Layout.Overlaps(note, RectOf(c), 2 * Gap)))
            .OrderByDescending(c => RectOf(c).Contains(mouse)).ThenBy(Distance).FirstOrDefault();
    }

    private static Side SideOf(Rect card, Rect note)
    {
        var (x, y) = (note.X + note.Width / 2, note.Y + note.Height / 2);
        return new[] { (Side.Right, x - card.Right), (Side.Left, card.Left - x), (Side.Below, y - card.Bottom), (Side.Above, card.Top - y) }.MaxBy(s => s.Item2).Item1;
    }

    // ---- Changing cards ----

    public void ToggleFold(IReadOnlyCollection<Item> items)
    {
        var cards = items.OfType<Card>().ToList();
        if (cards.Count == 0) return;
        Checkpoint();
        var fold = cards.Any(c => !c.Folded);
        foreach (var c in cards) { c.Folded = fold; if (!fold) MakeRoom(c); }
        Commit();
    }

    public void ToggleFold(Group g)
    {
        Checkpoint();
        g.Folded = !g.Folded;
        if (!g.Folded) MakeRoom(g);
        Commit();
    }

    public void SetMark(IReadOnlyCollection<Item> items, int mark)
    {
        if (items.Count == 0) return;
        Checkpoint();
        foreach (var i in items) i.Mark = mark;
        Commit();
    }

    public void SetColor(Group g, int color) { Checkpoint(); g.Color = color; Commit(); }
    public void Rename(Card c, string? name) { Checkpoint(); c.Name = name; Commit(); }
    public void Rename(Group g, string name) { if (string.IsNullOrWhiteSpace(name)) return; Checkpoint(); g.Name = name.Trim(); Commit(); }

    /// <summary>Gives a group the number key it can be reached with, or 0 for none. A group that has this key already gets the other one's.</summary>
    public void SetKey(Group g, int key)
    {
        Checkpoint();
        if (key > 0 && GroupWithKey(key) is { } other && other != g) other.Key = g.Key ?? 0;
        TakeKey(g, key);
        Commit();
    }

    /// <summary>
    /// A group whose windows are all closed is only remembered, and the user cannot see it. So it does not keep its key from
    /// the others. It gets a free one when it comes back.
    /// </summary>
    private void TakeKey(Group g, int key)
    {
        if (key > 0) foreach (var o in Groups) if (o != g && o.Key == key) o.Key = null;
        g.Key = key;
    }

    /// <summary>The group that a number key leads to, as long as something of it is on the canvas.</summary>
    public Group? GroupWithKey(int key) => Groups.FirstOrDefault(g => g.Key == key && Members(g).Any());

    public Group? CreateGroup(IReadOnlyCollection<Item> items, double aspect)
    {
        var chosen = items.Select(FreeOne).Distinct().ToList();
        if (chosen.Count == 0) return null;
        Checkpoint();
        var number = 1;
        while (Groups.Any(g => g.Name == $"Group {number}")) number++;
        var used = Groups.Select(g => g.Color).ToHashSet();
        var order = new[] { 5, 4, 2, 6, 3, 1 };
        var group = new Group { Name = $"Group {number}", Color = order.FirstOrDefault(c => !used.Contains(c), order[number % order.Length]), Key = 0 };

        var bounds = Rect.Empty;
        foreach (var i in chosen) bounds.Union(BlockOf(i));
        Groups.Add(group);
        foreach (var i in chosen) i.Group = group;
        // Pull everything together so the frame does not stretch across unrelated windows.
        Arrange(InReadingOrder(chosen), new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), aspect);
        Prune();
        TakeKey(group, Enumerable.Range(1, GroupKeys).FirstOrDefault(k => GroupWithKey(k) is null));
        MakeRoom(group);
        Commit();
        return group;
    }

    public void Ungroup(Group g)
    {
        Checkpoint();
        foreach (var i in Members(g).Where(IsFree).ToList()) i.Group = null;
        // Also when closed windows still belong to it. Otherwise they would bring it back.
        Groups.Remove(g);
        Prune();
        Commit();
    }

    /// <summary>Call before the first movement, so the groups are remembered as the user sees them. The notes of a window come along.</summary>
    public ItemDrag StartDrag(Item pressed, IEnumerable<Item> items)
    {
        var moved = items.ToHashSet();
        foreach (var n in Notes) if (n.Owner is { } owner && moved.Contains(owner)) moved.Add(n);
        if (moved.Contains(FreeOne(pressed))) pressed = FreeOne(pressed);
        var homes = moved.Select(i => i.Group).OfType<Group>().Distinct().Where(g => !Members(g).All(moved.Contains)).ToDictionary(g => g, g => RectOf(g));
        return new ItemDrag(pressed, BlockOf(pressed), moved, homes);
    }

    private static bool FollowsOwner(ItemDrag drag, Item item) => item is Note { Owner: { } owner } && drag.Items.Contains(owner);

    /// <summary>
    /// The group something dragged belongs to when it is let go now. All of them join a group the mouse has entered. Otherwise
    /// each stays in its own group until it is clearly outside of the frame the group had when the drag began.
    /// </summary>
    public Group? Destination(ItemDrag drag, Item item, Point mouse)
    {
        if (FollowsOwner(drag, item)) item = FreeOne(item);
        var own = drag.Pressed.Group;
        var atHome = own is not null && drag.Homes.TryGetValue(own, out var start) && start.Contains(mouse);
        if (!atHome && Groups.FirstOrDefault(g => g != own && RectOf(g, drag.Items).Contains(mouse)) is { } entered) return entered;
        if (item.Group is not { } group || !drag.Homes.TryGetValue(group, out var home)) return item.Group;
        return item == drag.Pressed && atHome || Layout.ShareInside(RectOf(item), home) >= 0.25 ? group : null;
    }

    /// <summary>The frame to show for a group during a drag. It keeps its size, grows with what stays, and lets go of what leaves.</summary>
    public Rect FrameDuring(ItemDrag drag, Group g, Point mouse)
    {
        if (!drag.Homes.TryGetValue(g, out var home)) return RectOf(g);
        var leaving = drag.Items.Where(i => i.Group == g && Destination(drag, i, mouse) != g).ToList();
        var frame = RectOf(g, leaving);
        return leaving.Count < drag.Items.Count(i => i.Group == g) ? Rect.Union(frame, home) : frame;
    }

    /// <summary>
    /// Finishes a drag: things join the group they were dropped on, stay in theirs or leave it, and find a free spot. A card
    /// dropped on another one of its own group swaps places with it. A note dropped on or next to a window sticks to it,
    /// unless <paramref name="stick"/> is off.
    /// </summary>
    public void Drop(ItemDrag drag, Point mouse, bool stick = true)
    {
        var moved = drag.Items.Where(i => !FollowsOwner(drag, i)).ToDictionary(i => i, i => Destination(drag, i, mouse));
        var target = stick ? StickTarget(drag, mouse) : null;
        foreach (var n in moved.Keys.OfType<Note>().ToList())
        {
            if (target is null) { Loosen(n); continue; }
            Stick(n, target, SideOf(RectOf(target), RectOf(n)));
            moved.Remove(n);
        }
        if (target is not null) MakeRoom(target);

        var item = drag.Pressed;
        if (moved.Count == 1 && item is Card && item.Group is { } group && moved[item] == group && drag.Homes.ContainsKey(group) && MostCovered(item, group) is { } other)
        {
            var (from, to) = (BlockOf(item), BlockOf(other));
            var (mine, others) = Layout.Swap(drag.Start, to);
            Shift(item, mine - from.TopLeft);
            Shift(other, others - to.TopLeft);
            moved[other] = group;
        }
        Assign(moved, drag.Homes);
    }

    /// <summary>The card of a group that <paramref name="item"/> lies on, counting only when one of the two is at least half covered.</summary>
    private Card? MostCovered(Item item, Group g)
    {
        double Share(Item i) => Math.Max(Layout.ShareInside(RectOf(i), RectOf(item)), Layout.ShareInside(RectOf(item), RectOf(i)));
        return Members(g).OfType<Card>().Where(c => c != item && Share(c) >= 0.5).MaxBy(Share);
    }

    /// <summary>Moves things into a group, to the free spots closest to its middle.</summary>
    public void MoveInto(IReadOnlyCollection<Item> items, Group g)
    {
        var chosen = items.Select(FreeOne).Distinct().ToList();
        var frame = RectOf(g, chosen.Concat(Notes.Where(n => chosen.Contains(FreeOne(n)))));
        if (frame.IsEmpty) return;
        Checkpoint();
        foreach (var i in chosen) Centre(i, new Point(frame.X + frame.Width / 2, frame.Y + frame.Height / 2));
        Assign(chosen.ToDictionary(i => i, _ => (Group?)g));
    }

    /// <param name="moved">Only things that move on their own, see <see cref="IsFree"/>.</param>
    private void Assign(Dictionary<Item, Group?> moved, IReadOnlyDictionary<Group, Rect>? homes = null)
    {
        // A group that moved with everything in it only has to find a free spot as a whole.
        var whole = moved.Values.OfType<Group>().Distinct().Where(g => Members(g).Any(IsFree) && Members(g).Where(IsFree).All(i => moved.GetValueOrDefault(i) == g)
            && homes?.ContainsKey(g) != true && moved.All(m => m.Value != g || m.Key.Group == g)).ToHashSet();
        var rearranged = Groups.Where(g => homes?.ContainsKey(g) == true && moved.All(m => m.Key.Group == g == (m.Value == g))).ToList();
        foreach (var (i, g) in moved) i.Group = g;
        Prune();

        foreach (var g in whole) Place(g, TopLevel());
        var pending = moved.Keys.Where(i => i.Group is null || !whole.Contains(i.Group)).OrderBy(i => i.Group is null).ToList();
        var changed = pending.Select(i => i.Group).OfType<Group>().Distinct().ToList();
        foreach (var i in pending.ToList())
        {
            var neighbours = i.Group is { } g ? Blocks(Members(g)) : TopLevel();
            foreach (var later in pending) if (later != i) neighbours.Remove(later);
            Place(i, neighbours);
            pending.Remove(i);
        }
        foreach (var g in rearranged)
        {
            // Things that only changed places inside their group leave a gap at the edge. Closing it keeps the group where it was.
            var (before, now) = (homes![g], RectOf(g));
            if (!now.IsEmpty) Shift(g, new Vector(Math.Min(0, before.Left - now.Left), Math.Min(0, before.Top - now.Top)));
        }
        foreach (var g in changed) MakeRoom(g);
        Commit();
    }

    public void Drop(Group g) { Place(g, TopLevel()); Commit(); }

    // ---- Arranging ----

    public void Tidy(double aspect)
    {
        if (!Items.Any()) return;
        Checkpoint();
        foreach (var g in Groups) Arrange(InReadingOrder(Members(g).Where(IsFree)), new Point(), aspect);

        // Folded cards are stacked into columns, everything else becomes one block each.
        var blocks = new List<(List<object> Items, Size Size, double Top, double Left)>();
        foreach (var c in Cards) Dock(c);
        var order = TopLevel();
        foreach (var stack in order.Where(p => p.Key is Card { Folded: true }).Chunk(6))
            blocks.Add((stack.Select(p => p.Key).ToList(), Stack(stack.Select(p => p.Value.Size)), stack[0].Value.Y, stack[0].Value.X));
        foreach (var (item, rect) in order.Where(p => p.Key is not Card { Folded: true })) blocks.Add(([item], rect.Size, rect.Y, rect.X));
        blocks = [.. blocks.OrderByDescending(b => b.Items[0] is Group).ThenByDescending(b => Math.Round(b.Size.Height / 200)).ThenBy(b => b.Top).ThenBy(b => b.Left)];

        var points = Layout.Pack(blocks.Select(b => b.Size).ToList(), Gap, aspect);
        for (var i = 0; i < blocks.Count; i++)
        {
            var y = points[i].Y;
            foreach (var item in blocks[i].Items)
            {
                Shift(item, new Point(points[i].X, y) - order[item].TopLeft);
                y += order[item].Height + Gap;
            }
        }
        Message?.Invoke("Tidied up. Press Ctrl+Z to undo.");
        Commit();
    }

    private static Size Stack(IEnumerable<Size> sizes) => sizes.Aggregate(new Size(0, 0), (a, s) => new Size(Math.Max(a.Width, s.Width), a.Height + s.Height + (a.Height > 0 ? Gap : 0)));

    // ---- Windows that want attention ----

    /// <summary>Lights up a window's card, unless the user is in that window already.</summary>
    public void Alert(nint hwnd)
    {
        if (!settings.Alerts || Cards.FirstOrDefault(c => c.Window.Handle == hwnd) is not { Alert: false } card || Native.GetForegroundWindow() == hwnd) return;
        card.Alert = true;
        AlertsChanged?.Invoke();
        Message?.Invoke($"“{Short(card.Label)}” wants your attention. {settings.NextHotkey} takes you there.");
    }

    /// <summary>The user has noticed a window, so its card goes dark again.</summary>
    public void Seen(Card? card)
    {
        if (card is not { Alert: true }) return;
        card.Alert = false;
        AlertsChanged?.Invoke();
    }

    /// <summary>
    /// An app showed a Windows notification, so its windows light up. Windows does not say which of several windows it came from.
    /// </summary>
    public void Notified(string appId, string appName)
    {
        foreach (var c in Cards.Where(c => c.Window.IsApp(appId, appName)).ToList()) Alert(c.Window.Handle);
    }

    public void Seen(nint hwnd) => Seen(Cards.FirstOrDefault(c => c.Window.Handle == hwnd));

    /// <summary>
    /// The windows to switch to one after the other, starting from a card. Going forward, windows that want attention come
    /// first, even folded ones. After them it goes along the canvas, staying among the members of the card's group, or among the windows
    /// without a group. The card itself is left out when the user is <paramref name="already"/> in it.
    /// </summary>
    public List<Card> InTurn(Card? from, int step, bool already)
    {
        var all = InReadingOrder(Cards.Where(c => !c.Folded && c.Group is not { Folded: true })).ToList();
        var ring = from is null ? all : all.Where(c => c.Group == from.Group).ToList();
        if (ring.Count < 2) ring = all;
        if (step < 0) ring.Reverse();
        var at = from is null ? -1 : ring.IndexOf(from);
        IEnumerable<Card> turn = at < 0 ? ring : ring.Skip(at + 1).Concat(ring.Take(at)).Prepend(from!);
        if (step > 0) turn = InReadingOrder(Cards.Where(c => c.Alert)).Concat(turn);
        return turn.Distinct().Where(c => !already || c != from).ToList();
    }

    private static IEnumerable<T> InReadingOrder<T>(IEnumerable<T> items) where T : Item => Layout.InReadingOrder(items, i => RectOf(i));

    private void Arrange(IEnumerable<Item> items, Point center, double aspect)
    {
        var list = items.ToList();
        foreach (var c in list.OfType<Card>()) Dock(c);
        var points = Layout.Pack(list.Select(i => BlockOf(i).Size).ToList(), Gap, aspect);
        var bounds = Rect.Empty;
        for (var i = 0; i < list.Count; i++) { Shift(list[i], points[i] - BlockOf(list[i]).TopLeft); bounds.Union(BlockOf(list[i])); }
        var by = new Vector(Math.Round(center.X - bounds.Width / 2), Math.Round(center.Y - bounds.Height / 2));
        foreach (var i in list) Shift(i, by);
    }

    /// <summary>Forgets groups that nothing belongs to any more, and gives a key to those that came back without one or are from an older version.</summary>
    private void Prune()
    {
        Groups.RemoveAll(g => !Members(g).Any() && _waiting.All(w => w.Group != g.Id));
        // Not the key of a remembered group: after a restart the windows come back one by one, and each group should find its key again.
        foreach (var g in Groups.Where(g => g.Key is null && Members(g).Any()))
            if (Enumerable.Range(1, GroupKeys).FirstOrDefault(k => Groups.All(o => o.Key != k)) is > 0 and var free) g.Key = free;
    }

    // ---- Following the real windows ----

    /// <summary>Picks up closed, resized, renamed and new windows. Cheap enough to run every second.</summary>
    public void Refresh(bool includeOthers)
    {
        var changed = false;
        foreach (var card in Cards.ToList())
        {
            var h = card.Window.Handle;
            Native.GetWindowThreadProcessId(h, out var pid);
            if (!Native.IsWindow(h) || pid != card.Window.Pid) { Detach(card); changed = true; continue; }
            if (!Native.IsWindowVisible(h))
            {
                // Hidden to the notification area: remember the spot so it returns there.
                _waiting.Add(Entry(card));
                Detach(card);
                changed = true;
                continue;
            }
            card.Window.Title = Native.Title(h);
            var unread = AppWindow.Unread(card.Window.Title);
            if (unread > card.Unread) Alert(h);
            card.Unread = unread;
            if (card.Minimised != Native.IsIconic(h)) { card.Minimised = !card.Minimised; changed = true; }
            if (card.Measure()) { MakeRoom(card); changed = true; }
        }

        if (includeOthers)
        {
            var open = _catalog.List();
            foreach (var entry in _waiting.ToList())
                if (open.FirstOrDefault(w => !IsManaged(w.Handle) && Matches(entry, w, false)) is { } back && Cards.Count < settings.MaxWindows)
                {
                    _waiting.Remove(entry);
                    Restore(entry, back);
                    changed = true;
                }
            var others = open.Where(w => !IsManaged(w.Handle)).OrderBy(w => w.AppName, StringComparer.CurrentCultureIgnoreCase).ThenBy(w => w.Handle).ToList();
            if (!others.SequenceEqual(Others)) { Others.Clear(); foreach (var w in others) Others.Add(w); }
        }

        if (changed) { Prune(); Commit(); }
    }

    /// <summary>Finishes resizing a card: whatever it covers now moves out of the way.</summary>
    public void Resized(Card card)
    {
        if (!Cards.Contains(card)) return;
        MakeRoom(card);
        Commit();
    }

    private static void SetSize(Card card, double width, double height)
    {
        var h = card.Window.Handle;
        if (Native.IsIconic(h) || Native.IsZoomed(h) || Native.IsHungAppWindow(h) || !Native.GetWindowRect(h, out var outer)) return;
        var frame = Native.Frame(h);
        var scale = Native.OwnRect(h).Width / (double)Math.Max(1, outer.Width);
        Native.SetOwnRect(h, 0, 0, (width + outer.Width - frame.Width) * scale, (height + outer.Height - frame.Height) * scale, Native.SWP_NOMOVE);
        card.Measure();
    }

    /// <summary>Moves a card so its picture lines up with where the user dragged the real window.</summary>
    public void Follow(Card card, Rect preview)
    {
        card.Size = preview.Size;
        card.X = preview.X - (Math.Max(preview.Width, MinCardWidth) - preview.Width) / 2;
        card.Y = preview.Y - Header;
        MakeRoom(card);
        Commit();
    }

    // ---- Undo and saving ----

    public void Checkpoint(Card? resized = null)
    {
        var state = Capture();
        state.Resized = resized?.Window.Handle ?? 0;
        _undo.Push(state);
    }

    /// <summary>Forgets the last checkpoint, for a drag that was cancelled.</summary>
    public void DiscardCheckpoint() => _undo.TryPop(out _);

    public void Undo()
    {
        var undone = Revert();
        Message?.Invoke(undone ? "Undone." : "Nothing to undo.");
    }

    /// <summary>Returns to the last checkpoint. False when there is none.</summary>
    private bool Revert()
    {
        if (!_undo.TryPop(out var state)) return false;
        var keep = state.Cards.Select(e => (nint)e.Handle).ToHashSet();
        foreach (var c in Cards.Where(c => !keep.Contains(c.Window.Handle)).ToList()) Detach(c);
        Apply(state);
        if (state.Resized != 0 && Cards.FirstOrDefault(c => c.Window.Handle == state.Resized) is { } card && state.Cards.FirstOrDefault(e => e.Handle == card.Window.Handle) is { } old)
            SetSize(card, old.Width, old.Height);
        Commit();
        return true;
    }

    private void Commit()
    {
        // Side effects such as a frame shrinking when a card leaves can still make things touch. One pass is enough:
        // Place() always finds a spot that is free of everything else.
        foreach (var c in Cards) Dock(c);
        foreach (var g in Groups) Separate(Blocks(Members(g)));
        Separate(TopLevel());
        Changed?.Invoke();
    }

    private void Separate(Dictionary<object, Rect> all)
    {
        var items = all.Keys.ToList();
        for (var i = 1; i < items.Count; i++)
            if (items.Take(i).Any(other => Layout.Overlaps(all[items[i]], all[other], Gap))) Place(items[i], all);
    }

    private static LayoutFile.CardEntry Entry(Card c) => new()
    {
        Id = c.Id, Handle = c.Window.Handle, Pid = c.Window.Pid, Path = c.Window.Path, Title = c.Window.Title, X = c.X, Y = c.Y,
        Width = c.Size.Width, Height = c.Size.Height, Folded = c.Folded, Mark = c.Mark, Name = c.Name, Group = c.Group?.Id, Seen = DateTime.UtcNow,
    };

    private LayoutFile Capture() => new()
    {
        Cards = [.. Cards.Select(Entry)],
        Notes = [.. Notes.Select(n => new LayoutFile.NoteEntry { Id = n.Id, Text = n.Text, X = n.X, Y = n.Y, Width = n.Width, Mark = n.Mark, Group = n.Group?.Id, Owner = n.OwnerId, Side = n.Side })],
        Groups = [.. Groups.Select(g => g.Copy())],
    };

    private void Apply(LayoutFile state)
    {
        Groups.Clear();
        Groups.AddRange(state.Groups.Select(g => g.Copy()));
        foreach (var c in Cards) c.Group = null;
        RestoreNotes(state.Notes);
        foreach (var entry in state.Cards)
            if (Find((nint)entry.Handle) is { } window && Matches(entry, window, true)) Restore(entry, window);
        Prune();
    }

    /// <summary>Call this before the cards are restored. Each card then collects the notes that stick to it.</summary>
    private void RestoreNotes(List<LayoutFile.NoteEntry> entries)
    {
        var known = Notes.ToDictionary(n => n.Id);
        Notes.Clear();
        foreach (var e in entries.DistinctBy(e => e.Id))
        {
            var note = known.GetValueOrDefault(e.Id) ?? new Note { Id = e.Id };
            (note.X, note.Y, note.Width, note.Mark, note.Side) = (e.X, e.Y, e.Width, Math.Clamp(e.Mark, 0, Palette.Marks.Length), e.Side);
            if (note.Text != e.Text) note.Text = e.Text;
            (note.Owner, note.OwnerId, note.Group) = (Cards.FirstOrDefault(c => c.Id == e.Owner), e.Owner, Groups.FirstOrDefault(g => g.Id == e.Group));
            Notes.Add(note);
        }
    }

    private void Restore(LayoutFile.CardEntry entry, AppWindow window)
    {
        var card = Cards.FirstOrDefault(c => c.Window == window) ?? Attach(window);
        card.Id = entry.Id ?? card.Id;
        foreach (var n in Notes) if (n.OwnerId == card.Id) n.Owner = card;
        (card.X, card.Y, card.Folded, card.Mark, card.Name) = (entry.X, entry.Y, entry.Folded, Math.Clamp(entry.Mark, 0, Palette.Marks.Length), entry.Name);
        card.Group = Groups.FirstOrDefault(g => g.Id == entry.Group);
    }

    private static bool Matches(LayoutFile.CardEntry e, AppWindow w, bool sameHandle) =>
        e.Path == w.Path && (e.Handle == w.Handle && e.Pid == w.Pid || !sameHandle && e.Title == w.Title);

    /// <summary>Brings back the last canvas. Windows that are not open yet are placed as soon as they appear.</summary>
    public double[]? Load() => Load(Store.Load<LayoutFile>("layout.json"));

    internal double[]? Load(LayoutFile file)
    {
        _waiting = [.. file.Cards.Where(e => e.Seen > DateTime.UtcNow.AddDays(-14))];
        Groups.AddRange(file.Groups);
        RestoreNotes([.. file.Notes.Where(n => n.Text.Length > 0)]);
        // Exact windows first, so two windows with the same title cannot swap places.
        foreach (var entry in _waiting.ToList())
            if (Cards.Count < settings.MaxWindows && Find((nint)entry.Handle) is { } window && Matches(entry, window, true)) { _waiting.Remove(entry); Restore(entry, window); }
        Refresh(true);
        Prune();
        return file.Camera;
    }

    public void Save(double[] camera)
    {
        if (_frozen) return;
        var file = Capture();
        file.Camera = camera;
        file.Cards.AddRange(_waiting.OrderByDescending(e => e.Seen).Take(Settings.HighestLimit));
        Store.Save("layout.json", file);
    }

    /// <summary>Stops saving while Windows shuts down, so programs closing one by one do not empty the saved canvas.</summary>
    public void Freeze() => _frozen = true;

    /// <summary>Puts moved windows back before the app exits.</summary>
    public void Release()
    {
        foreach (var c in Cards) { PutBack(c); c.Thumbnail?.Dispose(); c.Thumbnail = null; }
        MinimiseAgain().Wait(1000);
    }

    private static string Short(string s) => s.Length > 48 ? s[..47] + "…" : s;
}
