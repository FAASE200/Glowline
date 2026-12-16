namespace Glowline.Models;

// Saved as numbers: new values go at the end.
public enum StageKind { Text, Shape, Lyrics, Picture, Model }
public enum StageShape { Cube, Sphere, Torus, Cylinder, Cone, Capsule, Gem, Star, Heart, Card, Disc, Knot }
/// <summary>The body of a picture on the stage: a solid panel, its own outline made solid, or only the picture with its see-through parts.</summary>
public enum StagePictureStyle { Panel, Cutout, Clear }
public enum StageFinish { Matte, Plastic, Metal, Chrome, Neon, Glass }
public enum StageLight { Studio, Sunset, Neon, Ice, Soft }
/// <summary>How one lyric line gives way to the next.</summary>
public enum StageLineMotion { Slide, Tunnel, Drum, Cut }
public enum StageCameraMove { Still, Sway, Orbit, Push, Drift }

/// <summary>
/// Limits of the 3D stage. The same table normalizes a design on this computer and checks an imported
/// .glow strictly, so a shared design can never ask for more than the renderer affords.
/// </summary>
public static class StageLimits
{
    public const int MaxObjects = 24;
    public const int MaxTextLength = 60;
    /// <summary>Different model files in one design.</summary>
    public const int MaxModels = 6;

    public static readonly StudioRange Position = new(-8, 8, 0);
    public static readonly StudioRange Scale = new(0.05, 6, 1);
    public static readonly StudioRange Angle = new(-360, 360, 0);
    public static readonly StudioRange Depth = new(0.02, 1.5, 0.22);
    public static readonly StudioRange Bevel = new(0, 1, 0.35);
    public static readonly StudioRange Glow = new(0, 6, 0);
    public static readonly StudioRange Unit = new(0, 1, 0.5);
    public static readonly StudioRange Opacity = new(0, 1, 1);
    public static readonly StudioRange Roughness = new(0, 1, 0.35);
    public static readonly StudioRange Spin = new(-180, 180, 0);
    public static readonly StudioRange Sway = new(0, 1, 0);

    public static readonly StudioRange Stretch = new(0.05, 8, 1);
    public static readonly StudioRange Corner = new(0, 0.5, 0.06);

    // 3D lyrics.
    public const int MaxLines = 5;
    public const int DefaultLines = 3;
    public static readonly StudioRange LineWidth = new(2, 12, 6.5);
    public static readonly StudioRange LineGap = new(0, 2, 0.35);
    public static readonly StudioRange SungGlow = new(0, 4, 0.6);
    public static readonly StudioRange SungLift = new(0, 1, 0.4);
    public static readonly StudioRange OtherLines = new(0, 1, 0.45);

    public static readonly StudioRange Fov = new(15, 90, 40);
    public static readonly StudioRange Distance = new(2, 20, 6.2);
    public static readonly StudioRange Yaw = new(-180, 180, 0);
    public static readonly StudioRange Pitch = new(-80, 80, 4);
    public static readonly StudioRange MoveSpeed = new(0.1, 3, 1);
    public static readonly StudioRange MoveAmount = new(0, 1, 0.5);
    public static readonly StudioRange LightPower = new(0, 3, 1);
    public static readonly StudioRange LightAngle = new(-180, 180, 35);
    public static readonly StudioRange Bloom = new(0, 2, 1);
    public static readonly StudioRange Order = new(-1000, 1000, -1);
}

/// <summary>One thing on the 3D stage: solid letters, a solid shape, a picture, an imported model or the lyrics.</summary>
public sealed class StageObject
{
    public string Id { get; set; } = SceneLayer.NewId();
    public string Name { get; set; } = "";
    public StageKind Kind { get; set; } = StageKind.Text;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public SongMoments Moments { get; set; } = SongMoments.All;

    // Letters. {title}, {artist} and {album} are replaced.
    public string Text { get; set; } = "Glowline";
    public string Font { get; set; } = "";
    public string Weight { get; set; } = "Black";
    public VisualizerTextCase Case { get; set; } = VisualizerTextCase.Normal;

    public StageShape Shape { get; set; } = StageShape.Cube;
    /// <summary>A shape or a picture that shows the song's cover.</summary>
    public bool Cover { get; set; }

    /// <summary>The user's own file, by its name in the media folder: the picture of a picture or a shape, or the model.</summary>
    public string Asset { get; set; } = "";
    public StagePictureStyle PictureStyle { get; set; } = StagePictureStyle.Panel;
    /// <summary>How round the corners of a picture are, as a share of its short side.</summary>
    public double Corner { get; set; } = StageLimits.Corner.Default;
    /// <summary>A model keeps the colors and materials of its file; otherwise it takes the finish and color chosen here.</summary>
    public bool OwnLook { get; set; } = true;

    // Lyrics (one object per stage): the synced lines of the song, lit word by word.
    public int Lines { get; set; } = StageLimits.DefaultLines;
    /// <summary>Longer lines continue below.</summary>
    public double LineWidth { get; set; } = StageLimits.LineWidth.Default;
    public double LineGap { get; set; } = StageLimits.LineGap.Default;
    public VisualizerTextAlign LineAlign { get; set; } = VisualizerTextAlign.Center;
    public StageLineMotion LineMotion { get; set; } = StageLineMotion.Slide;
    /// <summary>How visible the lines around the current one are.</summary>
    public double OtherLines { get; set; } = StageLimits.OtherLines.Default;
    public string SungColor { get; set; } = "#FFFFFF";
    public double SungGlow { get; set; } = StageLimits.SungGlow.Default;
    /// <summary>How much a word jumps forward as it is sung.</summary>
    public double SungLift { get; set; } = StageLimits.SungLift.Default;
    /// <summary>The flat lyrics step aside while these are shown.</summary>
    public bool HideFlat { get; set; } = true;

    /// <summary>How thick letters and flat shapes are.</summary>
    public double Depth { get; set; } = StageLimits.Depth.Default;
    /// <summary>How rounded the edges are (a share of what fits).</summary>
    public double Bevel { get; set; } = StageLimits.Bevel.Default;

    // Look.
    public StageFinish Finish { get; set; } = StageFinish.Plastic;
    public string Color { get; set; } = "#FFFFFF";
    public double Roughness { get; set; } = StageLimits.Roughness.Default;
    public double Glow { get; set; }
    public double Opacity { get; set; } = 1;

    // Place. The stage is about 4.5 units tall at the default camera.
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Scale { get; set; } = 1;
    /// <summary>Wider, taller or deeper than it is.</summary>
    public double StretchX { get; set; } = 1;
    public double StretchY { get; set; } = 1;
    public double StretchZ { get; set; } = 1;
    public double RotationX { get; set; }
    public double RotationY { get; set; }
    public double RotationZ { get; set; }

    // Motion of its own. Spin is in degrees per second; sway and bob are soft swings.
    public double SpinX { get; set; }
    public double SpinY { get; set; }
    public double SpinZ { get; set; }
    public double Sway { get; set; }
    public double Bob { get; set; }

    public List<SceneReaction> Reactions { get; set; } = new();

    /// <summary>How it comes in when it is only shown in some parts of a song.</summary>
    public StageEnter Enter { get; set; } = StageEnter.Fade;

    /// <summary>The animation that repeats, if it has one.</summary>
    public LoopAnimation? Loop { get; set; }

    /// <summary>It shows a picture: one of the user's or the cover, which is also what a picture without a file shows.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Wears => Kind == StageKind.Picture || Kind == StageKind.Shape && (Cover || Asset.Length > 0);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Moves => SpinX != 0 || SpinY != 0 || SpinZ != 0 || Sway > 0 || Bob > 0 || Loop is not null || Reactions.Count > 0;

    public StageObject Clone()
    {
        var copy = (StageObject)MemberwiseClone();
        copy.Reactions = Reactions.Select(r => r.Clone()).ToList();
        copy.Loop = Loop?.Clone();
        return copy;
    }

    /// <summary>Puts every value inside what the renderer supports; false when the object is unusable and should be dropped.</summary>
    /// <param name="isPicture">Says whether a name is one of a stored picture; without it pictures are dropped.</param>
    /// <param name="isModel">The same for models.</param>
    public bool Normalize(Func<string, bool> isHexColor, Func<string, string> cleanFont, Func<string, bool>? isPicture = null, Func<string, bool>? isModel = null)
    {
        if (!Enum.IsDefined(Kind)) return false;
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 24 || !Id.All(char.IsAsciiLetterOrDigit)) Id = SceneLayer.NewId();
        Name = Security.TextSafety.Clean(Name, SceneLimits.MaxNameLength);
        Moments &= SongMoments.All;
        Text = Security.TextSafety.Clean(Text, StageLimits.MaxTextLength);
        Font = cleanFont(Font);
        Weight = Weight is "Light" or "Normal" or "Medium" or "SemiBold" or "Bold" or "Black" ? Weight : "Black";
        if (!Enum.IsDefined(Case)) Case = VisualizerTextCase.Normal;
        if (!Enum.IsDefined(Shape)) Shape = StageShape.Cube;
        if (!Enum.IsDefined(Finish)) Finish = StageFinish.Plastic;
        Asset ??= "";
        var known = Kind switch { StageKind.Model => isModel, StageKind.Shape or StageKind.Picture => isPicture, _ => null };
        if (known?.Invoke(Asset) != true) Asset = "";
        if (!Enum.IsDefined(PictureStyle)) PictureStyle = StagePictureStyle.Panel;
        Corner = StageLimits.Corner.Clamp(Corner);
        StretchX = StageLimits.Stretch.Clamp(StretchX);
        StretchY = StageLimits.Stretch.Clamp(StretchY);
        StretchZ = StageLimits.Stretch.Clamp(StretchZ);
        if (!Enum.IsDefined(Enter)) Enter = StageEnter.Fade;
        Color = isHexColor(Color) ? Color : "#FFFFFF";
        Lines = Math.Clamp(Lines, 1, StageLimits.MaxLines);
        LineWidth = StageLimits.LineWidth.Clamp(LineWidth);
        LineGap = StageLimits.LineGap.Clamp(LineGap);
        if (LineAlign is not (VisualizerTextAlign.Left or VisualizerTextAlign.Center or VisualizerTextAlign.Right)) LineAlign = VisualizerTextAlign.Center;
        if (!Enum.IsDefined(LineMotion)) LineMotion = StageLineMotion.Slide;
        OtherLines = StageLimits.OtherLines.Clamp(OtherLines);
        SungColor = isHexColor(SungColor) ? SungColor : "#FFFFFF";
        SungGlow = StageLimits.SungGlow.Clamp(SungGlow);
        SungLift = StageLimits.SungLift.Clamp(SungLift);
        Depth = StageLimits.Depth.Clamp(Depth);
        Bevel = StageLimits.Bevel.Clamp(Bevel);
        Roughness = StageLimits.Roughness.Clamp(Roughness);
        Glow = StageLimits.Glow.Clamp(Glow);
        Opacity = StageLimits.Opacity.Clamp(Opacity);
        X = StageLimits.Position.Clamp(X);
        Y = StageLimits.Position.Clamp(Y);
        Z = StageLimits.Position.Clamp(Z);
        Scale = StageLimits.Scale.Clamp(Scale);
        RotationX = StageLimits.Angle.Clamp(RotationX);
        RotationY = StageLimits.Angle.Clamp(RotationY);
        RotationZ = StageLimits.Angle.Clamp(RotationZ);
        SpinX = StageLimits.Spin.Clamp(SpinX);
        SpinY = StageLimits.Spin.Clamp(SpinY);
        SpinZ = StageLimits.Spin.Clamp(SpinZ);
        Sway = StageLimits.Sway.Clamp(Sway);
        Bob = StageLimits.Sway.Clamp(Bob);
        Reactions = (Reactions ?? new List<SceneReaction>()).Where(r => r is not null)
            .Take(SceneLimits.MaxReactionsPerLayer).ToList();
        foreach (var r in Reactions) r.Normalize();
        // The lyrics move with the song; everything else may have a loop.
        if (Kind == StageKind.Lyrics || Loop?.Normalize() != true) Loop = null;
        return true;
    }
}

/// <summary>The 3D stage of a design: its objects, one camera and the light. With no objects it costs nothing.</summary>
public sealed class Stage3D
{
    public List<StageObject> Objects { get; set; } = new();
    public bool Visible { get; set; } = true;

    /// <summary>Where the whole stage sits among lyrics, credits and flat layers: higher is in front.</summary>
    public double Order { get; set; } = StageLimits.Order.Default;

    // Camera, around the middle of the stage.
    public double Fov { get; set; } = StageLimits.Fov.Default;
    public double Distance { get; set; } = StageLimits.Distance.Default;
    public double Yaw { get; set; }
    public double Pitch { get; set; } = StageLimits.Pitch.Default;
    /// <summary>The point the camera looks at and goes around.</summary>
    public double TargetX { get; set; }
    public double TargetY { get; set; }
    public double TargetZ { get; set; }
    /// <summary>Nothing moves until it is asked to.</summary>
    public StageCameraMove Move { get; set; } = StageCameraMove.Still;
    public double MoveSpeed { get; set; } = 1;
    public double MoveAmount { get; set; } = 0.5;
    /// <summary>The loop of the camera: turns go around the stage and size brings it closer.</summary>
    public LoopAnimation? CameraLoop { get; set; }
    /// <summary>The beat pushes the camera in a little (0 off).</summary>
    public double BeatPush { get; set; }

    // Light.
    public StageLight Light { get; set; } = StageLight.Studio;
    /// <summary>"" keeps the color of the chosen light.</summary>
    public string LightColor { get; set; } = "";
    public double LightPower { get; set; } = 1;
    public double LightAngle { get; set; } = StageLimits.LightAngle.Default;
    public double Bloom { get; set; } = 1;

    public bool HasObjects => Objects.Count > 0;

    /// <summary>Something on the stage moves by itself, with the sound or with a loop (the lyrics follow the song and do not count).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Moves => Move != StageCameraMove.Still || BeatPush > 0 || CameraLoop is not null || Objects.Any(o => o.Moves);

    /// <summary>Leaves everything still where it stands: no loops, no turns, no reactions and a quiet camera.</summary>
    public void StopMotion()
    {
        (Move, BeatPush, CameraLoop) = (StageCameraMove.Still, 0, null);
        foreach (var o in Objects)
        {
            (o.SpinX, o.SpinY, o.SpinZ, o.Sway, o.Bob, o.Loop) = (0, 0, 0, 0, 0, null);
            o.Reactions.Clear();
        }
    }

    /// <summary>Puts the camera at a place, still looking at the same point.</summary>
    public void SetEye(System.Numerics.Vector3 eye)
    {
        var from = eye - new System.Numerics.Vector3((float)TargetX, (float)TargetY, (float)TargetZ);
        var far = from.Length();
        if (far < 0.01f) return;
        Distance = Math.Round(StageLimits.Distance.Clamp(far), 3);
        Pitch = Math.Round(StageLimits.Pitch.Clamp(Math.Asin(Math.Clamp(from.Y / far, -1, 1)) * 180 / Math.PI), 2);
        Yaw = Math.Round(StageLimits.Yaw.Clamp(Math.Atan2(from.X, from.Z) * 180 / Math.PI), 2);
    }

    /// <summary>The lyrics of the stage, if it has them (never more than one).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public StageObject? Lyrics => Objects.FirstOrDefault(o => o.Kind == StageKind.Lyrics);

    public Stage3D Clone()
    {
        var copy = (Stage3D)MemberwiseClone();
        copy.Objects = Objects.Select(o => o.Clone()).ToList();
        copy.CameraLoop = CameraLoop?.Clone();
        return copy;
    }

    public void Normalize(Func<string, bool> isHexColor, Func<string, string> cleanFont, Func<string, bool>? isPicture = null, Func<string, bool>? isModel = null)
    {
        var kept = new List<StageObject>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in (Objects ?? new List<StageObject>()).Where(o => o is not null).Take(StageLimits.MaxObjects))
        {
            if (!o.Normalize(isHexColor, cleanFont, isPicture, isModel)) continue;
            if (o.Kind == StageKind.Lyrics && kept.Any(k => k.Kind == StageKind.Lyrics)) continue;
            if (!ids.Add(o.Id)) { o.Id = SceneLayer.NewId(); ids.Add(o.Id); }
            kept.Add(o);
        }
        Objects = kept;
        Order = StageLimits.Order.Clamp(Order);
        Fov = StageLimits.Fov.Clamp(Fov);
        Distance = StageLimits.Distance.Clamp(Distance);
        Yaw = StageLimits.Yaw.Clamp(Yaw);
        Pitch = StageLimits.Pitch.Clamp(Pitch);
        TargetX = StageLimits.Position.Clamp(TargetX);
        TargetY = StageLimits.Position.Clamp(TargetY);
        TargetZ = StageLimits.Position.Clamp(TargetZ);
        if (!Enum.IsDefined(Move)) Move = StageCameraMove.Still;
        MoveSpeed = StageLimits.MoveSpeed.Clamp(MoveSpeed);
        MoveAmount = StageLimits.MoveAmount.Clamp(MoveAmount);
        BeatPush = StageLimits.Sway.Clamp(BeatPush);
        if (CameraLoop?.Normalize() != true) CameraLoop = null;
        if (!Enum.IsDefined(Light)) Light = StageLight.Studio;
        LightColor = isHexColor(LightColor) ? LightColor : "";
        LightPower = StageLimits.LightPower.Clamp(LightPower);
        LightAngle = StageLimits.LightAngle.Clamp(LightAngle);
        Bloom = StageLimits.Bloom.Clamp(Bloom);
    }
}
