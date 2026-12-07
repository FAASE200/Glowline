using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Models;

namespace Glowline;

// Visualizer credits ("Song - Artist - Album"): each letter is its own run with
// its own brush, so letters can fade in and out one by one in random order.
// Only brush opacities are animated, which keeps the text a single TextBlock
// (one layout pass, normal trimming) and costs almost nothing per frame.
public partial class FullscreenWindow
{
    // Every credits timing is divided by the user's speed setting.
    double CreditsSpeed => _visualizerActive ? Math.Clamp(Visualizer.CreditsSpeed, 0.5, 2.5) : 1;
    TimeSpan CreditsTime(double ms) => TimeSpan.FromMilliseconds(ms / CreditsSpeed);
    Duration CreditLetterIn => new(CreditsTime(280));
    Duration CreditLetterOut => new(CreditsTime(200));
    TimeSpan CreditsLoopHold => CreditsTime(9000);
    TimeSpan CreditsLoopGap => CreditsTime(1100);

    bool CreditsUseLetters => Visualizer.CreditsAnimation != VisualizerCreditsAnimation.Fade;

    bool CreditsMotionAllowed => !App.Designs.Active.ReduceMotion && !App.SnapshotMode;

    void ShowVisualizerCredits(string text, bool animate)
    {
        var generation = ++_creditsGeneration;
        StopCreditsLoop();
        if (!animate || !CreditsMotionAllowed)
        {
            BuildCredits(text, visible: true);
            StartCreditsLoopIfNeeded();
            return;
        }

        var hide = HideCredits();
        RunCreditsStep(hide, generation, () =>
        {
            BuildCredits(text, visible: false);
            var reveal = RevealCredits();
            RunCreditsStep(reveal, generation, StartCreditsLoopIfNeeded);
        });
    }

    /// <summary>Replaces the credits text. Letters start fully shown or fully hidden.</summary>
    void BuildCredits(string text, bool visible)
    {
        VisualizerCredits.BeginAnimation(OpacityProperty, null);
        _creditLetters.Clear();
        _creditsPlainLength = text.Length;
        if (!CreditsUseLetters)
        {
            VisualizerCredits.Text = text;
            VisualizerCredits.Opacity = visible ? 1 : 0;
            return;
        }

        VisualizerCredits.Opacity = 1;
        VisualizerCredits.Inlines.Clear();
        var ink = VisualizerCreditsInk();
        var letters = StringInfo.GetTextElementEnumerator(text);
        while (letters.MoveNext())
        {
            var letter = letters.GetTextElement();
            var brush = new SolidColorBrush(ink) { Opacity = visible ? 1 : 0 };
            VisualizerCredits.Inlines.Add(new Run(letter) { Foreground = brush });
            // Spaces have nothing to show: leaving them out of the animation
            // keeps the rhythm on the letters people actually see.
            if (!string.IsNullOrWhiteSpace(letter)) _creditLetters.Add(brush);
        }
    }

    /// <summary>Fades the current credits out; returns how long that takes.</summary>
    TimeSpan HideCredits()
    {
        if (_creditsPlainLength == 0) return TimeSpan.Zero;
        if (_creditLetters.Count == 0)
        {
            if (VisualizerCredits.Opacity < 0.01) return TimeSpan.Zero;
            VisualizerCredits.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, CreditLetterOut) { FillBehavior = FillBehavior.HoldEnd });
            return CreditLetterOut.TimeSpan;
        }

        var shown = new List<SolidColorBrush>(_creditLetters.Count);
        foreach (var brush in _creditLetters)
            if (brush.Opacity > 0.01) shown.Add(brush);
        if (shown.Count == 0) return TimeSpan.Zero;

        var window = Math.Min(420, 16.0 * shown.Count) / CreditsSpeed;
        Shuffle(shown);
        for (var i = 0; i < shown.Count; i++)
        {
            var begin = TimeSpan.FromMilliseconds(window * i / Math.Max(1, shown.Count - 1));
            shown[i].BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, CreditLetterOut)
            {
                BeginTime = begin,
                FillBehavior = FillBehavior.HoldEnd,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            });
        }
        return TimeSpan.FromMilliseconds(window) + CreditLetterOut.TimeSpan;
    }

    /// <summary>Brings the credits in (letters in random order); returns how long that takes.</summary>
    TimeSpan RevealCredits()
    {
        if (_creditLetters.Count == 0)
        {
            VisualizerCredits.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, CreditsTime(520))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
            return CreditsTime(520);
        }

        var order = new List<SolidColorBrush>(_creditLetters);
        Shuffle(order);
        var window = Math.Clamp(32.0 * order.Count, 320, 1150) / CreditsSpeed;
        for (var i = 0; i < order.Count; i++)
        {
            var begin = TimeSpan.FromMilliseconds(window * i / Math.Max(1, order.Count - 1));
            order[i].BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, CreditLetterIn)
            {
                BeginTime = begin,
                FillBehavior = FillBehavior.HoldEnd,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });
        }
        return TimeSpan.FromMilliseconds(window) + CreditLetterIn.TimeSpan;
    }

    void StartCreditsLoopIfNeeded()
    {
        StopCreditsLoop();
        if (!_visualizerActive || Visualizer.CreditsAnimation != VisualizerCreditsAnimation.LettersLoop ||
            !CreditsMotionAllowed || _creditLetters.Count == 0)
            return;

        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = CreditsLoopHold };
        timer.Tick += (_, __) =>
        {
            timer.Stop();
            // Minimized or hidden: nobody sees the loop, so wait for the next round.
            if (!ShouldRunVisualizer() || _visualizerEditing)
            {
                timer.Start();
                return;
            }
            var generation = _creditsGeneration;
            RunCreditsStep(HideCredits() + CreditsLoopGap, generation, () =>
                RunCreditsStep(RevealCredits(), generation, () =>
                {
                    if (ReferenceEquals(_creditsLoopTimer, timer)) timer.Start();
                }));
        };
        _creditsLoopTimer = timer;
        timer.Start();
    }

    void StopCreditsLoop()
    {
        _creditsLoopTimer?.Stop();
        _creditsLoopTimer = null;
    }

    /// <summary>Runs <paramref name="next"/> after <paramref name="delay"/>, unless the credits changed meanwhile.</summary>
    void RunCreditsStep(TimeSpan delay, int generation, Action next)
    {
        if (delay <= TimeSpan.Zero)
        {
            if (generation == _creditsGeneration && _visualizerActive) next();
            return;
        }
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = delay };
        timer.Tick += (_, __) =>
        {
            timer.Stop();
            if (generation == _creditsGeneration && _visualizerActive) next();
        };
        timer.Start();
    }

    void SetCreditsAnimation(VisualizerCreditsAnimation animation)
    {
        if (_loadingVisualizerMenu || Visualizer.CreditsAnimation == animation) return;
        Visualizer.CreditsAnimation = animation;
        _visualizerCreditsText = "";
        _creditsPlainLength = 0;
        _creditLetters.Clear();
        UpdateVisualizerCredits(animate: true);
        PersistVisualizer();
    }

    void ApplyCreditLetterInk(Color ink)
    {
        foreach (var run in VisualizerCredits.Inlines)
            if (run.Foreground is SolidColorBrush brush && !brush.IsFrozen) brush.Color = ink;
    }

    /// <summary>QA hook: shows a random share of the credit letters, as mid-animation.</summary>
    internal string DebugCreditLetters(double shownShare)
    {
        var order = new List<SolidColorBrush>(_creditLetters);
        Shuffle(order);
        var shown = (int)Math.Round(order.Count * Math.Clamp(shownShare, 0, 1));
        for (var i = 0; i < order.Count; i++)
        {
            order[i].BeginAnimation(Brush.OpacityProperty, null);
            order[i].Opacity = i < shown ? 1 : 0;
        }
        return $"letters={_creditLetters.Count} shown={shown} mode={Visualizer.CreditsAnimation}";
    }

    void Shuffle<T>(IList<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = _creditsRandom.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
