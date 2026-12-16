using System.Numerics;
using Glowline.Models;
using Glowline.Services;

namespace Glowline.Core.Tests;

static class StageTests
{
    static bool Hex(string s) => s.Length == 7 && s[0] == '#' && s[1..].All(char.IsAsciiHexDigit);
    static string Font(string s) => s.Contains('/') ? "" : s;

    static List<LrcLine> Lines(params double[] times) => times.Select(t => new LrcLine { Time = t, Text = "a" }).ToList();

    [Test]
    static void TheSampleSongWaitsPlaysAndStartsAgain()
    {
        var song = new SampleSong();
        var now = DateTimeOffset.Now;
        Assert.True(!song.Playing && song.Position(now.AddMinutes(5)) == SampleSong.Rest);
        Assert.True(song.Lines.Count(l => l.Time < SampleSong.Rest) >= 2 && song.Lines.Count(l => l.Time > SampleSong.Rest) >= 2);
        Assert.True(song.Lines.Zip(song.Lines.Skip(1)).All(p => p.First.Words![^1].Time < p.Second.Time));
        Assert.True(song.Lines.All(l => string.Join(" ", l.Words!.Select(w => w.Text)) == l.Text));
        song.Play(true, 50);
        Assert.True(song.Position(DateTimeOffset.Now.AddSeconds(5)) is > 2.5 and < 3.5);
        song.Play(false);
        Assert.True(song.Position(now.AddMinutes(5)) is >= 50 and < 51);
    }

    // ---------------------------------------------------------------- the editor

    [Test]
    static void ANewStageIsStillUntilItIsAskedToMove()
    {
        var stage = new Stage3D { Objects = { new StageObject(), new StageObject { Kind = StageKind.Shape } } };
        Assert.True(!stage.Moves);
        var (a, b) = (StageAnimation.Camera(stage, 1.7, 0), StageAnimation.Camera(stage, 1.7, 40, 1));
        Assert.Equal(a.ViewProjection, b.ViewProjection);
        Assert.Equal(StageMath.World(stage.Objects[0], LayerPose.Neutral, 0), StageMath.World(stage.Objects[0], LayerPose.Neutral, 25));

        (stage.Move, stage.BeatPush, stage.CameraLoop) = (StageCameraMove.Orbit, 1, LoopAnimation.Create(LoopPreset.Orbit, flat: false));
        (stage.Objects[0].SpinY, stage.Objects[0].Loop) = (40, LoopAnimation.Create(LoopPreset.Spin, flat: false));
        stage.Objects[1].Reactions.Add(new SceneReaction());
        Assert.True(stage.Moves);
        stage.StopMotion();
        Assert.True(!stage.Moves);
    }

    [Test]
    static void TheCameraLooksAtItsOwnPointAndCanBePutAnywhere()
    {
        var stage = new Stage3D { TargetX = 2, TargetY = -1, TargetZ = 1.5 };
        var view = StageAnimation.Camera(stage, 1.6, 0);
        var middle = view.Project(new Vector3(2, -1, 1.5f))!.Value;
        Assert.Near(0.5, middle.X, 1e-4);
        Assert.Near(0.5, middle.Y, 1e-4);
        var random = new Random(3);
        for (var i = 0; i < 200; i++)
        {
            var eye = new Vector3(2, -1, 1.5f) + Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() * 0.6f - 0.3f, (float)random.NextDouble() - 0.5f)) * (2.5f + 10 * (float)random.NextDouble());
            stage.SetEye(eye);
            Assert.True(Vector3.Distance(eye, StageAnimation.Camera(stage, 1.6, 0).Eye) < 0.02f);
        }
    }

    [Test]
    static void TheEditorCameraGoesAroundFramesAndReturnsItsRays()
    {
        foreach (var flat in new[] { false, true })
        {
            var orbit = new StageOrbit { Target = new Vector3(1, 2, -1), Flat = flat };
            foreach (var (yaw, pitch) in new[] { (0f, 0f), (90f, 0f), (12f, 89.9f), (-140f, -50f) })
            {
                (orbit.Yaw, orbit.Pitch) = (yaw, pitch);
                var view = orbit.View(1.5);
                var p = view.Project(orbit.Target)!.Value;
                Assert.Near(0.5, p.X, 1e-3);
                Assert.Near(0.5, p.Y, 1e-3);
                // A ray through where a point is seen goes through the point.
                var point = new Vector3(0.4f, 1.1f, 0.3f);
                var seen = view.Project(point)!.Value;
                var (from, along) = view.Ray(seen.X, seen.Y);
                Assert.True(Vector3.Cross(point - from, along).Length() < 0.02f);
            }
            (orbit.Yaw, orbit.Pitch) = (30, 20);
            orbit.Frame(new Vector3(-3, 0, 2), 1.5f, 1.5);
            var framed = orbit.View(1.5);
            foreach (var side in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitZ })
            {
                var p = framed.Project(new Vector3(-3, 0, 2) + side * 1.5f)!.Value;
                Assert.True(p.X is > 0 and < 1 && p.Y is > 0 and < 1);
            }
        }
        // Panning keeps what is under the pointer there.
        var o = new StageOrbit();
        var before = o.View(1).Project(o.Target)!.Value;
        var was = o.Target;
        o.Pan(-0.25, 0.1);
        var after = o.View(1).Project(was)!.Value;
        Assert.Near(0.25, after.X - before.X, 1e-3);
        Assert.Near(0.1, after.Y - before.Y, 1e-3);
    }

    [Test]
    static void HandlesFollowThePointerAlongAxesAndPlanes()
    {
        var view = new StageOrbit().View(1.5);
        var center = new Vector3(0.5f, -0.4f, 1);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var p = view.Project(center + axis * 1.75f)!.Value;
            var (from, along) = view.Ray(p.X, p.Y);
            Assert.Near(1.75, StageHandles.AlongAxis(from, along, center, axis)!.Value, 0.01);
            var flat = center + (axis == Vector3.UnitX ? new Vector3(0, 1, -0.5f) : axis == Vector3.UnitY ? new Vector3(1, 0, -0.5f) : new Vector3(1, -0.5f, 0));
            var q = view.Project(flat)!.Value;
            (from, along) = view.Ray(q.X, q.Y);
            Assert.True(Vector3.Distance(flat, StageHandles.OnPlane(from, along, center, axis)!.Value) < 0.01f);
        }
        Assert.True(StageHandles.AlongAxis(Vector3.Zero, Vector3.UnitX, new Vector3(0, 1, 0), Vector3.UnitX) is null);
        Assert.True(StageHandles.OnPlane(Vector3.Zero, Vector3.UnitX, new Vector3(5, 1, 0), Vector3.UnitY) is null);
    }

    [Test]
    static void TurnsAddUpAndTheirNumbersNeverJump()
    {
        static double Apart(in Matrix4x4 a, in Matrix4x4 b) => Vector3.Distance(Vector3.TransformNormal(new(1, 2, 3), a), Vector3.TransformNormal(new(1, 2, 3), b))
            + Vector3.Distance(Vector3.TransformNormal(new(-2, 1, 0.5f), a), Vector3.TransformNormal(new(-2, 1, 0.5f), b));
        var random = new Random(11);
        for (var i = 0; i < 500; i++)
        {
            var angles = new Vector3(random.Next(-180, 181), i % 5 == 0 ? random.Next(2) * 180 - 90 : random.Next(-180, 181), random.Next(-180, 181));
            var m = StageHandles.Rotation(angles.X, angles.Y, angles.Z);
            var back = StageHandles.Angles(m, angles);
            Assert.True(Apart(m, StageHandles.Rotation(back.X, back.Y, back.Z)) < 0.01);
            // A small turn changes the numbers a little, away from where an angle has no meaning.
            if (Math.Abs(Math.Cos(angles.Y * Math.PI / 180)) < 0.3) continue;
            Assert.True(Vector3.Distance(back, angles) < 0.1f);
            Assert.True(Vector3.Distance(StageHandles.Turned(angles, Vector3.UnitY, 1), angles) < 6);
        }
        Assert.Near(50, StageHandles.Turned(new Vector3(0, 20, 0), Vector3.UnitY, 30).Y, 0.01);
        Assert.Near(0.75, StageHandles.Snap(0.8, 0.25));
    }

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

    // ---------------------------------------------------------------- 3D lyrics

    static LrcLine Sung(params (double Time, string Text)[] words) =>
        new() { Time = words[0].Time, Text = string.Concat(words.Select(w => w.Text)), Words = words.Select(w => new LrcWord { Time = w.Time, Text = w.Text }).ToList() };

    static string Show(LrcLine line) =>
        string.Concat(StageLyrics.Pieces(line, out _).Select(p => p.Text + (p.Gap ? "_" : "") + (p.Break ? "|" : "+")));

    [Test]
    static void ALyricLineSplitsIntoWhatLightsUpOnItsOwn()
    {
        Assert.Equal("Say_|you_|can't_|", Show(new LrcLine { Text = " Say  you can't " }));
        Assert.Equal("es+pres+so_|now_|", Show(Sung((1, "es"), (1.2, "pres"), (1.4, "so "), (2, "now"))));
        Assert.Equal("君|が|好|き。|だっ|て_|love_|", Show(new LrcLine { Text = "君が好き。だって love" }));
        Assert.Equal("사랑해_|정말_|", Show(new LrcLine { Text = "사랑해 정말" }));
        Assert.Equal(0, StageLyrics.Pieces(new LrcLine { Text = "  " }, out _).Count);
    }

    [Test]
    static void RightToLeftWordsStayWhole()
    {
        var pieces = StageLyrics.Pieces(Sung((1, "حب"), (1.3, "يبي "), (2, "تعال")), out var rightToLeft);
        Assert.True(rightToLeft);
        Assert.Equal(2, pieces.Count);
        Assert.Equal("حبيبي", pieces[0].Text);
        Assert.Near(1, pieces[0].From);
        StageLyrics.Pieces(new LrcLine { Text = "love" }, out rightToLeft);
        Assert.True(!rightToLeft);
    }

    [Test]
    static void EndlessLyricLinesAreCut()
    {
        Assert.True(StageLyrics.Pieces(new LrcLine { Text = string.Join(' ', Enumerable.Repeat("la", 5000)) }, out _).Count <= 80);
        Assert.True(StageLyrics.Pieces(new LrcLine { Text = string.Concat(Enumerable.Repeat("\U0001F600", 400)) }, out _).Sum(p => p.Text.Length) <= 240);
    }

    [Test]
    static void AWordIsSungLittleByLittle()
    {
        var p = StageLyrics.Pieces(Sung((10, "a "), (10.4, "b "), (30, "c")), out _);
        Assert.Near(0, StageLyrics.Sung(p[0], 9));
        Assert.Near(0.5, StageLyrics.Sung(p[0], 10.2));
        Assert.Near(1, StageLyrics.Sung(p[0], 10.4));
        // A long pause after a word does not stretch it.
        Assert.Near(1, StageLyrics.Sung(p[1], 11.1));
        Assert.Near(1, StageLyrics.Jump(p[0], 10.12));
        Assert.Near(0, StageLyrics.Jump(p[0], 12));
        // Without word times the whole line is lit at once and nothing jumps.
        var whole = StageLyrics.Pieces(new LrcLine { Text = "a" }, out _)[0];
        Assert.Near(1, StageLyrics.Sung(whole, 0));
        Assert.Near(0, StageLyrics.Jump(whole, 0.1));
        Assert.Near(1, StageLyrics.Lit(4, 4, 21, 20));
        Assert.Near(1, StageLyrics.Lit(3, 4, 20, 20));
        Assert.Near(0, StageLyrics.Lit(3, 4, 21, 20));
        Assert.Near(0, StageLyrics.Lit(5, 4, 21, 20));
    }

    [Test]
    static void LongLyricLinesFillEvenRowsAndAlwaysFit()
    {
        static (int[] Row, int Rows, double Fit) Wrap(double width, params double[] widths) =>
            StageLyrics.Wrap(widths.Select(_ => new LyricPiece("a", double.NaN, double.NaN, true, true)).ToList(), widths, 0.2, width);
        Assert.Equal("0,0,0", string.Join(',', Wrap(4, 1, 1, 1).Row));
        // No lonely word in the last row.
        Assert.Equal("0,0,1,1", string.Join(',', Wrap(4, 1, 1, 1, 1).Row));
        Assert.Near(0.5, Wrap(4, 8).Fit);
        var random = new Random(3);
        for (var round = 0; round < 500; round++)
        {
            var widths = Enumerable.Range(0, random.Next(1, 40)).Select(_ => 0.05 + random.NextDouble() * 3).ToArray();
            var width = 2 + random.NextDouble() * 10;
            var (row, rows, fit) = Wrap(width, widths);
            Assert.True(rows is >= 1 and <= StageLyrics.MaxRows && fit is > 0 and <= 1);
            for (var r = 0; r < rows; r++)
            {
                var mine = widths.Where((_, i) => row[i] == r).ToArray();
                Assert.True(mine.Length > 0 && (mine.Sum() + (mine.Length - 1) * 0.2) * fit <= width + 1e-3);
            }
        }
    }

    [Test]
    static void LyricLinesComeAndGoWithoutJumps()
    {
        foreach (var motion in Enum.GetValues<StageLineMotion>())
            for (var lines = 1; lines <= StageLimits.MaxLines; lines++)
            {
                var now = StageLyrics.Place(motion, 0, 0, lines, 0.4);
                Assert.Near(1, now.Opacity);
                Assert.True(now.Matrix.Translation.Length() < 1e-4f);
                var (before, after) = StageLyrics.Around(lines);
                Assert.Equal(lines, before + after + 1);
                Assert.Near(0, StageLyrics.Place(motion, after + 1, -(after + 1), lines, 0.4).Opacity);
                Assert.Near(0, StageLyrics.Place(motion, -before - 1, before + 1, lines, 0.4).Opacity);
                for (var d = -6.0; d < 6; d += 0.01)
                {
                    var (a, b) = (StageLyrics.Place(motion, d, -d, lines, 0.4), StageLyrics.Place(motion, d + 0.01, -d - 0.01, lines, 0.4));
                    Assert.True(Math.Abs(a.Opacity - b.Opacity) < 0.05 && a.Opacity is >= 0 and <= 1);
                    Assert.True((a.Matrix.Translation - b.Matrix.Translation).Length() < 0.06);
                }
            }
    }

    [Test]
    static void AStageKeepsOneLyricsObjectInsideItsLimits()
    {
        var s = new Stage3D();
        s.Objects.Add(new StageObject
        {
            Kind = StageKind.Lyrics, Lines = 900, LineWidth = double.NaN, LineGap = -5, LineAlign = VisualizerTextAlign.Justify,
            LineMotion = (StageLineMotion)77, SungColor = "red", SungGlow = 1e9, SungLift = double.PositiveInfinity, OtherLines = -1,
        });
        s.Objects.Add(new StageObject { Kind = StageKind.Lyrics });
        s.Normalize(Hex, Font);
        Assert.Equal(1, s.Objects.Count);
        var o = s.Lyrics!;
        Assert.Equal(StageLimits.MaxLines, o.Lines);
        Assert.Near(StageLimits.LineWidth.Default, o.LineWidth);
        Assert.Near(0, o.LineGap);
        Assert.Equal(VisualizerTextAlign.Center, o.LineAlign);
        Assert.Equal(StageLineMotion.Slide, o.LineMotion);
        Assert.Equal("#FFFFFF", o.SungColor);
        Assert.Near(4, o.SungGlow);
        Assert.True(double.IsFinite(o.SungLift) && o.SungLift <= 1);
        Assert.Near(0, o.OtherLines);
    }

    // ---------------------------------------------------------------- animation

    static readonly IReadOnlyList<SongSection> Song = new SongSection[]
    {
        new(SongMoments.Intro, 0, 8), new(SongMoments.Verses, 8, 40), new(SongMoments.Breaks, 40, 55), new(SongMoments.Verses, 55, 80), new(SongMoments.Outro, 80, 90),
    };

    static float Gap(Matrix4x4 a, Matrix4x4 b)
    {
        float most = 0;
        foreach (var p in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            most = MathF.Max(most, Vector3.Distance(Vector3.Transform(p, a), Vector3.Transform(p, b)));
        return most;
    }

    [Test]
    static void WithoutALoopNothingMoves()
    {
        var world = Matrix4x4.CreateTranslation(1, 2, 3);
        Assert.Equal(world, StageAnimation.Apply(world, new StageObject(), LoopPose.Rest, Song, 33));
        var still = new StageObject { Loop = new LoopAnimation { Keys = { new LoopKey() } } };
        Assert.True(Gap(world, StageAnimation.Apply(world, still, still.Loop.At(45), Song, 45)) < 1e-5f);
        var plain = new Stage3D { Yaw = 20 };
        var same = new Stage3D { Yaw = 20, CameraLoop = new LoopAnimation { Keys = { new LoopKey() } } };
        Assert.True(Vector3.Distance(StageMath.Camera(plain, 1.5, 3).Eye, StageMath.Camera(same, 1.5, 3).Eye) < 1e-4f);
    }

    static double Gap(in LoopPose a, in LoopPose b)
    {
        static double Turn(double x, double y) => Math.Abs(Math.IEEERemainder(x - y, 360)) / 60;
        return new[] { Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y), Math.Abs(a.Z - b.Z), Turn(a.RotationX, b.RotationX), Turn(a.RotationY, b.RotationY),
            Turn(a.RotationZ, b.RotationZ), Math.Abs(a.Scale - b.Scale), Math.Abs(a.Opacity - b.Opacity) }.Max();
    }

    [Test]
    static void EveryReadyMadeLoopRepeatsWithoutJumps()
    {
        foreach (var flat in new[] { false, true })
            foreach (var preset in Enum.GetValues<LoopPreset>())
                foreach (var mode in Enum.GetValues<LoopMode>())
                    foreach (var ease in new LoopEase?[] { null, LoopEase.Flow, LoopEase.Linear, LoopEase.Smooth })
                    {
                        var loop = LoopAnimation.Create(preset, flat);
                        loop.Mode = mode;
                        if (ease is { } one) foreach (var key in loop.Keys) key.Ease = one;
                        Assert.True(loop.Normalize() && loop.Keys.Count > 1);
                        var step = loop.Seconds / 2000;
                        var before = loop.At(0);
                        for (var t = step; t < loop.Seconds * 4; t += step)
                        {
                            var now = loop.At(t);
                            if (Gap(before, now) > 0.06) throw new Exception($"{preset} {mode} {ease} jumps at {t:F3}: {Gap(before, now)}");
                            before = now;
                        }
                    }
    }

    [Test]
    static void ALoopGoesThroughItsKeysAndStartsOver()
    {
        var loop = new LoopAnimation { Seconds = 4, Keys = { new LoopKey { At = 0.25, X = 1 }, new LoopKey { At = 0.75, X = -1, Ease = LoopEase.Linear } } };
        Assert.Near(1, loop.At(1).X);
        Assert.Near(-1, loop.At(3).X);
        Assert.Near(0, loop.At(4).X); // halfway back from the last key to the first one
        Assert.Near(1, loop.At(4001).X);
        loop.Shift = 0.5;
        Assert.Near(-1, loop.At(1).X);
        loop.Shift = 0;
        loop.Mode = LoopMode.PingPong;
        Assert.Near(1, loop.At(0).X);
        Assert.Near(-1, loop.At(4).X);
        Assert.Near(-1, loop.At(5).X);
        Assert.Near(1, loop.At(7).X);
        loop.Keys[0].Ease = LoopEase.Hold;
        Assert.Near(1, loop.At(2.9).X);
        foreach (var t in new[] { double.NaN, double.PositiveInfinity, -3.7, 1e12 }) Assert.True(double.IsFinite(loop.At(t).X));
        foreach (var mode in Enum.GetValues<LoopMode>())
            for (var phase = 0.05; phase < 1; phase += 0.1)
            {
                loop.Mode = mode;
                loop.Shift = 0.3;
                Assert.Near(phase, loop.Phase(loop.TimeAt(phase, 17.3)), 1e-6);
            }
    }

    [Test]
    static void EditingKeysKeepsTheLoopInOrder()
    {
        var loop = LoopAnimation.Create(LoopPreset.Orbit, flat: false);
        var pose = loop.PoseAt(0.4);
        var key = loop.KeyAt(0.4);
        Assert.Equal(5, loop.Keys.Count);
        Assert.True(Gap(pose, key.Pose) < 1e-3);
        Assert.True(ReferenceEquals(key, loop.KeyAt(0.405)));
        loop.MoveKey(key, 0.9);
        Assert.True(key.At is > 0.4 and < 0.5);
        loop.MoveKey(loop.Keys[^1], 7);
        Assert.Near(1, loop.Keys[^1].At);
        for (var i = 0; i < 100; i++) loop.KeyAt(i / 100.0);
        Assert.True(loop.Keys.Count <= LoopLimits.MaxKeys);
        for (var i = 1; i < loop.Keys.Count; i++) Assert.True(loop.Keys[i].At > loop.Keys[i - 1].At);
    }

    [Test]
    static void LoopsAreKeptInsideTheirLimits()
    {
        var wild = new LoopAnimation { Seconds = 0, Shift = double.NaN, Mode = (LoopMode)9 };
        for (var i = 0; i < 90; i++) wild.Keys.Add(new LoopKey { At = 1 - i / 89.0, X = 1e9, Scale = double.NaN, Opacity = -4, RotationY = double.NegativeInfinity, Ease = (LoopEase)77 });
        wild.Keys.Add(null!);
        var s = new Stage3D { CameraLoop = new LoopAnimation() };
        s.Objects.Add(new StageObject { Loop = wild, Enter = (StageEnter)50, StretchX = 1e9, Corner = double.NaN, PictureStyle = (StagePictureStyle)8, Asset = "../x.png" });
        s.Objects.Add(new StageObject { Kind = StageKind.Lyrics, Loop = LoopAnimation.Create(LoopPreset.Spin, false) });
        s.Objects.Add(new StageObject { Kind = StageKind.Model, Asset = "model-1.glb" });
        s.Objects.Add(new StageObject { Kind = StageKind.Picture, Asset = "model-1.glb" });
        s.Normalize(Hex, Font, name => name == "bg-1.png", name => name == "model-1.glb");
        Assert.True(s.CameraLoop is null && s.Lyrics!.Loop is null);
        Assert.Equal("model-1.glb", s.Objects[2].Asset);
        Assert.Equal("", s.Objects[0].Asset + s.Objects[3].Asset);
        var o = s.Objects[0];
        Assert.True(o.Enter == StageEnter.Fade && o.PictureStyle == StagePictureStyle.Panel && o.StretchX <= 8 && double.IsFinite(o.Corner));
        var loop = o.Loop!;
        Assert.True(loop.Keys.Count is > 1 and <= LoopLimits.MaxKeys && loop.Seconds >= 0.2 && loop.Mode == LoopMode.Repeat && double.IsFinite(loop.Shift));
        Assert.True(loop.Keys.All(k => k.X <= 16 && double.IsFinite(k.Scale + k.RotationY) && k.Opacity is >= 0 and <= 1 && k.Ease == LoopEase.Smooth));
        var copy = s.Clone();
        copy.Objects[0].Loop!.Keys[0].X = 3;
        Assert.Near(16, loop.Keys[0].X);
        var layer = new SceneLayer { Loop = LoopAnimation.Create(LoopPreset.Float, true) };
        layer.Clone().Loop!.Seconds = 50;
        Assert.Near(4, layer.Loop.Seconds);
    }

    [Test]
    static void AnObjectFliesInWhenItsPartStartsAndIsInPlaceAfterwards()
    {
        Matrix4x4 At(StageObject o, double t) => StageAnimation.Apply(Matrix4x4.Identity, o, LoopPose.Rest, Song, t);
        var o = new StageObject { Moments = SongMoments.Breaks, Enter = StageEnter.Fly };
        Assert.True(At(o, 40).Translation.Z < -8);
        Assert.Near(0, At(o, 45).Translation.Z);
        Assert.True(At(o, 54.95).Translation.Z < -6);
        foreach (var enter in Enum.GetValues<StageEnter>())
        {
            o.Enter = enter;
            var before = At(o, 40);
            for (var t = 40.0; t < 55; t += 1 / 240.0)
            {
                Assert.True(Gap(before, At(o, t)) < 0.2f);
                before = At(o, t);
            }
        }
        Assert.Equal(Matrix4x4.Identity, StageAnimation.Apply(Matrix4x4.Identity, o, LoopPose.Rest, Array.Empty<SongSection>(), 3));
    }
}
