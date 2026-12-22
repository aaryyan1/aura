# Aura

A Mac music companion with reactive visuals: a glowing screen edge, a full-screen visualizer, synced lyrics and a built-in player. Written from scratch in Swift, SwiftUI and Metal.

## Build and run

Needs macOS 14.2 or later and the Xcode Command Line Tools. Full Xcode is not required.

```bash
./build.sh
open build/Aura.app
```

Copy `build/Aura.app` to `/Applications` if you like.

### Sharing a download

```bash
./build.sh --universal
./scripts/make_dmg.sh
```

This makes `dist/Aura-<version>.dmg`, which runs on Apple silicon and Intel Macs (macOS 14.2+). It holds the app, an Applications shortcut, and "How to open Aura.txt". The app is signed ad hoc, not with a paid Apple Developer ID, so on first launch people must allow it once:
- macOS 15 and later: System Settings › Privacy & Security › Open Anyway.
- macOS 14: right-click › Open.

The text file walks them through it.

### Windows

The Windows app is in `../windows/`. `../docs/PORTING_GUIDE.md` explains how each part maps across.

## Features

- **Music sources:** Apple Music, Spotify, YouTube Music (in Safari, Chrome, Arc, Brave, Edge or Vivaldi, or the open-source th-ch desktop app), YouTube videos in a browser, plus Aura's own player for local files.
- **Screen-edge glow:** 12 styles, all in album colours: Plasma, Neon, Spectrum, Aurora, Ember, Pulse, Starlight, Velvet, Lava, Halo, Comets and Smoke. The glow follows the notch and never paints darkness over your desktop.
- **Visualizer:** 13 modes, every one built from the album art itself. **Glass Orb 3D** is a crystal sphere refracting the cover. **Ripples** puts the cover under water, **Shards** breaks it into glass pieces, and in **Drift** copies of the cover float past with depth of field. The rest: Cover, Infinite Zoom, Kaleidoscope, Galaxy, Nebula, Tunnel, Liquid, Warp and Hyperspace. The control bar opens a gallery with live previews of your cover, and sets visualizer speed separately from glow speed. Full screen with ⇧⌘F, where V / ⇧V switch modes.
- **Lyrics over the visuals:** 6 styles: Classic, Scatter, Pop, Depth 3D, Float and Wave (a swell of light rolls through each word as it's sung). There are 11 fonts (SF Rounded, SF Pro, New York, Avenir Next, Futura, Condensed, Didot, Optima, Bodoni, SF Mono and Script), plus size and timing in 0.1 s steps.
- **Album art:**
  - **Motion:** floats gently, tilts toward the mouse with a moving light sheen, slowly zooms and drifts, and bumps on the beat with a spring that overshoots slightly and settles.
  - **Vinyl and reflection:** a vinyl record slides out from behind the sleeve and spins up and down like a real turntable, above a mirrored reflection.
  - **Track changes:** the cover flips over in 3D.
- **3D star dust:** a perspective star field drifts toward you, and every beat bursts sparks with motion trails out of the cover. Every fourth beat also sends out a shockwave ring.
- **Lyrics:** synced lyrics in a column that glides to the current line. Words light up as they are sung (or the whole line, if you prefer), timed to the singer's voice, and hovering unblurs every line so you can browse. Click a line to jump to it and nudge the timing if needed. Lyrics can also float over the desktop (⇧⌘L). They come from LRCLIB or from an `.lrc` file next to a local song.
- **Music video:** for a YouTube video, the visualizer plays the video itself and the colours follow it.
- **Local player:** drag and drop files or folders, shuffle and repeat, media keys and Control Center, embedded or folder artwork.
- **Audio reaction:** analyses your Mac's audio output (FFT, bass, mid and treble bands, beat detection). If there's no signal, it falls back to a gentle simulated pulse.

## Full-screen visualizer

⇧⌘F (or the ⤢ button) fades it in over the whole screen on the desktop you are on, even on top of another app in full screen, with the menu bar and Dock hidden. It stays on that desktop: a three-finger swipe takes you to your other desktops and leaves the visualizer where it was. The controls, track card and cursor fade out after a couple of seconds without movement and return when you move the mouse.

| Key | Action |
|---|---|
| Space | Play / pause (anywhere in Aura) |
| ↑ / ↓ | Mac volume up / down (⇧ for finer steps) |
| ← / → tap | Previous / next track |
| ← / → hold | Seek backward / forward, speeding up the longer you hold |
| ⇧← / ⇧→ | Jump 10 seconds |
| V / ⇧V | Next / previous visualizer (full screen) |
| L | Next lyric style (full screen) |
| + / − | Visualizer speed (full screen) |
| H | Show these shortcuts (full screen) |
| Esc or F | Leave full screen |

Arrow keys work in full screen and on the Now Playing and Visualizer pages; in Library and Settings they keep navigating lists.

## Smoothness

Every animation reads audio through `Audio/Motion.swift`, which smooths the raw analyser values with musical attack and release times, spring physics and real frame timing. Motion stays fluid at 60 or 120 Hz and never jumps on a beat.

## Permissions (asked once)

- **Automation:** to read Music, Spotify and your browser.
- **System Audio Recording:** so the visuals react to the beat.

Because the build is signed ad hoc, macOS may ask again after each rebuild.

### YouTube Music

- **In a browser:** turn on *Allow JavaScript from Apple Events* to get artwork, timing, lyrics sync and controls.
  - Chrome, Brave, Edge or Arc: View › Developer.
  - Safari: Settings › Advanced › Show features for web developers, then Develop.

  Without it, Aura only sees the tab title.
- **In the desktop app:** enable the API Server plugin (default port 26538).

## Code layout

| Folder | Contents |
|---|---|
| `Sources/Aura/Core` | Settings, models, the Now Playing hub that polls every source |
| `Sources/Aura/Players` | Apple Music, Spotify, YouTube Music and the local AVAudioEngine player |
| `Sources/Aura/Audio` | FFT analyser and the Core Audio system tap |
| `Sources/Aura/Visuals` | Metal shaders (compiled at runtime), renderer, overlay windows, palette extraction |
| `Sources/Aura/Lyrics` | LRCLIB and `.lrc` parsing |
| `Sources/Aura/UI` | SwiftUI windows, menu bar, settings |

To add a new glow style, add a case to `RimStyle` and a branch in `rimFragment` in `Shaders.swift`. Visualizer modes work the same way, with `VisualizerMode` and `vizFragment`.
