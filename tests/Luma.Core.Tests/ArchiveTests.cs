using System.IO.Compression;
using System.Text;
using Luma.Core.Games;
using Luma.Core.Mods;
using Xunit;

namespace Luma.Core.Tests;

/// <summary>Unpacking with the built-in unpacker: no 7-Zip, bsdtar or unrar needed.</summary>
public sealed class ArchiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-archive-" + Guid.NewGuid().ToString("N")[..8]);

    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "archives");

    public ArchiveTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Fixture(string name) => Path.Combine(Fixtures, name);

    private string Out(string name) => Path.Combine(_dir, name);

    /// <summary>The three files every SharpCompress sample archive holds.</summary>
    private static void AssertSample(string dest)
    {
        Assert.Equal(45056, new FileInfo(Path.Combine(dest, "exe", "test.exe")).Length);
        Assert.Equal(40372, new FileInfo(Path.Combine(dest, "jpg", "test.jpg")).Length);
        Assert.Contains(Directory.GetFiles(dest, "*.txt"), f => Path.GetFileName(f) != "Readme.txt");
    }

    [Theory]
    [InlineData("Rar5.solid.rar")]        // RAR5, solid
    [InlineData("7Zip.BCJ2.7z")]          // 7z with the BCJ2 filter (exe-heavy mods)
    [InlineData("Tar.tar.xz")]
    [InlineData("Tar.tar.zst")]
    public void UnpacksWithoutSystemTools(string name)
    {
        var dest = Out("x");
        Archive.Extract(Fixture(name), dest);
        AssertSample(dest);
    }

    [Theory]
    [InlineData("Rar5.multi.part01.rar")]
    [InlineData("Rar5.multi.part04.rar")]   // any part finds the first
    [InlineData("7Zip.ZSTD.Split.7z.001")]
    [InlineData("7Zip.ZSTD.Split.7z.003")]
    public void SplitArchivesUnpackFromAnyPart(string name)
    {
        var dest = Out("x");
        Archive.Extract(Fixture(name), dest);
        AssertSample(dest);
    }

    [Fact]
    public void LaterPartsAreArchivesButNotListed()
    {
        Assert.True(Archive.IsPickable("Mod.part1.rar"));
        Assert.True(Archive.IsPickable("Mod.part01.rar"));
        Assert.False(Archive.IsPickable("Mod.part02.rar"));
        Assert.True(Archive.IsArchive("Mod.part02.rar"));
        Assert.False(Archive.IsPickable("Mod.r00"));
        Assert.False(Archive.IsPickable("Mod.z01"));
        Assert.True(Archive.IsPickable("Mod.7z.001"));
        Assert.False(Archive.IsPickable("Mod.7z.002"));
        Assert.True(Archive.IsPickable("Mod.tar.gz"));
        Assert.True(Archive.IsPickable("Mod.tar.zst"));
        Assert.False(Archive.IsArchive("Mod.esp"));
        Assert.False(Archive.IsArchive("Mod.pak"));
        Assert.Equal(6, Archive.Parts(Fixture("Rar5.multi.part03.rar")).Count);
    }

    [Fact]
    public void AMissingFirstPartIsExplained()
    {
        var part = Out("Mod.part2.rar");
        File.Copy(Fixture("Rar5.multi.part02.rar"), part);
        var e = Assert.Throws<InvalidDataException>(() => Archive.Extract(part, Out("x")));
        Assert.Contains("Mod.part1.rar", e.Message);
    }

    [Fact]
    public void AMissingMiddlePartIsNamed()
    {
        foreach (var i in new[] { 1, 2, 4, 5, 6 })
        {
            File.Copy(Fixture($"Rar5.multi.part0{i}.rar"), Out($"Mod.part0{i}.rar"));
        }
        var e = Assert.Throws<InvalidDataException>(() => Archive.Extract(Out("Mod.part01.rar"), Out("x")));
        Assert.Contains("part 3", e.Message);
    }

    [Fact]
    public void PasswordProtectedArchivesSaySo()
    {
        var e = Assert.Throws<InvalidDataException>(() => Archive.Extract(Fixture("Rar5.encrypted_filesAndHeader.rar"), Out("x")));
        Assert.Contains("password", e.Message);
    }

    [Fact]
    public void ATruncatedDownloadIsExplained()
    {
        var cut = Out("Cut.7z");
        var bytes = File.ReadAllBytes(Fixture("7Zip.BCJ2.7z"));
        File.WriteAllBytes(cut, bytes[..(bytes.Length / 2)]);
        var e = Assert.Throws<InvalidDataException>(() => Archive.Extract(cut, Out("x")));
        Assert.Contains("Cut.7z", e.Message);
    }

    [Fact]
    public void AWebPageSavedAsAnArchiveIsExplained()
    {
        var page = Out("Mod.zip");
        File.WriteAllText(page, "<!DOCTYPE html><html><body>Please log in</body></html>");
        var e = Assert.Throws<InvalidDataException>(() => Archive.Extract(page, Out("x")));
        Assert.Contains("web page", e.Message);
    }

    [Fact]
    public void AnArchiveWithoutAnArchiveNameIsStillUnpacked()
    {
        var file = Out("download");
        File.Copy(Fixture("Rar5.solid.rar"), file);
        var dest = Out("x");
        Archive.Extract(file, dest);
        AssertSample(dest);
    }

    [Fact]
    public void AWrappedArchiveIsUnwrapped()
    {
        // A download that is a zip holding the real 7z and a readme.
        var outer = Out("Wrapped.zip");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(Fixture("7Zip.BCJ2.7z"), "Real Mod 1.2.7z");
            using var w = new StreamWriter(zip.CreateEntry("Readme.txt").Open());
            w.Write("install with a mod manager");
        }
        var dest = Out("x");
        Archive.Extract(outer, dest);
        AssertSample(dest);
        Assert.True(File.Exists(Path.Combine(dest, "Readme.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "Real Mod 1.2.7z")));
        Assert.Empty(Directory.GetDirectories(dest, ".inner-*"));
    }

    [Fact]
    public void AnArchiveNextToModFilesIsPartOfTheMod()
    {
        var outer = Out("Mod.zip");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(Fixture("7Zip.BCJ2.7z"), "data.7z");
            zip.CreateEntry("Mod.esp").Open().Dispose();
        }
        var dest = Out("x");
        Archive.Extract(outer, dest);
        Assert.True(File.Exists(Path.Combine(dest, "data.7z")));
        Assert.True(File.Exists(Path.Combine(dest, "Mod.esp")));
    }

    [Fact]
    public void JapaneseAndUnicodeNamesSurvive()
    {
        var zipPath = Out("名前.zip");
        // Shift-JIS names without the UTF-8 flag (old Japanese Windows zippers) and a UTF-8 one.
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create, Encoding.GetEncoding(932)))
        {
            zip.CreateEntry("テクスチャ/衣装.dds").Open().Dispose();
        }
        var dest = Out("x");
        Archive.Extract(zipPath, dest);
        Assert.True(File.Exists(Path.Combine(dest, "テクスチャ", "衣装.dds")));

        var utf8 = Out("utf8.zip");
        using (var zip = ZipFile.Open(utf8, ZipArchiveMode.Create))
        {
            zip.CreateEntry("Ünïcödé/Ström.esp").Open().Dispose();
        }
        Archive.Extract(utf8, Out("y"));
        Assert.True(File.Exists(Path.Combine(Out("y"), "Ünïcödé", "Ström.esp")));
    }

    [Fact]
    public void BackslashPathsAndLeadingSlashesLandInside()
    {
        var zipPath = Out("Win.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntry(@"Data\Textures\a.dds").Open().Dispose();
            zip.CreateEntry("/abs/b.txt").Open().Dispose();
        }
        var dest = Out("x");
        Archive.Extract(zipPath, dest);
        Assert.True(File.Exists(Path.Combine(dest, "Data", "Textures", "a.dds")));
        Assert.True(File.Exists(Path.Combine(dest, "abs", "b.txt")));
    }

    [Fact]
    public void WindowsNamesAreMadeValid()
    {
        Assert.Equal("a_b_.txt", Archive.WindowsName("a:b?.txt"));
        Assert.Equal("name", Archive.WindowsName("name. "));
        Assert.Equal("_CON.txt", Archive.WindowsName("CON.txt"));
        Assert.Null(Archive.SafeRelative("a/../../b"));
        Assert.Equal(Path.Combine("x", "y"), Archive.SafeRelative(@"C:\x\.\y"));
    }

    [Fact]
    public void GamesThatLoadZipsGetTheZipAsItIs()
    {
        var profile = new GameProfile { Id = "bb", Name = "BB", ModsPath = "data", KeepArchives = [".zip"] };
        // A download that is the game's own package: its folders inside, so it goes in whole.
        var package = Out("mod_cool.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            zip.CreateEntry("scripts/!mods_preload/mod_cool.nut").Open().Dispose();
        }
        var tmp = Out("t1");
        ModStore.ExtractFor(profile, package, tmp);
        Assert.Equal(["mod_cool.zip"], Directory.GetFiles(tmp).Select(Path.GetFileName));

        // A download holding the package and a readme: unpacked, the inner zip stays a zip.
        var wrapper = Out("wrapper.7z.zip");
        using (var zip = ZipFile.Open(wrapper, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(package, "mod_cool.zip");
            zip.CreateEntry("readme.txt").Open().Dispose();
        }
        tmp = Out("t2");
        ModStore.ExtractFor(profile, wrapper, tmp);
        Assert.True(File.Exists(Path.Combine(tmp, "mod_cool.zip")));
        Assert.False(Directory.Exists(Path.Combine(tmp, "scripts")));
    }

    [Fact]
    public void ProfilesThatLoadArchivesSayWhich()
    {
        var bb = GameCatalog.Load().Games.First(p => p.Id == "battlebrothers");
        Assert.Contains(".zip", bb.KeepArchives);
        var ets2 = GameCatalog.Load().Games.First(p => p.Id == "eurotrucksimulator2");
        Assert.Contains(".scs", ets2.KeepArchives);
    }
}
