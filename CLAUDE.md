# Aura: one repo, two native apps

Aura is a music visualizer with synced lyrics and a screen glow. The owner works on it from two computers, with Claude Code on each, and GitHub keeps them in step.

| Folder | What it is |
|---|---|
| `mac/` | The Mac app: Swift, SwiftUI, Metal. Build with `cd mac && ./build.sh` |
| `windows/` | The Windows app: C#, .NET 8, WPF, Direct3D 11. Build steps and test switches are in `windows/README.md` |
| `docs/PORTING_GUIDE.md` | How each part maps from Mac to Windows, with exact numbers. `docs/reference/` has pictures |
| `downloads/` | The finished DMG and EXE people download. Large, so change them only when the owner asks for a release |
| `handoff/` | Notes each computer leaves for the other |

## Which side you are on

On a Mac you work in `mac/`; on Windows, in `windows/`. Read the other folder freely to see how something was done, but don't edit the other app unless the owner asks: you can't build or test it here.

## Every session

1. **Start:** a hook runs `sync.sh start`, which gets the latest from GitHub and lists the other computer's changes not handled here. If you don't see its output, run it. If it lists notes, tell the owner in a line or two and ask whether to bring them over. Don't port them unasked.
2. **After finishing a change the owner asked for**, once it builds and the tests you can run pass:
   1. Write a handoff note (below).
   2. Run `sync.sh save "short summary"`. It commits, gets the latest and pushes. The owner has asked for this to happen without being asked each time.
   3. Say in your reply whether it was pushed.

   Don't push broken or half-finished work. If you must stop midway, say so in the note's title.

Run it as `bash sync.sh ...` on a Mac or in Git Bash, and as `.\sync.cmd ...` in PowerShell. Everything happens on `main`. Never force-push. If both sides changed the same lines, `save` says which files; settle them keeping both sides' intent.

## Handoff notes

One new file per change: `handoff/YYYY-MM-DD-HHMMSS-<mac|windows>-<short-title>.md`, with this computer's name. The first line is a `# Title`, because the other side's list shows it. Write for a Claude that has never seen this conversation:

- **What changed** for the person using the app, and why.
- **How it works:** the files, the algorithm, and the exact numbers that matter.
- **What failed:** things tried that didn't work, so they aren't tried again.
- **For the other app:** what to build there, what the platform equivalent probably is, or "nothing to do".
- **Checked:** what was tested, and what wasn't.

If you forget, `save` writes a bare one listing the files, which is much less useful. Never edit an old note; write a new one.

## Bringing over the other side's change

1. Read the note, then the code it names in the other folder.
2. Build the same behaviour natively here. Match the behaviour and numbers, not the code.
3. Test it, then run `sync.sh done <note file>`. Do that too if the owner decides to skip it.
4. Write your own note only if something here should go back the other way.
5. Run `sync.sh save`.

## Rules for both apps

- Original code only. No private APIs, and no scraping of tokens.
- Keep setting names, defaults and mode numbers the same in both apps.
- This repo is or has been public: never commit passwords, keys, personal details or build output.
- Only make a DMG or Windows installer when the owner asks.
