using System.Runtime.InteropServices;
using System.Text;

namespace Luma.Host;

/// <summary>
/// A tiny X11 clipboard owner (libX11 through P/Invoke, nothing to install). Game Mode runs Steam and
/// the apps it starts on separate Xwayland displays, so text Luma copies on its own display never
/// reaches Steam's text fields (pasting then gives a lone "v"). `luma clip-serve :N` holds CLIPBOARD
/// and PRIMARY on one display and answers paste requests until something else is copied there or
/// the time runs out; the app starts one for every X display of the session.
/// </summary>
public static class X11Clipboard
{
    private const string Lib = "libX11.so.6";
    private const int SelectionClear = 29;
    private const int SelectionRequest = 30;
    private const int SelectionNotify = 31;
    private const int PropModeReplace = 0;
    private const long XaAtom = 4;

    [DllImport(Lib)] private static extern IntPtr XOpenDisplay(string? name);
    [DllImport(Lib)] private static extern int XCloseDisplay(IntPtr d);
    [DllImport(Lib)] private static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport(Lib)] private static extern IntPtr XCreateSimpleWindow(IntPtr d, IntPtr parent, int x, int y, uint w, uint h, uint bw, ulong border, ulong bg);
    [DllImport(Lib)] private static extern IntPtr XInternAtom(IntPtr d, string name, bool onlyIfExists);
    [DllImport(Lib)] private static extern int XSetSelectionOwner(IntPtr d, IntPtr selection, IntPtr owner, IntPtr time);
    [DllImport(Lib)] private static extern IntPtr XGetSelectionOwner(IntPtr d, IntPtr selection);
    [DllImport(Lib)] private static extern int XPending(IntPtr d);
    [DllImport(Lib)] private static extern int XNextEvent(IntPtr d, byte[] ev);
    [DllImport(Lib)] private static extern int XChangeProperty(IntPtr d, IntPtr w, IntPtr property, IntPtr type, int format, int mode, byte[] data, int n);
    [DllImport(Lib)] private static extern int XSendEvent(IntPtr d, IntPtr w, bool propagate, long mask, byte[] ev);
    [DllImport(Lib)] private static extern int XFlush(IntPtr d);

    /// <summary>
    /// Owns the clipboard on <paramref name="display"/> with <paramref name="text"/> until another program
    /// takes both selections or <paramref name="timeout"/> passes. False when the display can't be opened.
    /// </summary>
    public static bool Serve(string display, string text, TimeSpan timeout)
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 8)
        {
            return false;
        }
        IntPtr d;
        try
        {
            d = XOpenDisplay(display);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        if (d == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            var w = XCreateSimpleWindow(d, XDefaultRootWindow(d), 0, 0, 1, 1, 0, 0, 0);
            var clipboard = XInternAtom(d, "CLIPBOARD", false);
            var primary = (IntPtr)1;  // XA_PRIMARY
            var targets = XInternAtom(d, "TARGETS", false);
            var utf8 = XInternAtom(d, "UTF8_STRING", false);
            var plain = (IntPtr)31;  // XA_STRING
            var textAtom = XInternAtom(d, "TEXT", false);
            var mimeUtf8 = XInternAtom(d, "text/plain;charset=utf-8", false);
            var mime = XInternAtom(d, "text/plain", false);
            var owned = new HashSet<IntPtr>();
            foreach (var sel in new[] { clipboard, primary })
            {
                XSetSelectionOwner(d, sel, w, IntPtr.Zero);
                if (XGetSelectionOwner(d, sel) == w)
                {
                    owned.Add(sel);
                }
            }
            XFlush(d);
            if (owned.Count == 0)
            {
                return false;
            }
            AppLog.Info($"clipboard: holding the copied text on X display {display}");
            var bytes = Encoding.UTF8.GetBytes(text);
            var ev = new byte[192];
            var until = DateTime.UtcNow + timeout;
            while (owned.Count > 0 && DateTime.UtcNow < until)
            {
                if (XPending(d) == 0)
                {
                    Thread.Sleep(20);
                    continue;
                }
                XNextEvent(d, ev);
                var type = BitConverter.ToInt32(ev, 0);
                if (type == SelectionClear)
                {
                    owned.Remove(Ptr(ev, 40));  // XSelectionClearEvent.selection
                    continue;
                }
                if (type != SelectionRequest)
                {
                    continue;
                }
                // XSelectionRequestEvent: owner 32, requestor 40, selection 48, target 56, property 64, time 72.
                var requestor = Ptr(ev, 40);
                var selection = Ptr(ev, 48);
                var target = Ptr(ev, 56);
                var property = Ptr(ev, 64);
                var time = Ptr(ev, 72);
                if (property == IntPtr.Zero)
                {
                    property = target;  // obsolete clients
                }
                var answered = true;
                if (target == targets)
                {
                    var list = new[] { targets, utf8, plain, textAtom, mimeUtf8, mime };
                    var data = new byte[list.Length * 8];
                    for (var i = 0; i < list.Length; i++)
                    {
                        BitConverter.GetBytes((long)list[i]).CopyTo(data, i * 8);
                    }
                    XChangeProperty(d, requestor, property, (IntPtr)XaAtom, 32, PropModeReplace, data, list.Length);
                }
                else if (target == utf8 || target == plain || target == textAtom || target == mimeUtf8 || target == mime)
                {
                    XChangeProperty(d, requestor, property, target == textAtom ? utf8 : target, 8, PropModeReplace, bytes, bytes.Length);
                }
                else
                {
                    answered = false;
                }
                // XSelectionEvent: type 0, serial 8, send_event 16, display 24, requestor 32, selection 40, target 48, property 56, time 64.
                var reply = new byte[192];
                BitConverter.GetBytes(SelectionNotify).CopyTo(reply, 0);
                BitConverter.GetBytes(1).CopyTo(reply, 16);
                BitConverter.GetBytes((long)d).CopyTo(reply, 24);
                BitConverter.GetBytes((long)requestor).CopyTo(reply, 32);
                BitConverter.GetBytes((long)selection).CopyTo(reply, 40);
                BitConverter.GetBytes((long)target).CopyTo(reply, 48);
                BitConverter.GetBytes(answered ? (long)property : 0L).CopyTo(reply, 56);
                BitConverter.GetBytes((long)time).CopyTo(reply, 64);
                XSendEvent(d, requestor, false, 0, reply);
                XFlush(d);
            }
            return true;
        }
        finally
        {
            XCloseDisplay(d);
        }
    }

    private static IntPtr Ptr(byte[] ev, int at) => (IntPtr)BitConverter.ToInt64(ev, at);

    /// <summary>The X displays of this session (":0", ":1"…), from the sockets in /tmp/.X11-unix.</summary>
    public static List<string> Displays(string socketDir = "/tmp/.X11-unix")
    {
        try
        {
            return Directory.GetFileSystemEntries(socketDir, "X*")
                .Select(Path.GetFileName)
                .Where(n => n!.Length > 1 && n[1..].All(char.IsDigit))
                .Select(n => ":" + n![1..])
                .OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
