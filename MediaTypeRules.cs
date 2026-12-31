namespace TExplorer;

internal enum MediaType
{
    None,
    Photo,
    Video,
    Audio
}

/// <summary>
/// Decides what the built-in viewer opens. Photos, videos and music sent "as a file" arrive as documents,
/// so those are recognized by MIME type, limited to formats Windows decodes without extra codecs.
/// </summary>
internal static class MediaTypeRules
{
    public static MediaType Of(string kind, string mimeType) => kind switch
    {
        "Изображение" => MediaType.Photo,
        "Видео" or "Видеокружок" or "Анимация" => MediaType.Video,
        "Аудио" or "Голосовое" => MediaType.Audio,
        _ => mimeType.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/png" or "image/gif" or "image/bmp" => MediaType.Photo,
            "video/mp4" or "video/quicktime" => MediaType.Video,
            "audio/mpeg" or "audio/mp4" or "audio/x-m4a" or "audio/wav" or "audio/x-wav" or "audio/flac" or "audio/x-flac" => MediaType.Audio,
            _ => MediaType.None
        }
    };
}
