using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Glowline.Models;
using Glowline.Services;
using Vortice.DXGI;

namespace Glowline.Rendering.Stage;

/// <summary>Finds out what this computer can draw: it reads the graphics card and times a few hidden test pictures.</summary>
public static class StageProbe
{
    public static StageHardware Read(int width, int height, int refresh)
    {
        var name = "";
        long memory = 0;
        var software = true;
        try
        {
            if (DXGI.CreateDXGIFactory1<IDXGIFactory1>(out var factory).Success && factory is not null)
                using (factory)
                    if (factory.EnumAdapters1(0, out var adapter).Success)
                        using (adapter)
                        {
                            var d = adapter.Description1;
                            name = d.Description.TrimEnd('\0', ' ');
                            memory = (long)(ulong)d.DedicatedVideoMemory;
                            // 1414:8c is the software card Windows uses when there is no driver.
                            software = (d.Flags & AdapterFlags.Software) != 0 || (d.VendorId == 0x1414 && d.DeviceId == 0x8c);
                        }
        }
        catch (Exception ex)
        {
            Log.Write("3D: the graphics card could not be read: " + ex.Message);
        }
        return new StageHardware(name, software, memory, Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, width, height, refresh, 0);
    }

    /// <summary>
    /// Times a busy scene at the High level and this screen's size. It runs away from the screen and takes a
    /// fraction of a second; a card too slow for it is stopped early. Any failure means "not measured".
    /// </summary>
    public static StageHardware Measure(StageHardware hw)
    {
        if (hw.Software) return hw;
        try
        {
            using var renderer = new StageRenderer(software: false);
            renderer.Resize(Math.Clamp(hw.Width, 320, 7680), Math.Clamp(hw.Height, 240, 4320), StageQuality.Preset(StageQualityLevel.High), shared: false);
            var stage = new Stage3D();
            void Put(StageShape shape, StageFinish finish, double x, double z, double scale) => stage.Objects.Add(new StageObject
            { Kind = StageKind.Shape, Shape = shape, Finish = finish, X = x, Z = z, Scale = scale, SpinY = 60 });
            Put(StageShape.Knot, StageFinish.Chrome, 0, 0, 1.2);
            Put(StageShape.Sphere, StageFinish.Glass, -2.2, 0, 1.2);
            Put(StageShape.Torus, StageFinish.Neon, 2.2, 0, 1.2);
            Put(StageShape.Cube, StageFinish.Metal, 0, -2, 2.2);
            var times = new List<double>();
            var clock = Stopwatch.StartNew();
            // Laptop cards need a moment to wake up, so the first pictures do not count.
            for (var i = 0; i < 600 && clock.ElapsedMilliseconds < 700; i++)
            {
                var t = i / 60.0;
                var items = stage.Objects.Select(o => new StageItem(o, o.Shape.ToString(),
                    () => StageMesh.Shape(o.Shape, (float)o.Depth, (float)o.Bevel), StageMath.World(o, LayerPose.Neutral, t), 0, 1)).ToList();
                renderer.Render(stage, StageMath.Camera(stage, (double)renderer.Width / renderer.Height, t), items);
                if ((clock.ElapsedMilliseconds > 250 || i > 6) && renderer.GpuMilliseconds > 0) times.Add(renderer.GpuMilliseconds);
            }
            if (times.Count == 0) return hw;
            // The second half, once the card runs at full speed.
            var settled = times.Skip(times.Count / 2).OrderBy(x => x).ToList();
            return hw with { MeasuredMs = settled[settled.Count / 2] };
        }
        catch (Exception ex)
        {
            Log.Write("3D: the test picture failed: " + ex.Message);
            return hw;
        }
    }
}
