# SkyCam

All-sky camera software for a 4K USB fisheye webcam: live view, recording, and detection of
meteors, aurora and (later) lightning. A separate simulator application generates synthetic
skies with ground truth so detectors can be developed and scored without clear nights.

Built with .NET 10, WPF and OpenCV (via OpenCvSharp5).

## Layout

| Project | Purpose |
|---|---|
| `src/SkyCam.Core` | Frames, interfaces, pipeline, detectors, events, storage (no UI) |
| `src/SkyCam.Capture.OpenCv` | Real webcam frame source and camera control (OpenCV; always decodes) |
| `src/SkyCam.Capture.FlashCap` | Webcam through FlashCap: the camera's own MJPEG bytes (passthrough), driver controls |
| `src/SkyCam.Simulation` | Scene engine, scenarios, camera emulation, ground truth (no UI) |
| `src/SkyCam.Simulation.Link` | Shared-memory + named-pipe transport between simulator and app |
| `src/SkyCam.Simulation.Cli` | `skycam-sim`: headless scenario runner and detection scorer |
| `src/SkyCam.Presentation` | WPF display code shared by the apps (bitmaps, throttled presenter, converters, themes) |
| `src/SkyCam.Dialogs` | Themed dialogs (open file, save file, select folder, message box, input box) that follow the app theme |
| `src/SkyCam.App` | Main WPF application |
| `src/SkyCam.Simulator` | Simulator WPF application |
| `src/SkyCam.Viewer` | Recordings viewer (WPF): browse, play, follow live, composites, export; never opens a camera |
| `src/SkyCam.Launcher` | Launcher panel (WPF): a button per app, starts it or brings it forward; theme drop-down |
| `src/SkyCam.Tools.CameraProbe` | Console tool for webcam characterisation |
| `tests/` | Unit tests and detector tests scored against simulated ground truth |
| `scenarios/` | Simulator scenarios (JSON) |

WPF types belong only in `SkyCam.App`, `SkyCam.Simulator`, `SkyCam.Viewer`, `SkyCam.Launcher`, `SkyCam.Presentation` and `SkyCam.Dialogs`, and MVVM-framework types only in the three apps.

## Build

Requires the .NET 10 SDK on Windows.

```
dotnet build SkyCam.slnx
dotnet test SkyCam.slnx
```

Package versions are managed centrally in `Directory.Packages.props`.

## The launcher

`SkyCam.Launcher` is a small panel with one button per app: **Live view** (SkyCam, which also records),
**Viewer** and **Simulator**, plus the shared *Theme* drop-down. Hover a button for what the app does. Building the
launcher builds the apps too.

- **One copy of each.** Every app (the launcher included) runs once per Windows user. Starting one that is already
  open, from the launcher, a shortcut or the command line, brings its window forward (restoring it if minimised)
  instead of opening a second copy. Command-line options given to that second start are not passed on. Only Live
  view opens the camera, so the Viewer and Simulator can run alongside it.
- **Only what is installed.** The launcher shows a button only for each app it finds (checked at start and each time
  the panel is brought forward); with none, it says so.
- **Finding the apps.** The launcher looks next to itself (all apps published to one folder), in a sub-folder named
  after the app (`SkyCam.Viewer\SkyCam.Viewer.exe`), then in each app's own build folder
  (`src\SkyCam.Viewer\bin\Debug\net10.0-windows\…` for a launcher in the matching Debug folder). A path under
  `programs` in the settings file, e.g. `"SkyCam.Viewer": "D:\\SkyCam\\SkyCam.Viewer.exe"`, overrides that.
- The panel remembers where you left it.

## Choosing a camera

Pick the **Camera** source, then the camera and its **Resolution**. That is all most runs need:

![Camera source in Dark: camera, resolution and the Advanced capture method](docs/screenshots/app-camera-panel-dark.png)

- **Camera.** Each entry shows the camera's name, what it can do (e.g. *4K MJPEG*) and its index.
- **Resolution** lists what the selected camera itself offers (read from the driver without opening it), largest
  first, e.g. `3840 × 2160 (4K) · MJPEG · 30 fps`. **MJPEG** means the camera compresses each frame to a JPEG: full
  frame rate, small files, and recordings keep the camera's own JPEGs. **YUY2** is uncompressed: USB limits it to a
  few frames per second at large sizes, so modes under 5 fps are left out and those under 15 fps are marked
  *slow*; recordings are compressed to JPEG by SkyCam. The default is the largest MJPEG mode (4K on the fisheye,
  720p on the laptop camera), and the choice is remembered for each camera. The frame rate shown is the most the
  mode allows; a long exposure lowers it (≈2 fps at the longest exposure on the fisheye).
- **Advanced** (collapsed) holds the **Capture method**. Leave it on **Standard (recommended)**: it reads the
  camera through FlashCap and saves the camera's own JPEGs, at low CPU and the full frame rate. **OpenCV -
  DirectShow** and **OpenCV - Media Foundation** are there for comparison and testing: they decode every frame (more
  CPU; recordings are re-compressed), and Media Foundation takes up to a minute or more to start at 4K and may not
  read exposure and gain back correctly. DirectShow and Media Foundation can number cameras differently; the
  camera list shows the index the chosen method opens. Recording works with every method.
- **Same name twice.** A second camera with the same name is listed as `HD USB CAMERA #2`.
- **Remembered.** The camera you pick (with each camera's resolution and the capture method) is saved by its device
  id (USB VID/PID and instance) and name in
  `%LOCALAPPDATA%\SkyCam\camera-selection.json`, not by index, and selected again on the next start, even if the
  indexes have changed. If it's missing, the drop-down shows it as **not connected** and Start says so; SkyCam never
  quietly switches to a different camera. Moved to another USB port, it is found again by name.
- **Plugging in and out.** The list refreshes by itself when a device is added, removed, enabled or disabled; the
  ⟳ button next to it refreshes on demand. With nothing remembered, the camera with the largest MJPEG mode (the
  4K fisheye rather than a laptop's built-in webcam) is pre-selected.
- **Command line.** `--Device 1` (an index) or `--Device "HD USB CAMERA"` (a name, `HD USB CAMERA #2`, or part of a
  name such as `--Device usb2.0`) picks the camera for that run without changing the remembered one. A part that
  matches several cameras is an error that lists them. (`--FlashCapDevice` still works as an older spelling.)
  `--Width 1920 --Height 1080` picks the camera's nearest mode, and `--CaptureMethod OpenCvDirectShow` (or
  `Standard`, `OpenCvMediaFoundation`) the method, both for that run only. The older `--Source FlashCap` means the
  camera with Standard capture, and `--Source Webcam` the camera with OpenCV (DirectShow, or Media Foundation with
  `--Backend Msmf`).

**Camera settings** appear while a camera runs. *Exposure time* lists each of the driver's steps as a time (e.g.
`1/17 s (step -3)`, up to ≈0.46 s on the fisheye, whose times were measured; other cameras show DirectShow's
nominal times); longer is brighter but gives fewer frames per second. *Gain* (0–255 on the fisheye) brightens
without slowing the frame rate, at the cost of noise. **Apply** sends both to the camera; **Read from camera**
shows what it is using.

![Camera settings in Dark](docs/screenshots/app-camera-settings-dark.png)

Night vision: [the Resolution list](docs/screenshots/app-camera-resolution-night-vision.png) ·
[camera settings](docs/screenshots/app-camera-settings-night-vision.png) ·
[a remembered camera that isn't connected](docs/screenshots/app-camera-picker-not-connected.png) (earlier layout)

The same list, with both indexes and the device paths, comes from `SkyCam.Tools.CameraProbe list` (which also checks that FlashCap's order matches OpenCV's DSHOW order). On the
development PC: `0: USB2.0 HD UVC WebCam` (laptop, 720p MJPEG) and `1: HD USB CAMERA` (fisheye, 4K MJPEG), the same
in DSHOW and MSMF.

## Recording a night

Live view records. With the Standard capture method and an MJPEG resolution it saves the camera's own JPEG frames
unchanged (FlashCap MJPEG passthrough, no decoding or re-encoding) to `<root>\YYYY\YYYY-MM-DD\continuous\frame_yyyyMMdd_HHmmss_fff.jpg` (UTC names; the folder is the
*night* date, so one dusk-to-dawn session stays in one folder). Each session also writes, in the night's `logs`
folder, `recording_<id>.json` (settings, source, software, start/stop, frames, bytes, coverage, gaps),
`recording_<id>.csv` (one line per frame: time, bytes, exposure, gain, interval, gap) and `recording_<id>.log`.

**Setting up once.** Choose **Camera** (Standard capture, an MJPEG resolution), press **Start**, and set the
exposure and gain under *Camera settings* (for a night: exposure 0 ≈ 0.47 s and gain 200); the camera keeps them
after SkyCam closes. In the *Recording* panel set the folder, the minimum free space (e.g. 50 GB) and, for a
dusk-to-dawn night, **Only while it is dark** with your latitude and longitude (east positive) and the Sun altitude
(−12° is nautical dusk to dawn). The line under it says when recording will start or stop. All of this is remembered
in `%LOCALAPPDATA%\SkyCam\live-settings.json`.

**Recording.** Press **● Record**. The window switches to the **quiet view**: a large clock (click it for UTC or
local time) and the recording status, with no picture. The quiet view decodes no frames for display, so a long
night costs little CPU and memory. **Show picture** (or Ctrl+Shift+Q) brings the full window back while recording
carries on, and **Quiet view** in the top bar returns to it. The theme (Night vision included) is the same in both.

![The quiet view in Night vision](docs/screenshots/app-quiet-view-night-vision.png)

- **Waiting for dark.** Outside the dark schedule the camera stays open and nothing is saved; recording starts by
  itself at dusk and stops at dawn.
- **Camera dropouts.** If the camera stops delivering frames while recording (e.g. the USB cable is pulled), Live
  view looks for it every 10 s, by device id and then by name (so a re-plug into another port is found), and records
  again as soon as it is back, in a new session.
- **Disk full.** Recording stops when free space falls below the minimum.
- **Stopping.** Record off, Stop or closing the window finishes the session's files.

**Unattended start** (a shortcut, or a scheduled task at log-on), using the saved settings:
`SkyCam.App.exe --Source Camera --Record true --AutoStart true` (add `--Quiet false` to keep the picture). If the
camera is not ready yet it keeps trying every 10 s. Options given here are for that run only: `--RecordRoot`,
`--RecordFps`, `--MinFreeGb`, `--Schedule true|false`, `--Latitude`, `--Longitude`, `--SunAltitude`, `--Device`.

- At exposure 0 and gain 200 (desk scene) a frame is ~0.32 MB, ~2.5 GB per hour, **~35 GB per 14-hour night**.
  Dark, noisy night frames may compress differently, so check the sidecar's `averageFrameBytes` after the first night.

**Every frame is the default, on purpose.** At exposure 0 the camera exposes for ~0.46 s of every ~0.47 s, so
saving every frame records ~98 % of the time (the sidecar's `coverage`). A target fps of 1 would throw away every
other frame and leave about half of each second unrecorded, which loses meteors. Set a target fps only when you want
a sparse time-lapse.

**Play a recorded night back** with the Replay source (it reads the times from the file names):
`dotnet run --project src/SkyCam.App -- --Replay D:\SkyCam\recordings\2026\2026-12-13\continuous --Speed 60 --AutoStart true`

## Viewing recordings

`SkyCam.Viewer` reviews what Live view recorded. It only reads files (shared, never locked) and never opens a
camera, so it can run while Live view is recording.

```powershell
dotnet run -c Release --project src\SkyCam.Viewer -- --Root D:\SkyCam\recordings
```

- **Browse.** Pick the recordings root (**Browse…**; it is remembered). The tree lists nights, newest first, and
  their sessions: time span, frames, size, coverage, gaps, exposure and gain. Images that no session sidecar
  accounts for (e.g. a folder from `skycam-sim run`) appear as "(no sidecar)" sessions.
- **Play.** ▶ / ❚❚, speed 1×–600× or **Max** (every frame, as fast as it decodes), ◀| |▶ to step a frame, and the
  slider to scrub by time; gaps are marked in red under it. Keys: Space, ←/→, Home/End. Frames are decoded at half
  size for display (4K) with the neighbours prefetched, and again at full size once you pause.
- **Frame panel.** File, local and UTC time, bytes, exposure (driver value and seconds), gain, and the mean and σ of
  the grey levels.
- **Zoom.** Fit or 100 % (one camera pixel per screen pixel), mouse wheel to zoom, drag to pan, double-click to
  toggle.
- **● Follow live** opens the newest session under the root and keeps showing its latest frame and counts while the
  recorder writes it; it moves to a new session when the recorder starts one. Stepping or scrubbing pauses the
  follow; **⏭ Live** catches up again. Partly written files are skipped until they are complete.
- **Max-pixel composite.** Set the range with *Start = this frame* / *End = this frame* (or *Whole session*), then
  **Build composite**: the brightest value of every pixel over the range, so a meteor leaves its whole track in one
  still. It is saved to the output folder as `composite_max_<start>-<end>.png` with a `.png.json` sidecar (session,
  range, frames used, camera).
- **Export this frame** copies the original JPEG unchanged, or saves a full-size PNG, to the output folder
  (default `%USERPROFILE%\SkyCam\exports`; **Open** shows it in Explorer).

Command line: `--Root <folder>`, `--Session <recording_*.json | recording_*.csv | folder of frames>`,
`--Output <folder>`, `--Follow true`. For example, to watch tonight's recording as it happens:
`dotnet run --project src\SkyCam.Viewer -- --Root D:\SkyCam\recordings --Follow true`.

The App's Replay source can still play a recorded folder too.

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

`run` writes **the same files the recorder writes**, so the Viewer, the Replay source and (later) detection treat
simulated footage exactly like a real night. `--out` is a recordings root:

```powershell
dotnet run -c Release --project src\SkyCam.Simulation.Cli -- run --scenario scenarios\fisheye-periodic-meteors-1h.json --out D:\SkyCam\sim
dotnet run -c Release --project src\SkyCam.Viewer -- --Root D:\SkyCam\sim
```

- Frames go to `<out>\YYYY\YYYY-MM-DD\continuous` (the night's date, as the recorder does), and the night's `logs`
  folder gets the recorder's `recording_<id>.json`, `.csv` and `.log` (written by the recorder's own code, with
  simulated times), plus two files of the simulator's own:
  - `groundtruth_<id>.jsonl`: one line per object (meteor, fireball, aircraft, satellite): id, type, label
    (`sporadic`, `periodic`, a shower's name…), start and end time, peak magnitude, pixel track over time, and
    `bounds`, the pixel box it covers (track plus a 10 px margin). A detector's "area of interest" should overlap it.
  - `simulation_<id>.json`: the run summary and the full scenario with its seed, to make the same footage again.
- **Periodic meteors**: `"periodic": { "intervalSeconds": 30, "jitterSeconds": 5 }` under `meteors` in a scenario,
  or `--meteor-every 30` (and `--meteor-jitter 5`) on the command line, adds a meteor on a regular beat, with a
  random place, direction, speed and brightness, on top of the random sporadic meteors. They're labelled `periodic`
  in the ground truth. The first comes half an interval after the start.
- `scenarios/fisheye-periodic-meteors-1h.json` matches the real recorder run: 4K, exposure 0 (0.46 s), gain 200,
  every frame (about 2.1 fps), a meteor every 30 s ± 5 s, a few sporadic meteors, aircraft and satellites. At 4K it
  renders at about 5.5 fps, so an hour (7,800 frames, about 5.5 GB) takes about 25 minutes. Add `--minutes 10`, or
  `--width 1920 --height 1080`, for quicker runs. Simulated JPEGs are about 0.7 MB at 4K, twice a real desk-scene
  frame, because the simulated noise compresses less well; the noise values are still estimates.
- `--layout flat` writes the older single folder instead: frames, `groundtruth.jsonl` and `run.json` (and allows
  `--format png`). The Viewer lists it as "(no sidecar)".
- Other options: `--minutes`, `--start`/`--end`, `--max-frames`, `--every`, `--seed`, `--width`/`--height`,
  `--exposure`, `--gain`, `--min-free-gb` (default 5). `skycam-sim profile` prints the default webcam camera profile.

Scoring detections against the ground truth:
`dotnet run --project src/SkyCam.Simulation.Cli -- score --truth <logs>\groundtruth_<id>.jsonl --detections detections.jsonl --types meteor,fireball`

## Themes: Light, Dark and Night vision

SkyCam, the Viewer, the Simulator and the launcher share three themes. **Dark** is the default. Switching theme in
any of them switches all the open ones.

| Theme | What it looks like |
|---|---|
| **Light** | The stock Windows look the apps had before. |
| **Dark** | Neutral dark greys, light grey text and one blue accent. The sky image keeps its colours. |
| **Night vision** | Red on black only, to keep your dark adaptation at the telescope: no white, green or blue pixels anywhere, the title bar and the sky image included. |

**Switching:** use the *Theme* drop-down at the top right of each window, or the hotkeys:

| Keys | Action |
|---|---|
| **Ctrl+Shift+N** | Night vision on, or back to the theme you had before |
| **Ctrl+Shift+D** | Dark, or Light if already Dark |

The switch is immediate, with no restart. The choice is shared by all three apps and remembered in
`%LOCALAPPDATA%\SkyCam\theme-settings.json`, so an app opened at night starts in night vision rather than flashing a
bright window. `--Theme Light|Dark|NightVision` on any app's command line picks a theme for that run only.

**In night vision:**

- The sky image is shown as its brightness in the red channel only. This happens only on screen: recordings,
  exported JPEGs/PNGs and composites keep their real colours.
- Two sliders next to the drop-down dim the **UI** (controls and text, down to 20 %) and the **Image** (down to 5 %).
  Both are remembered.
- Status colours are shades of red rather than green, amber and red: OK is the dimmest, warnings brighter, errors
  full red, and warning and error notes are also semi-bold. Timeline gaps in the Viewer are full red on a dim track.
- File pickers, folder pickers and message boxes are SkyCam's own (`SkyCam.Dialogs`), so they follow the theme too,
  including red-only night vision with its own red title bar. They remember the last folder each app used.

![SkyCam Viewer in night vision](docs/screenshots/viewer-night-vision.png)

More: [App in night vision](docs/screenshots/app-night-vision.png),
[Simulator in night vision](docs/screenshots/simulator-night-vision.png),
[Viewer in Dark](docs/screenshots/viewer-dark.jpg), [App in Light](docs/screenshots/app-light.jpg),
[file picker in night vision](docs/screenshots/dialog-open-night-vision.png),
[message box in night vision](docs/screenshots/dialog-message-night-vision.png).

For developers: the palettes are `src/SkyCam.Presentation/Themes/Light.xaml`, `Dark.xaml` and `NightVision.xaml`
(the same `Theme.*` brush keys in each); `Themes/Controls.xaml` styles every control from those keys; and
`Theming/ThemeManager` swaps the palette at run time. Use `{DynamicResource Theme.…}` for any colour, never a literal:
a test fails on hard-coded colours in the app windows, and on any green or blue in `NightVision.xaml`. A window-level
implicit style must be `BasedOn="{StaticResource {x:Type …}}"` or it hides the themed template.

**Adding a theme:** copy one of the palettes in `src/SkyCam.Presentation/Themes/` to a new file (say `Ocean.xaml`),
change its colours, and add one line to the built-in list in `Theming/AppTheme.cs` (`ThemeRegistry`): its id, the
name shown in the drop-down, the palette file, whether it is dark, and whether it is a night-vision theme (red only;
dimmable; Ctrl+Shift+N goes to it). The drop-down, the saved setting, `--Theme Ocean`, every window and the dialogs
then pick it up. Tests check that every palette has the same keys and is registered, and that night-vision palettes
are red only. Another assembly can call `ThemeRegistry.Register(...)` with its own palette before
`ThemeManager.Initialize` instead.

**Dialogs:** use `ThemedOpenFileDialog`, `ThemedSaveFileDialog` and `ThemedFolderDialog` (`SkyCam.Dialogs.Files`;
the same properties as the `Microsoft.Win32` ones), and `ThemedMessageBox` / `ThemedInputBox`
(`SkyCam.Dialogs.Messages`), never the Windows dialogs. They draw only `Theme.*` colours, so they need no change for
a new theme.

## Plan

See [docs/SkyCam-Project-Plan.md](docs/SkyCam-Project-Plan.md).
