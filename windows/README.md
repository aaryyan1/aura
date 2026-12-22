# Aura for Windows

This is a native port of the Mac app (`../mac`), written in C# on .NET 8 and WPF, with Direct3D 11 for the visuals. It targets Windows 10 version 2004 (build 19041) and later.

## Build

```powershell
dotnet build -c Release          # from this folder
dotnet run --project Aura -c Release
```

Visual Studio 2022 or Rider can open `Aura.sln` directly. NuGet restores Vortice (Direct3D 11/9, DXGI, DirectComposition, D3DCompiler), NAudio 2.2.1 and TagLibSharp automatically.

## How it maps to the Mac app

| Mac | Windows |
|---|---|
| SwiftUI windows and views | WPF, written in code (`UI/`) |
| Metal shaders (`Shaders.metal`) | HLSL (`Visuals/Shaders.hlsl`), a line-by-line translation |
| `MTKView` in the window | D3D11 renders into a shared texture → D3D9Ex → WPF `D3DImage` (`Visuals/VisualizerView.cs`), so WPF lyrics and controls can draw on top |
| Click-through glow `NSPanel`s | One layered, transparent, topmost window per monitor, drawn with a DirectComposition swap chain (`Visuals/Overlays.cs`) |
| Core Audio process tap | WASAPI loopback capture (`Audio/SystemAudio.cs`) |
| AppleScript / MediaRemote players | Windows media controls (SMTC) and the th-ch YouTube Music API (`Players/`) |
| `AVAudioEngine` player | NAudio + TagLib (`Players/LocalPlayer.cs`) |
| Menu bar extra | Tray icon (`UI/Tray.cs`) |

Lyrics light up word by word (`Lyrics/LyricTiming.cs`), following the singer's voice heard by `Audio/VocalTracker.cs`, which also measures how far a lyrics file is off (auto-sync). In full screen, W switches words/lines and `[` `]` nudge the sync.

**Not ported yet:** the Mac's music video in the visualizer and its live colours (settings `musicVideo`, `videoColors`). The Mac asks the browser for the video's address; the Windows media controls only give a title.

The rest of `Core/`, `Audio/` (FFT, bands, beat detection, springs), `Lyrics/` and `Visuals/Palette.cs` are straight ports, and they keep the Mac's settings keys and defaults.

## Shaders

Compiling the visualizer shader takes about 80 seconds, so the app ships precompiled bytecode in `Aura/Visuals/Compiled/`, along with a hash of the HLSL source. If you edit `Shaders.hlsl`, the app sees the hash has changed and compiles on first run (and caches the result in `%LOCALAPPDATA%\Aura\shaders`). To refresh the shipped copies, run:

```powershell
dotnet build
.\Aura\bin\Debug\net8.0-windows10.0.19041.0\Aura.exe --compile-shaders Aura\Visuals\Compiled
dotnet build
```

## Developer switches

| Argument | Effect |
|---|---|
| `--demo [cover.jpg]` | Plays a fake song with lyrics, with no players needed |
| `--screenshot <dir or file.png> [--page NowPlaying\|Library\|Visualizer\|Glow\|Sources]` | Captures each page, then quits |
| `--stills <dir>` | Renders every visualizer mode to PNG off-screen |
| `--fullscreen` | Opens the full-screen visualizer at start |
| `--screenshot <file.png> --page fullscreen` | Opens the full-screen visualizer and captures it |
| `--stress` | Drives every page, control, mode and setting hard, then writes frame timing, leaks and errors to `stress.txt` |
| `--selftest` | Checks LRC parsing (word tags too), video titles, title cleanup and cover colours, and writes `%LOCALAPPDATA%\Aura\selftest.txt` |
| `--synctest [song number]` | Runs word timing and auto-sync on six synthetic songs with a known singer (about a minute), and writes `synctest.txt` |
| `--synth-song <dir>` | Writes one of those songs as a near-silent WAV with an `.lrc` that is 1.7 s late, for trying auto-sync in the real player |
| `--transition <dir>` | Changes from one mock song to another and captures the change on the home page and in full screen |
| `--compile-shaders <dir>` | Writes the precompiled shaders |
| `<files or folders>` | Adds them to the library and plays the first ("Open with Aura") |

Logs go to `%LOCALAPPDATA%\Aura\aura.log`. Set `AURA_HOME` to another folder to keep test runs away from your real settings and library:

```powershell
$env:AURA_HOME = "$env:TEMP\aura-test"; .\Aura\bin\Debug\net8.0-windows10.0.19041.0\Aura.exe song.mp3 --stress
```
