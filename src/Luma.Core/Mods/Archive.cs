using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Luma.Core.Mods;

/// <summary>
/// Unpacks mod archives with a built-in unpacker (SharpCompress), so nothing has to be installed on
/// SteamOS, Bazzite or Windows: zip/zipx, 7z (LZMA, LZMA2, PPMd, BZip2, BCJ/BCJ2, zstd...), RAR 1.5 to
/// RAR5 (solid too), tar and tar.gz/.xz/.bz2/.zst/.lz/.Z, plain .gz/.xz/.bz2/.zst files, and archives
/// split into parts (.part1.rar, .r00, .7z.001, .z01). Only when the unpacker doesn't know an archive's
/// method does Luma try bsdtar or 7-Zip, if they happen to be there. Entries that would land outside
/// the target folder are refused; links in archives are left out.
/// </summary>
public static class Archive
{
    public static readonly string[] Extensions =
    [
        ".zip", ".zipx", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz", ".tbz2",
        ".zst", ".tzst", ".lz", ".lzma", ".z", ".001",
    ];

    /// <summary>The file picker filter for mod archives (Desktop's file dialog).</summary>
    public const string PickerFilter =
        "*.zip, *.zipx, *.7z, *.rar, *.tar, *.tgz, *.gz, *.txz, *.xz, *.tbz2, *.bz2, *.tzst, *.zst, *.lz, *.001 ; Mod archives";

    /// <summary>How deep archives wrapped in archives are unpacked (a .zip holding only a .7z...).</summary>
    private const int MaxNesting = 3;

    private static readonly Regex RarPart = new(@"^(?<base>.+)\.part(?<n>\d+)\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OldRarPart = new(@"^(?<base>.+)\.r(?<n>\d{2,3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ZipPart = new(@"^(?<base>.+)\.z(?<n>\d{2,3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NumberedPart = new(@"^(?<base>.+)\.(?<n>\d{3})$", RegexOptions.CultureInvariant);

    /// <summary>Files that ride along with a wrapped archive without being part of the mod.</summary>
    private static readonly string[] Extras = [".txt", ".md", ".nfo", ".url", ".pdf", ".html", ".htm", ".rtf", ".diz"];

    /// <summary>True for files installed as they are (a single .pak, .esp, .dll...).</summary>
    public static bool IsArchive(string path)
    {
        var name = Path.GetFileName(path);
        return Extensions.Contains(Path.GetExtension(name).ToLowerInvariant()) || IsLaterPart(name);
    }

    /// <summary>An archive worth listing in a picker: not the second, third... part of a split one.</summary>
    public static bool IsPickable(string path) => IsArchive(path) && !IsLaterPart(path);

    /// <summary>
    /// True for every part of a split archive after the first: .part2.rar, .r00 (the .rar comes first),
    /// .z01 (the .zip comes first) and .002.
    /// </summary>
    public static bool IsLaterPart(string path)
    {
        var name = Path.GetFileName(path);
        if (RarPart.Match(name) is { Success: true } rar)
        {
            return int.Parse(rar.Groups["n"].Value) > 1;
        }
        if (OldRarPart.IsMatch(name) || ZipPart.IsMatch(name))
        {
            return true;
        }
        return NumberedPart.Match(name) is { Success: true } num && int.Parse(num.Groups["n"].Value) > 1;
    }

    /// <summary>
    /// The first part of a split archive, from any of its parts (the archive itself when it isn't split).
    /// </summary>
    /// <exception cref="InvalidDataException">The first part isn't next to the one given.</exception>
    public static string FirstPart(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileName(path);
        string? first = null;
        if (RarPart.Match(name) is { Success: true } rar && int.Parse(rar.Groups["n"].Value) > 1)
        {
            var width = rar.Groups["n"].Value.Length;
            first = $"{rar.Groups["base"].Value}.part{1.ToString().PadLeft(width, '0')}.rar";
            if (!File.Exists(Path.Combine(dir, first)))
            {
                // Some tools number parts without padding the first ("part1" next to "part02").
                first = Enumerable.Range(1, 3).Select(w => $"{rar.Groups["base"].Value}.part{1.ToString().PadLeft(w, '0')}.rar")
                    .FirstOrDefault(n => File.Exists(Path.Combine(dir, n))) ?? first;
            }
        }
        else if (OldRarPart.Match(name) is { Success: true } old)
        {
            first = old.Groups["base"].Value + ".rar";
        }
        else if (ZipPart.Match(name) is { Success: true } zip)
        {
            first = zip.Groups["base"].Value + ".zip";
        }
        else if (NumberedPart.Match(name) is { Success: true } num && int.Parse(num.Groups["n"].Value) > 1)
        {
            first = num.Groups["base"].Value + ".001";
        }
        if (first == null)
        {
            return path;
        }
        var full = Path.Combine(dir, first);
        return File.Exists(full)
            ? full
            : throw new InvalidDataException($"{name} is one part of a split archive. Put its first part ({first}) in the same folder and try again.");
    }

    /// <summary>Every file of a split archive, first part first (just the file when it isn't split).</summary>
    public static IReadOnlyList<string> Parts(string path)
    {
        var first = FirstPart(path);
        try
        {
            var parts = ArchiveFactory.GetFileParts(first).ToList();
            return parts.Count > 0 ? parts : [first];
        }
        catch (Exception e) when (e is IOException or ArgumentException or SharpCompressException)
        {
            return [first];
        }
    }

    /// <summary>
    /// Unpacks <paramref name="archive"/> (any part of a split one) into <paramref name="dest"/>. A folder
    /// is copied; a file that isn't an archive is copied as it is.
    /// </summary>
    /// <param name="nested">Also unpack an archive that is the only thing inside (a .zip holding a .7z and
    /// a readme). Off for games that load archives as they are.</param>
    public static void Extract(string archive, string dest, bool nested = true)
    {
        Directory.CreateDirectory(dest);
        if (Directory.Exists(archive))
        {
            ProfileFiles.CopyDir(archive, dest);  // an unpacked mod: its folder is the archive
            return;
        }
        if (!IsArchive(archive) && !LooksLikeArchive(archive))
        {
            File.Copy(archive, Path.Combine(dest, Path.GetFileName(archive)), overwrite: true);
            return;
        }
        Unpack(archive, dest);
        if (nested)
        {
            UnpackWrapped(dest, 1);
        }
    }

    /// <summary>Unpacks one archive (all its parts) into <paramref name="dest"/>, with no unwrapping.</summary>
    private static void Unpack(string archive, string dest)
    {
        var first = FirstPart(archive);
        var display = Path.GetFileName(archive);
        if (new FileInfo(first).Length == 0)
        {
            throw new InvalidDataException($"{display} is empty. The download probably didn't finish; download it again.");
        }
        if (LooksLikeWebPage(first))
        {
            throw new InvalidDataException($"{display} is a web page, not a mod archive (the site sent an error or a login page). Download it again from the mod's page.");
        }
        if (MissingPart(first) is { } missing)
        {
            throw new InvalidDataException($"Couldn't unpack {display}: part {missing} of it is missing. Put every part in the same folder and try again.");
        }
        try
        {
            UnpackManaged(first, dest);
            return;
        }
        catch (CryptographicException)
        {
            throw Locked(display);
        }
        catch (Exception e) when (e is NotSupportedException or ArchiveOperationException or InvalidFormatException or ArchiveException
                                      or SharpCompressException or InvalidOperationException or IOException or IndexOutOfRangeException or ArgumentException
                                  && e is not FileNotFoundException and not DirectoryNotFoundException and not UnauthorizedAccessException && !IsDiskFull(e))
        {
            // The built-in unpacker couldn't do it (an unusual method, a damaged file): try a system tool if
            // there is one, then explain.
            Clear(dest);
            // Only for methods the built-in unpacker lacks: a damaged or cut-off file is never handed on,
            // since system tools may unpack what they can and report success.
            if (e is not (IncompleteArchiveException or EndOfStreamException or MultiVolumeExtractionException) && RunTool(first, dest, out _))
            {
                RemoveLinks(dest);
                return;
            }
            Clear(dest);
            throw Explain(display, first, e);
        }
    }

    private static InvalidDataException Locked(string name) =>
        new($"{name} is password protected. Luma can't unpack it; get an unlocked copy from the mod's page.");

    private static InvalidDataException Explain(string name, string first, Exception e)
    {
        if (MissingPart(first) is { } missing)
        {
            return new InvalidDataException($"Couldn't unpack {name}: part {missing} of it is missing. Put every part in the same folder and try again.", e);
        }
        var why = e switch
        {
            IncompleteArchiveException or EndOfStreamException or MultiVolumeExtractionException =>
                "it's incomplete (a part is missing or the download didn't finish). Download it again",
            _ when e.Message.Contains("Cannot determine compressed stream type", StringComparison.Ordinal) =>
                $"it isn't an archive Luma knows (zip, 7z, rar, tar, gz, xz, bz2, zst){(Path.GetExtension(name).Length > 0 ? $", even though its name ends in {Path.GetExtension(name)}" : "")}",
            NotSupportedException => "it's packed with a method Luma can't unpack. Download a different file of the mod, or repack it as .zip or .7z",
            _ => "it looks damaged or didn't finish downloading. Download it again",
        };
        return new InvalidDataException($"Couldn't unpack {name}: {why}.", e);
    }

    /// <summary>The first part number missing from a split archive's run of parts, if any.</summary>
    internal static string? MissingPart(string first)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(first))!;
        var name = Path.GetFileName(first);
        Regex? pattern = null;
        if (RarPart.Match(name) is { Success: true } rar)
        {
            pattern = new Regex("^" + Regex.Escape(rar.Groups["base"].Value) + @"\.part(\d+)\.rar$", RegexOptions.IgnoreCase);
        }
        else if (NumberedPart.Match(name) is { Success: true } num)
        {
            pattern = new Regex("^" + Regex.Escape(num.Groups["base"].Value) + @"\.(\d{3})$");
        }
        if (pattern == null)
        {
            return null;
        }
        var have = Directory.EnumerateFiles(dir).Select(f => pattern.Match(Path.GetFileName(f))).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
        if (have.Count == 0)
        {
            return null;
        }
        var gap = Enumerable.Range(1, have.Max()).FirstOrDefault(n => !have.Contains(n));
        return gap > 0 ? gap.ToString() : null;
    }

    private static bool IsDiskFull(Exception e) =>
        e is IOException io && (io.HResult & 0xFFFF) is 28 or 112 or 39;  // ENOSPC, ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    private static void UnpackManaged(string first, string dest)
    {
        var full = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var options = new ReaderOptions { ArchiveEncoding = Names };
        IArchive? archive = null;
        try
        {
            var parts = ArchiveFactory.GetFileParts(new FileInfo(first)).ToList();
            archive = ArchiveFactory.OpenArchive(parts.Count > 0 ? parts : [new FileInfo(first)], options);
        }
        catch (Exception e) when (e is ArchiveOperationException or InvalidFormatException or NotSupportedException or InvalidOperationException)
        {
            // Compressed tar (tar.gz, tar.xz...) and single compressed files are read as a stream below.
        }
        if (archive != null)
        {
            using (archive)
            {
                CheckSpace(dest, archive.TotalUncompressedSize, first);
                if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
                {
                    // Solid archives unpack in one pass; going entry by entry would re-read the stream each time.
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                    {
                        Write(reader.Entry, full, first, reader.WriteEntryTo);
                    }
                }
                else
                {
                    foreach (var entry in archive.Entries)
                    {
                        Write(entry, full, first, s =>
                        {
                            using var src = entry.OpenEntryStream();
                            src.CopyTo(s);
                        });
                    }
                }
            }
            return;
        }
        using var stream = File.OpenRead(first);
        using var r = ReaderFactory.OpenReader(stream, options);
        while (r.MoveToNextEntry())
        {
            Write(r.Entry, full, first, r.WriteEntryTo);
        }
    }

    private static void Write(IEntry entry, string full, string archive, Action<Stream> copy)
    {
        if (entry.LinkTarget != null)
        {
            return;  // symlinks and hard links are left out: they could point anywhere
        }
        if (entry.IsEncrypted)
        {
            throw new CryptographicException("encrypted entry");
        }
        var key = entry.Key;
        if (string.IsNullOrEmpty(key))
        {
            // A plain .gz/.xz/.bz2 of one file without a stored name: the archive's name minus that extension.
            key = Path.GetFileNameWithoutExtension(archive);
        }
        var relative = SafeRelative(key) ?? throw new InvalidDataException(
            $"{Path.GetFileName(archive)} has a file that would land outside its folder ({key}). Luma won't install it.");
        if (relative.Length == 0)
        {
            return;
        }
        var target = Path.GetFullPath(Path.Combine(full, relative));
        if (!target.StartsWith(full, PathComparison))
        {
            throw new InvalidDataException($"{Path.GetFileName(archive)} has a file that would land outside its folder ({key}). Luma won't install it.");
        }
        if (entry.IsDirectory)
        {
            Directory.CreateDirectory(target);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            copy(output);
        }
        if (entry.LastModifiedTime is { } when && when.Year > 1980 && when < DateTime.Now.AddDays(2))
        {
            try
            {
                File.SetLastWriteTime(target, when);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // the time is only nice to have
            }
        }
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// An entry's path made safe to join to the target folder: both slash kinds split, leading slashes and
    /// drive letters dropped, names Windows can't hold fixed there. Null when it climbs out with "..".
    /// </summary>
    internal static string? SafeRelative(string key)
    {
        var parts = new List<string>();
        var segments = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var s = segments[i];
            if (i == 0 && s.Length == 2 && s[1] == ':' && char.IsAsciiLetter(s[0]))
            {
                continue;  // "C:" from an archive made on Windows with full paths
            }
            if (s == ".")
            {
                continue;
            }
            if (s == "..")
            {
                return null;
            }
            parts.Add(OperatingSystem.IsWindows() ? WindowsName(s) : s);
        }
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A file name Windows accepts: characters it refuses become "_", trailing dots and spaces go.</summary>
    internal static string WindowsName(string name)
    {
        var b = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            b.Append(c < 32 || "<>:\"|?*".Contains(c) ? '_' : c);
        }
        var fixedName = b.ToString().TrimEnd('.', ' ');
        if (fixedName.Length == 0)
        {
            return "_";
        }
        var stem = fixedName.Split('.')[0];
        return Reserved.Contains(stem) ? "_" + fixedName : fixedName;
    }

    /// <summary>Names in old zips aren't marked UTF-8: try UTF-8, then Shift-JIS (Japanese mods), then the zip default (code page 437).</summary>
    private static readonly ArchiveEncoding Names = new() { CustomDecoder = DecodeName };

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Lazy<Encoding?> ShiftJis = new(() => CodePage(932));
    private static readonly Lazy<Encoding?> Cp437 = new(() => CodePage(437));

    private static Encoding? CodePage(int page)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static string DecodeName(byte[] bytes, int start, int length, EncodingType type)
    {
        if (type == EncodingType.UTF8)
        {
            return Encoding.UTF8.GetString(bytes, start, length);
        }
        try
        {
            return StrictUtf8.GetString(bytes, start, length);
        }
        catch (DecoderFallbackException)
        {
        }
        if (ShiftJis.Value is { } sjis)
        {
            try
            {
                var text = sjis.GetString(bytes, start, length);
                if (text.Any(c => c is >= '぀' and <= 'ヿ' or >= '一' and <= '鿿' or >= '＀' and <= '￯'))
                {
                    return text;
                }
            }
            catch (DecoderFallbackException)
            {
            }
        }
        if (Cp437.Value is { } dos)
        {
            try
            {
                return dos.GetString(bytes, start, length);
            }
            catch (DecoderFallbackException)
            {
            }
        }
        return Encoding.Latin1.GetString(bytes, start, length);
    }

    /// <summary>
    /// Unwraps an archive that is the only thing in <paramref name="dir"/> besides readmes: a download
    /// that is a .zip holding the real .7z.
    /// </summary>
    private static void UnpackWrapped(string dir, int depth)
    {
        if (depth > MaxNesting || Directory.EnumerateDirectories(dir).Any())
        {
            return;
        }
        var files = Directory.GetFiles(dir);
        var firsts = files.Where(f => IsArchive(f) && !IsLaterPart(f)).ToList();
        if (firsts.Count != 1)
        {
            return;
        }
        var inner = firsts[0];
        var parts = Parts(inner).Select(Path.GetFullPath).ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        parts.Add(Path.GetFullPath(inner));
        if (files.Any(f => !parts.Contains(Path.GetFullPath(f)) && !Extras.Contains(Path.GetExtension(f).ToLowerInvariant())))
        {
            return;  // other mod files next to it: the archive is part of the mod
        }
        var tmp = Path.Combine(dir, ".inner-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Unpack(inner, tmp);
            foreach (var p in parts)
            {
                File.Delete(p);
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(tmp))
            {
                var to = Path.Combine(dir, Path.GetFileName(entry));
                if (Directory.Exists(entry))
                {
                    if (Directory.Exists(to))
                    {
                        ProfileFiles.CopyDir(entry, to);
                    }
                    else
                    {
                        Directory.Move(entry, to);
                    }
                }
                else
                {
                    File.Move(entry, to, overwrite: true);
                }
            }
        }
        finally
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
        UnpackWrapped(dir, depth + 1);
    }

    /// <summary>True when a file without an archive name starts like one (zip, 7z, rar, gzip, xz, bzip2, zstd).</summary>
    internal static bool LooksLikeArchive(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            Span<byte> h = stackalloc byte[6];
            var n = s.Read(h);
            return n >= 4 && (
                (h[0] == 'P' && h[1] == 'K' && h[2] is 3 or 5 or 7) ||
                (h[0] == '7' && h[1] == 'z' && h[2] == 0xBC && h[3] == 0xAF) ||
                (h[0] == 'R' && h[1] == 'a' && h[2] == 'r' && h[3] == '!') ||
                (h[0] == 0x1F && h[1] == 0x8B) ||
                (h[0] == 0xFD && h[1] == '7' && h[2] == 'z' && h[3] == 'X') ||
                (h[0] == 'B' && h[1] == 'Z' && h[2] == 'h') ||
                (h[0] == 0x28 && h[1] == 0xB5 && h[2] == 0x2F && h[3] == 0xFD));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool LooksLikeWebPage(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            var buf = new byte[256];
            var n = s.Read(buf);
            var head = Encoding.ASCII.GetString(buf, 0, n).TrimStart('﻿', ' ', '\t', '\r', '\n').ToLowerInvariant();
            return head.StartsWith("<!doctype html", StringComparison.Ordinal) || head.StartsWith("<html", StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CheckSpace(string dest, long needed, string archive)
    {
        if (needed <= 0)
        {
            return;
        }
        long free;
        try
        {
            free = new DriveInfo(Path.GetFullPath(dest)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return;
        }
        if (free > 0 && needed > free)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(archive)} unpacks to {Gb(needed)}, but only {Gb(free)} is free. Make some room and try again.");
        }
    }

    private static string Gb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0.#} MB";

    private static void Clear(string dest)
    {
        try
        {
            foreach (var d in Directory.GetDirectories(dest))
            {
                Directory.Delete(d, recursive: true);
            }
            foreach (var f in Directory.GetFiles(dest))
            {
                File.Delete(f);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    private static void RemoveLinks(string dest)
    {
        // System tools are trusted to stay inside dest, but links pointing anywhere are removed anyway.
        foreach (var f in Directory.EnumerateFileSystemEntries(dest, "*", SearchOption.AllDirectories).ToList())
        {
            var info = new FileInfo(f);
            if (info.LinkTarget != null)
            {
                if (Directory.Exists(f) && (info.Attributes & FileAttributes.Directory) != 0)
                {
                    Directory.Delete(f);
                }
                else
                {
                    File.Delete(f);
                }
            }
        }
    }

    /// <summary>A system unpacker as a last resort (7-Zip, bsdtar or Windows' tar.exe), when one is installed.</summary>
    private static bool RunTool(string archive, string dest, out string? error)
    {
        var tools = OperatingSystem.IsWindows()
            ? new List<(string Exe, string[] Args)>
            {
                (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"), ["x", "-y", "-o" + dest, archive]),
                ("7z", ["x", "-y", "-o" + dest, archive]),
                (Path.Combine(Environment.SystemDirectory, "tar.exe"), ["-xf", archive, "-C", dest]),
            }
            : new List<(string Exe, string[] Args)>
            {
                ("7zz", ["x", "-y", "-o" + dest, archive]),
                ("7z", ["x", "-y", "-o" + dest, archive]),
                ("7za", ["x", "-y", "-o" + dest, archive]),
                ("bsdtar", ["-xf", archive, "-C", dest]),
            };
        error = null;
        foreach (var (exe, args) in tools)
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, CreateNoWindow = true };
            foreach (var a in args)
            {
                psi.ArgumentList.Add(a);
            }
            try
            {
                using var p = Process.Start(psi)!;
                p.StandardInput.Close();  // a password prompt gets end-of-input instead of hanging
                var err = p.StandardError.ReadToEndAsync();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode == 0)
                {
                    return true;
                }
                error = err.Result.Trim();
                Clear(dest);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed; try the next one
            }
        }
        return false;
    }
}
