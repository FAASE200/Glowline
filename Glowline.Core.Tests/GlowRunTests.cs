using Glowline.Models;

namespace Glowline.Core.Tests;

static class GlowRunTests
{
    static GlowRun Started()
    {
        var game = new GlowRun(seed: 7);
        game.Start(0);
        return game;
    }

    [Test]
    static void TheRightKeyOnTimeIsPerfect()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Step);
        var hit = game.Press(RunObstacle.Step, 1.03);
        Assert.Equal(RunJudgement.Perfect, hit?.Result ?? RunJudgement.None);
        Assert.Equal(1, game.Combo);
        Assert.True(game.Score > 0);
    }

    [Test]
    static void ALittleLateIsGood()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Gap);
        Assert.Equal(RunJudgement.Good, game.Press(RunObstacle.Gap, 1.12)?.Result ?? RunJudgement.None);
    }

    [Test]
    static void TheWrongKeyCostsABar()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Spin);
        Assert.Equal(RunJudgement.Miss, game.Press(RunObstacle.Ripple, 1.0)?.Result ?? RunJudgement.None);
        Assert.Equal(GlowRun.MaxHealth - 1, game.Health);
    }

    [Test]
    static void AKeyWithNothingAroundDoesNoHarm()
    {
        var game = Started();
        game.AddForTest(3.0, RunObstacle.Step);
        Assert.True(game.Press(RunObstacle.Gap, 1.0) is null);
        Assert.Equal(GlowRun.MaxHealth, game.Health);
    }

    [Test]
    static void DoubleObstaclesNeedBothKeys()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Step | RunObstacle.Ripple);
        var first = game.Press(RunObstacle.Step, 0.98);
        Assert.Equal(RunJudgement.None, first?.Result ?? RunJudgement.Miss);
        Assert.Equal(RunJudgement.Perfect, game.Press(RunObstacle.Ripple, 1.01)?.Result ?? RunJudgement.None);
        Assert.Equal(1, game.Cleared);
    }

    [Test]
    static void AnObstacleLetPastIsMissed()
    {
        var game = Started();
        game.AddForTest(0.5, RunObstacle.Step);
        game.Update(0.9, RunMusic.Silent);
        Assert.Equal(1, game.Missed);
        Assert.Equal(GlowRun.MaxHealth - 1, game.Health);
    }

    [Test]
    static void FiveMissesEndTheRun()
    {
        var game = Started();
        for (var i = 0; i < GlowRun.MaxHealth; i++) game.AddForTest(0.2 + i * 0.1, RunObstacle.Gap);
        game.Update(1.2, RunMusic.Silent);
        Assert.Equal(RunPhase.Over, game.Phase);
        Assert.Equal(0, game.Health);
    }

    [Test]
    static void AStreakGivesABarBack()
    {
        var game = Started();
        game.AddForTest(0.5, RunObstacle.Step);
        game.Press(RunObstacle.Gap, 0.5);
        Assert.Equal(GlowRun.MaxHealth - 1, game.Health);
        for (var i = 0; i < GlowRun.StreakForHealth; i++)
        {
            var t = 1.0 + i * 0.5;
            game.AddForTest(t, RunObstacle.Spin);
            game.Press(RunObstacle.Spin, t);
        }
        Assert.Equal(GlowRun.MaxHealth, game.Health);
    }

    [Test]
    static void ObstaclesLandOnTheBeatOfTheMusic()
    {
        var game = new GlowRun(seed: 3);
        game.Start(0);
        // 120 BPM with a beat heard at 0.25 s: the beats fall on 0.25 + k * 0.5.
        for (var t = 0.0; t <= 40; t += 1.0 / 60)
        {
            var since = (t - 0.25) % 0.5;
            if (since < 0) since += 0.5;
            game.Update(t, new RunMusic(120, since, 0.5, 0.3, 0.2, 0.8));
            foreach (var hazard in game.Hazards)
                if (hazard.Result == RunJudgement.None && Math.Abs(t - hazard.Time) < 0.01)
                    game.Press(hazard.Kind, t);
        }
        var placed = game.Cleared + game.Missed;
        Assert.True(placed >= 25, $"only {placed} obstacles in 40 s");
        Assert.Equal(0, game.Missed);
        foreach (var hazard in game.Hazards)
        {
            var phase = (hazard.Time - 0.25) % 0.5;
            var off = Math.Min(phase, 0.5 - phase);
            Assert.True(off < 0.02, $"obstacle at {hazard.Time:F3} is {off:F3} s off the beat");
        }
    }

    [Test]
    static void FastSongsLeaveTimeToReact()
    {
        var game = new GlowRun(seed: 5);
        game.Start(0);
        for (var t = 0.0; t <= 30; t += 1.0 / 60)
            game.Update(t, new RunMusic(180, t % (60.0 / 180), 0.6, 0.6, 0.6, 1));
        var times = game.Hazards.Select(h => h.Time).OrderBy(x => x).ToList();
        for (var i = 1; i < times.Count; i++)
            Assert.True(times[i] - times[i - 1] >= 0.3, $"obstacles {times[i] - times[i - 1]:F3} s apart");
    }

    [Test]
    static void WithNoMusicThePracticeBeatKeepsGoing()
    {
        var game = new GlowRun(seed: 9);
        game.Start(0);
        for (var t = 0.0; t <= 10; t += 1.0 / 60) game.Update(t, RunMusic.Silent);
        Assert.False(game.FollowingMusic);
        Assert.True(game.Hazards.Count > 0);
    }

    /// <summary>Sound with no beat: the voices sit at 0.1 for a second, then come in at 0.8 at t = 1.</summary>
    static GlowRun VoiceComesIn(double quietUntil = double.NegativeInfinity)
    {
        var game = new GlowRun(seed: 4);
        game.Start(0);
        game.QuietUntil = quietUntil;
        for (var t = 0.0; t <= 1.5; t += 1.0 / 60)
        {
            var mid = t < 1.0 ? 0.1 : 0.8;
            game.Update(t, new RunMusic(0, double.PositiveInfinity, 0.1, mid, 0.1, 0.3));
        }
        return game;
    }

    [Test]
    static void AVoiceComingInMakesASpin()
    {
        var game = VoiceComesIn();
        var spin = game.Hazards.SingleOrDefault(h => h.Kind == RunObstacle.Spin);
        Assert.NotNull(spin);
        Assert.Near(1.0 + game.Lead, spin!.Time, 0.05);
        Assert.True(game.FollowingMusic);
    }

    [Test]
    static void FasterSongsScrollFaster()
    {
        Assert.Near(2.0, GlowRun.LeadFor(120), 1e-9);
        Assert.True(GlowRun.LeadFor(150) < GlowRun.LeadFor(100));
        Assert.True(GlowRun.LeadFor(100) < GlowRun.LeadFor(80));
        Assert.Near(GlowRun.MinLead, GlowRun.LeadFor(400), 1e-9);
        Assert.Near(GlowRun.MaxLead, GlowRun.LeadFor(30), 1e-9);
        Assert.Near(GlowRun.LeadSeconds, GlowRun.LeadFor(0), 1e-9);
    }

    [Test]
    static void TheRoadTakesTheTempoOfTheSong()
    {
        GlowRun Play(double bpm)
        {
            var game = new GlowRun(seed: 2);
            game.Start(0);
            for (var t = 0.0; t <= 20; t += 1.0 / 60)
                game.Update(t, new RunMusic(bpm, t % (60 / bpm), 0.6, 0.3, 0.2, 0.8));
            return game;
        }
        var slow = Play(90);
        var fast = Play(150);
        Assert.Near(GlowRun.LeadFor(90), slow.Lead, 0.01);
        Assert.Near(GlowRun.LeadFor(150), fast.Lead, 0.01);
        Assert.True(fast.Lead < slow.Lead);
    }

    [Test]
    static void ATempoChangeEasesTheRoadInsteadOfJerkingIt()
    {
        var game = new GlowRun(seed: 2);
        game.Start(0);
        for (var t = 0.0; t <= 5; t += 1.0 / 60) game.Update(t, new RunMusic(90, t % (60 / 90.0), 0.6, 0.3, 0.2, 0.8));
        var before = game.Lead;
        game.Update(5 + 1.0 / 60, new RunMusic(160, 0.1, 0.6, 0.3, 0.2, 0.8));
        Assert.True(Math.Abs(game.Lead - before) < 0.02, $"lead jumped from {before:F3} to {game.Lead:F3}");
    }

    [Test]
    static void TheKeyGoesToTheObstacleItCanClear()
    {
        var game = Started();
        game.AddForTest(1.00, RunObstacle.Step);
        game.AddForTest(1.20, RunObstacle.Spin);
        // 1.10 is inside both windows and closer to the first: the Spin key is for the second one.
        var hit = game.Press(RunObstacle.Spin, 1.12);
        Assert.Equal(RunObstacle.Spin, hit?.Kind ?? RunObstacle.None);
        Assert.Equal(RunJudgement.Good, hit?.Result ?? RunJudgement.None);
        Assert.Equal(GlowRun.MaxHealth, game.Health);
    }

    [Test]
    static void TheSameKeyTwiceOnADoubleDoesNoHarm()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Step | RunObstacle.Gap);
        game.Press(RunObstacle.Step, 0.99);
        game.Press(RunObstacle.Step, 1.0);
        Assert.Equal(GlowRun.MaxHealth, game.Health);
        Assert.Equal(RunJudgement.Perfect, game.Press(RunObstacle.Gap, 1.0)?.Result ?? RunJudgement.None);
    }

    [Test]
    static void AKeyPressedInTimeIsNotLostToALateFrame()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Step);
        // The key went down at 1.10 (inside the window) but the frame that ran first was at 1.19.
        game.Update(1.19, RunMusic.Silent);
        Assert.Equal(0, game.Missed);
        Assert.Equal(RunJudgement.Good, game.Press(RunObstacle.Step, 1.10)?.Result ?? RunJudgement.None);
    }

    [Test]
    static void TheGamesOwnSoundsMakeNoObstacles()
    {
        var game = VoiceComesIn(quietUntil: 1.2);
        Assert.Equal(0, game.Hazards.Count);
    }

    [Test]
    static void ClearsAndMissesAreHeard()
    {
        var game = Started();
        game.AddForTest(1.0, RunObstacle.Step);
        game.AddForTest(2.0, RunObstacle.Gap);
        game.Press(RunObstacle.Step, 1.0);
        game.Press(RunObstacle.Spin, 2.0);
        var cues = game.TakeCues();
        Assert.Equal("Start,Perfect,Miss", string.Join(",", cues));
        Assert.Equal(0, game.TakeCues().Length);
    }
}
