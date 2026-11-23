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
| `src/SkyCam.App` | Main WPF application |
| `src/SkyCam.Simulator` | Simulator WPF application |
| `src/SkyCam.Tools.CameraProbe` | Console tool for webcam characterisation |
| `tests/` | Unit tests and detector tests scored against simulated ground truth |

WPF and MVVM types belong only in `SkyCam.App` and `SkyCam.Simulator`.

## Build

Requires the .NET 10 SDK on Windows.

```
dotnet build SkyCam.slnx
dotnet test SkyCam.slnx
```

Package versions are managed centrally in `Directory.Packages.props`.

## Plan

See [docs/SkyCam-Project-Plan.md](docs/SkyCam-Project-Plan.md).
