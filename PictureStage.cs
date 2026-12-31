using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace TExplorer;

internal enum PictureMode
{
    View,
    Crop,
    Draw
}

/// <summary>
/// Shows a picture with everything done to it: zoom, drag, crop frame and drawing. It never touches the file.
/// Finished actions are reported through <see cref="Edited"/>; the owner keeps the history and sets <see cref="State"/>.
/// </summary>
internal sealed partial class PictureStage : Grid
{
    private const double HandleReach = 14;
    private const double CropMargin = 28;

    private readonly Canvas _content = new();
    private readonly Canvas _strokes = new();
    private readonly MatrixTransform _transform = new();
    private readonly RectangleGeometry _contentClip = new();
    private readonly RectangleGeometry _stageClip = new();
    private readonly Image _placeholder = new() { Stretch = Stretch.Fill };
    private readonly Image _fitted = new() { Stretch = Stretch.Fill };
    private readonly Image _full = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private readonly Canvas _frame = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly RectangleGeometry _shadeOuter = new();
    private readonly RectangleGeometry _shadeInner = new();
    private readonly Rectangle _border = new() { StrokeThickness = 1.5, Stroke = White(255) };
    private readonly Line[] _thirds = [.. Enumerable.Range(0, 4).Select(_ => new Line { StrokeThickness = 1, Stroke = White(90) })];
    private readonly Path _corners = new() { StrokeThickness = 4, Stroke = White(255) };

    private int _width, _height;
    private double _fittedScale = 1;
    private Func<Task<BitmapImage>>? _loadFull;
    private PictureState _state = new(0, false, default, []);
    private PictureMode _mode;
    private PictureView _view = new(1, 0, 0);
    private bool _isFitted = true;
    private PictureView? _goal;
    private PictureView _glideFrom;
    private readonly System.Diagnostics.Stopwatch _glideTime = new();
    private Action<PicturePoint, PointerRoutedEventArgs>? _drag;
    private Action? _drop;
    private uint _dragPointer;

    public PictureStage()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Clip = _stageClip;
        _content.RenderTransform = _transform;
        _content.Clip = _contentClip;
        foreach (var layer in new UIElement[] { _placeholder, _fitted, _full, _strokes })
            _content.Children.Add(layer);

        _frame.Children.Add(new Path
        {
            Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)),
            Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { _shadeOuter, _shadeInner } }
        });
        foreach (var line in _thirds)
            _frame.Children.Add(line);
        _frame.Children.Add(_border);
        _frame.Children.Add(_corners);
        var holder = new Canvas { Children = { _content } };
        Children.Add(holder);
        Children.Add(_frame);

        SizeChanged += (_, _) =>
        {
            _stageClip.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            EndGlide();
            if (_isFitted)
                Fit();
            else
                Move(_view.Keep(Shown.Width, Shown.Height, Room.Width, Room.Height));
        };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, e) => EndDrag(e.Pointer.PointerId);
        PointerCaptureLost += (_, e) => EndDrag(e.Pointer.PointerId);
        PointerWheelChanged += OnWheel;
        Tapped += OnTapped;
        DoubleTapped += OnDoubleTapped;
        Unloaded += (_, _) => EndGlide();
    }

    public event Action<PictureState>? Edited;
    public event Action? ZoomChanged;
    public event Action? TappedOutside;

    public PictureTool Tool { get; set; }
    public uint Rgb { get; set; } = 0xFF3B30;

    /// <summary>Width of the brush on the screen, whatever the zoom.</summary>
    public double BrushWidth { get; set; } = 8;

    /// <summary>Shape of the crop frame to keep, as it is seen, or null.</summary>
    public double? CropRatio { get; set; }

    public double Zoom => _view.Zoom;
    public bool HasPicture => _loadFull is not null;

    public PictureState State
    {
        get => _state;
        set
        {
            EndGlide();
            var before = Shown;
            var redraw = !ReferenceEquals(_state.Strokes, value.Strokes);
            _state = value;
            if (redraw)
            {
                _strokes.Children.Clear();
                foreach (var stroke in value.Strokes)
                    AddStroke(stroke);
            }
            if (before == Shown && !_isFitted)
                Move(_view);
            else
                Fit();
        }
    }

    public PictureMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            _drag = null;
            _drop = null;
            EndGlide();
            _frame.Visibility = value == PictureMode.Crop ? Visibility.Visible : Visibility.Collapsed;
            Fit();
        }
    }

    /// <summary>A tiny blurred preview until the picture is here.</summary>
    public void ShowPlaceholder(ImageSource source, int width, int height)
    {
        if (HasPicture)
            return;
        _placeholder.Source = source;
        SetSize(width, height);
    }

    /// <param name="fitted">The picture decoded to about the size of the window: shrinking a large one while drawing would look jagged.</param>
    /// <param name="loadFull">All the pixels, asked for when the picture is enlarged.</param>
    public void Show(BitmapImage fitted, double fittedScale, Func<Task<BitmapImage>> loadFull, int width, int height)
    {
        _fitted.Source = fitted;
        _fittedScale = fittedScale;
        _loadFull = loadFull;
        _placeholder.Source = null;
        SetSize(width, height);
    }

    public void ZoomBy(double factor) => ZoomTo((_goal ?? _view).Zoom * factor, new PicturePoint(Room.Width / 2, Room.Height / 2));

    public void ToggleFit() => ToggleFit(new PicturePoint(Room.Width / 2, Room.Height / 2));

    private static SolidColorBrush White(byte alpha) => new(Microsoft.UI.ColorHelper.FromArgb(alpha, 255, 255, 255));

    private double PixelScale => XamlRoot?.RasterizationScale ?? 1;
    private double Inset => _mode == PictureMode.Crop ? CropMargin : 0;
    private Size Room => new(Math.Max(1, ActualWidth - 2 * Inset), Math.Max(1, ActualHeight - 2 * Inset));

    /// <summary>The part on show, in pixels of the turned picture: everything while cropping, otherwise the crop.</summary>
    private PictureBox ShownPixels
    {
        get
        {
            var (x, y, width, height) = PictureCrop.ToPixels(_state.Crop, Math.Max(1, _width), Math.Max(1, _height));
            return _state.Orientation(_width, _height).Apply(_mode == PictureMode.Crop
                ? new PictureBox(0, 0, _width, _height)
                : new PictureBox(x, y, width, height));
        }
    }

    // At zoom 1 a pixel of the picture is a pixel of the screen.
    private Size Shown => new(ShownPixels.Width / PixelScale, ShownPixels.Height / PixelScale);

    private PictureMap Map
    {
        get
        {
            var shown = ShownPixels;
            return _state.Orientation(_width, _height).Then(1, -shown.X, -shown.Y)
                .Then(_view.Zoom / PixelScale, _view.X + Inset, _view.Y + Inset);
        }
    }

    private void SetSize(int width, int height)
    {
        (_width, _height) = (width, height);
        foreach (var image in new[] { _placeholder, _fitted, _full })
            (image.Width, image.Height) = (width, height);
        _state = _state with { Crop = new PictureBox(0, 0, width, height) };
        Fit();
    }

    private void Fit()
    {
        if (_width == 0 || ActualWidth == 0)
            return;
        _isFitted = true;
        Move(PictureView.Fit(Shown.Width, Shown.Height, Room.Width, Room.Height));
    }

    private void ZoomTo(double zoom, PicturePoint at)
    {
        if (_width == 0)
            return;
        var view = (_goal ?? _view).ZoomAt(zoom, at, Shown.Width, Shown.Height, Room.Width, Room.Height);
        _isFitted = view.Zoom <= PictureView.Fit(Shown.Width, Shown.Height, Room.Width, Room.Height).Zoom * 1.001;
        Glide(view);
    }

    private void ToggleFit(PicturePoint at)
    {
        if (!_isFitted)
        {
            _isFitted = true;
            Glide(PictureView.Fit(Shown.Width, Shown.Height, Room.Width, Room.Height));
        }
        else
            ZoomTo((_goal ?? _view).Zoom < 0.99 ? 1 : 2, at);
    }

    private void Glide(PictureView to)
    {
        if (!Motion.IsOn)
        {
            Move(to);
            return;
        }
        if (_goal is null)
            CompositionTarget.Rendering += OnGlide;
        (_glideFrom, _goal) = (_view, to);
        _glideTime.Restart();
    }

    private void OnGlide(object? sender, object e)
    {
        var part = _glideTime.Elapsed.TotalMilliseconds / 180;
        if (part >= 1 || _goal is not { } goal)
            EndGlide();
        else
            Move(PictureView.Between(_glideFrom, goal, 1 - Math.Pow(1 - part, 3)));
    }

    // Also when something else begins: it must start from a settled view.
    private void EndGlide()
    {
        if (_goal is not { } goal)
            return;
        _goal = null;
        CompositionTarget.Rendering -= OnGlide;
        Move(goal);
    }

    private void Move(PictureView view)
    {
        if (_width == 0)
            return;
        _view = view;
        var map = Map;
        _transform.Matrix = new Matrix(map.XX, map.YX, map.XY, map.YY, map.DX, map.DY);
        var (x, y, width, height) = PictureCrop.ToPixels(_state.Crop, _width, _height);
        _contentClip.Rect = _mode == PictureMode.Crop ? new Rect(0, 0, _width, _height) : new Rect(x, y, width, height);
        if (_mode == PictureMode.Crop)
            MoveFrame(map.Apply(_state.Crop));
        if (view.Zoom > _fittedScale * 1.05)
            LoadFull();
        ZoomChanged?.Invoke();
    }

    private async void LoadFull()
    {
        if (_full.Source is not null || _loadFull is not { } load)
            return;
        try
        {
            _full.Source = new BitmapImage(); // Asked for only once.
            var picture = await load();
            _full.Source = picture;
            _full.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // The smaller one stays: less sharp, but it is the same picture.
        }
    }

    private void MoveFrame(PictureBox box)
    {
        _shadeOuter.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        _shadeInner.Rect = new Rect(box.X, box.Y, box.Width, box.Height);
        Canvas.SetLeft(_border, box.X);
        Canvas.SetTop(_border, box.Y);
        (_border.Width, _border.Height) = (box.Width, box.Height);
        for (var i = 0; i < 2; i++)
        {
            var (x, y) = (box.X + box.Width * (i + 1) / 3, box.Y + box.Height * (i + 1) / 3);
            (_thirds[i].X1, _thirds[i].X2, _thirds[i].Y1, _thirds[i].Y2) = (x, x, box.Y, box.Bottom);
            (_thirds[i + 2].X1, _thirds[i + 2].X2, _thirds[i + 2].Y1, _thirds[i + 2].Y2) = (box.X, box.Right, y, y);
        }

        var length = Math.Min(20, Math.Min(box.Width, box.Height) / 2);
        PathFigure Corner(double x, double y, int right, int down) => new()
        {
            StartPoint = new Point(x + right * length, y),
            IsFilled = false,
            Segments = { new LineSegment { Point = new Point(x, y) }, new LineSegment { Point = new Point(x, y + down * length) } }
        };
        _corners.Data = new PathGeometry
        {
            Figures = { Corner(box.X, box.Y, 1, 1), Corner(box.Right, box.Y, -1, 1), Corner(box.X, box.Bottom, 1, -1), Corner(box.Right, box.Bottom, -1, -1) }
        };
    }

    private void AddStroke(PictureStroke stroke)
    {
        foreach (var points in stroke.Lines())
        {
            var line = NewLine(stroke.Rgb, stroke.Width, stroke.Opacity);
            foreach (var p in points)
                line.Points.Add(new Point(p.X, p.Y));
            if (points.Count == 1)
                line.Points.Add(new Point(points[0].X + 0.01, points[0].Y)); // A single point is not drawn at all.
            _strokes.Children.Add(line);
        }
    }

    private static Polyline NewLine(uint rgb, double width, double opacity) => new()
    {
        Stroke = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
        StrokeThickness = width,
        Opacity = opacity,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round
    };

    // ---- Pointer

    private PicturePoint At(PointerRoutedEventArgs e) => Of(e.GetCurrentPoint(this).Position);

    private static PicturePoint Of(Point p) => new(p.X, p.Y);

    private bool IsOnPicture(PicturePoint p)
    {
        var box = Map.Apply(new PictureBox(_contentClip.Rect.X, _contentClip.Rect.Y, _contentClip.Rect.Width, _contentClip.Rect.Height));
        return p.X >= box.X && p.X <= box.Right && p.Y >= box.Y && p.Y <= box.Bottom;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(this).Properties;
        if (_width == 0 || _drag is not null || !(buttons.IsLeftButtonPressed || buttons.IsMiddleButtonPressed || buttons.IsRightButtonPressed))
            return;
        EndGlide();
        var start = At(e);
        var handle = _mode == PictureMode.Crop && buttons.IsLeftButtonPressed
            ? PictureCrop.HitTest(Map.Apply(_state.Crop), start, HandleReach)
            : CropHandle.None;
        if (_mode == PictureMode.Draw && buttons.IsLeftButtonPressed)
            BeginStroke(start);
        else if (handle != CropHandle.None)
            BeginCrop(start, handle);
        else
            BeginPan(start);
        if (CapturePointer(e.Pointer))
            _dragPointer = e.Pointer.PointerId;
        else
            _drag = null;
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is { } drag)
        {
            if (e.Pointer.PointerId == _dragPointer)
                drag(At(e), e);
            return;
        }
        ProtectedCursor = InputSystemCursor.Create(_mode switch
        {
            PictureMode.Draw => InputSystemCursorShape.Cross,
            PictureMode.Crop => PictureCrop.HitTest(Map.Apply(_state.Crop), At(e), HandleReach) switch
            {
                CropHandle.Move => InputSystemCursorShape.SizeAll,
                CropHandle.Left or CropHandle.Right => InputSystemCursorShape.SizeWestEast,
                CropHandle.Top or CropHandle.Bottom => InputSystemCursorShape.SizeNorthSouth,
                CropHandle.Left | CropHandle.Top or CropHandle.Right | CropHandle.Bottom => InputSystemCursorShape.SizeNorthwestSoutheast,
                CropHandle.None => InputSystemCursorShape.Arrow,
                _ => InputSystemCursorShape.SizeNortheastSouthwest
            },
            _ => InputSystemCursorShape.Arrow
        });
    }

    private void EndDrag(uint pointer)
    {
        if (_drag is null || pointer != _dragPointer)
            return;
        var drop = _drop;
        (_drag, _drop) = (null, null);
        ReleasePointerCaptures();
        drop?.Invoke();
    }

    private void BeginPan(PicturePoint start)
    {
        var view = _view;
        _drag = (p, _) => Move((view with { X = view.X + p.X - start.X, Y = view.Y + p.Y - start.Y })
            .Keep(Shown.Width, Shown.Height, Room.Width, Room.Height));
    }

    private void BeginCrop(PicturePoint start, CropHandle handle)
    {
        var orientation = _state.Orientation(_width, _height);
        var frame = orientation.Apply(_state.Crop);
        var back = Map.Invert();
        var from = orientation.Apply(back.Apply(start));
        var (width, height) = _state.Turns % 2 == 1 ? (_height, _width) : (_width, _height);
        var state = _state;
        _drag = (p, _) =>
        {
            var to = orientation.Apply(back.Apply(p));
            var box = PictureCrop.Drag(frame, handle, to.X - from.X, to.Y - from.Y, width, height, CropRatio);
            _state = state with { Crop = orientation.Invert().Apply(box) };
            MoveFrame(Map.Apply(_state.Crop));
        };
        _drop = () =>
        {
            if (_state.Crop != state.Crop)
                Edited?.Invoke(_state);
        };
    }

    private void BeginStroke(PicturePoint start)
    {
        var back = Map.Invert();
        var pixels = Map.Then(1, 0, 0); // The scale does not change while the button is held.
        var scale = Math.Sqrt(pixels.XX * pixels.XX + pixels.YX * pixels.YX);
        var points = new List<PicturePoint> { back.Apply(start) };
        PictureStroke Stroke() => new(Tool, Rgb, BrushWidth / scale, points);
        var shown = _strokes.Children.Count;
        Polyline? pen = null;
        void Redraw()
        {
            while (_strokes.Children.Count > shown)
                _strokes.Children.RemoveAt(_strokes.Children.Count - 1);
            AddStroke(Stroke());
            pen = _strokes.Children[^1] as Polyline;
        }

        Redraw();
        _drag = (_, e) =>
        {
            // The mouse moves more often than the window redraws; without the points between, curves get corners.
            foreach (var point in e.GetIntermediatePoints(this).Reverse())
            {
                var p = back.Apply(Of(point.Position));
                var last = points[^1];
                if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 1 / scale)
                    continue;
                points.Add(p);
                if (Tool != PictureTool.Arrow)
                    pen?.Points.Add(new Point(p.X, p.Y));
            }
            if (Tool == PictureTool.Arrow)
                Redraw();
        };
        _drop = () => Edited?.Invoke(_state with { Strokes = [.. _state.Strokes, Stroke()] });
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (_drag is not null)
            return;
        var at = At(e);
        ZoomTo((_goal ?? _view).Zoom * Math.Pow(1.2, e.GetCurrentPoint(this).Properties.MouseWheelDelta / 120.0), new PicturePoint(at.X - Inset, at.Y - Inset));
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_mode == PictureMode.View && !IsOnPicture(Of(e.GetPosition(this))))
            TappedOutside?.Invoke();
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_mode == PictureMode.View && IsOnPicture(Of(e.GetPosition(this))))
            ToggleFit(Of(e.GetPosition(this)));
    }
}
