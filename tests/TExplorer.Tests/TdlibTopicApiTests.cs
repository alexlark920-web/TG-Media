using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace TExplorer.Tests;

public sealed class TdlibTopicApiTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void ParsesTopicsAndSkipsEntriesWithoutId()
    {
        var topics = TdlibTopicApi.ParseForumTopics(-100, Json("""
            {"@type":"forumTopics","topics":[
              {"info":{"forum_topic_id":7,"name":"Документы","icon":{"color":255}}},
              {"info":{"name":"no id"}},
              {"info":{"forum_topic_id":9}}
            ]}
            """));

        Assert.Equal(
            [new TelegramForumTopic(-100, 7, "Документы", 255), new TelegramForumTopic(-100, 9, "Топик #9", 0)],
            topics);
    }

    [Fact]
    public void ReadsTopicOnlyFromForumMessages()
    {
        Assert.Equal(7, TdlibTopicApi.ReadForumTopicId(Json("""{"topic_id":{"@type":"messageTopicForum","forum_topic_id":7}}""")));
        Assert.Equal(0, TdlibTopicApi.ReadForumTopicId(Json("""{"topic_id":{"@type":"messageTopicThread","message_thread_id":7}}""")));
        Assert.Equal(0, TdlibTopicApi.ReadForumTopicId(Json("""{"id":1}""")));
    }

    [Fact]
    public void SearchIsScopedToTopicOnlyWhenOneIsGiven()
    {
        Assert.Null(Search(0)["topic_id"]);
        Assert.Equal("messageTopicForum", (string?)Search(7)["topic_id"]!["@type"]);
        Assert.Equal(7, (int)Search(7)["topic_id"]!["forum_topic_id"]!);
    }

    /// <summary>
    /// Asks the real tdjson.dll whether it knows every field we send. An unknown field is ignored, a known one
    /// rejects a value of the wrong type. No TDLib parameters are sent, so no database, network or account is used.
    /// </summary>
    [Fact]
    public async Task EveryRequestFieldExistsInTheBundledTdlib()
    {
        await using var client = new TdJsonClient();
        client.Start();

        await AssertFieldsKnown(client, "getForumTopics", TdlibTopicApi.BuildGetForumTopics(-100));
        await AssertFieldsKnown(client, "searchChatMessages", Search(7));
        await AssertFieldsKnown(client, "searchMessages", TdlibTopicApi.BuildSearchMessages("a", "", new JsonObject { ["@type"] = "searchMessagesFilterEmpty" }));

        var badTopic = Search(7);
        badTopic["topic_id"]!["forum_topic_id"] = new JsonArray();
        Assert.NotEqual(await ErrorOf(client, "searchChatMessages", Search(7)), await ErrorOf(client, "searchChatMessages", badTopic));

        // Control: the old field name really is ignored, so this test can tell the difference.
        var stale = TdlibTopicApi.BuildGetForumTopics(-100);
        stale["offset_message_thread_id"] = new JsonArray();
        Assert.Equal(await ErrorOf(client, "getForumTopics", TdlibTopicApi.BuildGetForumTopics(-100)), await ErrorOf(client, "getForumTopics", stale));
    }

    [Theory]
    [InlineData("", "", 2)] // Nothing at first: asked again.
    [InlineData("", "more", 1)] // Empty, but there is a next page.
    [InlineData("page2", "", 1)] // The end of the results.
    public async Task AnEmptyFirstPageIsAskedForTwice(string offset, string next, int asked)
    {
        var count = 0;
        Task<string> Ask() => Task.FromResult(++count == 1
            ? $$"""{"@type":"foundMessages","messages":[],"next_offset":"{{next}}"}"""
            : """{"@type":"foundMessages","messages":[{"id":1}],"next_offset":""}""");

        var answer = await TdlibTopicApi.FirstPageTwiceIfEmptyAsync(offset, Ask, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal(asked, count);
        Assert.Equal(asked == 2, answer.Contains("\"id\":1"));
    }

    [Theory]
    [InlineData("""{"@type":"foundMessages","messages":[{"id":1}],"next_offset":""}""")]
    [InlineData("""{"@type":"error","code":400,"message":"x"}""")]
    public async Task AnAnswerWithMessagesOrAnErrorIsNotAskedForTwice(string answer)
    {
        var count = 0;
        await TdlibTopicApi.FirstPageTwiceIfEmptyAsync("", () => { count++; return Task.FromResult(answer); }, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(1, count);
    }

    private static JsonObject Search(int topicId) => TdlibTopicApi.BuildSearchChatMessages(
        -100, topicId, 0, "", new JsonObject { ["@type"] = "searchMessagesFilterDocument" });

    internal static async Task AssertFieldsKnown(TdJsonClient client, string method, JsonObject request)
    {
        var baseline = await ErrorOf(client, method, request);
        foreach (var field in request.Select(p => p.Key).ToList())
        {
            var broken = (JsonObject)request.DeepClone();
            broken[field] = request[field] is JsonArray ? new JsonObject() : new JsonArray();
            Assert.True(baseline != await ErrorOf(client, method, broken), $"TDLib ignores {method}.{field}");
        }
    }

    internal static async Task<string> ErrorOf(TdJsonClient client, string method, JsonObject request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var root = Json(await client.SendAsync(method, request, timeout.Token));
        Assert.Equal("error", root.GetProperty("@type").GetString());
        return root.GetProperty("message").GetString()!;
    }
}
