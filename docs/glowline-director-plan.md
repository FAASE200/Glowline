# Glowline Director: plan

Date: 2026-12-15. Base: Glowline 1.0.2 (`75c52c7`). Status: **2D only since 2026-12-16 (see below).**

> **Changed on 2026-12-16: the Director is 2D only.** The 3D engine, the 3D view, the models and the 3D lyrics were taken out to put the work where it matters. The last version with 3D is the local branch `glowline-director-3d` (`7dff3cd`), and the rest of this plan is kept as a record of it.
>
> What stayed: the separate app, the editor with its tabs, the timeline of loops, undo and redo, the library shared with Glowline, and the MCP server, which now makes flat designs. What is new: buttons to line things up, Snap and Guides as switches, gradients and lyrics for the AI tools, and ready-made elements (neon title, record, glass card, soft light).
>
> Designs made with a test version that had 3D still open, without that part. Their files are not touched until they are saved again. 3D was never in a public release.

**Goal:** turn the design editor into Glowline Director, a real stage with 3D text, 3D models, 3D lyrics, lights and a camera that moves with the song.

## What you will be able to do

| | Today (1.0.2) | With Director |
|---|---|---|
| Elements | Cover, image, text, shape, spectrum (flat) | The same, plus a 3D stage: 3D text, cover objects (vinyl, CD case, floating card), basic solids, your own `.glb` models |
| Lyrics | Flat text with marker, page mode, mirror | Also as real 3D letters that light up word by word |
| Look | Color, gradient, blur, shadow | Materials (matte, plastic, metal, glass-like, neon), lights, reflections, soft shadows, glow |
| Camera | None | Position, zoom and focus, plus moves: orbit, push-in, sway, handheld |
| Music | 8 reactions per layer | The same reactions on 3D objects, lights and camera |
| Directing | One fixed look | **Shots**: the look changes with the song (see below) |
| Editor | Side dock, undo | Full workspace: layers on the left, stage in the middle, options on the right, shots at the bottom; redo, multi-select, copy/paste style, 3D move/turn/scale handles |

**Shots, not a timeline in seconds.** A design plays over any song, so fixed times would not fit. A shot starts on something every song has: intro, new verse, instrumental break, strong beat, high or low energy, or every N verses. Each shot stores the camera, the lights and which objects are visible, and how to change to it (cut, glide or fade).

## Key findings

- ✅ The scene already has layers, stacking with the lyrics, sound reactions, drag/resize, guides, undo, a library and templates (`Scene.cs`, `FullscreenWindow.Scene*.cs`, `VisualizerTemplates.cs`). Director extends them. There is no redo.
- ✅ The editor window (`FullscreenWindow`) is opaque, and everything is driven by one frame loop with an FPS limit, pause and low-resource handling (`OnFrame`). 3D can follow the same clock.
- ✅ `.glow` files go through a strict allow-list. Version 1.0.2 refuses any unknown entry, so it would refuse a package that carries a model. It also refuses a `schemaVersion` other than 1.
- ✅ Local designs are plain JSON, and unknown properties are ignored by default. Going back to 1.0.2 would show the design without its 3D part, but saving there would drop that part.
- ✅ Vortice 3.9.0 (DirectX 11, MIT) and Vortice.Wpf have .NET 10 builds. SharpGLTF.Core 1.0.7 (MIT, .NET 10, no dependencies) reads `.glb`. LibTessDotNet 1.1.15 (MIT) fills letter shapes.
- ✅ Vortice depends on `SharpGen.Runtime 2.4.2-beta`. It works in the single-file build (step 1).
- ✅ Transparent 3D over WPF (premultiplied alpha through `D3DImage`) blends exactly (step 1).
- ❓ Performance on integrated graphics. This PC reports only an RTX 3050, so it needs a test on another computer.

## Approach

**One DirectX 11 stage inside the visualizer**, drawn with Vortice and shown through `D3DImage`. It is a single element in the stacking order, so flat layers, lyrics and credits can sit in front of it or behind it. All 3D objects share one camera, one set of lights and their shadows.

| Alternative | Why not |
|---|---|
| WPF's own 3D (`Viewport3D`) | No extra packages, but no shadows, reflections, real materials or glow. It would look dated. |
| WebView2 + three.js | Great 3D quickly, but its WPF-friendly control works by screen capture, with lower frame rates (Microsoft's own warning) and an open .NET 10 flicker report. It also adds browser processes. |
| Helix Toolkit 3.1.2 | Complete, but built on SharpDX 4.2, which is no longer developed. |

**Data:** `DesignVisualizer.Stage` (new `Stage3D.cs` in Core) holds objects, camera, lights and shots. Empty means no 3D: no graphics device is created and existing designs cost and look the same.

**Package:** exports use `schemaVersion` 2 only when the design has 3D. Designs without it stay readable by 1.0.2.

## Steps

Each step is one or more local commits on a `glowline-director` branch, with Core tests, the self-test, all 10 language files and before/after captures. The uncommitted Discord lyrics change stays out of these commits.

1. **Proof of engine (throwaway, outside the repo).** A WPF window with shiny 3D text turning over a moving background.
   *Go if:* clean transparent edges, 60 fps at 1080p on this PC, it recovers from a lost device, and the self-contained single-file build runs and grows less than 10 MB. *If not:* stop and come back with the numbers before choosing another engine.
2. **3D stage with 3D text and cover objects.** `Glowline/Stage/` (device, renderer, shaders, meshes), `Stage3D.cs`, add buttons and options in today's dock.
   *Check:* limits tested with out-of-range and `NaN` values; a design with no 3D creates no device; captures at 16:9 and 21:9.
3. **3D lyrics.** Letters built in the background and cached per font; the sung word changes color, glow or depth. Falls back to flat lyrics if a line is not ready.
   *Check:* Latin, Japanese, Korean, Chinese and Cyrillic songs; no visible stall on a verse change; page mode and reveal still work in flat mode.
4. **Your own models (`.glb`).** Import, fit to size, replace material, spin.
   *Check:* new hostile-file tests in the style of `GlowSecurityTests.cs` (below).
5. **Director workspace.** The new four-part layout, 3D handles, redo, multi-select, copy/paste style. It replaces today's dock once everything in the dock exists there.
   *Check:* every current option is reachable; keyboard use; window at 1280×720.
6. **Shots.** Triggers, transitions, preview without music.
   *Check:* trigger logic lives in Core with tests for intro, break, no synced lyrics and seeking.
7. **Better designs.** 6 to 8 new built-in designs made with Director, plus a tour and What's new text.
   *Check:* each one captured on light and dark covers, with long and short lines.

Steps 2, 3, 4, 6 and 7 each leave something you can try. We can release after any of them.

## Step 1 result: go

Throwaway app, RTX 3050 Laptop, 1920×1080 at 165 Hz, 4x antialiasing, shadows and glow.

| Check | Result |
|---|---|
| Transparent edges | Largest error 1/255 over black, white and pink; flat WPF text works in front of and behind the stage |
| Speed at 1080p | 60 fps cap: 59.8 fps, 95% of frames within 19.2 ms. App default on this screen (82.5): 82.3 fps, within 13.0 ms. No cap: 165 fps |
| Graphics cost | 0.4 to 0.8 ms per frame; 0.74 ms with 302,764 triangles |
| Processor cost | About 28 to 40% of one core with a cap, against 9 to 16% for the same window without 3D |
| Memory | About 280 MB, against 84 MB without 3D |
| Rebuild the graphics device | 140 ms, identical picture, flat memory over 120 rebuilds |
| Resize | 3.5 ms; memory moves between 425 and 554 MB over 600 resizes with no steady climb |
| Single file | Runs alone, 0.6 MB larger (without the model reader) |

**What step 2 must do because of this**

- **Keep WPF's refresh rhythm.** When nothing changes between two capped frames, WPF sends uneven refresh events and the motion stutters (72 frames over 25 ms in 6 s). A tiny change on every refresh brings that down to 2. The app's `OnFrame` skips frames the same way, so check whether 1.0.2 has this stutter too.
- **Still picture without a graphics card.** Live 3D in software rendering reached 23 fps with a full core. A still drawn by Windows' software device takes about 0.4 s.
- **Resize in steps** while the window is being dragged, to avoid the memory peaks.

**Not tested:** a real driver crash, sleep or Remote Desktop (only a full rebuild was simulated), integrated graphics, two monitors, and display scaling.

## Steps 2 and 5: done together (2026-12-15)

- The Director replaces the old editor: library on the left (Designs, Background, Elements, Text, 3D, Sound), the picture in the middle, the settings of what is selected on the right, the song below.
- 3D stage in the app: text, cover, record and 12 shapes, 6 materials, 5 lights, 5 camera movements, sound reactions. Data in `Stage3D.cs`, engine in `Glowline/Rendering/Stage/`.
- The parts of each song (intro, verses, breaks, ending) decide where an element is shown, so one design fits every song. The timeline is only for loops (see below).
- 3D quality belongs to the computer, not to the design. Automatic is the default: it reads the card, times a hidden test picture once and steps down by itself if the card falls behind while playing.
- Designs with 3D or timed elements are exported as `.glow` schema 2, so 1.0.2 and older refuse them with a clear message. The rest stay in schema 1.
- Measured here (RTX 3050 6GB Laptop, 1920x1080 at 165 Hz): Ultra, 0.6 to 1.4 ms of the card per picture, 82 pictures per second, about half of one processor core for the whole app.
- Not done yet: `.glb` models, shots with transitions, multi-select, new built-in 3D designs. Not tested: integrated graphics, AMD, two monitors, sleep and wake, remote desktop.

## Step 3: 3D lyrics, done (2026-12-15)

- The lyrics are one more object of the stage (only one per design), so they take its materials, light, camera, place, reactions and parts of the song. Time, splitting, rows and places are in `StageLyrics.cs` (Core, with tests); the letters and the moment in `Rendering/Stage/LyricStage.cs`.
- The color crosses each word as it is sung, and the word jumps forward. Songs without word times light the whole line. Four changes of line: slide, tunnel, drum and cut. 1 to 5 lines.
- Letters are made on their own thread, two lines ahead. The flat lyrics step aside only when the solid ones are ready, and come back when the lyrics aren't synced, the 3D quality is a still picture or the card fails.
- Checked with made-up verses in Latin, Cyrillic, Japanese, Chinese, Korean and Arabic (right to left). At double speed: 82 pictures per second, longest wait between two pictures 19 to 31 ms, 0.6 to 1.1 ms of the card.
- Not in 3D: backing vocals, romanized text, translation, page mode, marker and clicking a line to jump to it.

## Own files and loops, done (2026-12-16)

This replaced the clips for each part of the song of the day before: the timeline has nothing to do with the song.

- **Loops.** A flat layer, a 3D object or the camera can have one animation that repeats on a clock of its own (`LoopAnimation.cs`): a length, repeat or back and forth, a start point, and up to 32 keys. A key is an offset from the place of the element, so moving the element moves the whole animation.
- **The timeline** shows only what has a loop, one bar each. Without loops it is not there and the picture takes its room. With a key picked, dragging on the picture, the arrows and the inspector change that key.
- **Own files.** The Files tab imports pictures (as flat layers or on the stage: panel, cut out by their outline, or only the picture) and models (GLB, glTF, OBJ, STL). Dropping files on the picture works too. Every model is read with limits and written again as a plain GLB, also when it comes inside a `.glow`; nothing of the original file is kept.
- **The 3D engine loads only with 3D.** No library of it is in memory until a design has a 3D object, the 3D tab is opened or an imported model needs its first thumbnail. Measured in the Director on an RTX 3050 laptop: about 180 MB without 3D and 455 MB with it. After removing the last object about 400 MB stay until the app is closed, most likely the graphics driver, which Windows does not unload.
- Designs with 3D carry a "3D" mark in the library and in the quick settings.
- Not supported: animations inside models, and models compressed with Draco, Meshopt or Basis (the app says so and asks for another export).

## MCP server for AI apps, done (2026-12-15)

- `Glowline.exe mcp` is a stdio server made with the official C# SDK. It passes every call to the open Glowline through a named pipe of the Windows user. 14 tools, described in `docs/mcp.md`.
- Off by default; the switch, the texts to connect and some ideas are in the AI tab of the Director.
- Values go through the parser of the `.glow` files. What the user had is copied to the library before it is replaced, and locked objects are respected.
- The pictures the AI gets are drawn apart, with a made-up song, so neither the lyrics nor the song leave the computer.

## Its own app, with a 3D view, done (2026-12-16)

- **Two programs, one project.** `-p:Director=true` builds `GlowlineDirector.exe` (its own icon, settings folder and single instance). Glowline plays designs and no longer edits them: its edit buttons save the design if needed and open the Director with it. *Use in Glowline* goes the other way. Both use the library in `%LOCALAPPDATA%\Glowline\visualizers`, and find each other next to themselves or where the other one last ran (`Services/AppPair.cs`).
- **English only.** What only the Director says is in `Strings-director.json`, which is not part of Glowline.
- **3D view.** A free camera over a floor with axes (`Models/StageEditing.cs`, `FullscreenWindow.Viewport.cs`), handles to move, turn and size (`Controls/StageGizmo.cs`), an outline around the selection, and the camera of the design as an object that can be moved. The keys are those of Blender: G, R, S, then X, Y or Z and a number; 1, 3, 7, 5, 0 for the views.
- **Fine control.** Arrow keys move in small steps, Shift ten times finer, Ctrl ten times further. Sliders are number bars that can be dragged or typed into.
- **Still.** New 3D objects and the camera have no motion of their own, and nothing moves while editing until *Play motion*. *Remove all 3D motion* clears an older design.

## Limits and safety

- **Shared models are untrusted files.** Only `.glb`, with no links to outside files or addresses, and only an allow-list of extensions. Embedded textures must be PNG or JPG and pass the existing `MediaValidator`. Every size and index is checked before anything reaches the graphics card.
- **Starting caps:** 24 objects, 6 models, 20 MB per model, 300,000 triangles per design, textures up to 2048 px. Tune after step 4.
- **Performance:** the stage follows the FPS limit, stops when hidden, lowers its own resolution when frames run late, and draws a still picture in low-resource mode, software rendering or with reduced motion.

## Risks and how to go back

- *3D is slow on weak PCs* → automatic quality and still mode; test on a PC with integrated graphics before any release.
- *Graphics device lost (sleep, driver update, Remote Desktop)* → rebuild the device; show the flat design meanwhile.
- *The job is big* → it ships in steps; everything is on its own branch and `main` stays as it is until you say so.

## Not included

Skeletal animation inside models, video export, per-song timelines, the Android app, the OBS overlay and an online design store.

## Defaults I will use unless you say otherwise

1. **Director replaces the current editor** (one editor, same designs) instead of being a second mode.
2. **3D lyrics come before model import**, because lyrics are what the app is about.
3. **The OBS overlay stays flat** for now.
