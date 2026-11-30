using PhotoPrintStudio.Core.Models;
using SkiaSharp;

namespace PhotoPrintStudio.Core.Imaging;

public enum CropGridMode
{
    RuleOfThirds = 0,
    CenterCross = 1,
    Diagonals = 2,
    None = 3
}

public enum CropHorizontalAlign
{
    Left = -1,
    Center = 0,
    Right = 1
}

public enum CropVerticalAlign
{
    Top = -1,
    Center = 0,
    Bottom = 1
}

public readonly record struct SingleCropFrameLayout(
    float FrameLeftNorm,
    float FrameTopNorm,
    float FrameWidthNorm,
    float FrameHeightNorm,
    double TrimWidthMm,
    double TrimHeightMm,
    double BleedMm);

/// <summary>
/// 单图裁剪与构图几何计算核心：与 <see cref="Rendering.SheetRenderer"/> 共享同一套仿射变换参数，
/// 提供缩放边界、填满/适应/留白预设、九宫格边缘对齐、光标锚点缩放、角点投影与磁吸计算。
/// </summary>
public static class CropGeometryHelper
{
    public const double MinEditZoom = 0.20;
    public const double MaxEditZoom = 5.0;
    public const double MinEffectiveZoom = 0.10;
    public const double MaxEffectiveZoom = 10.0;

    public const double MinEditPan = -2.5;
    public const double MaxEditPan = 2.5;
    public const double MinEffectivePan = -3.0;
    public const double MaxEffectivePan = 3.0;

    public const double FramedBorderZoom = 0.88;

    public static double ClampEditZoom(double zoom) => Math.Clamp(zoom, MinEditZoom, MaxEditZoom);
    public static double ClampEffectiveZoom(double zoom) => Math.Clamp(zoom, MinEffectiveZoom, MaxEffectiveZoom);
    public static double ClampEditPan(double pan) => Math.Clamp(pan, MinEditPan, MaxEditPan);
    public static double ClampEffectivePan(double pan) => Math.Clamp(pan, MinEffectivePan, MaxEffectivePan);

    /// <summary>
    /// 计算在当前 FitMode 下的基准缩放倍率（目标单位 / 原图像素）。
    /// </summary>
    public static double ComputeBaseScale(
        double srcW,
        double srcH,
        int quarterTurns,
        double destW,
        double destH,
        FitMode fitMode)
    {
        if (srcW <= 0 || srcH <= 0 || destW <= 0 || destH <= 0) return 1.0;
        bool quarterSwap = (quarterTurns % 2) != 0;
        double effW = quarterSwap ? srcH : srcW;
        double effH = quarterSwap ? srcW : srcH;
        return fitMode == FitMode.Cover
            ? Math.Max(destW / effW, destH / effH)
            : Math.Min(destW / effW, destH / effH);
    }

    /// <summary>
    /// 填满预设（Cover）：以最小无露边缩放比完整铺满格位并居中；
    /// 若存在水平拉直角度，自动补足覆盖四角所需的最小倍率，避免四角露白。
    /// </summary>
    public static (FitMode FitMode, double Zoom, double PanX, double PanY) ComputeFillPreset(
        double srcW,
        double srcH,
        int quarterTurns,
        double rotationDegrees,
        double destW,
        double destH,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0)
    {
        double safeSlotZoom = Math.Max(0.1, slotZoom);
        double desiredTotalZoom = 1.0;

        if (srcW > 0 && srcH > 0 && destW > 0 && destH > 0 && Math.Abs(rotationDegrees) > 0.05)
        {
            double baseScale = ComputeBaseScale(srcW, srcH, quarterTurns, destW, destH, FitMode.Cover);
            double angleRad = (quarterTurns * 90.0 + rotationDegrees) * Math.PI / 180.0;
            double absCos = Math.Abs(Math.Cos(angleRad));
            double absSin = Math.Abs(Math.Sin(angleRad));
            double halfW = destW * 0.5;
            double halfH = destH * 0.5;
            double projectedW = halfW * absCos + halfH * absSin;
            double projectedH = halfW * absSin + halfH * absCos;
            double minScale = Math.Max(2.0 * projectedW / srcW, 2.0 * projectedH / srcH);
            desiredTotalZoom = Math.Max(1.0, minScale / Math.Max(1e-9, baseScale));
        }

        double zoom = ClampEditZoom(Math.Round(desiredTotalZoom / safeSlotZoom, 4));
        double panX = ClampEditPan(-slotPanX);
        double panY = ClampEditPan(-slotPanY);
        return (FitMode.Cover, zoom, panX, panY);
    }

    /// <summary>
    /// 适应/完整显示预设（Contain）：整张照片完整放入格位内不裁切任何边缘，支持旋转后仍不裁角；
    /// 传入 <paramref name="marginScale"/> &lt; 1.0（如 0.88）可一键实现四周均匀留白装裱。
    /// </summary>
    public static (FitMode FitMode, double Zoom, double PanX, double PanY) ComputeFitPreset(
        double srcW,
        double srcH,
        int quarterTurns,
        double rotationDegrees,
        double destW,
        double destH,
        double marginScale = 1.0,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0,
        double bleed = 0.0)
    {
        double safeSlotZoom = Math.Max(0.1, slotZoom);
        double desiredTotalZoom = Math.Clamp(marginScale, MinEditZoom, 1.0);

        if (srcW > 0 && srcH > 0 && destW > 0 && destH > 0 && (bleed > 0.0 || Math.Abs(rotationDegrees) > 0.05))
        {
            double baseScale = ComputeBaseScale(srcW, srcH, quarterTurns, destW, destH, FitMode.Contain);
            double angleRad = (quarterTurns * 90.0 + rotationDegrees) * Math.PI / 180.0;
            double absCos = Math.Abs(Math.Cos(angleRad));
            double absSin = Math.Abs(Math.Sin(angleRad));
            double rotW = srcW * absCos + srcH * absSin;
            double rotH = srcW * absSin + srcH * absCos;
            double scaleToFit = Math.Min((destW - 2.0 * bleed) / rotW, (destH - 2.0 * bleed) / rotH);
            desiredTotalZoom = (scaleToFit / Math.Max(1e-9, baseScale)) * Math.Clamp(marginScale, MinEditZoom, 1.0);
        }

        double zoom = ClampEditZoom(Math.Round(desiredTotalZoom / safeSlotZoom, 4));
        double panX = ClampEditPan(-slotPanX);
        double panY = ClampEditPan(-slotPanY);
        return (FitMode.Contain, zoom, panX, panY);
    }

    /// <summary>
    /// 计算在当前缩放与旋转下，照片外接轴对齐半宽/半高（归一化到格位半宽/半高，即 1.0 表示刚好与格位等宽/等高）。
    /// </summary>
    public static (double HalfWidthNorm, double HalfHeightNorm) ComputeNormalizedPhotoHalfExtents(
        double srcW,
        double srcH,
        PhotoEditState edit,
        FitMode effectiveFitMode,
        double destW,
        double destH,
        double slotZoom = 1.0)
    {
        if (srcW <= 0 || srcH <= 0 || destW <= 0 || destH <= 0)
            return (1.0, 1.0);

        double baseScale = ComputeBaseScale(srcW, srcH, edit.QuarterTurns, destW, destH, effectiveFitMode);
        double totalZoom = ClampEffectiveZoom(edit.Zoom * slotZoom);
        double scale = baseScale * totalZoom;

        double angleRad = (edit.QuarterTurns * 90.0 + edit.RotationDegrees) * Math.PI / 180.0;
        double absCos = Math.Abs(Math.Cos(angleRad));
        double absSin = Math.Abs(Math.Sin(angleRad));

        double rotW = (srcW * absCos + srcH * absSin) * scale;
        double rotH = (srcW * absSin + srcH * absCos) * scale;

        return (rotW / destW, rotH / destH);
    }

    /// <summary>
    /// 计算将照片外接边缘贴齐格位指定水平/垂直锚点所需的 PanX/PanY（同时适用于放大裁切与缩小留白）。
    /// </summary>
    public static (double PanX, double PanY) ComputeAlignedPan(
        double srcW,
        double srcH,
        PhotoEditState edit,
        FitMode effectiveFitMode,
        double destW,
        double destH,
        CropHorizontalAlign? hAlign,
        CropVerticalAlign? vAlign,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0,
        double bleed = 0.0)
    {
        var (halfW, halfH) = ComputeNormalizedPhotoHalfExtents(srcW, srcH, edit, effectiveFitMode, destW, destH, slotZoom);
        double trimHalfW = 1.0 - 2.0 * bleed / destW;
        double trimHalfH = 1.0 - 2.0 * bleed / destH;

        double nextPanX = edit.PanX;
        if (hAlign.HasValue)
        {
            double totalX = hAlign.Value switch
            {
                CropHorizontalAlign.Left => halfW - trimHalfW,
                CropHorizontalAlign.Right => trimHalfW - halfW,
                _ => 0.0
            };
            nextPanX = ClampEditPan(Math.Round(totalX - slotPanX, 4));
        }

        double nextPanY = edit.PanY;
        if (vAlign.HasValue)
        {
            double totalY = vAlign.Value switch
            {
                CropVerticalAlign.Top => halfH - trimHalfH,
                CropVerticalAlign.Bottom => trimHalfH - halfH,
                _ => 0.0
            };
            nextPanY = ClampEditPan(Math.Round(totalY - slotPanY, 4));
        }

        return (nextPanX, nextPanY);
    }

    /// <summary>
    /// 以格位归一化坐标 <paramref name="cursorNormX"/>, <paramref name="cursorNormY"/>（[-1, 1]）为锚点缩放，
    /// 使光标所指图像位置在缩放前后保持静止。
    /// </summary>
    public static (double Zoom, double PanX, double PanY) ComputeZoomAroundPoint(
        double currentEditZoom,
        double currentEditPanX,
        double currentEditPanY,
        double zoomFactor,
        double cursorNormX,
        double cursorNormY,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0)
    {
        double nextZoom = ClampEditZoom(currentEditZoom * zoomFactor);
        double actualRatio = ClampEffectiveZoom(nextZoom * slotZoom) / ClampEffectiveZoom(currentEditZoom * slotZoom);
        if (Math.Abs(actualRatio - 1.0) < 1e-6)
            return (nextZoom, currentEditPanX, currentEditPanY);

        double curTotalX = ClampEffectivePan(currentEditPanX + slotPanX);
        double curTotalY = ClampEffectivePan(currentEditPanY + slotPanY);

        double anchorX = Math.Clamp(cursorNormX, -1.5, 1.5);
        double anchorY = Math.Clamp(cursorNormY, -1.5, 1.5);

        double nextTotalX = anchorX - actualRatio * (anchorX - curTotalX);
        double nextTotalY = anchorY - actualRatio * (anchorY - curTotalY);

        return (
            nextZoom,
            ClampEditPan(nextTotalX - slotPanX),
            ClampEditPan(nextTotalY - slotPanY));
    }

    /// <summary>
    /// 拖动平移时的磁吸计算：当照片中心接近格位中心，或照片外边缘接近格位四边时自动吸附并返回触发的参考线位置（归一化到格位 [-1, 1]）。
    /// </summary>
    public static (double PanX, double PanY, double? SnapLineXNorm, double? SnapLineYNorm) ApplyMagneticSnap(
        double candidateEditPanX,
        double candidateEditPanY,
        double srcW,
        double srcH,
        PhotoEditState edit,
        FitMode effectiveFitMode,
        double destW,
        double destH,
        double snapThresholdNormX,
        double snapThresholdNormY,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0,
        double bleed = 0.0)
    {
        var (halfW, halfH) = ComputeNormalizedPhotoHalfExtents(srcW, srcH, edit, effectiveFitMode, destW, destH, slotZoom);
        double trimHalfW = 1.0 - 2.0 * bleed / destW;
        double trimHalfH = 1.0 - 2.0 * bleed / destH;

        double totalX = candidateEditPanX + slotPanX;
        double totalY = candidateEditPanY + slotPanY;

        double? snapXLine = null;
        double? snapYLine = null;

        // 水平方向：优先吸附正中，其次吸附左右边贴齐
        double leftAlignedTotalX = halfW - trimHalfW;
        double rightAlignedTotalX = trimHalfW - halfW;
        if (Math.Abs(totalX) <= snapThresholdNormX)
        {
            totalX = 0.0;
            snapXLine = 0.0;
        }
        else if (Math.Abs(totalX - leftAlignedTotalX) <= snapThresholdNormX)
        {
            totalX = leftAlignedTotalX;
            snapXLine = -1.0;
        }
        else if (Math.Abs(totalX - rightAlignedTotalX) <= snapThresholdNormX)
        {
            totalX = rightAlignedTotalX;
            snapXLine = 1.0;
        }

        // 垂直方向：优先吸附正中，其次吸附上下边贴齐
        double topAlignedTotalY = halfH - trimHalfH;
        double bottomAlignedTotalY = trimHalfH - halfH;
        if (Math.Abs(totalY) <= snapThresholdNormY)
        {
            totalY = 0.0;
            snapYLine = 0.0;
        }
        else if (Math.Abs(totalY - topAlignedTotalY) <= snapThresholdNormY)
        {
            totalY = topAlignedTotalY;
            snapYLine = -1.0;
        }
        else if (Math.Abs(totalY - bottomAlignedTotalY) <= snapThresholdNormY)
        {
            totalY = bottomAlignedTotalY;
            snapYLine = 1.0;
        }

        return (
            ClampEditPan(totalX - slotPanX),
            ClampEditPan(totalY - slotPanY),
            snapXLine,
            snapYLine);
    }

    /// <summary>
    /// 将原图四个角点（左上、右上、右下、左下）投影到目标绘制矩形坐标空间中，
    /// 与 SheetRenderer.DrawFittedImage 的变换顺序完全一致。
    /// </summary>
    public static SKPoint[] ComputePhotoCornersInDestRect(
        double srcW,
        double srcH,
        PhotoEditState edit,
        FitMode effectiveFitMode,
        SKRect destRect,
        double slotZoom = 1.0,
        double slotPanX = 0.0,
        double slotPanY = 0.0)
    {
        if (srcW <= 0 || srcH <= 0 || destRect.Width <= 0 || destRect.Height <= 0)
            return [];

        double baseScale = ComputeBaseScale(srcW, srcH, edit.QuarterTurns, destRect.Width, destRect.Height, effectiveFitMode);
        double scale = baseScale * ClampEffectiveZoom(edit.Zoom * slotZoom);

        double panPxX = ClampEffectivePan(edit.PanX + slotPanX) * destRect.Width * 0.5;
        double panPxY = ClampEffectivePan(edit.PanY + slotPanY) * destRect.Height * 0.5;

        double angleRad = (edit.QuarterTurns * 90.0 + edit.RotationDegrees) * Math.PI / 180.0;
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double fx = edit.FlipHorizontal ? -1.0 : 1.0;
        double fy = edit.FlipVertical ? -1.0 : 1.0;

        double hw = srcW * 0.5;
        double hh = srcH * 0.5;
        (double x, double y)[] rawOffsets = [(-hw, -hh), (hw, -hh), (hw, hh), (-hw, hh)];
        var result = new SKPoint[4];
        for (int i = 0; i < 4; i++)
        {
            double rx = rawOffsets[i].x * cos - rawOffsets[i].y * sin;
            double ry = rawOffsets[i].x * sin + rawOffsets[i].y * cos;
            double dx = rx * fx * scale;
            double dy = ry * fy * scale;
            result[i] = new SKPoint((float)(destRect.MidX + panPxX + dx), (float)(destRect.MidY + panPxY + dy));
        }

        return result;
    }
}
