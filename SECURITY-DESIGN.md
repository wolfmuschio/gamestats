# Security and safety design

The rules the code follows. Check every change against them. If a change needs to break one,
stop and decide that on purpose, and record the decision here.

## 1. Never touch a game (anti-cheat)

- No injection, no DirectX or other hooks, no reading a game's memory, no listing its loaded DLLs.
- Open other processes only with `PROCESS_QUERY_LIMITED_INFORMATION` (enough for the exe path,
  via `QueryFullProcessImageName`), plus `SYNCHRONIZE` on the game itself to notice when it exits.
  Kernel-level anti-cheats watch for handles opened to the game with more rights than that. If a
  game refuses even those, fall back to the system process list.
- All data comes from Windows and the GPU vendor: performance counters, PresentMon's event trace,
  and NVIDIA's management library (NVML).

## 2. Least privilege

- **Never runs as admin.** Not a service, no elevated scheduled task. Starting at sign-in is one
  value in the current user's `Run` key, set or removed only when the owner chooses it in the menu
  (or with `--startup on|off`).
- **No kernel drivers** (so no CPU temperature, which would need one).
- **Read-only on hardware:** use only NVML's query functions, never its set functions (power
  limits, clocks, fans).
- Frame rate needs the built-in "Performance Log Users" group, not admin. If the account isn't in
  it, the app says so and runs without frame rate.

## 3. Third-party code

- **No third-party packages.** Standard .NET only. History is plain JSON lines, not a database
  library.
- **PresentMon is the only third-party program.** Pin the version, check its SHA256 against the
  release, check it's signed by Intel, keep it out of the repo, and run it only with fixed
  arguments. Parse its output defensively: skip malformed lines, cap line lengths.
  - `scripts\Get-PresentMon.ps1` downloads into a new empty folder and installs only after the
    hash and the Intel signature both check out. The app re-checks the hash before every run.
  - It runs only during a game session, for that game's process id, as the owner (never elevated),
    and is stopped with its own `--terminate_existing_session` so no trace session is left behind.
- **Load system DLLs by full path** (e.g. `nvml.dll` from System32), and restrict the DLL search
  path at startup, so a file planted next to the exe can't be loaded instead.

## 4. Untrusted input

Steam and Epic manifests, the registry and exe version information can be written by any game
or installer.

- Treat them as text only, with a length limit.
- Never launch, open, delete or write anything based on a path or value read from them.
- **Never record window titles.** They can hold browser tabs, chat messages or document names.
  History stores only the exe path, the game's name and the readings.
- **Programs that weren't counted as games are not written down.** The "count a program as a
  game" menu offers recent ones from memory, and only those that were fullscreen or drawing with
  the GPU, so it isn't a log of what the owner had open.
- **Game icons are read from the game's exe file as data,** with Windows' basic icon reader (no
  Explorer add-ons run, nothing from the game runs, the running game is never touched). Only exe
  paths on local fixed drives are read: a network path would mean network access. If the game's
  exe has no icon, other exes in its install folder are tried, up to the folder just inside a
  library such as Steam's `common`, skipping installers, crash reporters and anti-cheat. Icons
  are kept in memory, never saved.
- **Xbox and Store manifests** (`MicrosoftGame.config`, `appxmanifest.xml`) are written by the
  game's installer, so they are untrusted input: parsed with DTDs prohibited and no external
  references, capped at 1 MB, and a logo path is used only if it's a PNG or JPEG inside the
  manifest's own folder (no `..`, drive or network paths). Images over 8 MB aren't read.
- **A session's samples file name comes from `sessions.jsonl`, which could be edited.** It is used
  only if it is a bare file name in the sessions folder; anything else is refused.

## 5. No network

No sockets of any kind: no listening ports, no update checks, no telemetry, no crash reports.
Optionally enforced with a Windows Firewall rule blocking outbound traffic for the exe (the
owner adds it; it needs admin).

## 6. Separate from other software

- Never controls other software. If it ever shows another program's status, it only reads a
  file that program already writes.
- Its own data stays in its own data folder and is never shared out.

## 7. Reliability while gaming

- **Low overhead:** query NVML in-process; don't start a process per sample.
- **Crash-safe:** samples are appended; summaries are written to a temporary file and renamed. A
  crash or power cut loses at most a few seconds.
- **One copy at a time** (a named mutex). On startup, stop any PresentMon trace session left over
  from a crash, since Windows has a limited number of trace slots.
- **Bounded storage:** raw samples kept for a set period; session summaries kept.

## 8. Antivirus

An unsigned app that watches processes and starts event traces could trip a false positive. If
it does, find out what triggered it and change the app. Never add antivirus exclusions.
