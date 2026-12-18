# Aura: Windows rebuild kit

This folder has everything needed to rebuild **Aura**, a music visualizer with synced lyrics and a screen glow, as a native Windows app. The finished Mac version is the reference.

```
START_HERE.md        this file
PORTING_GUIDE.md     the full spec: Windows tech for each part, exact numbers, bugs to avoid, build order, tests
mac-source/          the complete Mac app (Swift + Metal shaders): the reference for every detail
reference/           pictures of the Mac app: every visualizer, glow style, lyric style, font and page
```

## What you need on the PC

- **Windows 10 (22H2) or 11.**
- **Visual Studio 2022** (Community is free), with these workloads:
  - *.NET desktop development*;
  - *Windows application development* (WinUI / Windows App SDK).

  Or the .NET 8 SDK plus the Windows App SDK if you'd rather use only the command line.
- **Claude Code** (in a terminal, or the desktop app's Code tab) opened in this folder.

## How to start

1. Unzip this folder somewhere simple, e.g. `C:\Users\<you>\Projects\Aura-Windows-Kit`.
2. Open Claude Code in that folder.
3. Paste this prompt:

> Read START_HERE.md and PORTING_GUIDE.md fully, then look at the pictures in reference/ and the Mac source in mac-source/.
> Build Aura as a native Windows app that looks and behaves exactly like the Mac version, using the stack in PORTING_GUIDE.md §2 (C# / .NET 8, WinUI 3, Direct3D 11 + HLSL via Vortice, Win2D, SMTC, WASAPI loopback, NAudio).
> Put the new app in a new folder `windows/` next to mac-source/, and don't change mac-source/ or reference/.
> Follow the build order in §13. After each step, build and run it and check it against the reference pictures and the behaviour described, before moving on.
> Build the protections in §8 (artwork and lyrics reconciliation, timing, performance) in from the start.
> Write the tests in §14 and keep them passing. Tests must never change my real system volume.
> When it's all working, make a self-contained release build and an installer, and tell me where they are.

It's a big job. Claude will work through it step by step, building and testing as it goes. If it stops partway, say "continue from where you left off". The guide's build order lets it pick up again.

## Tips

- Play something (Spotify, or YouTube Music in Chrome or Edge) while it builds and tests, so it can see real data.
- To check the visuals, ask Claude to render each mode to a picture and compare it with `reference/visuals/`.
- Lyrics come from the free LRCLIB service (lrclib.net), so it needs internet access for those.
