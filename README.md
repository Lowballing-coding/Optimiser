# Optimiser

A personal Windows app that tunes a gaming laptop for higher FPS, with safe, reversible tweaks.
Built for an MSI Raider GE66 (i7-12700H, RTX 3070 Ti), and it detects the hardware so it also behaves sensibly on other PCs.

**Download:** [Optimiser.exe (latest build)](https://github.com/Lowballing-coding/Optimiser/releases/download/latest/Optimiser.exe)

Windows SmartScreen will warn the first time because the app isn't code-signed: choose "More info", then "Run anyway".
It asks for administrator rights because every tweak changes a system setting.

## Getting started

1. Run `Optimiser.exe`. **Home** scans the PC and shows how optimised it is, with a live drawing of the laptop's insides: CPU and GPU temperatures, fan speeds, memory and drives. **Take it apart** lifts it into layers with every part named, and pressing a part opens its page.
2. Press **Apply all**, or switch things on one at a time on the **Optimisations** page.
3. Restart if a tweak says it needs one (hardware-accelerated GPU scheduling does).
4. On an MSI laptop, use the **Open MSI Center** button to switch on Discrete Graphics Mode, which Optimiser can check but not change, and pick Extreme Performance on the **Laptop** page (or in MSI Center if Optimiser doesn't know your laptop).

## What it does

**Biggest wins on this laptop.** Checks for MSI's Discrete Graphics Mode (the screen wired straight to the RTX GPU, often 5 to 15% more FPS) and points you at MSI's Extreme Performance mode if Optimiser can't switch it for you.

**Full speed.** If the CPU's turbo boost is off or the laptop is in Super Battery, Home says what's holding it back, and **Restore full speed** turns boost back on and picks Balanced.

**While a game is running.** Optimiser finds your Steam, Epic, EA, Ubisoft, GOG, Battle.net and Xbox games (add anything else on the **Games** page) and switches on a gaming profile while one runs:
- Best performance power mode, with your usual mode put back when the game closes
- High CPU priority for the game
- No power throttling, so Windows doesn't push the game onto the efficiency cores
- Every game set to the RTX GPU in Windows' graphics settings
- MSI's Extreme Performance mode while you play, then the mode from before (off until you switch it on, as the fans get louder; only on the laptops the Laptop page knows)
- A warning if you start a game on battery
- Background apps you pick slowed down or paused until the game closes (none until you pick some, at the bottom of the **Games** page). Slow down is Windows' own efficiency mode; Pause freezes the app. Nothing is ever closed, and Windows, security apps, drivers, launchers and anti-cheat aren't offered.

**FPS limit for each game.** Type one next to a game on the Games page (Nvidia only). It goes in the Nvidia driver's own profile for that game, the same setting as the NVIDIA App's Max Frame Rate, and works from the next time the game starts. A lower limit means less heat; one a little under the screen's refresh rate keeps G-Sync working.

**Game settings check.** The Games page points out what's costing input lag: frame generation or V-Sync in Call of Duty, V-Sync in Rocket League or forced on in the Nvidia driver, and a controller on Bluetooth. It also spots Call of Duty's brightness at its highest, which washes out the colours. It only reads the games' settings files.

**Cooler GPU setting.** **Find a cooler setting** on the Overclock page runs the GPU at about the same speed for less power (an undervolt): it finds a stable clock offset the same way the overclock does, then holds the top speed to what the card reaches now. It's worth it when heat is what slows a game down.

**Windows settings.** Game Mode on, background game recording off, hardware-accelerated GPU scheduling on, and the telemetry service off.

**Live stats.** GPU temperature, load, clock, power and memory (Nvidia only), CPU load, memory and power source, updated every second. The GPU is only read while the Stats page is open or the in-game overlay is showing, because reading it keeps a laptop's RTX GPU awake. The in-game overlay shows the CPU temperature from MSI's own sensor on the laptops the Laptop page knows, and Windows' reading near the CPU on others; reading the cores directly needs a third-party kernel driver, which isn't worth the risk for this.

**In-game overlay.** Switch on **Show over games** on the Stats page and, while a game from your list is in front, stacked bars down the top-right edge show (in the style of Rocket League's performance stats) FPS and average, the 1% and 0.1% lows, CPU usage and temperature, GPU load and clock, GPU temperature and its highest, and a graph of the last 10 seconds of frame times. Values are green, yellow or red, and anything heat or the charger is slowing down turns orange, with an orange bar saying what's held back. It's Optimiser's own click-through window kept on top, so nothing is added to the game and anti-cheat has nothing to object to. A game in exclusive fullscreen can hide it; borderless fullscreen shows it. On some PCs any window on top of a game makes Windows blend the game's frames with the desktop, which can add a little input lag, so turn it off for competitive play if you notice that.

**Heat.** The **Heat** page shows the CPU and GPU temperatures from MSI's own sensors on the laptops the Laptop page knows, each of Windows' own sensors and, on MSI laptops, both fan speeds (read through MSI's firmware, the same readings MSI Center shows), with a warning when the temperature climbs and the fans don't speed up. **Watch for heat spikes** checks the sensors every 10 seconds without waking the GPU, and when the CPU or GPU (or any sensor, where MSI's aren't available) passes 90 °C it logs the time, the sensor and the five programs using the most CPU. **Quiet profile on the desktop** switches the CPU's turbo boost off in the power plan and Windows' power mode to Best power efficiency while no game runs, and lifts both the moment a game from your list starts.

**Laptop.** Does MSI Center's job without opening it, on the Raider GE66 12UGS and Vector GP66 12UGS (controller firmware 1544EMS1.1xx; it stays off on anything else):
- **Modes:** Silent, Balanced, Extreme Performance and Super Battery, with the CPU and GPU temperatures and fan speeds underneath. It doesn't include the extra GPU overclock MSI Center can add in Extreme Performance; the Overclock page does that job.
- **Cooler Boost:** both fans at full speed until you switch it off.
- **My fan curve:** a speed for each fan at each of MSI's temperatures, starting from Quiet, MSI's own, Cool or Max. A curve never slows down as it gets hotter and can't go below MSI's own speed at the hottest point. If the laptop stays at 95 °C for 15 seconds, the fans go back to automatic and a notification says so. The curve comes off when Optimiser closes. Silent is a fan setting itself, so a curve moves Silent to Balanced.
- **Stop charging at:** 60, 80 or 100%, the same limits MSI Center has. The laptop remembers it by itself.
- **Super Battery when unplugged:** switches by itself, and back to the mode from before when you plug in (off until you switch it on).
- **Keep my choices after a restart or sleep:** the laptop forgets both, so Optimiser puts back what you last picked.

Everything goes through MSI's own firmware interface and is read back; if something doesn't take, the fans go to automatic and the page says so. MSI Center can stay installed, but it sets its own mode when it starts. Parts of the fan curve come from [GhostDeck](https://github.com/wygodad/ghostdeck) 1.34.0 (see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).

**Benchmark and FPS history.** **Run benchmark** on the Stats page loads the GPU and every CPU thread for 60 seconds and scores it, and the list shows each run's score against the one before and which switches changed in between. It only runs when you press it. **Each game over time** charts every game's average across its sessions and flags a drop of 10% or more, naming the Nvidia driver or Windows update that came in between.

**Test a switch in your games.** Pick a switch on the Optimisations page and press **Test it in my games**. Optimiser flips it between your normal sessions, and after 12 of 5 minutes or more in one game says whether it made the game faster, slower, or that it can't tell, with the size of the difference. Then the switch goes back to how it was. The Stats page shows how it's going and can stop it early.

**Stutter finder.** While you play, each long frame is noted with what the laptop was doing then: shaders being built, a busy background app, graphics memory full, the charger, the CPU or heat. The Stats page groups them, with the freezes long enough to cost points (225 ms and up) first. The cause is a best guess.

**Network check.** Ping, jitter and lost packets on the overlay and the Stats page, measured only. Epic and Activision don't publish server addresses, so it pings Cloudflare's nearest server (1.1.1.1) unless you type a game server's address in Settings.

**Customise the overlay.** The panel under Frame rate on the Stats page, with a live preview. Styles: Bars (Rocket League-style), Cards, Minimal (text only) and Strip (one row). Ctrl+Shift+O shows or hides the overlay from inside a game; pick other keys there. Layouts: Full, Compact (FPS, 1% low, GPU temperature and ping) and FPS only, and you can untick any stat (including the orange warnings). Also: second lines on or off, top or bottom of the screen, on the right, left or in the middle (the middle suits the Strip style), Standard, Colour-blind or White colours (heat warnings stay orange), size (80% by default, 50 to 150%), background, opacity and the gap from the top or bottom. **Reset** puts it back to how it looked at first.

**Nvidia driver check.** Each time Optimiser starts (it starts when you sign in) and each time the laptop wakes from sleep, it asks Nvidia's driver site for the newest Game Ready driver for your GPU, the same lookup as nvidia.com's driver page. If it's newer than yours, a notification says so, at most once a day, and **Up-to-date Nvidia driver** on the Optimisations page opens the NVIDIA App to install it. It only reads; nothing is downloaded or installed. After a new driver it reminds you that the NVIDIA App can rebuild your games' shaders ahead of time. If Nvidia's site can't be reached it goes by the driver's age instead.

**PC health, cleanup and weekly report.** Home scores temperatures, whether the Nvidia driver is the newest, whether memory runs dual-channel (one stick with a slot free halves its bandwidth), startup apps, free disk space and Windows updates out of 100, and shows whether Windows' Memory Integrity is on (without scoring it, as it's a safety feature). **Disk cleanup** finds temp files over a week old, shader caches over a month old and leftover Nvidia and AMD driver installers, lists them with their sizes, and deletes only the ones you leave switched on when you press Delete. **This week** sums up the hottest temperature and heat spikes, each game's FPS against the week before, and what changed, and a notification brings it once a week.

**Animations.** Light runs along circuit traces from whatever you press, the drawing's fans turn faster as the real ones do, the temperatures on the Heat page are live gauges, and each practice drill plays out on a 3D pitch. Anything that keeps moving stops by itself while a game, a benchmark or a GPU test runs, on battery, when another window is in front, and after a minute without the mouse or keyboard. Switch it all off with **Animations** in Settings; Windows' own "Animation effects" setting is followed too.

**RGB.** One page for every RGB app on the PC. Pick a colour and Optimiser shows it on SteelSeries GG (MSI laptop keyboards and SteelSeries gear), and keeps it there while it runs. A live preview shows what the laptop's keyboard, its light bar and the Redragon should look like. **Rainbow sweep** runs a rainbow from left to right across the Redragon, the laptop's keyboard and its light bar together, with SteelSeries GG open or closed (open, GG passes on about 9 steps a second, so the laptop looks less smooth; closed, the laptop needs the switch below). A Redragon K530 Pro on its cable is lit directly, without its app: only colours are sent, nothing is saved on the keyboard, and any other keyboard or firmware is left alone. While a game runs, both rainbows turn red everywhere, because moving the laptop's lights keeps GG busy with half a processor core. **Hand back to each app** puts their own lighting back (the Redragon keeps the last colour until it's plugged in again). **Light the laptop without SteelSeries GG** (off by default) does the MSI GE66's own keyboard and light bar directly while GG and MSI's Mystic Light are closed: every message checked first, never an effect message (a bad one can damage these lights) or a request to save anything, and it stops if one is refused. Apps without a way in (Logitech G HUB, Wootility, iCUE, Armoury Crate and others) get a button that opens them.

**Practice.** The Shot Trainer page's first tab runs drills in Rocket League through [BakkesMod](https://bakkesmod.com). **Start session** makes a 15 to 60 minute plan (TKO's aerial control to warm up, then training packs at your level for the goals you pick, starting with where you're furthest behind in your online matches, or what you miss most against the bot, and what you've practised least in the last 7 days) and loads each drill in the game as the last one's time runs out. Or pick one yourself: TKO's Freeplay Analog Training plugin at any difficulty, with your accuracy from its own results; 32 training packs by skill; your own packs by code; or a custom map from the game's `mods` folder or Shift. If the game is closed, Optimiser opens Epic: click ⋯ next to Rocket League, then **Launch without Anti-Cheat** (Epic only allows that from its own menu), and it opens BakkesMod and starts the drill. BakkesMod only works that way, and the game has online play switched off meanwhile, so it never runs in an online match: Optimiser won't open BakkesMod while anti-cheat is running, and closes it again with the game if it opened it. Close the game and open it as usual to play online. The commands go through BakkesMod's own remote console on this PC, so the first drill adds `load_training`, `load_freeplay`, `load_workshop`, `tkoar_difficulty` and `tkoar_start` to `%APPDATA%\bakkesmod\bakkesmod\data\rcon_commands.cfg`.

**Coach.** The Shot Trainer page's second tab learns from your real online matches. While Optimiser runs in the background it listens to Rocket League's official [Stats API](https://www.rocketleague.com/developer/stats-api), which sends live match stats to programs on this PC and works with anti-cheat on. It never touches the game, and the only thing it ever sends is the replay buttons below. After each match, including ones that end in a forfeit, it saves what you did next to the total for everyone else (their names aren't kept): goals, shots and how fast they were, saves, assists, demolitions, aerial touches, pop-ups you followed into the air, how often your touches went straight to the other team (first touches in the air counted separately too), where you lost the ball near your own goal, and kickoffs. Private matches aren't counted.

The tab gives you one habit to work on for a week: whatever you're furthest behind the players you meet on, once there are 5 matches. There are 22 lessons, written for around Diamond in 2v2, each with why it matters, one thing to tell yourself in matches, a drill for free play and what to look for in a replay. You can pick a different one from the list. Practice sessions start with the habit's drill. The tab also shows how the other team's goals tend to go in, the times on the match clock to watch back in the last match's replay, and, once you've played enough, whether you win less late in a sitting or after two losses in a row, and whether you really win less when your ping is up, the FPS is down or the graphics card is hot (only once there are 10 matches each way, and it says when it's no more than luck). The last 100 matches are kept, with Optimiser's other settings. If the Stats API is off, the tab says how to switch it on.

**Saved replays** on the same tab lists the last five replays you saved in the game, with how much of each match you, your team and the other team spent behind the ball, and a button for each goal. Pressing one opens the replay in Rocket League a few seconds before the goal, through the Stats API's own replay commands. It only does that from the menus, never while a match is on. The files are read by a small library built on [boxcars](https://github.com/nickbabcock/boxcars); after a big Rocket League update it can need a new version before it reads new replays.

**Shot Trainer.** Controls the Rocket League shot trainer in `Documents\rl-shot-trainer`: start it, retry or skip a shot, set Necto's skill and reaction time, ball speed, time per shot, countdown and variation, pick which shots to practise, and switch on goal replays or infinite boost. The **Clips** tab plays the clips you save with D-pad up (or **Save clip**), which the trainer records through OBS's replay buffer into `rl-shot-trainer\clips`. Deleting a clip sends it to the Recycle Bin. Star a clip to favourite it (and filter to favourites), watch it in **Full screen** (or double-click the video), and **Edit** it: trim the time by hand or with **Cut to the shot** and **Just the goal** (from the touches and goal the trainer records), and change brightness, contrast, colour and warmth, or pick a look. Edits are kept in the clip's `.json` and applied as it plays (the colours through a pixel shader compiled at startup with Windows' `d3dcompiler_47.dll`), with Undo, Redo and Reset. **Save** writes the edit into the video with ffmpeg (from `%LOCALAPPDATA%\Programs\ffmpeg`, else PATH): the first save keeps the recording in `clips\unedited`, every save renders from it, and Reset then Save puts it back. **Rename** changes the clip's name and its files' names. Clicking a clip plays it. It writes the trainer's `settings.json`, which the trainer reads before every shot, so changes apply while you play. Start training runs the trainer as you, not as admin, through a `play.bat` it writes next to `start.bat` (the same, without the old settings window). **Launch Rocket League** opens the game on its own through Epic, without the trainer. **Leave training** stops the trainer and reopens Rocket League normally for online play (in game: Menu, then Y), through `leave.bat` in the trainer folder. **Play a match** starts a normal 1v1 against Necto at the Bot skill setting, through `match.bat` in the trainer folder. If Epic is updating Rocket League, the page says so instead of seeming to do nothing. Switch on **Start with Rocket League** and opening the game starts the trainer too (RLBot reopens the game once to attach); it needs Optimiser running in the background. **Open Shift with Rocket League** opens Shift (from `%APPDATA%\Shift`) when the game starts, or before it when started from this page, and opens it minimised, and closes it 20 seconds after the game closes (so RLBot reopening the game doesn't close it).

## Running in the background

Switch on **Run in the background and start with Windows** (it's in the recommendations). Optimiser then:
- copies itself to `C:\Program Files\Optimiser` and starts from there in the system tray when you sign in, without a UAC prompt
- keeps running in the tray when you close the window. Click the tray icon to open it, or right-click and choose Exit.

To update, download the new `Optimiser.exe` and run it. It closes the old copy and replaces the installed one.
Switching background mode off removes the startup task and the installed copy.

## Undoing things

Every switch saves the original setting before changing it, and turning the switch off puts it back exactly.
The **Backups** page lists every change with its own Undo button, plus **Undo everything**. FPS limits are listed there too, and undoing one puts the game's Nvidia profile back how it was. **Undo everything** also ends a switch test.
A Windows restore point is also made before the first change.

The quiet profile isn't a registry change, so it isn't listed on the Backups page. It saves the power plan's turbo boost setting and your power mode before changing them, and puts them back when a game starts, when you switch it off (on the Heat or Optimisations page, or with **Undo everything**) and when Optimiser closes, or the next time it starts after a crash. The "Full refresh rate only while gaming" switch also puts the desktop rate back if the NVIDIA App raises it. "Extreme Performance while gaming" goes back to the mode from before when the game closes, when you switch it off and when Optimiser closes. **Restore full speed** on Home isn't saved either: it sets turbo boost to Aggressive, Windows' usual setting, only where it was off, and switches Super Battery to Balanced. The quiet profile, or Super Battery on the Laptop page, goes back the other way. The Laptop page isn't on the Backups page or part of **Undo everything** either: pick Balanced and switch My fan curve and Cooler Boost off for MSI's everyday setup. With **Keep my choices** off too, a restart clears everything the page did. The commands Practice adds to BakkesMod's `rcon_commands.cfg` can be deleted from that file at any time; they come back with the next drill. Apps slowed or paused for a game carry on when it closes, when you change your pick, when Optimiser closes, or the next time it starts after a crash. The cooler GPU setting comes off with **Back to stock** on the Overclock page, or a restart without Optimiser. The charge limit is undone by picking 100%. Disk cleanup can't be undone, which is why it shows the list first and only deletes old files from those folders.

Nothing here turns off Defender or Windows Update, "cleans" the registry or overclocks the CPU. The fans are only changed by what you pick on the Laptop page.

## Building

Needs the .NET 10 SDK, and Rust for the replay reader (without it everything else still works).

```
cargo build --release --locked --manifest-path src/Replay/Cargo.toml
dotnet run --project tests/Optimiser.Tests      # self-checks (Windows, as admin)
dotnet publish src/Optimiser -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out
```

GitHub Actions runs the self-checks and builds `Optimiser.exe` on every pull request, takes a picture of every page, and publishes the exe as the `latest` release on every push to `main`.
The plan the app was built from is in [docs/plan.md](docs/plan.md).
