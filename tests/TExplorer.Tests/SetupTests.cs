using System.IO.Compression;
using TExplorer.Setup;
using Xunit;

namespace TExplorer.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("texplorer-установка ").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);

    private string BuildSetup(string version, params string[] extra)
    {
        var app = Directory.CreateDirectory(At("app" + version)).FullName;
        File.WriteAllText(Path.Combine(app, InstalledFiles.App), version);
        foreach (var name in extra)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(app, name))!);
            File.WriteAllText(Path.Combine(app, name), version);
        }
        ZipFile.CreateFromDirectory(app, At(version + ".zip"));
        File.WriteAllText(At("program.exe"), "program");
        Package.Append(At("program.exe"), At(version + ".zip"), At($"setup{version}.exe"));
        return At($"setup{version}.exe");
    }

    private void Install(string setup, string target)
    {
        using var file = File.OpenRead(setup);
        var (start, length) = Package.Find(file)!.Value;
        InstalledFiles.Unpack(new Slice(file, start, length), target + ".new", setup, _ => { });
        InstalledFiles.Swap(target + ".new", target);
    }

    [Fact]
    public void AnUpdateReplacesTheProgramAndKeepsForeignFiles()
    {
        var target = At("Мои программы", "TG-Media");
        Install(BuildSetup("1", "old.dll", @"lang\ru.dll"), target);
        Assert.Equal("program", File.ReadAllText(Path.Combine(target, InstalledFiles.Uninstaller)));
        File.WriteAllText(Path.Combine(target, "заметка.txt"), "моё");

        Install(BuildSetup("2", @"lang\ru.dll"), target);
        Assert.Equal("2", File.ReadAllText(Path.Combine(target, InstalledFiles.App)));
        Assert.Equal("2", File.ReadAllText(Path.Combine(target, "lang", "ru.dll")));
        Assert.False(File.Exists(Path.Combine(target, "old.dll")));
        Assert.Equal("моё", File.ReadAllText(Path.Combine(target, "заметка.txt")));
        Assert.Equal([target], Directory.GetDirectories(At("Мои программы")));

        InstalledFiles.Remove(target);
        Assert.Equal([Path.Combine(target, "заметка.txt")], Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void AFailedUpdateLeavesTheOldVersion()
    {
        var target = At("TG-Media");
        Install(BuildSetup("1"), target);
        Assert.ThrowsAny<IOException>(() => InstalledFiles.Swap(At("missing.new"), target));
        Assert.Equal("1", File.ReadAllText(Path.Combine(target, InstalledFiles.App)));

        using (File.Open(Path.Combine(target, InstalledFiles.App), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Install(BuildSetup("2"), target));
        Assert.Equal("1", File.ReadAllText(Path.Combine(target, InstalledFiles.App)));
    }

    [Fact]
    public void AFolderWithOtherThingsIsNotTakenOver()
    {
        Directory.CreateDirectory(At("docs"));
        File.WriteAllText(At("docs", "a.txt"), "a");
        Assert.Equal(At("docs", "TG-Media"), InstalledFiles.OwnFolder(At("docs")));
        Assert.Equal(At("new"), InstalledFiles.OwnFolder(At("new") + @"\"));
        Assert.Equal(@"C:\TG-Media", InstalledFiles.OwnFolder(@"C:\"));
        InstalledFiles.Remove(At("docs"));
        Assert.True(File.Exists(At("docs", "a.txt")));
    }

    [Fact]
    public void AFileWithoutAPackageIsOnlyTheUninstaller()
    {
        File.WriteAllText(At("plain.exe"), "just a program without anything after it");
        using var file = File.OpenRead(At("plain.exe"));
        Assert.Null(Package.Find(file));
    }

    [Fact]
    public void APackageCannotWriteOutsideItsFolder()
    {
        using (var zip = ZipFile.Open(At("bad.zip"), ZipArchiveMode.Create))
            zip.CreateEntry("../evil.txt");
        using var file = File.OpenRead(At("bad.zip"));
        Assert.Throws<InvalidDataException>(() => InstalledFiles.Unpack(file, At("x"), At("bad.zip"), _ => { }));
        Assert.False(File.Exists(At("evil.txt")));
    }
}
