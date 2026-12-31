namespace TExplorer;

internal readonly record struct PicturePoint(double X, double Y);

internal readonly record struct PictureBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public static PictureBox Between(PicturePoint a, PicturePoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}

/// <summary>x' = XX·x + XY·y + DX, y' = YX·x + YY·y + DY</summary>
internal readonly record struct PictureMap(double XX, double XY, double YX, double YY, double DX, double DY)
{
    public PicturePoint Apply(PicturePoint p) => new(XX * p.X + XY * p.Y + DX, YX * p.X + YY * p.Y + DY);

    public PictureBox Apply(PictureBox b) =>
        PictureBox.Between(Apply(new PicturePoint(b.X, b.Y)), Apply(new PicturePoint(b.Right, b.Bottom)));

    /// <summary>Scales and moves the result of this map.</summary>
    public PictureMap Then(double scale, double dx, double dy) =>
        new(XX * scale, XY * scale, YX * scale, YY * scale, DX * scale + dx, DY * scale + dy);

    public PictureMap Invert()
    {
        var d = XX * YY - XY * YX;
        return new(YY / d, -XY / d, -YX / d, XX / d, (XY * DY - YY * DX) / d, (YX * DX - XX * DY) / d);
    }
}

internal enum PictureTool
{
    Pen,
    Marker,
    Arrow
}

/// <summary>A drawn line in the pixels of the original picture, so turning and cropping do not move it.</summary>
internal sealed record PictureStroke(PictureTool Tool, uint Rgb, double Width, IReadOnlyList<PicturePoint> Points)
{
    public double Opacity => Tool == PictureTool.Marker ? 0.4 : 1;

    /// <summary>Lines to draw: the drawn one, or the shaft and the head of an arrow.</summary>
    public IReadOnlyList<IReadOnlyList<PicturePoint>> Lines()
    {
        if (Tool != PictureTool.Arrow || Points.Count < 2)
            return [Points];
        var (from, to) = (Points[0], Points[^1]);
        var (dx, dy) = (from.X - to.X, from.Y - to.Y);
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.5)
            return [[from]];

        var head = Math.Min(Math.Max(Width * 4, 1), length * 0.6) / length;
        PicturePoint Side(double angle)
        {
            var (sin, cos) = Math.SinCos(angle);
            return new(to.X + (dx * cos - dy * sin) * head, to.Y + (dx * sin + dy * cos) * head);
        }
        return [[from, to], [Side(0.5), to, Side(-0.5)]];
    }
}

/// <summary>
/// Everything done to a picture. The picture is mirrored first and then turned clockwise.
/// The crop and the strokes are kept in the pixels of the original.
/// </summary>
internal sealed record PictureState(int Turns, bool Mirrored, PictureBox Crop, IReadOnlyList<PictureStroke> Strokes)
{
    public PictureState TurnRight() => this with { Turns = (Turns + 1) % 4 };

    public PictureState TurnLeft() => this with { Turns = (Turns + 3) % 4 };

    /// <summary>Left and right change places as the user sees them, whatever the picture has been turned to.</summary>
    public PictureState Flip() => this with { Turns = (4 - Turns) % 4, Mirrored = !Mirrored };

    /// <summary>From the original to the turned picture, both starting at 0.</summary>
    public PictureMap Orientation(double width, double height)
    {
        var (m, shift) = Mirrored ? (-1, width) : (1, 0d);
        return Turns switch
        {
            1 => new(0, -1, m, 0, height, shift),
            2 => new(-m, 0, 0, -1, width - shift, height),
            3 => new(0, 1, -m, 0, 0, width - shift),
            _ => new(m, 0, 0, 1, shift, 0)
        };
    }
}

/// <summary>Undo and redo. Every finished action is one step.</summary>
internal sealed class PictureHistory(int width, int height)
{
    private readonly List<PictureState> _states = [new(0, false, new PictureBox(0, 0, width, height), [])];
    private int _index;
    private PictureState? _saved;

    public PictureState Current => _states[_index];
    public bool CanUndo => _index > 0;
    public bool CanRedo => _index < _states.Count - 1;

    /// <summary>Whether closing would lose something: neither the original nor the last saved result.</summary>
    public bool IsUnsaved => _index > 0 && !ReferenceEquals(Current, _saved);

    public void Push(PictureState state)
    {
        if (state == Current)
            return;
        _states.RemoveRange(_index + 1, _states.Count - _index - 1);
        _states.Add(state);
        _index++;
    }

    public void Undo() => _index = Math.Max(0, _index - 1);

    public void Redo() => _index = Math.Min(_states.Count - 1, _index + 1);

    public void MarkSaved(PictureState state) => _saved = state;
}

[Flags]
internal enum CropHandle
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    Move = 16
}

/// <summary>The crop frame, in pixels of the picture as it is shown.</summary>
internal static class PictureCrop
{
    public const double MinSide = 16;

    public static CropHandle HitTest(PictureBox crop, PicturePoint p, double reach)
    {
        if (p.X < crop.X - reach || p.X > crop.Right + reach || p.Y < crop.Y - reach || p.Y > crop.Bottom + reach)
            return CropHandle.None;
        var handle = CropHandle.None;
        // In a tiny frame both edges are in reach: the nearer one wins.
        if (Math.Min(Math.Abs(p.X - crop.X), Math.Abs(p.X - crop.Right)) <= reach)
            handle |= Math.Abs(p.X - crop.X) < Math.Abs(p.X - crop.Right) ? CropHandle.Left : CropHandle.Right;
        if (Math.Min(Math.Abs(p.Y - crop.Y), Math.Abs(p.Y - crop.Bottom)) <= reach)
            handle |= Math.Abs(p.Y - crop.Y) < Math.Abs(p.Y - crop.Bottom) ? CropHandle.Top : CropHandle.Bottom;
        return handle == CropHandle.None ? CropHandle.Move : handle;
    }

    /// <param name="start">The frame when the drag began.</param>
    /// <param name="ratio">Width divided by height to keep, or null.</param>
    public static PictureBox Drag(PictureBox start, CropHandle handle, double dx, double dy, double width, double height, double? ratio)
    {
        if (handle == CropHandle.Move)
            return start with { X = Math.Clamp(start.X + dx, 0, width - start.Width), Y = Math.Clamp(start.Y + dy, 0, height - start.Height) };

        var (minWidth, minHeight) = (Math.Min(MinSide, width), Math.Min(MinSide, height));
        var (left, right) = (handle.HasFlag(CropHandle.Left), handle.HasFlag(CropHandle.Right));
        var (top, bottom) = (handle.HasFlag(CropHandle.Top), handle.HasFlag(CropHandle.Bottom));
        var x1 = left ? Math.Clamp(start.X + dx, 0, Math.Max(0, start.Right - minWidth)) : start.X;
        var x2 = right ? Math.Clamp(start.Right + dx, Math.Min(width, start.X + minWidth), width) : start.Right;
        var y1 = top ? Math.Clamp(start.Y + dy, 0, Math.Max(0, start.Bottom - minHeight)) : start.Y;
        var y2 = bottom ? Math.Clamp(start.Bottom + dy, Math.Min(height, start.Y + minHeight), height) : start.Bottom;
        if (ratio is not { } r)
            return new PictureBox(x1, y1, x2 - x1, y2 - y1);

        // The opposite edge stays; a side that is not dragged grows evenly around its middle.
        var (middleX, middleY) = (start.X + start.Width / 2, start.Y + start.Height / 2);
        var roomX = left ? start.Right : right ? width - start.X : 2 * Math.Min(middleX, width - middleX);
        var roomY = top ? start.Bottom : bottom ? height - start.Y : 2 * Math.Min(middleY, height - middleY);
        var wanted = !(left || right) ? (y2 - y1) * r
            : !(top || bottom) ? x2 - x1
            : Math.Max(x2 - x1, (y2 - y1) * r);
        var most = Math.Min(roomX, roomY * r);
        var w = Math.Clamp(wanted, Math.Min(most, Math.Max(minWidth, minHeight * r)), most);
        var h = w / r;
        return new PictureBox(
            left ? start.Right - w : right ? start.X : middleX - w / 2,
            top ? start.Bottom - h : bottom ? start.Y : middleY - h / 2, w, h);
    }

    /// <summary>The largest frame of this shape, in the middle.</summary>
    public static PictureBox Largest(double width, double height, double ratio)
    {
        var w = Math.Min(width, height * ratio);
        return new PictureBox((width - w) / 2, (height - w / ratio) / 2, w, w / ratio);
    }

    /// <summary>Whole pixels inside the picture, at least one.</summary>
    public static (int X, int Y, int Width, int Height) ToPixels(PictureBox crop, int width, int height)
    {
        var x = Math.Clamp((int)Math.Round(crop.X), 0, width - 1);
        var y = Math.Clamp((int)Math.Round(crop.Y), 0, height - 1);
        return (x, y,
            Math.Clamp((int)Math.Round(crop.Right), x + 1, width) - x,
            Math.Clamp((int)Math.Round(crop.Bottom), y + 1, height) - y);
    }
}

/// <summary>Where a picture is inside the viewer. Zoom 1 shows it pixel for pixel.</summary>
internal readonly record struct PictureView(double Zoom, double X, double Y)
{
    public const double MaxZoom = 8;

    /// <summary>The whole picture in the middle; a small one is not enlarged.</summary>
    public static PictureView Fit(double width, double height, double viewWidth, double viewHeight)
    {
        var zoom = Math.Min(1, Math.Min(viewWidth / width, viewHeight / height));
        return new PictureView(zoom, (viewWidth - width * zoom) / 2, (viewHeight - height * zoom) / 2);
    }

    /// <summary>The point under the pointer stays under it.</summary>
    public PictureView ZoomAt(double zoom, PicturePoint at, double width, double height, double viewWidth, double viewHeight)
    {
        zoom = Math.Clamp(zoom, Math.Min(Zoom, Fit(width, height, viewWidth, viewHeight).Zoom), MaxZoom);
        var k = zoom / Zoom;
        return new PictureView(zoom, at.X - (at.X - X) * k, at.Y - (at.Y - Y) * k).Keep(width, height, viewWidth, viewHeight);
    }

    /// <summary>A view on the way between two others. The zoom grows evenly to the eye, and one point stands still.</summary>
    public static PictureView Between(PictureView from, PictureView to, double part)
    {
        var zoom = from.Zoom * Math.Pow(to.Zoom / from.Zoom, part);
        var moved = Math.Abs(to.Zoom - from.Zoom) < 1e-9 ? part : (zoom - from.Zoom) / (to.Zoom - from.Zoom);
        return new PictureView(zoom, from.X + (to.X - from.X) * moved, from.Y + (to.Y - from.Y) * moved);
    }

    /// <summary>No empty space beside a large picture; a small one stays in the middle.</summary>
    public PictureView Keep(double width, double height, double viewWidth, double viewHeight)
    {
        static double Side(double position, double size, double view) =>
            size <= view ? (view - size) / 2 : Math.Clamp(position, view - size, 0);
        return this with { X = Side(X, width * Zoom, viewWidth), Y = Side(Y, height * Zoom, viewHeight) };
    }
}

internal static class PictureRenderer
{
    /// <summary>Applies everything to a copy. Pixels are premultiplied BGRA, rows from the top.</summary>
    public static (byte[] Pixels, int Width, int Height) Render(byte[] source, int width, int height, PictureState state)
    {
        var pixels = source;
        if (state.Strokes.Count > 0)
        {
            pixels = (byte[])source.Clone();
            foreach (var stroke in state.Strokes)
                Draw(pixels, width, height, stroke);
        }

        var (cropX, cropY, cropWidth, cropHeight) = PictureCrop.ToPixels(state.Crop, width, height);
        var turned = state.Turns % 2 == 1;
        var (outWidth, outHeight) = turned ? (cropHeight, cropWidth) : (cropWidth, cropHeight);
        var back = state.Orientation(cropWidth, cropHeight).Invert();
        var first = back.Apply(new PicturePoint(0.5, 0.5));
        var start = ((cropY + (int)Math.Floor(first.Y)) * (long)width + cropX + (int)Math.Floor(first.X)) * 4;
        var stepX = ((long)Math.Round(back.YX) * width + (long)Math.Round(back.XX)) * 4;
        var stepY = ((long)Math.Round(back.YY) * width + (long)Math.Round(back.XY)) * 4;

        var result = new byte[outWidth * outHeight * 4];
        Parallel.For(0, outHeight, y =>
        {
            var from = start + y * stepY;
            var to = y * outWidth * 4;
            for (var x = 0; x < outWidth; x++, from += stepX, to += 4)
                pixels.AsSpan((int)from, 4).CopyTo(result.AsSpan(to, 4));
        });
        return (result, outWidth, outHeight);
    }

    /// <summary>JPEG has no transparency; without this it would turn black.</summary>
    public static void PutOnWhite(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var white = (byte)(255 - pixels[i + 3]);
            for (var channel = 0; channel < 4; channel++)
                pixels[i + channel] = (byte)Math.Min(255, pixels[i + channel] + white);
        }
    }

    // The coverage is collected first, so a line that crosses itself does not get darker there.
    private static void Draw(byte[] pixels, int width, int height, PictureStroke stroke)
    {
        var radius = Math.Max(0.5, stroke.Width / 2);
        var lines = stroke.Lines();
        var points = lines.SelectMany(l => l).ToList();
        if (points.Count == 0)
            return;
        int Low(double value) => (int)Math.Max(0, Math.Floor(value - radius - 1));
        int High(double value, int size) => (int)Math.Min(size, Math.Ceiling(value + radius + 1));
        var (x0, y0) = (Low(points.Min(p => p.X)), Low(points.Min(p => p.Y)));
        var (x1, y1) = (High(points.Max(p => p.X), width), High(points.Max(p => p.Y), height));
        if (x0 >= x1 || y0 >= y1)
            return;

        var stride = x1 - x0;
        var coverage = new byte[stride * (y1 - y0)];
        foreach (var line in lines)
        {
            for (var i = 0; i < Math.Max(1, line.Count - 1); i++)
            {
                var (a, b) = (line[i], line[Math.Min(i + 1, line.Count - 1)]);
                var (dx, dy) = (b.X - a.X, b.Y - a.Y);
                var squared = dx * dx + dy * dy;
                var (left, right) = (Low(Math.Min(a.X, b.X)), High(Math.Max(a.X, b.X), width));
                for (var y = Low(Math.Min(a.Y, b.Y)); y < High(Math.Max(a.Y, b.Y), height); y++)
                {
                    for (var x = left; x < right; x++)
                    {
                        var (px, py) = (x + 0.5 - a.X, y + 0.5 - a.Y);
                        var t = squared == 0 ? 0 : Math.Clamp((px * dx + py * dy) / squared, 0, 1);
                        var (ex, ey) = (px - t * dx, py - t * dy);
                        var covered = (byte)(Math.Clamp(radius + 0.5 - Math.Sqrt(ex * ex + ey * ey), 0, 1) * 255);
                        ref var cell = ref coverage[(y - y0) * stride + x - x0];
                        cell = Math.Max(cell, covered);
                    }
                }
            }
        }

        var (red, green, blue) = ((byte)(stroke.Rgb >> 16), (byte)(stroke.Rgb >> 8), (byte)stroke.Rgb);
        Parallel.For(y0, y1, y =>
        {
            for (var x = x0; x < x1; x++)
            {
                var alpha = coverage[(y - y0) * stride + x - x0] / 255.0 * stroke.Opacity;
                if (alpha == 0)
                    continue;
                var at = (y * width + x) * 4;
                void Mix(int channel, byte color) =>
                    pixels[at + channel] = (byte)Math.Round(pixels[at + channel] * (1 - alpha) + color * alpha);
                Mix(0, blue);
                Mix(1, green);
                Mix(2, red);
                Mix(3, 255);
            }
        });
    }
}

internal static class PictureFiles
{
    /// <summary>
    /// The name of an edited copy. Only a JPEG stays a JPEG: other formats may be transparent or have no encoder in Windows.
    /// </summary>
    public static string EditedName(string name)
    {
        var isJpeg = Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".jfif";
        var plain = Path.GetFileNameWithoutExtension(name);
        return Tr($"{(string.IsNullOrWhiteSpace(plain) ? Tr("Картинка") : plain)} (изменено){(isJpeg ? ".jpg" : ".png")}");
    }

    /// <summary>Limits of Telegram for a picture sent as a photo. Beyond them it can only go as a file.</summary>
    public static bool FitsAsPhoto(int width, int height, long bytes) =>
        bytes <= 10_000_000 && width + height <= 10_000 && Math.Max(width, height) <= 20 * Math.Min(width, height);
}
