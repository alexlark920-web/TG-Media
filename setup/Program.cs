using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace TExplorer.Setup
{
    /// <summary>
    /// Without arguments: the installer window. /update: replaces the installed version and starts it again.
    /// /uninstall: removes it. /silent: no window, for checks. /dir:, /wait: (process id), /data (removal deletes the user's data too).
    /// </summary>
    internal static class Program
    {
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TG-Media";

        public static string Self { get; } = Assembly.GetExecutingAssembly().Location;
        public static Version Version { get; } = Assembly.GetExecutingAssembly().GetName().Version;
        public static string DefaultFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TG-Media");
        public static string DataFolder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TExplorer");

        [STAThread]
        private static int Main(string[] args)
        {
            string? Value(string name) => args.FirstOrDefault(a => a.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Substring(name.Length + 1).Trim('"');
            bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

            Texts.Use(SavedLanguage());
            using var input = File.OpenRead(Self);
            var hasPackage = Package.Find(input) is not null;
            input.Dispose();
            var folder = Value("/dir") ?? InstalledFolder() ?? DefaultFolder;
            var mode = Has("/uninstall") || !hasPackage ? SetupMode.Uninstall : Has("/update") ? SetupMode.Update : SetupMode.Install;
            int.TryParse(Value("/wait"), out var waitFor);

            // A program cannot delete its own file, so the removal runs from a copy.
            if (mode == SetupMode.Uninstall && string.Equals(Path.GetDirectoryName(Self), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                var copy = Path.Combine(Path.GetTempPath(), $"TG-Media-Uninstall-{Guid.NewGuid():N}.exe");
                File.Copy(Self, copy);
                Process.Start(new ProcessStartInfo(copy, $"/uninstall /dir:\"{folder}\" {(Has("/silent") ? "/silent" : "")} {(Has("/data") ? "/data" : "")}") { UseShellExecute = false });
                return 0;
            }

            if (Has("/silent"))
            {
                try
                {
                    WaitForExit(waitFor);
                    if (mode == SetupMode.Uninstall)
                        Uninstall(folder, Has("/data"));
                    else
                        Install(folder, desktopShortcut: false, register: !Has("/noreg"), _ => { });
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new SetupWindow(mode, folder, waitFor);
            app.Run(window);
            return window.HasFailed ? 1 : 0;
        }

        /// <summary>The language chosen in the app, if there is one.</summary>
        private static string? SavedLanguage()
        {
            try
            {
                var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(DataFolder, "view.preferences")), "\"language\":\\s*\"(\\w+)\"");
                return match.Success ? match.Groups[1].Value : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static string? InstalledFolder()
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") is string { Length: > 0 } folder && File.Exists(Path.Combine(folder, InstalledFiles.App)) ? folder : null;
        }

        public static void WaitForExit(int processId)
        {
            if (processId == 0)
                return;
            try
            {
                using var process = Process.GetProcessById(processId);
                process.WaitForExit(60000);
            }
            catch (ArgumentException) { } // Closed already.
        }

        /// <summary>Copies of the app that run from this folder.</summary>
        public static Process[] Running(string folder) => Process.GetProcessesByName("TG-Media").Where(p =>
        {
            try { return p.MainModule!.FileName.StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { return false; }
        }).ToArray();

        /// <summary>Asks the app to close as its own close button does: it finishes with Telegram's database first.</summary>
        public static bool CloseRunning(string folder)
        {
            foreach (var process in Running(folder))
                process.CloseMainWindow();
            for (var i = 0; i < 100 && Running(folder).Length > 0; i++)
                Thread.Sleep(200);
            return Running(folder).Length == 0;
        }

        public static void Install(string folder, bool desktopShortcut, bool register, Action<double> report)
        {
            if (!CloseRunning(folder))
                throw new IOException(Tr("TG-Media ещё открыта. Закройте её и повторите."));
            var fresh = folder + ".new";
            if (Directory.Exists(fresh))
                Directory.Delete(fresh, recursive: true); // Left from an installation that was cut off.
            try
            {
                using (var file = File.OpenRead(Self))
                {
                    var (start, length) = Package.Find(file) ?? throw new InvalidDataException(Tr("Повреждён файл установки."));
                    InstalledFiles.Unpack(new Slice(file, start, length), fresh, Self, report);
                }
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        InstalledFiles.Swap(fresh, folder);
                        break;
                    }
                    catch (IOException) when (attempt < 10)
                    {
                        Thread.Sleep(500); // An antivirus may still be reading the new files.
                    }
                }
            }
            catch
            {
                if (Directory.Exists(fresh))
                    Directory.Delete(fresh, recursive: true);
                throw;
            }
            if (!register)
                return;
            var app = Path.Combine(folder, InstalledFiles.App);
            CreateShortcut(Environment.SpecialFolder.Programs, app);
            if (desktopShortcut)
                CreateShortcut(Environment.SpecialFolder.DesktopDirectory, app);
            using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
            key.SetValue("DisplayName", "TG-Media");
            key.SetValue("DisplayVersion", Version.ToString(3));
            key.SetValue("Publisher", "AlexLark920");
            key.SetValue("DisplayIcon", app);
            key.SetValue("InstallLocation", folder);
            key.SetValue("UninstallString", $"\"{Path.Combine(folder, InstalledFiles.Uninstaller)}\" /uninstall");
            key.SetValue("EstimatedSize", (int)(new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        public static void Uninstall(string folder, bool withData)
        {
            if (!CloseRunning(folder))
                throw new IOException(Tr("TG-Media ещё открыта. Закройте её и повторите."));
            var app = Path.Combine(folder, InstalledFiles.App);
            InstalledFiles.Remove(folder);
            foreach (var place in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
                DeleteShortcut(place, app);
            if (string.Equals(InstallLocation(), folder, StringComparison.OrdinalIgnoreCase))
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
            if (withData && Directory.Exists(DataFolder))
                Directory.Delete(DataFolder, recursive: true);
        }

        private static string? InstallLocation()
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") as string;
        }

        private static string ShortcutPath(Environment.SpecialFolder place) => Path.Combine(Environment.GetFolderPath(place), "TG-Media.lnk");

        private static dynamic OpenShortcut(string path)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return shell.CreateShortcut(path);
        }

        private static void CreateShortcut(Environment.SpecialFolder place, string app)
        {
            var shortcut = OpenShortcut(ShortcutPath(place));
            shortcut.TargetPath = app;
            shortcut.WorkingDirectory = Path.GetDirectoryName(app);
            shortcut.Description = Tr("Файлы из Telegram");
            shortcut.Save();
        }

        // Only our own: a shortcut with the same name may lead to another copy.
        private static void DeleteShortcut(Environment.SpecialFolder place, string app)
        {
            var path = ShortcutPath(place);
            if (File.Exists(path) && string.Equals((string)OpenShortcut(path).TargetPath, app, StringComparison.OrdinalIgnoreCase))
                File.Delete(path);
        }
    }
}
