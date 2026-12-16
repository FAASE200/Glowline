using System.Numerics;
using Glowline.Services;

namespace Glowline.Security;

/// <summary>
/// Checks a 3D model of a package by reading all of it the way the app will: every table and index, its size, and its
/// pictures with the same checks as any other picture. A model that needs other files is refused.
/// </summary>
public static class ModelValidator
{
    public const int MaxPictureSide = 2048;
    /// <summary>All the pictures of one model together.</summary>
    public const long MaxPicturePixels = 40L * 1000 * 1000;

    public static MediaInfo Validate(Stream s)
    {
        if (s.Length > ModelLimits.MaxStoredBytes) throw new GlowSecurityException(GlowThreat.Size, "A 3D model is larger than allowed.");
        var bytes = new byte[s.Length];
        s.Position = 0;
        s.ReadExactly(bytes);
        if (bytes.Length < 12 || BitConverter.ToUInt32(bytes, 8) != bytes.Length)
            throw new GlowSecurityException(GlowThreat.Content, "A 3D model has data after its end, or is cut off.");
        try
        {
            var model = ModelReader.Read(bytes, ".glb", new Pictures());
            return new MediaInfo(GlowMediaKind.Model, 0, 0, model.Triangles);
        }
        catch (ModelException ex)
        {
            throw new GlowSecurityException(ex.Problem == ModelProblem.TooBig ? GlowThreat.Size : GlowThreat.Content, "A 3D model was refused: " + ex.Message, ex);
        }
    }

    sealed class Pictures : IModelPictures
    {
        long _pixels;

        public byte[]? Clean(byte[] picture)
        {
            var kind = picture.Length > 2 && picture[0] == 0xFF && picture[1] == 0xD8 ? GlowMediaKind.Jpeg : GlowMediaKind.Png;
            var info = MediaValidator.Validate(kind, new MemoryStream(picture, writable: false));
            if (info.Width > MaxPictureSide || info.Height > MaxPictureSide || (_pixels += (long)info.Width * info.Height) > MaxPicturePixels)
                throw new GlowSecurityException(GlowThreat.Size, "The pictures of a 3D model are larger than allowed.");
            return picture;
        }

        public Vector4? Average(byte[] picture) => null;
    }
}
