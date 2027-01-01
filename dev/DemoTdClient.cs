#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>
/// A made-up Telegram account for checking the window: answers TDLib requests from memory, without network,
/// login or a TDLib database. Exists in Debug builds only and needs a separate data folder.
/// </summary>
internal sealed class DemoTdClient : ITdClient
{
    private const long SavedId = 1, ForumId = -1001, ChannelId = -1002, EmptyId = 3, ArchivedId = 4, PersonId = 6, NewsId = -1003, BotId = 7, ArchivedChannelId = -1004, MusicBotId = 8;
    private const int UnavailableFileId = 5;

    private readonly string _files;
    private readonly HashSet<int> _downloaded = [];
    private readonly HashSet<(long Chat, long Id)> _deleted = [];
    private readonly Dictionary<long, (long Chat, int Topic, string Path)> _sent = [];
    private static readonly HashSet<long> _sentPhotos = [];
    private static readonly HashSet<long> _sentTracks = [];
    private readonly Dictionary<long, string> _stubs = []; // The bot has not put the track in yet.
    private readonly object _lock = new();
    private long _lastSentId = 100_000;
    private long _storage = 3L << 30; // 3 GB of downloaded files; cleaning leaves the thumbnails.

    private readonly bool _signedOut;

    // TEXPLORER_DEMO_OFFLINE=1: nothing from the server answers. TEXPLORER_DEMO_TRACK=20: a bot adds a track to the channel after 20 seconds.
    private static readonly bool IsOffline = Environment.GetEnvironmentVariable("TEXPLORER_DEMO_OFFLINE") == "1";
    private int _channelCount = 420;

    public DemoTdClient(string dataDirectory, bool signedOut = false)
    {
        _signedOut = signedOut;
        _files = Path.Combine(dataDirectory, "demo-files");
        Directory.CreateDirectory(_files);
    }

    public static bool IsRequested =>
        Environment.GetEnvironmentVariable("TEXPLORER_DEMO") == "1" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MainViewModel.DataDirectoryVariable));

    public event Action<string>? UpdateReceived;

    private void Authorize(string state) =>
        UpdateReceived?.Invoke($$$"""{"@type":"updateAuthorizationState","authorization_state":{"@type":"{{{state}}}"}}""");

    private JsonObject ShowQr()
    {
        UpdateReceived?.Invoke("""{"@type":"updateAuthorizationState","authorization_state":{"@type":"authorizationStateWaitOtherDeviceConfirmation","link":"tg://login?token=demo-demo-demo-demo-demo-demo-demo-demo-demo-demo"}}""");
        return new() { ["@type"] = "ok" };
    }

    private JsonObject Later(params string[] states)
    {
        _ = Task.Run(async () =>
        {
            foreach (var state in states)
            {
                await Task.Delay(700);
                Authorize(state);
            }
        });
        return new() { ["@type"] = "ok" };
    }

    public void Start() => Task.Run(() =>
    {
        if (IsOffline)
            UpdateReceived?.Invoke("""{"@type":"updateConnectionState","state":{"@type":"connectionStateWaitingForNetwork"}}""");
        if (int.TryParse(Environment.GetEnvironmentVariable("TEXPLORER_DEMO_TRACK"), out var seconds))
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                _channelCount = 422;
                UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateNewMessage", ["message"] = new JsonObject { ["id"] = 422, ["chat_id"] = ChannelId } }.ToJsonString());
            });
        UpdateReceived?.Invoke("""{"@type":"updateChatFolders","chat_folders":[{"id":2,"icon":{"name":"Work"},"name":{"text":{"text":"Работа"}}},{"id":3,"icon":{"name":"Travel"},"name":{"text":{"text":"Поездки"}}},{"id":4,"icon":{"name":"Custom"},"name":{"text":{"text":"Личное"}}},{"id":5,"icon":{"name":"Custom"},"name":{"text":{"text":"Группы"}}},{"id":6,"name":{"text":{"text":"Дела"}}},{"id":7,"icon":{"name":"Custom"},"name":{"text":{"text":"Боты"}}}]}""");
        // The first folder is deleted after so many seconds and the others after twice as long, as if in another program.
        if (int.TryParse(Environment.GetEnvironmentVariable("TEXPLORER_DEMO_FOLDERS"), out var lasting))
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(lasting));
                UpdateReceived?.Invoke("""{"@type":"updateChatFolders","chat_folders":[{"id":3,"icon":{"name":"Travel"},"name":{"text":{"text":"Поездки"}}},{"id":4,"icon":{"name":"Custom"},"name":{"text":{"text":"Личное"}}},{"id":5,"icon":{"name":"Custom"},"name":{"text":{"text":"Группы"}}},{"id":6,"name":{"text":{"text":"Дела"}}},{"id":7,"icon":{"name":"Custom"},"name":{"text":{"text":"Боты"}}}]}""");
                await Task.Delay(TimeSpan.FromSeconds(lasting));
                UpdateReceived?.Invoke("""{"@type":"updateChatFolders","chat_folders":[]}""");
            });
        // TEXPLORER_DEMO_NEWS=0: Telegram has not opened the newsfeed.
        foreach (var option in Environment.GetEnvironmentVariable("TEXPLORER_DEMO_NEWS") == "0" ? [] : new[] { "is_newsfeed_available", "need_premium_for_newsfeed" })
            UpdateReceived?.Invoke($$$"""{"@type":"updateOption","name":"{{{option}}}","value":{"@type":"optionValueBoolean","value":true}}""");
        UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateNewsfeedReadPosition", ["read_position"] = new JsonObject { ["date"] = 1_790_000_000 + 412 * 7_200L, ["chat_id"] = ChannelId, ["message_id"] = 412 } }.ToJsonString());
        UpdateReceived?.Invoke("""{"@type":"updateNewsfeedSettings","settings":{"@type":"newsfeedSettings","is_recommended_newsfeed_selected":true}}""");
        UpdateReceived?.Invoke($$$"""{"@type":"updateOption","name":"is_premium","value":{"@type":"optionValueBoolean","value":{{{(Environment.GetEnvironmentVariable("TEXPLORER_DEMO_PREMIUM") == "0" ? "false" : "true")}}}}}""");
        Authorize(_signedOut ? "authorizationStateWaitPhoneNumber" : "authorizationStateReady");
    });

    public async Task<string> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var request = parameters as JsonObject ?? JsonSerializer.SerializeToNode(parameters)?.AsObject() ?? [];
        // Never synchronous, like TDLib. Topics and the channel are slow on purpose, to leave a page while it loads.
        if (IsOffline && method is ("loadChats" or "searchChatMessages" or "searchMessages" or "getForumTopics" or "downloadFile" or "getMessage" or "getNewsfeed" or "getRecommendedNewsfeed"))
            await Task.Delay(Timeout.Infinite, cancellationToken);
        var slow = method is "getForumTopics" or "searchPublicChats" || method == "searchChatMessages" && (long?)request["chat_id"] == ChannelId;
        await Task.Delay(slow ? 1500 : 40, cancellationToken);
        lock (_lock)
            return Answer(method, request).ToJsonString();
    }

    // Sent files get ids above 100000. A file with "fail" in its name is refused after the upload; the archived chat refuses at once.
    private JsonObject Send(long chatId, int topicId, string path, bool asPhoto)
    {
        if (chatId == ArchivedId)
            return Error(400, "Have no write access to the chat");
        var id = ++_lastSentId;
        _sent[id] = (chatId, topicId, path);
        if (asPhoto)
            _sentPhotos.Add(id);
        _ = Task.Run(async () =>
        {
            var size = new FileInfo(path).Length;
            for (var step = 1; step <= 10; step++)
            {
                await Task.Delay(200);
                if (_deleted.Contains((chatId, id)))
                    return;
                UpdateReceived?.Invoke(new JsonObject
                {
                    ["@type"] = "updateFile",
                    ["file"] = new JsonObject { ["id"] = (int)id, ["size"] = size, ["local"] = new JsonObject(), ["remote"] = new JsonObject { ["uploaded_size"] = size * step / 10 } }
                }.ToJsonString());
            }
            var fails = Path.GetFileName(path).Contains("fail");
            var update = new JsonObject
            {
                ["@type"] = fails ? "updateMessageSendFailed" : "updateMessageSendSucceeded",
                ["message"] = new JsonObject { ["id"] = id, ["chat_id"] = chatId },
                ["old_message_id"] = id
            };
            if (fails)
                update["error"] = Error(400, "File is too big");
            UpdateReceived?.Invoke(update.ToJsonString());
        });
        return Message(chatId, id, NameOf(id));
    }

    // "start" makes the bot ask for a start, "none" finds nothing, "slow" does not answer.
    private static JsonObject FindMusic(string query, string offset)
    {
        if (query == "slow")
            return Error(502, "BOT_RESPONSE_TIMEOUT");
        var first = offset.Length == 0 ? 1 : 9;
        return new()
        {
            ["@type"] = "inlineQueryResults",
            ["inline_query_id"] = "77",
            ["next_offset"] = first == 1 && query is not ("start" or "none") ? "8" : "",
            ["button"] = query == "start" ? new JsonObject { ["text"] = "Войдите в бота", ["type"] = new JsonObject { ["@type"] = "inlineQueryResultsButtonTypeStartBot", ["parameter"] = "login" } } : null,
            ["results"] = query is "start" or "none" ? [] : new JsonArray(Enumerable.Range(first, 8).Select(n => (JsonNode)(n % 3 == 0
                ? MusicResult($"slow-{n}", $"{query} - Песня {n}", "Zvuk - MP3 320", 180)
                : n % 3 == 1 ? MusicResult($"paid-{n}", $"{query} - Песня {n}", "Yandex Music - MP3 320 kbps", 180)
                : MusicResult($"quick-{n}", $"{query} - Песня {n}", "Vkontakte - MP3", 180))).ToArray())
        };
    }

    private static JsonObject MusicResult(string id, string title, string line, int seconds) => new()
    {
        ["@type"] = "inlineQueryResultAudio",
        ["id"] = id,
        ["audio"] = new JsonObject { ["title"] = title, ["performer"] = $"{seconds / 60}:{seconds % 60:00} - {line}", ["duration"] = seconds, ["file_name"] = "placeholder.mp3" }
    };

    // As the real bot does: first a silent stub, then the track or the reason under the stub. Track 7 is refused by the chat.
    private JsonObject SendTrack(long chatId, int topicId, string result)
    {
        if (chatId == ArchivedId || result.EndsWith("-7"))
            return Error(400, "CHAT_SEND_INLINE_FORBIDDEN");
        var id = ++_lastSentId;
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_files, "found")).FullName, $"Найденный {result}.wav");
        System.IO.File.WriteAllBytes(path, Tone((int)id));
        _sent[id] = (chatId, topicId, path);
        _sentTracks.Add(id);
        _stubs[id] = "";
        _ = Task.Run(async () =>
        {
            await Task.Delay(600);
            UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateMessageSendSucceeded", ["message"] = new JsonObject { ["id"] = id, ["chat_id"] = chatId }, ["old_message_id"] = id }.ToJsonString());
            await Task.Delay(result.StartsWith("slow") ? 5000 : 1000);
            lock (_lock)
            {
                if (result.StartsWith("paid"))
                    _stubs[id] = "Сорри, произошла ошибка: Source url unavailable! Subscription required!";
                else
                    _stubs.Remove(id);
            }
        });
        return Message(chatId, id, NameOf(id));
    }

    private JsonObject Forward(long toChat, int topicId, JsonArray ids)
    {
        if (toChat == ArchivedId)
            return Error(400, "Have no write access to the chat");
        var folder = Directory.CreateDirectory(Path.Combine(_files, "forwarded")).FullName;
        return new()
        {
            ["@type"] = "messages",
            ["messages"] = new JsonArray(ids.Select(id =>
            {
                var path = Path.Combine(folder, NameOf((long)id!));
                System.IO.File.WriteAllBytes(path, TypeOf((long)id!) == "messagePhoto" ? Picture((int)(long)id!) : "demo"u8.ToArray());
                return (JsonNode)Send(toChat, topicId, path, TypeOf((long)id!) == "messagePhoto");
            }).ToArray())
        };
    }

    private JsonObject Delete(long chatId, JsonArray ids)
    {
        foreach (var id in ids)
            _deleted.Add((chatId, (long)id!));
        return new() { ["@type"] = "ok" };
    }

    // Saved: only for me. Forum and channel: only for everyone, every tenth file of the channel is locked. Elsewhere: a choice.
    private static JsonObject Properties(long chatId, long id) => new()
    {
        ["@type"] = "messageProperties",
        ["can_be_forwarded"] = !(chatId == ChannelId && id % 10 == 0),
        ["can_be_copied"] = !(chatId == ChannelId && id % 10 == 0),
        ["can_get_video_advertisements"] = chatId == ChannelId,
        ["can_be_deleted_only_for_self"] = chatId > 0,
        ["can_be_deleted_for_all_users"] = chatId != SavedId && !(chatId == ChannelId && id % 10 == 0)
    };

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private JsonObject Answer(string method, JsonObject r) => method switch
    {
        "logOut" => Later("authorizationStateLoggingOut", "authorizationStateClosed"),
        "requestQrCodeAuthentication" => ShowQr(),
        "setAuthenticationPhoneNumber" => Later("authorizationStateReady"),
        "getMessage" when _sent.ContainsKey((long)r["message_id"]!) && !_deleted.Contains(((long)r["chat_id"]!, (long)r["message_id"]!)) => Message((long)r["chat_id"]!, (long)r["message_id"]!, NameOf((long)r["message_id"]!)),
        "getMessage" => _deleted.Contains(((long)r["chat_id"]!, (long)r["message_id"]!)) ? Error(404, "Not Found") : new() { ["@type"] = "message" },
        "getMessages" => new() { ["@type"] = "messages", ["messages"] = new JsonArray(r["message_ids"]!.AsArray().Select(id => _deleted.Contains(((long)r["chat_id"]!, (long)id!)) ? null : (JsonNode)Message((long)r["chat_id"]!, (long)id!, NameOf((long)id!))).ToArray()) },
        "searchPublicChat" => Chat(MusicBotId),
        "searchPublicChats" => FindPublic((string)r["query"]!),
        "getInlineQueryResults" => FindMusic((string)r["query"]!, (string)r["offset"]!),
        "sendInlineQueryResultMessage" => SendTrack((long)r["chat_id"]!, (int?)r["topic_id"]?["forum_topic_id"] ?? 0, (string)r["result_id"]!),
        "getUserFullInfo" => new() { ["@type"] = "userFullInfo", ["has_sponsored_messages_enabled"] = _areAdsAllowed },
        "toggleHasSponsoredMessagesEnabled" when NoteNews(method, r) is var done => AllowAds((bool)r["has_sponsored_messages_enabled"]!, done),
        "getMe" => new() { ["@type"] = "user", ["id"] = SavedId },
        "createPrivateChat" => Chat(SavedId),
        "loadChats" => Error(404, "No more chats"),
        "getChats" => new() { ["@type"] = "chats", ["chat_ids"] = ChatIds((string?)r["chat_list"]?["@type"]) },
        "getChat" => Chat((long)r["chat_id"]!),
        "getUserProfileAudios" => MyAudios((int)r["offset"]!),
        "addProfileAudio" => ChangeMyAudio((int)r["audio"]!["audio"]!["id"]!, add: true),
        "removeProfileAudio" => ChangeMyAudio((int)r["file_id"]!, add: false),
        "createNewSupergroupChat" => CreateChannel((string)r["title"]!),
        "getStorageStatisticsFast" => new() { ["@type"] = "storageStatisticsFast", ["files_size"] = _storage },
        "getStorageStatistics" => Storage(),
        "optimizeStorage" => Storage(_storage = 40L << 20),
        "getUser" => new() { ["@type"] = "user", ["first_name"] = "Анна", ["last_name"] = "Смирнова", ["type"] = new JsonObject { ["@type"] = (long)r["user_id"]! is BotId or MusicBotId ? "userTypeBot" : "userTypeRegular", ["is_inline"] = (long)r["user_id"]! == MusicBotId } },
        "getSupergroupFullInfo" when NoteNews(method, r) is not null => FullInfo(-(long)r["supergroup_id"]!),
        "getSupergroup" => new()
        {
            ["@type"] = "supergroup",
            ["is_channel"] = (long)r["supergroup_id"]! is -ChannelId or -NewsId or -ArchivedChannelId or >= 2000,
            ["status"] = new JsonObject { ["@type"] = (long)r["supergroup_id"]! == -NewsId ? "chatMemberStatusMember" : (long)r["supergroup_id"]! == 1010 ? "chatMemberStatusLeft" : "chatMemberStatusCreator" },
            ["is_forum"] = (long)r["supergroup_id"]! == -ForumId
        },
        "getForumTopics" => Topics(),
        "searchChatMessages" => Search(
            (long)r["chat_id"]!, (int?)r["topic_id"]?["forum_topic_id"] ?? 0, (string?)r["query"] ?? "",
            (string?)r["filter"]?["@type"] ?? "", (long)r["from_message_id"]!),
        "searchMessages" when (string?)r["chat_type_filter"]?["@type"] == "searchMessagesChatTypeFilterChannel" => FindMusicInChannels(),
        "searchSavedMessages" => Search(SavedId, 0, (string?)r["query"] ?? "", "", (long)r["from_message_id"]!, TagOf(r["tag"]!)),
        "getSavedMessagesTags" => UsedTags(),
        "getMessageAvailableReactions" => new()
        {
            ["@type"] = "availableReactions", ["are_tags"] = (long)r["chat_id"]! == SavedId, ["unavailability_reason"] = (long)r["chat_id"]! == -1010 ? new JsonObject { ["@type"] = "reactionUnavailabilityReasonGuest" } : null, ["recent_reactions"] = new JsonArray(), ["popular_reactions"] = new JsonArray(),
            ["top_reactions"] = new JsonArray("👍 ❤ 🔥 🎉 😁 🤔 👀 💯 ⚡ 🏆 🎵 📌 🙏 👌 😍 🤝 ✍ 🆒 🫡 😎".Split(' ').Select(e => (JsonNode)new JsonObject { ["type"] = TagType(e), ["needs_premium"] = false }).ToArray())
        },
        "addMessageReaction" or "removeMessageReaction" => ChangeTag((long)r["chat_id"]!, (long)r["message_id"]!, TagOf(r["reaction_type"]!), method == "addMessageReaction"),
        "getCustomEmojiStickers" => new() { ["@type"] = "stickers", ["stickers"] = new JsonArray(new JsonObject { ["emoji"] = "🎧", ["full_type"] = new JsonObject { ["needs_repainting"] = false }, ["thumbnail"] = new JsonObject { ["file"] = File(50_777) } }) },
        "getChatSimilarChats" => new() { ["@type"] = "chats", ["chat_ids"] = new JsonArray(-1010, -1011, -1012) },
        "searchMessages" => SearchEverywhere((string?)r["query"] ?? "", (string?)r["filter"]?["@type"] ?? ""),
        "sendMessage" => Send((long)r["chat_id"]!, (int?)r["topic_id"]?["forum_topic_id"] ?? 0,
            (string?)r["input_message_content"]!["document"]?["document"]!["path"] ?? (string)r["input_message_content"]!["photo"]!["photo"]!["path"]!,
            (string)r["input_message_content"]!["@type"]! == "inputMessagePhoto"),
        "forwardMessages" => Forward((long)r["chat_id"]!, (int?)r["topic_id"]?["forum_topic_id"] ?? 0, r["message_ids"]!.AsArray()),
        "getNewsfeed" => News((long?)r["from_position"]?["message_id"] ?? long.MaxValue, (int)r["limit"]!),
        "getRecommendedNewsfeed" => Recommended((bool)r["refresh"]!),
        "searchRecommendedNewsfeed" => new() { ["@type"] = "newsfeedRecommendations", ["items"] = new JsonArray(Search(ChannelId, 0, (string)r["query"]!, "", 0)["messages"]!.AsArray().Select(m => (JsonNode)new JsonObject { ["@type"] = "newsfeedItemMessage", ["message"] = m!.DeepClone() }).ToArray()) },
        "getNewsfeedInterestCategories" => new()
        {
            ["@type"] = "newsfeedInterestCategories", ["selected_category_ids"] = new JsonArray(_topics.Select(t => (JsonNode)t).ToArray()),
            ["categories"] = new JsonArray("🎵 Музыка|🎬 Кино|💻 Технологии|🏛 Искусство|⚽ Спорт".Split('|').Select((t, i) => (JsonNode)new JsonObject { ["id"] = i + 1, ["emoji"] = t.Split(' ')[0], ["title"] = t.Split(' ')[1] }).ToArray())
        },
        "setNewsfeedInterestCategories" when NoteNews(method, r) is var done => SetTopics(r["category_ids"]!.AsArray(), done),
        "setNewsfeedChatIsHidden" when NoteNews(method, r) is var done => HideFromNews((long)r["chat_id"]!, (bool)r["is_hidden"]!, done),
        "getNewsfeedHiddenChats" => new() { ["@type"] = "newsfeedHiddenChats", ["next_offset"] = "", ["chats"] = new JsonArray(_hiddenFromNews.Select(id => (JsonNode)new JsonObject { ["chat_id"] = id }).ToArray()) },
        "toggleChatIsHiddenFromChatLists" when NoteNews(method, r) is not null => new() { ["@type"] = "chatJoinResultSuccess", ["chat_id"] = (long)r["chat_id"]! },
        "readNewsfeed" or "setNewsfeedMessageInterest" or "setNewsfeedRecommendedTabSelected" or "viewNewsfeedSponsoredMessage" or "clickNewsfeedSponsoredMessage" => NoteNews(method, r),
        "viewMessages" when (string?)r["source"]?["@type"] == "messageSourceNewsfeed" => NoteNews(method, r),
        "getNewsfeedSponsoredMessages" => NewsAds((bool)r["for_recommendations"]!),
        "getChatSponsoredMessages" => new() { ["@type"] = "sponsoredMessages", ["messages_between"] = 5, ["messages"] = _areAdsAllowed && (long)r["chat_id"]! == ChannelId ? new JsonArray(Sponsored(-3, 376, 2), Sponsored(-1, 391, 5), Sponsored(-2, 0, -1)) : (long)r["chat_id"]! == BotId ? new JsonArray(Sponsored(-4, 0, 1)) : [] },
        "getVideoMessageAdvertisements" when NoteAd(method, r) is not null => new()
        {
            ["@type"] = "videoMessageAdvertisements", ["start_delay"] = 1, ["between_delay"] = 3,
            ["advertisements"] = new JsonArray(Enumerable.Range(1, 2).Select(n => (JsonNode)new JsonObject
            {
                ["unique_id"] = n, ["title"] = $"Пример рекламы {n}", ["text"] = "Выдуманный текст рекламы поверх видео.", ["min_display_duration"] = 3, ["max_display_duration"] = 20, ["can_be_reported"] = true,
                ["sponsor"] = new JsonObject { ["url"] = "https://example.com/", ["info"] = "ООО «Пример»" }
            }).ToArray())
        },
        "getSearchSponsoredChats" => new() { ["@type"] = "sponsoredChats", ["chats"] = new JsonArray(new JsonObject { ["unique_id"] = 9, ["chat_id"] = -1010, ["sponsor_info"] = "ООО «Пример»" }) },
        "viewMessages" or "clickChatSponsoredMessage" or "viewVideoMessageAdvertisement" or "clickVideoMessageAdvertisement" or "viewSponsoredChat" or "openSponsoredChat" => NoteAd(method, r),
        "reportChatSponsoredMessage" or "reportVideoMessageAdvertisement" or "reportSponsoredChat" or "reportNewsfeedSponsoredMessage" => (string)r["option_id"]! == ""
            ? new() { ["@type"] = "reportSponsoredResultOptionRequired", ["title"] = "Что не так с рекламой?", ["options"] = new JsonArray(new JsonObject { ["id"] = "MQ==", ["text"] = "Обман" }, new JsonObject { ["id"] = "Mg==", ["text"] = "Скрыть рекламу" }) }
            : new() { ["@type"] = (string)r["option_id"]! == "MQ==" ? "reportSponsoredResultOk" : "reportSponsoredResultPremiumRequired" },
        "deleteMessages" => Delete((long)r["chat_id"]!, r["message_ids"]!.AsArray()),
        "getMessageProperties" => Properties((long)r["chat_id"]!, (long)r["message_id"]!),
        "downloadFile" when (int)r["file_id"]! is > 300 and < 50_000 && !_downloaded.Contains((int)r["file_id"]!) => DownloadSlowly((int)r["file_id"]!),
        "cancelDownloadFile" => CancelDownload((int)r["file_id"]!),
        "downloadFile" or "getFile" => Download((int)r["file_id"]!),
        _ => Error(400, "Not available in the demo")
    };

    // What the app tells Telegram about advertisements, for a look from outside.
    private JsonObject NoteAd(string method, JsonObject request)
    {
        System.IO.File.AppendAllText(Path.Combine(_files, "ads.txt"), $"{method} {request.ToJsonString()}\n");
        return new() { ["@type"] = "ok" };
    }

    private JsonObject Sponsored(long id, int picture, int color) => new()
    {
        ["message_id"] = id, ["title"] = $"Пример рекламы {-id}", ["button_text"] = "Перейти на сайт", ["accent_color_id"] = color, ["can_be_reported"] = true, ["is_recommended"] = id == -2,
        ["additional_info"] = "Выдуманная реклама для проверки программы.",
        ["sponsor"] = new JsonObject { ["url"] = id == -2 ? "https://t.me/example" : "https://example.com/", ["info"] = "ООО «Пример»", ["photo"] = id == -3 ? Message(ChannelId, 393, "")["content"]!["photo"]!.DeepClone() : null },
        ["content"] = picture == 0
            ? new JsonObject { ["@type"] = "messageText", ["text"] = new JsonObject { ["text"] = "Здесь стоит текст рекламы, который оплатил рекламодатель. Он бывает и таким длинным, что в низкой полоске под файлами не помещается в две строки, поэтому его можно раскрыть целиком и прочитать до конца, не покидая списка." } }
            : new JsonObject(Message(ChannelId, picture, "clip.mp4")["content"]!.AsObject().Where(p => p.Key != "caption").Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone()))) { ["caption"] = new JsonObject { ["text"] = "Короткий текст рекламы с картинкой." } }
    };

    private JsonObject Storage(long? _ = null) => new()
    {
        ["@type"] = "storageStatistics",
        ["size"] = _storage,
        ["count"] = (int)(_storage >> 21),
        ["by_chat"] = new JsonArray(new JsonObject { ["chat_id"] = ChannelId, ["size"] = _storage / 2, ["count"] = (int)(_storage >> 22) })
    };

    private static JsonObject Error(int code, string message) => new() { ["@type"] = "error", ["code"] = code, ["message"] = message };

    private static JsonArray ChatIds(string? list) => list switch
    {
        "chatListMain" => new(_created.Keys.Concat([SavedId, ForumId, ChannelId, EmptyId, PersonId, NewsId, BotId]).Select(id => (JsonNode)id).ToArray()),
        "chatListFolder" => [ForumId, ChannelId],
        "chatListArchive" => [ArchivedId, ArchivedChannelId],
        _ => []
    };

    // As in TDLib: a group or channel tells its reactions only after its full info. TEXPLORER_DEMO_REACTIONS=0: then it has none.
    private readonly HashSet<long> _knownInfo = [];
    private static readonly bool HasReactions = Environment.GetEnvironmentVariable("TEXPLORER_DEMO_REACTIONS") != "0";

    private bool IsReactionKnown(long chatId)
    {
        lock (_knownInfo)
            return chatId > 0 || HasReactions && _knownInfo.Contains(chatId);
    }

    private JsonObject FullInfo(long chatId)
    {
        lock (_knownInfo)
            _knownInfo.Add(chatId);
        return new() { ["@type"] = "supergroupFullInfo" };
    }

    private JsonObject Chat(long id) => new()
    {
        ["@type"] = "chat",
        ["id"] = id,
        ["title"] = id switch { ForumId => "Проект «Север»", ChannelId => "Дизайн-архив", EmptyId => "Пустой чат", PersonId => "Анна Смирнова", NewsId => "Чужие новости", ArchivedId => "Старый проект", BotId => "Погода", ArchivedChannelId => "Архив новостей", -1010 => "Тихая музыка", -1011 => "Новинки недели", -1012 => "Канал без музыки", _ => _created.GetValueOrDefault(id) ?? (_public.TryGetValue(id, out var of) ? $"{of} (Music Library)" : "Demo") },
        ["type"] = id > 0
            ? new JsonObject { ["@type"] = "chatTypePrivate", ["user_id"] = id }
            : new JsonObject { ["@type"] = "chatTypeSupergroup", ["supergroup_id"] = -id, ["is_channel"] = id != ForumId },
        ["available_reactions"] = IsReactionKnown(id) ? new JsonObject { ["@type"] = "chatAvailableReactionsAll" } : new JsonObject { ["@type"] = "chatAvailableReactionsSome", ["reactions"] = new JsonArray() },
        ["photo"] = id is ForumId or PersonId ? new JsonObject { ["small"] = new JsonObject { ["id"] = (int)(60_000 + Math.Abs(id)) } } : null
    };

    private static JsonObject Topics() => new()
    {
        ["@type"] = "forumTopics",
        ["topics"] = new JsonArray(new[] { "General", "Сметы", "Фото с объекта" }
            .Select((name, i) => (JsonNode)new JsonObject { ["info"] = new JsonObject { ["forum_topic_id"] = i + 1, ["name"] = name } })
            .ToArray())
    };

    // Both chats number their messages from 1, as channels do.
    private JsonObject SearchEverywhere(string query, string filter)
    {
        var found = Search(ChannelId, 0, query, filter, 0)["messages"]!.AsArray().Concat(Search(SavedId, 0, query, filter, 0)["messages"]!.AsArray()).Select(m => m!.DeepClone());
        return new() { ["@type"] = "foundMessages", ["messages"] = new JsonArray(found.ToArray()), ["next_offset"] = "" };
    }

    private string WordsOf(long chatId, long id, string name)
    {
        var content = Message(chatId, id, name)["content"]!;
        return (string?)(content["caption"] ?? content["text"])?["text"] ?? "";
    }

    private JsonObject Search(long chatId, int topicId, string query, string filter, long from, string? tag = null)
    {
        var count = chatId switch { SavedId => 230, <= -2000 => 0, -1012 => 0, EmptyId => 0, ChannelId => _channelCount, _ => 60 };
        var messages = _sent.Where(s => s.Value.Chat == chatId).Select(s => s.Key).OrderDescending()
            .Concat(Enumerable.Range(1, count).Select(n => (long)(count - n + 1)))
            .Where(id => !_deleted.Contains((chatId, id)))
            .Select(id => (Id: id, Name: NameOf(id)))
            .Where(m => from == 0 || m.Id < from)
            .Where(m => tag is null || _tags.GetValueOrDefault(m.Id)?.Contains(tag) == true)
            .Where(m => topicId == 0 || TopicOf(m.Id) == topicId)
            .Where(m => m.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || TypeOf(m.Id) == "messageAudio" && PerformerOf(chatId, m.Id).Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                WordsOf(chatId, m.Id, m.Name).Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Where(m => filter != "searchMessagesFilterAudio" || chatId != ChannelId || m.Id > 100_000 || m.Id % 40 is not (22 or 32)) // Pictures of an album, see Message.
            .Where(m => filter switch
            {
                "searchMessagesFilterDocument" => TypeOf(m.Id) == "messageDocument",
                "searchMessagesFilterPhotoAndVideo" => TypeOf(m.Id) is "messagePhoto" or "messageVideo",
                "searchMessagesFilterAudio" => TypeOf(m.Id) == "messageAudio",
                _ => true
            })
            .Take(60)
            .Select(m => (JsonNode)Message(chatId, m.Id, m.Name));
        return new() { ["@type"] = "foundChatMessages", ["messages"] = new JsonArray(messages.ToArray()), ["next_offset"] = "" };
    }

    // Tags of Saved Messages. A number is a custom emoji. "😎" is refused.
    private readonly Dictionary<long, List<string>> _tags = new() { [230] = ["👍"], [229] = ["❤", "🔥"], [227] = ["777"], [226] = ["👍", "❤", "🔥", "🎉"], [222] = ["🔥"], [150] = ["👍"], [40] = ["👍"] };

    private static JsonObject TagType(string tag) => char.IsAsciiDigit(tag[0]) ? new() { ["@type"] = "reactionTypeCustomEmoji", ["custom_emoji_id"] = tag } : new() { ["@type"] = "reactionTypeEmoji", ["emoji"] = tag };

    private static string TagOf(JsonNode type) => (string?)type["emoji"] ?? (string)type["custom_emoji_id"]!;

    private JsonObject TagInfo(long id) => new() { ["reactions"] = new JsonObject { ["are_tags"] = true, ["reactions"] = new JsonArray((_tags.GetValueOrDefault(id) ?? []).Select(t => (JsonNode)new JsonObject { ["type"] = TagType(t), ["total_count"] = 1, ["is_chosen"] = true }).ToArray()) } };

    private JsonObject UsedTags() => new() { ["@type"] = "savedMessagesTags", ["tags"] = new JsonArray(_tags.Values.SelectMany(t => t).GroupBy(t => t).OrderByDescending(g => g.Count()).Select(g => (JsonNode)new JsonObject { ["tag"] = TagType(g.Key), ["label"] = g.Key == "👍" ? "Работа" : "", ["count"] = g.Count() }).ToArray()) };

    private JsonObject ChangeTag(long chatId, long id, string tag, bool isOn)
    {
        if (tag == "😎")
            return Error(400, "REACTION_INVALID");
        if (chatId != SavedId)
        {
            var mine = _myReactions.TryGetValue((chatId, id), out var chosen) ? chosen : _myReactions[(chatId, id)] = [];
            mine.Remove(tag);
            if (isOn)
                mine.Add(tag);
            UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateMessageInteractionInfo", ["chat_id"] = chatId, ["message_id"] = id, ["interaction_info"] = ReactionInfo(chatId, id) }.ToJsonString());
            return new() { ["@type"] = "ok" };
        }
        var tags = _tags.TryGetValue(id, out var has) ? has : _tags[id] = [];
        tags.Remove(tag);
        if (isOn)
            tags.Add(tag);
        UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateMessageInteractionInfo", ["chat_id"] = chatId, ["message_id"] = id, ["interaction_info"] = TagInfo(id) }.ToJsonString());
        return new() { ["@type"] = "ok" };
    }

    private readonly Dictionary<(long, long), List<string>> _myReactions = [];

    private JsonObject ReactionInfo(long chatId, long id)
    {
        if (!IsReactionKnown(chatId))
            return [];
        var mine = _myReactions.GetValueOrDefault((chatId, id)) ?? [];
        var others = id % 3 == 0 ? new Dictionary<string, int>() : new() { ["👍"] = 1234, ["🔥"] = (int)(id % 90) + 1, ["777"] = 3 };
        foreach (var tag in mine)
            others[tag] = others.GetValueOrDefault(tag) + 1;
        var list = others.Select(o => (JsonNode)new JsonObject { ["type"] = TagType(o.Key), ["total_count"] = o.Value, ["is_chosen"] = mine.Contains(o.Key) }).ToList();
        if (id % 5 == 0)
            list.Insert(0, new JsonObject { ["type"] = new JsonObject { ["@type"] = "reactionTypePaid" }, ["total_count"] = 25, ["is_chosen"] = false });
        return new() { ["reactions"] = new JsonObject { ["@type"] = "messageReactions", ["are_tags"] = false, ["reactions"] = new JsonArray(list.ToArray()) } };
    }

    // The newsfeed. What the app tells Telegram about it is written to news.txt, for a look from outside.
    private readonly HashSet<int> _topics = [];
    private readonly HashSet<long> _hiddenFromNews = [];
    private long _nextRecommended = 380;
    private int _newsAds;

    private JsonObject NoteNews(string method, JsonObject request)
    {
        System.IO.File.AppendAllText(Path.Combine(_files, "news.txt"), $"{method} {request.ToJsonString()}\n");
        return new() { ["@type"] = "ok" };
    }

    private JsonObject SetTopics(JsonArray ids, JsonObject done)
    {
        _topics.Clear();
        _topics.UnionWith(ids.Select(id => (int)id!));
        return done;
    }

    private JsonObject HideFromNews(long chatId, bool isHidden, JsonObject done)
    {
        if (isHidden ? _hiddenFromNews.Add(chatId) : _hiddenFromNews.Remove(chatId))
            return done;
        return done;
    }

    private JsonObject News(long before, int limit) => new()
    {
        ["@type"] = "messages",
        ["messages"] = new JsonArray(Enumerable.Range(1, _channelCount).Select(n => (long)(_channelCount - n + 1)).Where(id => id < before && id > 300).Take(limit).Select(id => (JsonNode)Message(ChannelId, id, NameOf(id))).ToArray())
    };

    private JsonObject Recommended(bool refresh)
    {
        if (refresh)
            _nextRecommended = 380;
        var items = new List<JsonNode> { new JsonObject { ["@type"] = "newsfeedItemInterestCategories" } };
        for (var n = 0; n < 15 && _nextRecommended > 200; n++, _nextRecommended--)
        {
            var id = _nextRecommended;
            if (id % 40 == 34)
            {
                items.Add(new JsonObject { ["@type"] = "newsfeedItemMessageAlbum", ["messages"] = new JsonArray(Enumerable.Range(0, 5).Select(i => (JsonNode)Message(ChannelId, id - 4 + i, NameOf(id - 4 + i))).ToArray()) });
                _nextRecommended -= 4;
                continue;
            }
            var chat = id % 4 == 0 ? -1010 : ChannelId;
            if (!_hiddenFromNews.Contains(chat))
                items.Add(new JsonObject { ["@type"] = "newsfeedItemMessage", ["message"] = Message(chat, id, NameOf(id)) });
        }
        return new() { ["@type"] = "newsfeedRecommendations", ["items"] = new JsonArray(items.ToArray()) };
    }

    private bool _areAdsAllowed = true;

    private JsonObject AllowAds(bool isAllowed, JsonObject done)
    {
        _areAdsAllowed = isAllowed;
        return done;
    }

    private JsonObject NewsAds(bool recommended) => new()
    {
        ["@type"] = "newsfeedSponsoredMessages", ["messages_before_first"] = 3, ["messages_between"] = 2,
        ["messages"] = !_areAdsAllowed || ++_newsAds > 3 ? new JsonArray() : new JsonArray(Sponsored(-10 * _newsAds - 1, 0, 2), Sponsored(-10 * _newsAds - 2, 391, 5))
    };

    private readonly List<int> _myAudio = [.. Enumerable.Range(1, 59).Select(i => i * 5 + 2)];

    private JsonObject MyAudios(int offset) => new()
    {
        ["@type"] = "audios",
        ["total_count"] = _myAudio.Count,
        ["audios"] = new JsonArray(_myAudio.Skip(offset).Take(100).Select(id => Message(SavedId, id, NameOf(id))["content"]!["audio"]!.DeepClone()).ToArray())
    };

    private JsonObject ChangeMyAudio(int id, bool add)
    {
        _myAudio.Remove(id);
        if (add)
            _myAudio.Insert(0, id);
        return new() { ["@type"] = "ok" };
    }

    private static readonly SortedDictionary<long, string> _created = [];

    // A channel with "отказ" in its name is refused.
    private JsonObject CreateChannel(string title)
    {
        if (title.Contains("отказ"))
            return Error(400, "CHANNELS_TOO_MUCH");
        var id = -2000L - _created.Count;
        _created[id] = title;
        return Chat(id);
    }

    private JsonObject FindMusicInChannels() => new()
    {
        ["@type"] = "foundMessages",
        ["messages"] = new JsonArray(new[] { ChannelId, NewsId }.SelectMany(chat => Search(chat, 0, "", "searchMessagesFilterAudio", 0)["messages"]!.AsArray().Select(m => m!.DeepClone())).ToArray()),
        ["next_offset"] = ""
    };

    private int TopicOf(long id) => _sent.TryGetValue(id, out var sent) ? sent.Topic : (int)(id % 3) + 1;

    // Previews of photos, videos and tracks have ids from 50000.
    private static string TypeOf(long id) => _sentTracks.Contains(id) ? "messageAudio" : _sentPhotos.Contains(id) ? "messagePhoto" : id > 100_000 ? "messageDocument" : id > 50_000 ? "messagePhoto" : id % 25 == 1 ? "messageVideo" : (id % 5) switch { 1 or 3 => "messagePhoto", 2 => "messageAudio", _ => "messageDocument" };

    private string NameOf(long id) => _sent.TryGetValue(id, out var sent) ? Path.GetFileName(sent.Path) : (id % 5) switch
    {
        0 => id == UnavailableFileId ? "Недоступный файл.zip" : $"Договор № {id} с очень длинным названием приложения и подписями сторон.pdf",
        1 or 3 => id < 50_000 && TypeOf(id) == "messageVideo" ? $"video_{id}.mp4" : $"photo_{id}.jpg",
        2 => id % 20 == 12 ? $"Kuzma_Skryabin_-_Stari_fotografii_{id}_(live).wav" : $"Запись {id}.wav", // Without tags, see ["title"] below.
        _ => id % 20 == 4 ? $"Смета {id - 10} (1).xlsx" : $"Смета {id}.xlsx"
    };

    // Channels of performers, found by "name music". Nobody knows the neighbour.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> _public = new() { [-1100] = "ABBA" }; // Known after a restart too.

    private static JsonObject FindPublic(string query)
    {
        var name = query.Replace(" music", "").Replace(" музыка", "");
        var ids = new JsonArray(PersonId, -1012);
        if (!name.Contains("сосед", StringComparison.CurrentCultureIgnoreCase))
        {
            var id = _public.FirstOrDefault(p => p.Value == name).Key;
            _public.TryAdd(id = id == 0 ? -1100 - _public.Count : id, name);
            ids.Add(id);
        }
        return new() { ["@type"] = "chats", ["chat_ids"] = ids };
    }

    // Each music channel has its own circle of made-up performers, and a few are in both.
    private static readonly string[] Performers =
    [
        "Северный Ветер", "Paper Moons", "Лампа и Тень", "Velvet Harbor", "Тихий Океан 9", "Neon Foxes", "Марта Лис", "Glass Rivers", "Осень в Метро", "The Quiet Engines", "Дом у Маяка", "Solar Drift",
        "Иван Полночь", "Copper Birds", "Белый Шум", "Low Tide Club", "Анна Вереск", "Static Bloom", "Ночной Трамвай", "Echo Parade", "Три Реки", "Ivory Coastline", "Соль", "Kite Theory"
    ];

    private static string PerformerOf(long chatId, long id) => id % 4 == 0 ? "" : _public.TryGetValue(chatId, out var of) ? of : chatId >= -1001 ? $"Исполнитель {id % 3 + 1}" : Performers[(int)(id / 5 * 5 % (chatId == ChannelId ? 16 : 14)) + (chatId == ChannelId ? 0 : 10)];

    private JsonObject Message(long chatId, long id, string name)
    {
        var fileId = (int)id;
        var file = File(fileId);
        JsonObject content = TypeOf(id) switch
        {
            "messagePhoto" => new()
            {
                ["photo"] = new JsonObject
                {
                    ["sizes"] = new JsonArray(
                        new JsonObject { ["photo"] = File(50_000 + fileId), ["width"] = 320, ["height"] = 200 },
                        new JsonObject { ["photo"] = file, ["width"] = 1280, ["height"] = 800 })
                }
            },
            "messageAudio" => new()
            {
                ["audio"] = new JsonObject
                {
                    ["audio"] = file, ["file_name"] = name, ["mime_type"] = "audio/wav", ["duration"] = chatId < -1001 ? 200 : TrackSeconds, // Files are short, but the radio wants songs.
                    ["title"] = id % 4 == 0 ? "" : $"Композиция {id}", ["performer"] = PerformerOf(chatId, id),
                    ["album_cover_thumbnail"] = id % 2 == 0 ? new JsonObject { ["file"] = File(50_000 + fileId) } : null,
                    ["external_album_covers"] = id % 4 == 0 || id % 3 == 0 ? new JsonArray(
                        new JsonObject { ["width"] = 100, ["height"] = 100, ["file"] = File(50_000 + fileId) },
                        new JsonObject { ["width"] = 600, ["height"] = 600, ["file"] = File(60_000 + fileId) }) : new JsonArray()
                }
            },
            "messageVideo" => new()
            {
                ["video"] = new JsonObject
                {
                    ["video"] = file, ["file_name"] = name, ["mime_type"] = "video/mp4", ["duration"] = 75, ["width"] = 1280, ["height"] = 800,
                    ["thumbnail"] = new JsonObject { ["file"] = File(50_000 + fileId) }
                }
            },
            _ => new()
            {
                ["document"] = new JsonObject { ["document"] = file, ["file_name"] = name, ["mime_type"] = "application/octet-stream", ["thumbnail"] = id % 2 == 0 ? new JsonObject { ["file"] = File(50_000 + fileId) } : null }
            }
        };
        content["@type"] = TypeOf(id);
        content["caption"] = new JsonObject { ["text"] = id % 4 == 0 ? $"Подпись к файлу {id}" : "" };
        if (_stubs.TryGetValue(id, out var reason))
        {
            content["audio"]!["file_name"] = "placeholder.mp3";
            content["caption"] = new JsonObject { ["text"] = reason };
        }
        // The channel is a feed with real posts: 30-34 and 21-22 are albums, some messages have no file at all.
        var isPost = chatId == ChannelId && id < 100_000;
        var post = isPost ? id % 40 : -1;
        if (post is >= 30 and <= 34 or 21 or 22)
        {
            var (w, h) = (id % 3) switch { 0 => (800, 1200), 1 => (1280, 800), _ => (1000, 1000) };
            content = new() { ["@type"] = "messagePhoto", ["photo"] = new JsonObject { ["sizes"] = new JsonArray(new JsonObject { ["photo"] = File(50_000 + fileId), ["width"] = w, ["height"] = h }) } };
            content["caption"] = Formatted(post is 30 or 21 ? "Пять кадров со вчерашней съёмки. Полные размеры лежат в архиве." : "");
        }
        else if (post == 39)
        {
            var text = "Новый макет главной\n\nПоменяли сетку и **отступы**, старый вариант ~~не удаляем~~. Подробности на странице проекта и на example.com/notes.\n\nОтвет к задачке: ||сорок два||.";
            content = new() { ["@type"] = "messageText", ["text"] = Formatted(text) };
        }
        else if (post == 36)
            content = new() { ["@type"] = "messagePoll", ["poll"] = new JsonObject { ["question"] = Formatted("Какой вариант берём?"), ["options"] = new JsonArray(new JsonObject { ["text"] = Formatted("Светлый"), ["vote_percentage"] = 64 }, new JsonObject { ["text"] = Formatted("Тёмный"), ["vote_percentage"] = 36 }) } };
        else if (post == 35)
            content = new() { ["@type"] = "messageChatJoinByLink" };
        return new()
        {
            ["@type"] = "message",
            ["is_channel_post"] = chatId is ChannelId or NewsId,
            ["is_outgoing"] = id % 3 == 0 && chatId is not (ChannelId or NewsId),
            ["sender_id"] = new JsonObject { ["@type"] = "messageSenderUser", ["user_id"] = PersonId },
            ["media_album_id"] = post is >= 30 and <= 34 ? $"{id - post + 30}" : post is 21 or 22 ? $"{id - post + 21}" : "0",
            ["forward_info"] = post == 38 ? new JsonObject { ["origin"] = new JsonObject { ["@type"] = "messageOriginChannel", ["chat_id"] = NewsId } } : null,
            ["id"] = id,
            ["chat_id"] = chatId,
            ["date"] = id > 100_000 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 1_790_000_000 + id * 7_200,
            ["topic_id"] = chatId == ForumId ? new JsonObject { ["@type"] = "messageTopicForum", ["forum_topic_id"] = TopicOf(id) } : null,
            ["interaction_info"] = chatId == SavedId ? TagInfo(id) : ReactionInfo(chatId, id),
            ["content"] = content
        };
    }

    // **bold**, ~~crossed out~~, ||hidden|| and two links.
    private static JsonObject Formatted(string marked)
    {
        var entities = new JsonArray();
        var text = marked;
        foreach (var (mark, type) in new[] { ("**", "Bold"), ("~~", "Strikethrough"), ("||", "Spoiler") })
        {
            var from = text.IndexOf(mark, StringComparison.Ordinal);
            if (from < 0)
                continue;
            var to = text.IndexOf(mark, from + 2, StringComparison.Ordinal);
            text = text.Remove(to, 2).Remove(from, 2);
            entities.Add(new JsonObject { ["offset"] = from, ["length"] = to - from - 2, ["type"] = new JsonObject { ["@type"] = "textEntityType" + type } });
        }
        if (text.IndexOf("странице проекта", StringComparison.Ordinal) is > 0 and var page)
            entities.Add(new JsonObject { ["offset"] = page, ["length"] = 16, ["type"] = new JsonObject { ["@type"] = "textEntityTypeTextUrl", ["url"] = "https://example.com/project" } });
        if (text.IndexOf("example.com/notes", StringComparison.Ordinal) is > 0 and var link)
            entities.Add(new JsonObject { ["offset"] = link, ["length"] = 17, ["type"] = new JsonObject { ["@type"] = "textEntityTypeUrl" } });
        return new() { ["text"] = text, ["entities"] = entities };
    }

    private JsonObject File(int id)
    {
        var done = _downloaded.Contains(id);
        return new()
        {
            ["@type"] = "file",
            ["id"] = id,
            ["size"] = _sent.TryGetValue(id, out var sent) ? new FileInfo(sent.Path).Length
                : HasVideo(id) ? new FileInfo(SampleVideo).Length
                : TypeOf(id) == "messageVideo" ? 4
                : TypeOf(id) == "messageAudio" ? 44 + TrackSeconds * 16_000
                : TypeOf(id) == "messageDocument" && id % 20 == 4 ? 1000 + (long)(id - 10) * (id - 10) * 997 // The same table once more.
                : 1000 + (long)id * id * 997,
            ["local"] = new JsonObject
            {
                ["path"] = done ? PathOf(id) : "",
                ["is_downloading_completed"] = done,
                ["can_be_downloaded"] = true
            }
        };
    }

    private JsonObject Download(int id)
    {
        if (id == UnavailableFileId)
            return Error(400, "File is unavailable");
        if (!System.IO.File.Exists(PathOf(id)))
            System.IO.File.WriteAllBytes(PathOf(id), TypeOf(id) switch
            {
                "messagePhoto" => Picture(id),
                "messageAudio" => Tone(id),
                "messageVideo" when HasVideo(id) => System.IO.File.ReadAllBytes(SampleVideo),
                _ => "demo"u8.ToArray()
            });
        _downloaded.Add(id);
        return File(id);
    }

    private readonly HashSet<int> _loading = [];

    private JsonObject CancelDownload(int id)
    {
        _loading.Remove(id);
        return new() { ["@type"] = "ok" };
    }

    private JsonObject DownloadSlowly(int id)
    {
        if (!_loading.Add(id))
            return File(id);
        _ = Task.Run(async () =>
        {
            for (var step = 1; step <= 20; step++)
            {
                await Task.Delay(200);
                JsonObject file;
                lock (_lock)
                {
                    if (!_loading.Contains(id))
                        return;
                    file = step == 20 ? Download(id) : File(id);
                    if (step == 20)
                        _loading.Remove(id);
                }
                file["local"]!["is_downloading_active"] = step < 20;
                file["local"]!["downloaded_size"] = (long)file["size"]! * step / 20;
                UpdateReceived?.Invoke(new JsonObject { ["@type"] = "updateFile", ["file"] = file }.ToJsonString());
            }
        });
        return File(id);
    }

    private string PathOf(int id) => Path.Combine(_files, $"{id}{(TypeOf(id) == "messagePhoto" ? ".bmp" : Path.GetExtension(NameOf(id)))}");

    private const int TrackSeconds = 12;

    // A clip that comes with Windows. Odd videos stay broken files on purpose.
    private static readonly string SampleVideo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        @"SystemApps\Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy\media\oobe-intro.mp4");

    private static bool HasVideo(long id) => TypeOf(id) == "messageVideo" && id % 2 == 0 && System.IO.File.Exists(SampleVideo);

    // An almost silent tone, 8 kHz mono 16 bit.
    private static byte[] Tone(int id)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        var album = id % 2 == 0 ? System.Text.Encoding.ASCII.GetBytes("Dobryak\0") : []; // Every other track knows its album.
        writer.Write(36 + TrackSeconds * 16_000 + (album.Length > 0 ? 20 + album.Length : 0));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8_000);
        writer.Write(16_000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(TrackSeconds * 16_000);
        for (var i = 0; i < TrackSeconds * 8_000; i++)
            writer.Write((short)(20 * Math.Sin(i * (200 + id % 7 * 40) * Math.PI / 4_000)));
        if (album.Length > 0)
        {
            writer.Write("LIST"u8);
            writer.Write(12 + album.Length);
            writer.Write("INFOIPRD"u8);
            writer.Write(album.Length);
            writer.Write(album);
        }
        return stream.ToArray();
    }

    // A gradient with a grid as an uncompressed BMP; the hue depends on the file. Previews are small.
    private static byte[] Picture(int id)
    {
        var (width, height) = id > 60_000 ? (600, 600) : id > 50_000 ? (160, 100) : (1280, 800);
        var step = width / 160;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("BM"u8);
        writer.Write(54 + width * height * 4);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(new byte[24]);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                writer.Write(step > 1 && (x % 160 == 0 || y % 160 == 0)
                    ? [255, 255, 255, 255]
                    : [(byte)(id * 53 + x / step), (byte)(id * 97 + y / step), (byte)(id * 31 + 60), 255]);
        }
        return stream.ToArray();
    }
}
#endif
