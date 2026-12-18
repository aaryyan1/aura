AURA — music visualizer for macOS
==================================

INSTALL
1. Drag Aura into the Applications folder (the shortcut next to it).
2. Eject the "Aura" disk.

FIRST LAUNCH (important)
Aura isn't from the App Store and isn't signed with a paid Apple developer
certificate, so macOS blocks it the first time. To open it:

  macOS 15 (Sequoia) and later:
    1. Double-click Aura. macOS says it can't be opened — click Done.
    2. Open System Settings › Privacy & Security.
    3. Scroll down to "Aura was blocked…" and click Open Anyway.
    4. Confirm with Open Anyway and your password.

  macOS 14 (Sonoma):
    Right-click (or Control-click) Aura in Applications › Open › Open.

  If macOS says Aura "is damaged", open Terminal and run:
    xattr -dr com.apple.quarantine /Applications/Aura.app
  then open it again.

You only need to do this once.

PERMISSIONS AURA ASKS FOR
- Automation (Music, Spotify, your browser): to read what's playing and
  control it.
- System Audio Recording: so the visuals react to the beat. Only your Mac's
  sound output is analysed; nothing is recorded or saved.

YOUTUBE MUSIC
- In a browser, turn on "Allow JavaScript from Apple Events" to get artwork,
  timing, lyrics sync and controls (without it Aura only sees the tab title):
    Chrome, Brave, Edge, Arc: View › Developer › Allow JavaScript from Apple Events
    Safari: Settings › Advanced › Show features for web developers, then
            Develop › Allow JavaScript from Apple Events
- In the YouTube Music desktop app: enable its API Server plugin (port 26538).

REQUIREMENTS
macOS 14.2 or later. Apple silicon or Intel.

KEYS
Space play/pause · ↑↓ volume · ←→ tap to skip, hold to seek · ⇧←→ jump 10 s
Full screen (⇧⌘F): V next visual · L lyric style · +/− speed · H help · Esc exit
