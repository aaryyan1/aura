# Aura for Windows: porting guide

> **In this repo:** the live Mac source is `mac/` and the pictures are in `docs/reference/`. This guide describes the Mac app as of Dec 21, 2026. Later changes are in the notes in `handoff/`, which win where they differ.

This guide covers how to rebuild **Aura**, a music visualizer for macOS, as a native Windows 10/11 app that looks and behaves the same.

The Mac app is complete and tested. Its full source is in `../mac/`. This guide explains:
- what each part does;
- what to use on Windows instead;
- the exact numbers behind the look and feel;
- the bugs already fixed on the Mac, so the Windows version doesn't repeat them.

Read this guide fully before writing code. Then use `../mac/` as the reference for every detail that isn't here, and the pictures in `reference/` to check the result.

---

## 1. What Aura is

Aura watches whatever music is playing on the computer: YouTube Music in a browser or desktop app, Spotify, Apple Music, or its own local-file player. From that it produces:

| Feature | What it is |
|---|---|
| **Now Playing page** | The album cover on a 3D-tilting card with a vinyl record sliding out behind it. The background is blurred, drifting and tinted with the cover's colours, with star dust. Title and artist, a progress bar and transport buttons sit below. To the right, synced lyrics with a karaoke-style highlight. |
| **Visualizer** | 13 GPU-shader scenes built from the album art (Glass Orb 3D, Ripples, Shards, Drift, Cover, Infinite Zoom, Kaleidoscope, Galaxy, Nebula, Tunnel, Liquid, Warp, Hyperspace). They react to the beat of the actual audio. Shown on a page in the main window or full screen. |
| **Stage lyrics** | Lyrics drawn over the visualizer, in 6 animated styles (Classic, Scatter, Pop, Depth 3D, Float, Wave) and 11 fonts. |
| **Screen glow** | A click-through glowing border around the edges of every monitor, in 12 styles, coloured from the album art and pulsing with the music. |
| **Floating lyrics** | A click-through karaoke line floating over the desktop, at the top or bottom of the screen. |
| **Library / local player** | Plays local audio files, with shuffle and repeat. Reads `.lrc` sidecar lyrics. |
| **Tray menu** | A mini player in the menu bar (the system tray on Windows). |

Everything takes its colours from the current album cover. Colour changes and visualizer switches cross-fade, and nothing ever jumps or stutters.

## 2. Recommended Windows stack

Use this stack unless there's a strong reason not to. It's the most direct match for each Mac piece:

| Mac piece | Windows replacement |
|---|---|
| Swift + SwiftUI app | **C# / .NET 8 + WinUI 3 (Windows App SDK 1.5+)**, unpackaged or MSIX |
| SwiftUI `.ultraThinMaterial`, sidebar material | WinUI **Acrylic** (`DesktopAcrylicBackdrop` / `AcrylicBrush`) and **Mica** for the window |
| Metal shaders (`Visuals/Shaders.swift`, MSL) | **Direct3D 11 + HLSL**, through **Vortice.Windows** (`Vortice.Direct3D11`, `Vortice.D3DCompiler`, `Vortice.DirectComposition`), shown in a WinUI `SwapChainPanel` |
| SwiftUI Canvas (kinetic lyrics, star dust, vinyl) | **Win2D** (`Microsoft.Graphics.Win2D`): `CanvasAnimatedControl` or drawing into the D3D swap chain |
| AppleScript / JavaScript polling of players | **Windows Global System Media Transport Controls (SMTC)**: `Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager` |
| YouTube Music desktop app API (port 26538) | Same HTTP API; the app ("Pear", th-ch/youtube-music) also runs on Windows |
| Core Audio process tap (system audio) | **WASAPI loopback capture** (NAudio `WasapiLoopbackCapture`) |
| vDSP FFT | `System.Numerics` with a hand-written radix-2 FFT, or `MathNet.Numerics` |
| Core Audio volume (↑/↓ keys) | `IAudioEndpointVolume` (NAudio `MMDeviceEnumerator().GetDefaultAudioEndpoint(...).AudioEndpointVolume`) |
| AVAudioEngine local player | NAudio (`AudioFileReader` + `WasapiOut`), feeding samples straight to the analyzer; Media Foundation for m4a/aac |
| `NSPanel` click-through overlays (glow, floating lyrics) | Plain Win32 windows: `WS_EX_LAYERED \| WS_EX_TRANSPARENT \| WS_EX_TOPMOST \| WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE`, rendered with D3D11 + **DirectComposition** and a premultiplied-alpha swap chain (`CreateSwapChainForComposition`) |
| MenuBarExtra | Tray icon (`H.NotifyIcon.WinUI`) opening a small Acrylic flyout window |
| UserDefaults (`@Pref`) | A JSON settings file in `%LOCALAPPDATA%\Aura\settings.json`, same keys and defaults |
| SF Symbols | **Segoe Fluent Icons** (fallback: Segoe MDL2 Assets) |

Why not Electron or a web shell: the screen glow and floating lyrics need transparent, click-through, always-on-top windows that cost almost nothing when idle. SMTC and WASAPI loopback are native APIs. A native stack does all of this with less glue.

One solution, roughly mirroring the Mac folders:

```
Aura.sln
  Aura/                       WinUI 3 app
    App/        App.xaml, MainWindow, tray, keyboard handling
    Core/       NowPlayingCenter, Settings, Models, Http
    Players/    SmtcSource, YouTubeDesktopSource, LocalPlayer
    Audio/      LoopbackCapture, AudioAnalyzer, Motion (springs/envelopes)
    Lyrics/     LyricsService (LRCLIB + .lrc)
    Visuals/    D3DContext, ShaderRenderer, Shaders/*.hlsl, Palette, ArtworkTexture, Overlays
    UI/         Pages and controls (NowPlaying, Library, Visualizer, Glow & Colors, Sources & Lyrics), StageLyrics, Effects
  Aura.Tests/                 unit tests for reconciliation, LRC parsing, palette, key handling
```

## 3. Architecture: how data flows

```
 players ──poll every 1 s (+ events)──► NowPlayingCenter ──► track, isPlaying, position (interpolated),
                                             │                 artwork + palette, lyrics + state
 system audio ─► AudioAnalyzer (60 Hz FFT) ─► Motion (display-rate smoothing) ─► shaders, lyrics, effects
```

- **NowPlayingCenter** (`Core/NowPlayingCenter.swift`) is the heart. It's a singleton with one background poll queue, publishing observable state on the UI thread. Port it almost line for line; most of the bugs fixed on the Mac were here (§8).
- **AudioAnalyzer** (`Audio/AudioAnalyzer.swift`) gives 64 log-spaced bands, bass/mid/treble, level and beat. It runs on its own 60 Hz timer.
- **Motion** (`Audio/Motion.swift`) turns those 60 Hz steps into smooth display-rate values: envelopes, a beat "kick" spring, and a slow "glide". **Every animation reads audio only through Motion.** This is why nothing jitters.
- **ShaderRenderer** (`Visuals/MetalRenderer.swift`) draws one full-screen triangle per frame with the uniforms below. It's used for the visualizer, its dim background version, the screen glow, and the thumbnails in the mode picker.

## 4. Music sources on Windows

### 4.1 SMTC (covers almost everything)

On Windows, Spotify, Chrome, Edge, Brave and Firefox (YouTube Music in a tab), the Apple Music app, Tidal and others all publish to SMTC. One `SmtcSource` replaces the Mac's AppleScript sources:

- **Sessions:** `GlobalSystemMediaTransportControlsSessionManager.RequestAsync()`, then `GetSessions()`. Show each session's `SourceAppUserModelId` as the "detail" label, e.g. "YouTube Music · Chrome" or "Spotify". Map known IDs (`Spotify.exe`, `chrome`, `msedge`, `AppleInc.AppleMusicWin…`) to the `SourceKind` icons. For a browser session, call it YouTube Music when the title/artist came from `music.youtube.com`. If you can't tell, label it with the browser's name.
- **Choosing a session:** use the same rule as the Mac (`pollAll`):
  1. keep the active session while it plays;
  2. otherwise take the one that started playing most recently;
  3. then any session with a track.
- **Metadata:** `TryGetMediaPropertiesAsync()` gives `Title`, `Artist`, `AlbumTitle` and `Thumbnail` (a stream).
- **Timeline:** `GetTimelineProperties()` gives `Position`, `EndTime` and `LastUpdatedTime`. **Position is a snapshot taken at `LastUpdatedTime`**, and many apps update it only every few seconds or only on seek. Estimate the current position as `Position + (now − LastUpdatedTime)` while playing, then run it through the same drift-correction logic as `apply()` on the Mac:
  - a snap threshold of 0.3 s, or 1.1 s for whole-second sources;
  - small drift is eased by 35%.

  Some apps report `EndTime == 0` or never update `Position`. In that case treat the duration as unknown: lyrics show unsynced and the progress bar is hidden. Never invent timing.
- **Events:** subscribe to `MediaPropertiesChanged`, `PlaybackInfoChanged`, `TimelinePropertiesChanged` and `SessionsChanged`, and on each one **poll soon** (0.15 s later), exactly like the Mac does with its distributed notifications. Keep the 1 s timer as a safety net.
- **Controls:** `TryTogglePlayPauseAsync`, `TrySkipNextAsync`, `TrySkipPreviousAsync`, `TryChangePlaybackPositionAsync(ticks)`.
  - Check `PlaybackInfo.Controls.IsPlaybackPositionEnabled` before seeking.
  - If seeking isn't supported, the ←/→ hold-to-seek shows a HUD message "This player can't seek" and does nothing.
- **Track ID:** SMTC has no track ID. Build one from `source|title|artist|album`. This is why artwork and lyrics must be reconciled on every poll (§8.1, §8.2): during a skip, title, artist, album, thumbnail and timeline update at different moments.

### 4.2 YouTube Music desktop app

Port `Players/YouTubeMusicSource.swift`'s `pollDesktop` / `desktopCommand` as they are:
- `GET http://127.0.0.1:{port}/api/v1/song`
- `POST toggle-play`, `next`, `previous`, `seek-to {seconds}`
- optional `Authorization: Bearer <token>`
- 0.5 s timeout

Prefer it over the app's SMTC session when both report the same song: it has exact position and a cover URL.

### 4.3 Local player

Port `Players/LocalPlayer.swift`:
- queue, shuffle, repeat (off/all/one) and history for "previous";
- library paths remembered across launches;
- metadata (title/artist/album/duration/cover) read from tags, e.g. with TagLibSharp;
- "previous" goes back to the start if more than 3 s in.

Feed its samples to the analyzer directly. As on the Mac, local samples win over loopback for 0.3 s after each feed.

The local player also publishes to SMTC through `MediaPlayer` + `SystemMediaTransportControls`, so keyboard media keys work. Exclude Aura's own session from `SmtcSource` so it isn't counted twice.

## 5. Audio analysis (port exactly)

From `Audio/AudioAnalyzer.swift`:
- Ring buffer of the last **2048** mono samples (first channel). Hann window; FFT at **60 Hz** on its own timer thread.
- **64 bands**, log-spaced from **30 Hz to 16 kHz**. Each band takes the **max** bin power, converted to dB.
- **Auto-gain:** `peakDb = max(frameMax, peakDb − 0.15)` each frame. Show `range = 50 / max(0.3, sensitivity)` dB below the peak. `v = clamp01((db − (peak − range)) / range)`, then `v = v² · (0.75 + 0.5·b/64)`.
- **Per-band smoothing:** rise ×0.6, fall ×0.18 per tick.
- **Groups:** bass = mean(bands 0–9), mid = mean(10–39), treble = mean(40–63).
- **Level:** `min(1, rms·4·sensitivity)`, with rise 0.5 and fall 0.1.
- **Beat:** energy in 40–150 Hz bins, compared with the average of the last **43** frames. A beat fires when `energy > avg·1.45` and `energy > 1e-3` and more than **0.28 s** has passed since the last beat. `beat` decays ×0.88 per tick.
- **Synthetic "breathing" when there's no live audio** (no samples for 0.5 s, or silence for 1.5 s): copy `synthesize()`. The visuals keep moving gently, at about 120 bpm while the player says it's playing.

From `Audio/Motion.swift`, sampled once per rendered frame with the real `dt`, capped at 1/20 s:
- **Envelopes** `approach(current, target, dt, rise, fall)` with `k = 1 − exp(−dt/τ)`:
  - bass 0.07/0.32;
  - mid 0.08/0.35;
  - treble 0.05/0.25;
  - level 0.08/0.4;
  - each band 0.045/0.22;
  - glide (mean of bass and level) 0.9/1.6.
- **Kick spring:** stiffness 170, damping 11, sub-stepped at 240 Hz. On each new beat, `kick(4.2 · (0.55 + 0.45·min(1, bass·1.6)))`.
- **Pulse:** target jumps to the beat strength and decays with fall 0.18. Pulse follows it with rise 0.035 and fall 0.38.

**System audio on Windows:** use `WasapiLoopbackCapture` on the default render device. Restart it when the default device changes (`IMMNotificationClient.OnDefaultDeviceChanged`), the same as the Mac's device-change listener. No permission prompt is needed. A settings toggle "React to system audio" turns it on or off; that's `audioReactive`.

## 6. Rendering

### 6.1 Shaders: translate MSL to HLSL

`Visuals/Shaders.swift` holds all of the shader code as one MSL string. It has two fragment entry points:
- `rimFragment`: the screen glow, switching on `u.style`, which is a `RimStyle` raw value.
- `vizFragment`: the visualizer, switching on `u.style`, which is a `VisualizerMode` raw value.

Both are drawn with one full-screen triangle. Translate them to HLSL `ps_5_0` with **no visual changes**:

| MSL | HLSL |
|---|---|
| `float2/3/4`, `float2x2` | same |
| `fract` | `frac` |
| `mix` | `lerp` |
| `fmod` | `fmod` (same sign rules as MSL; don't "fix" it to GLSL `mod`) |
| `atan2(y, x)` | `atan2(y, x)` |
| `x * M` (row-vector times matrix) | `mul(x, M)`, and **check the operand order for each one** |
| `tex.sample(s, uv, level(l))` | `tex.SampleLevel(s, uv, l)` |
| `constant Uniforms& u [[buffer(0)]]` | `cbuffer U : register(b0)` |
| `constant float* bands [[buffer(1)]]` | `cbuffer Bands : register(b1) { float4 bands4[16]; }`, read as `bands4[i>>2][i&3]` |
| `texture2d<float> art [[texture(0)]]` | `Texture2D art : register(t0)` |
| `artSampler` (linear, linear mip, mirrored repeat, aniso 8) | `SamplerState` with `D3D11_FILTER_ANISOTROPIC`, `MaxAnisotropy 8`, `ADDRESS_MIRROR` |

- **The cover texture needs a full mip chain.** Shaders blur by sampling higher mip levels; this is the "cheap blur". Upload with `GenerateMips`.
- **Coordinates:** the Mac vertex shader flips `uv.y` so `uv(0,0)` is the top-left. D3D's `SV_Position` is already top-left. Keep `uv` identical: same full-screen triangle, same flip. **Compare with `reference/visuals/` to confirm nothing is upside down or mirrored.**
- **Uniforms layout** (`ShaderUniforms` in `MetalRenderer.swift`), in this order:
  - `float2 resolution, float time, bass, mid, treble, level, beat`
  - `float4 color1, color2, color3`
  - `float thickness, intensity, cornerRadius, notchWidth, notchHeight, speed`
  - `int style, colorMode`
  - `float beatAge, hasArt, kick, playing`

  The float4s fall on 16-byte boundaries already. Pad the cbuffer to a multiple of 16 bytes, and add a C# `[StructLayout(LayoutKind.Sequential)]` struct with a size assert.
- Compile at build time (`fxc`/`dxc`), or at runtime with `D3DCompile` the way the Mac does. Either is fine, but **fail loudly with the compiler message** if a shader doesn't compile.

### 6.2 The render loop (port `ShaderRenderer.draw`)

- **Pacing:** drive frames from the display: `CompositionTarget.Rendering` for the SwapChainPanel, or a `DXGI` `WaitForVBlank` thread for the overlays. **Never use a plain timer.** The Mac needed a dedicated display-link-driven view (`DrivenMTKView`) to stop stalls.
- **Time:** `time += dt · speed · (0.75 + glide·0.45)`, with `dt` capped at 0.1 s. Time only moves forward smoothly; **audio never jolts time.**
- **Colours:** ease toward the palette with `k = 1 − exp(−dt/0.7)`. Custom colours replace the palette when `colorMode == custom`.
- **`playing`:** eases to 1 or 0 with rise 0.9 and fall 1.2.
- **Mode switch:** dip through black. Fade out over 0.28 s, swap, fade in over 0.45 s, with smoothstep easing on `intensity`.
- **Dynamic resolution:** measure GPU time with D3D11 timestamp queries. The budget is 18% of a frame for the full visualizer and 6% for the dim background. Check twice a second:
  - **over budget** (more than 1.15× the budget): `scale *= max(0.8, sqrt(budget/gpu))`, never below 0.65;
  - **under budget** (less than 0.6× the budget): `scale *= 1.08`, up to 1;
  - quantise drawable sizes to multiples of 16 px.

  Maximum pixel scale per mode:
  - soft modes (Nebula, Galaxy, Liquid, Drift): 1.0×;
  - Tunnel, Warp, Hyperspace: 1.2×;
  - everything else: 1.5×.

  The background version runs at half that.
- **Hidden or covered windows draw nothing:**
  - Minimised: `IsIconic`.
  - Hidden.
  - Fully covered: use `DwmGetWindowAttribute(DWMWA_CLOAKED)` for other virtual desktops, plus a visibility check.
  - The session is locked or the monitor is off: `WTS_SESSION_LOCK`, or `GUID_CONSOLE_DISPLAY_STATE` via `RegisterPowerSettingNotification`.

  In those states, tick at 4 fps and render nothing.
- **Screen glow:**
  - fades in over 0.6 s and out over 0.9 s when "only while playing" is on;
  - drops to 10 fps when fully faded;
  - crisp styles (Neon, Spectrum, Comets, Starlight) render at full DPI, soft styles at 1×.
  - Windows screens have no notch, so pass `notchWidth = notchHeight = 0`.
  - Corner radius: 0, or 8 px on Windows 11 laptops if you can detect a built-in panel.

### 6.3 Overlays (screen glow and floating lyrics)

- One overlay window per monitor (`EnumDisplayMonitors`), sized to the **full monitor rect**, including over the taskbar. Rebuild on `WM_DISPLAYCHANGE` and DPI changes.
- The window is click-through and never takes focus. It stays out of Alt+Tab (`WS_EX_TOOLWINDOW`) and above normal windows (`HWND_TOPMOST`). Re-assert topmost when the shell raises the taskbar.
- Render with a **DirectComposition** visual and a premultiplied-alpha swap chain. A layered window with `UpdateLayeredWindow` is too slow at 60 fps on 4K.
- **Floating lyrics:**
  - centred on the primary monitor's work area, 40 px above the bottom or 30 px below the top;
  - width `min(workWidth − 80, 1400)`, height `fontSize · 4.2`;
  - drawn with Win2D into its own composition swap chain.

### 6.4 Full-screen visualizer

The Mac version is a **borderless window covering the current screen, on the current desktop**. It is deliberately not a separate full-screen Space, because macOS kept sliding away from that.

On Windows:
- a `WS_POPUP` window sized to the monitor it's opened on;
- not exclusive fullscreen;
- the taskbar hides itself for a full-monitor foreground window;
- it stays on the current virtual desktop by default;
- it fades in over 0.35 s and out over 0.25 s (window opacity or a composition animation).

Behaviour to copy from `UI/LyricsViews.swift` (`FullscreenVisualizerView`) and `UI/Immersive.swift`:
- **Controls auto-hide:**
  - start hidden, but show for 4 s on open;
  - mouse movement or a key press shows them for 2.4 s;
  - while a popover/menu is open they stay up;
  - the hide deadline only ever moves later, never earlier;
  - the cursor hides with them.
- **A centred HUD toast** confirms every keyboard action (§7).
- When it opens, an "announce" card shows the track for a few seconds.
- `Esc` or `F` closes it. Closing must be safe at any moment, even mid-fade.

## 7. Keyboard (port `PlaybackKeys` in `UI/Immersive.swift` exactly)

| Key | Action | Where |
|---|---|---|
| Space | Play/pause; key auto-repeat ignored | Everywhere in Aura, except while typing in a text box |
| ↑ / ↓ | **System** volume ±1/16, snapped to the step; ⇧ gives ±1/64 | Full screen, Now Playing page, Visualizer page |
| ← / → tap (< 0.32 s) | Previous / next track | Same as above |
| ← / → hold (≥ 0.32 s) | Seek: 8× real time, 20× after 1.5 s, 45× after 4 s. Update the shown position at 30 Hz; send a seek to the player every 0.2 s and a final one on release | Same as above |
| ⇧← / ⇧→ | Jump ∓10 s | Same as above |
| V / ⇧V | Next / previous visualizer | Full screen |
| L | Next lyric style | Full screen |
| + / − | Visualizer speed ±0.1 (0.2–2.5) | Full screen |
| H | Show the shortcut list (HUD, 3 s) | Full screen |
| Esc or F | Leave full screen | Full screen |
| Ctrl+P / Ctrl+→ / Ctrl+← | Play/pause / next / previous | App menu (Mac: ⌘) |
| Ctrl+Shift+F / G / L | Full screen / screen glow / floating lyrics | App menu (Mac: ⌘⇧) |
| Ctrl+O | Open files | App menu |

Implementation notes:
- Ignore key-repeat events for ←/→. The hold timer decides tap versus seek.
- Cancel a seek in progress if the window loses focus (`WM_ACTIVATE` inactive), because the key-up may never arrive.
- **HUD:**
  - Volume: a speaker glyph that changes with the level, "Volume 63%", and a 200×6 level bar.
  - Seek: "2:14 / 3:40" with a position bar.
  - Messages in the same group update in place instead of stacking.
  - Each stays up for 1.3 s by default.
  - If the output device has no settable volume, show "This output's volume can't be changed here".
- Arrows are off in Library and Settings, where they navigate lists.

## 8. Bugs already fixed on the Mac: build these in from the start

### 8.1 Wrong album cover after skipping (everywhere, worst when going back)
Players report the new title before the new cover, and often hand out the **previous** cover for a moment. SMTC thumbnails are notorious for this. The fix (`updateArtwork` in `NowPlayingCenter.swift`):
- **Reconcile on every poll, not once per track change.** Key each wanted cover by `source|coverURL`, or `source|trackID` when there's no URL.
- Cache 40 covers (LRU). Show a cached one instantly.
- If a freshly fetched cover is **byte-identical to the cover currently shown** and the album differs, it's stale: retry. After 4 failures, accept it.
- Sources without a cover URL (every SMTC thumbnail) are **re-fetched at 0.8, 2 and 4 s** after first being shown. A cached revisit is re-checked at 0.8 and 2 s.
- After 4 failed fetches, show the placeholder rather than another song's art.
- **Never paint a cover onto a different track** than the one it was fetched for. Re-check the current track ID on the UI thread just before publishing.
- Download network covers off the poll thread, so a slow server never delays track updates.

### 8.2 Lyrics for the wrong song after skipping
- **Key lyrics by** `cleanTitle(title).lower | artist.lower | round(duration/4)`, or by `file:path` for local files. Don't key by track ID: title, artist and length change at different moments mid-skip.
- When the key changes: clear the lyrics at once (never leave the previous song's lyrics up) and set the state to *loading*.
- Wait **0.25 s**, then check the key is still current, then fetch.
- **Apply a result only if its key is still the one shown.**
- An empty result waits **0.8 s** before showing "No lyrics found"; the details may still be settling.
- Cache found lyrics by key. Don't trust a cached *not found*.
- After any track change, **poll in a burst** at 0.15, 0.4, 0.8, 1.3 and 2.0 s so everything settles quickly.

### 8.3 Lyric timing feels late or drifts
- Interpolate the position between polls. Treat each poll's position as captured at the **midpoint** of the poll call.
- Snap when the error is over 0.3 s, or over 1.1 s for sources that report whole seconds. Otherwise ease 35% toward the truth. Lyrics must never visibly jump.
- `lyricsTime = position + LyricSync.offset() + 0.08`. The offset is **per song**: a manual nudge (− / + in 0.1 s steps, `[` `]` in full screen) is saved by song key; otherwise an auto-sync estimate from the vocals is used. Ease offset changes over 0.6 s.
- **Timing mode** (`lyricsTiming`: Whole line / Word by word, `W` in full screen). Port `Lyrics/LyricTiming.swift`: words use exact enhanced-LRC `<mm:ss.xx>` tags when present; otherwise a live **syllable aligner** (`LyricTimeline.align`): per line, states = waiting, 3 sub-states + a "held" state per syllable, a 2-stage breath after each word, done. Every 20 ms it updates the probability of each state from the voice level (`VocalTracker.voiceState`) and heard syllable starts (dip-and-rise in the voice's harmonic energy, rejected when overall loudness rose — that's a drum). The aligner's target = the median state, plus 0.3 s look-ahead while mid-syllable. **What's drawn is not the target**: a highlight position `p` chases it with limited acceleration (`glide`: velocity eases toward gap/0.14 s, acceleration ≤ 14×pace, never past the target, never backwards; jumps only after a seek). Each word gets `fill` 0…1 = how far `p` is through it, drawn as a soft-edged per-letter wipe (`litLyricText`), and keeps a fixed `start` once lit so entrance animations don't twitch. Line mode and exact tags also produce `fill`. The Now Playing column scrolls as one block (no per-line delays, which made lines slide over each other) and every line is one view whether current or not (no cross-fading duplicates). It catches up only when the next line is genuinely near. Pace = syllables per second of singing, learned from finished lines. Must cost ~nothing per frame — never rescan audio history in the draw loop.
- **Auto-sync** (`lyricsAutoSync`): port `Audio/VocalTracker.swift` (centre-channel harmonic energy, voice-entrance matching against gapped line starts, contrast gate so instrumentals never sync). Feed it the loopback audio (WASAPI) in stereo. `--synctest` is the reference check.

### 8.3b Song changes
Every cover-driven layer cross-fades: shaders get `prevArt` (texture 1) and `artMix` (1.6 s smoothstep, noise wipe); the cover card and blurred backdrop fade previous→current; lyrics rise in from a blur, and visualizer lyrics cross-fade (0.8 s).

### 8.4 Choppy visuals although the shaders were fast
The cause was the UI layer re-laying out every frame, and hidden windows still animating. On Windows:
- keep per-frame work inside the D3D/Win2D draw;
- don't bind fast-changing values to XAML layout properties;
- stop all animation timers for windows that are minimised, cloaked or hidden (§6.2).

Target 60 fps (or the display rate) with the UI thread mostly idle.

### 8.5 Full screen jumping to another desktop or crashing
- Use a borderless popup window, not a separate full-screen mode.
- Close may be requested during the fade-in: queue it, don't crash.
- Tear down the swap chain only after the window is hidden.

### 8.6 Lyrics overflowing the frame
Every lyric style fits its text inside the frame for every font, size and window size. See `KineticPainter` in `UI/StageLyrics.swift`: it measures first, wraps, then scales down to fit. The `reference/lyrics-and-controls/fit_*.jpg` images are the stress cases: long lines, script and condensed fonts at 1.5× size, at 420×300 and 1280×720. Nothing may cross the red border.

## 9. UI to replicate

Match the screenshots in `reference/app/`. The structure, from `UI/MainView.swift`:

- **Window:** default 1180×760, minimum 820×560, dark theme always. Title bar hidden; caption buttons drawn over the content (WinUI `ExtendsContentIntoTitleBar`).
- **Sidebar** (collapsible, translucent): Now Playing, Library, Visualizer, Glow & Colors, Sources & Lyrics. A mini now-playing tile sits at the bottom.
- **Background:** the album cover, heavily blurred and slowly drifting, tinted by the palette, with film grain and drifting star dust. When background visuals are on, the dim visualizer plays behind at intensity < 0.9.
- **Now Playing:**
  - **Cover card:** rounded 22 px; 3D tilt toward the mouse (springs); slow Ken Burns zoom; a reflection below; the vinyl record slides out and spins while playing; the card bumps on beats. All of these can be toggled.
  - **Below the cover:** title, "artist — album" and a source badge pill ("YouTube Music · Chrome").
  - **Progress bar:** drag to seek; elapsed and remaining time.
  - **Transport:** ⏮ ⏯ ⏭, with a large glowing round play button.
  - **Lyrics panel:** the current line is bright and bold with a karaoke fill; following lines fade and blur. It scrolls smoothly with springs. Footer: "Sync − +0.0s +" and the lyrics source (LRCLIB / .lrc).
  - **Narrow window:** the layout reflows (cover above, lyrics below).
- **Visualizer page:** the visualizer fills the page, with stage lyrics on top. The floating control bar auto-hides and contains:
  - prev/next mode;
  - the mode picker: a gallery of live thumbnails rendered from the shader;
  - a lyrics studio popover: style, font, size;
  - speed (0.2–2.5×);
  - full screen.

  See `reference/lyrics-and-controls/ui_*.jpg`.
- **Glow & Colors:**
  - glow on/off;
  - style grid;
  - thickness, intensity and speed sliders;
  - only while playing;
  - all screens;
  - colour source (Album Art / Custom, with 3 colour pickers);
  - audio reactive;
  - sensitivity;
  - a live audio meter.
- **Sources & Lyrics:**
  - per-source toggles, with detected/active status;
  - YouTube Music desktop port and token;
  - floating lyrics on/off, position and size;
  - lyrics offset.

  The Mac-only hint about "Allow JavaScript from Apple Events" isn't needed on Windows.
- **Tray flyout:** the cover, title, transport, and toggles for glow, floating lyrics and full screen.

Animations use springs, not linear tweens. Match `Effects.swift` and `Components.swift` (`PressScaleStyle`: buttons scale to 0.88 when pressed, spring response 0.25, damping 0.6).

### Fonts
The Mac uses macOS system fonts. Bundle these free (SIL OFL) Google Fonts to get the same character on Windows. Check each one's licence file when you add it.

| Mac font | Windows replacement (bundle it) | Weight |
|---|---|---|
| SF Rounded | Nunito | Black |
| SF Pro | Inter | Black |
| New York | Source Serif 4 | Black |
| Avenir Next | Nunito Sans | Black |
| Futura | Jost | Black |
| Condensed (Helvetica Neue Condensed Black) | Oswald | Bold, scaled 1.12× like the Mac |
| Didot | Playfair Display | Black |
| Optima | Marcellus | Regular (closest look) |
| Bodoni | Bodoni Moda | Black |
| SF Mono | JetBrains Mono | ExtraBold |
| Script (Snell Roundhand) | Great Vibes | Regular, scaled 1.2× |

UI text: Segoe UI Variable. Use tabular figures for times and percentages.

## 10. Settings (keys and defaults: keep them identical)

From `Core/AppSettings.swift`:

| Setting | Default |
|---|---|
| `rimEnabled` | true |
| `rimStyle` | Plasma (0) |
| `rimThickness` | 60 |
| `rimIntensity` | 0.9 |
| `rimSpeed` | 1.0 |
| `rimOnlyWhenPlaying` | true |
| `rimAllScreens` | true |
| `colorMode` | Album Art (0) |
| custom colours | `#8A5CFF`, `#21D4FD`, `#FF4FA3` |
| `audioReactive` | true |
| `sensitivity` | 1.0 |
| `vizSpeed` | 1.0 |
| `lyricsFont` | Rounded (0) |
| `stageLyricsScale` | 1.0 |
| `stageLyricsStyle` | Depth 3D (4) |
| `visualizerMode` | Glass Orb 3D (13) |
| `backgroundVisuals` | true |
| `artTilt`, `artKenBurns`, `artReflection`, `starDust`, `artVinyl` | all true |
| `floatingLyrics` | false |
| `floatingLyricsPosition` | Bottom |
| `floatingLyricsSize` | 30 |
| `lyricsTiming` | Word by word |
| `lyricsAutoSync` | true |
| Source toggles (`srcAppleMusic`, `srcSpotify`, `srcYouTubeBrowser`, `srcYouTubeDesktop`) | all true |
| `ytDesktopPort` | 26538 |
| `ytDesktopToken` | "" |
| `libraryPaths` | [] |

**Enum raw values are shader IDs. Keep them:**
- **Visualizer modes:** Nebula 0, Tunnel 2, Liquid 3, Warp 4, Hyperspace 5, Kaleidoscope 6, Infinite Zoom 7, Galaxy 8, Cover 9, Glass Orb 3D 13, Drift 14, Shards 15, Ripples 16.
- **Menu order:** Glass Orb, Ripples, Shards, Drift, Cover, Infinite Zoom, Kaleidoscope, Galaxy, Nebula, Tunnel, Liquid, Warp, Hyperspace.
- **Glow styles:** Plasma 0, Neon 1, Spectrum 2, Aurora 3, Ember 5, Pulse 6, Starlight 7, Velvet 8, Lava 9, Halo 10, Comets 11, Smoke 12.
- **Lyric styles:** Off 0, Classic 1, Scatter 2, Pop 3, Depth 3D 4, Float 5, Wave 6.

## 11. Lyrics service

Port `Lyrics/LyricsService.swift` as it is:
1. **Sidecar `.lrc`** next to a local file.
2. **LRCLIB** `GET https://lrclib.net/api/get?track_name&artist_name&album_name&duration`. Use this only when the artist and duration are known.
3. Otherwise **`/api/search`**. Rank results with synced lyrics +100 and −|duration difference|; skip results more than 8 s off.
4. Instrumental tracks show "♪ Instrumental ♪".

Other rules:
- **LRC parsing:** multiple timestamps per line; `mm:ss.xx` or `mm:ss:xx`; empty lines become "♪".
- **`cleanTitle`:** strip `(…)` / `[…]` groups containing official, video, audio, lyric, visualizer/visualiser, mv, hd, 4k, remaster, music video or explicit.
- Send a `User-Agent` like `Aura/1.0 (personal music visualizer)`. **Don't put any personal information in requests.**

## 12. Palette extraction

Port `Visuals/Palette.swift`:
1. Downscale the cover to 32×32 sRGB.
2. Run 6-means k-means, 10 iterations.
3. Score each cluster by `share · (0.55 + 0.6·sat) · (0.25 + bright)`; only clusters with share > 0.09 count.
4. Pick 3 that differ in hue (> 0.06), brightness (> 0.3) or saturation (> 0.25). If the art is nearly one colour, use lighter/darker **shades of the same hue**, never invented hues.
5. Stay faithful: saturation `s < 0.08 ? s : min(1, s·1.12 + 0.02)`, brightness `max(b, 0.72)`. A sand cover must give sand glows, not orange. Effect "hot" colours mix the palette colour toward white, never a fixed warm tone.

The default palette is `#8A5CFF`, `#21D4FD`, `#FF4FA3`.

## 13. Build order

Get each step working and checked before moving on:

1. **Skeleton:** WinUI 3 window with sidebar and pages, dark theme, settings persistence, tray icon.
2. **NowPlayingCenter + SmtcSource:** show the title, artist, cover, position and play state of Spotify and YouTube Music in Chrome/Edge. Port the reconciliation logic (§8) **now**, not later.
3. **Lyrics:** LRCLIB, the lyrics panel and sync.
4. **Audio:** loopback capture, analyzer, Motion. Add the live meter on Glow & Colors to check it.
5. **D3D renderer:** translate the shaders, then the visualizer page and full screen. Compare every mode against `reference/visuals/`.
6. **Overlays:** screen glow and floating lyrics.
7. **Stage lyrics:** all 6 styles and 11 fonts. Compare with `reference/lyrics-and-controls/`.
8. **Now Playing effects:** tilt, vinyl, reflection, Ken Burns, star dust, blurred background.
9. **Keyboard:** ↑↓ volume, ←→ tap/hold, HUD, auto-hide controls.
10. **Local player and library.**
11. **Performance pass and the test list below.**
12. **Packaging:** a self-contained single-folder build plus an installer (Inno Setup or MSIX). Unsigned builds trigger SmartScreen; say so in the README.

## 14. Acceptance tests

The Mac has automated versions of these in `Visuals/PerfProbe.swift` (`--selftest`, `--arttest`, `--lyricstest`, `--keytest`). Write equivalent tests with mock sources. The key ones:

1. **Artwork:** a mock source that switches tracks every 1.5–3 s and serves the **previous** cover for 0.5 s after each switch, forwards and backwards. After each switch settles, the shown cover equals that track's cover. Run it both with URL covers and with "current thumbnail" covers.
2. **Lyrics:** a mock that updates title, artist and duration at staggered times (0–600 ms apart) during skips, with a lyrics provider that answers in 50–900 ms. Two seconds after each switch, the shown lyrics belong to the current song; never another song's.
3. **Keys:**
   - a tap on → calls next exactly once with no seek;
   - a tap on ← calls previous;
   - holding → for 2 s with OS auto-repeat seeks forward by about 16 s, monotonically, and doesn't skip;
   - holding ← seeks backward;
   - ⇧→ is one +10 s seek;
   - V changes the mode.
   - The volume test reads the volume and writes **the same value** back. Don't change the user's volume in tests.
4. **Full screen:**
   - opens on the current monitor and desktop;
   - controls are visible at first, then auto-hide;
   - Esc closes it;
   - opening and closing 20 times quickly (including mid-fade) never crashes;
   - with 14 rapid mode switches, every mode renders.
5. **Performance:** full screen at 1440p and 4K holds the display rate. The UI thread stays mostly idle. Minimised or covered windows use almost no GPU.
6. **Lyric fit:** every style × the script and condensed fonts × 1.5× size × small and large frames stays inside the frame.

## 15. What's in `reference/`

- **`visuals/mode-<id>-<name>.jpg`:** each visualizer mode at 1280×800, at shader time t = 4, 12 and 25 s, with the same album cover. Audio is mid-level (bass 0.45, mid 0.35, treble 0.3, level 0.5, beat 0.35).
- **`visuals/glow-<id>-<name>.jpg`:** each glow style on a 1280×800 screen, at t = 3 and 9 s. The left half is drawn over a light desktop and the right half over a dark one, to show the transparency. These include a 190×34 Mac notch; use 0 on Windows.
- **`visuals/INDEX.md`:** the list of renders.
- **`app/`:** the main window, Now Playing and Visualizer pages, at 1180×760 and 860×600.
- **`lyrics-and-controls/`:**
  - `lyr_<style>_<n>.jpg`: each lyric style at 3 moments;
  - `font_<n>.jpg`: each font, in Wave style;
  - `fit_<style>_<font>_<size>.jpg`: the overflow stress tests;
  - `ui_*.jpg`: the control bar (wide and narrow), lyrics studio, mode gallery and speed panel.

## 16. Scope notes

- **Apple Music on Windows** works through SMTC like any other player. There's no AppleScript, and none is needed.
- **Mac-only features with no Windows equivalent:** the "Allow JavaScript from Apple Events" browser setting (SMTC replaces it) and the notch-aware glow.
- **Keep everything local:** no accounts, no analytics. The only network calls are LRCLIB, cover image URLs, and the local YouTube Music desktop API.
