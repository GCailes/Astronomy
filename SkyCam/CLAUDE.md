# SkyCam

All-sky camera software for a 4K USB fisheye webcam. Project layout, build and usage are in `README.md`; the plan, phase status and backlog are in `docs/SkyCam-Project-Plan.md`. Keep both up to date when a phase or feature lands.

## Build and test

```
dotnet build SkyCam.slnx
dotnet test SkyCam.slnx
```

Requires the .NET 10 SDK on Windows. Packages are managed centrally in `Directory.Packages.props`.

## Architecture rules

- WPF types only in `SkyCam.App`, `SkyCam.Simulator`, `SkyCam.Viewer`, `SkyCam.Launcher`, `SkyCam.Presentation` and `SkyCam.Dialogs`. MVVM-framework types only in the apps. `SkyCam.Core` and `SkyCam.Simulation` have no UI.
- Every app is single-instance per user (`SkyCam.Core.Processes.SingleInstance` plus `SingleInstanceApp` in Presentation): a second start brings the first copy forward and exits.
- Recording lives in Live view (`SkyCam.App`); the separate console Recorder was removed on 2026-12-09 at Gary's request. Record switches to the quiet view (large seven-segment clock and status, no frames decoded for display); Show picture / Ctrl+Shift+Q switch back. Live view also has the dark schedule (`SunBelowSchedule`), reconnect after a camera dropout while recording, and remembers its recording settings in `%LOCALAPPDATA%\SkyCam\live-settings.json` (command-line options are for that run only).
- `SevenSegmentDisplay` (in `SkyCam.Presentation.Controls`) is shared with ScopeCam's toolbar clock.

## Night vision (most important UI rule)

Gary uses the apps at night while dark-adapted. Themes are Light, Dark (default) and Night vision, which must stay strictly red on black. Any white or coloured UI breaks dark adaptation.

- New UI colours only via `{DynamicResource Theme.*}`. Never hard-code colours.
- Themes are listed in `ThemeRegistry` (`src/SkyCam.Presentation/Theming/AppTheme.cs`). A new theme is one palette XAML file in `Themes/` plus one registry line.
- Every file/folder picker and message box goes through `SkyCam.Dialogs` (`ThemedOpenFileDialog`, `ThemedSaveFileDialog`, `ThemedFolderDialog`, `ThemedMessageBox`, `ThemedInputBox`). Never use the Windows dialogs: they cannot follow night vision.
- A theme change in any open app switches all open apps (`ThemeManager` watches `theme-settings.json`, with a 2 s timestamp poll as backup).

## Launcher

- `SkyCam.Launcher` shows a button only for apps present on the machine, checked at start and when the panel is activated.
- It looks for each exe next to itself, then in a `<Project>\` sub-folder beside it, then in each project's own `bin\<Config>\<tfm>` folder, or a `programs` path override.

## Simulator and detection

There is no real night data yet, so detectors are built and scored against simulated footage.

- `skycam-sim run --scenario <json> --out <root>` writes the recorder's own folder layout, plus `groundtruth_<id>.jsonl` and `simulation_<id>.json` in the night's `logs` folder. `--layout flat` gives a single folder.
- Periodic meteors: `meteors.periodic` in a scenario, or `--meteor-every` / `--meteor-jitter`. Ground-truth records carry `bounds` (pixel box, track plus 10 px margin) for scoring areas of interest.
- `scenarios/fisheye-periodic-meteors-1h.json` matches the real recorder settings (4K, exposure 0, gain 200).
- Score detectors with `skycam-sim score`.

## Deployment

The target is a separate Windows PC; no installer, just a zip. `deploy\publish.cmd` (branch `deploy/publish-script`) runs the tests, publishes every app self-contained for win-x64 into one shared `bin` folder and zips it to `artifacts\`. When adding an app, add its project name to `$Apps` in `deploy\publish.ps1`.
