#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

// Shows what a music bot really answers. Runs only in Debug builds and only with TEXPLORER_BOT_PROBE=<folder>: commands are lines
// of in.txt, answers go to out.txt. Sends nowhere but to Saved Messages and logs nothing but messages sent through the bot.
public sealed partial class MainWindow
{
    private void StartBotProbe()
    {
        if (Environment.GetEnvironmentVariable("TEXPLORER_BOT_PROBE") is { Length: > 0 } folder)
            _ = Task.Run(async () =>
            {
                while (_telegramService is not { IsReady: true, SavedMessagesChatId: not null })
                    await Task.Delay(500);
                await _telegramService.ProbeBotAsync(folder);
            });
    }
}

internal sealed partial class TelegramService
{
    public async Task ProbeBotAsync(string folder)
    {
        var (input, output) = (Path.Combine(folder, "in.txt"), Path.Combine(folder, "out.txt"));
        void Log(string text) => File.AppendAllText(output, $"{DateTime.Now:HH:mm:ss} {text}\n");
        var saved = SavedMessagesChatId!.Value;
        var results = new List<BotTrack>();
        var botId = 0L;
        Log("ready");
        for (var next = 0; ;)
        {
            var lines = File.Exists(input) ? File.ReadAllLines(input) : [];
            if (next >= lines.Length)
            {
                await Task.Delay(500);
                continue;
            }
            var parts = lines[next++].Split(' ', 2);
            var argument = parts.Length > 1 ? parts[1] : "";
            Log("> " + string.Join(' ', parts));
            try
            {
                if (botId == 0)
                {
                    using var chat = JsonDocument.Parse(await SendTdlibAsync("searchPublicChat", MusicBots.BuildFind(MusicBots.Murglar), _lifetime.Token));
                    botId = MusicBots.ReadBotId(chat.RootElement);
                    Log("bot " + Short(await SendTdlibAsync("getUser", TdlibChatApi.BuildGetUser(botId), _lifetime.Token)));
                }
                switch (parts[0])
                {
                    case "search":
                        var answer = await SendTdlibAsync("getInlineQueryResults", MusicBots.BuildSearch(botId, saved, argument, ""), _lifetime.Token);
                        var node = JsonNode.Parse(answer)!;
                        Log($"next_offset={node["next_offset"]} button={node["button"]?.ToJsonString()} error={node["message"]}");
                        results = [];
                        foreach (var result in node["results"]?.AsArray() ?? [])
                        {
                            results.Add(new BotTrack(long.Parse((string)node["inline_query_id"]!), (string)result!["id"]!, "", "", 0, ""));
                            Log($"[{results.Count - 1}] {Short(result.ToJsonString())}");
                        }
                        break;
                    case "send":
                        await ProbeSendAsync(saved, results.First(r => r.ResultId.StartsWith(argument)), Log);
                        break;
                    case "head": // The first bytes tell what the file really is.
                        var file = JsonNode.Parse(await SendTdlibAsync("downloadFile", new JsonObject { ["file_id"] = int.Parse(argument), ["priority"] = 16, ["offset"] = 0, ["limit"] = 0, ["synchronous"] = true }, _lifetime.Token))!;
                        var path = (string?)file["local"]?["path"] ?? "";
                        using (var stream = File.OpenRead(path))
                        {
                            var head = new byte[12];
                            await stream.ReadExactlyAsync(head);
                            Log($"{Path.GetFileName(path)} {stream.Length} {Convert.ToHexString(head)}");
                            stream.Position = 0;
                            await using var copy = File.Create(Path.Combine(folder, Path.GetFileName(path)));
                            await stream.CopyToAsync(copy);
                        }
                        break;
                    case "recent":
                        var history = JsonNode.Parse(await SendTdlibAsync("getChatHistory", new JsonObject { ["chat_id"] = saved, ["from_message_id"] = 0, ["offset"] = 0, ["limit"] = 50, ["only_local"] = false }, _lifetime.Token))!;
                        foreach (var message in history["messages"]?.AsArray() ?? [])
                        {
                            if ((long?)message!["via_bot_user_id"] == botId)
                                Log($"{message["id"]} {Short(message["content"]!.ToJsonString())} markup={Short(message["reply_markup"]?.ToJsonString() ?? "none")}");
                        }
                        break;
                    case "forget": // Only failed stubs of this bot, named by id.
                        var ids = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).Distinct().ToList();
                        foreach (var id in ids)
                        {
                            using var stub = await GetMessageAsync(saved, id, _lifetime.Token);
                            var isFailed = stub.RootElement.TryGetProperty("via_bot_user_id", out var via) && via.GetInt64() == botId &&
                                           MusicBots.StubProblem(stub.RootElement.GetProperty("content")) is { Length: > 0 };
                            if (!isFailed)
                                throw new InvalidOperationException($"{id} is not a failed stub, nothing is deleted");
                        }
                        await DeleteMessagesAsync(saved, ids, forEveryone: true, _lifetime.Token);
                        Log($"deleted {ids.Count}");
                        break;
                    case "channels": // Own channels with exactly this name.
                        foreach (var (id, state) in await ProbeOwnChannelsAsync(argument))
                            Log($"{id} {state}");
                        break;
                    case "drop": // Deletes the trial channel: the only one with this name, private, without other members and posts.
                        var trial = await ProbeOwnChannelsAsync("Проба TG-Media");
                        if (trial is not [var (trialId, trialState)] || trialId.ToString() != argument || trialState != "private members=1 posts=0")
                            throw new InvalidOperationException("Not the empty trial channel, nothing is deleted");
                        Log(await SendTdlibAsync("deleteChat", new JsonObject { ["chat_id"] = trialId }, _lifetime.Token));
                        break;
                    case "performers": // Who is found in the channels, and where. Only reads.
                        var songs = await FindSongsAsync(RadioMemory.Load(argument).Known, new HashSet<long>(), _lifetime.Token);
                        foreach (var channel in songs.GroupBy(s => s.ChatId))
                            Log($"channel {await ResolveChatTitleAsync(channel.Key, _lifetime.Token)}: {channel.Count()} songs, music {Radio.IsMusicChannel(channel.Count(), channel.Max(s => s.MessageId), channel.Min(s => s.MessageId))}, known {_chatCache.ContainsKey(channel.Key)}");
                        foreach (var p in Performers.WithKnown(Performers.Collect(songs.Select(s => (PerformerOf(s), s.ChatId, s, s.ThumbnailFileId > 0)))).Take(90))
                            Log($"  {p.Name} | {p.Songs} | {p.Genre} | cover {p.Cover is not null}, photo {p.Artist?.HasPhoto} | {string.Join(", ", await Task.WhenAll(p.Channels.Select(c => ResolveChatTitleAsync(c, _lifetime.Token))))}");
                        break;
                    case "public": // Public channels by a performer, with how many of the first songs are his. Only reads.
                        foreach (var query in new[] { argument, argument + " music" })
                        {
                            var chats = Radio.ReadChats(JsonDocument.Parse(await SendTdlibAsync("searchPublicChats", Radio.BuildFindPublic(query), _lifetime.Token)).RootElement);
                            Log($"'{query}': {chats.Count}");
                            foreach (var chatId in chats.Take(8))
                            {
                                var info = JsonNode.Parse(await SendTdlibAsync("getChat", new JsonObject { ["chat_id"] = chatId }, _lifetime.Token))!;
                                if ((bool?)info["type"]?["is_channel"] != true)
                                {
                                    Log($"  {info["title"]}: {info["type"]?["@type"]}");
                                    continue;
                                }
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                var byHim = (await SearchChatMediaAsync(chatId, 0, 0, MediaFilterKind.Audio, argument, _lifetime.Token)).Items.Where(IsMusic).ToList();
                                var any = (await SearchChatMediaAsync(chatId, 0, 0, MediaFilterKind.Audio, "", _lifetime.Token)).Items.Where(IsMusic).ToList();
                                Log($"  {info["title"]}: channel, by query {byHim.Count}, of them his {byHim.Count(s => Performers.IsBy(PerformerOf(s), Radio.PerformerKey(argument)))}, any songs {any.Count}, music channel {any.Count > 0 && Radio.IsMusicChannel(any.Count, any.Max(s => s.MessageId), any.Min(s => s.MessageId))}, {watch.ElapsedMilliseconds} ms");
                            }
                        }
                        break;
                    case "news": // Is the newsfeed of Telegram open for this account? Only reads, tells numbers and errors, no texts.
                        foreach (var (method, request) in new (string, JsonObject)[]
                        {
                            ("getNewsfeed", new() { ["from_position"] = null, ["from_read_position"] = false, ["offset"] = 0, ["limit"] = 20 }),
                            ("getRecommendedNewsfeed", new() { ["limit"] = 20, ["refresh"] = false }),
                            ("getNewsfeedInterestCategories", new())
                        })
                        {
                            var news = JsonNode.Parse(await SendTdlibAsync(method, request, _lifetime.Token))!;
                            Log($"{method}: {news["@type"]} {news["code"]} {news["message"]} messages={news["messages"]?.AsArray().Count} items={news["items"]?.AsArray().Count} categories={news["categories"]?.AsArray().Count}");
                        }
                        var seen = new HashSet<string>();
                        for (var page = 1; page <= 4; page++)
                        {
                            var items = JsonNode.Parse(await SendTdlibAsync("getRecommendedNewsfeed", new JsonObject { ["limit"] = 30, ["refresh"] = false }, _lifetime.Token))!["items"]?.AsArray() ?? [];
                            var keys = items.SelectMany(i => i!["messages"]?.AsArray().Take(1) ?? new JsonArray(i["message"]?.DeepClone())).Where(m => m is not null).Select(m => $"{m!["chat_id"]}:{m["id"]}").ToList();
                            Log($"recommended page {page}: items={items.Count} new={keys.Count(seen.Add)} kinds={string.Join(',', items.GroupBy(i => (string)i!["@type"]!).Select(g => $"{g.Key}={g.Count()}"))}");
                        }
                        foreach (var recommended in new[] { true, false })
                        {
                            var ads = JsonNode.Parse(await SendTdlibAsync("getNewsfeedSponsoredMessages", new JsonObject { ["for_recommendations"] = recommended }, _lifetime.Token))!;
                            Log($"ads recommended={recommended}: {ads["@type"]} {ads["message"]} count={ads["messages"]?.AsArray().Count} first={ads["messages_before_first"]} between={ads["messages_between"]}");
                        }
                        break;
                    case "reactions": // Do posts of the newsfeed get their reactions once the channel is known? Only reads, tells numbers.
                        var posts = new List<JsonNode>();
                        foreach (var item in JsonNode.Parse(await SendTdlibAsync("getRecommendedNewsfeed", new JsonObject { ["limit"] = 30, ["refresh"] = false }, _lifetime.Token))!["items"]?.AsArray() ?? [])
                        {
                            if ((item!["message"] ?? item["messages"]?[0]) is { } post)
                                posts.Add(post);
                        }
                        async Task<(int Empty, int WithReactions, int Offered)> CountAsync()
                        {
                            var (empty, with, offered) = (0, 0, 0);
                            foreach (var post in posts)
                            {
                                var (chatId, id) = ((long)post["chat_id"]!, (long)post["id"]!);
                                var chat = JsonNode.Parse(await SendTdlibAsync("getChat", new JsonObject { ["chat_id"] = chatId }, _lifetime.Token))!["available_reactions"];
                                empty += (string?)chat?["@type"] == "chatAvailableReactionsSome" && chat["reactions"]!.AsArray().Count == 0 ? 1 : 0;
                                var again = JsonNode.Parse(await SendTdlibAsync("getMessages", Reactions.BuildGetMessages(chatId, [id]), _lifetime.Token))!["messages"]?[0];
                                with += again?["interaction_info"]?["reactions"]?["reactions"]?.AsArray().Count > 0 ? 1 : 0;
                                offered += (await GetAvailableReactionsAsync(chatId, id, _lifetime.Token)).Tags.Count > 0 ? 1 : 0;
                            }
                            return (empty, with, offered);
                        }
                        Log($"reactions: posts={posts.Count} chats={posts.Select(p => (long)p["chat_id"]!).Distinct().Count()} before={await CountAsync()}");
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var states = await Task.WhenAll(posts.Select(p => (long)p["chat_id"]!).Distinct().Select(LoadReactionsInChatAsync));
                        Log($"reactions: loaded in {clock.ElapsedMilliseconds} ms on={states.Count(s => s == ReactionsInChat.On)} off={states.Count(s => s == ReactionsInChat.Off)} after={await CountAsync()}");
                        break;
                    case "option":
                        Log(await SendTdlibAsync("getOption", new JsonObject { ["name"] = argument }, _lifetime.Token));
                        break;
                    case "download":
                        Log(Short(await SendTdlibAsync("downloadFile", new JsonObject { ["file_id"] = int.Parse(argument), ["priority"] = 16, ["offset"] = 0, ["limit"] = 0, ["synchronous"] = true }, _lifetime.Token)));
                        break;
                }
            }
            catch (Exception ex)
            {
                Log($"{ex.GetType().Name}: {ex.Message}");
            }
            Log("done");
        }
    }

    private async Task<List<(long Id, string State)>> ProbeOwnChannelsAsync(string title)
    {
        var found = new List<(long, string)>();
        foreach (var chat in _chatCache.Values.Where(c => c.Category == ChatCategory.Channel && c.Title == title))
        {
            var group = JsonNode.Parse(await SendTdlibAsync("getSupergroup", new JsonObject { ["supergroup_id"] = chat.SupergroupId }, _lifetime.Token))!;
            if ((string?)group["status"]?["@type"] != "chatMemberStatusCreator")
                continue;
            var info = JsonNode.Parse(await SendTdlibAsync("getSupergroupFullInfo", new JsonObject { ["supergroup_id"] = chat.SupergroupId }, _lifetime.Token))!;
            var history = JsonNode.Parse(await SendTdlibAsync("getChatHistory", new JsonObject { ["chat_id"] = chat.Id, ["from_message_id"] = 0, ["offset"] = 0, ["limit"] = 20, ["only_local"] = false }, _lifetime.Token))!;
            var posts = history["messages"]!.AsArray().Count(m => (string?)m!["content"]?["@type"] != "messageSupergroupChatCreate");
            found.Add((chat.Id, $"{(group["usernames"] is null ? "private" : "public")} members={info["member_count"]} posts={posts}"));
        }
        return found;
    }

    private async Task ProbeSendAsync(long saved, BotTrack track, Action<string> log)
    {
        var response = await SendTdlibAsync("sendInlineQueryResultMessage", MusicBots.BuildSend(saved, 0, track), _lifetime.Token);
        using var doc = JsonDocument.Parse(response);
        if (IsError(doc.RootElement, out _) || TdlibMessageApi.ParseSentFile(doc.RootElement) is not { } message)
        {
            log(Short(response));
            return;
        }
        var outcome = await _sends.GetOrAdd((message.ChatId, message.MessageId), _ => NewSend()).Task.WaitAsync(TimeSpan.FromMinutes(1));
        log($"sent id={outcome.MessageId} failure={outcome.Failure}");
        var before = "";
        for (var second = 0; second < 90; second++)
        {
            var now = JsonNode.Parse(await SendTdlibAsync("getMessage", TdlibMessageApi.BuildGetMessage(saved, outcome.MessageId), _lifetime.Token))!;
            var text = $"{Short(now["content"]?.ToJsonString() ?? now.ToJsonString())} markup={Short(now["reply_markup"]?.ToJsonString() ?? "none")}";
            if (text != before)
                log($"+{second}s {before = text}");
            if (now["content"]?["audio"] is JsonObject audio && (string?)audio["file_name"] != "placeholder.mp3" && (long?)audio["audio"]?["size"] > 100_000)
            {
                log($"file {audio["audio"]!["id"]}");
                return;
            }
            if (((string?)now["content"]?["caption"]?["text"])?.StartsWith("Сорри") == true)
                return;
            await Task.Delay(1000);
        }
    }

    // Without pictures and other long strings.
    private static string Short(string json)
    {
        void Cut(JsonNode? node)
        {
            if (node is JsonObject o)
            {
                foreach (var name in o.Select(p => p.Key).ToList())
                {
                    if (o[name] is null || name is "minithumbnail" or "album_cover_minithumbnail" or "thumbnail" or "album_cover_thumbnail" or "external_album_covers" or "profile_photo" or "remote" or "local" or "expected_size")
                        o.Remove(name);
                    else
                        Cut(o[name]);
                }
            }
            else if (node is JsonArray a)
            {
                foreach (var item in a)
                    Cut(item);
            }
        }
        if (json == "none")
            return json;
        var root = JsonNode.Parse(json);
        Cut(root);
        return root!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
#endif
