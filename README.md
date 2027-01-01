# Window Manager

A zoomable canvas for your open windows. Put any window on it (VS Code, browser, notes and so on), zoom in and out,
move and resize windows, group them by feature, mark them with colours and leave yourself notes. The pictures on the canvas are live, and you
can write, click and scroll in them without opening the window.

## Start

Made for and tested on Windows 11.

1. Install the [.NET Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0), version 9 or newer, if you do not have it yet.
2. Download `WindowManager.exe` from the [latest release](https://github.com/HollowWeb/WindowManager/releases/latest) and start it.
   There is no installer.

The file is not signed, so Windows may warn you the first time. If you would rather not run a downloaded file, build it
yourself, see [Building](#building).

## Using it

| I want to… | Do this |
|---|---|
| Add windows | **Add all windows**, click one in the list, drag it from the list, or drag a real window by its title bar and drop it on the canvas |
| Add the window I am using | `Ctrl+Alt+A` |
| Zoom | Mouse wheel, `Ctrl` `+` / `-`, or the slider. `Ctrl+0` shows everything, `Ctrl+1` is real size |
| Move around | Drag empty space, or use the arrow keys. A click on a title goes to that window, a click on empty space goes back |
| Open a window | Double-click its title. The canvas zooms in and the real window appears exactly on its card |
| Write in a window without opening it | Click its picture (or the text cursor button, or `W`). The first click only gives that window your keyboard and mouse and presses nothing. If the window is not completely visible or too small to read, the canvas goes to it |
| Use that window | Type, click, right-click, drag and scroll in its picture. Its menus and dialogs work there too |
| Stop writing | Click empty space. The view goes back to where you were |
| Switch to another window while writing | `Ctrl+Alt+Right` / `Ctrl+Alt+Left`, or click its picture. Inside a group it stays in the group |
| See which window wants attention | Its card lights up and the list shows **New**. `Ctrl+Alt+Right` goes there first. Clicking its title turns the light off |
| Resize a window | Drag an edge or corner of its card. The real window changes with it |
| Go back to the overview | `Ctrl+Alt+W`, or click the canvas and press `Esc` |
| Show or hide the manager | `Ctrl+Alt+W` |
| Select a window | Click its title. For several: `Shift`+drag a box, or `Ctrl`+click |
| Group | Select, then `Ctrl+G`. Drag windows into the frame to add them. Double-click the group's title to rename it |
| Go to a group | `Alt` and the number on its title, `Alt+1` to `Alt+9`. The same key once more goes back. From there, `Ctrl+Alt+Right` writes in the group's first window |
| Give a group another number | Click the number on its title. A group without one: right-click its title, **Number** |
| Rearrange a group | Drag its windows. Drop one on another to swap them. The frame grows if you need more room |
| Take a window out of a group | Drag it clearly out of the frame, until the frame lets go of it |
| Mark | The circle on the card, **Mark** at the top, or `1` to `6` (`0` clears). Marks all selected windows at once |
| Write a note | Select a window and press `N` or **Note** at the top. The note sticks to that window and moves with it. With nothing selected it lies on its own. Right-click a group's title to put one into the group. Click anywhere else when you are done |
| Change a note | Double-click it. Drag its left or right edge to make it wider; the height follows the text |
| Stick a note to a window, or take it off | Drop it on the window or right beside it, or drag it away. Hold `Alt` while dropping to keep it loose |
| Colour or delete a note | Its two buttons, `1` to `6`, or `Del` |
| Fold to a title bar | The `–` on a card or group, or `Space` |
| Rename a card | `F2` |
| Find a window | `Ctrl+F`. Windows that do not match fade out |
| Arrange everything | `Ctrl+T` |
| Undo | `Ctrl+Z` |
| Take a window off | The `×` on the card, or `Del`. The window itself stays open |

Cards never overlap. If you drop one on another, it slides to the closest free spot. Only inside a group do the two swap places.

## Settings

The settings are grouped into five areas:

- **General:** theme (Windows, light, dark), what a double-click on a title does (open on the canvas, open where it is, or
  write from here), adding windows by dropping them.
- **Performance:** the most windows allowed on the canvas (1 to 60, default 20), live pictures on or off, keeping covered
  browsers moving.
- **Writing:** click to write, going to the window you click.
- **Attention:** lighting up windows that want attention, and doing that for Windows notifications too.
- **Shortcuts:** all shortcuts that work outside the manager, and which keys lead to the groups (`Alt` or `Ctrl+Shift` with a number, or none).

## Good to know

- **Performance.** Windows itself draws the pictures on the graphics card, the same way as taskbar previews. The app
  copies no pixels and redraws only when something moves.
- **Browsers and apps like VS Code pause their picture while the manager covers them completely.** This saves power.
  "Keep covered browsers moving" in Settings turns the pausing off.
- **Pictures are sharpest at exactly 100 %.** There, every pixel is the same as in the real window. At any other zoom Windows
  has to scale the picture, which makes small text softer. So the canvas goes to exactly 100 % when you come close to it,
  and writing in a window shows it at 100 % when it fits on the screen.
- **While you write from the canvas,** the real window has the keyboard, but stays behind the manager. For that the manager
  lies above all ordinary windows during that time, because some programs, such as Spotify, pull themselves to the front on
  every click. As soon as you go on to another program, that one is in front as usual. `Ctrl`+wheel still
  zooms. For the manager's own right-click menu, right-click the card's title.
- **Some apps only take simple clicks on their picture,** no dragging or right-clicking: apps made with WPF and many from
  the Microsoft Store. Open the window for the rest.
- **A card lights up** when its app would flash in the taskbar, or when the number of unread messages in its title goes up,
  as in "(3) WhatsApp", or when it shows a Windows notification. The manager only reads which app sent the notification,
  never the text. It cannot tell which window it was for, so all windows of that app light up. This needs Windows' permission
  (Windows settings, Privacy & security, Notifications) and the app's own notifications must be on.
- **The keys for switching windows and going to groups** belong to the manager only while you are in it or write from it.
  Otherwise your other programs get them. A number without a group always stays free for your programs.
- **A new group gets the lowest number that no group on the canvas has.** A group whose windows are not there right now, for
  example after a restart, comes back with them. If its number was given to another group in the meantime, it gets a free one.
- **Notes stay when their window closes.** They then lie on the canvas until you delete them. They do not count towards the
  limit, and only an empty note goes away by itself.
- **Browsers and chats that cover each other** also pause their picture. Place them side by side if you want to watch both.
- **Some windows have a fixed size.** Their cards have no edges to drag.
- **Minimised windows** show their last picture. Writing in one opens it behind the manager. It stays open there and is
  minimised again when you minimise or close the manager.
- **Maximised windows, and ones larger than the screen area,** come to the front where they are instead of on the card.
- **Windows running as administrator** can be shown, but the app cannot move, resize or write in them.
- When you take a window off or close the manager, windows it moved go back to where they were.
- The canvas is saved in `%APPDATA%\WindowManager`, including window titles and notes. After a restart, windows with the same
  program and title return to their place when you open them again (for up to 14 days).

## Building

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download) or newer. The finished program is then `dist\WindowManager.exe`.

```powershell
dotnet test tests/WindowManager.Tests
dotnet publish src/WindowManager -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

| File | What it does |
|---|---|
| `CanvasView.cs` | The canvas: camera, drawing, mouse and keyboard, opening windows in place |
| `WindowControl.cs` | Resizing real windows, and passing the keyboard, clicks and scrolling to them |
| `Workspace.cs` | Cards, groups, limit, undo, saving |
| `Note.cs` | Text notes and their size |
| `Layout.cs` | Geometry: free spots, tidying, snapping |
| `Thumbnail.cs` | Live pictures (DWM thumbnails) |
| `AppWindow.cs` | Finding open windows, their names and icons |
| `Notifications.cs` | Noticing which app showed a Windows notification |
| `Native.cs` | Windows API calls |
