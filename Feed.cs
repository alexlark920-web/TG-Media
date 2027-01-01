using System.Text.Json;

namespace TExplorer;

[Flags]
internal enum FeedStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strikethrough = 8,
    Code = 16,
    Quote = 32,
    Hidden = 64
}

/// <param name="Url">Where a click leads, or null for plain text.</param>
internal sealed record FeedRun(string Text, FeedStyle Style, string? Url);

/// <param name="Author">Empty for posts of the channel itself.</param>
/// <param name="ForwardedFrom">Empty when the message was written here.</param>
/// <param name="Note">What stands in the message instead of a file or a text: a poll, a place, a contact.</param>
internal sealed record FeedMessage<TFile>(
    long Id,
    long AlbumId,
    DateTimeOffset Date,
    string Author,
    string ForwardedFrom,
    IReadOnlyList<FeedRun> Text,
    string Note,
    TFile? File) where TFile : class
{
    /// <summary>Channels number their messages separately, so an id alone is not unique among several chats.</summary>
    public long ChatId { get; init; }

    /// <summary>Shown above posts found in several chats, otherwise empty.</summary>
    public string ChatTitle { get; init; } = string.Empty;

    public (long ChatId, long Id) Key => (ChatId, Id);
}

/// <summary>One message, or all messages of an album.</summary>
/// <param name="Id">The newest message: it stays the same when older parts of the album arrive with the next page.</param>
internal sealed record FeedPost<TFile>(
    long Id,
    DateTimeOffset Date,
    string Author,
    string ForwardedFrom,
    IReadOnlyList<FeedRun> Text,
    string Note,
    IReadOnlyList<TFile> Files) where TFile : class
{
    public long ChatId { get; init; }
    public string ChatTitle { get; init; } = string.Empty;

    /// <summary>The oldest message: the reactions of an album stand on it.</summary>
    public long FirstId { get; init; } = Id;

    public (long ChatId, long Id) Key => (ChatId, Id);
}

internal readonly record struct FeedPlace(double X, double Y, double Width, double Height);

/// <summary>Turns messages of a chat into a feed of posts.</summary>
internal static class Feed
{
    /// <param name="messages">From the newest to the oldest, as Telegram gives them.</param>
    public static List<FeedPost<TFile>> Posts<TFile>(IReadOnlyList<FeedMessage<TFile>> messages) where TFile : class
    {
        var posts = new List<FeedPost<TFile>>();
        for (var start = 0; start < messages.Count;)
        {
            var end = start + 1;
            while (messages[start].AlbumId != 0 && end < messages.Count && messages[end].AlbumId == messages[start].AlbumId)
                end++;
            var parts = messages.Skip(start).Take(end - start).Reverse().ToList(); // An album is read from its first picture.
            var first = parts[0];
            posts.Add(new FeedPost<TFile>(messages[start].Id, first.Date, first.Author, first.ForwardedFrom,
                parts.FirstOrDefault(p => p.Text.Count > 0)?.Text ?? [], first.Note, parts.Select(p => p.File).OfType<TFile>().ToList())
            {
                ChatId = first.ChatId,
                ChatTitle = first.ChatTitle,
                FirstId = first.Id
            });
            start = end;
        }
        return posts;
    }

    /// <summary>Whether a found message is shown among posts. A file without a caption was found by its name and stands among files.</summary>
    public static bool HasWords<TFile>(FeedMessage<TFile> message) where TFile : class => message.Text.Count > 0 || message.Note.Length > 0;

    /// <summary>Splits a <c>formattedText</c> where its formatting changes. Its parts may lie one over another.</summary>
    public static IReadOnlyList<FeedRun> ReadText(JsonElement formatted)
    {
        var text = ReadString(formatted, "text");
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var marks = new List<(int Start, int End, FeedStyle Style, string? Url)>();
        if (formatted.TryGetProperty("entities", out var entities) && entities.ValueKind == JsonValueKind.Array)
        {
            foreach (var entity in entities.EnumerateArray())
            {
                if (!entity.TryGetProperty("offset", out var o) || !o.TryGetInt32(out var offset) ||
                    !entity.TryGetProperty("length", out var l) || !l.TryGetInt32(out var length) ||
                    !entity.TryGetProperty("type", out var type) || offset < 0 || length <= 0 || offset + length > text.Length)
                    continue;
                var (style, url) = ReadString(type, "@type") switch
                {
                    "textEntityTypeBold" => (FeedStyle.Bold, null),
                    "textEntityTypeItalic" => (FeedStyle.Italic, null),
                    "textEntityTypeUnderline" => (FeedStyle.Underline, null),
                    "textEntityTypeStrikethrough" => (FeedStyle.Strikethrough, null),
                    "textEntityTypeCode" or "textEntityTypePre" or "textEntityTypePreCode" => (FeedStyle.Code, null),
                    "textEntityTypeBlockQuote" or "textEntityTypeExpandableBlockQuote" => (FeedStyle.Quote, null),
                    "textEntityTypeSpoiler" => (FeedStyle.Hidden, null),
                    "textEntityTypeUrl" => (FeedStyle.None, WebAddress(text.Substring(offset, length))),
                    "textEntityTypeTextUrl" => (FeedStyle.None, WebAddress(ReadString(type, "url"))),
                    _ => (FeedStyle.None, (string?)null)
                };
                if (style != FeedStyle.None || url is not null)
                    marks.Add((offset, offset + length, style, url));
            }
        }

        var edges = marks.SelectMany(m => new[] { m.Start, m.End }).Append(0).Append(text.Length).Distinct().Order().ToList();
        var runs = new List<FeedRun>();
        for (var i = 0; i + 1 < edges.Count; i++)
        {
            var over = marks.Where(m => m.Start <= edges[i] && m.End >= edges[i + 1]).ToList();
            runs.Add(new FeedRun(text[edges[i]..edges[i + 1]], over.Aggregate(FeedStyle.None, (all, m) => all | m.Style), over.Select(m => m.Url).FirstOrDefault(u => u is not null)));
        }
        return runs;
    }

    /// <summary>Only web pages are opened from a post: any other scheme could start a program.</summary>
    public static string? WebAddress(string address)
    {
        address = address.Trim();
        if (!address.Contains("://", StringComparison.Ordinal))
            address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.AbsoluteUri : null;
    }

    /// <summary>The text of a message or the caption of its file.</summary>
    public static IReadOnlyList<FeedRun> TextOf(JsonElement content) => ReadString(content, "@type") switch
    {
        "messageAnimatedEmoji" => [new FeedRun(ReadString(content, "emoji"), FeedStyle.None, null)],
        "messageText" when content.TryGetProperty("text", out var text) => ReadText(text),
        _ => content.TryGetProperty("caption", out var caption) && caption.ValueKind == JsonValueKind.Object ? ReadText(caption) : []
    };

    /// <summary>Describes messages without a text or a file that the app can show. Empty for service messages, such as "joined the chat".</summary>
    public static string NoteOf(JsonElement content)
    {
        JsonElement Part(string name) => content.TryGetProperty(name, out var part) ? part : default;
        switch (ReadString(content, "@type"))
        {
            case "messagePoll":
                var poll = Part("poll");
                var options = poll.ValueKind == JsonValueKind.Object && poll.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(option =>
                        $"\n• {(option.TryGetProperty("text", out var t) ? ReadString(t, "text") : "")}" +
                        (option.TryGetProperty("vote_percentage", out var p) && p.TryGetInt32(out var percent) && percent > 0 ? $" · {percent} %" : ""))
                    : [];
                return Tr($"Опрос: {(poll.ValueKind == JsonValueKind.Object && poll.TryGetProperty("question", out var q) ? ReadString(q, "text") : "")}{string.Concat(options)}");
            case "messageSticker":
                return Tr($"Стикер {ReadString(Part("sticker"), "emoji")}").Trim();
            case "messageDice":
                return ReadString(content, "emoji");
            case "messageVenue":
                return Tr("Место: ") + string.Join(", ", new[] { ReadString(Part("venue"), "title"), ReadString(Part("venue"), "address") }.Where(t => t.Length > 0));
            case "messageLocation":
                return Tr("Место на карте");
            case "messageContact":
                return Tr($"Контакт: {ReadString(Part("contact"), "first_name")} {ReadString(Part("contact"), "last_name")}").Trim();
            case "messageRichMessage" or "messagePaidMedia" or "messageStory" or "messageGame" or "messageChecklist" or "messageInvoice" or "messageUnsupported":
                return Tr("Это сообщение можно посмотреть только в Telegram.");
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Places the pictures of a post in rows that fill the whole width. Among all ways to split them, takes the one with the most
    /// even rows.
    /// </summary>
    /// <param name="sizes">In pixels; 0 when unknown.</param>
    public static (IReadOnlyList<FeedPlace> Places, double Height) Arrange(IReadOnlyList<(int Width, int Height)> sizes, double width, double gap, double maxHeight)
    {
        if (sizes.Count == 0 || width <= 0)
            return ([], 0);
        // Very long and very wide pictures are cropped.
        var ratios = sizes.Select(s => s.Width > 0 && s.Height > 0 ? Math.Clamp((double)s.Width / s.Height, 0.5, 2.5) : 1.5).ToList();
        if (ratios.Count == 1)
        {
            var known = sizes[0].Width > 0 ? Math.Max(sizes[0].Width, 320) : width; // A small picture is not blown up.
            var height = Math.Min(Math.Min(width, known) / ratios[0], maxHeight);
            return ([new FeedPlace(0, 0, height * ratios[0], height)], height);
        }

        var target = width * 0.45;
        double RowHeight(int from, int to) => (width - gap * (to - from - 1)) / ratios.Skip(from).Take(to - from).Sum();
        // best[i]: the cheapest way to place the first i pictures and where its last row begins.
        var best = new (double Cost, int From)[ratios.Count + 1];
        for (var to = 1; to <= ratios.Count; to++)
        {
            best[to] = (double.MaxValue, 0);
            for (var from = Math.Max(0, to - 10); from < to; from++)
            {
                var off = Math.Log(RowHeight(from, to) / target);
                var cost = best[from].Cost + off * off;
                if (cost < best[to].Cost)
                    best[to] = (cost, from);
            }
        }

        var rows = new Stack<(int From, int To)>();
        for (var to = ratios.Count; to > 0; to = best[to].From)
            rows.Push((best[to].From, to));
        var places = new List<FeedPlace>();
        var y = 0.0;
        foreach (var (from, to) in rows)
        {
            var natural = RowHeight(from, to);
            var x = 0.0;
            for (var i = from; i < to; i++)
            {
                places.Add(new FeedPlace(x, y, natural * ratios[i], Math.Min(natural, maxHeight)));
                x += natural * ratios[i] + gap;
            }
            y += Math.Min(natural, maxHeight) + gap;
        }
        return (places, y - gap);
    }

    private static string ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
}
