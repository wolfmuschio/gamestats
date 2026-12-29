# gamestats

A small Windows app that sits on a second screen and shows a simple, readable set of
performance stats while you play, then keeps a history of each session, game by game.

**Status:** a personal project, shared as is. It works day to day on the author's PC (Windows 11,
an NVIDIA card); other setups are untested.

<p>
  <img src="docs/live.png" width="270" alt="Live view while a game runs: frame rate, GPU load, temperature, power, graphics memory, CPU, memory and GPU clock, each with a small trend line">
  <img src="docs/session.png" width="270" alt="A past session's readings over time, one chart per measure, with the values at the pointer">
  <img src="docs/compare.png" width="270" alt="Compare games: average GPU power per game as bars">
</p>

*Screenshots use made-up data.*

## What it does

- **Notices when a game is running** on its own: a process that keeps the GPU busy with 3D work
  while its window is in front and fills the screen. It works the same for standalone installs,
  Steam and other launchers.
- **Works out which game it is** from the exe, plus the Steam and Epic install records where
  they exist. You can rename anything it gets wrong. Each game shows its own icon, read from its
  program file. Games from the Xbox app or Microsoft Store use the logo their manifest names
  (`MicrosoftGame.config` or `appxmanifest.xml`); others fall back to a launcher's icon in the
  install folder, then to a tile with the game's first letter.
- **Shows live stats only while you play:** session time, GPU load, temperature, power and memory,
  CPU and RAM, and frame rate with 1% lows. When nothing is running it shows a quiet idle view.
- **Keeps history per game:** each session is saved when the game closes, with a summary.
  Click a game to see its averages and sessions, and click a session to see its readings over
  time: frame rate, GPU load, power and temperature, CPU and graphics memory. Point at a chart to
  read the values at that moment.
- **Compares your games:** which ones work the PC hardest, by GPU power, GPU load, CPU, graphics
  memory or frame rate, averaged over every session and weighted by time played.

## What it never does

- **No network.** No listening ports, no update checks, no telemetry.
- **No admin rights, no drivers, no services.**
- **Never touches a game.** No injection, no hooks, no reading game memory. Everything comes from
  Windows' own counters and events. That's the same kind of access Task Manager uses, so
  anti-cheat systems shouldn't object, but no tool can promise how every anti-cheat will behave.
- **Never changes hardware settings.** Read-only.

See [SECURITY-DESIGN.md](SECURITY-DESIGN.md) for the full set of rules the code follows.

## Requirements

- Windows 11 and an NVIDIA GPU (other vendors may come later). GPU readings come from the NVIDIA
  driver's own monitoring library, which the driver installs.
- Microsoft's .NET 10 Desktop Runtime.
- Frame rate uses Intel's open-source PresentMon console tool (optional; everything else works
  without it). See "Setting up frame rate" below.

## Getting it

1. **Download** `gamestats-<version>-win-x64.zip` from the
   [latest release](https://github.com/wolfmuschio/gamestats/releases/latest) and unzip it into a
   folder of your own that can stay put. There is no installer; the app is one small exe. Don't
   use Program Files: gamestats keeps your history in a `data` folder beside the exe, and it can't
   write there.
2. **Install Microsoft's .NET 10 Desktop Runtime** (x64) if you don't have it. It isn't bundled,
   so that you get it [from Microsoft](https://dotnet.microsoft.com/download/dotnet/10.0) and not
   from here. If it's missing, Windows offers the download when you start the app.
3. **Run `gamestats.exe`.** For frame rate, see "Setting up frame rate" below.

**The exe isn't signed.** Signing costs money every year and this is a free hobby project. So the
first time you run it, Windows shows "Windows protected your PC"; choose "More info", then "Run
anyway". If Smart App Control is on, Windows may block the app outright, and it has no exception for
a single app. Some antivirus tools are also wary of unsigned downloads.

**To update,** quit gamestats and replace `gamestats.exe` with the new one. Leave the `data` and
`tools` folders where they are. gamestats never checks for updates itself (it uses no network).

**To remove it,** untick **Start when I sign in** in its right-click menu, quit it, and delete the
folder. That deletes your history too, so copy `data` somewhere first if you want to keep it.

### Checking the download

The exe is built by GitHub from the public source, not on anyone's PC. The
[build recipe](.github/workflows/release.yml) is in the repository, and each release names the
commit it was built from. Two checks, if you want them:

- **The file is the one that was released.** This prints the zip's SHA-256, which should match
  the `.sha256` file beside it on the release page:

  ```powershell
  Get-FileHash .\gamestats-0.1.0-win-x64.zip -Algorithm SHA256
  ```

- **GitHub built it from this repository.** With the [GitHub CLI](https://cli.github.com)
  installed:

  ```powershell
  gh attestation verify .\gamestats-0.1.0-win-x64.zip --repo wolfmuschio/gamestats
  ```

### Building it yourself

With the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```powershell
.\scripts\Build.ps1
```

This builds, runs the built-in self-test, and publishes to `app\` (not committed). Then run
`app\gamestats.exe`.

## Using it

On first start it fills your second screen, if you have one; after that it
remembers where you put it. To quit, close the window, or right-click it and choose **Quit
gamestats**.

Mouse back button, Esc or Backspace go back a page. A game starting always switches the window to
its live view.

The right-click menu also has:

- **Start when I sign in:** adds gamestats to your account's startup list (Windows' "Run" entry
  for the current user, which Task Manager's Startup apps page also shows). Untick it to remove
  it. `gamestats.exe --startup on` or `--startup off` does the same from a terminal.
- **When minimised:** keep it in the taskbar (the default), or hide it in the system tray. In tray
  mode a gamestats icon stays in the tray: click it to bring the window back, right-click it to
  quit. Closing the window hides it there too, so games are still recorded.

## Setting up frame rate

1. Download
   [`PresentMon-2.6.1-x64.exe`](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1) from
   Intel's own release page, and put it in a folder called `tools` beside `gamestats.exe`. It has to
   be that version: gamestats checks the file against a known SHA-256 every time, and won't run
   anything else.

   If you build gamestats yourself, `.\scripts\Get-PresentMon.ps1` does this for you, and checks
   Intel's signature too.
2. Once, in an **admin** PowerShell, add your account to the built-in "Performance Log Users"
   group, which lets it read Windows' frame events without admin rights. Then sign out and back in.
   ```powershell
   Add-LocalGroupMember -Group "Performance Log Users" -Member $env:USERNAME
   ```

While a game runs, gamestats starts PresentMon for that game only, and stops it when the game ends.
It shows the frame rate each second and the session's **1% low**: the frame rate at the
99th-percentile frame time, so only 1% of frames were slower. That number shows stutter an
average hides. The idle view's footer says whether frame rate is on, and if not, what's missing.

## How it decides something is a game

Once a second it looks at the window in front. A process counts as a game when, for 8 seconds in
a row (short dips forgiven), its own share of the GPU's 3D engines is at least 10% while its window
fills the screen, or at least 50% in a normal window. Browsers, launchers, Discord, OBS and the
like are never counted. The session lasts until the game process exits, even if you alt-tab away.
Sessions under a minute aren't kept.

## Your data

Everything lives in `data\` next to the exe:

| File | What it holds |
|---|---|
| `sessions.jsonl` | One summary line per session: game, times, averages and maximums. Kept. |
| `sessions\*.jsonl` | Per-second readings for each session. Deleted after 180 days. The first line names the game and gives the format's `version`; older files have no version and are version 1. |
| `games.json` | Your corrections (below). |
| `window.json` | Where the window was. |
| `settings.json` | Menu choices, such as minimising to the tray. |
| `errors.log` | Problems, if any. Capped at 1 MB. |

Right-click a game (in "Your games", on its own page, or anywhere while it runs) to:

- **Rename** it, so you don't have to leave the game to do it. Renames apply to its whole history.
- **Always count it as a game,** for a game that's played windowed or barely uses the GPU.
- **Hide it** if it isn't a game. Its sessions aren't deleted, only left out of the lists and
  comparisons; "Hidden programs" in the same menu brings it back. Hiding a program while it's
  being tracked stops the session and deletes that session's readings.

To count a game that was never detected, use **Count a program as a game**. It lists programs that
were recently in front and drawing with the GPU but not counted (kept in memory only, never
saved), or you can choose the game's program file. Pick the game itself, not its launcher.

All of this is saved in `games.json`, keyed by exe path, which you can also edit by hand (with the
app closed):

```json
{
  "names":  { "c:\\games\\example\\example.exe": "Example Game" },
  "ignore": [ "c:\\tools\\some 3d app.exe" ],
  "always": [ "c:\\games\\light windowed game\\game.exe" ]
}
```

`always` is for a game that is played windowed or barely uses the GPU, so it is never missed.

Paths need doubled backslashes, as above. If the file has a mistake that stops it being read,
gamestats says so on its home page, carries on without your corrections, and keeps your file as
`games.json.bad` so nothing is lost: fix the mistake there, save it as `games.json`, and start
gamestats again.

## Checking a setup

These print to the terminal they're typed in. gamestats is a window program, so the terminal
doesn't wait for it: the output arrives just after the next prompt. To have PowerShell wait, add
`| Out-Host` to the command.

- `gamestats.exe --version` prints the version and the commit it was built from.
- `gamestats.exe --selftest` runs the built-in checks and prints the results.
- `gamestats.exe --diagnose` prints what the app can see right now: GPU readings, the busiest 3D
  processes, the foreground window, your screens, the games found in launcher records, and where each tracked game's icon comes from.
- `gamestats.exe --preview <folder> [width height]` draws the live and idle views with made-up
  data to PNG files, to check the layout without a game running.

Built with help from Claude (Anthropic).

## Licence

MIT; see [LICENSE](LICENSE). To report a security problem, see [SECURITY.md](SECURITY.md).

## Third-party software

- **PresentMon** (Intel, MIT licence) is optional and isn't included, here or in the download: you
  get it from Intel's GitHub, and gamestats checks it's the version it expects.
  Its licence is in the [PresentMon repository](https://github.com/GameTechDev/PresentMon).
- **.NET** (Microsoft) isn't included either; you install it from Microsoft.
- Everything else is the .NET standard library and Windows' own APIs. There are no packages.

gamestats is an independent project, not affiliated with or endorsed by NVIDIA, Intel, Microsoft,
Valve or Epic Games. Their product names are used only to say what gamestats works with.
