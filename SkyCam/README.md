# SkyCam

All-sky camera software for a 4K USB fisheye webcam: live view, recording, and detection of
meteors, aurora and (later) lightning. A separate simulator application generates synthetic
skies with ground truth so detectors can be developed and scored without clear nights.

Built with .NET 10, WPF and OpenCV (via OpenCvSharp5).

## Layout

| Project | Purpose |
|---|---|
| `src/SkyCam.Core` | Frames, interfaces, pipeline, detectors, events, storage (no UI) |
| `src/SkyCam.Capture.OpenCv` | Real webcam frame source and camera control |
| `src/SkyCam.Simulation` | Scene engine, scenarios, camera emulation, ground truth (no UI) |
| `src/SkyCam.Simulation.Link` | Shared-memory + named-pipe transport between simulator and app |
| `src/SkyCam.Simulation.Cli` | `skycam-sim`: headless scenario runner and detection scorer |
| `src/SkyCam.App` | Main WPF application |
| `src/SkyCam.Simulator` | Simulator WPF application |
| `src/SkyCam.Tools.CameraProbe` | Console tool for webcam characterisation |
| `tests/` | Unit tests and detector tests scored against simulated ground truth |
| `scenarios/` | Simulator scenarios (JSON) |

WPF and MVVM types belong only in `SkyCam.App` and `SkyCam.Simulator`.

## Build

Requires the .NET 10 SDK on Windows.

```
dotnet build SkyCam.slnx
dotnet test SkyCam.slnx
```

Package versions are managed centrally in `Directory.Packages.props`.

## Using the simulator

**Live, with the main app**

1. Start the Simulator:
   `dotnet run --project src/SkyCam.Simulator`
2. Choose a mode:
   - **Manual** is a plain night sky from the UTC start time shown. Use the sliders for sky brightness and noise, and
     the **Inject** buttons for a meteor, fireball, aircraft or satellite. Tick *Place by clicking the preview* to
     put the next one where you click.
   - **Autonomous** runs a scenario. Click **Load…** and pick one from `scenarios/`; the seed is filled in from the
     scenario.
   - **Mixed** runs a scenario and still lets you inject.
3. Set the speed (1 = real time, 0 = as fast as possible), then click **Start**. **Pause**, **Resume** and **Step**
   work while it runs. The ground-truth list shows every object as it appears.
4. Start SkyCam, choose **Simulator** as the source and click **Start**:
   `dotnet run --project src/SkyCam.App -- --Source Simulator --AutoStart true`
5. The *Camera control* panel sends exposure (log₂ seconds; 0 = 1 s, the maximum) and gain to the simulated camera.
   The image brightness, noise, trail length and frame rate respond as a real camera's would.

Both apps take a `--Channel <name>` option to run more than one pair. The Simulator also takes `--Scenario <file>`,
`--Mode`, `--Seed`, `--Speed` and `--AutoStart true`.

**Headless, for test footage and scoring**

```
dotnet run --project src/SkyCam.Simulation.Cli -- run --scenario scenarios/test-burst-10min.json --out D:\sim\burst
dotnet run --project src/SkyCam.App -- --Replay D:\sim\burst --Speed 10 --AutoStart true
dotnet run --project src/SkyCam.Simulation.Cli -- score --truth D:\sim\burst\groundtruth.jsonl --detections detections.jsonl --types meteor,fireball
```

`run` writes `frame_yyyyMMdd_HHmmss_fff.jpg` files (the Replay source reads the times from the names),
`groundtruth.jsonl` (one object per line: id, type, times, pixel track, peak magnitude) and `run.json`. Use
`--minutes`, `--start`/`--end`, `--max-frames`, `--every`, `--width`/`--height`, `--exposure`, `--gain` and
`--format png` to change it. A full night at 1 fps is about 54,000 frames (roughly 9 GB at 1080p).
`skycam-sim profile` prints the default webcam camera profile; its values are estimates until characterisation.

## Plan

See [docs/SkyCam-Project-Plan.md](docs/SkyCam-Project-Plan.md).
