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

## Releasing

- Bump `<Version>` in `src\GameStats\GameStats.csproj`, add `docs\releases\vX.Y.Z.md`, and commit.
  Pushing the tag `vX.Y.Z` makes GitHub build the zip and open a **draft** release, which the
  owner publishes. Pushing a tag needs the owner's say-so, like any push.
- "Run workflow" on the Actions page is a rehearsal: it builds the zip and releases nothing.
- Never attach a file built on a PC to a release, and don't bundle .NET or PresentMon.

## It's public

This repository is public: every commit is published the moment it's pushed, and can't be
taken back. Check each change against the list below before committing, and push only when the
owner says so.

- **No personal details:** no real names (the one exception: the owner's name on the LICENSE
  copyright line and as commit author), email addresses, usernames, home paths (write paths as
  `%LOCALAPPDATA%` or relative), hardware serials, or which games the owner plays.
- **No links to the owner's other projects.** Don't name or describe them, in code, docs,
  comments or commit messages. A feature that reads another program's status file stays generic
  (a configurable path and format).
- **Commits use the GitHub noreply address** set in this repo's local git config, never a real
  email, and keep the `Co-Authored-By: Claude` line.
- **Play history and settings live in `app\data\`**, which is never committed. Test data and
  screenshots use made-up data (`--preview`).
- **No secrets, ever.** GitHub's secret scanning is on, but don't rely on it.
- **Licence:** MIT. Third-party code stays out of the repository (see README, "Third-party
  software").
