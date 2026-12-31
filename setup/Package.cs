using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace TExplorer.Setup
{
    /// <summary>
    /// The installer is one file: the program, then a zip with TG-Media, then the length of the zip and a mark.
    /// Without the zip the same program is the uninstaller.
    /// </summary>
    internal static class Package
    {
        private static readonly byte[] Mark = Encoding.ASCII.GetBytes("TGMEDIA1");

        public static void Append(string program, string zip, string result)
        {
            using var output = File.Create(result);
            using (var input = File.OpenRead(program))
                input.CopyTo(output);
            using (var input = File.OpenRead(zip))
            {
                input.CopyTo(output);
                output.Write(BitConverter.GetBytes(input.Length), 0, 8);
            }
            output.Write(Mark, 0, Mark.Length);
        }

        /// <returns>Where the zip starts and how long it is, or null when there is none.</returns>
        public static (long Start, long Length)? Find(Stream file)
        {
            if (file.Length < 16)
                return null;
            var tail = new byte[16];
            file.Position = file.Length - 16;
            for (var read = 0; read < 16;)
                read += file.Read(tail, read, 16 - read);
            if (!tail.Skip(8).SequenceEqual(Mark))
                return null;
            var length = BitConverter.ToInt64(tail, 0);
            var start = file.Length - 16 - length;
            return length > 0 && start >= 0 ? (start, length) : ((long, long)?)null;
        }

        public static void CopyProgramOnly(string setup, string target)
        {
            using var input = File.OpenRead(setup);
            var left = Find(input)?.Start ?? input.Length;
            input.Position = 0;
            using var output = File.Create(target);
            var buffer = new byte[81920];
            while (left > 0 && input.Read(buffer, 0, (int)Math.Min(left, buffer.Length)) is var read && read > 0)
            {
                output.Write(buffer, 0, read);
                left -= read;
            }
        }
    }

    /// <summary>A part of a file as a stream of its own.</summary>
    internal sealed class Slice : Stream
    {
        private readonly Stream _file;
        private readonly long _start;

        public Slice(Stream file, long start, long length)
        {
            _file = file;
            _start = start;
            Length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length { get; }
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _file.Position = _start + Position;
            var read = _file.Read(buffer, offset, (int)Math.Min(count, Math.Max(0, Length - Position)));
            Position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length);

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Puts the files in place. The new version is unpacked next to the old one and the folders change places at the end, so
    /// a failure leaves the old version working. Files the user has put into the folder are never deleted.
    /// </summary>
    internal static class InstalledFiles
    {
        public const string App = "TG-Media.exe";
        public const string Uninstaller = "Uninstall.exe";
        public const string List = "installed-files.txt";

        /// <summary>An existing folder with other things in it is not taken over: the app gets a folder of its own there.</summary>
        public static string OwnFolder(string chosen)
        {
            var folder = Path.GetFullPath(chosen.Trim()).TrimEnd('\\');
            var isOurs = File.Exists(Path.Combine(folder, List));
            var isEmpty = !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();
            return Path.GetPathRoot(folder + "\\") is { } root && root.TrimEnd('\\') == folder || !isOurs && !isEmpty
                ? Path.Combine(folder + "\\", "TG-Media")
                : folder;
        }

        public static void Unpack(Stream zipStream, string target, string setup, Action<double> report)
        {
            using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
            var root = Path.GetFullPath(target) + "\\";
            var total = Math.Max(1, zip.Entries.Sum(e => e.Length));
            var names = new List<string> { Uninstaller, List };
            long done = 0;
            Directory.CreateDirectory(target);
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                var name = entry.FullName.Replace('/', '\\');
                var path = Path.GetFullPath(Path.Combine(root, name));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Tr("Повреждён файл установки."));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var input = entry.Open())
                using (var output = File.Create(path))
                    input.CopyTo(output);
                File.SetLastWriteTimeUtc(path, entry.LastWriteTime.UtcDateTime);
                names.Add(name);
                done += entry.Length;
                report((double)done / total);
            }
            if (!File.Exists(root + App))
                throw new InvalidDataException(Tr("Повреждён файл установки."));
            Package.CopyProgramOnly(setup, root + Uninstaller);
            File.WriteAllLines(root + List, names, Encoding.UTF8);
        }

        /// <summary>The new folder takes the place of the old one.</summary>
        public static void Swap(string fresh, string target)
        {
            var old = target + ".old";
            Remove(old);
            if (Directory.Exists(target))
            {
                if (Directory.Exists(old))
                    throw new IOException(Tr($"Мешает папка «{old}». Уберите её и повторите."));
                Directory.Move(target, old);
            }
            try
            {
                Directory.Move(fresh, target);
            }
            catch
            {
                if (Directory.Exists(old) && !Directory.Exists(target))
                    Directory.Move(old, target);
                throw;
            }
            if (!Directory.Exists(old))
                return;
            try
            {
                var ours = Ours(old);
                foreach (var file in Directory.GetFiles(old, "*", SearchOption.AllDirectories))
                {
                    var name = file.Substring(old.Length + 1);
                    var place = Path.Combine(target, name);
                    if (ours.Contains(name) || File.Exists(place))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                    File.Move(file, place);
                }
                Remove(old);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The new version is in place already; what is left goes next time.
            }
        }

        /// <summary>Deletes what was installed. The folder stays only when it holds something else.</summary>
        public static void Remove(string folder)
        {
            if (!File.Exists(Path.Combine(folder, List)))
                return;
            var ours = Ours(folder);
            foreach (var name in ours.Where(n => n != List))
                if (File.Exists(Path.Combine(folder, name)))
                    File.Delete(Path.Combine(folder, name));
            File.Delete(Path.Combine(folder, List)); // Last, so that an interrupted removal can be repeated.
            foreach (var inner in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Concat(new[] { folder }))
                if (!Directory.EnumerateFileSystemEntries(inner).Any())
                    Directory.Delete(inner);
        }

        private static HashSet<string> Ours(string folder)
        {
            var root = Path.GetFullPath(folder) + "\\";
            var list = Path.Combine(folder, List);
            return new HashSet<string>((File.Exists(list) ? File.ReadAllLines(list) : Array.Empty<string>())
                .Where(n => n.Length > 0 && !Path.IsPathRooted(n) && Path.GetFullPath(root + n).StartsWith(root, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        }
    }
}
