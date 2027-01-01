using System.Text.Json;
using Xunit;

namespace TExplorer.Tests;

public class SavedTagsTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private const string Two = """[{"type":{"@type":"reactionTypeEmoji","emoji":"👍"},"is_chosen":true},{"type":{"@type":"reactionTypeCustomEmoji","custom_emoji_id":"5368324170671202286"}},{"type":{"@type":"reactionTypePaid"}}]""";

    [Fact]
    public void TagsOfAMessageAreReadAndReactionsAreNot()
    {
        Assert.Equal([new SavedTag("👍"), new SavedTag("", "5368324170671202286")], SavedTags.ReadOf(Json($$$"""{"interaction_info":{"reactions":{"are_tags":true,"reactions":{{{Two}}} } } }""")));
        Assert.Empty(SavedTags.ReadOf(Json($$$"""{"interaction_info":{"reactions":{"are_tags":false,"reactions":{{{Two}}} } } }""")));
        Assert.Empty(SavedTags.ReadOf(Json("""{"interaction_info":null}""")));
        Assert.Empty(SavedTags.ReadOf(Json("""{"interaction_info":{"reactions":null}}""")));
        Assert.Empty(SavedTags.ReadOf(Json("{}")));
    }

    [Fact]
    public void OnlyTagsThatCanBeSetAreOffered()
    {
        const string lists = """
            "top_reactions":[{"type":{"emoji":"👍"},"needs_premium":false},{"type":{"emoji":"🔥"},"needs_premium":true}],
            "recent_reactions":[],"popular_reactions":[{"type":{"emoji":"👍"},"needs_premium":false},{"type":{"emoji":"❤"},"needs_premium":false}]
            """;
        Assert.Equal([new SavedTag("👍"), new SavedTag("❤")], SavedTags.ReadAvailable(Json($$$"""{"are_tags":true,{{{lists}}}}""")));
        Assert.Empty(SavedTags.ReadAvailable(Json($$$"""{"are_tags":false,{{{lists}}}}"""))); // These would be reactions.
    }

    [Fact]
    public void UsedTagsHaveNamesAndTheUnusedAreLeftOut()
    {
        var used = SavedTags.ReadUsed(Json("""{"tags":[{"tag":{"emoji":"👍"},"label":"работа","count":3},{"tag":{"emoji":"🔥"},"label":"потом","count":0}]}"""));
        Assert.Equal([new SavedTagUse(new("👍"), "работа", 3)], used);
    }

    [Fact]
    public void TheRowBeginsWithTheTagsOfTheFileThenTheMostUsed()
    {
        SavedTag a = new("a"), b = new("b"), c = new("c"), d = new("d");
        Assert.Equal([d, c, b], SavedTags.Row([d], [new(b, "", 1), new(c, "", 5)], [a, b, c, d], 3));
    }

    [Fact]
    public void RequestsFollowTheSchema()
    {
        var (add, added) = SavedTags.BuildSet(1, 2, new("👍"), isOn: true);
        Assert.Equal("addMessageReaction", add);
        Assert.Equal("""{"chat_id":1,"message_id":2,"reaction_type":{"@type":"reactionTypeCustomEmoji","custom_emoji_id":"7"}}""", SavedTags.BuildSet(1, 2, new("", "7"), isOn: false).Request.ToJsonString());
        Assert.Equal("👍", (string?)added["reaction_type"]!["emoji"]);
        Assert.False((bool)added["update_recent_reactions"]!);
        var search = SavedTags.BuildSearch(new("👍"), null, 9);
        Assert.Equal(["saved_messages_topic_id", "tag", "query", "from_message_id", "offset", "limit"], search.Select(p => p.Key));
    }
}
