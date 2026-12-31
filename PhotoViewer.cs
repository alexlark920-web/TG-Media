using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;

namespace TExplorer;

// Photos fill the whole window, dark in any theme. The editor works on a copy: the photo in Telegram never changes.
public sealed partial class MainWindow
{
    private const long MaxEditedPixels = 100_000_000;

    private static readonly uint[] BrushColors = [0xFF3B30, 0xFF9500, 0xFFCC00, 0x34C759, 0x0A84FF, 0xAF52DE, 0xFFFFFF, 0x000000];

    private PhotoPage? _photo;

    private sealed class PhotoPage(TelegramMediaItem item, PictureStage stage)
    {
        public TelegramMediaItem Item => item;
        public PictureStage Stage => stage;
        public string? Path;
        public int Width, Height;

        /// <summary>Not null while the editor is open.</summary>
        public PictureHistory? History;
        public byte[]? Pixels;
        public bool IsBusy;
        public Action OnEdited = () => { };
        public Action MarkShape = () => { };
        public UIElement? ViewTools;
        public required TextBlock Status;
        public required ContentControl Tools;
        public required UIElement[] ViewOnly;
    }

    private void ShowPhoto(TelegramMediaItem item, IReadOnlyList<TelegramMediaItem> playlist, int index, CancellationToken ct)
    {
        var overlay = new Grid
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(245, 12, 13, 16)),
            Padding = new Thickness(0, Root.RowDefinitions[0].ActualHeight, 0, 0), // The window's own buttons stay on top.
            RequestedTheme = ElementTheme.Dark
        };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var stage = new PictureStage();
        Grid.SetRow(stage, 1);
        overlay.Children.Add(stage);

        // Top: what it is, and what can be done with the file.
        var header = new Grid { Padding = new Thickness(18, 10, 12, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = item.Name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        title.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", new[]
            {
                playlist.Count > 1 ? Tr($"{index + 1} из {playlist.Count}") : "",
                item.Date.LocalDateTime.ToString("d MMMM yyyy, HH:mm", Texts.Culture),
                item.Width > 0 && item.Height > 0 ? $"{item.Width} × {item.Height}" : "",
                item.Size > 0 ? FormatSize(item.Size) : ""
            }.Where(s => s.Length > 0)),
            FontSize = 12,
            Opacity = 0.65,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        header.Children.Add(title);

        var status = new TextBlock
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24, 0, 24, 0),
            MaxWidth = 720
        };
        var save = ViewerButton("\uE74E", Tr("Сохранить как…"), () => _ = SaveFileAsAsync(item, status));
        var open = ViewerButton("\uE8E5", Tr("Открыть в программе Windows"), () => _ = DownloadAndOpenAsync(item, status));
        var close = ViewerButton("\uE711", Tr("Закрыть (Esc)"), () => _ = LeavePhotoAsync(closeViewer: true));
        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { save, open, close } };
        Grid.SetColumn(headerButtons, 1);
        header.Children.Add(headerButtons);
        overlay.Children.Add(header);

        // Sides: the neighbours.
        Button Arrow(string glyph, string name, HorizontalAlignment side, int step)
        {
            var arrow = ViewerButton(glyph, name, () => StepViewer(step));
            (arrow.Width, arrow.Height, arrow.CornerRadius) = (44, 44, new CornerRadius(22));
            arrow.Background = ViewerPanelBrush();
            arrow.HorizontalAlignment = side;
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(14, 0, 14, 0);
            arrow.Visibility = playlist.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(arrow, 1);
            overlay.Children.Add(arrow);
            return arrow;
        }
        var previous = Arrow("\uE76B", Tr("Предыдущее (←)"), HorizontalAlignment.Left, -1);
        var next = Arrow("\uE76C", Tr("Следующее (→)"), HorizontalAlignment.Right, 1);

        // Bottom: the caption and the tools, which the editor replaces with its own.
        var caption = new ScrollViewer
        {
            MaxHeight = 72,
            MaxWidth = 720,
            Visibility = string.IsNullOrWhiteSpace(item.Caption) ? Visibility.Collapsed : Visibility.Visible,
            Content = new TextBlock { Text = item.Caption, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsTextSelectionEnabled = true }
        };
        var tools = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center, IsTabStop = false };
        var footer = new StackPanel { Spacing = 8, Padding = new Thickness(12, 10, 12, 14), Children = { caption, status, tools } };
        Grid.SetRow(footer, 2);
        overlay.Children.Add(footer);

        var page = new PhotoPage(item, stage)
        {
            Status = status,
            Tools = tools,
            ViewOnly = [.. new UIElement[] { save, open, previous, next, caption }.Where(e => e.Visibility == Visibility.Visible)]
        };
        _photo = page;
        stage.TappedOutside += CloseQuickLook;
        stage.Edited += state =>
        {
            page.History?.Push(state);
            page.OnEdited();
        };
        tools.Content = page.ViewTools = BuildPhotoTools(page);

        Grid.SetRowSpan(overlay, 2);
        _quickLookOverlay = overlay;
        if (!_isSteppingViewer)
            Motion.FadeIn(overlay);
        Motion.FadeOut(overlay);
        Root.Children.Add(overlay);
        close.Focus(FocusState.Programmatic);
        _ = LoadPhotoAsync(page, overlay, ct);
    }

    private static SolidColorBrush ViewerPanelBrush() => new(ColorHelper.FromArgb(235, 38, 40, 46));

    private static Button ViewerButton(string glyph, string name, Action onClick)
    {
        var button = new Button
        {
            Content = Icon(glyph, 15),
            Width = 38,
            Height = 36,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Border Pill(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var child in children)
            row.Children.Add(child);
        return new Border
        {
            Background = ViewerPanelBrush(),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = row
        };
    }

    private static Border Divider() => new()
    {
        Width = 1,
        Height = 20,
        Margin = new Thickness(6, 0, 6, 0),
        Background = new SolidColorBrush(ColorHelper.FromArgb(50, 255, 255, 255))
    };

    private static Button PillButton(object content, Action onClick, bool accent = false)
    {
        var button = new Button { Content = content, Height = 36, CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 0, 14, 0) };
        if (accent)
            button.Style = AccentButtonStyle;
        else
        {
            button.Background = new SolidColorBrush(Colors.Transparent);
            button.BorderThickness = new Thickness(0);
        }
        button.CornerRadius = new CornerRadius(18);
        button.Click += (_, _) => onClick();
        return button;
    }

    private UIElement BuildPhotoTools(PhotoPage page)
    {
        var stage = page.Stage;
        var percent = PillButton("100%", stage.ToggleFit);
        percent.MinWidth = 66;
        percent.Padding = new Thickness(6, 0, 6, 0);
        ToolTipService.SetToolTip(percent, Tr("По размеру окна или 100% (0)"));
        void ShowZoom() => percent.Content = $"{Math.Round(stage.Zoom * 100)}%";
        stage.ZoomChanged += ShowZoom;
        ShowZoom();
        return Pill(
            ViewerButton("\uE71F", Tr("Отдалить (−)"), () => stage.ZoomBy(1 / 1.25)),
            percent,
            ViewerButton("\uE8A3", Tr("Приблизить (+)"), () => stage.ZoomBy(1.25)),
            Divider(),
            ViewerButton("\uE7AD", Tr("Повернуть (R)"), () => stage.State = stage.State.TurnRight()),
            Divider(),
            PillButton(IconLabel("\uE70F", Tr("Изменить")), () => OpenEditor(page)));
    }

    // ---- Loading

    private async Task LoadPhotoAsync(PhotoPage page, Grid overlay, CancellationToken ct)
    {
        var item = page.Item;
        var ring = new ProgressRing { IsActive = true, Width = 36, Height = 36, IsHitTestVisible = false };
        Grid.SetRow(ring, 1);
        overlay.Children.Add(ring);
        try
        {
            if (!string.IsNullOrWhiteSpace(item.MiniThumbnailBase64) && item.Width > 0 && item.Height > 0)
                _ = ShowPhotoPlaceholderAsync(page, item.MiniThumbnailBase64);
            if (_telegramService is not { } service)
                return;

            var path = await service.DownloadFileAsync(item.FileId, null, ct, priority: 24);
            using var file = await OpenPictureAsync(path);
            var decoder = await BitmapDecoder.CreateAsync(file);
            var (width, height) = ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
            var pixelScale = Root.XamlRoot.RasterizationScale;
            var scale = Math.Min(1, Math.Min(Root.ActualWidth * pixelScale / width, Root.ActualHeight * pixelScale / height));
            var isShrunk = scale < 0.9;
            file.Seek(0);
            var fitted = new BitmapImage();
            if (isShrunk)
                fitted.DecodePixelWidth = Math.Max(1, (int)(width * scale));
            await fitted.SetSourceAsync(file);
            if (ct.IsCancellationRequested || _photo != page)
                return;
            (page.Path, page.Width, page.Height) = (path, width, height);
            page.Stage.Show(fitted, isShrunk ? scale : double.MaxValue, async () =>
            {
                using var again = await OpenPictureAsync(path);
                var full = new BitmapImage();
                await full.SetSourceAsync(again);
                return full;
            }, width, height);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException or ArgumentException)
        {
            if (_photo == page)
                page.Status.Text = Tr("Не удалось показать картинку. Попробуйте открыть её в программе Windows.");
        }
        finally
        {
            overlay.Children.Remove(ring);
        }
    }

    private async Task ShowPhotoPlaceholderAsync(PhotoPage page, string base64)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(Convert.FromBase64String(base64).AsBuffer());
            stream.Seek(0);
            var tiny = new BitmapImage();
            await tiny.SetSourceAsync(stream);
            page.Stage.ShowPlaceholder(tiny, page.Item.Width, page.Item.Height);
        }
        catch (Exception ex) when (ex is COMException or FormatException)
        {
            // Without it the ring alone is shown.
        }
    }

    private static async Task<IRandomAccessStream> OpenPictureAsync(string path) =>
        await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();

    // ---- Editor

    private void OpenEditor(PhotoPage page)
    {
        if (page.History is not null || !page.Stage.HasPicture)
            return;
        if ((long)page.Width * page.Height > MaxEditedPixels)
        {
            page.Status.Text = Tr("Картинка слишком большая для редактора.");
            return;
        }
        page.History = new PictureHistory(page.Width, page.Height);
        page.History.Push(page.Stage.State); // It may have been turned already.
        page.Status.Text = string.Empty;
        foreach (var element in page.ViewOnly)
            element.Visibility = Visibility.Collapsed;
        page.Tools.Content = BuildEditorTools(page, page.History);
    }

    private UIElement BuildEditorTools(PhotoPage page, PictureHistory history)
    {
        var stage = page.Stage;
        var options = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center, IsTabStop = false };
        var undo = ViewerButton("\uE7A7", Tr("Отменить (Ctrl+Z)"), () => StepHistory(page, back: true));
        var redo = ViewerButton("\uE7A6", Tr("Вернуть (Ctrl+Y)"), () => StepHistory(page, back: false));

        ToggleButton Choice(object content, string name)
        {
            var button = new ToggleButton { Content = content, Height = 36, MinWidth = 38, CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 0, 12, 0), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            return button;
        }

        var crop = Choice(IconLabel("\uE7A8", Tr("Обрезка")), Tr("Обрезка"));
        var draw = Choice(IconLabel("\uE76D", Tr("Рисование")), Tr("Рисование"));
        void SetMode(PictureMode mode)
        {
            stage.Mode = mode;
            crop.IsChecked = mode == PictureMode.Crop;
            draw.IsChecked = mode == PictureMode.Draw;
            options.Content = mode == PictureMode.Crop ? BuildCropOptions(page, Choice) : BuildBrushOptions(stage, Choice);
        }
        crop.Click += (_, _) => SetMode(PictureMode.Crop);
        draw.Click += (_, _) => SetMode(PictureMode.Draw);

        void Turn(Func<PictureState, PictureState> change, bool swapsSides)
        {
            if (swapsSides && stage.CropRatio is { } ratio)
                stage.CropRatio = 1 / ratio;
            history.Push(change(history.Current));
            page.OnEdited();
        }

        var send = PillButton(IconLabel("\uE724", Tr("Отправить…")), () => _ = SendEditedAsync(page), accent: true);
        send.Visibility = SendTarget(page.Item) is null ? Visibility.Collapsed : Visibility.Visible;
        page.OnEdited = () =>
        {
            stage.State = history.Current;
            undo.IsEnabled = history.CanUndo;
            redo.IsEnabled = history.CanRedo;
            page.Status.Text = string.Empty;
            page.MarkShape();
        };

        var turnLeft = ViewerButton("\uE7AD", Tr("Повернуть влево"), () => Turn(s => s.TurnLeft(), swapsSides: true));
        ((FontIcon)turnLeft.Content).RenderTransform = new ScaleTransform { ScaleX = -1, CenterX = 7.5 };
        var result = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                options,
                Pill(
                    PillButton(Tr("Отмена"), () => _ = LeavePhotoAsync(closeViewer: false)),
                    Divider(), crop, draw, Divider(),
                    turnLeft,
                    ViewerButton("\uE7AD", Tr("Повернуть вправо (R)"), () => Turn(s => s.TurnRight(), swapsSides: true)),
                    ViewerButton("\uE8AB", Tr("Отразить"), () => Turn(s => s.Flip(), swapsSides: false)),
                    Divider(), undo, redo, Divider(),
                    PillButton(IconLabel("\uE74E", Tr("Сохранить…")), () => _ = SaveEditedAsync(page)),
                    send)
            }
        };
        stage.CropRatio = null;
        SetMode(PictureMode.Crop);
        page.OnEdited();
        return result;
    }

    private UIElement BuildCropOptions(PhotoPage page, Func<object, string, ToggleButton> choice)
    {
        var stage = page.Stage;
        var buttons = new List<(ToggleButton Button, Func<double?> Ratio)>();
        void Mark()
        {
            // The nearest name for the shape: turning the picture turns 4:3 into 3:4.
            var isMarked = false;
            foreach (var (button, ratio) in buttons)
            {
                var isThis = !isMarked && (stage.CropRatio is { } kept ? ratio() is { } own && Math.Abs(own - kept) < 0.001 : ratio() is null);
                button.IsChecked = isThis;
                isMarked |= isThis;
            }
        }
        double Original() => stage.State.Turns % 2 == 1 ? (double)page.Height / page.Width : (double)page.Width / page.Height;
        void Add(string text, Func<double?> ratio)
        {
            var button = choice(text, Tr($"Рамка: {text}"));
            button.Click += (_, _) =>
            {
                stage.CropRatio = ratio();
                var (width, height) = stage.State.Turns % 2 == 1 ? (page.Height, page.Width) : (page.Width, page.Height);
                if (stage.CropRatio is { } shape && page.History is { } history)
                {
                    var box = PictureCrop.Largest(width, height, shape);
                    history.Push(history.Current with { Crop = history.Current.Orientation(page.Width, page.Height).Invert().Apply(box) });
                    page.OnEdited();
                }
                Mark();
            };
            buttons.Add((button, ratio));
        }
        Add(Tr("Свободно"), () => null);
        Add(Tr("Как у фото"), () => Original());
        foreach (var (w, h) in new[] { (1, 1), (4, 3), (3, 4), (16, 9), (9, 16) })
            Add($"{w}:{h}", () => (double)w / h);
        Mark();
        page.MarkShape = Mark; // Turning is done elsewhere and may change the shape.
        return Pill([.. buttons.Select(b => (UIElement)b.Button)]);
    }

    private static UIElement BuildBrushOptions(PictureStage stage, Func<object, string, ToggleButton> choice)
    {
        var row = new List<UIElement>();
        var tools = new List<(ToggleButton Button, PictureTool Tool)>
        {
            (choice(Icon("\uE76D", 15), Tr("Кисть")), PictureTool.Pen),
            (choice(Icon("\uE7E6", 15), Tr("Маркер")), PictureTool.Marker),
            (choice(Icon("\uE72A", 15), Tr("Стрелка")), PictureTool.Arrow)
        };
        void MarkTool()
        {
            foreach (var (button, tool) in tools)
                button.IsChecked = stage.Tool == tool;
        }
        foreach (var (button, tool) in tools)
        {
            button.Click += (_, _) =>
            {
                stage.Tool = tool;
                MarkTool();
            };
            row.Add(button);
        }
        MarkTool();
        row.Add(Divider());

        var names = new[] { Tr("Красный"), Tr("Оранжевый"), Tr("Жёлтый"), Tr("Зелёный"), Tr("Синий"), Tr("Фиолетовый"), Tr("Белый"), Tr("Чёрный") };
        var rings = new List<Border>();
        void MarkColor()
        {
            for (var i = 0; i < rings.Count; i++)
                rings[i].BorderBrush = new SolidColorBrush(BrushColors[i] == stage.Rgb ? Colors.White : Colors.Transparent);
        }
        for (var i = 0; i < BrushColors.Length; i++)
        {
            var rgb = BrushColors[i];
            var ring = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(2),
                Child = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
                    BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(70, 255, 255, 255)),
                    BorderThickness = new Thickness(1)
                }
            };
            var button = ViewerButton("", names[i], () =>
            {
                stage.Rgb = rgb;
                MarkColor();
            });
            button.Content = ring;
            button.Width = 32;
            rings.Add(ring);
            row.Add(button);
        }
        MarkColor();
        row.Add(Divider());

        var size = new Slider { Minimum = 2, Maximum = 48, Value = stage.BrushWidth, Width = 110, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(size, Tr("Толщина"));
        size.ValueChanged += (_, e) => stage.BrushWidth = e.NewValue;
        row.Add(size);
        return Pill([.. row]);
    }

    private static void StepHistory(PhotoPage page, bool back)
    {
        if (page.History is not { } history || !(back ? history.CanUndo : history.CanRedo))
            return;
        if (back)
            history.Undo();
        else
            history.Redo();
        page.Stage.CropRatio = null; // The frame that came back may have another shape.
        page.OnEdited();
    }

    /// <summary>Leaves the editor or closes the viewer. Work that is not saved is lost only after a question.</summary>
    private async Task LeavePhotoAsync(bool closeViewer)
    {
        if (_photo is not { IsBusy: false } page)
            return;
        if (page.History is { IsUnsaved: true } && !await AskAsync(Tr("Не сохранять изменения?"),
                new TextBlock { Text = Tr("Картинка в чате останется прежней, а правки пропадут."), TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                Tr("Не сохранять"), dangerous: true))
            return;
        if (_photo != page)
            return;
        if (closeViewer)
        {
            CloseQuickLook();
            return;
        }

        page.History = null;
        page.Pixels = null;
        page.OnEdited = () => { };
        page.Status.Text = string.Empty;
        page.Stage.State = new PictureHistory(page.Width, page.Height).Current;
        page.Stage.Mode = PictureMode.View;
        foreach (var element in page.ViewOnly)
            element.Visibility = Visibility.Visible;
        page.Tools.Content = page.ViewTools;
    }

    private bool OnPhotoKey(VirtualKey key, bool ctrl)
    {
        if (_photo is not { } page)
            return false;
        if (page.IsBusy || _isAsking)
            return true;
        switch (key)
        {
            case VirtualKey.Escape:
                _ = LeavePhotoAsync(closeViewer: page.History is null);
                return true;
            case VirtualKey.Add or (VirtualKey)0xBB:
                page.Stage.ZoomBy(1.25);
                return true;
            case VirtualKey.Subtract or (VirtualKey)0xBD:
                page.Stage.ZoomBy(1 / 1.25);
                return true;
            case VirtualKey.Number0 or VirtualKey.NumberPad0:
                page.Stage.ToggleFit();
                return true;
            case VirtualKey.R when page.History is { } history:
                if (page.Stage.CropRatio is { } ratio)
                    page.Stage.CropRatio = 1 / ratio;
                history.Push(history.Current.TurnRight());
                page.OnEdited();
                return true;
            case VirtualKey.R:
                page.Stage.State = page.Stage.State.TurnRight();
                return true;
            case VirtualKey.Z when ctrl:
                StepHistory(page, back: true);
                return true;
            case VirtualKey.Y when ctrl:
                StepHistory(page, back: false);
                return true;
            case VirtualKey.S when ctrl && page.History is not null:
                _ = SaveEditedAsync(page);
                return true;
            default:
                return page.History is not null; // The arrows must not turn the page under the editor.
        }
    }

    // ---- The result

    private async Task SaveEditedAsync(PhotoPage page)
    {
        if (page.IsBusy || page.History is not { } history)
            return;
        page.IsBusy = true;
        try
        {
            var name = PictureFiles.EditedName(SanitizeFileName(page.Item.Name));
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
            foreach (var extension in Path.GetExtension(name) == ".png" ? new[] { ".png", ".jpg" } : [".jpg", ".png"])
                picker.FileTypeChoices.Add(extension == ".png" ? "PNG" : "JPEG", [extension]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSaveFileAsync() is not { } target)
                return;
            var state = history.Current;
            var (path, _, _) = await WriteEditedAsync(page, state, Path.GetFileName(target.Path));
            await Task.Run(() => File.Copy(path, target.Path, overwrite: true));
            history.MarkSaved(state);
            page.Status.Text = Tr($"Сохранено: {target.Path}");
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            page.Status.Text = Tr("Не удалось сохранить картинку.");
        }
        finally
        {
            page.IsBusy = false;
        }
    }

    private async Task SendEditedAsync(PhotoPage page)
    {
        if (page.IsBusy || _isAsking || page.History is not { } history || SendTarget(page.Item) is not { } target)
            return;
        page.IsBusy = true;
        try
        {
            page.Status.Text = Tr("Готовим картинку…");
            var state = history.Current;
            var (path, width, height) = await WriteEditedAsync(page, state, PictureFiles.EditedName(SanitizeFileName(page.Item.Name)));
            page.Status.Text = string.Empty;
            if (await SendFilesAsync(target, [await StorageFile.GetFileFromPathAsync(path)], (width, height)))
            {
                history.MarkSaved(state);
                page.Status.Text = Tr($"Отправляется в {target.Target}. Ход виден в списке передач.");
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            page.Status.Text = Tr("Не удалось подготовить картинку.");
        }
        finally
        {
            page.IsBusy = false;
        }
    }

    /// <summary>The open chat, or the one the photo comes from when it was found in a folder or by search.</summary>
    private FilePage? SendTarget(TelegramMediaItem item) =>
        _filePage is not { } page ? null
        : page.Chat is not null ? page
        : FindChat(item.ChatId) is { } chat ? page with { Chat = chat }
        : null;

    /// <summary>Writes the edited copy into the outbox, which is emptied a day later.</summary>
    private async Task<(string Path, int Width, int Height)> WriteEditedAsync(PhotoPage page, PictureState state, string name)
    {
        if (page.Pixels is null)
        {
            using var file = await OpenPictureAsync(page.Path!);
            var decoder = await BitmapDecoder.CreateAsync(file);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            page.Pixels = data.DetachPixelData();
        }

        var isJpeg = Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg";
        var source = page.Pixels;
        var (pixels, width, height) = await Task.Run(() =>
        {
            var result = PictureRenderer.Render(source, page.Width, page.Height, state);
            if (isJpeg)
                PictureRenderer.PutOnWhite(result.Pixels);
            return result;
        });

        var folder = Path.Combine(_vm.DataDirectory, "outbox", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        await using var stream = File.Create(path);
        using var output = stream.AsRandomAccessStream();
        var encoder = isJpeg
            ? await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
                new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.92, Windows.Foundation.PropertyType.Single) })
            : await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, isJpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        return (path, width, height);
    }
}
