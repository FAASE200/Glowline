using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// GLOWLINE_QA_PERF=1 with --snapshot: writes down how long the start took, and how much processor and memory each design
// needs while the sample song plays. Off the screen, like every snapshot.
public partial class App
{
    static readonly bool PerfRun = Environment.GetEnvironmentVariable("GLOWLINE_QA_PERF") == "1";
    static readonly List<string> PerfLines = new();

    /// <summary>Milliseconds since the program was started.</summary>
    static void PerfMark(string what)
    {
        if (!PerfRun) return;
        using var me = Process.GetCurrentProcess();
        PerfLines.Add($"{(DateTime.Now - me.StartTime).TotalMilliseconds,7:0} ms  {what}");
    }

    static async Task RunPerfAsync(string dir, FullscreenWindow window)
    {
        try
        {
            await Task.Delay(3000);
            PerfMemory("after the start");
            var seconds = double.TryParse(Environment.GetEnvironmentVariable("GLOWLINE_QA_PERF_SECONDS"), out var s) ? s : 4;
            // Zero seconds: only the start.
            if (seconds <= 0) return;
            Lyrics.Sample = new SampleSong();
            Lyrics.OnSnapshot(new SessionSnapshot());
            if (IsDirector)
            {
                window.DebugEditVisualizer(v => v.CopyFrom(VisualizerTemplates.All.First(t => t.Id == "Orbit").Create()));
                window.DebugSetVisualizer(true, null, editing: true);
                await Task.Delay(1500);
                await PerfRunAsync(window, "editor, start", seconds);
                await PerfRunAsync(window, "editor, still", seconds, quiet: true);
                PerfMemory("in the editor");
                for (var round = 0; round < 4; round++)
                    foreach (var template in VisualizerTemplates.All)
                    {
                        window.DebugEditVisualizer(v => v.CopyFrom(template.Create()));
                        await Task.Delay(150);
                    }
                PerfMemory("after 36 changes of design");
                await Task.Delay(2500);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(500);
                PerfMemory("after them, at rest");
                window.DebugSetVisualizer(true, null, editing: false);
            }
            else
            {
                Lyrics.PlaySample(false, 12);
                await Task.Delay(2500);
                await PerfRunAsync(window, "paused", seconds, quiet: true);
                Lyrics.PlaySample(true, 12);
                await Task.Delay(2500);
                await PerfRunAsync(window, "default look", seconds);
                Lyrics.PlaySample(false);
                await Task.Delay(1000);
                await PerfRunAsync(window, "paused again", seconds, quiet: true);
            }
            foreach (var template in VisualizerTemplates.All)
            {
                window.DebugShowDesign(template.Create());
                Lyrics.PlaySample(true, 12);
                await Task.Delay(1000);
                await PerfRunAsync(window, template.Id, seconds);
            }
            PerfMemory("at the end");
        }
        catch (Exception ex)
        {
            PerfLines.Add(ex.ToString());
        }
        finally
        {
            File.WriteAllLines(Path.Combine(dir, "perf.txt"), PerfLines);
            IsExiting = true;
            Current.Shutdown();
        }
    }

    static async Task PerfRunAsync(FullscreenWindow window, string name, double seconds, bool quiet = false)
    {
        int frames = 0;
        long began = 0, ours = 0, worst = 0;
        EventHandler before = (_, __) => began = Stopwatch.GetTimestamp();
        EventHandler after = (_, __) =>
        {
            var took = Stopwatch.GetTimestamp() - began;
            ours += took;
            worst = Math.Max(worst, took);
            frames++;
        };
        using var types = Environment.GetEnvironmentVariable("GLOWLINE_QA_PERF_TYPES") == "1" ? new AllocationListener() : null;
        // Listening to the frames keeps them coming, so what should rest is measured without.
        if (!quiet) window.DebugAroundFrames(before, after, true);
        using var me = Process.GetCurrentProcess();
        var (cpu, bytes, gen0, watch) = (me.TotalProcessorTime, GC.GetTotalAllocatedBytes(), GC.CollectionCount(0), Stopwatch.StartNew());
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        me.Refresh();
        var time = watch.Elapsed.TotalSeconds;
        if (!quiet) window.DebugAroundFrames(before, after, false);
        PerfLines.Add($"{name,-14} cpu {(me.TotalProcessorTime - cpu).TotalMilliseconds / time / 10,5:0.0}% of a core  frame {ours * 1000.0 / Stopwatch.Frequency / Math.Max(1, frames),6:0.000} ms, worst {worst * 1000.0 / Stopwatch.Frequency,5:0.0}  " +
            $"{frames / time,4:0}/s  made {(GC.GetTotalAllocatedBytes() - bytes) / time / 1024,6:0} KB/s  collections {GC.CollectionCount(0) - gen0}");
        if (types is not null) PerfLines.Add("      " + types.Top());
    }

    /// <summary>Which types the memory goes to, from the samples the runtime takes every 100 KB.</summary>
    sealed class AllocationListener : EventListener
    {
        readonly Dictionary<string, int> _seen = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)1);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) != true || e.PayloadNames?.IndexOf("TypeName") is not (>= 0 and var at)) return;
            var type = e.Payload![at]?.ToString() ?? "";
            lock (_seen) _seen[type] = _seen.GetValueOrDefault(type) + 1;
        }

        public string Top()
        {
            lock (_seen) return string.Join(", ", _seen.OrderByDescending(p => p.Value).Take(7).Select(p => $"{p.Key} {p.Value}"));
        }
    }

    static void PerfMemory(string when)
    {
        using var me = Process.GetCurrentProcess();
        PerfLines.Add($"memory {when}: in use {me.WorkingSet64 >> 20} MB, private {me.PrivateMemorySize64 >> 20} MB, managed {GC.GetTotalMemory(false) >> 20} MB, threads {me.Threads.Count}");
    }
}
