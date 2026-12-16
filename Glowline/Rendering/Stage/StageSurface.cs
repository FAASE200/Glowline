using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Models;
using Glowline.Services;
using Vortice.Direct3D9;

namespace Glowline.Rendering.Stage;

/// <summary>
/// The 3D stage as one flat element, so it takes its place among the other layers. Live, the picture stays in the
/// graphics card (shared with WPF); still, it is one ordinary bitmap. It recovers by itself when the card is lost.
/// </summary>
public sealed class StageSurface : Image, IDisposable
{
    readonly IntPtr _window;
    StageRenderer? _renderer;
    D3DImage? _image;
    IDirect3D9Ex? _direct3D;
    IDirect3DDevice9Ex? _device;
    IDirect3DTexture9? _shared;
    (byte[] Pixels, int Width, int Height)? _cover;
    bool _live, _software;
    int _failures;
    DateTime _retryAt;

    /// <summary>Says whether there is something to grab at a point of this element, so the layers behind stay reachable.</summary>
    public Func<Point, bool>? Grabs { get; set; }

    public StageRenderer? Renderer => _renderer;
    /// <summary>How many pictures were drawn so far.</summary>
    public int Pictures { get; private set; }
    public bool Live => _live && _renderer is not null;
    /// <summary>The card failed too many times: the stage stays off until something changes.</summary>
    public bool GaveUp => _failures >= 4;

    public StageSurface(IntPtr window)
    {
        _window = window;
        Stretch = Stretch.Fill;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        Grabs?.Invoke(p.HitPoint) == true ? new PointHitTestResult(this, p.HitPoint) : null;

    public void SetCover(BitmapSource? art)
    {
        _cover = null;
        if (art is not null)
            try
            {
                // Big covers only cost memory here: the picture is never larger than a part of the window.
                var scale = Math.Min(1, 1024.0 / Math.Max(1, Math.Max(art.PixelWidth, art.PixelHeight)));
                BitmapSource source = scale < 1 ? new TransformedBitmap(art, new ScaleTransform(scale, scale)) : art;
                source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
                source.CopyPixels(pixels, source.PixelWidth * 4, 0);
                _cover = (pixels, source.PixelWidth, source.PixelHeight);
            }
            catch (Exception ex)
            {
                Log.Write("3D cover: " + ex.Message);
            }
        ApplyCover();
    }

    void ApplyCover()
    {
        if (_renderer is null) return;
        if (_cover is { } c) _renderer.SetCover(c.Pixels, c.Width, c.Height);
        else _renderer.SetCover(null, 0, 0);
    }

    /// <summary>Draws the stage. Returns false when nothing could be drawn (a lost card is tried again a little later).</summary>
    /// <param name="live">Keep the picture in the card; otherwise one still bitmap is made.</param>
    /// <param name="software">Draw with the processor, for computers without a usable card.</param>
    /// <param name="guides">What only the editor shows.</param>
    public bool Draw(Stage3D stage, in StageView view, IReadOnlyList<StageItem> items, int width, int height, StageSettings settings, bool live, bool software, StageGuides? guides = null)
    {
        if (GaveUp || DateTime.UtcNow < _retryAt || width < 2 || height < 2) return false;
        try
        {
            if (_renderer is not null && (live != _live || software != _software)) Release();
            (_live, _software) = (live, software);
            if (_renderer is null)
            {
                long luid = 0;
                if (live) luid = StartDirect3D();
                _renderer = new StageRenderer(software, luid);
                ApplyCover();
                Log.Write($"3D: {(live ? "live" : "still")} on {_renderer.Adapter}");
            }
            if (_renderer.Resize(width, height, settings, shared: live) && live) Share();
            _renderer.Render(stage, view, items, guides);
            if (live)
            {
                if (_image is { IsFrontBufferAvailable: true })
                {
                    _image.Lock();
                    _image.AddDirtyRect(new Int32Rect(0, 0, _image.PixelWidth, _image.PixelHeight));
                    _image.Unlock();
                }
            }
            else Source = Still();
            _failures = 0;
            Pictures++;
            return true;
        }
        catch (Exception ex)
        {
            _failures++;
            _retryAt = DateTime.UtcNow.AddSeconds(_failures);
            Log.Write($"3D stopped ({_failures}): {ex.Message}");
            Release();
            return false;
        }
    }

    /// <summary>The last picture as an ordinary bitmap; null when there is none.</summary>
    public BitmapSource? Still()
    {
        if (_renderer is not { Width: > 1 } r) return null;
        var picture = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Pbgra32, null, r.Read(), r.Width * 4);
        picture.Freeze();
        return picture;
    }

    /// <summary>
    /// Redraws one corner of WPF's copy. Windows spaces its refreshes evenly only while something changes, so when
    /// the stage skips a refresh (a frame rate limit) this keeps the rhythm and the motion stays smooth.
    /// </summary>
    public void KeepRhythm()
    {
        if (!Live || _image is not { IsFrontBufferAvailable: true } || _image.PixelWidth < 1) return;
        _image.Lock();
        _image.AddDirtyRect(new Int32Rect(0, 0, 1, 1));
        _image.Unlock();
    }

    /// <summary>Lets a stopped stage try again (a new design, a new song, another quality).</summary>
    public void Forgive()
    {
        _failures = 0;
        _retryAt = default;
    }

    /// <returns>The adapter WPF draws with, so the stage uses the same one.</returns>
    long StartDirect3D()
    {
        D3D9.Direct3DCreate9Ex(out _direct3D).CheckError();
        _device = _direct3D!.CreateDeviceEx(0, DeviceType.Hardware, IntPtr.Zero,
            CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve,
            new PresentParameters
            {
                Windowed = true,
                SwapEffect = SwapEffect.Discard,
                DeviceWindowHandle = _window,
                PresentationInterval = PresentInterval.Immediate,
            });
        _image = new D3DImage();
        _image.IsFrontBufferAvailableChanged += FrontBufferChanged;
        Source = _image;
        var luid = _direct3D.GetAdapterLuid(0);
        return ((long)luid.HighPart << 32) | luid.LowPart;
    }

    void FrontBufferChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Back from a locked screen or a driver restart: WPF needs the picture handed over again.
        if (e.NewValue is true) ShowBack();
    }

    void Share()
    {
        HideBack();
        _shared?.Dispose();
        _shared = null;
        var handle = _renderer!.SharedHandle;
        _shared = _device!.CreateTexture((uint)_renderer.Width, (uint)_renderer.Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default, ref handle);
        ShowBack();
    }

    void ShowBack()
    {
        if (_image is null || _shared is null) return;
        using var surface = _shared.GetSurfaceLevel(0);
        SetBack(surface.NativePointer);
    }

    void HideBack() => SetBack(IntPtr.Zero);

    void SetBack(IntPtr surface)
    {
        if (_image is null) return;
        _image.Lock();
        // The fallback copy keeps the stage visible over remote desktop and while WPF draws by software.
        _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface, true);
        _image.Unlock();
    }

    void Release()
    {
        try { HideBack(); }
        catch (Exception ex) { Log.Write("3D release: " + ex.Message); }
        if (_image is not null) _image.IsFrontBufferAvailableChanged -= FrontBufferChanged;
        if (_live) Source = null;
        _image = null;
        _shared?.Dispose();
        _shared = null;
        _renderer?.Dispose();
        _renderer = null;
        _device?.Dispose();
        _device = null;
        _direct3D?.Dispose();
        _direct3D = null;
    }

    public void Dispose()
    {
        Release();
        Source = null;
    }
}
