# Aura for Mac

Swift Package Manager, macOS 14.2+, Command Line Tools only (no Xcode project). `README.md` describes the features and code layout.

- **Build:** `./build.sh` (this Mac) or `./build.sh --universal`. Makes `build/Aura.app`.
- **DMG:** `scripts/make_dmg.sh`, only when the owner asks.
- **Tests**, run on `.build/release/Aura`. Each takes an output file and writes PASS/FAIL lines: `--palette-test`, `--keytest`, `--yt-title-test`, `--selftest`, `--lyricstest`. `--synctest` checks the word timing.
- **Measuring the music video:** `AURA_DEMO_STEADY=1 AURA_VIDEO_DEBUG=1 build/Aura.app/Contents/MacOS/Aura --video-demo --viz-page` prints `VIDEOSTATS`. The page must report `visible`: macOS throttles a covered window to about 7 fps, which looks like a bug in Aura and isn't.
- Tests must never change the real system volume. Don't take full-screen screenshots: the owner is using the Mac.
- The app is signed ad hoc, so macOS may ask for permissions again after a rebuild.
