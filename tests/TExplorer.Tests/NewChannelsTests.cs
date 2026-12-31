using Xunit;

namespace TExplorer.Tests;

public class NewChannelsTests
{
    [Fact]
    public void NamesAreReadLineByLine()
    {
        Assert.Equal(["Рок", "Джаз и блюз", "Фото 2026"], NewChannels.Names(" Рок \r\r\nДжаз и блюз\rрок\n\nФото 2026 "));
        Assert.Empty(NewChannels.Names(" \r\n "));
    }

    [Fact]
    public void NamesThatTelegramRefusesAreReported()
    {
        Assert.Empty(NewChannels.Problem([new string('я', 128)]));
        Assert.Contains("128", NewChannels.Problem(["Рок", new string('я', 129)]));
        Assert.Empty(NewChannels.Problem(Enumerable.Range(0, 20).Select(i => $"{i}").ToList()));
        Assert.Contains("21", NewChannels.Problem(Enumerable.Range(0, 21).Select(i => $"{i}").ToList()));
    }

    [Theory]
    [InlineData("Too Many Requests", 45, "45 сек")]
    [InlineData("Too Many Requests", 61, "2 мин")]
    [InlineData("Too Many Requests", 7200, "2 ч")]
    [InlineData("CHANNELS_TOO_MUCH", 0, "предельное число")]
    [InlineData("USER_RESTRICTED", 0, "ограничил")]
    [InlineData("Other", 0, "не создал")]
    public void ARefusalIsExplained(string message, int wait, string expected) =>
        Assert.Contains(expected, NewChannels.DescribeError(message, wait));
}
