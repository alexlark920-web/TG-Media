using Xunit;

namespace TExplorer.Tests;

public sealed class SignOutTests : IDisposable
{
    private const string Ok = """{"@type":"ok"}""";
    private readonly string _dir = Directory.CreateTempSubdirectory("texplorer-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeClient(string? answer, params string[] states) : ITdClient
    {
        public List<string> Sent { get; } = [];
        public event Action<string>? UpdateReceived;
        public void Start() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public async Task<string> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Sent.Add(method);
            await Task.Yield();
            foreach (var state in states)
                UpdateReceived?.Invoke($$$"""{"@type":"updateAuthorizationState","authorization_state":{"@type":"{{{state}}}"}}""");
            if (answer is null)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return answer!;
        }
    }

    private static Task<SignOutResult> Run(FakeClient client) => TdlibSignOut.RunAsync(client, TimeSpan.FromMilliseconds(300));

    [Fact]
    public async Task DoneOnlyWhenTdlibHasClosed()
    {
        var client = new FakeClient(Ok, "authorizationStateLoggingOut", "authorizationStateClosed");
        Assert.Equal(SignOutResult.Done, await Run(client));
        Assert.Equal(["logOut"], client.Sent);
        Assert.Equal(SignOutResult.Done, await Run(new FakeClient(null, "authorizationStateClosed")));
    }

    [Fact]
    public async Task AcceptedButNotFinishedIsNotCalledDone()
    {
        Assert.Equal(SignOutResult.Unconfirmed, await Run(new FakeClient(Ok, "authorizationStateLoggingOut")));
        Assert.Equal(SignOutResult.Unconfirmed, await Run(new FakeClient(null)));
    }

    [Fact]
    public async Task ErrorMeansStillSignedIn() =>
        Assert.Equal(SignOutResult.Refused, await Run(new FakeClient("""{"@type":"error","code":400,"message":"x"}""")));

    [Fact]
    public void SigningOutKeepsKeysAndLook()
    {
        var vm = new MainViewModel(_dir);
        vm.SaveCredentials(1, "test");
        vm.SaveTheme(AppTheme.Dark);
        var file = Path.Combine(_dir, "tdlib", "files", "документы", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "x");

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(vm.DeleteTelegramFiles());
        Assert.True(vm.DeleteTelegramFiles());
        Assert.False(File.Exists(file));
        Assert.True(vm.HasSavedCredentials());
        Assert.Equal(AppTheme.Dark, vm.Theme);
    }
}
