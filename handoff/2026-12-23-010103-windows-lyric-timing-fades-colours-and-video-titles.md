# Windows now has the Mac's lyric timing, fades, colours and video titles (not the music video)

## What changed
Brought over from `2026-12-23-002046-mac-everything-since-the-first-upload.md`: truer cover colours, dissolving song changes, word-by-word lyrics that follow the singer, auto-sync, per-song nudges, word-tagged LRC files, and lyrics for music videos in a browser. **The music video in the visualizer and its live colours are not done.**

## How it works
- `windows/Aura/Lyrics/LyricTiming.cs` and `Audio/VocalTracker.cs` are ports of the Mac files with the same numbers. The unused onset-peak code was left out. `LyricTimeline` takes its `VocalTracker` as a parameter so tests can run songs in parallel.
- `UI/LitText.cs` draws a line with its words lit; the lyrics panel and floating lyrics share it. `UI/StageLyrics.cs` is the full `KineticPainter`, without the per-word blur (WPF can't blur single words cheaply).
- `UI/ArtFade.cs` drives the cover, backdrop and reflection dissolves. The shader gets the previous cover as a second texture.
- `Players/VideoTitle.cs` reads song and artist from a video's title. Windows doesn't say which site a tab is on: with an album it is treated as YouTube Music, otherwise as a video. It is labelled YouTube only for "- Topic" and VEVO channels.

## What failed
- **Music video:** the Windows media controls give a title but no video address, so there is nothing to load into a player. It would need a browser extension, the YouTube Data API (the owner's own key) to search by title, or similar. The owner has to choose.
- A gradient opacity mask on the lyrics panel stretched over the whole lyrics column and dimmed everything; it needs absolute coordinates.

## For the other app
Two things to look at on the Mac, found by reading the code and not confirmed there:
- `StageLyricsFade.update`: when the next song's lyrics take a moment to load, lyrics go to nil and then to the new song. The second change resets `changedAt` while `previous` is still the old song, so the old lyrics should flash back at full strength. Windows times leaving and arriving separately.
- `--synctest` uses unseeded random songs, and results vary a lot by song. With the same algorithm over 18 fixed songs on Windows, 15.7% of words were early overall (9–21% per song, limit 17%), and auto-sync was within 0.12 s on 16 of 18 (the others 0.15 s off). Windows runs fixed songs and judges those two limits over all of them: early words ≤ 17%, median sync error < 0.12 s and none over 0.25 s.

## Checked
Release build; `--selftest`, `--synctest`, `--stress` (no exceptions); captures of a song change, all six stage styles and floating lyrics. Auto-sync through the real local player found 1.64 s for a true 1.70 s.
Not checked: a real song with a real singer, a live browser video, and audio captured from other apps (system audio).
