using Xunit;

namespace TExplorer.Tests;

public sealed class PictureEditTests
{
    // 3x2 picture; the blue channel numbers the pixels:
    //   1 2 3
    //   4 5 6
    private static byte[] Numbered(int count = 6) =>
        Enumerable.Range(1, count).SelectMany(i => new byte[] { (byte)i, 0, 0, 255 }).ToArray();

    private static string Show(PictureState state)
    {
        var (pixels, width, height) = PictureRenderer.Render(Numbered(), 3, 2, state);
        return string.Join('/', Enumerable.Range(0, height).Select(y =>
            string.Concat(Enumerable.Range(0, width).Select(x => pixels[(y * width + x) * 4]))));
    }

    private static PictureState Original => new PictureHistory(3, 2).Current;

    [Fact]
    public void TurnsAndFlipsLikeTheUserSeesThem()
    {
        Assert.Equal("123/456", Show(Original));
        Assert.Equal("41/52/63", Show(Original.TurnRight()));
        Assert.Equal("654/321", Show(Original.TurnRight().TurnRight()));
        Assert.Equal("36/25/14", Show(Original.TurnLeft()));
        Assert.Equal("321/654", Show(Original.Flip()));
        Assert.Equal("14/25/36", Show(Original.TurnRight().Flip()));
        Assert.Equal("63/52/41", Show(Original.TurnLeft().Flip()));
        Assert.Equal("63/52/41", Show(Original.Flip().TurnRight()));
        Assert.Equal("123/456", Show(Original.TurnRight().Flip().Flip().TurnLeft()));
    }

    [Fact]
    public void CropStaysOnTheSamePixelsWhenThePictureIsTurned()
    {
        var cropped = Original with { Crop = new PictureBox(1, 0, 2, 2) };
        Assert.Equal("23/56", Show(cropped));
        Assert.Equal("52/63", Show(cropped.TurnRight()));
        Assert.Equal("32/65", Show(cropped.Flip()));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void PointsOnTheScreenLeadBackToThePicture(int turns, bool mirrored)
    {
        var map = (Original with { Turns = turns, Mirrored = mirrored }).Orientation(300, 200).Then(0.5, 40, 7);
        var back = map.Invert().Apply(map.Apply(new PicturePoint(33, 150)));
        Assert.Equal(33, back.X, 6);
        Assert.Equal(150, back.Y, 6);
    }

    [Fact]
    public void UndoRedoAndWhatIsSaved()
    {
        var history = new PictureHistory(100, 50);
        Assert.False(history.IsUnsaved);
        history.Push(history.Current);
        Assert.False(history.CanUndo);

        history.Push(history.Current.TurnRight());
        history.Push(history.Current.Flip());
        Assert.True(history.IsUnsaved);
        history.MarkSaved(history.Current);
        Assert.False(history.IsUnsaved);

        history.Undo();
        Assert.True(history.IsUnsaved);
        Assert.True(history.CanRedo);
        history.Redo();
        Assert.False(history.IsUnsaved);
        history.Undo();
        history.Push(history.Current.TurnLeft());
        Assert.False(history.CanRedo);
        history.Undo();
        history.Undo();
        Assert.False(history.IsUnsaved);
    }

    [Fact]
    public void StrokesColourOnlyWhatTheyCoverAndDoNotTouchTheOriginal()
    {
        var source = new byte[40 * 20 * 4];
        var line = new PictureStroke(PictureTool.Pen, 0xFF8000, 4, [new(5, 10), new(30, 10)]);
        var state = new PictureHistory(40, 20).Current with { Strokes = [line] };
        var (pixels, _, _) = PictureRenderer.Render(source, 40, 20, state);

        Assert.Equal([0, 128, 255, 255], pixels.AsSpan((10 * 40 + 15) * 4, 4).ToArray());
        Assert.Equal(0, pixels[(15 * 40 + 15) * 4 + 3]);
        Assert.All(source, b => Assert.Equal(0, b));
    }

    [Fact]
    public void MarkerDoesNotGetDarkerWhereItCrossesItself()
    {
        var white = Enumerable.Repeat((byte)255, 40 * 40 * 4).ToArray();
        var cross = new PictureStroke(PictureTool.Marker, 0x000000, 6, [new(5, 20), new(35, 20), new(20, 5), new(20, 35)]);
        var (pixels, _, _) = PictureRenderer.Render(white, 40, 40, new PictureHistory(40, 40).Current with { Strokes = [cross] });
        Assert.Equal(pixels[(20 * 40 + 8) * 4], pixels[(20 * 40 + 20) * 4]);
        Assert.Equal(153, pixels[(20 * 40 + 8) * 4]);
    }

    [Fact]
    public void ADotAndLinesOutsideThePictureAreFine()
    {
        var state = new PictureHistory(10, 10).Current with
        {
            Strokes =
            [
                new(PictureTool.Pen, 0xFFFFFF, 4, [new(5, 5)]),
                new(PictureTool.Pen, 0xFFFFFF, 4, [new(-50, -50), new(-40, -40)]),
                new(PictureTool.Arrow, 0xFFFFFF, 2, [new(5, 5), new(5, 5)])
            ]
        };
        var (pixels, _, _) = PictureRenderer.Render(new byte[400], 10, 10, state);
        Assert.Equal(255, pixels[(5 * 10 + 5) * 4]);
        Assert.Equal(0, pixels[0]);
    }

    [Fact]
    public void TransparencyBecomesWhite()
    {
        byte[] pixels = [0, 0, 0, 0, 10, 20, 30, 128, 1, 2, 3, 255];
        PictureRenderer.PutOnWhite(pixels);
        Assert.Equal([255, 255, 255, 255, 137, 147, 157, 255, 1, 2, 3, 255], pixels);
    }

    [Fact]
    public void ArrowHeadIsAtTheEnd()
    {
        var lines = new PictureStroke(PictureTool.Arrow, 0, 5, [new(0, 0), new(50, 3), new(100, 0)]).Lines();
        Assert.Equal(2, lines.Count);
        Assert.Equal([new PicturePoint(0, 0), new PicturePoint(100, 0)], lines[0]);
        Assert.All([lines[1][0], lines[1][2]], p => Assert.InRange(p.X, 75, 95));
        Assert.Equal(-lines[1][0].Y, lines[1][2].Y, 6);
    }
}

public sealed class PictureCropTests
{
    private static readonly PictureBox Frame = new(20, 20, 60, 40);

    [Fact]
    public void HandlesAreFoundByTheirPlace()
    {
        Assert.Equal(CropHandle.Left | CropHandle.Top, PictureCrop.HitTest(Frame, new(18, 22), 5));
        Assert.Equal(CropHandle.Right, PictureCrop.HitTest(Frame, new(82, 40), 5));
        Assert.Equal(CropHandle.Move, PictureCrop.HitTest(Frame, new(50, 40), 5));
        Assert.Equal(CropHandle.None, PictureCrop.HitTest(Frame, new(90, 40), 5));
    }

    [Fact]
    public void FreeFrameStaysInsideAndDoesNotTurnInsideOut()
    {
        Assert.Equal(new PictureBox(0, 20, 80, 40), PictureCrop.Drag(Frame, CropHandle.Left, -500, 0, 100, 100, null));
        Assert.Equal(new PictureBox(64, 20, 16, 40), PictureCrop.Drag(Frame, CropHandle.Left, 500, 0, 100, 100, null));
        Assert.Equal(new PictureBox(40, 60, 60, 40), PictureCrop.Drag(Frame, CropHandle.Move, 500, 500, 100, 100, null));
        Assert.Equal(new PictureBox(0, 0, 9, 9), PictureCrop.Drag(new(0, 0, 9, 9), CropHandle.Right | CropHandle.Bottom, -5, -5, 9, 9, null));
    }

    [Theory]
    [InlineData((int)(CropHandle.Right | CropHandle.Bottom))]
    [InlineData((int)(CropHandle.Left | CropHandle.Top))]
    [InlineData((int)(CropHandle.Left))]
    [InlineData((int)(CropHandle.Bottom))]
    public void KeptShapeStaysInsideWhateverIsDragged(int dragged)
    {
        var handle = (CropHandle)dragged;
        foreach (var move in new[] { -300d, -30, -3, 7, 40, 300 })
        {
            var box = PictureCrop.Drag(Frame, handle, move, move, 100, 100, 1.5);
            Assert.Equal(1.5, box.Width / box.Height, 6);
            Assert.True(box.X >= -1e-9 && box.Y >= -1e-9 && box.Right <= 100 + 1e-9 && box.Bottom <= 100 + 1e-9, $"{handle} {move}: {box}");
            Assert.True(box.Width >= PictureCrop.MinSide);
        }
    }

    [Fact]
    public void LargestFrameOfAShape()
    {
        Assert.Equal(new PictureBox(50, 0, 100, 100), PictureCrop.Largest(200, 100, 1));
        Assert.Equal(new PictureBox(0, 25, 100, 50), PictureCrop.Largest(100, 100, 2));
    }

    [Fact]
    public void ResultHasAtLeastOneWholePixel()
    {
        Assert.Equal((9, 9, 1, 1), PictureCrop.ToPixels(new(9.6, 9.9, 0.1, 0.1), 10, 10));
        Assert.Equal((1, 2, 4, 3), PictureCrop.ToPixels(new(1.2, 1.9, 3.9, 3.2), 10, 10));
    }
}

public sealed class PictureViewTests
{
    [Fact]
    public void LargePictureIsFittedAndSmallOneIsNotEnlarged()
    {
        Assert.Equal(new PictureView(0.5, 0, 50), PictureView.Fit(1000, 400, 500, 300));
        Assert.Equal(new PictureView(1, 200, 100), PictureView.Fit(100, 100, 500, 300));
    }

    [Fact]
    public void PointUnderThePointerStaysThere()
    {
        var view = PictureView.Fit(1000, 600, 500, 300);
        var zoomed = view.ZoomAt(2, new(100, 80), 1000, 600, 500, 300);
        Assert.Equal((100 - view.X) / view.Zoom, (100 - zoomed.X) / zoomed.Zoom, 6);
        Assert.Equal((80 - view.Y) / view.Zoom, (80 - zoomed.Y) / zoomed.Zoom, 6);
        Assert.Equal(view, zoomed.ZoomAt(0.01, new(400, 10), 1000, 600, 500, 300));
    }

    [Fact]
    public void GlidingKeepsThePointUnderThePointer()
    {
        var from = PictureView.Fit(1000, 600, 500, 300);
        var to = from.ZoomAt(2, new(100, 80), 1000, 600, 500, 300);
        Assert.Equal(from, PictureView.Between(from, to, 0));
        Assert.Equal(to.X, PictureView.Between(from, to, 1).X, 6);
        var half = PictureView.Between(from, to, 0.5);
        Assert.Equal(1, half.Zoom, 6);
        Assert.Equal((100 - from.X) / from.Zoom, (100 - half.X) / half.Zoom, 6);
        Assert.Equal(new PictureView(1, 5, 0), PictureView.Between(new(1, 0, 0), new(1, 10, 0), 0.5));
    }

    [Fact]
    public void DraggingLeavesNoEmptySpaceBesideAPicture() => Assert.Equal(
        new PictureView(1, 0, -300), new PictureView(1, 80, -900).Keep(1000, 600, 500, 300));
}

public sealed class PictureFileTests
{
    [Theory]
    [InlineData("отпуск.JPG", "отпуск (изменено).jpg")]
    [InlineData("снимок.webp", "снимок (изменено).png")]
    [InlineData(".png", "Картинка (изменено).png")]
    public void EditedCopyGetsItsOwnName(string name, string expected) => Assert.Equal(expected, PictureFiles.EditedName(name));

    [Fact]
    public void LimitsOfAPhoto()
    {
        Assert.True(PictureFiles.FitsAsPhoto(4000, 3000, 5_000_000));
        Assert.False(PictureFiles.FitsAsPhoto(4000, 3000, 11_000_000));
        Assert.False(PictureFiles.FitsAsPhoto(8000, 3000, 1000));
        Assert.False(PictureFiles.FitsAsPhoto(2100, 100, 1000));
    }
}
