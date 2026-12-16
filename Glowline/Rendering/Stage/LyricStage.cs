using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;

namespace Glowline.Rendering.Stage;

/// <summary>What the letters of the 3D lyrics are made of. Another style means other letters.</summary>
public sealed record LyricStyle(FontFamily Font, string Weight, float Depth, float Bevel, float Width, VisualizerTextAlign Align, VisualizerTextCase Case);

/// <summary>A lyric line with its letters made and its rows filled.</summary>
public sealed class LyricBody
{
    public readonly record struct Part(LyricPiece Piece, StageMesh Mesh, string Key, float X, float Y);

    public IReadOnlyList<Part> Parts { get; init; } = Array.Empty<Part>();
    public float Height { get; init; } = StageLyrics.RowHeight;
    /// <summary>Letters of a line too long for its rows are smaller.</summary>
    public float Size { get; init; } = StageLyrics.LetterSize;
    public bool RightToLeft { get; init; }
    public LyricStyle? Style { get; init; }
}

/// <summary>
/// The synced lyrics in 3D: it keeps the lines around the current one ready (their letters are made on a thread of
/// their own, so a verse change never stops the picture) and says where every word is at each moment.
/// </summary>
public sealed class LyricStage : IDisposable
{
    const long MaxLetterFloats = 6_000_000;

    readonly object _lock = new();
    readonly Dictionary<LrcLine, LyricBody> _bodies = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Func<string, VisualizerTextCase, string> _case;
    (List<LrcLine> Lines, LyricStyle Style)? _wanted;
    Thread? _worker;
    volatile bool _closed;

    IReadOnlyList<LrcLine> _lines = Array.Empty<LrcLine>();
    (int First, int Last, int Index, LyricStyle? Style) _asked = (0, -1, 0, null);
    double _scroll, _speed;
    bool _settled;

    public LyricStage(Func<string, VisualizerTextCase, string> textCase) => _case = textCase;

    // ------------------------------------------------------------------ letters

    void Want(List<LrcLine> lines, LyricStyle style)
    {
        lock (_lock) _wanted = (lines, style);
        if (_worker is null)
        {
            _worker = new Thread(Work) { IsBackground = true, Name = "3D lyrics", Priority = ThreadPriority.BelowNormal };
            _worker.SetApartmentState(ApartmentState.STA);
            _worker.Start();
        }
        _wake.Set();
    }

    void Work()
    {
        var letters = new Dictionary<string, StageMesh>(StringComparer.Ordinal);
        long floats = 0;
        while (true)
        {
            _wake.WaitOne();
            while (!_closed)
            {
                LrcLine? line = null;
                LyricStyle style;
                lock (_lock)
                {
                    if (_wanted is not { } wanted) break;
                    style = wanted.Style;
                    line = wanted.Lines.FirstOrDefault(l => !_bodies.TryGetValue(l, out var b) || b.Style != style);
                    if (line is null)
                    {
                        // Lines far from the song's place are forgotten.
                        foreach (var old in _bodies.Keys.Where(k => !wanted.Lines.Contains(k)).ToList()) _bodies.Remove(old);
                        _wanted = null;
                        break;
                    }
                }
                LyricBody body;
                try
                {
                    body = Build(line, style, _case, (key, make) =>
                    {
                        if (letters.TryGetValue(key, out var mesh)) return mesh;
                        // Words repeat a lot inside a song; a full shelf is emptied and filled again.
                        if (floats > MaxLetterFloats) { letters.Clear(); floats = 0; }
                        letters[key] = mesh = make();
                        floats += mesh.Size;
                        return mesh;
                    });
                }
                catch (Exception ex)
                {
                    Log.Write("3D lyrics: a line could not be made: " + ex.Message);
                    body = new LyricBody { Style = style };
                }
                lock (_lock) _bodies[line] = body;
            }
            if (_closed) return;
        }
    }

    /// <summary>Makes the letters of a line and fills its rows.</summary>
    public static LyricBody Build(LrcLine line, LyricStyle style, Func<string, VisualizerTextCase, string> textCase, Func<string, Func<StageMesh>, StageMesh> shelf)
    {
        var pieces = StageLyrics.Pieces(line, out var rightToLeft);
        if (pieces.Count == 0) return new LyricBody { Style = style };
        for (var i = 0; i < pieces.Count; i++) pieces[i] = pieces[i] with { Text = textCase(pieces[i].Text, style.Case) };
        var face = StageMesh.Face(style.Font, style.Weight);
        var widths = pieces.Select(p => (double)StageMesh.Advance(p.Text, face) * StageLyrics.LetterSize).ToList();
        var space = StageMesh.Advance(" ", face) * StageLyrics.LetterSize;
        var (row, rows, fit) = StageLyrics.Wrap(pieces, widths, space, style.Width);
        var rowHeight = StageLyrics.RowHeight * (float)fit;

        var parts = new List<LyricBody.Part>();
        for (int from = 0, to; from < pieces.Count; from = to)
        {
            to = from + 1;
            while (to < pieces.Count && row[to] == row[from]) to++;
            double length = 0;
            for (var i = from; i < to; i++) length += widths[i] + (i < to - 1 && pieces[i].Gap ? space : 0);
            length *= fit;
            var left = style.Align switch
            {
                VisualizerTextAlign.Left => -style.Width / 2,
                VisualizerTextAlign.Right => style.Width / 2 - length,
                _ => -length / 2,
            };
            // The middle of the capitals sits on the middle of the row.
            var y = ((rows - 1) / 2f - row[from]) * rowHeight - 0.34f * StageLyrics.LetterSize * (float)fit;
            var at = rightToLeft ? left + length : left;
            for (var i = from; i < to; i++)
            {
                var wide = widths[i] * fit;
                if (rightToLeft) at -= wide;
                var text = pieces[i].Text;
                var key = string.Create(CultureInfo.InvariantCulture, $"l|{text}|{style.Font.Source}|{style.Weight}|{style.Depth:F3}|{style.Bevel:F3}");
                var mesh = shelf(key, () => StageMesh.Word(text, face, style.Weight, style.Depth, style.Bevel));
                if (!mesh.IsEmpty) parts.Add(new LyricBody.Part(pieces[i], mesh, key, (float)at, y));
                var gap = pieces[i].Gap ? space * fit : 0;
                at += rightToLeft ? -gap : wide + gap;
            }
        }
        return new LyricBody { Parts = parts, Height = rows * rowHeight, Size = StageLyrics.LetterSize * (float)fit, RightToLeft = rightToLeft, Style = style };
    }

    LyricBody? Body(int i)
    {
        if (i < 0 || i >= _lines.Count) return null;
        lock (_lock) return _bodies.GetValueOrDefault(_lines[i]);
    }

    // ------------------------------------------------------------------ the moment

    /// <summary>Moves the lines and adds every visible word. False while the current line is not ready.</summary>
    public bool Fill(List<StageItem> items, StageObject o, LyricStyle style, IReadOnlyList<LrcLine> lines, int index, double position, double dt,
        in Matrix4x4 world, float glow, float opacity)
    {
        if (!ReferenceEquals(lines, _lines)) (_lines, _settled) = (lines, false);
        if (lines.Count == 0) return false;
        index = Math.Clamp(index, -1, lines.Count - 1);
        Move(index, dt, o.LineMotion == StageLineMotion.Cut);

        var (before, after) = StageLyrics.Around(o.Lines);
        var first = Math.Max(0, (int)Math.Floor(_scroll) - before);
        var last = Math.Min(lines.Count - 1, (int)Math.Ceiling(_scroll) + after);
        var asked = (first, last, index, style);
        if (asked != _asked || !_settled)
        {
            _asked = asked;
            // The current line first, then what is coming, then what was sung.
            var order = new List<LrcLine>();
            for (var i = Math.Max(0, index); i <= Math.Min(lines.Count - 1, Math.Max(last, index) + 2); i++) order.Add(lines[i]);
            for (var i = Math.Min(Math.Max(0, index), lines.Count) - 1; i >= first; i--) order.Add(lines[i]);
            Want(order, style);
        }
        _settled = true;

        var ready = Body(Math.Max(0, index)) is not null;
        if (opacity <= 0.002f) return ready;

        float Height(int i) => Body(i)?.Height ?? StageLyrics.RowHeight;
        double Pitch(int i) => (Height(i) + Height(i + 1)) / 2 + o.LineGap;
        var floor = (int)Math.Floor(_scroll);
        var floorY = (_scroll - floor) * Pitch(floor);
        var start = index >= 0 ? lines[index].Time : 0;
        var color = StageRenderer.Light(o.SungColor);
        for (var i = first; i <= last; i++)
        {
            if (Body(i) is not { Parts.Count: > 0 } body) continue;
            var y = floorY;
            for (var k = floor; k < i; k++) y -= Pitch(k);
            for (var k = floor - 1; k >= i; k--) y += Pitch(k);
            var place = StageLyrics.Place(o.LineMotion, i - _scroll, y, o.Lines, o.OtherLines);
            if (place.Opacity <= 0.002f) continue;
            var lit = (float)StageLyrics.Lit(i, index, position, start);
            var lineWorld = place.Matrix * world;
            foreach (var part in body.Parts)
            {
                var (mesh, piece) = (part.Mesh, part.Piece);
                var sung = lit > 0 ? (float)StageLyrics.Sung(piece, position) : 0;
                var jump = (float)(StageLyrics.Jump(piece, position) * o.SungLift) * lit;
                var middle = (mesh.Min + mesh.Max) / 2;
                var word = (jump > 0.001f
                        ? Matrix4x4.CreateTranslation(-middle) * Matrix4x4.CreateScale(1 + 0.12f * jump) * Matrix4x4.CreateTranslation(middle + new Vector3(0, 0.06f, 0.4f) * jump)
                        : Matrix4x4.Identity)
                    * Matrix4x4.CreateScale(body.Size) * Matrix4x4.CreateTranslation(part.X, part.Y, 0) * lineWorld;
                // The color crosses the word the way it is read.
                const float soft = 0.1f;
                var run = sung * (mesh.Max.X - mesh.Min.X + 2 * soft);
                var light = sung <= 0 || lit <= 0 ? default : new StageSung(color, lit,
                    body.RightToLeft ? mesh.Max.X + soft - run : mesh.Min.X - soft + run, (body.RightToLeft ? -0.5f : 0.5f) / soft, (float)o.SungGlow);
                items.Add(new StageItem(o, part.Key, () => mesh, word, glow, place.Opacity * opacity, light));
            }
        }
        return ready;
    }

    /// <summary>The lyrics at rest with one line lit, for the picture in the library.</summary>
    public static List<StageItem> Sample(StageObject o, IReadOnlyList<LrcLine> lines, int index, in Matrix4x4 world)
    {
        var style = new LyricStyle(new FontFamily("Segoe UI"), o.Weight, (float)o.Depth, (float)o.Bevel, (float)o.LineWidth, o.LineAlign, VisualizerTextCase.Normal);
        var items = new List<StageItem>();
        for (var i = 0; i < lines.Count; i++)
        {
            var body = Build(lines[i], style, (text, _) => text, (_, make) => make());
            var place = StageLyrics.Place(o.LineMotion, i - index, (index - i) * (StageLyrics.RowHeight + o.LineGap), o.Lines, o.OtherLines);
            foreach (var part in body.Parts)
                items.Add(new StageItem(o, part.Key, () => part.Mesh,
                    Matrix4x4.CreateScale(body.Size) * Matrix4x4.CreateTranslation(part.X, part.Y, 0) * place.Matrix * world, 0, place.Opacity,
                    i == index ? new StageSung(StageRenderer.Light(o.SungColor), 1, 1000, 1, (float)o.SungGlow) : default));
        }
        return items;
    }

    void Move(int index, double dt, bool cut)
    {
        if (!_settled || cut || Math.Abs(index - _scroll) > 2.5)
        {
            (_scroll, _speed) = (index, 0);
            return;
        }
        // A spring without bounce, in small steps so a slow picture does not overshoot.
        const double pull = 11;
        for (var left = Math.Min(dt, 0.25); left > 0; left -= 0.008)
        {
            var step = Math.Min(left, 0.008);
            _speed += (pull * pull * (index - _scroll) - 2 * pull * _speed) * step;
            _scroll += _speed * step;
        }
        if (Math.Abs(index - _scroll) < 0.0005 && Math.Abs(_speed) < 0.005) (_scroll, _speed) = (index, 0);
    }

    /// <summary>The space the lyrics take, for picking and framing them while editing.</summary>
    public static (Vector3 Min, Vector3 Max) Box(StageObject o)
    {
        var (before, after) = StageLyrics.Around(o.Lines);
        var pitch = StageLyrics.RowHeight + (float)o.LineGap;
        var half = new Vector3((float)o.LineWidth / 2, 0, 0.1f);
        return (new Vector3(-half.X, -after * pitch - StageLyrics.RowHeight / 2, -half.Z), new Vector3(half.X, before * pitch + StageLyrics.RowHeight / 2, half.Z));
    }

    public void Dispose()
    {
        _closed = true;
        _wake.Set();
    }
}
