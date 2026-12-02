using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using InkStone.App.Shortcuts;
using InkStone.App.Views;
using InkStone.App.WhatsNew;

namespace InkStone.App;

public sealed partial class MainWindow
{
    private const string FlagCaptureWhatsNewAssets = "--capture-whatsnew-assets=";
    private const string FlagCaptureWhatsNewVerify = "--capture-whatsnew-verify=";

    private bool TryStartWhatsNewCaptureMode(string[]? args)
    {
        if (args == null) return false;
        foreach (string raw in args)
        {
            if (raw.StartsWith(FlagCaptureWhatsNewAssets, StringComparison.OrdinalIgnoreCase))
            {
                string outDir = raw[FlagCaptureWhatsNewAssets.Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    _ = RunCaptureWhatsNewAssetsAsync(outDir);
                    return true;
                }
            }
            else if (raw.StartsWith(FlagCaptureWhatsNewVerify, StringComparison.OrdinalIgnoreCase))
            {
                string outDir = raw[FlagCaptureWhatsNewVerify.Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    _ = RunCaptureWhatsNewVerifyAsync(outDir);
                    return true;
                }
            }
        }
        return false;
    }

    private async Task RunCaptureWhatsNewAssetsAsync(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        string logPath = Path.Combine(outputDir, "capture-assets.log");
        var log = new StringBuilder();
        try
        {
            // Size MainWindow so Studio itself has an exact 16:10 (944:592) aspect ratio,
            // keeping 100% of the left tool rail and right inspector completely unclipped.
            double dpi = SwapChainPanelInterop.GetWindowDpiScale(this);
            var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int winW = Math.Min(workArea.Width - 16, (int)Math.Round(1102 * dpi));
            int winH = Math.Min(workArea.Height - 16, (int)Math.Round(786 * dpi));
            AppWindow.MoveAndResize(new RectInt32(
                workArea.X + Math.Max(0, (workArea.Width - winW) / 2),
                workArea.Y + Math.Max(0, (workArea.Height - winH) / 2),
                winW,
                winH));

            ViewModel.IsGalleryVisible = false;
            ViewModel.IsInspectorVisible = true;
            ViewModel.InspectorWidth = 296;
            ViewModel.SuppressWorkspaceSave = true;
            await WaitFramesAsync(350);

            foreach (bool isDark in new[] { true, false })
            {
                string suffix = isDark ? "dark" : "light";
                ApplyCaptureTheme(isDark);
                await WaitFramesAsync(250);

                // Scene 1: Transparent Color + Brush-Library Eraser
                await CaptureEraserSceneAsync(outputDir, suffix, isDark, log);

                // Scene 2: Single-Layer Eyedropper (Current Layer under Multiply Shadow)
                await CaptureEyedropperSceneAsync(outputDir, suffix, isDark, log);

                // Scene 3: Fluent Design 2 Shortcut Manager + Hold-Drag Brush Resize
                await CaptureShortcutsSceneAsync(outputDir, suffix, isDark, log);
            }

            log.AppendLine("SUCCESS: Captured all 6 real Windows v1.2.0 @2x What's New assets.");
            File.WriteAllText(logPath, log.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            log.AppendLine($"ERROR: {ex}");
            File.WriteAllText(logPath, log.ToString(), Encoding.UTF8);
            Environment.ExitCode = 1;
        }
        finally
        {
            CleanupCaptureBackdrop();
            CloseShortcutManagerIfOpen();
            Environment.Exit(Environment.ExitCode);
        }
    }

    private async Task RunCaptureWhatsNewVerifyAsync(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        string logPath = Path.Combine(outputDir, "capture-verify.log");
        var log = new StringBuilder();
        try
        {
            await WaitFramesAsync(300);

            foreach (bool isDark in new[] { true, false })
            {
                string suffix = isDark ? "dark" : "light";
                ApplyCaptureTheme(isDark);
                await WaitFramesAsync(200);

                ShowWhatsNewReplay();
                var wnWin = _whatsNewController?.ActiveWindow;
                if (wnWin == null) throw new InvalidOperationException("WhatsNewWindow failed to open.");
                wnWin.ForceReduceMotionForTesting = true;
                await WaitFramesAsync(320);

                for (int ch = 0; ch < WhatsNewContent.Chapters.Count; ch++)
                {
                    wnWin.SelectChapter(ch, animate: false);
                    await WaitFramesAsync(240);

                    if (wnWin.Content is not FrameworkElement wnRoot)
                        throw new InvalidOperationException("WhatsNewWindow root is null.");

                    var (bgra, w, h) = await RenderElementBgraAsync(wnRoot);
                    Color micaBase = isDark ? Color.FromArgb(255, 28, 29, 32) : Color.FromArgb(255, 243, 245, 248);
                    FlattenOverSolid(bgra, w, h, micaBase);
                    DrawNativeCloseCaptionGlyph(bgra, w, h, isDark, SwapChainPanelInterop.GetWindowDpiScale(wnWin));

                    string path = Path.Combine(outputDir, $"whatsnew-window-ch{ch + 1}-{suffix}.png");
                    WritePngRgbaFromBgra(path, bgra, w, h);
                    log.AppendLine($"Captured {path} ({w}x{h}), usesBundled={wnWin.CurrentStageUsesBundledScreenshot}, ctaVisible={wnWin.IsChapterActionVisible}");
                }

                _whatsNewController?.CloseIfOpen();
                await WaitFramesAsync(150);
            }

            log.AppendLine("SUCCESS: Captured all 6 live What's New window verification PNGs.");
            File.WriteAllText(logPath, log.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            log.AppendLine($"ERROR: {ex}");
            File.WriteAllText(logPath, log.ToString(), Encoding.UTF8);
            Environment.ExitCode = 1;
        }
        finally
        {
            _whatsNewController?.CloseIfOpen();
            Environment.Exit(Environment.ExitCode);
        }
    }

    // ── Scene 1: Transparent Color & Brush-Library Eraser ────────────────────
    private async Task CaptureEraserSceneAsync(string outputDir, string suffix, bool isDark, StringBuilder log)
    {
        var session = ViewModel.Session;
        session.NewDocument(1600, 1120, 300, InkColorSpace.DisplayP3, withPaper: false);

        // Paint expressive overlapping Kubelka-Munk pigment ribbons on the transparent layer
        PaintCaptureRibbon(session, 0xF4C430, InkBrushFamily.Bristle, 170f, 1.0f,
            (220, 340), (540, 260), (960, 460), (1350, 340), erasing: false);
        PaintCaptureRibbon(session, 0x2563EB, InkBrushFamily.Nineteen, 165f, 0.88f,
            (200, 560), (580, 390), (1020, 350), (1380, 490), erasing: false);
        PaintCaptureRibbon(session, 0x14B8A6, InkBrushFamily.Bristle, 155f, 0.90f,
            (240, 740), (620, 560), (1040, 620), (1360, 560), erasing: false);
        PaintCaptureRibbon(session, 0xE04F5F, InkBrushFamily.Bristle, 145f, 0.92f,
            (280, 910), (680, 790), (1080, 700), (1360, 730), erasing: false);

        // Carve a crisp textured brush-library bristle eraser diagonal right across all 4 strokes
        PaintCaptureRibbon(session, 0x000000, InkBrushFamily.Bristle, 138f, 1.0f,
            (580, 170), (740, 430), (910, 690), (1055, 920), erasing: true);

        // Configure Studio UI to showcase Brush-Library Eraser + Transparent Color Swatch
        ViewModel.SetForegroundColor(RgbColor.FromHex(0x2563EB), remember: false);
        ViewModel.SetBackgroundColor(RgbColor.FromHex(0xF4C430));
        ViewModel.SetBackgroundTransparent(true);
        ViewModel.ToggleTransparentInk(); // FG = Transparent, BG = Color
        ViewModel.SelectTool(InkTool.Eraser);
        ViewModel.SelectBrushPreset("flat"); // 扁平刷 — visibly highlighted right below Eraser banner!
        ViewModel.BrushSize = 76f;
        ViewModel.BrushOpacity = 1.0f;
        ViewModel.UpperInspectorTabIndex = 0; // 颜色
        ViewModel.LowerInspectorTabIndex = 1; // 笔刷库 (shows Eraser Mode banner + 同步画笔!)
        ViewModel.SyncFromEngine();
        ViewModel.FitToWindow();
        HideCaptureMessageBanner();
        await WaitFramesAsync(300);

        Rect artRect = await MountEngineArtboardPreviewAsync(isDark, transparentPaper: true);
        HideCaptureMessageBanner();
        await WaitFramesAsync(150);

        // Position real dual-contrast dashed eraser brush cursor right on the lower carved slash
        Point cursorView = new(
            artRect.X + artRect.Width * (970.0 / 1600.0),
            artRect.Y + artRect.Height * (795.0 / 1120.0));
        double radiusDip = Math.Max(20.0, (132.0 * 0.5) * (artRect.Width / 1600.0));
        Studio.CanvasControl.Overlay.HideEyedropper();
        Studio.CanvasControl.Overlay.HideResizePreview();
        Studio.CanvasControl.Overlay.UpdateBrushCursor(
            cursorView,
            radiusDip,
            InkTool.Eraser,
            InkBrushFamily.Bristle,
            ViewModel.BrushProfile,
            pressure: 1.0f,
            tiltX: 0f,
            tiltY: 0f,
            lastAngle: 0.9f,
            viewRotationRadians: 0.0,
            flippedH: false,
            flippedV: false,
            isErasingCursor: true,
            dpiScale: Studio.CanvasControl.CurrentDpiScale);
        HideCaptureMessageBanner();
        await WaitFramesAsync(140);

        await CaptureStudioToAssetAsync(outputDir, $"whatsnew-eraser-{suffix}.png", isDark, log);
        Studio.CanvasControl.Overlay.HideCursor();
    }

    // ── Scene 2: Single-Layer Eyedropper under Multiply Shadow ───────────────
    private async Task CaptureEyedropperSceneAsync(string outputDir, string suffix, bool isDark, StringBuilder log)
    {
        var session = ViewModel.Session;
        session.NewDocument(1600, 1120, 300, InkColorSpace.DisplayP3, withPaper: true);

        // Base artwork layer ("底色层"): bright, pure vibrant colors
        ViewModel.SyncFromEngine();
        Guid baseLayerId = ViewModel.ActiveLayerId;
        session.RenameLayer(baseLayerId, "底色层");

        PaintCaptureRibbon(session, 0x2563EB, InkBrushFamily.Hard, 290f, 1.0f,
            (250, 420), (540, 360), (880, 420), (1320, 380), erasing: false);
        PaintCaptureRibbon(session, 0x14B8A6, InkBrushFamily.Hard, 280f, 1.0f,
            (260, 660), (620, 590), (980, 620), (1340, 600), erasing: false);
        PaintCaptureRibbon(session, 0xF59E0B, InkBrushFamily.Hard, 240f, 1.0f,
            (320, 880), (680, 840), (1020, 860), (1320, 830), erasing: false);

        // Upper Multiply shadow layer ("阴影叠层") sweeping smoothly across the right half
        Guid shadowLayerId = session.AddLayer(InkLayerKind.Paint);
        session.RenameLayer(shadowLayerId, "阴影叠层");
        session.SetLayerBlend(shadowLayerId, InkBlendMode.Multiply);
        session.SetLayerOpacity(shadowLayerId, 0.78f, recordUndo: false);
        for (int row = 0; row < 10; row++)
        {
            double y = 70 + row * 108;
            PaintCaptureRibbon(session, 0x352E6B, InkBrushFamily.Air, 360f, 0.96f,
                (760, y), (1020, y), (1280, y), (1560, y), erasing: false);
        }

        // Select base paint layer & Eyedropper in CurrentLayer mode
        session.SetActiveLayer(baseLayerId, editMask: false);
        ViewModel.ResetColors();
        ViewModel.SelectTool(InkTool.Picker);
        ViewModel.SetEyedropperSampleSource(InkEyedropperSampleSource.CurrentLayer);
        ViewModel.UpperInspectorTabIndex = 0; // 颜色
        ViewModel.LowerInspectorTabIndex = 0; // 图层 (shows 阴影叠层 正片叠底 above 底色层!)

        // Sample the REAL underlying pure color through the live D3D12 engine!
        float sampleDocX = 1040f;
        float sampleDocY = 610f;
        RgbColor sampledColor = session.SampleColor(
            sampleDocX, sampleDocY, InkEyedropperSampleSource.CurrentLayer, sampleMaskIfEditing: false)
            ?? RgbColor.FromHex(0x14B8A6);
        RgbColor previousColor = RgbColor.FromHex(0x2563EB);
        ViewModel.SetForegroundColor(sampledColor, remember: true);
        ViewModel.SyncFromEngine();
        ViewModel.FitToWindow();
        HideCaptureMessageBanner();
        await WaitFramesAsync(300);

        Rect artRect = await MountEngineArtboardPreviewAsync(isDark, transparentPaper: false);
        HideCaptureMessageBanner();
        await WaitFramesAsync(150);

        Point loupeView = new(
            artRect.X + artRect.Width * (sampleDocX / 1600.0),
            artRect.Y + artRect.Height * (sampleDocY / 1120.0));
        Studio.CanvasControl.Overlay.HideCursor();
        Studio.CanvasControl.Overlay.HideResizePreview();
        Studio.CanvasControl.Overlay.UpdateEyedropper(loupeView, previousColor, sampledColor, "当前图层");
        HideCaptureMessageBanner();
        await WaitFramesAsync(140);

        await CaptureStudioToAssetAsync(outputDir, $"whatsnew-eyedropper-{suffix}.png", isDark, log);
        Studio.CanvasControl.Overlay.HideEyedropper();
    }

    // ── Scene 3: Fluent Shortcut Manager + Hold-Drag Brush Resize ────────────
    private async Task CaptureShortcutsSceneAsync(string outputDir, string suffix, bool isDark, StringBuilder log)
    {
        var session = ViewModel.Session;
        session.NewDocument(1600, 1120, 300, InkColorSpace.DisplayP3, withPaper: true);

        PaintCaptureRibbon(session, 0x354E58, InkBrushFamily.Nineteen, 120f, 0.92f,
            (180, 360), (480, 290), (880, 420), (1340, 340), erasing: false);
        PaintCaptureRibbon(session, 0x2563EB, InkBrushFamily.Bristle, 150f, 0.85f,
            (160, 640), (460, 560), (860, 680), (1360, 590), erasing: false);
        PaintCaptureRibbon(session, 0x14B8A6, InkBrushFamily.Hard, 110f, 0.88f,
            (220, 880), (540, 800), (960, 870), (1320, 810), erasing: false);

        ViewModel.ResetColors();
        ViewModel.SetForegroundColor(RgbColor.FromHex(0x2563EB), remember: true);
        ViewModel.SelectTool(InkTool.Brush);
        ViewModel.SelectBrushPreset("nineteen");
        ViewModel.BrushSize = 76f;
        ViewModel.SyncFromEngine();
        ViewModel.FitToWindow();
        await WaitFramesAsync(260);

        Rect artRect = await MountEngineArtboardPreviewAsync(isDark, transparentPaper: false);
        await WaitFramesAsync(120);

        // Place real anchored Hold-Drag Brush Resize ring + radial hardness fill + HUD cleanly on the left
        Point resizeAnchor = new(
            artRect.X + artRect.Width * 0.22,
            artRect.Y + artRect.Height * 0.56);
        Studio.CanvasControl.Overlay.HideCursor();
        Studio.CanvasControl.Overlay.HideEyedropper();
        Studio.CanvasControl.Overlay.UpdateResizePreview(
            resizeAnchor,
            radiusDip: 46.0,
            InkTool.Brush,
            InkBrushFamily.Hard,
            StudioViewModel.DefaultProfileFor(InkBrushFamily.Hard),
            hardness: 0.88f,
            isErasingStyle: false,
            viewRotationRadians: 0.0,
            flippedH: false,
            flippedV: false,
            diameterPx: 76.0,
            dpiScale: Studio.CanvasControl.CurrentDpiScale);
        HideCaptureMessageBanner();
        await WaitFramesAsync(140);

        // Render live Studio background
        var (studioBgra, studioW, studioH) = await RenderElementBgraAsync(Studio);
        Color studioBase = isDark ? Color.FromArgb(255, 31, 32, 34) : Color.FromArgb(255, 229, 230, 232);
        FlattenOverSolid(studioBgra, studioW, studioH, studioBase);

        // Open real Fluent Design 2 ShortcutManagerWindow sized cleanly so all 5 CanvasGestures rows
        // (including Alt+右键拖动 and Alt+点击/拖动) are 100% visible with zero bottom clipping!
        ShowShortcutManager();
        var smWin = _shortcutManagerWindow;
        if (smWin == null) throw new InvalidOperationException("ShortcutManagerWindow failed to open.");
        double smDpi = SwapChainPanelInterop.GetWindowDpiScale(smWin);
        smWin.AppWindow.Resize(new SizeInt32((int)Math.Round(780 * smDpi), (int)Math.Round(650 * smDpi)));
        smWin.UpdateTheme(isDark ? ElementTheme.Dark : ElementTheme.Light);
        smWin.ViewModel.SelectFilter(ShortcutFilter.ForCategory(ShortcutCategory.CanvasGestures));
        await WaitFramesAsync(340);

        if (smWin.Content is not FrameworkElement smRoot)
            throw new InvalidOperationException("ShortcutManagerWindow root is null.");

        var (smBgra, smW, smH) = await RenderElementBgraAsync(smRoot);
        Color micaBase = isDark ? Color.FromArgb(255, 28, 30, 34) : Color.FromArgb(255, 245, 247, 250);
        FlattenOverSolid(smBgra, smW, smH, micaBase);
        DrawNativeWindowCaptionGlyphs(smBgra, smW, smH, isDark, smDpi);
        DrawWindowBorder(smBgra, smW, smH, isDark);

        // Scale Studio background to 944x592 and composite the crisp Fluent ShortcutManagerWindow
        // card cleanly on the right with zero overlap over the left-side brush resize ring + HUD!
        byte[] bg944 = ResampleBgraArea(studioBgra, studioW, studioH, 0, 0, studioW, studioH, 944, 592);
        int cardH = 544;
        int cardW = (int)Math.Round(cardH * ((double)smW / Math.Max(1, smH)));
        if (cardW > 602)
        {
            cardW = 602;
            cardH = (int)Math.Round(cardW * ((double)smH / Math.Max(1, smW)));
        }
        byte[] cardScaled = ResampleBgraArea(smBgra, smW, smH, 0, 0, smW, smH, cardW, cardH);
        int dstX = 944 - cardW - 14;
        int dstY = (592 - cardH) / 2;
        CompositeCardWithShadow(bg944, 944, 592, cardScaled, cardW, cardH, dstX, dstY, isDark);

        string outPath = Path.Combine(outputDir, $"whatsnew-shortcuts-{suffix}.png");
        WritePngRgbaFromBgra(outPath, bg944, 944, 592);
        log.AppendLine($"Captured {outPath} (944x592) from Studio ({studioW}x{studioH}) + ShortcutManagerWindow ({smW}x{smH})");

        Studio.CanvasControl.Overlay.HideResizePreview();
        CloseShortcutManagerIfOpen();
    }

    private async Task CaptureStudioToAssetAsync(string outputDir, string fileName, bool isDark, StringBuilder log)
    {
        var (bgra, w, h) = await RenderElementBgraAsync(Studio);
        Color baseColor = isDark ? Color.FromArgb(255, 31, 32, 34) : Color.FromArgb(255, 229, 230, 232);
        FlattenOverSolid(bgra, w, h, baseColor);

        // Center-crop to exact 16:10 (944:592) and area-downsample cleanly to 944x592 @2x
        double targetRatio = 944.0 / 592.0;
        int cropW = w;
        int cropH = (int)Math.Round(cropW / targetRatio);
        if (cropH > h)
        {
            cropH = h;
            cropW = (int)Math.Round(cropH * targetRatio);
        }
        int cropX = Math.Max(0, (w - cropW) / 2);
        int cropY = Math.Max(0, (h - cropH) / 2);

        byte[] out944 = ResampleBgraArea(bgra, w, h, cropX, cropY, cropW, cropH, 944, 592);
        string outPath = Path.Combine(outputDir, fileName);
        WritePngRgbaFromBgra(outPath, out944, 944, 592);
        log.AppendLine($"Captured {outPath} (944x592) from live Studio ({w}x{h})");
    }

    private Border? _captureArtboardHost;

    private async Task<Rect> MountEngineArtboardPreviewAsync(bool isDark, bool transparentPaper)
    {
        CleanupCaptureBackdrop();

        string tempPng = Path.Combine(Path.GetTempPath(), $"inkstone-cap-{Guid.NewGuid():N}.png");
        try
        {
            if (ViewModel.Session.ExportDocument(tempPng, InkExportFormat.Png, 1.0f) != InkStatus.Ok)
            {
                throw new InvalidOperationException("Failed to export live D3D12 composite PNG for capture.");
            }

            if (Studio.CanvasControl.Content is not Grid canvasRoot)
            {
                throw new InvalidOperationException("CanvasControl root grid unavailable.");
            }

            double availW = Math.Max(320, canvasRoot.ActualWidth);
            double availH = Math.Max(240, canvasRoot.ActualHeight);
            // Leave comfortable breathing room for left tool rail (64 DIP) and bottom bar (78 DIP)
            double padL = 74;
            double padR = 24;
            double padT = 22;
            double padB = 82;
            double usableW = Math.Max(200, availW - padL - padR);
            double usableH = Math.Max(160, availH - padT - padB);
            double docAspect = (double)Math.Max(1u, ViewModel.DocumentWidth) / Math.Max(1u, ViewModel.DocumentHeight);
            double drawW = usableW;
            double drawH = drawW / docAspect;
            if (drawH > usableH)
            {
                drawH = usableH;
                drawW = drawH * docAspect;
            }
            double drawX = padL + (usableW - drawW) * 0.5;
            double drawY = padT + (usableH - drawH) * 0.5;

            var bitmap = new BitmapImage();
            using (var fs = File.OpenRead(tempPng))
            {
                await bitmap.SetSourceAsync(fs.AsRandomAccessStream());
            }

            var artGrid = new Grid();
            if (transparentPaper)
            {
                artGrid.Children.Add(BuildCaptureCheckerboard(drawW, drawH, isDark));
            }
            else
            {
                artGrid.Background = new SolidColorBrush(Colors.White);
            }

            artGrid.Children.Add(new Image
            {
                Source = bitmap,
                Stretch = Stretch.Fill,
            });

            var host = new Border
            {
                Width = drawW,
                Height = drawH,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(drawX, drawY, 0, 0),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(42, 0, 0, 0)),
                Child = artGrid,
                IsHitTestVisible = false,
            };

            // Insert directly behind OverlayCanvas (index 1, right after SurfacePanel)
            canvasRoot.Children.Insert(1, host);
            _captureArtboardHost = host;
            return new Rect(drawX, drawY, drawW, drawH);
        }
        finally
        {
            try { if (File.Exists(tempPng)) File.Delete(tempPng); } catch { }
        }
    }

    private void CleanupCaptureBackdrop()
    {
        if (_captureArtboardHost != null && Studio.CanvasControl.Content is Grid canvasRoot)
        {
            canvasRoot.Children.Remove(_captureArtboardHost);
        }
        _captureArtboardHost = null;
    }

    private void HideCaptureMessageBanner()
    {
        if (Studio.CanvasControl.Content is Grid canvasRoot &&
            canvasRoot.FindName("MessageBanner") is UIElement banner)
        {
            banner.Visibility = Visibility.Collapsed;
        }
    }

    private static Canvas BuildCaptureCheckerboard(double width, double height, bool isDark)
    {
        var canvas = new Canvas
        {
            Width = width,
            Height = height,
            Background = new SolidColorBrush(isDark ? Color.FromArgb(255, 58, 62, 69) : Color.FromArgb(255, 255, 255, 255)),
        };
        var darkBrush = new SolidColorBrush(isDark ? Color.FromArgb(255, 41, 44, 49) : Color.FromArgb(255, 214, 218, 224));
        const int cell = 12;
        int cols = (int)Math.Ceiling(width / cell);
        int rows = (int)Math.Ceiling(height / cell);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                if (((r + c) & 1) == 0) continue;
                var tile = new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Width = Math.Min(cell, Math.Max(0, width - c * cell)),
                    Height = Math.Min(cell, Math.Max(0, height - r * cell)),
                    Fill = darkBrush,
                };
                Canvas.SetLeft(tile, c * cell);
                Canvas.SetTop(tile, r * cell);
                canvas.Children.Add(tile);
            }
        }
        return canvas;
    }

    private static void PaintCaptureRibbon(
        InkStoneSession session,
        int hex,
        InkBrushFamily family,
        float size,
        float opacity,
        (double X, double Y) p0,
        (double X, double Y) p1,
        (double X, double Y) p2,
        (double X, double Y) p3,
        bool erasing)
    {
        var profile = StudioViewModel.DefaultProfileFor(family);
        var settings = new InkBrushSettings
        {
            Brush = family,
            Size = size,
            Opacity = opacity,
            SmudgeStrength = 0.62f,
            SmudgeDrag = 0.14f,
            Color = InkColor.FromHex(hex),
            Profile = profile,
            Pigment = (byte)(erasing ? 0 : 1),
            SmudgeAxisLock = 1,
            SmudgeDither = 0,
        };

        InkTool tool = erasing ? InkTool.Eraser : InkTool.Brush;
        if (session.BeginStrokeEx(tool, erasing, settings, grainSeed: 42u) != InkStatus.Ok) return;

        const int steps = 96;
        var samples = new InkPenSample[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            double x = mt * mt * mt * p0.X + 3 * mt * mt * t * p1.X + 3 * mt * t * t * p2.X + t * t * t * p3.X;
            double y = mt * mt * mt * p0.Y + 3 * mt * mt * t * p1.Y + 3 * mt * t * t * p2.Y + t * t * t * p3.Y;
            float pressure = (float)Math.Clamp(0.28 + 0.70 * Math.Sin(Math.PI * t), 0.12, 1.0);
            samples[i] = new InkPenSample
            {
                X = (float)x,
                Y = (float)y,
                Pressure = pressure,
                TiltX = 0.12f,
                TiltY = 0.06f,
                Roll = 0f,
                Timestamp = t * 1.4,
                IsEraser = (byte)(erasing ? 1 : 0),
            };
        }

        session.PushStrokeSamples(samples);
        session.EndStroke();
    }

    private void ApplyCaptureTheme(bool isDark)
    {
        ElementTheme theme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        WindowRootGrid.RequestedTheme = theme;
        UpdateShortcutManagerTheme(theme);
        UpdateWhatsNewTheme(theme);
        ApplyTitleBarCaptionColors();
    }

    private void CloseShortcutManagerIfOpen()
    {
        var sm = _shortcutManagerWindow;
        if (sm != null)
        {
            try { sm.Close(); } catch { }
        }
    }

    private static async Task WaitFramesAsync(int ms)
    {
        await Task.Delay(ms);
        await Task.Yield();
    }

    private static async Task<(byte[] Bgra, int Width, int Height)> RenderElementBgraAsync(UIElement element)
    {
        var rtb = new RenderTargetBitmap();
        await rtb.RenderAsync(element);
        var buf = await rtb.GetPixelsAsync();
        byte[] pixels = buf.ToArray();
        return (pixels, rtb.PixelWidth, rtb.PixelHeight);
    }

    private static void FlattenOverSolid(byte[] bgra, int w, int h, Color bg)
    {
        int count = w * h * 4;
        for (int i = 0; i < count; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 255) continue;
            int inv = 255 - a;
            // RenderTargetBitmap returns premultiplied BGRA8
            bgra[i + 0] = (byte)Math.Min(255, bgra[i + 0] + (bg.B * inv + 127) / 255);
            bgra[i + 1] = (byte)Math.Min(255, bgra[i + 1] + (bg.G * inv + 127) / 255);
            bgra[i + 2] = (byte)Math.Min(255, bgra[i + 2] + (bg.R * inv + 127) / 255);
            bgra[i + 3] = 255;
        }
    }

    private static void DrawWindowBorder(byte[] bgra, int w, int h, bool isDark)
    {
        byte r = isDark ? (byte)76 : (byte)195;
        byte g = isDark ? (byte)80 : (byte)200;
        byte b = isDark ? (byte)88 : (byte)208;
        for (int x = 0; x < w; x++)
        {
            SetPixel(bgra, w, h, x, 0, r, g, b);
            SetPixel(bgra, w, h, x, h - 1, r, g, b);
        }
        for (int y = 0; y < h; y++)
        {
            SetPixel(bgra, w, h, 0, y, r, g, b);
            SetPixel(bgra, w, h, w - 1, y, r, g, b);
        }
    }

    private static void DrawNativeCloseCaptionGlyph(byte[] bgra, int w, int h, bool isDark, double scale)
    {
        byte fg = isDark ? (byte)230 : (byte)32;
        int btnW = (int)Math.Round(46 * scale);
        int btnH = (int)Math.Round(32 * scale);
        int cx = w - btnW / 2;
        int cy = btnH / 2;
        int half = Math.Max(4, (int)Math.Round(5 * scale));
        int thick = Math.Max(1, (int)Math.Round(1.2 * scale));
        for (int d = -half; d <= half; d++)
        {
            for (int t = 0; t < thick; t++)
            {
                SetPixel(bgra, w, h, cx + d, cy + d + t, fg, fg, fg);
                SetPixel(bgra, w, h, cx + d, cy - d + t, fg, fg, fg);
            }
        }
    }

    private static void DrawNativeWindowCaptionGlyphs(byte[] bgra, int w, int h, bool isDark, double scale)
    {
        DrawNativeCloseCaptionGlyph(bgra, w, h, isDark, scale);
        byte fg = isDark ? (byte)220 : (byte)42;
        int btnW = (int)Math.Round(46 * scale);
        int btnH = (int)Math.Round(32 * scale);
        int cy = btnH / 2;
        int half = Math.Max(4, (int)Math.Round(5 * scale));
        int thick = Math.Max(1, (int)Math.Round(1.1 * scale));

        // Maximize square
        int maxCx = w - btnW - btnW / 2;
        for (int x = maxCx - half; x <= maxCx + half; x++)
        {
            for (int t = 0; t < thick; t++)
            {
                SetPixel(bgra, w, h, x, cy - half + t, fg, fg, fg);
                SetPixel(bgra, w, h, x, cy + half - t, fg, fg, fg);
            }
        }
        for (int y = cy - half; y <= cy + half; y++)
        {
            for (int t = 0; t < thick; t++)
            {
                SetPixel(bgra, w, h, maxCx - half + t, y, fg, fg, fg);
                SetPixel(bgra, w, h, maxCx + half - t, y, fg, fg, fg);
            }
        }

        // Minimize horizontal dash
        int minCx = w - 2 * btnW - btnW / 2;
        for (int x = minCx - half; x <= minCx + half; x++)
        {
            for (int t = 0; t < thick; t++)
            {
                SetPixel(bgra, w, h, x, cy + t, fg, fg, fg);
            }
        }
    }

    private static void SetPixel(byte[] bgra, int w, int h, int x, int y, byte r, byte g, byte b)
    {
        if ((uint)x >= (uint)w || (uint)y >= (uint)h) return;
        int i = (y * w + x) * 4;
        bgra[i + 0] = b;
        bgra[i + 1] = g;
        bgra[i + 2] = r;
        bgra[i + 3] = 255;
    }

    private static void CompositeCardWithShadow(
        byte[] dst, int dstW, int dstH,
        byte[] card, int cardW, int cardH,
        int ox, int oy, bool isDark)
    {
        const int radius = 16;
        double maxAlpha = isDark ? 0.48 : 0.24;

        // Soft elevation shadow behind the floating Fluent window
        int sy0 = Math.Max(0, oy - radius + 4);
        int sy1 = Math.Min(dstH, oy + cardH + radius + 6);
        int sx0 = Math.Max(0, ox - radius);
        int sx1 = Math.Min(dstW, ox + cardW + radius);
        for (int y = sy0; y < sy1; y++)
        {
            int dy = y < oy + 4 ? (oy + 4 - y) : (y >= oy + cardH + 4 ? y - (oy + cardH + 4) + 1 : 0);
            for (int x = sx0; x < sx1; x++)
            {
                int dx = x < ox ? (ox - x) : (x >= ox + cardW ? x - (ox + cardW) + 1 : 0);
                if (dx == 0 && dy == 0) continue;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist >= radius) continue;
                double falloff = 1.0 - (dist / radius);
                double a = maxAlpha * falloff * falloff;
                int di = (y * dstW + x) * 4;
                double keep = 1.0 - a;
                dst[di + 0] = (byte)Math.Round(dst[di + 0] * keep);
                dst[di + 1] = (byte)Math.Round(dst[di + 1] * keep);
                dst[di + 2] = (byte)Math.Round(dst[di + 2] * keep);
            }
        }

        // Blit card with clean 8px rounded corners
        const int cr = 8;
        for (int y = 0; y < cardH; y++)
        {
            int ty = oy + y;
            if ((uint)ty >= (uint)dstH) continue;
            for (int x = 0; x < cardW; x++)
            {
                int tx = ox + x;
                if ((uint)tx >= (uint)dstW) continue;

                int rx = x < cr ? cr - x : (x >= cardW - cr ? x - (cardW - cr - 1) : 0);
                int ry = y < cr ? cr - y : (y >= cardH - cr ? y - (cardH - cr - 1) : 0);
                if (rx > 0 && ry > 0 && rx * rx + ry * ry > cr * cr) continue;

                int si = (y * cardW + x) * 4;
                int di = (ty * dstW + tx) * 4;
                dst[di + 0] = card[si + 0];
                dst[di + 1] = card[si + 1];
                dst[di + 2] = card[si + 2];
                dst[di + 3] = 255;
            }
        }
    }

    private static byte[] ResampleBgraArea(
        byte[] src, int srcW, int srcH,
        int cropX, int cropY, int cropW, int cropH,
        int targetW, int targetH)
    {
        int cx = Math.Clamp(cropX, 0, Math.Max(0, srcW - 1));
        int cy = Math.Clamp(cropY, 0, Math.Max(0, srcH - 1));
        int cw = Math.Clamp(cropW, 1, Math.Max(1, srcW - cx));
        int ch = Math.Clamp(cropH, 1, Math.Max(1, srcH - cy));
        byte[] dst = new byte[targetW * targetH * 4];
        double scaleX = (double)cw / targetW;
        double scaleY = (double)ch / targetH;

        for (int dy = 0; dy < targetH; dy++)
        {
            double sy0 = cy + dy * scaleY;
            double sy1 = cy + (dy + 1) * scaleY;
            int iy0 = Math.Clamp((int)Math.Floor(sy0), 0, srcH - 1);
            int iy1 = Math.Clamp((int)Math.Ceiling(sy1) - 1, iy0, srcH - 1);

            for (int dx = 0; dx < targetW; dx++)
            {
                double sx0 = cx + dx * scaleX;
                double sx1 = cx + (dx + 1) * scaleX;
                int ix0 = Math.Clamp((int)Math.Floor(sx0), 0, srcW - 1);
                int ix1 = Math.Clamp((int)Math.Ceiling(sx1) - 1, ix0, srcW - 1);

                double sumB = 0, sumG = 0, sumR = 0, sumW = 0;
                for (int sy = iy0; sy <= iy1; sy++)
                {
                    double wy = Math.Max(0.0, Math.Min(sy + 1.0, sy1) - Math.Max((double)sy, sy0));
                    if (wy <= 0.0) wy = 1.0;
                    int row = sy * srcW * 4;
                    for (int sx = ix0; sx <= ix1; sx++)
                    {
                        double wx = Math.Max(0.0, Math.Min(sx + 1.0, sx1) - Math.Max((double)sx, sx0));
                        if (wx <= 0.0) wx = 1.0;
                        double w = wx * wy;
                        int si = row + sx * 4;
                        sumB += src[si + 0] * w;
                        sumG += src[si + 1] * w;
                        sumR += src[si + 2] * w;
                        sumW += w;
                    }
                }

                int di = (dy * targetW + dx) * 4;
                if (sumW > 0.0)
                {
                    dst[di + 0] = (byte)Math.Clamp((int)Math.Round(sumB / sumW), 0, 255);
                    dst[di + 1] = (byte)Math.Clamp((int)Math.Round(sumG / sumW), 0, 255);
                    dst[di + 2] = (byte)Math.Clamp((int)Math.Round(sumR / sumW), 0, 255);
                }
                dst[di + 3] = 255;
            }
        }
        return dst;
    }

    private static readonly uint[] PngCrcTable = BuildPngCrcTable();

    private static uint[] BuildPngCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    private static uint PngCrc32(byte[] typeBytes, byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in typeBytes) c = PngCrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (byte b in data) c = PngCrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    private static void WriteBe32(Stream s, uint v)
    {
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)v);
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        WriteBe32(s, (uint)data.Length);
        s.Write(typeBytes, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        WriteBe32(s, PngCrc32(typeBytes, data));
    }

    private static void WritePngRgbaFromBgra(string path, byte[] bgra, int width, int height)
    {
        int rowBytes = width * 4;
        byte[] raw = new byte[height * (rowBytes + 1)];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (rowBytes + 1);
            raw[dstRow] = 0;
            int srcRow = y * rowBytes;
            for (int x = 0; x < width; x++)
            {
                int si = srcRow + x * 4;
                int di = dstRow + 1 + x * 4;
                raw[di + 0] = bgra[si + 2];
                raw[di + 1] = bgra[si + 1];
                raw[di + 2] = bgra[si + 0];
                raw[di + 3] = 255;
            }
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zs.Write(raw, 0, raw.Length);
            }
            compressed = ms.ToArray();
        }

        byte[] ihdr = new byte[13];
        ihdr[0] = (byte)(width >> 24);
        ihdr[1] = (byte)(width >> 16);
        ihdr[2] = (byte)(width >> 8);
        ihdr[3] = (byte)width;
        ihdr[4] = (byte)(height >> 24);
        ihdr[5] = (byte)(height >> 16);
        ihdr[6] = (byte)(height >> 8);
        ihdr[7] = (byte)height;
        ihdr[8] = 8;
        ihdr[9] = 6;

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = File.Create(path);
        fs.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        WritePngChunk(fs, "IHDR", ihdr);
        WritePngChunk(fs, "IDAT", compressed);
        WritePngChunk(fs, "IEND", []);
    }
}
