# Working on gamestats

Read [SECURITY-DESIGN.md](SECURITY-DESIGN.md) before changing code; every change follows it.

## Build and check

- `.\scripts\Build.ps1` builds, runs `--selftest` and publishes to `app\`. Close the running app
  first. It sets the .NET telemetry opt-out; do the same for any other `dotnet` command.
- Add a `--selftest` check for new pure logic (detection, naming, parsing, storage) in
  `src\GameStats\SelfTest.cs`. No test framework: that would mean third-party packages.
- Check layout changes with `--preview <scratch folder>` and look at the images, at 1440x2560
  (portrait) and 2560x1440.
- Start the published app through `explorer.exe`, not from a shell, so it outlives the session.

## Keep it publishable

The repository is private for now, but it may become public. Everything committed must be fine
to publish as it is, history included.

- **No personal details:** no real names (the one exception: the owner's name on the LICENSE
  copyright line and as commit author in the public repository), email addresses, usernames,
  home paths (write paths
  as `%LOCALAPPDATA%` or relative), hardware serials, or which games the owner plays.
- **No links to the owner's other projects.** Don't name or describe them, in code, docs,
  comments or commit messages. A feature that reads another program's status file stays generic
  (a configurable path and format).
- **Commits use the GitHub noreply address** (set in this repo's local git config), never a
  real email.
- **Play history and settings live in `data/`**, which is never committed. Test data is made
  up.
- **Licence:** MIT (chosen by the owner). The LICENSE file is added with the public-release prep.
- Before going public: re-read the full history for the above, run a secret scanner, and get the
  owner's explicit yes at the time.
