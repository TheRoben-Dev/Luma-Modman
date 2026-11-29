using System.Diagnostics;
using Godot;
using Luma.Host;

namespace Luma.App.Ui;

/// <summary>
/// Copying that survives Game Mode. Godot's own clipboard lives only as long as Luma's window owns it,
/// and under gamescope Steam's UI often can't read it (pasting then gives a lone "v"). So on Linux the
/// text also goes to wl-copy and xclip/xsel when they're installed: they keep holding it in the
/// background, also after Luma closes (a Steam restart), and fill the primary selection too.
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
        if (x11 && !Hand(text, "xclip", "-selection", "clipboard"))
        {
            Hand(text, "xsel", "--clipboard", "--input");
        }
    }

    /// <summary>Feeds the text to a clipboard tool in its own session, so it outlives Luma. False when it isn't installed.</summary>
    private static bool Hand(string text, string tool, params string[] args)
    {
        if (Which(tool) is not { } path)
        {
            return false;
        }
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
