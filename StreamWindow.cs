namespace TExplorer;

/// <summary>The part of a file that is on the disk while the rest is still being downloaded.</summary>
internal static class StreamWindow
{
    /// <summary>
    /// How many bytes to give for a request, or 0 to wait for more. Never less than was asked for, except at the end of the file:
    /// the Windows parser of fragmented MP4 (music from YouTube) takes a short answer for a broken file.
    /// </summary>
    public static int Readable(long position, int wanted, long offset, long downloaded) =>
        wanted > 0 && position >= offset && position + wanted <= offset + downloaded ? wanted : 0;
}
