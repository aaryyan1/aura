# Aura

A music companion with reactive visuals for **macOS** and **Windows**. It shows a glowing screen edge, a full-screen visualizer, synced lyrics and a built-in player, all coloured from the album art of whatever you're playing.

| | Mac | Windows |
|---|---|---|
| Code | [`mac/`](mac) – Swift, SwiftUI, Metal | [`windows/`](windows) – C#, .NET 8, WPF, Direct3D 11 |
| Download | [`downloads/mac/Aura-1.0.dmg`](downloads/mac/Aura-1.0.dmg) | [`downloads/windows/Aura-1.0.1-win-x64.exe`](downloads/windows/Aura-1.0.1-win-x64.exe) |
| Needs | macOS 14.2+ (Apple silicon or Intel) | Windows 10 (2004+) or Windows 11, 64-bit |

The same builds are attached to the [latest release](../../releases/latest).

![Aura on Windows: Now Playing](docs/screenshots/windows/nowplaying.jpg)

## Download and open

**Windows:** download `Aura-1.0.1-win-x64.exe` and run it. Nothing to install, since it is one self-contained file. The app isn't code-signed, so Windows SmartScreen may say *"Windows protected your PC"*. Click **More info › Run anyway** once.

**Mac:** open `Aura-1.0.dmg` and drag Aura to Applications. The app is signed ad hoc, so on first launch:
- macOS 15 and later: System Settings › Privacy & Security › **Open Anyway**.
- macOS 14: right-click the app › **Open**.

## What it does

- **Follows what you play:** Spotify, Apple Music, YouTube Music (in the browser or the th-ch desktop app) and other media apps, plus its own player for local files.
- **Screen-edge glow:** 12 styles (Plasma, Neon, Spectrum, Aurora, Ember, Pulse, Starlight, Velvet, Lava, Halo, Comets, Smoke), click-through, on every screen.
- **Visualizer:** 13 GPU modes built from the album art: Glass Orb 3D, Ripples, Shards, Drift, Cover, Infinite Zoom, Kaleidoscope, Galaxy, Nebula, Tunnel, Liquid, Warp and Hyperspace. Synced lyrics show over it in 6 styles.
- **Lyrics:** synced lyrics from LRCLIB or `.lrc` files, with karaoke fill, a spring cascade, click-to-seek and timing nudges. They can also float over the desktop.
- **Album art:** a 3D tilting cover, Ken Burns drift, vinyl record, reflection, beat bump, and star dust with beat sparks.
- **Audio reaction:** FFT bands and beat detection from the system output (Core Audio tap on Mac, WASAPI loopback on Windows).

![Full-screen visualizer with lyrics and the track card](docs/screenshots/windows/fullscreen.jpg)

![Visualizer modes](docs/screenshots/windows/visualizer-modes.jpg)

## Repository layout

```
mac/                 Swift package for the Mac app (./build.sh)
windows/             Visual Studio solution for the Windows app
  Aura/              WPF project (Core, Players, Audio, Lyrics, Visuals, UI)
downloads/mac/       Ready-to-run DMG
downloads/windows/   Ready-to-run EXE
docs/                Porting guide, reference renders, screenshots
handoff/             Notes each machine leaves for the other
sync.sh, sync.cmd    Pull, commit and push for either machine
```

## Build from source

**Windows** needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Visual Studio 2022 is optional.

```powershell
cd windows
dotnet build -c Release
dotnet run --project Aura -c Release
```

To build the single-file download:

```powershell
cd windows/Aura
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../publish
```

See [windows/README.md](windows/README.md) for the architecture and developer switches.

**Mac** needs the Xcode Command Line Tools:

```bash
cd mac
./build.sh            # build/Aura.app
./build.sh --universal && ./scripts/make_dmg.sh   # dist/Aura-<version>.dmg
```

## Working on both machines

This one repository holds both apps. Each machine clones it and works in its own folder (`mac/` on the Mac, `windows/` on the PC).

With Claude Code, open the repo folder and work as usual:

- **Starting a session** gets the latest from GitHub and lists what changed on the other machine.
- **Finishing a change** writes a note for the other machine in `handoff/`, then commits and pushes.
- **"Bring over the changes"** builds the other machine's changes into this one's app. Syncing shares the code, but a new feature still has to be ported.

`CLAUDE.md` has the rules Claude follows. By hand:

| | Mac | Windows (PowerShell) |
|---|---|---|
| Get the latest | `./sync.sh start` | `.\sync.cmd start` |
| Save and push | `./sync.sh save "what changed"` | `.\sync.cmd save "what changed"` |

Finish and push on one machine before moving to the other. On Windows this needs [Git for Windows](https://git-scm.com/download/win).

## Keyboard (Windows)

| Key | Action |
|---|---|
| Space | Play / pause |
| ↑ / ↓ | Volume (Shift for finer steps) |
| ← / → tap · hold | Previous / next · seek, faster the longer you hold |
| Shift + ← / → | Jump 10 seconds |
| Ctrl + Shift + F | Full-screen visualizer (V / Shift+V modes, L lyric style, + / − lyric size, H hide controls, Esc to leave) |
| Ctrl + Shift + G | Screen glow on / off |
| Ctrl + Shift + L | Floating lyrics on / off |
| Ctrl + P · Ctrl + ← / → | Play / pause · previous / next |
| Ctrl + O | Add songs |

On Mac the same keys use ⌘ and ⇧⌘ (for example ⇧⌘F for full screen).

## Privacy

Aura only sends a song's title, artist, album and length to [LRCLIB](https://lrclib.net) to find lyrics. Audio is analysed locally and never recorded. Settings stay on your computer (`%LOCALAPPDATA%\Aura` on Windows).

## Credits

The Windows app bundles these fonts so it can match the Mac app's lyric styles and SF Pro Rounded UI: Nunito, Inter, Source Serif 4, Nunito Sans, Jost, Oswald, Playfair Display, Marcellus, Bodoni Moda, JetBrains Mono and Great Vibes. They are all under the SIL Open Font License 1.1, and the licence for each one is next to it in [`windows/Aura/Assets/Fonts`](windows/Aura/Assets/Fonts).
