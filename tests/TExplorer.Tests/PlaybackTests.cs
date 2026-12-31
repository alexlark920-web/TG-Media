using Xunit;

namespace TExplorer.Tests;

public class PlaybackTests
{
    private static PlayQueue<string, string> Queue(string tracks, int index = 0, bool shuffle = false)
    {
        var queue = new PlayQueue<string, string>(t => t, new Random(3));
        queue.SetShuffle(shuffle);
        queue.Start(tracks.Split(' '), index);
        return queue;
    }

    private static string Play(PlayQueue<string, string> queue, int count)
    {
        var heard = new List<string>();
        for (var i = 0; i < count && queue.Next() >= 0; i++)
            heard.Add(queue.Current!);
        return string.Join(" ", heard);
    }

    [Fact]
    public void WhatWasAskedForComesFirstAndTheListGoesOnAfterIt()
    {
        var queue = Queue("a b c d");
        queue.Want(["x"], isNext: false);
        queue.Want(["y"], isNext: false);
        queue.Want(["z"], isNext: true);

        Assert.Equal((true, "z"), queue.NextTrack);
        Assert.Equal("z x y b c", Play(queue, 5));
    }

    [Fact]
    public void BackFromAnAskedForTrackIsTheTrackBeforeIt()
    {
        var queue = Queue("a b c", 1);
        queue.Want(["x"], isNext: true);
        queue.Next();
        Assert.True(queue.IsGuest);
        Assert.Equal(1, queue.PeekPrevious());
        queue.Previous();
        Assert.Equal(("b", false), (queue.Current, queue.IsGuest));
        queue.Previous();
        Assert.Equal("a", queue.Current);
    }

    [Fact]
    public void AskingTwiceDoesNotPlayTwice()
    {
        var queue = Queue("a b");
        queue.Want(["x", "y"], isNext: false);
        queue.Want(["y"], isNext: true);
        Assert.Equal(["y", "x"], queue.Wanted);
        queue.Unwant("y");
        Assert.Equal("x b", Play(queue, 2));
    }

    [Fact]
    public void AnAskedForTrackIsPlayedAfterTheLastOneToo()
    {
        var queue = Queue("a b", 1);
        queue.Repeat = RepeatMode.Off;
        queue.Want(["x"], isNext: true);
        Assert.True(queue.NextTrack.Exists);
        Assert.Equal("x", Play(queue, 5));
        Assert.Equal("x", queue.Current); // The end of the queue is no reason to jump back.
    }

    [Fact]
    public void RepeatOfOneTrackRepeatsTheAskedForOne()
    {
        var queue = Queue("a b");
        queue.Repeat = RepeatMode.One;
        queue.Want(["x"], isNext: true);
        queue.Next();
        queue.Next(ended: true);
        Assert.Equal("x", queue.Current);
        queue.Next();
        Assert.Equal("b", queue.Current);
    }

    [Fact]
    public void ALoadingPageDoesNotDisturbAnAskedForTrack()
    {
        var queue = Queue("a b");
        queue.Want(["x", "y"], isNext: true);
        queue.Next();
        Assert.True(queue.Update(["a", "b", "c"]));
        Assert.Equal("x", queue.Current);
        Assert.Equal("y b c", Play(queue, 3));
    }

    [Fact]
    public void AnotherListLeavesWhatWasAskedFor()
    {
        var queue = Queue("a b");
        queue.Want(["x"], isNext: true);
        queue.Start(["k", "l"], 0);
        Assert.Equal("k", queue.Current);
        Assert.Equal("x l", Play(queue, 2));
        queue.Want(["x"], isNext: true);
        queue.Clear();
        Assert.Empty(queue.Wanted);
    }

    [Fact]
    public void AShuffledQueueGoesOnInTheSameOrder()
    {
        var queue = Queue("a b c d e f g h", 2, shuffle: true);
        queue.Next();
        var (tracks, index) = queue.Around(20, 150);
        var upcoming = queue.Upcoming(10).Select(u => u.Track).ToList();

        var again = new PlayQueue<string, string>(t => t, new Random(9));
        again.Restore(tracks, index, shuffle: true, ["x"]);
        Assert.Equal(queue.Current, again.Current);
        Assert.True(again.Shuffle);
        Assert.Equal(upcoming.Prepend("x"), Play(again, 7).Split(' '));
    }

    [Fact]
    public void TheAskedForTrackThatPlaysIsKeptInItsPlace()
    {
        var queue = Queue("a b c d", 1);
        queue.Want(["x"], isNext: true);
        queue.Next();
        Assert.Equal((["b", "x", "c"], 1), queue.Around(0, 1), new Same());
    }

    private sealed class Same : IEqualityComparer<(List<string>, int)>
    {
        public bool Equals((List<string>, int) a, (List<string>, int) b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2;
        public int GetHashCode((List<string>, int) value) => value.Item2;
    }

    [Fact]
    public void ThePlaceIsRememberedInAFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"playback-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(SavedPlayback.Load(path));
            new SavedPlayback("-100:0", [new(-100, 5), new(0, 7, "queen|one|200")], 1, 63.5, true, RepeatMode.Off, new(-100, 0, "q", 4), [new(-200, 9)]).Save(path);
            var saved = SavedPlayback.Load(path)!;
            Assert.Equal(("-100:0", 1, 63.5, true, RepeatMode.Off), (saved.Source, saved.Index, saved.Seconds, saved.Shuffle, saved.Repeat));
            Assert.Equal(new QueueTail(-100, 0, "q", 4), saved.Tail);
            Assert.Equal("queen|one|200", saved.Tracks[1].Song);
            Assert.Equal(new SavedTrack(-200, 9), Assert.Single(saved.Wanted!));

            File.WriteAllText(path, """{"tracks":[{"chatId":1,"messageId":2}],"index":5}""");
            Assert.Null(SavedPlayback.Load(path));
            File.WriteAllText(path, "{");
            Assert.Null(SavedPlayback.Load(path));
            SavedPlayback.Forget(path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MessagesAreAskedForByChatAndInParts()
    {
        var saved = new SavedPlayback(null, [.. Enumerable.Range(1, 150).Select(i => new SavedTrack(-1, i)), new(-2, 1), new(0, 3, "s")], 0, 0, Wanted: [new(-1, 5), new(-3, 1)]);
        Assert.Equal([(-1L, 100), (-1L, 50), (-2L, 1), (-3L, 1)], saved.Requests().Select(r => (r.ChatId, r.Messages.Count)));
    }

    [Fact]
    public void ADeletedTrackGivesWayToTheNextOne()
    {
        var saved = new SavedPlayback(null, [new(1, 1), new(1, 2), new(1, 3), new(1, 4)], 2, 40);
        string? Find(SavedTrack track, params long[] gone) => gone.Contains(track.MessageId) ? null : $"t{track.MessageId}";

        var all = saved.Rebuild(t => Find(t, 1));
        Assert.Equal((1, 40d), (all.Index, all.Seconds));
        var next = saved.Rebuild(t => Find(t, 3));
        Assert.Equal(("t4", 0d), (next.Tracks[next.Index], next.Seconds));
        var last = saved.Rebuild(t => Find(t, 3, 4));
        Assert.Equal(("t2", 0d), (last.Tracks[last.Index], last.Seconds));
        Assert.Empty(saved.Rebuild(t => Find(t, 1, 2, 3, 4)).Tracks);
    }
}
