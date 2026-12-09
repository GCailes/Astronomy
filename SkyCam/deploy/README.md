# Deploying SkyCam to another PC

Run `deploy\publish.cmd` (double-click, or from a terminal). It runs the tests, publishes every app into one folder,
and makes `artifacts\SkyCam-<version>-win-x64.zip`. Copy the zip to the target PC, unzip it anywhere
(e.g. `D:\SkyCam`) and double-click **Start SkyCam.cmd**. Nothing needs installing there.

Options: `publish.cmd -SkipTests`, `-Runtime win-arm64`, `-Configuration Debug`, `-OutputRoot <folder>`.

## Why self-contained

Each build carries its own copy of .NET 10 in the `bin` folder, so the target PC doesn't need .NET installed and
can't end up on a different .NET version from the one the apps were tested with. The cost is size (about 110 MB zipped
for all seven programs, because they share one copy), which doesn't matter on the target's 1 TB SSD.

Framework-dependent builds would be a few MB, but the target PC would first need the .NET 10 Desktop Runtime installed,
and kept up to date by hand.

## Layout

```
SkyCam-<version>-<runtime>\
    Start SkyCam.cmd   opens the launcher
    README.txt         install notes, version and commit
    scenarios\         simulator scenarios (the Simulator looks for this folder above its own)
    bin\               all the exes, side by side, so the launcher finds them next to itself
```

Settings, logs and recordings live outside this folder (`%LOCALAPPDATA%\SkyCam`, `%USERPROFILE%\SkyCam\recordings`),
so replacing the folder with a newer build keeps them.

## Adding an app

Add its project name to `$Apps` at the top of `publish.ps1`. All apps share `bin`, so they must use the same versions
of shared packages (central package management in `Directory.Packages.props` already ensures this).
