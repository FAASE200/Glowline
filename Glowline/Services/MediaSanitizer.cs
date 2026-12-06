using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Security;

namespace Glowline.Services;

/// <summary>
/// "Content disarm and reconstruction" for pictures that arrive in a package:
/// the picture is decoded and written again from its pixels, so only the
/// pixels survive. Metadata, color-profile blobs, padding and anything tucked
/// into spare bytes of the original do not make it into the app's own files.
/// </summary>
public static class MediaSanitizer
{
    /// <summary>Re-encodes a PNG or JPEG; GIFs are rebuilt block by block; other kinds are returned unchanged (null).</summary>
    public static (byte[] Bytes, string Extension)? Clean(string stagedPath, GlowMediaKind kind)
    {
        switch (kind)
        {
            case GlowMediaKind.Png:
                return (Reencode(stagedPath, jpeg: false), ".png");
            case GlowMediaKind.Jpeg:
                return (Reencode(stagedPath, jpeg: true), ".jpg");
            case GlowMediaKind.Gif:
                using (var stream = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return (GifSanitizer.Rebuild(stream), ".gif");
            default:
                return null;
        }
    }

    public static byte[] CleanPng(byte[] png) => Reencode(new MemoryStream(png), jpeg: false);

    /// <summary>Any picture the system can read, written again as a clean PNG.</summary>
    public static byte[] ToPng(string path) => Reencode(path, jpeg: false);

    static byte[] Reencode(string path, bool jpeg)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Reencode(stream, jpeg);
    }

    static byte[] Reencode(Stream input, bool jpeg)
    {
        try
        {
            var decoder = BitmapDecoder.Create(input,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 ||
                frame.PixelWidth > GlowLimits.MaxPixelSide || frame.PixelHeight > GlowLimits.MaxPixelSide ||
                (long)frame.PixelWidth * frame.PixelHeight > GlowLimits.MaxPixels)
                throw new GlowSecurityException(GlowThreat.Budget, "A picture in the package is larger than allowed.");
            frame.Freeze();

            BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
            // A fresh frame from the pixels only: no metadata is copied over.
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FileFormatException
                                       or ArgumentException or System.Runtime.InteropServices.COMException
                                       or IOException)
        {
            throw new GlowSecurityException(GlowThreat.Content, "A picture in the package could not be read.", ex);
        }
    }
}
