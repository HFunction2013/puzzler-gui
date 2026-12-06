# puzzler-gui

A cross-platform desktop front-end for **puzzler**, the exact-cover solver for
polyomino and jigsaw-style puzzles. Build a `.pzle` puzzle visually, run the
solver, and flip through every distinct tiling without touching a terminal.

![puzzler-gui solving a four-domino puzzle](docs/screenshot.png)

## Features

- **Board editor** — resize the board, paint playable cells, fill or clear the
  whole board in one click. The board surface is drawn as a crisp grid that
  follows the light or dark theme.
- **Piece editor** — draw each piece cell by cell, rotate it left or right,
  mirror it, trim empty borders, change its count, and override rotation or
  flipping per piece. Every piece type gets its own colour.
- **Real `.pzle` files** — opens the YAML dialect used by puzzler, including the
  `puzzle:` wrapper and the flat `- key: value` form, `rectangle{w,h}` boards and
  ASCII board/shape blocks. Saving writes a canonical, human-readable file.
- **Editor history** — `Ctrl+Z` undoes the last puzzle edit and `Ctrl+Y` or
  `Ctrl+Shift+Z` redoes it. Unsaved work is kept in a private recovery file; if
  the application exits forcibly, the next launch asks whether to restore it.
  Restored work stays marked unsaved until it is explicitly saved.
- **Solver integration** — prefers the native `puzzler` shared library when it
  is present beside the GUI and falls back to the `puzzler` executable otherwise.
  It passes through the solution limit, node limit, time limit, colour seed,
  symmetry-deduplication switch and the compact-JSON (`--compress`) option.
  The UI stays responsive, shows elapsed time, and can cancel a long search.
- **Solution browser** — every distinct solution is rendered on the solution
  canvas with a colour and number per placement, next to a placement list with
  rotation and flip information. First / previous / next / last navigation with
  Home / End and ← / → keys, plus JSON export of the full solver report.
- **Play mode** — the Play tab is the mode: selecting it solves the current
  puzzle and starts a timer that ticks every 0.1 s. Drag pieces straight from
  the piece list onto the board, where each entry shows the remaining copies;
  click a placed piece to send it back, rotate or flip the selected piece
  before or after placing it, and undo or redo with the shared Edit commands
  (the editor and the play board keep separate histories). A hint shows the
  next target placement at reduced opacity while it still fits, and only when
  nothing fits does it offer to send the smallest set of wrongly placed pieces
  back to the list. A random
  connected-partition generator creates a fresh puzzle for the current board,
  choosing between strictly equal, as-even-as-possible and mixed piece sizes,
  and merges shapes that are identical, rotated or mirrored under the puzzle's
  rules into one piece type.
- **Desktop conveniences** — open files by drag and drop or from the command
  line, recent files, Ctrl+N/O/S and Ctrl+Shift+S shortcuts, F5 to solve, Esc to
  cancel, an unsaved-changes prompt for window close and platform logout or
  shutdown, light/dark/system themes, and a settings dialog for locating the
  solver.
- **Localization** — the interface follows the system locale and supports
  English, Simplified Chinese, Traditional Chinese and Japanese; unmatched
  locales fall back to English. The first launch offers a language choice, and
  the preference can be changed in Settings.

## Requirements

- [.NET 8 SDK](https://dotnet.microsoft.com/download) (or the Native AOT
  release archives, which need no .NET runtime installed).
- The **puzzler** solver, either as the native shared library beside the GUI
  or as the command-line fallback. Release archives already bundle a matching
  solver; when building from source, put the shared library or `puzzler`
  (`puzzler.exe` on Windows) next to the application, select it in
  **Settings → Solver**, or put it on `PATH`.

The GUI first loads the native shared library beside the application:
`libpuzzler.so` on Linux, `libpuzzler.dylib` on macOS, and `puzzler.dll` on
Windows. If that library is unavailable, it falls back to the executable in
the path saved in Settings, the `PUZZLER_PATH` environment variable, the
application directory, or `PATH`.

## Build and run

```bash
dotnet build PuzzlerGui.sln -c Release
dotnet test tests/PuzzlerGui.Tests/PuzzlerGui.Tests.csproj
dotnet run --project src/PuzzlerGui
```

Open a puzzle directly:

```bash
dotnet run --project src/PuzzlerGui -- samples/four_dominoes.pzle
```

`PuzzlerGui.sln` opens in Visual Studio, Rider, or VS Code with the C# Dev Kit.
The application project targets `net8.0` and uses Avalonia 11 with compiled
bindings; the test project is a plain xUnit project.

Tests that need a real solver read the `PUZZLER_BIN` environment variable and
are skipped when it is not set:

```bash
PUZZLER_BIN=/path/to/puzzler dotnet test
```

## Releases

Tagged builds (`v*`) publish Native AOT self-contained archives for:

| Platform | Runtime identifier |
| --- | --- |
| Windows x64 | `win-x64` |
| Linux x64 | `linux-x64` |
| macOS Intel | `osx-x64` |
| macOS Apple silicon | `osx-arm64` |

Each archive contains the GUI, the native `puzzler` shared library, the
`puzzler` fallback executable for that platform, and the
sample puzzles. Native AOT removes the JIT and managed runtime deployment, but
the Avalonia/SkiaSharp stack still bundles its native rendering, text shaping,
and Avalonia native libraries, so compressed release archives remain roughly
20 MiB on this stack. Windows x64 also ships an English MSI installer that lets
you choose the install location, create optional Start Menu and Desktop
shortcuts, register `.pzle` files with `puzzler-gui`, and launch the application
after setup by default. Uninstalling the MSI also removes the per-user settings
and recovery data under `%APPDATA%\puzzler-gui`.

- **macOS:** the release archive contains `PuzzlerGui.app`, whose `Info.plist`
  declares the `.pzle` document type; opening a `.pzle` file launches the GUI.
- **Linux:** unpack the archive and run `linux/install-linux.sh` to install the
  desktop entry, MIME type, icon and `puzzler-gui` launcher under
  `~/.local`. This registers `.pzle` files with the GUI in desktop environments
  that follow the FreeDesktop specification.

The GUI release workflow downloads the latest prebuilt solver from the
[HFunction2013/puzzler](https://github.com/HFunction2013/puzzler) release
assets; it does not compile Rust during GUI packaging. `SHA256SUMS.txt` is
attached to every release.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+N` | New puzzle |
| `Ctrl+O` | Open `.pzle` |
| `Ctrl+S` | Save |
| `Ctrl+Shift+S` | Save as |
| `Ctrl+Z` | Undo last edit |
| `Ctrl+Y` / `Ctrl+Shift+Z` | Redo |
| `F5` | Solve |
| `Esc` | Cancel the running search |
| `←` / `→` | Previous / next solution |
| `Home` / `End` | First / last solution |
| `Alt+F` / `Alt+E` / `Alt+S` / `Alt+T` / `Alt+V` / `Alt+H` | Open File / Edit / Solve / Settings / View / Help menu |

## Puzzle format

The solver consumes a small YAML dialect. This repository ships ten examples in
[`samples/`](samples); the minimal shape is:

```yaml
puzzle:
  name: "four dominoes"
  all_use: true
  can_rotate: true
  can_flip: false
  board_shape: rectangle{4,2}
  pieces:
    - id: "domino"
      shape: |
        ##
      count: 4
```

## License

MIT — see [LICENSE](LICENSE).
