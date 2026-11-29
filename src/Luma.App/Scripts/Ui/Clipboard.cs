using System.Diagnostics;
using Godot;
using Luma.Host;

namespace Luma.App.Ui;

/// <summary>
/// Copying that survives Game Mode. Godot's own clipboard lives only as long as Luma's window owns it,
/// and under gamescope Steam runs on another Xwayland display than Luma, so its text fields can't
/// read it (pasting then gives a lone "v"). So on Linux `luma clip-serve` holds the text on every X
/// display of the session (and wl-copy too when installed), in the background, also after Luma closes.
/// </summary>
public static class Clipboard
{
    public static void Set(string text)
    {
        DisplayServer.ClipboardSet(text);
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            DisplayServer.ClipboardSetPrimary(text);
        }
        catch (Exception)
        {
        }
        var wayland = !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var x11 = !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DISPLAY"));
        if (wayland)
        {
            Hand(text, "wl-copy");
            Hand(text, "wl-copy", "--primary");
        }
        // Game Mode puts Steam and the apps it starts on separate Xwayland displays: hold the text on
        // every display of the session (Luma's own helper, so nothing needs installing).
        var cli = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".", Luma.Core.Platform.CliBinary);
        var displays = Luma.Host.X11Clipboard.Displays();
        if (File.Exists(cli) && displays.Count > 0)
        {
            foreach (var display in displays)
            {
                HandPath(text, cli, "clip-serve", display);
            }
        }
        else if (x11 && !Hand(text, "xclip", "-selection", "clipboard"))
        {
            Hand(text, "xsel", "--clipboard", "--input");
        }
    }

    /// <summary>Feeds the text to a clipboard tool in its own session, so it outlives Luma. False when it isn't installed.</summary>
    private static bool Hand(string text, string tool, params string[] args) =>
        Which(tool) is { } path && HandPath(text, path, args);

    private static bool HandPath(string text, string path, params string[] args)
    {
        var tool = Path.GetFileName(path);
        try
        {
            var psi = new ProcessStartInfo("setsid") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(path);
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            using var p = Process.Start(psi);
            if (p == null)
            {
                return false;
            }
            p.StandardInput.Write(text);
            p.StandardInput.Close();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn($"clipboard: {tool}: {e.Message}");
            return false;
        }
    }

    private static string? Which(string tool) =>
        (System.Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':')
            .Select(d => Path.Combine(d, tool)).FirstOrDefault(File.Exists);
}
