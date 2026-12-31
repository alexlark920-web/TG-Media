using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace TExplorer.Tests;

public sealed class FileActionTests
{
    private const DeleteRights Both = DeleteRights.OnlyForSelf | DeleteRights.ForEveryone;

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void DeletingNeverReachesOthersUnlessAskedOrUnavoidable()
    {
        var plan = new DeletePlan<string>(
            [("mine", DeleteRights.OnlyForSelf), ("chat", Both), ("channel", DeleteRights.ForEveryone), ("locked", DeleteRights.None)]);

        Assert.Equal(1, plan.LockedCount);
        Assert.Equal(3, plan.DeletableCount);
        Assert.Equal(1, plan.AlwaysForEveryoneCount);
        Assert.True(plan.CanChoose);
        Assert.Equal([("mine", false), ("chat", false), ("channel", true)], plan.Resolve(forEveryone: false));
        Assert.Equal([("mine", false), ("chat", true), ("channel", true)], plan.Resolve(forEveryone: true));
    }

    [Fact]
    public void ThereIsNoChoiceWhenEveryFileHasOneWay() =>
        Assert.False(new DeletePlan<int>([(1, DeleteRights.OnlyForSelf), (2, DeleteRights.ForEveryone)]).CanChoose);

    [Theory]
    [InlineData("""{"can_be_deleted_only_for_self":true,"can_be_deleted_for_all_users":true}""", 3)]
    [InlineData("""{"can_be_deleted_only_for_self":false,"can_be_deleted_for_all_users":true}""", 2)]
    [InlineData("""{"can_be_deleted_only_for_self":true}""", 1)]
    [InlineData("""{"@type":"error","code":400}""", 0)]
    public void ReadsDeleteRights(string json, int expected) =>
        Assert.Equal((DeleteRights)expected, TdlibMessageApi.ParseDeleteRights(Json(json)));

    [Fact]
    public void ReadsAcceptedFile()
    {
        var message = Json("""{"@type":"message","id":77,"chat_id":-100,"content":{"@type":"messageDocument","document":{"document":{"id":5}}}}""");

        Assert.Equal(new PendingMessage(-100, 77, 5), TdlibMessageApi.ParseSentFile(message));
        Assert.Null(TdlibMessageApi.ParseSentFile(Json("""{"@type":"ok"}""")));

        var photo = Json("""{"id":78,"chat_id":-100,"content":{"@type":"messagePhoto","photo":{"sizes":[{"photo":{"id":6}},{"photo":{"id":7}}]}}}""");
        Assert.Equal(new PendingMessage(-100, 78, 7), TdlibMessageApi.ParseSentFile(photo));
    }

    [Theory]
    [InlineData("Have no write access to the chat", "нет права")]
    [InlineData("CHAT_WRITE_FORBIDDEN", "нет права")]
    [InlineData("File is too big", "слишком большой")]
    [InlineData("File must be non-empty", "пустой")]
    [InlineData("C:\\Users\\someone\\secret.txt", "Telegram не принял файл")]
    [InlineData(null, "Telegram не принял файл")]
    public void ExplainsSendErrorsWithoutTheOriginalText(string? message, string expected) =>
        Assert.Contains(expected, TdlibMessageApi.DescribeSendError(message));

    [Fact]
    public void NamesOfOneGroupNeverCollide() => Assert.Equal(
        ["a.jpg", "A (1).jpg", "a (1) (1).jpg", "a (2).jpg", "отчёт"],
        FileNames.MakeUnique(["a.jpg", "A.jpg", "a (1).jpg", "a.jpg", "отчёт"]));

    [Fact]
    public void DropListHasTheLayoutWindowsExpects()
    {
        var data = FileClipboard.BuildDropList(["C:\\a b.txt", "D:\\отчёт.pdf"]);

        Assert.Equal(20, BitConverter.ToInt32(data, 0));
        Assert.Equal(1, BitConverter.ToInt32(data, 16));
        Assert.Equal("C:\\a b.txt\0D:\\отчёт.pdf\0\0", System.Text.Encoding.Unicode.GetString(data, 20, data.Length - 20));
    }

    /// <summary>Same check as for topics: the real tdjson.dll must know every field, including the nested ones.</summary>
    [Fact]
    public async Task EverySendAndDeleteFieldExistsInTheBundledTdlib()
    {
        await using var client = new TdJsonClient();
        client.Start();

        await AssertEveryFieldKnown(client, "sendMessage", TdlibMessageApi.BuildSendFile(-100, 7, "C:\\a.txt"));
        await AssertEveryFieldKnown(client, "sendMessage", TdlibMessageApi.BuildSendPhoto(-100, 7, "C:\\a.jpg", 640, 480));
        var track = new BotTrack(5, "a", "", "", 0, "");
        await AssertEveryFieldKnown(client, "searchMessages", Radio.BuildFindMusic(""));
        await AssertEveryFieldKnown(client, "getUserProfileAudios", MyAudio.BuildList(1, 0));
        await AssertEveryFieldKnown(client, "addProfileAudio", MyAudio.BuildAdd(1, 100, "Title", "Performer"));
        await AssertEveryFieldKnown(client, "removeProfileAudio", MyAudio.BuildRemove(1));
        await AssertEveryFieldKnown(client, "createNewSupergroupChat", NewChannels.BuildCreate("Name"));
        await AssertEveryFieldKnown(client, "getChatSimilarChats", Radio.BuildSimilar(-100));
        await AssertEveryFieldKnown(client, "searchPublicChats", Radio.BuildFindPublic("Queen music"));
        await AssertEveryFieldKnown(client, "searchPublicChat", MusicBots.BuildFind("some_bot"));
        await AssertEveryFieldKnown(client, "getInlineQueryResults", MusicBots.BuildSearch(7, -100, "queen", ""));
        await AssertEveryFieldKnown(client, "sendInlineQueryResultMessage", MusicBots.BuildSend(-100, 7, track));
        await AssertEveryFieldKnown(client, "forwardMessages", TdlibMessageApi.BuildForward(-100, [5, 6], -200, 7, asCopy: true));
        await AssertEveryFieldKnown(client, "getMessage", TdlibMessageApi.BuildGetMessage(1, 2));
        await AssertEveryFieldKnown(client, "getMessages", TdlibMessageApi.BuildGetMessages(1, [2, 3]));
        await AssertEveryFieldKnown(client, "getMessageLink", MessageLinks.BuildGet(-100, 2));
        await AssertEveryFieldKnown(client, "getChatSponsoredMessages", Ads.BuildGet(-100));
        await AssertEveryFieldKnown(client, "getVideoMessageAdvertisements", Ads.BuildGetForVideo(-100, 2));
        await AssertEveryFieldKnown(client, "getSearchSponsoredChats", Ads.BuildFind("queen"));
        foreach (var source in Enum.GetValues<AdSource>())
        {
            var ad = new Ad(source, -100, 5, false, true, "", [], "", "", "", "");
            foreach (var (method, request) in new[] { Ads.BuildView(ad), Ads.BuildClick(ad, true, false), Ads.BuildReport(ad, "YQ==") })
                await AssertEveryFieldKnown(client, method, request);
        }
        await AssertEveryFieldKnown(client, "optimizeStorage", CacheCleaning.BuildOptimizeStorage());
        await AssertEveryFieldKnown(client, "getUser", TdlibChatApi.BuildGetUser(5));
        await AssertEveryFieldKnown(client, "getMessageProperties", TdlibMessageApi.BuildGetMessageProperties(-100, 5));
        await AssertEveryFieldKnown(client, "deleteMessages", TdlibMessageApi.BuildDeleteMessages(-100, [5], true));
    }

    /// <summary>Before signing in TDLib holds this request back, but a method it does not know is refused at once.</summary>
    [Fact]
    public async Task SizeRequestExistsInTheBundledTdlib()
    {
        await using var client = new TdJsonClient();
        client.Start();

        Assert.NotEmpty(await ErrorOf(client, "getStorageStatisticsFaster", []));
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync("getStorageStatisticsFast", new JsonObject(), patience.Token));
    }

    private static async Task AssertEveryFieldKnown(TdJsonClient client, string method, JsonObject request)
    {
        var accepted = await ErrorOf(client, method, request);
        foreach (var path in FieldPaths(request))
        {
            var broken = (JsonObject)request.DeepClone();
            JsonNode owner = broken;
            foreach (var step in path[..^1])
                owner = owner[step]!;
            // An object where an array is expected, an array everywhere else: always the wrong type.
            owner[path[^1]] = owner[path[^1]] is JsonArray ? new JsonObject() : new JsonArray();
            Assert.True(accepted != await ErrorOf(client, method, broken), $"TDLib ignores {method}.{string.Join('.', path)}");
        }
    }

    private static IEnumerable<string[]> FieldPaths(JsonObject node)
    {
        foreach (var (name, value) in node)
        {
            if (name == "@type")
                continue;
            yield return [name];
            if (value is not JsonObject child)
                continue;
            foreach (var path in FieldPaths(child))
                yield return [name, .. path];
        }
    }

    private static async Task<string> ErrorOf(TdJsonClient client, string method, JsonObject request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var root = Json(await client.SendAsync(method, request, timeout.Token));
        Assert.Equal("error", root.GetProperty("@type").GetString());
        return root.GetProperty("message").GetString()!;
    }
}
