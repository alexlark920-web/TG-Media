using System.Text.Json;

namespace TExplorer;

// Finds channels with music for the radio. Listens only: nothing is joined, sent or marked as read.
internal sealed partial class TelegramService
{
    private const int OwnChannelPages = 5;
    private const int SimilarSources = 6;

    public async Task<List<RadioChannel>> FindMusicChannelsAsync(IReadOnlySet<long> muted, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        var found = new Dictionary<long, (int Songs, long Newest, long Oldest)>();
        var offset = string.Empty;
        for (var page = 0; page < OwnChannelPages; page++)
        {
            using var answer = JsonDocument.Parse(await SendTdlibAsync("searchMessages", Radio.BuildFindMusic(offset), ct).ConfigureAwait(false));
            if (IsError(answer.RootElement, out _))
                throw new InvalidOperationException(Tr("Не удалось найти каналы с музыкой."));
            var (channels, next) = Radio.ReadMusic(answer.RootElement);
            foreach (var (chatId, songs, newest, oldest) in channels)
            {
                found[chatId] = found.TryGetValue(chatId, out var known)
                    ? (known.Songs + songs, Math.Max(known.Newest, newest), Math.Min(known.Oldest, oldest))
                    : (songs, newest, oldest);
            }
            offset = next;
            if (offset.Length == 0)
                break;
        }

        var own = new List<RadioChannel>();
        foreach (var (chatId, (songs, newest, _)) in found.Where(f => Radio.IsMusicChannel(f.Value.Songs, f.Value.Newest, f.Value.Oldest)).OrderByDescending(f => f.Value.Songs))
            own.Add(new RadioChannel(chatId, await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false), true, songs, newest));

        var similar = new Dictionary<long, (int Votes, string Like)>();
        foreach (var channel in own.Where(c => !muted.Contains(c.Id)).Take(SimilarSources))
        {
            using var answer = JsonDocument.Parse(await SendTdlibAsync("getChatSimilarChats", Radio.BuildSimilar(channel.Id), ct).ConfigureAwait(false));
            foreach (var id in Radio.ReadChats(answer.RootElement).Take(20).Where(id => !found.ContainsKey(id)))
                similar[id] = similar.TryGetValue(id, out var known) ? (known.Votes + 1, known.Like) : (1, channel.Title);
        }
        foreach (var (chatId, (votes, like)) in similar.OrderByDescending(s => s.Value.Votes).Take(60))
            own.Add(new RadioChannel(chatId, await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false), false, votes, LikeTitle: like));
        return own;
    }

    private static bool IsMusic(TelegramMediaItem item) =>
        item.IsPlayable && Radio.IsSong(item.DurationSeconds) && Radio.HasPerformer(ChatModes.TrackText(item.Name, item.PerformerOrTitle).Performer);

    /// <summary>Some music from a random place of a channel.</summary>
    /// <returns>The channel with what has been learned about it, and its songs.</returns>
    public async Task<(RadioChannel Channel, IReadOnlyList<TelegramMediaItem> Songs)> TakeMusicAsync(RadioChannel channel, Random random, CancellationToken ct)
    {
        IReadOnlyList<TelegramMediaItem> songs = [];
        if (channel.NewestId > 0 && Radio.RandomStart(channel.NewestId, random) is > 0 and var start)
            songs = (await SearchChatMediaAsync(channel.Id, 0, start, MediaFilterKind.Audio, "", ct).ConfigureAwait(false)).Items;
        if (songs.Count == 0)
        {
            songs = (await SearchChatMediaAsync(channel.Id, 0, 0, MediaFilterKind.Audio, "", ct).ConfigureAwait(false)).Items;
            songs = songs.Where(IsMusic).ToList();
            var isMusic = channel.IsOwn || songs.Count > 0 && Radio.IsMusicChannel(songs.Count, songs.Max(s => s.MessageId), songs.Min(s => s.MessageId));
            return isMusic
                ? (channel with { NewestId = songs.Select(s => s.MessageId).DefaultIfEmpty().Max() }, songs)
                : (channel with { HasNoMusic = true }, []);
        }
        return (channel, songs.Where(IsMusic).ToList());
    }
}
