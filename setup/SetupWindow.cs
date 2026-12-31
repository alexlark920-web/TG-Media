using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Win32;

namespace TExplorer.Setup
{
    internal enum SetupMode { Install, Update, Uninstall }

    /// <summary>One small window in the look of TG-Media: the same logo, colours, capsules and soft movements.</summary>
    internal sealed class SetupWindow : Window
    {
        private readonly SetupMode _mode;
        private readonly int _waitFor;
        private readonly bool _dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        private readonly StackPanel _page = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(44, 0, 44, 36) };
        private readonly Button _close;
        private string _folder;
        private bool _isBusy;

        public bool HasFailed { get; private set; }

        public SetupWindow(SetupMode mode, string folder, int waitFor)
        {
            _mode = mode;
            _folder = folder;
            _waitFor = waitFor;
            Title = mode == SetupMode.Uninstall ? Tr("Удаление TG-Media") : mode == SetupMode.Update ? Tr("Обновление TG-Media") : Tr("Установка TG-Media");
            Width = 480;
            Height = mode == SetupMode.Install ? 520 : 440;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ink(0xF6F7FB, 0x1E1F22);
            Foreground = Ink(0x1B1D24, 0xF3F4F8);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Icon = Logo(32);
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0) });

            _close = Capsule("\uE8BB", isMain: false, Close);
            _close.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            _close.FontSize = 10;
            _close.Width = _close.Height = 32;
            _close.Padding = new Thickness(0);
            _close.Background = Brushes.Transparent;
            _close.HorizontalAlignment = HorizontalAlignment.Right;
            _close.VerticalAlignment = VerticalAlignment.Top;
            _close.Margin = new Thickness(8);
            AutomationProperties.SetName(_close, Tr("Закрыть"));
            WindowChrome.SetIsHitTestVisibleInChrome(_close, true);

            Content = new Grid { Children = { _page, _close } };
            SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                var round = 2;
                DwmSetWindowAttribute(handle, 33, ref round, 4); // Rounded corners, Windows 11 only.
                var dark = _dark ? 1 : 0;
                DwmSetWindowAttribute(handle, 20, ref dark, 4);
            };
            Closing += (_, e) => e.Cancel = _isBusy;
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    Close();
            };

            if (mode == SetupMode.Install)
                ShowWelcome();
            else if (mode == SetupMode.Uninstall)
                ShowRemoval();
            else
                Loaded += async (_, _) => await InstallAsync(false);
        }

        // ---- Pages

        private void ShowWelcome()
        {
            var isUpdate = File.Exists(Path.Combine(_folder, InstalledFiles.App));
            var place = new TextBlock { Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            void ShowPlace()
            {
                place.Text = _folder;
                place.ToolTip = _folder;
            }
            ShowPlace();
            var choose = Capsule(Tr("Изменить папку"), isMain: false, () =>
            {
                using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = Tr("Куда установить TG-Media"), SelectedPath = Path.GetDirectoryName(_folder) };
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return;
                _folder = InstalledFiles.OwnFolder(dialog.SelectedPath);
                ShowPlace();
            });
            choose.Height = 32;
            choose.FontSize = 13;
            DockPanel.SetDock(choose, Dock.Right);
            var shortcut = Check(Tr("Ярлык на рабочем столе"), true);
            Show(
                Picture(),
                Heading("TG-Media"),
                Note(isUpdate ? Tr($"Версия {Program.Version.ToString(3)}. Вход и настройки сохранятся.") : Tr("Файлы, фото и музыка из ваших чатов Telegram")),
                new Border
                {
                    Background = Card,
                    CornerRadius = new CornerRadius(22),
                    Padding = new Thickness(16, 6, 6, 6),
                    Margin = new Thickness(0, 26, 0, 0),
                    Child = new DockPanel { Children = { choose, place } }
                },
                shortcut,
                Wide(Capsule(isUpdate ? Tr("Обновить") : Tr("Установить"), isMain: true, async () => await InstallAsync(shortcut.IsChecked == true))));
        }

        private async Task InstallAsync(bool desktopShortcut)
        {
            var bar = new ProgressPill(Accent, Card);
            var status = Note(_mode == SetupMode.Update ? Tr("Закрываем старую версию…") : Tr("Копируем файлы…"));
            Show(Picture(), Heading(_mode == SetupMode.Update ? Tr("Обновляем") : Tr("Устанавливаем")), status, bar);
            await RunAsync(() =>
            {
                Program.WaitForExit(_waitFor);
                Program.Install(_folder, desktopShortcut, register: true, part => Dispatcher.BeginInvoke(new Action(() =>
                {
                    status.Text = part < 1 ? Tr($"Копируем файлы, {part:P0}") : Tr("Почти готово…");
                    bar.Show(part);
                })));
            }, () =>
            {
                if (_mode == SetupMode.Update)
                {
                    Launch();
                    return;
                }
                Show(Picture(), Heading(Tr("Готово")), Note(Tr("TG-Media установлена. Она есть в меню «Пуск».")), Wide(Capsule(Tr("Открыть TG-Media"), isMain: true, Launch)));
            }, async () => await InstallAsync(desktopShortcut));
        }

        private void ShowRemoval()
        {
            var data = Check(Tr("Удалить также вход, настройки и скачанные файлы"), false);
            var keep = Capsule(Tr("Отмена"), isMain: true, Close);
            Show(
                Picture(),
                Heading(Tr("Удалить TG-Media?")),
                Note(Tr("В Telegram ничего не изменится.")),
                data,
                Wide(Capsule(Tr("Удалить"), isMain: false, async () => await RemoveAsync(data.IsChecked == true))),
                Wide(keep, 10));
        }

        private async Task RemoveAsync(bool withData)
        {
            Show(Picture(), Heading(Tr("Удаляем")), Note(Tr("Закрываем программу и убираем файлы…")));
            await RunAsync(() => Program.Uninstall(_folder, withData),
                () => Show(Picture(), Heading(Tr("TG-Media удалена")), Note(withData ? Tr("Вход, настройки и скачанные файлы тоже удалены.") : Tr("Вход и скачанные файлы остались на компьютере.")), Wide(Capsule(Tr("Закрыть"), isMain: true, Close))),
                async () => await RemoveAsync(withData));
        }

        private async Task RunAsync(Action work, Action done, Action again)
        {
            _isBusy = true;
            _close.Visibility = Visibility.Collapsed;
            string? problem = null;
            try
            {
                await Task.Run(work);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is COMException)
            {
                problem = ex is UnauthorizedAccessException ? Tr("Нет доступа к папке. Выберите другую или закройте программу, которая её занимает.") : ex.Message;
            }
            _isBusy = false;
            _close.Visibility = Visibility.Visible;
            HasFailed = problem is not null;
            if (problem is null)
                done();
            else
                Show(Picture(), Heading(Tr("Не получилось")), Note(problem), Wide(Capsule(Tr("Повторить"), isMain: true, again)));
        }

        private void Launch()
        {
            // Through Explorer's shell, so that the app does not inherit anything from the installer.
            Process.Start(new ProcessStartInfo(Path.Combine(_folder, InstalledFiles.App)) { UseShellExecute = true, WorkingDirectory = _folder });
            Close();
        }

        // ---- Looks

        private SolidColorBrush Ink(int light, int dark)
        {
            var c = _dark ? dark : light;
            return new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
        }

        private Brush Accent => Ink(0x005FB8, 0x4CC2FF);
        private Brush OnAccent => Ink(0xFFFFFF, 0x0B1A24);
        private Brush Card => Ink(0xE8EBF2, 0x2B2D32);
        private Brush CardHover => Ink(0xDDE1EA, 0x363940);
        private Brush Muted => Ink(0x5B6170, 0xA9AFBD);

        private void Show(params UIElement[] parts)
        {
            _page.Children.Clear();
            foreach (var part in parts)
                _page.Children.Add(part);
            if (!SystemParameters.ClientAreaAnimation)
                return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(280);
            var move = new TranslateTransform();
            _page.RenderTransform = move;
            _page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, time) { EasingFunction = ease });
        }

        private static BitmapSource Logo(int size)
        {
            using var stream = typeof(SetupWindow).Assembly.GetManifestResourceStream("app.ico")!;
            var frames = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
            return frames.OrderBy(f => f.PixelWidth).FirstOrDefault(f => f.PixelWidth >= size) ?? frames.OrderBy(f => f.PixelWidth).Last();
        }

        private static UIElement Picture()
        {
            var picture = new Image { Source = Logo(256), Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            return picture;
        }

        private static TextBlock Heading(string text) => new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0)
        };

        private TextBlock Note(string text) => new TextBlock
        {
            Text = text,
            Foreground = Muted,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };

        private CheckBox Check(string text, bool isOn) => new CheckBox
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            IsChecked = isOn,
            Foreground = Foreground,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 18, 0, 0),
            Template = CheckTemplate()
        };

        // A round mark, as elsewhere in the app; the standard box of WPF looks like Windows 7.
        private ControlTemplate CheckTemplate()
        {
            var mark = new FrameworkElementFactory(typeof(TextBlock)) { Name = "Mark" };
            mark.SetValue(TextBlock.TextProperty, "\uE73E");
            mark.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"));
            mark.SetValue(TextBlock.FontSizeProperty, 11.0);
            mark.SetValue(TextBlock.ForegroundProperty, OnAccent);
            mark.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            mark.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            mark.SetValue(VisibilityProperty, Visibility.Hidden);
            var box = new FrameworkElementFactory(typeof(Border)) { Name = "Box" };
            box.SetValue(WidthProperty, 20.0);
            box.SetValue(HeightProperty, 20.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            box.SetValue(Border.BackgroundProperty, Card);
            box.SetValue(Border.BorderBrushProperty, Muted);
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            box.AppendChild(mark);
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(MarginProperty, new Thickness(10, 0, 0, 0));
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var row = new FrameworkElementFactory(typeof(DockPanel));
            row.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            row.AppendChild(box);
            row.AppendChild(content);
            var template = new ControlTemplate(typeof(CheckBox)) { VisualTree = row };
            var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(VisibilityProperty, Visibility.Visible, "Mark"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, Accent, "Box"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "Box"));
            template.Triggers.Add(on);
            return template;
        }

        private static Button Wide(Button button, double top = 24)
        {
            button.Height = 44;
            button.Margin = new Thickness(0, top, 0, 0);
            return button;
        }

        private Button Capsule(string text, bool isMain, Action action)
        {
            var frame = new FrameworkElementFactory(typeof(Border)) { Name = "Frame" };
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(22));
            frame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            frame.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding(nameof(Padding)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            frame.AppendChild(content);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(isMain ? new Setter(OpacityProperty, 0.9, "Frame") : new Setter(Border.BackgroundProperty, CardHover, "Frame"));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(OpacityProperty, 0.75, "Frame"));
            template.Triggers.Add(pressed);
            var button = new Button
            {
                Content = text,
                Template = template,
                Background = isMain ? Accent : Card,
                Foreground = isMain ? OnAccent : Foreground,
                FontWeight = isMain ? FontWeights.SemiBold : FontWeights.Normal,
                Padding = new Thickness(16, 0, 16, 0),
                Cursor = Cursors.Hand,
                IsDefault = isMain
            };
            button.Click += (_, _) => action();
            return button;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private sealed class ProgressPill : Grid
        {
            private readonly Border _done;

            public ProgressPill(Brush accent, Brush rest)
            {
                Height = 8;
                Margin = new Thickness(0, 28, 0, 0);
                _done = new Border { Background = accent, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                Children.Add(new Border { Background = rest, CornerRadius = new CornerRadius(4) });
                Children.Add(_done);
                AutomationProperties.SetName(this, Tr("Ход установки"));
            }

            public void Show(double part) =>
                _done.BeginAnimation(WidthProperty, new DoubleAnimation(ActualWidth * part, TimeSpan.FromMilliseconds(200)));
        }
    }
}
