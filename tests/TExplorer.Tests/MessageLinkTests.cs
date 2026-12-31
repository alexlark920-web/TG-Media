using Xunit;

namespace TExplorer.Tests;

public class MessageLinkTests
{
    [Theory]
    [InlineData("https://t.me/c/1234567/89", "tg://privatepost?channel=1234567&post=89")]
    [InlineData("https://t.me/c/1234567/7/89", "tg://privatepost?channel=1234567&post=89&thread=7")]
    [InlineData("https://t.me/some_channel/89", "tg://resolve?domain=some_channel&post=89")]
    [InlineData("https://t.me/some_channel/89?single", "tg://resolve?domain=some_channel&post=89")]
    [InlineData("https://t.me/group/7/89", "tg://resolve?domain=group&post=89&thread=7")]
    [InlineData("https://example.com/c/1/2", null)]
    [InlineData("http://t.me/name/2", null)]
    [InlineData("https://t.me/name", null)]
    [InlineData("https://t.me/name/x", null)]
    [InlineData("https://t.me/na%26me/2", null)]
    public void OnlyKnownLinksGoToTheApp(string link, string? expected) => Assert.Equal(expected, MessageLinks.ForApp(link)?.OriginalString);

    [Theory]
    [InlineData(-1001234567890, true)]
    [InlineData(-1234567890, false)] // A small group.
    [InlineData(1234567890, false)]
    [InlineData(-2001234567890, false)] // A secret chat.
    public void OnlyLargeGroupsAndChannelsHaveLinks(long chatId, bool expected) => Assert.Equal(expected, MessageLinks.IsSupergroupId(chatId));
}
