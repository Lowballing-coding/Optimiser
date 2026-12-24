# Optimiser

A personal Windows WPF app (.NET 10, `net10.0-windows`) that tunes Peter's MSI Raider GE66 gaming laptop for FPS, plus a Rocket League Shot Trainer page, Clips editor, RGB, stats and a safe GPU overclock. Only Peter uses it, and Claude owns the code. The original plan is in `docs/plan.md`.

## You can't build or run this on the Mac

Development happens on macOS with no .NET SDK, and the app needs Windows anyway. GitHub Actions (`.github/workflows/build.yml`, `windows-latest`) is the only way to check a change:
1. Push a branch and open a PR. CI runs the self-checks, publishes `Optimiser.exe` and runs `Optimiser.exe --snapshot` to take a picture of every page.
2. The snapshots are force-pushed to the `snapshots` branch. Fetch that branch and look at the PNGs to check UI changes.
3. CI expects exactly 37 snapshots. Adding or removing a page means updating that count in `build.yml`. They show where every animation ends up; `motion/` on the same branch has frames of the main ones moving, and `motion/cpu.txt` what they cost: the window's own thread, then everything, which in CI includes doing the graphics card's work. `motion/smooth.txt` is how well it keeps up: frames a second, the longest wait and the first frame after each press; compare it with `main`'s before calling an animation smooth. `problem.txt` there is a crash.
4. Merging to `main` publishes the `latest` GitHub release. The app's update check reads the release title, and the commit message becomes "What's new".

If a run sits queued and GitHub refuses to cancel it, start a fresh one with `gh api -X POST repos/Lowballing-coding/Optimiser/actions/workflows/build.yml/dispatches -f ref=<branch>`.

Don't call a change done until CI is green and, for UI changes, you've looked at the snapshots.

## Layout

- `src/Optimiser/`: one project. Pages are `*Page.xaml` with code-behind; system logic lives in plain classes (`Tweaks.cs`, `Backup.cs`, `Display.cs`, `GameWatcher.cs`, `Fps.cs`, `Etw.cs`, ...).
- `tests/Optimiser.Tests/`: a console self-check program, not a test framework. It uses a throwaway registry key under HKCU and a temp folder. Add checks there for anything that touches the system.
- `src/Replay/`: a small Rust library (boxcars) that reads Rocket League replays, built to `replay.dll` by CI and bundled in the exe. When new replays stop reading after a game update, look for a newer boxcars and bump the pinned version. The container has cargo: `cargo build --release --locked` checks it.
- WPF projects don't have implicit `System.IO` usings, so add them explicitly.
- The container can build (not run) the app: `apt-get update && apt-get install -y dotnet-sdk-10.0`, then `dotnet build src/Optimiser -c Release`. That catches compile errors before CI.
- To see the real pages on Peter's laptop: Optimiser runs as admin, so computer use can't see or click it. `Optimiser.exe --snapshot <folder>` run elevated (one UAC prompt, ask first) takes pictures with the laptop's own data, though some are sample data (PC health, cleanup and every named state). It closes the running copy, so start that again with `schtasks /run /tn Optimiser`.
- GPU clock offsets use NVML's `nvmlDeviceGet/SetClockOffsets`. The older `...ClkVfOffset` calls return "not supported" on the laptop's driver (621.47).
- FPS limits (`FpsLimit.cs`) go in the Nvidia driver's profiles through `nvapi64.dll`. Its functions are found by number and its structures are fixed sizes, both from Nvidia's open headers (github.com/NVIDIA/nvapi); the self-checks hold the sizes.
- Epic replaced its launcher in late 2026: `C:\ProgramData\Epic\EpicGamesLauncher` is gone from Peter's laptop, and installs are in `%LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl` (`Games.EpicV2`). Keep reading both.
- Anything that deletes files as admin must open each file without following links and check its real path is inside the allowed folder before deleting through that handle (see `Cleanup.DeleteInside`). TEMP and AppData can be pointed anywhere by a normal program.

## Rules

- Code the ponytail way in every session (Peter, 2026-11-25): smallest working change, reuse what's here, stdlib first, no speculative abstractions, and one self-check for any non-trivial logic. Never at the cost of safety, undo or security.
- Tweaks must be safe and reversible. Registry changes go through the `Backup` class (`Backup.cs`), which saves the original value first (and can make a restore point) so it can be undone, and the README's "Undoing things" section must stay true.
- Detect the hardware rather than assuming the GE66, so the app behaves sensibly on other PCs.
- MSI modes (`Msi.cs`, Peter approved 2026-12-22): writes to the embedded controller only on firmware known from a source, only addresses MSI Center itself writes, each read back, falling back to Balanced with automatic fans. Every `MSI_ACPI` call goes through `Msi.Call`, because the firmware can't take two at once. Fan curves (`Fans.cs`) can't go below MSI's speed at the hottest point and come off at 95 °C.
- Lighting sent straight to a device (`Redragon` and `MsiLights` in `Rgb.cs`; Peter approved 2026-12-22, with safety layers for the MSI lights): match the exact USB ID, firmware and message sizes first (`HidPart`), because boards sharing 258A:0049 use different commands and wrong ones have bricked them. The Redragon only ever gets its colour frame (0x08), never 0x05 or 0x06. The MSI lights only get messages that pass `MsiLights.Safe`: colour tables (0x0E steady or streamed) and streamed colours (0x0C), which is how the sweep moves. Never 0x0B effects (a malformed one kills the keyboard backlight for good) or 0x09 (save), and never while GG or Mystic Light's LEDKeeper is running. Peter has no Razer lighting any more, so it was removed (2026-12-22), and so was Logitech's: its lighting DLL crashed the whole app and none of his Logitech gear has lights (2026-12-24).
- Peter needs SteelSeries GG open for his audio (Sonar), so the laptop's lights have to work through GG: never make closing it the fix. GG writes to a device about 11 times a second and takes about 16 ms for each separate zone handler, so many zones at once need a script in its own language (`SteelSeries.BarScript`). Moving the lights cost its engine 55% of a core on the laptop (0% without), so both rainbows turn red while a game runs (`Rgb.Shown`; red was Peter's pick). GG answers 200 even when a script is wrong; its log says so.
- GhostDeck is MIT up to v1.34.x and GPL from v1.35.0: only copy code from v1.34.0, and keep THIRD-PARTY-NOTICES.md.
- The look is "Cutaway" (Peter picked it, 2026-12-22). Colours, fonts and controls are the named styles in `App.xaml`: orange (`Accent`) only for what's on, picked or measured; blue (`Cool`) is its pair for the GPU; `MainButton` is off-white. Every page starts with a `PageTitle` that says how things are and a `PageSub`, and sections are split by a seam (`Panel`), not boxed in cards. The fonts are in `Assets` (Archivo, OFL) and have no ✓ or ⋯, so use an `Icons` glyph for those.
- Everything that moves goes through `Motion.cs` (Peter asked for animations, 2026-12-24): `Motion.To` for one-off moves, `Motion.Count` for numbers, `Loop` for things that keep going. Loops only run while the window is in front, no game is running, the charger is in and someone is there, so they never cost FPS; don't start a timer or a storyboard of your own. Anything detailed that sits still behind something moving gets a `BitmapCache` (not words, which blur). In templates, the part names `Thumb`, `Knob`, `Fill`, `Sweep` and `Box` are animated by `Motion`. Movement is light travelling out from what was pressed, never a generic fade and slide. Keep it quick (Peter found the first version slow and laggy, 2026-12-24): under 200 ms for a press, about half a second for anything bigger, a new page is there at once, nothing trails the pointer, and nothing the size of the window is drawn again for each frame.
- The app runs as administrator. Be conservative with anything that writes to the registry, services, power plans or the GPU.
- Rocket League (`Bakkes.cs`): BakkesMod works only with the game started without Easy Anti-Cheat, where online play is off. Never open BakkesMod or send it anything while anti-cheat is running, and never automate online matches. Epic's links refuse `-noeac`, so starting that way is a click Peter makes in Epic. BakkesMod runs only the console commands listed in `data\rcon_commands.cfg`. The Coach's lessons and where they come from are in `Lessons.cs`. A forfeited online match ends with no `MatchEnded`, and a player's `Shortcut` can change mid-match. Learning from online matches (`Coach.cs`) listens to the game's official Stats API on this PC (TCP 49123). The only things it may send are LoadReplay and SeekReplay, when Peter presses a replay button and never while a match is on (`ReplayGate` in `Replays.cs`; Peter approved 2026-12-24). Send nothing else, and never open or read the game's process.
- Commit and PR titles are short, plain-English descriptions of what changed for the user, prefixed by the area when it fits (`Shot Trainer: ...`, `Clips: ...`). British English in the UI.
- Update the README when a feature visible to the user changes.

## Keeping this file current

When a session teaches you something lasting about this repo (a rule Peter stated or corrected, a gotcha, a needed check), add it here in the same PR as the work, and fix any line here that turned out to be wrong. Skip one-off details and anything secret.
