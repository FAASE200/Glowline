using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Visualizer framing: how the background fills the window (fit, zoom, position,
// blur, vignette), dragging the background and the credits into place, the veil
// that hugs the lyric lines, and files dropped onto the window.
public partial class FullscreenWindow
{
    bool _backgroundDragging;
    bool _backgroundDragMoved;
    Point _backgroundDragStart;
    double _backgroundFocusX0;
    double _backgroundFocusY0;

    bool _creditsDragging;
    bool _creditsDragMoved;
    Point _creditsDragStart;
    Point _creditsBoxStart;

    Rect _visualizerTextRect = Rect.Empty;

    // ------------------------------------------------------------------
    // Background fit

    /// <summary>Where a picture of <paramref name="nw"/>×<paramref name="nh"/> pixels goes in a <paramref name="w"/>×<paramref name="h"/> window.</summary>
    internal static Rect FitBackgroundRect(double nw, double nh, double w, double h, VisualizerBackgroundFit fit,
        double zoom, double focusX, double focusY, double dpiScale = 1)
    {
        if (nw < 1 || nh < 1 || w < 1 || h < 1) return new Rect(0, 0, Math.Max(0, w), Math.Max(0, h));
        double dw, dh;
        switch (fit)
        {
            case VisualizerBackgroundFit.Contain:
            {
                var s = Math.Min(w / nw, h / nh);
                dw = nw * s;
                dh = nh * s;
                break;
            }
            case VisualizerBackgroundFit.Stretch:
                dw = w;
                dh = h;
                break;
            case VisualizerBackgroundFit.Original:
                dw = nw / Math.Max(0.5, dpiScale);
                dh = nh / Math.Max(0.5, dpiScale);
                break;
            default:
            {
                var s = Math.Max(w / nw, h / nh);
                dw = nw * s;
                dh = nh * s;
                break;
            }
        }
        zoom = Math.Clamp(double.IsFinite(zoom) ? zoom : 1, 1, 3);
        dw *= zoom;
        dh *= zoom;
        // The focus point decides which part stays in view when the picture is bigger
        // than the window, and where it sits when it is smaller.
        var x = (w - dw) * Math.Clamp(focusX, 0, 1);
        var y = (h - dh) * Math.Clamp(focusY, 0, 1);
        return new Rect(Math.Round(x), Math.Round(y), Math.Round(dw), Math.Round(dh));
    }

    void LayoutVisualizerBackground()
    {
        if (!_visualizerActive) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var v = Visualizer;

        VisualizerVignette.Opacity = Math.Clamp(v.BackgroundVignette, 0, 1);
        // A full-screen blur over a playing video is the heaviest effect there is.
        var blur = App.LowResources ? 0 : Math.Clamp(v.BackgroundBlur, 0, 30) * VisualizerViewportScale();
        if (blur >= 0.5)
        {
            if (VisualizerMediaCanvas.Effect is not BlurEffect effect)
            {
                effect = new BlurEffect { RenderingBias = RenderingBias.Performance };
                VisualizerMediaCanvas.Effect = effect;
            }
            effect.Radius = blur;
        }
        else if (VisualizerMediaCanvas.Effect is not null)
        {
            VisualizerMediaCanvas.Effect = null;
        }

        var video = v.BackgroundKind == VisualizerBackgroundKind.Video;
        double nw = 0, nh = 0;
        if (video && _visualizerVideoReady)
        {
            nw = VisualizerVideo.NaturalVideoWidth;
            nh = VisualizerVideo.NaturalVideoHeight;
        }
        else if (!video && VisualizerImage.Source is BitmapSource bitmap)
        {
            nw = bitmap.PixelWidth;
            nh = bitmap.PixelHeight;
        }

        FrameworkElement element = video ? VisualizerVideo : VisualizerImage;
        var rect = nw >= 1 && nh >= 1
            ? FitBackgroundRect(nw, nh, w, h, v.BackgroundFit, v.BackgroundZoom, v.BackgroundFocusX, v.BackgroundFocusY,
                VisualTreeHelper.GetDpi(this).DpiScaleX)
            : new Rect(0, 0, w, h);
        element.Width = rect.Width;
        element.Height = rect.Height;
        Canvas.SetLeft(element, rect.X);
        Canvas.SetTop(element, rect.Y);
        if (video) LayoutVideoStandby();

        // Empty sides of a fitted picture get its own blurred copy (still pictures only:
        // a blurred copy of a playing video would cost a second video render).
        var leavesGaps = rect.X > 0.5 || rect.Y > 0.5 || rect.Right < w - 0.5 || rect.Bottom < h - 0.5;
        var bars = !video && v.BackgroundBlurredBars && VisualizerBars.Source is not null && leavesGaps;
        VisualizerBarsHost.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
        if (bars)
        {
            VisualizerBars.Width = w;
            VisualizerBars.Height = h;
        }
    }

    /// <summary>A copy a few dozen pixels wide: stretched over the window it already looks blurred.</summary>
    static BitmapSource? TinyCopy(BitmapSource frame)
    {
        try
        {
            if (frame.PixelWidth < 2 || frame.PixelHeight < 2) return null;
            var scale = 48.0 / frame.PixelWidth;
            var tiny = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            var copy = new WriteableBitmap(tiny);
            copy.Freeze();
            return copy;
        }
        catch (Exception ex)
        {
            Log.Write("visualizer bars: " + ex.Message);
            return null;
        }
    }

    TimeSpan GifDelay(TimeSpan delay)
    {
        var speed = _visualizerActive ? BackgroundPlaybackRate() : 1;
        return TimeSpan.FromMilliseconds(Math.Max(15, delay.TotalMilliseconds / speed));
    }

    bool VisualizerHasFile() =>
        Visualizer.BackgroundKind != VisualizerBackgroundKind.Color && VisualizerMediaStore.Resolve(Visualizer.BackgroundFile) is not null;

    // ------------------------------------------------------------------
    // Dragging the background to frame it; the wheel zooms

    void BackgroundHit_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_visualizerEditing) return;
        SelectLayer(null);
        _backgroundDragging = true;
        _backgroundDragMoved = false;
        _backgroundDragStart = e.GetPosition(VisualizerLayer);
        _backgroundFocusX0 = Visualizer.BackgroundFocusX;
        _backgroundFocusY0 = Visualizer.BackgroundFocusY;
        VisualizerBackgroundHit.CaptureMouse();
        e.Handled = true;
    }

    void BackgroundHit_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_backgroundDragging) return;
        var point = e.GetPosition(VisualizerLayer);
        var dx = point.X - _backgroundDragStart.X;
        var dy = point.Y - _backgroundDragStart.Y;
        if (!_backgroundDragMoved && Math.Abs(dx) + Math.Abs(dy) < 5) return;
        _backgroundDragMoved = true;
        if (!VisualizerHasFile()) return;

        FrameworkElement element = Visualizer.BackgroundKind == VisualizerBackgroundKind.Video ? VisualizerVideo : VisualizerImage;
        var freeX = VisualizerLayer.ActualWidth - element.Width;
        var freeY = VisualizerLayer.ActualHeight - element.Height;
        // The picture follows the pointer: its offset is free space × focus.
        if (Math.Abs(freeX) > 1) Visualizer.BackgroundFocusX = Math.Clamp(_backgroundFocusX0 + dx / freeX, 0, 1);
        if (Math.Abs(freeY) > 1) Visualizer.BackgroundFocusY = Math.Clamp(_backgroundFocusY0 + dy / freeY, 0, 1);
        LayoutVisualizerBackground();
    }

    void BackgroundHit_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_backgroundDragging) return;
        _backgroundDragging = false;
        VisualizerBackgroundHit.ReleaseMouseCapture();
        e.Handled = true;
        if (_backgroundDragMoved)
        {
            BackgroundOptionChanged();
            return;
        }
        OpenVisualizerMenu(VisualizerMenuKind.Background);
    }

    void BackgroundHit_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_visualizerEditing || !VisualizerHasFile()) return;
        var step = e.Delta > 0 ? 1.08 : 1 / 1.08;
        var zoom = Math.Clamp(Visualizer.BackgroundZoom * step, 1, 3);
        if (Math.Abs(zoom - Visualizer.BackgroundZoom) < 0.0001) return;
        Visualizer.BackgroundZoom = Math.Round(zoom, 3);
        BackgroundOptionChanged();
        RefreshVisualizerLoaders();
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Dragging the credits; where they land decides their alignment

    void CreditsHandle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_visualizerEditing) return;
        _creditsDragging = true;
        _creditsDragMoved = false;
        OpenVisualizerMenu(VisualizerMenuKind.Credits);
        _creditsDragStart = e.GetPosition(VisualizerLayer);
        _creditsBoxStart = new Point(Canvas.GetLeft(VisualizerCreditsBox), Canvas.GetTop(VisualizerCreditsBox));
        VisualizerCreditsHandle.CaptureMouse();
        e.Handled = true;
    }

    void CreditsHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_creditsDragging) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var point = e.GetPosition(VisualizerLayer);
        var dx = point.X - _creditsDragStart.X;
        var dy = point.Y - _creditsDragStart.Y;
        if (!_creditsDragMoved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        _creditsDragMoved = true;

        var bw = VisualizerCreditsBox.ActualWidth;
        var bh = VisualizerCreditsBox.ActualHeight;
        var left = Math.Clamp(_creditsBoxStart.X + dx, 0, Math.Max(0, w - bw));
        var top = Math.Clamp(_creditsBoxStart.Y + dy, 0, Math.Max(0, h - bh));
        var center = (left + bw / 2) / w;
        var align = center < 0.36 ? VisualizerTextAlign.Left : center > 0.64 ? VisualizerTextAlign.Right : VisualizerTextAlign.Center;
        if (align == VisualizerTextAlign.Center && Math.Abs(center - 0.5) * w < 12) left = w / 2 - bw / 2;
        var v = Visualizer;
        v.CreditsX = align switch
        {
            VisualizerTextAlign.Center => (left + bw / 2) / w,
            VisualizerTextAlign.Right => (left + bw) / w,
            _ => left / w,
        };
        v.CreditsY = top / h;
        if (v.CreditsAlign != align)
        {
            v.CreditsAlign = align;
            ApplyVisualizerCreditsStyle();
        }
        PlaceVisualizerCredits();
    }

    void CreditsHandle_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_creditsDragging) return;
        _creditsDragging = false;
        VisualizerCreditsHandle.ReleaseMouseCapture();
        e.Handled = true;
        if (!_creditsDragMoved) return;
        InvalidateVisualizerContrast();
        PersistVisualizer();
        RefreshVisualizerLoaders();
    }

    // ------------------------------------------------------------------
    // The veil: sized to the lyric lines on screen, not to the whole box

    void UpdateVisualizerVeil(bool animate = true)
    {
        if (!_visualizerActive) return;
        var boxW = VisualizerLyricsBox.ActualWidth > 0 ? VisualizerLyricsBox.ActualWidth : VisualizerLyricsBox.Width;
        var boxH = VisualizerLyricsBox.ActualHeight > 0 ? VisualizerLyricsBox.ActualHeight : VisualizerLyricsBox.Height;
        if (!double.IsFinite(boxW) || !double.IsFinite(boxH) || boxW < 1 || boxH < 1) return;

        var canvasW = LyricsCanvas.ActualWidth;
        var canvasH = LyricsCanvas.ActualHeight;
        var origin = new Point(0, 0);
        if (LyricsCanvas.IsVisible && canvasW > 1 && LyricsCanvas.IsDescendantOf(VisualizerLyricsBox))
            origin = LyricsCanvas.TransformToVisual(VisualizerLyricsBox).Transform(new Point(0, 0));
        else
        {
            canvasW = boxW;
            canvasH = boxH;
        }

        double textW, textTop, textBottom;
        var synced = LyricsCanvas.IsVisible && _blocks.Count > 0 && _tops.Count == _blocks.Count && canvasH > 1;
        if (synced)
        {
            var current = Math.Clamp(_currentLine < 0 ? 0 : _currentLine, 0, _blocks.Count - 1);
            var middle = canvasH / 2 + App.Designs.Active.Lyrics.VerticalOffset;
            var currentCenter = _tops[current] + _heights[current] / 2;
            textW = 0;
            textTop = double.MaxValue;
            textBottom = double.MinValue;
            // Lines that are clearly visible (the far ones have faded out).
            var reach = canvasH * 0.42 * 0.72;
            for (var i = 0; i < _blocks.Count; i++)
            {
                var center = _tops[i] + _heights[i] / 2 - currentCenter + middle;
                if (Math.Abs(center - canvasH / 2) > reach) continue;
                if (center + _heights[i] / 2 < 0 || center - _heights[i] / 2 > canvasH) continue;
                textW = Math.Max(textW, LyricTextWidth(i, canvasW));
                textTop = Math.Min(textTop, center - _heights[i] / 2);
                textBottom = Math.Max(textBottom, center + _heights[i] / 2);
            }
            if (textW < 1)
            {
                textW = LyricTextWidth(current, canvasW);
                textTop = middle - _heights[current] / 2;
                textBottom = middle + _heights[current] / 2;
            }
            textTop = Math.Max(0, textTop);
            textBottom = Math.Min(canvasH, textBottom);
        }
        else
        {
            textW = canvasW * 0.7;
            textTop = canvasH * 0.25;
            textBottom = canvasH * 0.75;
        }

        var alignment = CurrentLyricAlignment();
        var centerX = alignment switch
        {
            TextAlignment.Left => textW / 2,
            TextAlignment.Right => canvasW - textW / 2,
            _ => canvasW / 2,
        };
        var textRect = new Rect(origin.X + centerX - textW / 2, origin.Y + textTop, textW, Math.Max(1, textBottom - textTop));
        var boxLeft = Canvas.GetLeft(VisualizerLyricsBox);
        var boxTop = Canvas.GetTop(VisualizerLyricsBox);
        if (double.IsFinite(boxLeft) && double.IsFinite(boxTop))
            _visualizerTextRect = new Rect(textRect.X + boxLeft, textRect.Y + boxTop, textRect.Width, textRect.Height);

        var v = Visualizer;
        var font = Math.Max(12, _baseFontSize);
        var padX = font * 1.4 * Math.Clamp(v.VeilWidth, 0.2, 3);
        var padY = font * 1.0 * Math.Clamp(v.VeilHeight, 0.2, 3);
        var veil = new Rect(textRect.X - padX, textRect.Y - padY, textRect.Width + 2 * padX, textRect.Height + 2 * padY);
        SetVeilGeometry(veil, animate && !App.Designs.Active.ReduceMotion && VisualizerLyricsVeil.Background is not null);
    }

    void SetVeilGeometry(Rect rect, bool animate)
    {
        void Go(DependencyProperty property, double value)
        {
            if (!animate || !double.IsFinite((double)VisualizerLyricsVeil.GetValue(property)))
            {
                VisualizerLyricsVeil.BeginAnimation(property, null);
                VisualizerLyricsVeil.SetValue(property, value);
                return;
            }
            VisualizerLyricsVeil.BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        Go(WidthProperty, Math.Round(rect.Width));
        Go(HeightProperty, Math.Round(rect.Height));
        Go(Canvas.LeftProperty, Math.Round(rect.X));
        Go(Canvas.TopProperty, Math.Round(rect.Y));
    }

    // ------------------------------------------------------------------
    // Files dropped on the window: .glow visualizers, backgrounds and fonts

    static List<string> DroppedFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(File.Exists).ToList()
            : new List<string>();

    static bool IsGlowFile(string path) => string.Equals(Path.GetExtension(path), ".glow", StringComparison.OrdinalIgnoreCase);

    void VisualizerDragOver(object sender, DragEventArgs e)
    {
        var files = _visualizerActive ? DroppedFiles(e) : new List<string>();
        var usable = files.Any(f => IsGlowFile(f) || VisualizerMediaStore.KindForFile(f) is not null || VisualizerMediaStore.IsFontExtension(f) || ModelReader.IsModel(f));
        e.Effects = usable ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void VisualizerDrop(object sender, DragEventArgs e)
    {
        if (!_visualizerActive) return;
        var files = DroppedFiles(e);
        e.Handled = true;
        try
        {
            var glows = files.Where(IsGlowFile).ToList();
            if (glows.Count > 0)
            {
                var imported = await ImportGlowFilesAsync(glows);
                // One visualizer dropped: show it right away. Several: they wait in the library.
                if (imported.Count == 1) await ApplyVisualizerFromLibraryAsync(imported[0]);
                if (!_visualizerEditing) BeginVisualizerEditing();
                OpenVisualizerMenu(VisualizerMenuKind.Library);
                return;
            }
            // Models, and any number of pictures while editing, become elements of the design.
            var models = files.Any(ModelReader.IsModel);
            if (models && !_visualizerEditing) BeginVisualizerEditing();
            if (_visualizerEditing && (models || files.Count(f => VisualizerMediaStore.KindForFile(f) is VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif) > 1))
            {
                // In the 3D tab a picture lands on the stage.
                await ImportFilesAsync(files, _directorTab == DirectorTab.Stage ? ImportAs.Solid : ImportAs.Flat);
                return;
            }
            var media = files.FirstOrDefault(f => VisualizerMediaStore.KindForFile(f) is not null);
            if (media is not null)
            {
                // While building, a dropped picture becomes a layer; the Background menu replaces the background.
                if (_visualizerEditing && VisualizerMediaStore.KindForFile(media) is VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif
                    && await (_directorTab == DirectorTab.Stage ? AddStagePictureAsync(media) : AddSceneImageAsync(media))) return;
                await SetVisualizerBackgroundFileAsync(media);
                return;
            }
            var font = files.FirstOrDefault(VisualizerMediaStore.IsFontExtension);
            if (font is not null) await ImportVisualizerFontAsync(font);
        }
        catch (Exception ex)
        {
            Log.Write("visualizer drop: " + ex.Message);
        }
    }
}
