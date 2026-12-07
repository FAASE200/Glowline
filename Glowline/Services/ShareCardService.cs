using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Glowline.Models;

namespace Glowline.Services;

/// <summary>
/// Creates the image to share a few lines of a song, in the Apple Music style: the
/// lines on a rounded card, with the cover, the title and the artist under them, over
/// the blurred cover (or its colors). A story (9:16) by default, also 4:5 and square.
/// </summary>
public static class ShareCardService
{
    /// <summary>The most characters of lyrics one image takes, like Apple Music.</summary>
    public const int MaxCharacters = 150;

    public static string OutputDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Glowline");

    /// <summary>Look of the card.</summary>
    public enum CardStyle { Cover, Gradient, Light }

    /// <summary>Shape of the card.</summary>
    public enum CardFormat { Portrait, Story, Square }

    public static (int Width, int Height) SizeOf(CardFormat format) => format switch
    {
        CardFormat.Story => (1080, 1920),
        CardFormat.Square => (1080, 1080),
        _ => (1080, 1350),
    };

    /// <summary>The text of a line as it is shared: the main vocals, or the backing ones when that is all there is.</summary>
    public static string TextOf(LrcLine line) => (string.IsNullOrWhiteSpace(line.Text) ? line.Background : line.Text).Trim();

    /// <summary>Saves the image as a PNG in Pictures\Glowline and returns its path.</summary>
    public static string Save(BitmapSource bitmap, TrackInfo track)
    {
        Directory.CreateDirectory(OutputDirectory);
        var path = UniquePath(OutputDirectory, SafeFileName($"{track.Artist} - {track.Title}"));
        using (var stream = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }
        Log.Write("share: " + path);
        return path;
    }

    /// <summary>Copies the image to the clipboard; false when another app holds the clipboard.</summary>
    public static bool Copy(BitmapSource bitmap)
    {
        try
        {
            Clipboard.SetImage(bitmap);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("share clipboard: " + ex.Message);
            return false;
        }
    }

    public static BitmapSource Render(IReadOnlyList<LrcLine> lines, TrackInfo track, BitmapSource? cover, Color accent,
        CardStyle style = CardStyle.Cover, CardFormat format = CardFormat.Story, double scale = 1)
    {
        var (width, height) = SizeOf(format);
        var light = style == CardStyle.Light;
        var ink = light ? Color.FromRgb(0x1D, 0x1D, 0x1F) : Colors.White;
        var inkSoft = light ? Color.FromArgb(0xB0, 0x1D, 0x1D, 0x1F) : Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF);
        var inkFaint = light ? Color.FromArgb(0x80, 0x1D, 0x1D, 0x1F) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF);

        var root = new Grid { Width = width, Height = height, ClipToBounds = true };
        if (style == CardStyle.Cover && cover is not null)
        {
            root.Children.Add(new Image
            {
                Source = cover,
                Stretch = Stretch.UniformToFill,
                Margin = new Thickness(-200),
                Effect = new BlurEffect { Radius = 120, RenderingBias = RenderingBias.Quality },
            });
            root.Children.Add(new Border
            {
                Background = new LinearGradientBrush(
                    Color.FromArgb(0x55, 0, 0, 0), Color.FromArgb(0x99, 0, 0, 0), 90),
            });
        }
        else if (light)
        {
            root.Background = new LinearGradientBrush(Lighten(accent, 0.9), Lighten(accent, 0.72), 60);
        }
        else
        {
            root.Background = new LinearGradientBrush(Darken(accent, 0.2), Darken(accent, 0.78), 60);
        }

        // The card: the lines on top, a hairline, then the song.
        var sideMargin = format == CardFormat.Square ? 110 : 96;
        var card = new Border
        {
            Margin = new Thickness(sideMargin, 0, sideMargin, 0),
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(44),
            Background = new SolidColorBrush(light ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x5C, 0, 0, 0)),
        };
        var stack = new StackPanel();
        card.Child = stack;
        root.Children.Add(card);

        var shown = lines.Where(l => TextOf(l).Length > 0).ToList();
        var chars = shown.Sum(l => TextOf(l).Length);
        var extras = shown.Any(l => l.Romanized.Length > 0 || l.Translation.Length > 0);
        double fontSize = chars switch
        {
            <= 40 => 76,
            <= 80 => 66,
            <= 120 => 58,
            _ => 52,
        };
        if (format == CardFormat.Square) fontSize *= 0.86;
        if (extras) fontSize *= 0.86;

        var quote = new StackPanel { Margin = new Thickness(64, 60, 64, 56) };
        for (var i = 0; i < shown.Count; i++)
        {
            var line = shown[i];
            quote.Children.Add(Text(TextOf(line), fontSize, FontWeights.Bold, ink, i == 0 ? 0 : fontSize * 0.28,
                lineHeight: fontSize * 1.16));
            if (line.Romanized.Length > 0)
                quote.Children.Add(Text(line.Romanized, fontSize * 0.46, FontWeights.Normal, inkFaint, 6, italic: true));
            if (line.Translation.Length > 0)
                quote.Children.Add(Text(line.Translation, fontSize * 0.5, FontWeights.Normal, inkSoft, 6));
        }
        stack.Children.Add(quote);
        stack.Children.Add(new Border
        {
            Height = 2,
            Background = new SolidColorBrush(light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
        });

        var song = new DockPanel { Margin = new Thickness(64, 44, 64, 48), LastChildFill = true };
        if (cover is not null)
        {
            var art = new Border
            {
                Width = 150,
                Height = 150,
                CornerRadius = new CornerRadius(14),
                Background = new ImageBrush(cover) { Stretch = Stretch.UniformToFill },
                Margin = new Thickness(0, 0, 36, 0),
            };
            DockPanel.SetDock(art, Dock.Left);
            song.Children.Add(art);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(OneLine(track.Title, 44, FontWeights.Bold, ink));
        titles.Children.Add(OneLine(track.Artist, 40, FontWeights.Normal, inkSoft));
        titles.Children.Add(Signature(inkFaint));
        song.Children.Add(titles);
        stack.Children.Add(song);

        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        // A smaller scale draws the same layout with fewer pixels (the live preview); 1 is the shared image.
        scale = Math.Clamp(scale, 0.1, 1);
        var target = new RenderTargetBitmap((int)Math.Round(width * scale), (int)Math.Round(height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(root);
        target.Freeze();
        return target;
    }

    /// <summary>The Glowline mark: the five bars of the icon and the name, quiet, under the artist.</summary>
    static StackPanel Signature(Color color)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var height in new[] { 10.0, 18, 26, 18, 10 })
        {
            row.Children.Add(new Border
            {
                Width = 5,
                Height = height,
                CornerRadius = new CornerRadius(2.5),
                Background = new SolidColorBrush(height == 26 ? Color.FromRgb(0xFF, 0x3B, 0x30) : color),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        row.Children.Add(Text("Glowline", 30, FontWeights.SemiBold, color, left: 8));
        return row;
    }

    static TextBlock OneLine(string text, double size, FontWeight weight, Color color)
    {
        var block = Text(text, size, weight, color);
        block.TextWrapping = TextWrapping.NoWrap;
        return block;
    }

    /// <summary>Decodes the cover once, so a preview that redraws often doesn't decode it again each time.</summary>
    public static BitmapSource? DecodeCover(byte[]? bytes) => Decode(bytes);

    static TextBlock Text(string text, double size, FontWeight weight, Color color,
        double top = 0, double lineHeight = double.NaN, bool italic = false, double left = 0) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
        Foreground = new SolidColorBrush(color),
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(left, top, 0, 0),
        LineHeight = lineHeight,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static BitmapSource? Decode(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 }) return null;
        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1200;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            Log.Write("share art: " + ex.Message);
            return null;
        }
    }

    static Color Darken(Color color, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount)), (byte)(color.G * (1 - amount)), (byte)(color.B * (1 - amount)));

    static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)(color.R + (255 - color.R) * amount),
        (byte)(color.G + (255 - color.G) * amount),
        (byte)(color.B + (255 - color.B) * amount));

    internal static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.', '-');
        if (clean.Length > 80) clean = clean[..80].TrimEnd(' ', '.');
        return clean.Length == 0 ? "Glowline" : clean;
    }

    static string UniquePath(string directory, string baseName)
    {
        var path = Path.Combine(directory, baseName + ".png");
        for (var i = 2; File.Exists(path) && i < 1000; i++)
            path = Path.Combine(directory, $"{baseName} ({i}).png");
        return path;
    }
}
