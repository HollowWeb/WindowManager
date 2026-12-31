using System.Runtime.InteropServices;

namespace WindowManager;

/// <summary>
/// Notices which apps show a Windows notification, for example a chat with a new message. It only asks which app it was and
/// when, and never reads the text. This talks to Windows directly, because the ready-made library for it is 70 times
/// larger than this whole app.
/// </summary>
internal sealed unsafe class NotificationWatch
{
    /// <summary>What Windows allows, as set under Privacy, Notifications.</summary>
    public enum Permission { Unknown, Allowed, Denied }

    // Places of the methods in Windows' tables. The first six belong to every such object.
    private const int First = 6;

    private HashSet<(uint Id, long Time)>? _seen;

    public static Permission Access
    {
        get
        {
            nint listener = 0;
            try { listener = Listener(); return listener == 0 ? Permission.Denied : (Permission)Number(listener, First + 1); }
            finally { Release(listener); }
        }
    }

    /// <summary>The apps with notifications that were not there at the last look. The first look finds nothing. Takes a few milliseconds, so not for the user interface.</summary>
    public List<(string AppId, string AppName)> News()
    {
        var news = new List<(string, string)>();
        nint listener = 0, request = 0, list = 0;
        try
        {
            listener = Listener();
            if (listener == 0 || (Permission)Number(listener, First + 1) != Permission.Allowed) return news;
            nint started;
            if (Native.Method<int, nint>(listener, First + 4)(listener, 1 /* pop-ups */, (nint)(&started)) != 0) return news;
            request = started;
            if (!Finished(request)) return news;
            list = Object(request, First + 2);
            if (list == 0) return news;

            var now = new HashSet<(uint, long)>();
            var count = Number(list, First + 1);
            for (var i = 0; i < count; i++)
            {
                nint item;
                if (Native.Method<int, nint>(list, First)(list, i, (nint)(&item)) != 0 || item == 0) continue;
                try
                {
                    long time = 0;
                    ((delegate* unmanaged<nint, long*, int>)(*(nint**)item)[First + 3])(item, &time);
                    var key = ((uint)Number(item, First + 2), time);
                    now.Add(key);
                    if (_seen is not null && !_seen.Contains(key) && Sender(item) is { } sender) news.Add(sender);
                }
                finally { Release(item); }
            }
            _seen = now;
            return news.Distinct().ToList();
        }
        finally { Release(list); Release(request); Release(listener); }
    }

    private static (string, string)? Sender(nint notification)
    {
        nint app = 0, display = 0;
        try
        {
            app = Object(notification, First + 1);
            if (app == 0) return null;
            display = Object(app, First + 2);
            return (Text(app, First + 1), display == 0 ? "" : Text(display, First));
        }
        finally { Release(display); Release(app); }
    }

    private static nint Listener()
    {
        const string name = "Windows.UI.Notifications.Management.UserNotificationListener";
        RoInitialize(1 /* for any thread */);
        nint factory = 0;
        WindowsCreateString(name, name.Length, out var id);
        try { return RoGetActivationFactory(id, new Guid("ff6123cf-4386-4aa3-b73d-b804e5b63b23"), out factory) == 0 ? Object(factory, First) : 0; }
        finally { WindowsDeleteString(id); Release(factory); }
    }

    private static bool Finished(nint request)
    {
        if (Marshal.QueryInterface(request, new Guid("00000036-0000-0000-c000-000000000046"), out var state) != 0) return false;
        try
        {
            for (var i = 0; i < 200; i++)
            {
                if (Number(state, First + 1) is var now and not 0) return now == 1;
                Thread.Sleep(5);
            }
            return false;
        }
        finally { Marshal.Release(state); }
    }

    private static nint Object(nint from, int slot) { nint value = 0; return ((delegate* unmanaged<nint, nint*, int>)(*(nint**)from)[slot])(from, &value) == 0 ? value : 0; }
    private static int Number(nint from, int slot) { var value = 0; return ((delegate* unmanaged<nint, int*, int>)(*(nint**)from)[slot])(from, &value) == 0 ? value : 0; }

    private static string Text(nint from, int slot)
    {
        var text = Object(from, slot);
        if (text == 0) return "";
        try { return new string(WindowsGetStringRawBuffer(text, out var length), 0, (int)length); }
        finally { WindowsDeleteString(text); }
    }

    private static void Release(nint obj) { if (obj != 0) Marshal.Release(obj); }

    [DllImport("combase")] private static extern int RoInitialize(int kind);
    [DllImport("combase")] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("combase", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out nint result);
    [DllImport("combase")] private static extern int WindowsDeleteString(nint text);
    [DllImport("combase")] private static extern char* WindowsGetStringRawBuffer(nint text, out uint length);
}
