using System.Text.Json;

namespace TExplorer;

internal sealed partial class TelegramService
{
    public static string MyAudioTitle => Tr("Мои аудиозаписи");

    /// <summary>The tracks of the user's own profile, the newest first.</summary>
    public async Task<List<TelegramMediaItem>> GetMyAudioAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var tracks = new List<TelegramMediaItem>();
        var userId = SavedMessagesChatId ?? throw new InvalidOperationException(Tr("Аккаунт ещё не загружен.")); // The chat with oneself has the id of the user.
        for (var offset = 0; ; offset += MyAudio.PageSize)
        {
            using var answer = JsonDocument.Parse(await SendTdlibAsync("getUserProfileAudios", MyAudio.BuildList(userId, offset), linked.Token).ConfigureAwait(false));
            if (IsError(answer.RootElement, out _) || !answer.RootElement.TryGetProperty("audios", out var audios))
                throw new InvalidOperationException(Tr("Не удалось загрузить аудиозаписи."));
            foreach (var audio in audios.EnumerateArray())
            {
                // A track of the profile belongs to no message: its file stands for one.
                var fileId = audio.GetProperty("audio").GetProperty("id").GetInt32();
                using var message = JsonDocument.Parse($$$"""{"id":{{{fileId}}},"date":0,"content":{"@type":"messageAudio","audio":{{{audio.GetRawText()}}} } }""");
                if (TryParseMediaItem(0, MyAudioTitle, message.RootElement, message.RootElement.GetProperty("content"), out var item))
                    tracks.Add(item);
            }
            if (audios.GetArrayLength() == 0 || tracks.Count >= ReadInt(answer.RootElement, "total_count"))
                return tracks;
        }
    }

    /// <returns>Why it did not work, or an empty string.</returns>
    public async Task<string> AddMyAudioAsync(TelegramMediaItem item)
    {
        var (title, performer) = ChatModes.TrackText(item.Name, item.PerformerOrTitle);
        return await ChangeMyAudioAsync("addProfileAudio", MyAudio.BuildAdd(item.FileId, item.DurationSeconds, title, performer)).ConfigureAwait(false);
    }

    public Task<string> RemoveMyAudioAsync(int fileId) => ChangeMyAudioAsync("removeProfileAudio", MyAudio.BuildRemove(fileId));

    private async Task<string> ChangeMyAudioAsync(string method, object request)
    {
        if (IsOffline)
            return Tr("Нет связи с Telegram.");
        using var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, _lifetime.Token).ConfigureAwait(false));
        return !IsError(answer.RootElement, out _) ? string.Empty
            : method == "addProfileAudio" ? Tr("Telegram не добавил этот трек. Возможно, автор канала запретил копировать файлы.") : Tr("Telegram не убрал трек. Попробуйте ещё раз.");
    }
}
