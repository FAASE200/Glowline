using System.Numerics;
using Glowline.Models;

namespace Glowline.Core.Tests;

static class StageTests
{
    static bool Hex(string s) => s.Length == 7 && s[0] == '#' && s[1..].All(char.IsAsciiHexDigit);
    static string Font(string s) => s.Contains('/') ? "" : s;

    static List<LrcLine> Lines(params double[] times) => times.Select(t => new LrcLine { Time = t, Text = "a" }).ToList();

    // ---------------------------------------------------------------- song parts

    [Test]
    static void ASongSplitsIntoIntroVersesBreaksAndEnding()
    {
        var parts = SongSections.Build(Lines(10, 14, 18, 60, 64), 90);
        Assert.Equal("Intro:0-10 Verses:10-22 Breaks:22-60 Verses:60-68 Outro:68-90",
            string.Join(' ', parts.Select(p => $"{p.Kind}:{p.Start}-{p.End}")));
    }

    [Test]
    static void SongPartsHaveNoHolesAndStayInOrder()
    {
        var random = new Random(7);
        for (var round = 0; round < 300; round++)
        {
            double t = random.Next(0, 15);
            var lines = new List<LrcLine>();
            for (var i = random.Next(1, 40); i > 0; i--) { lines.Add(new LrcLine { Time = t }); t += random.NextDouble() * 25; }
            var parts = SongSections.Build(lines, random.Next(0, 400));
            Assert.Near(0, parts[0].Start);
            for (var i = 0; i < parts.Count; i++)
            {
                Assert.True(parts[i].Length >= 0);
                if (i > 0) Assert.Near(parts[i - 1].End, parts[i].Start);
            }
        }
    }

    [Test]
    static void SongsWithoutTimesHaveNoPartsAndHideNothing()
    {
        Assert.Equal(0, SongSections.Build(new List<LrcLine>(), 200).Count);
        Assert.Near(1, SongSections.Presence(SongMoments.Breaks, SongSections.Build(new List<LrcLine>(), 200), 30));
    }

    [Test]
    static void AnElementFadesInAndOutAtTheEdgesOfItsPart()
    {
        var parts = SongSections.Build(Lines(10, 14, 18, 60, 64), 90);
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 21.9));
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 22));
        Assert.Near(0.5, SongSections.Presence(SongMoments.Breaks, parts, 22.25));
        Assert.Near(1, SongSections.Presence(SongMoments.Breaks, parts, 40));
        Assert.Near(0.5, SongSections.Presence(SongMoments.Breaks, parts, 59.75));
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 61));
        // Two parts in a row: no blink between them.
        Assert.Near(1, SongSections.Presence(SongMoments.Verses | SongMoments.Breaks, parts, 22));
        Assert.Near(0, SongSections.Presence(SongMoments.None, parts, 40));
        Assert.Near(1, SongSections.Presence(SongMoments.Intro, parts, 0));
    }

    // ---------------------------------------------------------------- limits

    [Test]
    static void AStageWithImpossibleValuesComesBackUsable()
    {
        var bad = new StageObject
        {
            Id = "../x", Text = new string('a', 500) + "\u202e", Font = "a/b", Weight = "Huge", Shape = (StageShape)99, Finish = (StageFinish)(-1),
            Color = "red", Depth = double.NaN, Scale = 1e9, X = double.NegativeInfinity, SpinY = 1e9, Moments = (SongMoments)255, Reactions = null!,
        };
        var stage = new Stage3D
        {
            Fov = 400, Distance = 0, Pitch = double.NaN, Light = (StageLight)50, LightColor = "nope", Move = (StageCameraMove)9,
            Objects = Enumerable.Range(0, 60).Select(_ => new StageObject { Id = "same" }).Append(null!).Prepend(bad).ToList(),
        };
        stage.Normalize(Hex, Font);
        Assert.Equal(StageLimits.MaxObjects, stage.Objects.Count);
        Assert.Equal(stage.Objects.Count, stage.Objects.Select(o => o.Id).Distinct().Count());
        var o = stage.Objects[0];
        Assert.True(o.Id.All(char.IsAsciiLetterOrDigit));
        Assert.True(o.Text.Length <= StageLimits.MaxTextLength && !o.Text.Contains('\u202e'));
        Assert.Equal("", o.Font);
        Assert.Equal("Black", o.Weight);
        Assert.Equal(StageShape.Cube, o.Shape);
        Assert.Equal(StageFinish.Plastic, o.Finish);
        Assert.Equal("#FFFFFF", o.Color);
        Assert.Equal(SongMoments.All, o.Moments);
        Assert.Near(StageLimits.Depth.Default, o.Depth);
        Assert.Near(6, o.Scale);
        Assert.Near(0, o.X);
        Assert.Near(180, o.SpinY);
        Assert.Equal(0, o.Reactions.Count);
        Assert.Near(90, stage.Fov);
        Assert.Near(2, stage.Distance);
        Assert.Equal("", stage.LightColor);
        Assert.Equal(StageLight.Studio, stage.Light);
        Assert.False(stage.Objects.Any(x => (object?)x is null));
    }

    [Test]
    static void CopyingADesignCopiesItsStage()
    {
        var v = new DesignVisualizer();
        v.Stage.Objects.Add(new StageObject { Text = "one", Reactions = { new SceneReaction() } });
        var copy = new DesignVisualizer();
        copy.CopyFrom(v);
        v.Stage.Objects[0].Text = "two";
        v.Stage.Objects[0].Reactions.Clear();
        Assert.Equal("one", copy.Stage.Objects[0].Text);
        Assert.Equal(1, copy.Stage.Objects[0].Reactions.Count);
        Assert.Equal(0, new DesignVisualizer().Stage.Objects.Count);
    }

    // ---------------------------------------------------------------- geometry

    [Test]
    static void APointOfThePictureAndItsRayAgree()
    {
        var stage = new Stage3D { Yaw = 25, Pitch = 12, Move = StageCameraMove.Still };
        var view = StageMath.Camera(stage, 16.0 / 9, 3);
        foreach (var p in new[] { new Vector3(0, 0, 0), new Vector3(1.2f, -0.8f, 0.5f), new Vector3(-2, 1, -1) })
        {
            var at = view.Project(p)!.Value;
            var (origin, direction) = view.Ray(at.X, at.Y);
            var hit = StageMath.HitFacingPlane(origin, direction, view, p)!.Value;
            Assert.True(Vector3.Distance(hit, p) < 0.01f);
        }
        Assert.Near(0.5, view.Project(Vector3.Zero)!.Value.X, 1e-4);
        Assert.Null(view.Project(view.Eye * 2));
    }

    [Test]
    static void ATurnedObjectIsHitWhereItIsDrawn()
    {
        var stage = new Stage3D { Move = StageCameraMove.Still, Pitch = 0 };
        var view = StageMath.Camera(stage, 1.5, 0);
        var o = new StageObject { X = 1, Y = 0.5, RotationY = 40, Scale = 0.8 };
        var world = StageMath.World(o, LayerPose.Neutral, 0);
        var half = new Vector3(0.5f);
        var at = view.Project(new Vector3(1, 0.5f, 0))!.Value;
        var (origin, direction) = view.Ray(at.X, at.Y);
        Assert.True(StageMath.HitBox(origin, direction, world, -half, half) is > 4 and < 7);
        var (missOrigin, missDirection) = view.Ray(0.05, 0.95);
        Assert.True(StageMath.HitBox(missOrigin, missDirection, world, -half, half) is null);
    }

    [Test]
    static void EveryCameraMoveStaysFiniteAndOutsideTheStage()
    {
        foreach (var move in Enum.GetValues<StageCameraMove>())
        foreach (var distance in new[] { StageLimits.Distance.Min, StageLimits.Distance.Max })
            for (var t = 0.0; t < 4000; t += 91.7)
            {
                var stage = new Stage3D { Move = move, MoveAmount = 1, MoveSpeed = 3, Distance = distance, Pitch = 80, BeatPush = 1 };
                var view = StageMath.Camera(stage, 16.0 / 9, t, 1);
                Assert.True(float.IsFinite(view.Eye.Length()) && view.Eye.Length() is > 0.9f and < 22);
                Assert.True(float.IsFinite(view.ViewProjection.GetDeterminant()));
            }
    }

    [Test]
    static void AStillStageDoesNotMove()
    {
        var stage = new Stage3D { Move = StageCameraMove.Orbit, MoveAmount = 1 };
        var o = new StageObject { SpinY = 90, Sway = 1, Bob = 1 };
        Assert.Equal(StageMath.Camera(stage, 1.7, 0, still: true), StageMath.Camera(stage, 1.7, 50, still: true));
        Assert.Equal(StageMath.World(o, LayerPose.Neutral, 0, still: true), StageMath.World(o, LayerPose.Neutral, 50, still: true));
        Assert.False(StageMath.World(o, LayerPose.Neutral, 0) == StageMath.World(o, LayerPose.Neutral, 1));
    }

    // ---------------------------------------------------------------- quality

    static StageHardware Pc(double ms, long vramGb = 6, bool software = false, int hz = 60, int w = 1920, int h = 1080, int cores = 12, long ramGb = 16) =>
        new("test", software, vramGb << 30, cores, ramGb << 30, w, h, hz, ms);

    [Test]
    static void TheMeasuredTimeDecidesTheQuality()
    {
        Assert.Equal(StageQualityLevel.Ultra, StageQuality.Recommend(Pc(0.6, hz: 165)));
        Assert.Equal(StageQualityLevel.High, StageQuality.Recommend(Pc(2)));
        Assert.Equal(StageQualityLevel.Medium, StageQuality.Recommend(Pc(5)));
        Assert.Equal(StageQualityLevel.Low, StageQuality.Recommend(Pc(15)));
        Assert.Equal(StageQualityLevel.Still, StageQuality.Recommend(Pc(400)));
    }

    [Test]
    static void SlowerCardsNeverGetMore()
    {
        var last = StageQualityLevel.Ultra;
        for (var ms = 0.1; ms < 300; ms *= 1.2)
        {
            var level = StageQuality.Recommend(Pc(ms));
            Assert.True(level <= last);
            last = level;
        }
    }

    [Test]
    static void ComputersWithoutARealCardGetAStillPicture() =>
        Assert.Equal(StageQualityLevel.Still, StageQuality.Recommend(Pc(0.1, software: true)));

    [Test]
    static void ModestComputersHaveACeiling()
    {
        Assert.Equal(StageQualityLevel.High, StageQuality.Recommend(Pc(0.2, vramGb: 0)));
        Assert.Equal(StageQualityLevel.Low, StageQuality.Recommend(Pc(0.2, cores: 2)));
        Assert.Equal(StageQualityLevel.Low, StageQuality.Recommend(Pc(0.2, ramGb: 3)));
    }

    [Test]
    static void WithoutAMeasureTheHardwareIsUsed()
    {
        Assert.Equal(StageQualityLevel.Ultra, StageQuality.Recommend(Pc(0, vramGb: 8)));
        Assert.Equal(StageQualityLevel.High, StageQuality.Recommend(Pc(0, vramGb: 8, w: 3840, h: 2160)));
        Assert.Equal(StageQualityLevel.Low, StageQuality.Recommend(Pc(0, vramGb: 0, cores: 4)));
        Assert.Equal(StageQualityLevel.Medium, StageQuality.Recommend(Pc(double.NaN, vramGb: 0)));
    }

    [Test]
    static void BrokenCustomDetailsAreRepaired()
    {
        var s = new StageSettings { Resolution = double.NaN, Antialiasing = 300, Shadows = 999999, FramesPerSecond = 9000 };
        s.Normalize();
        Assert.Near(1, s.Resolution);
        Assert.Equal(8, s.Antialiasing);
        Assert.Equal(4096, s.Shadows);
        Assert.Equal(240, s.FramesPerSecond);
        foreach (var level in Enum.GetValues<StageQualityLevel>())
        {
            var preset = StageQuality.Preset(level);
            var copy = preset.Clone();
            copy.Normalize();
            Assert.True(preset.SameAs(copy));
        }
    }

    [Test]
    static void QualityDropsOnlyWhenMostPicturesAreLate()
    {
        var governor = new StageGovernor();
        var lowered = false;
        for (var i = 0; i < 600; i++) lowered |= governor.ShouldLower(i % 20 == 0 ? 40 : 2, 16.7, 1 / 60.0);
        Assert.False(lowered);
        governor.Reset();
        for (var i = 0; i < 300 && !lowered; i++) lowered = governor.ShouldLower(12, 16.7, 1 / 60.0);
        Assert.True(lowered);
        Assert.Equal(StageQualityLevel.Still, StageQuality.Lower(StageQualityLevel.Low));
    }
}
