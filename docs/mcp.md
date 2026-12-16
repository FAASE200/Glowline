# Create visualizers with AI (MCP)

Glowline Director, the app where the designs of Glowline are made, has its own [MCP](https://modelcontextprotocol.io/) server. With it, an AI app on your computer (Claude, Cursor and others) can build a visualizer for you, look at it, and correct it, while you watch it. Everything it makes can be changed by hand afterwards.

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

3. Keep Glowline Director open and ask, for example: *"In Glowline, make me a neon visualizer with the song title in big letters and soft lights floating behind the lyrics."*

If you move GlowlineDirector.exe to another folder, connect it again.

## Tools

| Tool | What it does |
|---|---|
| `glowline_guide` | Explains a design to the AI: coordinates, parts of the song, limits and advice |
| `get_design` | Reads the visualizer on the screen |
| `new_design` | Starts an empty one |
| `set_background` | A color, a gradient, or the cover of the song |
| `set_lyrics` | Place, size, font and color of the lyrics |
| `add_elements`, `update_elements`, `remove_elements` | Texts, the cover, shapes, your pictures, spectrums, the progress of the song and particles, with gradients, patterns, outlines, curved text, filters, colors taken from the cover, looping animations with keyframes and reactions to the sound |
| `preview` | Draws up to 4 moments of a part of the song and returns the pictures |
| `undo` | Goes back one change |
| `save_design`, `list_designs`, `use_design` | Your library |

## Safety

- **Nothing on the network.** The AI app starts `GlowlineDirector.exe mcp`, which talks to the open Director through a named pipe that only your Windows user can use.
- **What the AI receives:** your current design, the names of your saved designs and of the pictures you imported, and previews drawn with a made-up song and cover. In those previews your own pictures are replaced by a made-up one. It does not receive your lyrics, the pictures themselves, the song that is playing, or your files. What the AI app does with it depends on that app.
- **What it can change:** only the visualizer and your library of designs. It cannot open files, delete saved designs or change other settings. Every value is checked like the ones of a shared `.glow` file.
- **Your work is kept.** Before an AI app changes a design that is not saved, the Director puts a copy in your library. Elements you have locked cannot be changed, and every change can be undone in the editor.

## For developers

The server is built with the official [C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) and speaks MCP over standard input and output. The code is in `Glowline/Services/Mcp/` (tools, checks and the pipe) and `Glowline/FullscreenWindow.Ai.cs` (what each tool does).
