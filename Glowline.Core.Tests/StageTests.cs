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
    static void WithoutClipsNothingMoves()
    {
        var world = Matrix4x4.CreateTranslation(1, 2, 3);
        Assert.Equal(world, StageAnimation.Apply(world, new StageObject(), Song, 33));
        var still = new StageObject { Clips = { new StageClip { Part = SongMoments.Breaks } } };
        Assert.True(Gap(world, StageAnimation.Apply(world, still, Song, 45)) < 1e-5f);
    }

    [Test]
    static void EveryAnimationRunsThroughTheSongWithoutJumps()
    {
        const double step = 1 / 240.0;
        foreach (var motion in Enum.GetValues<StageMotion>())
            foreach (var enter in Enum.GetValues<StageEnter>())
            {
                var o = new StageObject { Moments = SongMoments.Verses | SongMoments.Breaks };
                o.Clips.Add(new StageClip { Part = SongMoments.Verses, Motion = motion, Enter = enter, Amount = 1, Speed = 1 });
                o.Clips.Add(new StageClip { Part = SongMoments.Breaks, Motion = StageMotion.Float, Amount = 1 });
                var before = StageAnimation.Apply(Matrix4x4.Identity, o, Song, 8);
                for (var t = 8 + step; t < 80; t += step)
                {
                    var now = StageAnimation.Apply(Matrix4x4.Identity, o, Song, t);
                    if (Gap(before, now) >= 0.2f) throw new Exception($"{motion}/{enter} jumps at {t:F2}: {Gap(before, now)}");
                    before = now;
                }
            }
    }

    [Test]
    static void TheSameMotionInTwoPartsGoesOnWithoutStartingOver()
    {
        var o = new StageObject();
        foreach (var part in new[] { SongMoments.Intro, SongMoments.Verses, SongMoments.Breaks, SongMoments.Outro })
            o.Clips.Add(new StageClip { Part = part, Motion = StageMotion.Spin });
        var whole = new StageObject { Clips = { new StageClip { Part = SongMoments.Verses, Motion = StageMotion.Spin } } };
        foreach (var t in new[] { 7.9, 8.1, 40.2, 70, 89 })
            Assert.True(Gap(StageAnimation.Apply(Matrix4x4.Identity, o, Song, t), StageAnimation.Apply(Matrix4x4.Identity, whole, Array.Empty<SongSection>(), t)) < 1e-3f);
    }

    [Test]
    static void AnObjectFliesInWhenItsPartStartsAndIsInPlaceAfterwards()
    {
        var o = new StageObject { Moments = SongMoments.Breaks, Clips = { new StageClip { Part = SongMoments.Breaks, Enter = StageEnter.Fly } } };
        Assert.True(StageAnimation.Apply(Matrix4x4.Identity, o, Song, 40).Translation.Z < -8);
        Assert.Near(0, StageAnimation.Apply(Matrix4x4.Identity, o, Song, 45).Translation.Z);
        Assert.True(StageAnimation.Apply(Matrix4x4.Identity, o, Song, 54.95).Translation.Z < -6);
    }

    [Test]
    static void TheCameraGlidesFromOnePartToTheNext()
    {
        foreach (var move in Enum.GetValues<StageCameraMove>())
        {
            var s = new Stage3D { Move = StageCameraMove.Orbit, MoveAmount = 1 };
            s.CameraClips.Add(new StageCameraClip { Part = SongMoments.Breaks, Move = move, Distance = 10, Yaw = 170, Pitch = 30 });
            s.CameraClips.Add(new StageCameraClip { Part = SongMoments.Outro, Move = move, Distance = 4, Yaw = -170 });
            Vector3? before = null;
            for (var t = 0.0; t < 90; t += 1 / 120.0)
            {
                var eye = StageAnimation.Camera(s, 1.78, Song, t, t).Eye;
                if (before is { } b && Vector3.Distance(b, eye) > 0.35f) throw new Exception($"{move} jumps at {t:F2}: {Vector3.Distance(b, eye)}");
                before = eye;
            }
        }
        var plain = new Stage3D { Yaw = 20 };
        Assert.Equal(StageMath.Camera(plain, 1.5, 3), StageAnimation.Camera(plain, 1.5, Song, 50, 3));
    }

    [Test]
    static void ClipsAreKeptInsideTheirLimits()
    {
        var s = new Stage3D();
        s.CameraClips.Add(new StageCameraClip { Part = SongMoments.Intro, Distance = -5, Move = (StageCameraMove)50, Yaw = double.NaN });
        s.CameraClips.Add(new StageCameraClip { Part = SongMoments.Intro });
        s.CameraClips.Add(new StageCameraClip { Part = SongMoments.Intro | SongMoments.Verses });
        var o = new StageObject();
        o.Clips.Add(new StageClip { Part = SongMoments.Verses, Speed = 1e6, Amount = double.NegativeInfinity, Motion = (StageMotion)99, Enter = (StageEnter)(-1) });
        o.Clips.Add(new StageClip { Part = SongMoments.Verses });
        o.Clips.Add(new StageClip { Part = SongMoments.None });
        s.Objects.Add(o);
        s.Normalize(Hex, Font);
        Assert.Equal(1, s.CameraClips.Count);
        Assert.Near(2, s.CameraClips[0].Distance);
        Assert.Near(0, s.CameraClips[0].Yaw);
        Assert.Equal(1, o.Clips.Count);
        Assert.Near(4, o.Clips[0].Speed);
        Assert.True(o.Clips[0].IsPlain && o.Clips[0].Amount is >= 0 and <= 1);
        var copy = s.Clone();
        copy.Objects[0].Clips[0].Speed = 2;
        copy.CameraClips[0].Distance = 9;
        Assert.Near(4, o.Clips[0].Speed);
        Assert.Near(2, s.CameraClips[0].Distance);
    }
}
