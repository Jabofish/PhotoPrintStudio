using PhotoPrintStudio.Core.Imaging;
using PhotoPrintStudio.Core.Models;
using PhotoPrintStudio.Core.Rendering;
using SkiaSharp;
using Xunit;

namespace PhotoPrintStudio.Tests;

public class SingleCropWorkflowTests
{
    private static SKBitmap CreateSolidBitmap(int w, int h, SKColor color)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        bmp.Erase(color);
        return bmp;
    }

    [Fact]
    public void SquarePhotoInRectangularFrame_FitAndZoomOutBelowOne_ShouldRenderWholeSquareWithPaperMargins()
    {
        using var squareImg = CreateSolidBitmap(600, 600, new SKColor(30, 120, 220));
        var asset = new PhotoAsset
        {
            Id = "sq_1",
            PixelWidth = 600,
            PixelHeight = 600,
            EditState = new PhotoEditState()
        };

        // 150x100 mm 矩形格位（3:2 横版）
        var (fit, zoom, panX, panY) = CropGeometryHelper.ComputeFitPreset(600, 600, 0, 0, 150, 100);
        Assert.Equal(FitMode.Contain, fit);
        Assert.Equal(1.0, zoom, 3);
        Assert.Equal(0.0, panX, 3);
        Assert.Equal(0.0, panY, 3);

        asset.EditState.FitMode = fit;
        asset.EditState.Zoom = zoom;
        asset.EditState.PanX = panX;
        asset.EditState.PanY = panY;

        var sheet = new PrintSheet
        {
            PaperWidthMm = 150,
            PaperHeightMm = 100,
            CanvasBackgroundHex = "#FFFFFF",
            CropMarkStyle = CropMarkStyle.None,
            Slots = [new LayoutSlot { XMm = 0, YMm = 0, WidthMm = 150, HeightMm = 100, PhotoAssetId = asset.Id }]
        };

        using var renderedFit = SheetRenderer.RenderSheetBitmap(
            sheet,
            new Dictionary<string, PhotoAsset> { [asset.Id] = asset },
            (_, _) => squareImg.Copy(),
            new SheetRenderOptions { Dpi = 72, IsScreenPreview = false, ShowSafeMarginOverlay = false, ShowBleedOverlay = false });

        // 适应模式：左右留白应为纯白纸底，中间为蓝色方图，顶部和底部紧贴
        var leftMarginPx = renderedFit.GetPixel(4, renderedFit.Height / 2);
        var centerPx = renderedFit.GetPixel(renderedFit.Width / 2, renderedFit.Height / 2);
        var topCenterPx = renderedFit.GetPixel(renderedFit.Width / 2, 4);
        Assert.True(leftMarginPx.Red > 245 && leftMarginPx.Green > 245 && leftMarginPx.Blue > 245, $"Left margin should be white, got {leftMarginPx}");
        Assert.True(centerPx.Blue > 180 && centerPx.Red < 80, $"Center should be blue photo, got {centerPx}");
        Assert.True(topCenterPx.Blue > 180 && topCenterPx.Red < 80, $"Top center should touch frame edge, got {topCenterPx}");

        // 在 Cover 模式下直接缩小至 0.45（小于 1.0），同样可完整缩入矩形并露出四周纸边
        asset.EditState.FitMode = FitMode.Cover;
        asset.EditState.Zoom = 0.45;
        using var renderedZoomedOut = SheetRenderer.RenderSheetBitmap(
            sheet,
            new Dictionary<string, PhotoAsset> { [asset.Id] = asset },
            (_, _) => squareImg.Copy(),
            new SheetRenderOptions { Dpi = 72, IsScreenPreview = false, ShowSafeMarginOverlay = false, ShowBleedOverlay = false });

        var topZoomOutMargin = renderedZoomedOut.GetPixel(renderedZoomedOut.Width / 2, 4);
        var leftZoomOutMargin = renderedZoomedOut.GetPixel(4, renderedZoomedOut.Height / 2);
        var centerZoomOut = renderedZoomedOut.GetPixel(renderedZoomedOut.Width / 2, renderedZoomedOut.Height / 2);
        Assert.True(topZoomOutMargin.Red > 245 && topZoomOutMargin.Green > 245, $"Top should show white margin when zoom=0.45, got {topZoomOutMargin}");
        Assert.True(leftZoomOutMargin.Red > 245 && leftZoomOutMargin.Green > 245, $"Left should show white margin when zoom=0.45, got {leftZoomOutMargin}");
        Assert.True(centerZoomOut.Blue > 180, $"Center should still show blue photo, got {centerZoomOut}");
    }

    [Fact]
    public void FillAndFitPresets_WithRotation_ShouldAdjustZoomToAvoidCornerGapsOrClipping()
    {
        var (fillFit, fillZoom, _, _) = CropGeometryHelper.ComputeFillPreset(1000, 1000, 0, rotationDegrees: 12.0, destW: 150, destH: 100);
        Assert.Equal(FitMode.Cover, fillFit);
        Assert.True(fillZoom > 1.05, $"Rotated fill preset should boost zoom to cover corners, got {fillZoom}");

        var (fitMode, fitZoom, _, _) = CropGeometryHelper.ComputeFitPreset(1000, 1000, 0, rotationDegrees: 15.0, destW: 150, destH: 100);
        Assert.Equal(FitMode.Contain, fitMode);
        Assert.True(fitZoom < 0.90 && fitZoom >= CropGeometryHelper.MinEditZoom,
            $"Rotated fit preset should zoom below 1.0 to avoid corner clipping, got {fitZoom}");

        // ContentAutoFrameHelper 在 Contain + 旋转时也不应强行截断在 1.0
        var edit = new PhotoEditState { RotationDegrees = 15.0, FitMode = FitMode.Contain };
        var (autoZoom, _, _) = ContentAutoFrameHelper.Compute(1000, 1000, edit, 150, 100, FitMode.Contain, 1.0, 0, 0, [], null);
        Assert.True(autoZoom < 0.90, $"ContentAutoFrameHelper Contain should allow zoom < 1.0 when rotated, got {autoZoom}");
    }

    [Fact]
    public void ComputeAlignedPan_ShouldAlignSquareFlushToLeftOrRightInRectangle()
    {
        // 1000x1000 方形图放入 150x100 矩形 (Contain, Zoom=1.0)：图像宽占 100/150 = 2/3，left aligned panX = 2/3 - 1 = -1/3
        var edit = new PhotoEditState { FitMode = FitMode.Contain, Zoom = 1.0 };
        var (leftX, _) = CropGeometryHelper.ComputeAlignedPan(1000, 1000, edit, FitMode.Contain, 150, 100, CropHorizontalAlign.Left, null);
        var (rightX, _) = CropGeometryHelper.ComputeAlignedPan(1000, 1000, edit, FitMode.Contain, 150, 100, CropHorizontalAlign.Right, null);
        Assert.InRange(leftX, -0.34, -0.32);
        Assert.InRange(rightX, 0.32, 0.34);

        // Cover 模式下放大至 2.0，左对齐应将图像左边缘贴齐格位左边缘（panX > 0）
        var zoomedEdit = new PhotoEditState { FitMode = FitMode.Cover, Zoom = 2.0 };
        var (coverLeftX, _) = CropGeometryHelper.ComputeAlignedPan(1500, 1000, zoomedEdit, FitMode.Cover, 150, 100, CropHorizontalAlign.Left, null);
        Assert.InRange(coverLeftX, 0.99, 1.01);
    }

    [Fact]
    public void ComputeZoomAroundPoint_ShouldKeepAnchorPixelStationary()
    {
        double cursorX = 0.5, cursorY = -0.4;
        double z0 = 1.2, px0 = 0.15, py0 = -0.1;

        var (z1, px1, py1) = CropGeometryHelper.ComputeZoomAroundPoint(z0, px0, py0, zoomFactor: 1.5, cursorX, cursorY);
        Assert.Equal(1.8, z1, 4);

        // 锚点对应的原图归一化坐标 (cursor - pan) / zoom 在缩放前后应保持一致
        double imgBeforeX = (cursorX - px0) / z0;
        double imgAfterX = (cursorX - px1) / z1;
        double imgBeforeY = (cursorY - py0) / z0;
        double imgAfterY = (cursorY - py1) / z1;
        Assert.Equal(imgBeforeX, imgAfterX, 4);
        Assert.Equal(imgBeforeY, imgAfterY, 4);
    }

    [Fact]
    public void ApplyMagneticSnap_ShouldSnapToCenterAndEdges()
    {
        var edit = new PhotoEditState { FitMode = FitMode.Contain, Zoom = 1.0 };
        var (panX, panY, snapX, snapY) = CropGeometryHelper.ApplyMagneticSnap(
            0.012, -0.01, 1000, 1000, edit, FitMode.Contain, 150, 100, 0.03, 0.03);
        Assert.Equal(0.0, panX, 4);
        Assert.Equal(0.0, panY, 4);
        Assert.Equal(0.0, snapX);
        Assert.Equal(0.0, snapY);

        // 接近左贴边 (-1/3 ≈ -0.3333)
        var (edgeX, _, snapEdgeX, _) = CropGeometryHelper.ApplyMagneticSnap(
            -0.32, 0.2, 1000, 1000, edit, FitMode.Contain, 150, 100, 0.03, 0.03);
        Assert.InRange(edgeX, -0.34, -0.33);
        Assert.Equal(-1.0, snapEdgeX);
    }

    [Fact]
    public void RenderSingleCropStageBitmap_ShouldRenderOverflowScrimAndTruePaperBackground()
    {
        using var squareImg = CreateSolidBitmap(400, 400, new SKColor(220, 60, 60));
        var asset = new PhotoAsset
        {
            Id = "stage_sq",
            PixelWidth = 400,
            PixelHeight = 400,
            EditState = new PhotoEditState { FitMode = FitMode.Contain, Zoom = 0.85 }
        };

        var opts = new SheetRenderOptions { IsScreenPreview = true };
        using var bmp = SheetRenderer.RenderSingleCropStageBitmap(
            asset,
            sourceSlot: null,
            trimWidthMm: 150,
            trimHeightMm: 100,
            bleedMm: 0,
            cornerRadiusMm: 0,
            paperBackgroundHex: "#F8F4EC",
            resolveProcessedBitmap: (_, _) => squareImg.Copy(),
            options: opts,
            gridMode: CropGridMode.RuleOfThirds,
            showOverflowPreview: true,
            targetLongEdgePx: 1000,
            out var layout);

        Assert.True(layout.FrameLeftNorm > 0.05f && layout.FrameLeftNorm < 0.30f);
        Assert.True(layout.FrameWidthNorm > 0.50f && layout.FrameWidthNorm < 0.90f);

        // 框外舞台背景应为深色暗幕，而非白色
        var outerPx = bmp.GetPixel(4, 4);
        Assert.True(outerPx.Red < 50 && outerPx.Green < 50 && outerPx.Blue < 60, $"Outer stage should be dark, got {outerPx}");

        // 框内左留白区域应呈现真实相纸米白底色 #F8F4EC，而不是旧版死黑 #181A20
        int innerMarginX = (int)Math.Round((layout.FrameLeftNorm + 0.02f) * bmp.Width);
        int innerMidY = (int)Math.Round((layout.FrameTopNorm + layout.FrameHeightNorm * 0.5f) * bmp.Height);
        var innerMarginPx = bmp.GetPixel(innerMarginX, innerMidY);
        Assert.True(innerMarginPx.Red > 235 && innerMarginPx.Green > 230 && innerMarginPx.Blue > 220,
            $"Inner margin should use real paper bg #F8F4EC, got {innerMarginPx}");
    }
}
