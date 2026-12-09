# Astronomy

One git repo for Gary's astronomy software. Each project is its own top-level folder:

| Folder | What it is |
|---|---|
| `SkyCam/` | All-sky camera software (.NET 10, WPF): live view, recorder, viewer, simulator, launcher. See `SkyCam/CLAUDE.md`. |
| `ScopeCam/` | Telescope app for two USB cameras (finder and eyepiece): live view side by side or alone, and recording, in one WPF app. Uses SkyCam's projects. See `ScopeCam/CLAUDE.md`. |

## Working in this repo

- Run git from the repo root (`C:\Repos\Astronomy`). Paths in commits start with the project folder, e.g. `SkyCam/src/...`.
- Remote: https://github.com/GCailes/Astronomy (public). Never commit secrets, keys or personal data.
- Several sessions may share this one working copy and switch branches in it. Run `git branch --show-current` right before every commit.
- Work goes straight on `main` (Gary, 2026-12-09: a single-developer project). Make a branch only for a good reason, such as a risky experiment, and merge it back into `main` when done. On 2026-12-09 all earlier branches were merged into `main` and deleted, locally and on GitHub.
- SkyCam's history was rewritten on 2026-12-07 to move it under `SkyCam/`, so commit IDs before that date differ from older notes.
- GitHub runs workflows only from the root `.github/`. `SkyCam/.github/workflows/build.yml` does not run until it is moved there (with paths adjusted).

## Working with Gary

- Explain things plainly, without jargon. Ask before big structural choices.
- On Windows PowerShell 5.1, `Get-Content`/`Set-Content -Encoding utf8` corrupts non-ASCII characters and adds BOMs. Edit files with an editor tool, or with `[IO.File]` and `UTF8Encoding($false)`.
