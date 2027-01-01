using Xunit;

namespace TExplorer.Tests;

public class AppKeysTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tg-media-keys-" + Guid.NewGuid().ToString("N"));
    private static readonly string Hash = new('a', 32), OwnHash = new('b', 32);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void OnlyWholeKeysCount()
    {
        Assert.Equal(new TelegramCredentials(5, Hash), AppKeys.Parse(" 5 ", Hash + " "));
        Assert.Null(AppKeys.Parse("", ""));
        Assert.Null(AppKeys.Parse(null, Hash));
        Assert.Null(AppKeys.Parse("0", Hash));
        Assert.Null(AppKeys.Parse("5", "your_hash"));
    }

    [Fact]
    public void OwnKeysGoBeforeThoseOfTheProgramUntilForgotten()
    {
        var storage = new MainViewModel(_folder, new(5, Hash));
        Assert.Equal(5, storage.ReadCredentials()!.ApiId);
        storage.SaveCredentials(7, OwnHash);
        Assert.Equal(7, storage.ReadCredentials()!.ApiId);
        storage.ForgetSavedCredentials();
        Assert.Equal(5, storage.ReadCredentials()!.ApiId);
    }

    [Fact]
    public void TheProgramConnectsByItselfOnlyAfterASignIn()
    {
        var storage = new MainViewModel(_folder, new(5, Hash));
        Assert.True(storage.HasCredentials());
        Assert.False(storage.HasSession());
        storage.GetOrCreateDatabaseKey();
        Assert.True(storage.HasSession());
        Assert.False(new MainViewModel(_folder).HasCredentials());
    }

    [Fact]
    public void DamagedOwnKeysDoNotKeepOutThoseOfTheProgram()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "credentials.dat"), "broken");
        Assert.Equal(5, new MainViewModel(_folder, new(5, Hash)).ReadCredentials()!.ApiId);
        Assert.ThrowsAny<Exception>(() => new MainViewModel(_folder).ReadCredentials());
    }
}
