using System.Text.Json;

namespace TExplorer;

// Finds channels with music for the radio. Listens only: nothing is joined, sent or marked as read.
internal sealed partial class TelegramService
{
    private const int OwnChannelPages = 5;
    private const int SimilarSources = 6;
    private const int PerformerPages = 3;
    private const int PerformerChannels = 4;
    private const int PublicChecked = 4;
    private const int PublicWanted = 2;
    private const int PublicSongs = 3;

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
        item.IsPlayable && Radio.IsSong(item.DurationSeconds) && Radio.HasPerformer(PerformerOf(item));

    private static string PerformerOf(TelegramMediaItem item) => ChatModes.TrackText(item.Name, item.PerformerOrTitle).Performer;

    /// <summary>The latest songs of the user's channels and of a few new ones, to see who plays there.</summary>
    public async Task<List<TelegramMediaItem>> FindSongsAsync(IReadOnlyList<RadioChannel> known, IReadOnlySet<long> muted, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        var songs = new List<TelegramMediaItem>();
        var offset = string.Empty;
        for (var page = 0; page < PerformerPages; page++)
        {
            using var answer = JsonDocument.Parse(await SendTdlibAsync("searchMessages", Radio.BuildFindMusic(offset), ct).ConfigureAwait(false));
            if (IsError(answer.RootElement, out _) || !answer.RootElement.TryGetProperty("messages", out var messages))
                throw new InvalidOperationException(Tr("Не удалось найти каналы с музыкой."));
            foreach (var message in messages.EnumerateArray())
            {
                if (TryParseMediaItem(message.GetProperty("chat_id").GetInt64(), string.Empty, message, message.GetProperty("content"), out var item) && IsMusic(item))
                    songs.Add(item);
            }
            offset = Radio.ReadMusic(answer.RootElement).Next;
            if (offset.Length == 0)
                break;
        }
        foreach (var channel in known.Where(c => c is { IsOwn: false, HasNoMusic: false } && !muted.Contains(c.Id)).OrderByDescending(c => c.NewestId > 0).Take(PerformerChannels))
        {
            try
            {
                songs.AddRange((await SearchChatMediaAsync(channel.Id, 0, 0, MediaFilterKind.Audio, "", ct).ConfigureAwait(false)).Items.Where(IsMusic));
            }
            catch (InvalidOperationException)
            {
                // A closed channel: the others are enough.
            }
        }
        var titles = new Dictionary<long, string>();
        foreach (var chatId in songs.Select(s => s.ChatId).Distinct())
            titles[chatId] = await ResolveChatTitleAsync(chatId, ct).ConfigureAwait(false);
        return Performers.OnlyMusic(songs.Where(s => !muted.Contains(s.ChatId)).ToList(), s => (s.ChatId, s.MessageId, PerformerOf(s)), titles);
    }

    /// <summary>Public channels with songs of a performer. Only those where the songs have been seen are returned.</summary>
    public async Task<List<RadioChannel>> FindChannelsOfAsync(string performer, IReadOnlySet<long> muted, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        var key = Radio.PerformerKey(performer);
        var seen = new HashSet<long>(muted);
        var found = new List<RadioChannel>();
        foreach (var query in Radio.PublicQueries(performer))
        {
            using var answer = JsonDocument.Parse(await SendTdlibAsync("searchPublicChats", Radio.BuildFindPublic(query), ct).ConfigureAwait(false));
            if (IsError(answer.RootElement, out _))
                throw new InvalidOperationException(Tr("Не удалось найти каналы с музыкой."));
            var channels = new List<(long Id, string Title)>();
            foreach (var id in Radio.ReadChats(answer.RootElement).Where(seen.Add))
            {
                using var chat = JsonDocument.Parse(await SendTdlibAsync("getChat", new { chat_id = id }, ct).ConfigureAwait(false));
                if (chat.RootElement.TryGetProperty("type", out var type) && type.TryGetProperty("is_channel", out var isChannel) && isChannel.ValueKind == JsonValueKind.True)
                    channels.Add((id, chat.RootElement.GetProperty("title").GetString() ?? string.Empty));
            }
            // The performer in the title is the best sign.
            foreach (var (id, title) in channels.OrderByDescending(c => Radio.PerformerKey(c.Title).Contains(key)).Take(PublicChecked))
            {
                List<TelegramMediaItem> songs;
                try
                {
                    songs = (await SearchChatMediaAsync(id, 0, 0, MediaFilterKind.Audio, performer, ct).ConfigureAwait(false)).Items
                        .Where(s => IsMusic(s) && Performers.IsBy(PerformerOf(s), key)).ToList();
                }
                catch (InvalidOperationException) when (!IsOffline)
                {
                    continue; // This one cannot be read without joining.
                }
                if (songs.Count >= PublicSongs)
                    found.Add(new RadioChannel(id, title, false, 1, songs.Max(s => s.MessageId), Performer: performer));
                if (found.Count == PublicWanted)
                    return found;
            }
            if (found.Count > 0)
                break;
        }
        return found;
    }

    /// <summary>Some music from a random place of a channel.</summary>
    /// <param name="performer">Whose songs to look for first; when there are none, any music is taken.</param>
    /// <returns>The channel with what has been learned about it, and its songs.</returns>
    public async Task<(RadioChannel Channel, IReadOnlyList<TelegramMediaItem> Songs)> TakeMusicAsync(RadioChannel channel, string? performer, Random random, CancellationToken ct)
    {
        IReadOnlyList<TelegramMediaItem> songs = [];
        if (performer is not null)
        {
            var key = Radio.PerformerKey(performer);
            songs = (await SearchChatMediaAsync(channel.Id, 0, 0, MediaFilterKind.Audio, performer, ct).ConfigureAwait(false)).Items
                .Where(s => IsMusic(s) && Performers.IsBy(PerformerOf(s), key)).ToList();
            if (songs.Count > 0)
                return (channel, songs.OrderBy(_ => random.Next()).Take(4).ToList()); // A few: the radio is not about one performer.
        }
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
