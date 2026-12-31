using Xunit;

namespace TExplorer.Tests;

public class MyAudioTests
{
    [Fact]
    public void ATrackIsFoundByItsFileOrByItsNameAndLength()
    {
        var mine = new MyAudio();
        mine.Add(7, MyAudio.SongOf("Queen", "One Vision", 310));

        Assert.Equal(7, mine.Find(7, "anything"));
        Assert.Equal(7, mine.Find(99, MyAudio.SongOf("QUEEN", "One vision (Remastered)", 310)));
        Assert.Equal(0, mine.Find(99, MyAudio.SongOf("Queen", "One Vision", 240))); // Another recording.
        mine.Remove(7);
        Assert.Equal(0, mine.Find(7, MyAudio.SongOf("Queen", "One Vision", 310)));
    }

    [Fact]
    public void LongNamesAreCutToWhatTelegramTakes()
    {
        var audio = MyAudio.BuildAdd(5, 100, new string('я', 63) + "😀", new string('b', 80))["audio"]!;
        Assert.Equal(new string('я', 63), (string?)audio["title"]);
        Assert.Equal(64, ((string)audio["performer"]!).Length);
    }
}
