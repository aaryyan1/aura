# Mac changes since the first upload: lyric timing, song changes, colours, YouTube videos, music video

The Windows app was ported from the Mac code of Dec 18, 2026. Everything here came after that. `docs/PORTING_GUIDE.md` is updated too (§8.3, §8.3b, §10, §12). Compare with the Windows app first, since some of it may be there already.

Order that makes sense for Windows: colours and song changes (small), then word timing and auto-sync (large), then YouTube titles, then the music video.

## A. Colours stay true to the cover

`Visuals/Palette.swift`, guide §12. The old formula over-saturated and invented extra hues, so a sand cover gave orange glows. The new one stays close to the cover, uses shades of the same hue when the art is nearly one colour, and never mixes in a fixed warm tone. `--palette-test` checks it.

## B. Song changes cross-fade

Guide §8.3b. The shaders take the previous cover too (`prevArt` at texture 1, `artMix`) and blend over 1.6 s with a noise wipe. The cover card and blurred backdrop fade, and the lyrics rise in from a blur. **The HLSL and its precompiled bytecode both need updating.**

## C. Whole line or word by word, synced to the singer

Guide §8.3. New files: `Lyrics/LyricTiming.swift` and `Audio/VocalTracker.swift`. New settings: `lyricsTiming` (default word by word) and `lyricsAutoSync` (default on). The timing offset is now saved per song, replacing the single `lyricsOffset`. The loopback audio must be fed in **stereo**, because the voice is taken from the centre channel. `--synctest` is the reference check. Section 1 below has the final motion numbers; where the guide and section 1 differ, section 1 wins.

## 1. (after C) Word-by-word lyrics are smooth, and each word lights as it starts

- **What changed:** words used to stutter, and a word looked faded until the next one began. Now each word pops to full brightness as it is sung.
- **Where:** `mac/Sources/Aura/Lyrics/LyricTiming.swift` (`glide()`), `UI/LyricsViews.swift`, `UI/StageLyrics.swift`.
- **How:**
  - The shown position glides toward the detected one with limited acceleration; it never jumps. Trail 0.14 s, look-ahead 0.3 s.
  - A word lights with a 0.14 s smoothstep, starting 0.06 s early. Once lit, its start time never changes.
  - Whole-line mode fades in over 0.25 s. Exact word times use a steady wipe.
  - The lyrics column scrolls as one block. The old line-by-line cascade is gone.

## 2. YouTube videos (youtube.com) as a source

- **Where:** `Players/YouTubeMusicSource.swift` (`video: true`), `Lyrics/LyricsService.swift`. Setting `srcYouTubeVideo`, default on.
- **How:**
  - The song and artist are worked out from the video title and channel (`songFromVideo`): "Artist - Song (Official Video)", VEVO and Topic channels, quotes. `--yt-title-test` has the cases.
  - Ads count as paused, on the previous track.
  - Videos run longer than songs, so lyrics up to 150 s shorter than the video are accepted. When they differ by more than 3 s, auto-sync is always on.
- **For Windows:** SMTC already reports browser tabs. The title parsing and the looser lyric matching are what to port.

## 3. The music video plays in the visualizer

- **Where:** `Players/MusicVideo.swift`. Shown on the visualizer page and in full screen only. **The home page keeps the still cover; the owner asked for that.** Setting `musicVideo`, default on.
- **How:** a muted web view opens `https://www.youtube.com/embed/<id>` as the main page with a `Referer` header (without one YouTube gives error 153). Injected CSS hides everything but the video. It follows the browser's position.
- **What failed:**
  - Rounding the corners by masking the view halved the frame rate. Round them with CSS inside the page.
  - Changing the playback speed to stay in sync makes the player rebuffer.
  - Seeking for every small error stutters. Now: seek at once if more than 0.45 s off (at most every 1.2 s); otherwise only if the smoothed error stays above 0.09 s, at most every 6 s.
  - A seek lands late, so aim ahead by a learned amount (start at 0.3 s, keep within 0.03–0.5 s) and learn only from corrections under 1 s.
- **For Windows:** WebView2 is the likely equivalent. It needs the video's ID, which SMTC doesn't give, so work out how to get it first and ask the owner if it needs a browser extension.

## 4. Colours follow the video

- **Where:** `MusicVideo.frame()`, `NowPlayingCenter.setLivePalette`. Setting `videoColors`, default on.
- **How:** a 24×14 sample of the picture makes a live palette that replaces the cover's for the glow, visualizer and lyrics. Near-black frames are skipped, colour slots stay stable, and the renderer eases over 0.7 s.

## Checked

Palette, key, title, self and lyrics tests pass on the Mac. The video ran at about 24 fps within roughly 0.06 s in a test window with a simulated browser tab. Not yet tried with a real Chrome tab.
