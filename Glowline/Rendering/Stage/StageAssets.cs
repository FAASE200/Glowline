using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Models;
using Glowline.Services;

namespace Glowline.Rendering.Stage;

/// <summary>A picture ready to be worn on the stage: BGRA pixels, one set for each frame when it is an animated GIF.</summary>
public sealed class StagePicture
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required IReadOnlyList<byte[]> Frames { get; init; }
    /// <summary>When each frame ends, in seconds from the first one.</summary>
    public IReadOnlyList<double> Ends { get; init; } = Array.Empty<double>();
    public bool SeeThrough { get; init; }
    /// <summary>The edge of what is not see-through, as fractions of the picture with Y up from its middle; holes run the other way.</summary>
    public IReadOnlyList<Vector2[]> Outline { get; init; } = Array.Empty<Vector2[]>();
    public float Aspect => (float)Width / Height;

    public int FrameAt(double time)
    {
        if (Frames.Count < 2 || Ends.Count != Frames.Count || !(time >= 0)) return 0;
        var t = time % Ends[^1];
        var i = 0;
        while (i < Ends.Count - 1 && Ends[i] <= t) i++;
        return i;
    }
}

/// <summary>
/// The user's own pictures and models while the stage shows them. They are opened away from the window's thread and kept
/// only as long as the design in use has them; a design without any costs nothing.
/// </summary>
public static class StageAssets
{
    const int MaxSide = 2048;
    const long MaxGifBytes = 96L * 1024 * 1024;

    static readonly object Gate = new();
    static readonly Dictionary<string, Task<object?>> Files = new(StringComparer.Ordinal);

    /// <summary>A file finished opening (on any thread).</summary>
    public static event Action? Ready;

    static bool IsModel(string asset) => asset.EndsWith(".glb", StringComparison.OrdinalIgnoreCase);

    static Task<object?> Open(string asset)
    {
        lock (Gate)
        {
            if (Files.TryGetValue(asset, out var known)) return known;
            var task = Task.Run(() =>
            {
                try { return Load(asset); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Write($"3D file {asset}: {ex.Message}");
                    return null;
                }
            });
            Files[asset] = task;
            _ = task.ContinueWith(_ => Ready?.Invoke(), TaskScheduler.Default);
            return task;
        }
    }

    static object? Get(string asset) => asset.Length > 0 && Open(asset) is { IsCompletedSuccessfully: true } done ? done.Result : null;

    public static StagePicture? Picture(string asset) => Get(asset) as StagePicture;

    /// <summary>The body of a model, with the pictures its parts wear; null while it is being opened or when it can't be.</summary>
    internal static LoadedModel? Model(string asset) => Get(asset) as LoadedModel;

    internal sealed record LoadedModel(StageMesh Mesh, IReadOnlyList<StagePicture> Pictures, int Triangles);

    /// <summary>The picture behind a name the renderer uses: a file, or one of a model ("file#2").</summary>
    internal static StagePicture? Skin(string key)
    {
        var mark = key.LastIndexOf('#');
        if (mark < 0) return Picture(key);
        return Model(key[..mark]) is { } m && int.TryParse(key[(mark + 1)..], out var i) && i >= 0 && i < m.Pictures.Count ? m.Pictures[i] : null;
    }

    /// <summary>The file of an object that has one.</summary>
    static string AssetOf(StageObject o) => o.Kind is StageKind.Picture or StageKind.Shape or StageKind.Model ? o.Asset : "";

    /// <summary>False while the file of an object is still being opened.</summary>
    public static bool IsReady(StageObject o) => AssetOf(o) is not { Length: > 0 } asset || Open(asset).IsCompleted;

    /// <summary>Opens every file of a stage, for a picture that can't wait for the next one.</summary>
    public static Task LoadAsync(Stage3D stage) => Task.WhenAll(stage.Objects.Where(o => o.Visible).Select(AssetOf).Where(a => a.Length > 0).Distinct().Select(Open));

    static readonly List<string> Pinned = new();

    /// <summary>Keeps the files of a stage that is being drawn somewhere else, until it is disposed.</summary>
    public static IDisposable Pin(Stage3D stage)
    {
        var assets = stage.Objects.Select(AssetOf).Where(a => a.Length > 0).ToList();
        lock (Gate) Pinned.AddRange(assets);
        return new Unpin(assets);
    }

    sealed class Unpin(List<string> assets) : IDisposable
    {
        public void Dispose()
        {
            lock (Gate) foreach (var asset in assets) Pinned.Remove(asset);
            assets.Clear();
        }
    }

    /// <summary>Says whether a picture the renderer wore is still around, without opening it again.</summary>
    internal static bool Holds(string key)
    {
        var mark = key.LastIndexOf('#');
        lock (Gate) return Files.ContainsKey(mark < 0 ? key : key[..mark]);
    }

    /// <summary>Forgets the files no design in use has any more.</summary>
    public static void Keep(Stage3D? stage)
    {
        var used = stage?.Objects.Select(AssetOf).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
        lock (Gate)
            foreach (var asset in Files.Keys.Where(a => !used.Contains(a) && !Pinned.Contains(a)).ToList()) Files.Remove(asset);
    }

    // ------------------------------------------------------------------ opening

    static object? Load(string asset)
    {
        if (IsModel(asset))
        {
            if (VisualizerMediaStore.ResolveModel(asset) is not { } file) return null;
            var model = ModelReader.Read(File.ReadAllBytes(file), ".glb", new AsTheyAre());
            var pictures = model.Pictures.Select(p => Decode(new MemoryStream(p), outline: false)).ToList();
            return new LoadedModel(StageMesh.From(model), pictures, model.Triangles);
        }
        if (VisualizerMediaStore.Resolve(asset) is not { } path) return null;
        if (VisualizerMediaStore.KindForFile(path) == VisualizerBackgroundKind.Gif && Animated(path) is { } gif) return gif;
        using var stream = File.OpenRead(path);
        return Decode(stream, outline: true);
    }

    // What is in the store was already cleaned when it came in.
    sealed class AsTheyAre : IModelPictures
    {
        public byte[]? Clean(byte[] picture) => picture;
        public Vector4? Average(byte[] picture) => null;
    }

    static StagePicture Decode(Stream stream, bool outline)
    {
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return From(new[] { Pixels(frame, MaxSide, out var w, out var h) }, w, h, outline);
    }

    static StagePicture From(IReadOnlyList<byte[]> frames, int w, int h, bool outline, IReadOnlyList<double>? ends = null)
    {
        var clear = frames.Any(f => { for (var i = 3; i < f.Length; i += 4) if (f[i] < 250) return true; return false; });
        return new StagePicture
        {
            Width = w, Height = h, Frames = frames, SeeThrough = clear, Ends = ends ?? Array.Empty<double>(),
            Outline = outline && clear ? PictureOutline.Trace(frames[0], w, h) : Array.Empty<Vector2[]>(),
        };
    }

    static byte[] Pixels(BitmapSource source, int side, out int width, out int height)
    {
        var scale = Math.Min(1, (double)side / Math.Max(1, Math.Max(source.PixelWidth, source.PixelHeight)));
        if (scale < 1) source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        (width, height) = (source.PixelWidth, source.PixelHeight);
        var pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    /// <summary>Every frame of a GIF, as large as they fit together in memory; null when it doesn't move.</summary>
    static StagePicture? Animated(string path)
    {
        var frames = FullscreenWindow.DecodeGif(path, default);
        if (frames.Count < 2) return null;
        var (w0, h0) = (frames[0].Frame.PixelWidth, frames[0].Frame.PixelHeight);
        var fit = Math.Sqrt((double)MaxGifBytes / frames.Count / 4 / Math.Max(1, w0 * h0));
        var side = (int)Math.Clamp(Math.Max(w0, h0) * Math.Min(1, fit), 16, 1024);
        var (pixels, ends, time, w, h) = (new List<byte[]>(), new List<double>(), 0.0, 0, 0);
        foreach (var (frame, delay) in frames)
        {
            var p = Pixels(frame, side, out var fw, out var fh);
            if (pixels.Count > 0 && (fw, fh) != (w, h)) continue;
            (w, h) = (fw, fh);
            pixels.Add(p);
            ends.Add(time += Math.Max(0.02, delay.TotalSeconds));
        }
        return From(pixels, w, h, outline: true, ends);
    }
}

/// <summary>Finds the edge of a picture with a see-through background, so it can be cut out of a solid sheet.</summary>
public static class PictureOutline
{
    const int Cells = 220;

    public static IReadOnlyList<Vector2[]> Trace(byte[] bgra, int width, int height)
    {
        var step = Math.Max(1.0, Math.Max(width, height) / (double)Cells);
        var (gw, gh) = ((int)Math.Ceiling(width / step), (int)Math.Ceiling(height / step));
        // One empty cell all around closes every line.
        var (w, h) = (gw + 2, gh + 2);
        var a = new float[w * h];
        for (var y = 0; y < gh; y++)
            for (var x = 0; x < gw; x++)
            {
                var (x0, y0) = ((int)(x * step), (int)(y * step));
                var (x1, y1) = (Math.Min(width, Math.Max(x0 + 1, (int)((x + 1) * step))), Math.Min(height, Math.Max(y0 + 1, (int)((y + 1) * step))));
                long sum = 0;
                for (var yy = y0; yy < y1; yy++) for (var xx = x0; xx < x1; xx++) sum += bgra[(yy * width + xx) * 4 + 3];
                a[(y + 1) * w + x + 1] = sum / 255f / Math.Max(1, (x1 - x0) * (y1 - y0));
            }

        // Every crossing of the edge has a number; each square says which one follows which.
        const float level = 0.5f;
        var next = new Dictionary<int, int>();
        var at = new Dictionary<int, Vector2>();
        int Across(int x, int y)
        {
            var (p, q) = (a[y * w + x], a[y * w + x + 1]);
            at[(y * w + x) * 2] = new Vector2(x + (level - p) / (q - p), y);
            return (y * w + x) * 2;
        }
        int Down(int x, int y)
        {
            var (p, q) = (a[y * w + x], a[(y + 1) * w + x]);
            at[(y * w + x) * 2 + 1] = new Vector2(x, y + (level - p) / (q - p));
            return (y * w + x) * 2 + 1;
        }
        for (var y = 0; y + 1 < h; y++)
            for (var x = 0; x + 1 < w; x++)
            {
                var kind = (a[y * w + x] > level ? 1 : 0) | (a[y * w + x + 1] > level ? 2 : 0) | (a[(y + 1) * w + x + 1] > level ? 4 : 0) | (a[(y + 1) * w + x] > level ? 8 : 0);
                if (kind is 0 or 15) continue;
                int Top() => Across(x, y);
                int Bottom() => Across(x, y + 1);
                int Left() => Down(x, y);
                int Right() => Down(x + 1, y);
                switch (kind)
                {
                    case 1: next[Left()] = Top(); break;
                    case 2: next[Top()] = Right(); break;
                    case 3: next[Left()] = Right(); break;
                    case 4: next[Right()] = Bottom(); break;
                    case 5: next[Left()] = Top(); next[Right()] = Bottom(); break;
                    case 6: next[Top()] = Bottom(); break;
                    case 7: next[Left()] = Bottom(); break;
                    case 8: next[Bottom()] = Left(); break;
                    case 9: next[Bottom()] = Top(); break;
                    case 10: next[Top()] = Right(); next[Bottom()] = Left(); break;
                    case 11: next[Bottom()] = Right(); break;
                    case 12: next[Right()] = Left(); break;
                    case 13: next[Right()] = Top(); break;
                    case 14: next[Top()] = Left(); break;
                }
            }

        var lines = new List<(Vector2[] Line, float Area)>();
        while (next.Count > 0)
        {
            var line = new List<Vector2>();
            var start = next.First().Key;
            for (var i = start; next.Remove(i, out var to); i = to) line.Add(at[i]);
            if (line.Count < 4) continue;
            var soft = new Vector2[line.Count];
            for (var i = 0; i < soft.Length; i++) soft[i] = (line[(i + soft.Length - 1) % soft.Length] + line[i] * 2 + line[(i + 1) % soft.Length]) / 4;
            var simple = Simplify(soft, 0.3f);
            float area = 0;
            for (var i = 0; i < simple.Length; i++)
            {
                var q = simple[(i + 1) % simple.Length];
                area += (simple[i].X * q.Y - q.X * simple[i].Y) / 2;
            }
            if (simple.Length > 2 && Math.Abs(area) > 6) lines.Add((simple, Math.Abs(area)));
        }
        Vector2 Place(Vector2 p) => new((float)((p.X - 0.5) * step / width) - 0.5f, 0.5f - (float)((p.Y - 0.5) * step / height));
        // Specks would only cost triangles.
        return lines.OrderByDescending(l => l.Area).Take(60).Select(l => l.Line.Select(Place).ToArray()).ToList();
    }

    /// <summary>Leaves out the points that change nothing (closed lines).</summary>
    static Vector2[] Simplify(Vector2[] line, float tolerance)
    {
        var n = line.Length;
        var far = 0;
        for (var i = 1; i < n; i++) if (Vector2.DistanceSquared(line[i], line[0]) > Vector2.DistanceSquared(line[far], line[0])) far = i;
        var keep = new bool[n];
        keep[0] = keep[far] = true;
        var work = new Stack<(int From, int To)>();
        work.Push((0, far));
        work.Push((far, n));
        while (work.Count > 0)
        {
            var (from, to) = work.Pop();
            var (p, q) = (line[from], line[to % n]);
            var d = q - p;
            var length = d.Length();
            var (most, where) = (tolerance, -1);
            for (var i = from + 1; i < to; i++)
            {
                var away = length < 1e-6f ? Vector2.Distance(line[i], p) : MathF.Abs(d.X * (line[i].Y - p.Y) - d.Y * (line[i].X - p.X)) / length;
                if (away > most) (most, where) = (away, i);
            }
            if (where < 0) continue;
            keep[where] = true;
            work.Push((from, where));
            work.Push((where, to));
        }
        return line.Where((_, i) => keep[i]).ToArray();
    }
}

/// <summary>Prepares the pictures inside a model the user imports: no larger than the stage uses and written again from their pixels.</summary>
public sealed class ModelPictures : IModelPictures
{
    long _pixels;

    static BitmapSource? Open(byte[] picture, int width = 0)
    {
        try
        {
            if (Security.ContentSignatures.Find(new MemoryStream(picture)) is not null) return null;
            var head = BitmapDecoder.Create(new MemoryStream(picture), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (head.PixelWidth > Security.GlowLimits.MaxPixelSide || head.PixelHeight > Security.GlowLimits.MaxPixelSide || (long)head.PixelWidth * head.PixelHeight > Security.GlowLimits.MaxPixels * 2) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > 0 && head.PixelWidth > width) image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(picture);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or OverflowException or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("model picture: " + ex.Message);
            return null;
        }
    }

    public byte[]? Clean(byte[] picture)
    {
        if (Open(picture) is not { } image) return null;
        // A model with many pictures gets smaller ones, so all of them fit.
        var side = _pixels > 24_000_000 ? 512 : _pixels > 12_000_000 ? 1024 : Security.ModelValidator.MaxPictureSide;
        var scale = Math.Min(1, (double)side / Math.Max(image.PixelWidth, image.PixelHeight));
        BitmapSource source = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
        if (source.PixelWidth > side || source.PixelHeight > side) source = new CroppedBitmap(source, new Int32Rect(0, 0, Math.Min(side, source.PixelWidth), Math.Min(side, source.PixelHeight)));
        source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        _pixels += (long)source.PixelWidth * source.PixelHeight;
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        var clear = false;
        for (var i = 3; i < pixels.Length && !clear; i += 4) clear = pixels[i] < 255;
        // Only the pixels are kept: what else the file had is gone.
        var bare = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, source.PixelWidth * 4);
        BitmapEncoder encoder = clear ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(bare));
        using var file = new MemoryStream();
        encoder.Save(file);
        return file.ToArray();
    }

    public Vector4? Average(byte[] picture)
    {
        if (Open(picture, 64) is not { } image) return null;
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        double b = 0, g = 0, r = 0;
        for (var i = 0; i < pixels.Length; i += 4) (b, g, r) = (b + pixels[i], g + pixels[i + 1], r + pixels[i + 2]);
        var n = pixels.Length / 4 * 255.0;
        return new Vector4((float)(r / n), (float)(g / n), (float)(b / n), 1);
    }
}
