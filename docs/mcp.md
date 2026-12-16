# Create 3D visualizers with AI (MCP)

Glowline Director, the app where the designs of Glowline are made, has its own [MCP](https://modelcontextprotocol.io/) server. With it, an AI app on your computer (Claude, Cursor and others) can build a 3D visualizer for you, look at it, and correct it, while you watch it. Everything it makes can be changed by hand afterwards.

## Connect

1. Open Glowline Director, go to **Settings → AI** and turn on **Let AI apps edit my visualizer**. It is off until you do.
2. Connect your AI app. The same page has buttons that copy both texts with the right path.

**Claude Code**, in a terminal:

```
claude mcp add --scope user glowline "C:\path\to\GlowlineDirector.exe" mcp
```

**Claude Desktop, Cursor and others**, in the MCP settings file of the app:

```json
{
  "mcpServers": {
    "glowline": {
      "command": "C:\\path\\to\\GlowlineDirector.exe",
      "args": ["mcp"]
    }
  }
}
```

3. Keep Glowline Director open and ask, for example: *"In Glowline, make me a neon 3D visualizer with the song title in big letters and shapes floating behind the lyrics."*

If you move GlowlineDirector.exe to another folder, connect it again.

## Tools

| Tool | What it does |
|---|---|
| `glowline_guide` | Explains the 3D scene to the AI: coordinates, parts of the song, limits and advice |
| `get_design` | Reads the visualizer on the screen |
| `new_design` | Starts an empty one |
| `set_background` | A color, or the cover of the song |
| `set_scene` | Camera, light, glow, and a looping animation of the camera |
| `add_objects`, `update_objects`, `remove_objects` | Solid text, shapes, pictures, models and 3D lyrics, with materials, looping animations with keyframes and reactions to the sound |
| `add_model` | Makes a 3D model from the text of an OBJ file that the AI writes |
| `preview` | Draws up to 4 moments of a part of the song and returns the pictures |
| `undo` | Goes back one change |
| `save_design`, `list_designs`, `use_design` | Your library |

## Safety

- **Nothing on the network.** The AI app starts `GlowlineDirector.exe mcp`, which talks to the open Director through a named pipe that only your Windows user can use.
- **What the AI receives:** your current design, the names of your saved designs, and pictures drawn with a made-up song and cover. The 3D models you imported can be seen in those pictures; your own images are replaced by a made-up one. It does not receive your lyrics, the song that is playing, or your files. What the AI app does with it depends on that app.
- **What it can change:** only the visualizer and your library of designs. It cannot open files, delete saved designs or change other settings. Every value is checked like the ones of a shared `.glow` file.
- **Your work is kept.** Before an AI app changes a design that is not saved, the Director puts a copy in your library. Objects you have locked cannot be changed, and every change can be undone in the editor.

## For developers

The server is built with the official [C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) and speaks MCP over standard input and output. The code is in `Glowline/Services/Mcp/` (tools, checks and the pipe) and `Glowline/FullscreenWindow.Ai.cs` (what each tool does).
