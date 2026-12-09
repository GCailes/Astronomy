# SkyCam – Project Plan

*Prototype all-sky camera for meteor and aurora capture, with lightning as a side project.*
*Created 23 November 2026. This is a living document; update it as decisions are made.*

## Status (26 Nov 2026)

**Phases 0, 1 and 2 are done. Phase 3 Step 1 (Enumerate) is done** on the real 4K fisheye; the bench tests, the night sweep and the dark frames are still to do. **Phase 5 is partial: a basic recorder is done**, so real nights can be recorded before the Geminids. **A separate recordings viewer (`SkyCam.Viewer`) is done**, and all three apps have **Light, Dark and Night vision themes**; the recorder will be scaled back later, so App/Viewer overlap is expected for now. Phase 2 covers the meteor-first scope; the rest of the scene list is deferred (see below).

- The repo is local only, at `C:\Repos\SkyCam`, with no remote yet.
- `main` holds the plan commit. `phase0/solution-scaffold` holds the scaffold: `SkyCam.slnx`, .NET SDK 10.0.402, central package management, `TreatWarningsAsErrors`, xUnit tests and a GitHub Actions `build.yml`.
- `phase1/skeleton` (branched from `phase0/solution-scaffold`) holds Phase 1:
  - `SkyCam.Core`: `Frame` (owns its `Mat`; `IDisposable`), `IFrameSource`, `ICameraControl`, `IDetector`, `CameraSettings`, `CameraCapabilities`, `DetectionEvent`; `DropCountingChannel` / `FrameChannel` (bounded, counts and disposes dropped frames); `RecordingLayout` (§9.6 item 7 folders, night date from `TimeProvider`); JSON sidecars (`SidecarWriter`); `ReplaySource` (video file or image folder, real-time or accelerated, loop, timestamps from file names).
  - `SkyCam.Capture.OpenCv`: `OpenCvWebcamSource` (DSHOW/MSMF, device index, requested size and FOURCC, own capture thread, settings read-back, fault on disconnect).
  - `SkyCam.App`: generic host + DI, source picker (webcam or replay), Start/Stop, live view throttled to 1–5 fps, fps / dropped / applied settings. Command-line options `--Replay <path> --Speed <x> --Device <n|name> --Backend DShow|Msmf --AutoStart true`.
  - 37 tests in `SkyCam.Core.Tests` (replay order/sequence/timestamps/paced timing with `FakeTimeProvider`, video replay, sidecar round-trip, folder layout, drop counting).
- `phase2/simulator` (branched from `phase1/skeleton`) holds Phase 2:
  - `SkyCam.Simulation` (UI-free). `SkyScene` renders in electrons through an equidistant 170° fisheye: twilight from the Sun's position, a light-pollution dome and airglow, a seeded random star field that turns with sidereal time (scintillation, extinction), and sensor noise (read, shot, dark current, hot pixels, black level, vignetting, optional JPEG). Moving objects: meteors (0.1–3 s, rise/peak/flares, colour, short train), fireballs (bloom, fragmentation flares), aircraft (steady lights plus strobe) and satellites (steady, occasional flare). Ground truth is written as JSON lines (id, type, start/end, pixel track, peak magnitude, parameters).
  - Also in `SkyCam.Simulation`: `SimulationEngine` + `InProcessSimSource` (speed, pause, step, end time). `CameraProfile` (JSON) + `EmulatedCamera` (`ICameraControl`): brightness, noise and motion blur follow exposure and gain, exposure is capped at 1 s, long exposures lower the frame rate, auto-exposure follows the sky, and profile quirks apply. `Scenario` (JSON) + `ScenarioDriver`: a dusk-to-dawn timeline with sky-brightness keyframes, sporadic-rate keyframes, fireballs, showers with a radiant, aircraft and satellites (only while sunlit); the whole night's events come from the seed up front. `HeadlessRunner` and `Scorer`.
  - The default webcam profile (`src/SkyCam.Simulation/Profiles/webcam-4k-fisheye.json`) is all estimates, listed under `toBeMeasured`, until Phase 3.
  - Sample scenarios in `scenarios\`: `geminids-2026-suburban.json` (13–14 Dec dusk to dawn; the Geminid peak time is approximate) and `test-burst-10min.json`.
  - `SkyCam.Simulation.Link`: frames through a named memory-mapped ring of slots (a seqlock per slot), control and metadata as JSON lines over a named pipe; server, client and `SimulatorLinkSource` (`IFrameSource` + `ICameraControl`).
  - `SkyCam.Simulator` (WPF): preview; manual mode (sky and noise sliders, inject meteor/fireball/aircraft/satellite at random or by clicking the preview), autonomous mode (scenario, seed, speed, play/pause/step) and mixed mode; serves frames over the link; live ground-truth list.
  - `SkyCam.Simulation.Cli` (`skycam-sim`): `run` (headless at full speed: frames, `groundtruth.jsonl`, `run.json`), `score` and `profile`.
  - `SkyCam.App`: "Simulator" in the source picker (`--Source Simulator --Channel <name>`), and a camera-control panel (auto exposure, exposure, gain, apply, read back) for any controllable source.
  - Core additions: `TrackPoint`, `DetectionEvent.Track` (for scoring) and `SimulatorSourceRequest`.
  - 67 tests in `SkyCam.Simulation.Tests` (determinism, meteor along its logged track, noise statistics, projection, camera emulation, scenarios, link round trip, scorer, headless run and replay); 105 tests in total.
- The build has 0 warnings (Debug and Release) and all tests pass.
- Verified by running the app (Phase 1): replay of a generated image folder at 1× and 10× (correct fps, 0 dropped, looping timestamps), the laptop webcam on DSHOW (2592 × 1944 at ~9.4 fps; the driver reports no fps/FOURCC), and a clear error for a missing device. Not yet verified: the 4K fisheye camera itself, MSMF on a real device, and a real USB disconnect.
- Verified by running the apps (Phase 2):
  - The Simulator ran the test-burst scenario, and SkyCam.App on "Simulator" showed it live at 1 fps with 0 dropped.
  - Setting exposure −4 in the App darkened the simulated image and raised the frame rate to ~15 fps (1/16 s exposures).
  - A random fireball injection appeared in the preview and in the ground-truth list.
  - `skycam-sim run` rendered the 10-minute scenario (600 frames at 1080p) in 40 s, and SkyCam.App replayed that folder at 10× with the simulated timestamps.
  - Not yet verified by hand: placing an injection by clicking the preview.
- `phase3/camera-probe` (branched from `phase2/simulator`) holds Phase 3 Step 1. Full findings are in `docs/characterisation-results.md`; the raw data is in `docs/characterisation/`.
  - The camera is "HD USB CAMERA" (USB 32E4:0317), at OpenCV index 1 on both DSHOW and MSMF. It behaves as USB 2: MJPG up to 3840 × 2160 at 20–28 fps; YUY2 4K at ~1 fps.
  - **Maximum exposure is ≈0.47 s, not 1 s.** The exposure value doubles per step from −13 to 0, but 0 ≈ 0.46 s (seconds ≈ 2^(value − 1.12)).
  - Exposure, gain, brightness, contrast, gamma, saturation, hue, sharpness, white balance and digital zoom all work. Backlight compensation and focus have no visible effect (fixed focus). MSMF's read-back is stale for every control, and MSMF can't turn auto white balance off.
  - MJPEG passthrough is **not** possible through OpenCV on either backend, so the camera's MJPEG bytes per frame are still unknown (FlashCap or a Media Foundation source reader is needed).
  - Backend quirks, fixed in `OpenCvWebcamSource`: DSHOW needs the size before the FOURCC (otherwise it silently drops to YUY2 at 1 fps); MSMF breaks if any FOURCC is set; manual exposure is `AUTO_EXPOSURE = 0` (MSMF treats 0.25 as auto); the open timeout is now 120 s (MSMF takes ~70 s to the first 4K frame).
  - MSMF repeats frames when the camera is slower than 30 fps, so its fps counts are inflated. **DSHOW is the recommended backend for now.**
  - The image fills the whole 16:9 frame (no fisheye circle). The out-of-focus blobs are most likely dust or smears on the perspex dome, not the lens (side-lit specks, not ghost reflections); a dome on/off/rotated test would confirm (parked: the dome is hard to remove).
  - `SkyCam.Tools.CameraProbe` is a real tool: `list`, probe (`--device --backend dshow|msmf|both --out --quick`), `reanalyse` and `restore`. It restores every driver setting on exit, Ctrl+C or an exception. There are 44 tests in `SkyCam.Tools.CameraProbe.Tests`.
  - The webcam emulation profile now has the measured modes, exposure (`log2Offset` −1.12, `maxSeconds` 0.47), gain range (0–255) and quirks. The sensor noise values are still estimates.
  - SkyCam.App on the fisheye at 3840 × 2160 MJPG: DSHOW gave ~21 fps with 0 dropped over 30 s, and manual exposure and gain from the camera panel take effect and read back. MSMF also gave 0 dropped, but its 30 fps includes repeated frames and its read-back is stale.
  - 150 tests in total (Core 37, Simulation 68, CameraProbe 44, Detection 1), all passing. The build has 0 warnings (Debug and Release).
- `phase5/basic-recorder` (branched from `phase3/camera-probe`) holds the basic recorder (part of Phase 5):
  - `SkyCam.Capture.FlashCap`: `FlashCapWebcamSource` (FlashCap 1.13, DirectShow). Picks the device by name or index and the 3840 × 2160 MJPEG mode, and puts the **camera's own JPEG bytes** in `Frame.Encoded`. It reaches 30 fps at 4K (OpenCV, which always decodes, managed ~21). Timestamps come from `TimeProvider`; it uses a bounded channel with drop counting (plus gaps in FlashCap's frame index), and a watchdog faults it when frames stop.
  - Camera control: FlashCap 1.13 has no public control API, so `DirectShowCameraControl` sets exposure, auto exposure and gain through the driver's `IAMCameraControl` / `IAMVideoProcAmp`. **This works live while FlashCap streams** (verified: exposure 0 → 2.13 fps, −8 → ~28 fps). OpenCV can't open the device while FlashCap has it. Read-back is the driver's own and includes the auto flag; under auto the exposure is reported as unknown. Settings stick: the driver kept them between the recorder, the App and OpenCV. It also takes snapshots and restores.
  - `Frame.FromEncoded`: frames hold only the JPEG bytes and decode on first access to `Image`, so only the live view (and later detectors) pay for decoding.
  - `SkyCam.Core.Recording.ContinuousRecorder` (UI-free):
    - Writes the JPEG bytes unchanged to `<root>\YYYY\YYYY-MM-DD\continuous\frame_yyyyMMdd_HHmmss_fff.jpg` (the night date; UTC names that `ReplaySource` parses), on a background queue that drops and counts frames rather than stalling capture.
    - **Every frame is kept by default.** A target fps is an option, but decimating leaves gaps: at exposure 0 the camera exposes ~98 % of the time.
    - Per session it writes a JSON sidecar (camera settings, source, software version, start/stop, frames, bytes min/avg/max, **coverage** = Σ exposure ÷ wall time, and **gaps**, i.e. intervals over 1.5× the expected one), a CSV per frame (time, bytes, exposure, gain, exposure seconds, interval, gap) and a log.
    - A disk-space guard (minimum free GB) stops recording cleanly. An optional schedule records while the Sun is below −12° (nautical dusk to dawn) for a configured latitude and longitude; the Sun-position code moved to `SkyCam.Core.Astronomy`, and the simulator uses it.
  - `SkyCam.Recorder` (console, unattended): device, size, exposure, gain, fps, root, min free GB, schedule and lat/long, duration and `--restore-settings`. Ctrl+C or closing the window stops it cleanly, and it reopens the camera if frames stop.
  - `SkyCam.App`: a "FlashCap (MJPEG passthrough)" source, and a *Recording* panel (Record toggle, folder, target fps, min free GB) with a status line (frames, MB, MB/frame, coverage, gaps, free space, drops). Command line: `--Source FlashCap --Record true --RecordRoot <dir>`.
  - Measured on the real camera (indoors, desk scene, 2 min each, every frame):
    - Exposure 0 and gain 200: 2.10–2.15 fps, 302/324/360 KB per frame (min/avg/max), 97.6 % coverage, 0 drops, 0 gaps, under 1 % of one core.
    - Exposure −5 and gain 100: 30.0 fps, 346/358/365 KB, 43 % coverage, 0 drops, ~7 % of one core.
    - That is **~2.5 GB/hour and ~35 GB per 14-hour night** at exposure 0 (§9.2). The recorded folder replays in SkyCam.App (2.12 fps, original timestamps, 0 dropped), and the App's own FlashCap source recorded with the toggle (30 fps, 0 dropped).
    - Afterwards the camera was put back to the exposure −3 and gain 10 that were found at the start. The auto-exposure flag found then wasn't readable through OpenCV, so it was left at manual.
  - 175 tests in total (Core 62, Simulation 68, CameraProbe 44, Detection 1), all passing; 0 warnings. The new Core tests cover decimation, file naming and the night folder, sidecar and CSV contents, the disk guard, the schedule window, coverage and gaps, the background queue's drops and lazy decoding.
- `viewer/recordings-viewer` (branched from `phase5/basic-recorder`) holds the **recordings viewer**, a separate application. The recorder and `SkyCam.App` are unchanged in behaviour. **The recorder's scope will be scaled back later, so App and Viewer overlap for now, on purpose.**
  - `SkyCam.Core.Recordings` (UI-free): `RecordingIndex` (scans `Root\YYYY\YYYY-MM-DD`, finds sessions from the `logs\recording_*.json` sidecars, lists images no sidecar accounts for, opens a sidecar/CSV/folder, finds the newest session), `SessionCsvParser`/`SessionCsvTail` (the per-frame CSV, by column name, incrementally), `FrameIndex` (time ↔ frame, gaps and coverage by the recorder's rule), `SessionTail` (follows a live session), `SharedFile` (read-only, `FileShare.ReadWrite | Delete`, retries, JPEG end-marker check), `MaxPixelComposite`, `ImageStatistics` and reduced-size decoding. It lives in Core rather than a new `SkyCam.Model` project because the types it reads (`RecordingSessionInfo`, `RecordingLayout`, `ExposureConversion`) are already in Core and are written by the recorder; a separate project would have meant moving them out from under the recorder.
  - `SkyCam.Presentation` (WPF library): `FramePreviewRenderer` and the generic converters moved here unchanged from App and Simulator (each had a copy), plus `MatBitmap` and `ThrottledImagePresenter` (newest image wins). App and Simulator keep their own throttled preview loops (left as is; the Viewer uses the presenter).
  - `SkyCam.Viewer` (WPF, CommunityToolkit.Mvvm): nights → sessions tree (frames, size, coverage, gaps, exposure/gain, span); playback at 1×–600× or as fast as frames decode, step, a time-based scrub slider with gaps marked in red, local and UTC time; frame info (file, time, bytes, exposure, gain, mean/σ); decoding on a worker at ½ size for 4K with prefetch around the playhead and a full-size decode when paused; zoom (fit, 100 %, wheel) and pan; Follow live; max-pixel composite over a range (PNG + JSON sidecar); export of the original JPEG or a full-size PNG. Command line `--Root --Session --Output --Follow`; the root, output folder and speed are remembered.
  - Verified on the real camera (26 Nov, indoors by day): a 2-minute recording at exposure 0 (249 frames, 97.6 % coverage, 0 gaps, 0 write errors) followed live from 15 s in (the latest frame and counts kept up; stepping back paused the follow, ⏭ Live caught up), then browsed, played at 1×/10×/max (~32 fps of 4K), scrubbed, stepped, zoomed, composited (249 frames in 1.3 s) and exported. A second, 1-minute recording started while the Viewer was already following: it switched to the new session within seconds and refreshed the browser when the recorder stopped. The recorder restored the camera's 11 driver settings both times.
  - 202 tests in total (Core 89, Simulation 68, CameraProbe 44, Detection 1), all passing; 0 warnings.
- `ui/themes` (branched from `viewer/recordings-viewer`) adds **Light, Dark and Night vision themes** to App, Viewer and Simulator (README, "Themes"):
  - `SkyCam.Presentation/Themes`: three palettes with the same `Theme.*` brush keys (Light keeps the old look; Dark is neutral greys with one blue accent; Night vision is pure red on black, no green or blue anywhere) and `Controls.xaml`, implicit styles with full templates for every control the apps use (buttons, toggles, check/radio, text boxes, combo boxes and their pop-ups, sliders, progress bars, lists, tree, data grid, group box, tabs, expander, scroll bars, tooltips, menus, status bar), so no stock light chrome shows through. No third-party theme library.
  - `ThemeManager` swaps the palette at run time (no restart), themes each window (background, text, Ctrl+Shift+N / Ctrl+Shift+D) and colours the OS title bar through DWM (dark mode; Windows 11 caption/text/border colours). In night vision it uses a WPF-drawn red caption instead, because Windows draws its caption buttons white. The choice and two night-vision brightness sliders (UI, image) are shared by the apps (`%LOCALAPPDATA%\SkyCam\theme-settings.json`); default Dark; `--Theme` on every app.
  - The sky image follows: `FramePreviewRenderer` (through which every on-screen image passes) maps luminance to the red channel and dims it in night vision, and redraws the last image when the theme changes, so a paused frame switches at once. Recordings, exports and composites are untouched.
  - Hard-coded colours in the three apps (and the Viewer's timeline bar and image background) now come from the palette.
  - Verified by running each app in each theme at 150 % scaling and sampling every pixel of the window: in night vision **0 pixels with any green or blue** in all three apps, with the window alone, with a drop-down open and with a tooltip showing (also after switching at run time with the hotkeys and with the sliders dimmed). Windows' own dialogs (folder and file pickers, message boxes) can't be themed.
  - 235 tests in total (new `SkyCam.Presentation.Tests`: 33, covering the red mapping, settings persistence, no green/blue in `NightVision.xaml`, matching keys across palettes, and no literal colours in the app windows), all passing; 0 warnings.
- `skycam/recording-mode` (9 Dec 2026, branched from `scopecam/two-camera-app`) **rolls the console Recorder into Live view** and removes `SkyCam.Recorder` (project, tests, launcher button and `recorderArguments`, and the Live view / Recorder exclusion):
  - **Quiet view**: pressing Record shows only a large seven-segment clock (local or UTC, click to switch) and the recording status, and stops decoding frames for display. *Show picture*, *Quiet view* and Ctrl+Shift+Q switch back and forth; `--Quiet true|false` at start. The clock control moved from ScopeCam to `SkyCam.Presentation.Controls.SevenSegmentDisplay`, and the full view's top bar shows it too.
  - From the Recorder: the dark schedule (`SunBelowSchedule`, site and Sun altitude in the *Recording* panel, a line saying when recording starts or stops) and **reconnect after a camera dropout while recording** (every 10 s, by device id then name; a new session each time). An unattended start (`--Record true --AutoStart true`) also keeps trying if the camera isn't ready. Dropped: `--duration` and `--restore-settings`.
  - The recording folder, target fps, minimum free space, schedule, site and clock choice are remembered (`%LOCALAPPDATA%\SkyCam\live-settings.json`); command-line options apply to that run only.

**Deferred from Phase 2** (parts of §6.4 and §6.5 not yet built)

- The Moon (phase, position, glare) and clouds (drifting, moonlit).
- Aurora, lightning, and the nuisances: insects and birds, dew fogging, headlights.
- Camera faults: dropped frames, USB disconnect/reconnect, ignored settings, timestamp jitter.
- The camera's own noise-reduction smear, and a real star catalogue (the field is random).
- Overlay mode on real footage, a palette of saved injection presets, and per-injection parameter panels.
- Zero-copy reads on the receiving side of the link: frames are copied out of the ring into the `Frame`'s own `Mat`, and MJPEG bytes are not sent over the link.
- Measured sensor values: the webcam profile stays estimated until characterisation (Phase 3).

**Next steps**

1. Create `GCailes/SkyCam` on GitHub, push `main`, `phase0/solution-scaffold`, `phase1/skeleton`, `phase2/simulator` and `phase3/camera-probe`, and open the PRs.
2. Phase 3 Step 2 bench tests (`docs/characterisation-results.md`, "Still to do"): dark frames with the lens cap on (black level, read noise, hot pixels, gain dB per unit); controls and field of view with a light on. **Parked (open item, not a blocker):** the dome test (frames with the dome on, off and rotated) and cleaning the dome, because the dome is hard to remove; revisit when the camera is next opened.
3. **Record real nights** with Live view's Record and quiet view (see the README, "Recording a night") before the Geminids on 13–14 Dec; those nights are a test corpus and a first night sweep (§7.3) at once. After the first night, check the sidecar's bytes per frame and coverage on real night frames and update §9.2. An 8-hour run is also the long-run stability test (§7.2). Review the nights in `SkyCam.Viewer` (max-pixel composites over each hour are a quick first look for meteors).
4. Phase 4 meteor detection, scored with `skycam-sim score` against simulated nights.
5. The rest of Phase 5: the retention/quota manager (needed before the 1 TB SSD fills, ~20 winter nights; §9.6), the nightly summary, and cloud-aware recording (backlog, below).

**Backlog**

- **Cloud-aware recording** (Phase 5). Detect an overcast sky and cut the saved frame rate.
  - Possible methods:
    - star count per frame against the clear-sky baseline from the night sweep
    - sky background brightness and uniformity (cloud lit by light pollution is brighter and smoother)
    - frame-to-frame correlation of the cloud texture
    - optionally an external cloud sensor or a weather feed
  - Behaviour: when overcast, save e.g. 1 frame per N seconds plus a low-rate keogram/timelapse. Keep the in-memory pre-trigger buffer so a sudden clearing isn't lost, and switch back to every frame within seconds of clearing. Use hysteresis so it doesn't flap.
  - Lightning (Phase 7) wants the opposite under overcast storm skies, so the lightning detector must be able to override it.
- `SkyCam.Tools.CameraProbe` and `SkyCam.Capture.FlashCap` each have their own copy of the DirectShow control interop. Merge them when the probe next changes.
- **Viewer / App overlap**: the App can still replay a recorded folder; the Viewer reviews recordings. App and Simulator each keep their own throttled-preview loop rather than `ThrottledImagePresenter`; move them over when they are next touched.
- The recorder replaces its session sidecar with `File.Move(temp, sidecar, overwrite)`. If a reader (the Viewer, every 5 s while following) has the sidecar open at that instant, Windows refuses the replace; the recorder logs it and writes again 30 s later. Not seen in testing; if it shows up, have the recorder retry the move once.
- The Viewer's browser tree is a snapshot: while following, it refreshes when the session stops or a new one starts, not with every frame.

**Phase 1 design notes** (small departures from the §5.2 sketch)

- `Frame` is a class, not a record, so a `with` copy can't share ownership of the `Mat`. Whoever reads a frame from a channel disposes it; channels dispose frames they drop; `Frame.Clone()` makes an independent copy.
- `IFrameSource` also exposes `DroppedFrames` and a `Faulted` event, and completes `Frames` with the exception on failure. Sources are single-use (start once, then stop).
- View models create sources through `IFrameSourceFactory` (in Core), implemented in the app's composition root.
- `RecordingLayout` uses the *night* date: times before 12:00 local belong to the previous evening's folder, so one dusk-to-dawn session stays in one folder (configurable; 0 gives calendar dates).
- Sidecars are written next to the product as `<product>.json`, atomically.

**Phase 2 design notes**

- The scene works in electrons and converts to 8-bit output levels with the camera's gain, so exposure and gain change brightness, noise and motion blur physically. A frame's timestamp is the start of its exposure.
- Randomness comes from a small seeded generator (xoshiro256\*\*) with derived streams, plus OpenCV's `RNG` for per-pixel noise, so the same seed gives identical frames.
- Scenario events are generated for the whole night when a run starts, so they don't depend on frame rate, exposure or pauses.
- The link's pipe and memory-mapped file are Windows-only (`[SupportedOSPlatform("windows")]`); its tests need Windows, as CI uses.
- The Simulator's link camera forwards to the running scenario's emulated camera and remembers what the main app set, so the app keeps control across restarts of the simulation.


---

## 1. Phases

| # | Phase | Main deliverables |
|---|---|---|
| 0 | **Foundations** ✅ *done 23 Nov 2026* | Repo and solution structure, .NET 10, OpenCvSharp packages, decision on interim MVVM vs. updating the user's WPF framework first (decided: interim CommunityToolkit.Mvvm) |
| 1 | **Skeleton** ✅ *done 23 Nov 2026* | `SkyCam.Core` abstractions, `ReplaySource`, basic `OpenCvWebcamSource`, main app with source picker and live view, JSON sidecars, `TimeProvider` |
| 2 | **Simulator** ✅ *done 24 Nov 2026 (meteor-first; Moon, clouds, aurora, lightning, nuisances and camera faults deferred)* | Scene engine (sky, stars, noise, meteors first), camera emulation, shared-memory/pipe link, Simulator UI (manual + autonomous + mixed), ground-truth log, scorer, headless runner |
| 3 | **Webcam characterisation** *(Step 1 Enumerate done 26 Nov 2026; bench tests, night sweep and dark frames to do)* | CameraProbe tool, bench tests, night settings sweep, `characterisation-results.md`, measured emulation profile, chosen presets |
| 4 | **Meteor detection** | Pre-trigger ring buffer, detectors for video and/or streak mode, event clips and composites, tuning against simulator scores, first real nights |
| 5 | **Recorder & storage** *(partial, 26 Nov 2026: basic recorder done — FlashCap MJPEG passthrough, every-frame continuous recording, session sidecar/CSV, disk guard, dusk–dawn schedule, App toggle; the headless `SkyCam.Recorder` was folded into Live view's quiet view on 9 Dec. Still to do: retention/quota manager, nightly summary, cloud-aware recording)* | MJPEG passthrough, continuous-recording modes, retention/quota manager, nightly summary, **cloud-aware recording** (backlog: cut the saved frame rate under overcast skies; see Status) |
| 5a | **Recordings viewer** *(done 26 Nov 2026; separate app, added alongside Phase 5)* | `SkyCam.Viewer`: browse nights and sessions, play/scrub/step, follow a session live while the recorder writes it, max-pixel composites, frame export. Shared code in `SkyCam.Core.Recordings` and `SkyCam.Presentation`. The recorder's scope will be scaled back later; overlap between App and Viewer is expected for now |
| 6 | **Aurora mode** | Stacking, keogram, timelapse, green/red index trigger, optional Kp feed |
| 7 | **Lightning** *(side project)* | Brightness-step detector, lightning preset, daytime storm testing |
| 8 | **Later** | Fisheye calibration and astrometry, migration to the user's WPF framework, camera upgrade (new emulation profile first), web/remote viewing |

### A seasonal opportunity

It is now late November, so the nights are at their longest. The **Geminids** peak around 13–14 December and the **Quadrantids** in early January. If Phase 1 and a basic recorder (MJPEG at 1 fps to disk) are working on the real camera by mid-December, even with **no detection yet**, the captured nights become an excellent real-world test corpus for Phases 4 and 6. Settings-sweep data can be gathered on the same nights.

---

## 2. Goals

1. Prove that an inexpensive 4K webcam with a 170° fisheye lens can usefully capture **meteors** and **aurora**. If it can, move to better hardware.
2. Develop the software **during the day**, without the camera attached at night. Test harnesses and a simulator make this possible.
3. Give the real camera a **structured test period** to find the settings that work best for the night sky.
4. Keep the design open for a **lightning capture** side project.

### Out of scope for now

- Fisheye calibration and astrometry (pixel → alt/az, meteor trajectories). This depends on the application working at all, so it is deferred to a later phase.
- Multi-station networking and orbit computation.

---

## 3. Key decisions

| Topic | Decision | Notes |
|---|---|---|
| Runtime | **.NET 10** (current LTS) | |
| Imaging library | **OpenCV via OpenCvSharp** | OpenCvSharp5 is the maintainers' recommendation for new .NET 8+ projects. OpenCvSharp4 (4.13) is the fallback if a needed feature or package is missing. **Phase 0:** OpenCvSharp5 5.1.0.20261115 (`OpenCvSharp5` + `OpenCvSharp5.runtime.win`) was chosen and confirmed working: CameraProbe printed "OpenCV 5.1.0". |
| UI | **WPF, MVVM** | The user's own WPF framework will be adopted later and may need updating for .NET 10. Until then, keep a thin MVVM layer (e.g. CommunityToolkit.Mvvm) confined to the UI projects so switching is cheap. **Phase 0:** the interim CommunityToolkit.Mvvm 8.4.2 layer has been adopted. It is referenced only in `SkyCam.App`, `SkyCam.Simulator` and `SkyCam.Viewer`. Updating the user's own WPF framework stays deferred to Phase 8. |
| UI separation | **Main app and simulator are separate applications** | They share UI-free libraries. |
| Capture fallback | FlashCap | Only if OpenCV's webcam control proves unreliable. It is also a candidate for raw MJPEG passthrough (see §9). |
| Fisheye calibration | Deferred | Moved to a late phase. |

### Rule for the UI framework migration

No WPF or MVVM-framework types are allowed in `SkyCam.Core`, `SkyCam.Simulation` or the capture projects. View models only talk to services through interfaces. Adopting the user's framework later then touches only the WPF projects: `SkyCam.App`, `SkyCam.Simulator`, `SkyCam.Viewer` and `SkyCam.Presentation` (WPF display helpers only; no view models and no MVVM framework).

---

## 4. Hardware constraints (current prototype)

| Item | Value | Consequence |
|---|---|---|
| Sensor/output | 4K (3840 × 2160), USB 2 webcam ("HD USB CAMERA", 32E4:0317) | Large frames. MJPEG reaches 20–28 fps at 4K; YUY2 4K only ~1 fps (USB 2). |
| Lens | 170° fisheye | Not quite full horizon-to-horizon. The image fills the whole 16:9 frame (no circle), so the vertical field is the narrowest; to be measured. |
| **Maximum exposure** | **≈0.47 s (measured; specified as 1 s)** | At most ~2 fps at the longest exposure (exposure value 0). Aurora and faint stars rely on stacking many short frames: about twice as many as planned for 1 s. True long exposures are not possible. |
| Controls | Measured (see `docs/characterisation-results.md`) | Exposure −13…0, gain 0…255, brightness, contrast, gamma, saturation, hue, sharpness and white balance all work; no noise-reduction or low-light control is exposed. |

Practical items that are not software, but will decide success:
- The camera sits under a perspex (acrylic) dome (see `docs/characterisation-results.md`, "The dome"):
  - Dew and frost on the dome are the main heater concern: the dome radiates to the sky and fogs before the lens. Warm the dome, not just the camera.
  - Keep it clean inside and out, with plastic-safe cleaner only (no alcohol, ammonia or solvents).
  - Centre the lens at the dome's centre of curvature to minimise distortion, flare and ghosts.
  - Bright sources (Moon, street lights, headlights) can still leave ghost reflections at night.
  - Acrylic absorbs some UV and deep blue; minor for meteors and aurora.
- USB cable length. USB 3 passive cables are limited to ~3 m, so use an active extension or put the PC near the camera.
- Weatherproofing and a stable mount.

---

## 5. Architecture

### 5.1 Solution layout

```
C:\Repos\SkyCam
├─ docs\                         ← this document, characterisation results
├─ scenarios\                    ← simulator scenarios (JSON), also regression tests
├─ src\
│  ├─ SkyCam.Core                ← frames, interfaces, pipeline, detectors, events, storage (no UI)
│  ├─ SkyCam.Capture.OpenCv      ← real webcam IFrameSource / ICameraControl (OpenCV, decoded frames)
│  ├─ SkyCam.Capture.FlashCap    ← webcam via FlashCap: MJPEG passthrough + DirectShow driver controls
│  ├─ SkyCam.Simulation          ← scene engine, scenarios, camera emulation, ground truth (no UI)
│  ├─ SkyCam.Simulation.Link     ← shared-memory + named-pipe transport (server & client)
│  ├─ SkyCam.Simulation.Cli      ← headless runner and scorer (skycam-sim)
│  ├─ SkyCam.Presentation        ← WPF display code shared by the apps (bitmaps, presenter, converters)
│  ├─ SkyCam.App                 ← main WPF application
│  ├─ SkyCam.Simulator           ← simulator WPF application
│  ├─ SkyCam.Viewer              ← recordings viewer (WPF; reads disk only, never opens a camera)
│  └─ SkyCam.Tools.CameraProbe   ← console tool for webcam characterisation
└─ tests\
   ├─ SkyCam.Core.Tests
   ├─ SkyCam.Simulation.Tests    ← scene, camera emulation, scenarios, link, scorer
   └─ SkyCam.Detection.Tests     ← detector tests scored against simulated ground truth
```

### 5.2 Core abstractions

```csharp
public sealed record Frame(
    Mat Image,                    // decoded image (or lazily decoded)
    ReadOnlyMemory<byte>? Encoded,// original MJPEG bytes when available (for cheap storage)
    DateTimeOffset TimestampUtc,
    long Sequence,
    CameraSettings Settings);     // exposure, gain, format, etc. as actually applied

public interface IFrameSource : IAsyncDisposable
{
    string Name { get; }
    CameraCapabilities Capabilities { get; }   // modes, exposure/gain ranges
    Task StartAsync(CancellationToken ct);
    Task StopAsync();
    ChannelReader<Frame> Frames { get; }
}

public interface ICameraControl
{
    Task<CameraSettings> ApplyAsync(CameraSettings requested); // returns what the device actually accepted
    Task<CameraSettings> ReadBackAsync();
}

public interface IDetector            // plug-in: meteor, aurora, lightning…
{
    string Name { get; }
    IAsyncEnumerable<DetectionEvent> ProcessAsync(ChannelReader<Frame> frames, CancellationToken ct);
}
```

### 5.3 Frame sources

| Source | Purpose |
|---|---|
| `OpenCvWebcamSource` | The real camera. |
| `ReplaySource` | Plays a video file or an image folder at real or accelerated speed, using the original timestamps. |
| `SimulatorLinkSource` | Receives frames from the separate Simulator app (§6). |
| `InProcessSimSource` | Runs the scene engine directly. Used by unit tests and the headless runner. |

### 5.4 Pipeline

```
IFrameSource ─► Channel ─► Pre-processing ─┬─► Ring buffer (pre-trigger, encoded bytes)
                         (dark subtract,    ├─► Meteor detector  ─┐
                          mask, stats)      ├─► Aurora stacker    ├─► Event manager ─► Storage
                                            ├─► Lightning detector┘      (clips, stills, metadata)
                                            └─► Live view (throttled 2–5 fps)
```

- **Bounded `System.Threading.Channels`** between stages, so a slow detector never stalls capture. Dropped frames are counted and reported.
- **`TimeProvider`** is injected everywhere, so replayed or simulated footage can "be" 02:00 for scheduler, file-naming and dusk/dawn logic during the day.
- **Every saved product carries a JSON sidecar** recording the camera settings, source, software version and detector parameters. This is essential during the characterisation period.

---

## 6. Simulator (separate application)

### 6.1 Purpose

Generate realistic night-sky frames with **known ground truth**, so that detection can be developed, tested and scored in daylight. The camera-control logic of the main app is exercised too.

### 6.2 Structure

- **`SkyCam.Simulation` (library, UI-free)** holds the scene engine, scenario runner, camera emulation and ground-truth log. It is usable from unit tests and a headless command-line runner.
- **`SkyCam.Simulator` (WPF app)** is a front-end over that library, with its own window(s).
- **`SkyCam.Simulation.Link`** is the inter-process transport between the Simulator and the main app.

### 6.3 Transport between Simulator and main app

| Channel | Mechanism | Content |
|---|---|---|
| Frame data | **Memory-mapped file** used as a ring of N frame slots (e.g. 4 × 4K RGB24 ≈ 100 MB) | Pixel data, with zero-copy reads on the receiving side. |
| Control & metadata | **Named pipe** (JSON or MessagePack messages) | "Frame ready" (slot, sequence, timestamp, settings), commands from the main app (set exposure/gain/mode, start/stop), ground-truth event notifications. |

Because the main app sends real camera commands to the simulator, **the simulator behaves like a camera**: image brightness, noise and motion blur respond to the exposure and gain the main app requests. Auto-exposure and night/day switching logic can therefore be tested without hardware.

(Rejected for now: a Windows 11 virtual camera. It is possible, but needs a COM Media Foundation source and adds a lot of complexity for little gain.)

### 6.4 Scene elements

| Element | Parameters |
|---|---|
| Sky background | Twilight brightness curve, light-pollution gradient, moon (phase/position/glare) |
| Stars | Random field, or a real catalogue projected through a simple equidistant fisheye model; scintillation |
| Sensor/camera | Read noise, shot noise, hot pixels, black level, vignetting, JPEG compression at a set quality, the camera's own noise-reduction smear |
| **Meteors** | Start position, direction, angular speed, duration (0.1–3 s), brightness curve (rise, peak, flares), colour, persistent train; random or shower radiant |
| Fireballs | Very bright meteors with fragmentation and blooming |
| Aircraft | Slow tracks, blinking navigation/strobe lights |
| Satellites | Slow, steady, possibly flaring |
| Clouds | Drifting textures that obscure and scatter light; moonlit cloud |
| **Aurora** | Diffuse glow and rayed bands; green/red ratio; intensity, drift and pulsation speed; position (northern horizon to overhead) |
| **Lightning** | Full-frame flash (in-cloud), bolt (cloud-to-ground), multi-stroke flicker, duration |
| Nuisances | Insects or birds crossing the lens, dew fogging, headlights |
| Camera faults | Dropped frames, USB disconnect/reconnect, settings ignored, timestamp jitter |

### 6.5 Operating modes

**Autonomous mode**
- Runs a **scenario**: a timeline from dusk to dawn covering sky brightness, moon, cloud cover, meteor rate per hour (sporadic plus an optional shower with a radiant), aircraft rate, aurora episodes and storm episodes.
- **Seeded random number generator**, so runs are reproducible ("seed 1234 at 60× speed").
- **Time acceleration** (1× to as fast as the machine allows) and step/pause.
- Scenarios are saved and loaded as JSON files, kept in the repo as regression tests.
- Has a headless runner (CLI) for overnight soak tests and automated scoring.

**Manual mode**
- Live controls: sliders for noise, sky brightness, aurora intensity/colour/motion and cloud.
- **Inject buttons** with parameter panels: meteor, fireball, aircraft, satellite, lightning flash/bolt, insect, camera fault. Each can be placed by clicking a position/direction on the preview image or randomised.
- A palette of saved presets ("faint slow meteor near horizon", "Kp 7 aurora", "thunderstorm").

**Mixed mode**: an autonomous scenario runs while manual injections are layered on top.

**Overlay mode on real footage**: a recorded night from the real camera is the background, and synthetic meteors etc. are injected onto it. This gives a realistic background (real noise, compression and clouds) with exact ground truth. It is the most realistic test once real footage exists.

### 6.6 Ground truth and scoring

- Every injected object is logged (JSON lines) with an ID, type, start/end time, pixel track and peak brightness.
- A **scorer** matches the main app's detections against ground truth by time overlap and track proximity.
- The report gives **hits, misses and false positives** by type, plus detection rate against brightness and speed. This is the tool for tuning thresholds and checking that changes don't regress.

### 6.7 Camera emulation profiles

A profile describes a camera's limits: resolutions/formats/frame rates, exposure range (the current webcam: **max ≈0.47 s**, measured; specified as 1 s), gain range, noise characteristics, JPEG quality and quirks (e.g. "ignores exposure in MJPEG mode"). The profile for the current webcam is filled in with measured values from the characterisation period (§7). A profile for a candidate upgrade camera (e.g. a ZWO ASI model) can be written before buying, to test whether it would be worth it.

---

## 7. Webcam characterisation (test period)

The aim is to find out what the camera can actually do and which settings are best for the night sky. This runs as soon as Phase 1 exists, and in parallel with simulator work.

### 7.1 Step 1 – Enumerate (daytime, a few minutes)

`SkyCam.Tools.CameraProbe` does the following:
- Lists every mode (resolution × pixel format × frame rate) under both OpenCV Windows backends, **DirectShow (DSHOW)** and **Media Foundation (MSMF)**. They often differ in which controls work.
- For every control (exposure, auto-exposure, gain, brightness, contrast, gamma, white balance, sharpness, backlight compensation, and others):
  - set a value, read it back, and check that the **image actually changes** (a control can report success yet do nothing)
  - record the range and step size
- Notes on exposure units: under DirectShow, exposure is usually a log₂ value in seconds (0 → 1 s, −1 → ½ s, −5 → 1/32 s), but this varies by driver. Verify it by timing frame intervals.
- Saves a `camera-capabilities.json` that feeds the camera emulation profile.
- Restores the original settings on exit. Some drivers persist settings across applications.

### 7.2 Step 2 – Bench tests (daytime, dark box or lens cap)

| Test | Measures |
|---|---|
| Dark frames at each exposure × gain | Black level, read noise (σ), hot pixel map, whether in-camera noise reduction is active |
| Frame timing per mode | Actual fps, jitter, dropped frames, timestamp accuracy |
| Exposure linearity | A dim LED in a dark box at each exposure; is the response linear? Does "1 s" really integrate for 1 s? |
| MJPEG vs YUY2 | Block artefacts in dark noisy frames; actual **MJPEG frame size in bytes** (this drives the storage figures in §9) |
| Long-run stability | 8+ hours continuous capture, checking for USB resets, memory growth and heating |
| Fake meteor | A laser pointer or LED swept across a dark room at known speed |

### 7.3 Step 3 – Night sweep (real sky, clear nights)

The main app gets an automated **settings-sweep mode**:
- It cycles a matrix of settings, for example:
  - exposure {1/30, 1/15, 1/8, 1/4, 1/2, 1 s}
  - gain {low, mid, high, max}
  - format {MJPEG 4K, YUY2 at the highest resolution that runs at an acceptable rate}
- It captures N frames per combination and repeats the cycle through the night, so changing sky conditions are sampled.
- For each combination it computes:
  - background level and noise σ
  - **star count** (simple blob detection above k·σ), as a proxy for sensitivity
  - saturated-pixel fraction
  - MJPEG bytes per frame
  - achieved fps
- Results go to CSV, with sample frames saved for visual review. A summary view in the app ranks the combinations.
- The output is a recommended **"meteor video" preset** and **"streak/aurora" preset** (see §8), recorded in `docs\characterisation-results.md`.

---

## 8. Detection approaches

### 8.1 Meteors – two candidate modes (the test period decides)

Because exposure is capped at 1 s, there are two quite different ways to work:

| | **Video mode** | **Streak mode** |
|---|---|---|
| Exposure | Short (≈1/30–1/5 s) | Long (≈0.5–1 s) |
| Frame rate | High (as the mode allows) | ≤ 1–2 fps |
| What a meteor looks like | A moving point tracked over many frames | A line that appears in 1–2 frames, then is gone |
| Sensitivity | Lower; brighter meteors only | Higher; more light per frame |
| Timing/speed info | Good | Poor (length only) |
| Main false positives | Twinkling, noise, insects | Aircraft and satellites (also streaks, but they **persist** across consecutive frames), cloud edges |
| CPU / storage | High | Low |

Common processing:
1. Rolling per-pixel background (mean and σ), similar to the RMS "four-frame temporal" compression used by the Global Meteor Network.
2. Threshold pixels exceeding background + k·σ, using a mask for the horizon, the lens edge and fixed lights.
3. Line detection (probabilistic Hough or `LineSegmentDetector`) on the difference/threshold image.
4. Temporal logic:
   - **video mode:** a consistent, monotonic motion track over ≥ 3 frames
   - **streak mode:** a new line that is absent in the previous and following frames, or only continues in the next frame
5. Reject tracks that are too slow (aircraft/satellites), blinking (aircraft) or stationary.
6. On a detection, save a clip from the **pre-trigger ring buffer**, plus a max-pixel composite still and a JSON sidecar.

### 8.2 Aurora (1 s limit)

- Stack N × 1 s frames (dark-subtracted, mean or median; N ≈ 10–60), producing one stacked image per stack period.
- Noise improves ~√N, but read noise is added per frame. So 30 × 1 s is noticeably worse than one true 30 s exposure. Expect to capture **moderate to bright aurora** (UK displays at higher Kp) reliably and very faint "camera-only" aurora marginally. Establishing where that limit lies is part of the proof of concept.
- Products:
  - stacked stills
  - a **keogram** (one north–south column per stack, building a night-long image)
  - a timelapse
  - a green/red index for the northern sky, used as an automatic "aurora likely" trigger
- Optional later: use the AuroraWatch UK or NOAA Kp feeds to switch into aurora mode automatically.

### 8.3 Lightning (side project)

This is the opposite of the meteor problem: very bright and brief, often brightening the whole frame.
- Short exposures and a high frame rate; also usable at dusk or in daylight storms. This makes it **useful for daytime testing of the real camera and trigger chain**.
- Trigger on a step change in global or regional mean brightness (with bolt detection as an extra).
- The pre-trigger ring buffer is essential, because a flash is over in ~0.2–1 s.
- It reuses the whole pipeline as another `IDetector` plug-in, with its own preset.

---

## 9. Recording and storage requirements

### 9.1 How long are the nights?

Recording period from nautical dusk to nautical dawn (sun more than 12° below the horizon), at an assumed **52.5° N**. Adjust for the actual site; further north gives shorter summer nights.

| Date | Night length |
|---|---|
| 21 Dec (midwinter) | **13.5 h** |
| 1 Feb | 12.3 h |
| 20 Mar / 22 Sep (equinox) | 9.3 h |
| 1 May | 6.0 h |
| 21 Jun (midsummer) | 2.7 h |

**Planning figure: 14 h per night (worst case, winter).** Summer storage needs are a fraction of this, but summer nights are of limited use for meteors and aurora anyway.

### 9.2 Data rates by recording method

**Measured (Phase 5 basic recorder, 26 Nov 2026), indoors on a desk scene, camera's own MJPEG via FlashCap:**

| Setting | Frame rate | Bytes per 4K frame (min / avg / max) | Coverage (exposure ÷ time) |
|---|---:|---:|---:|
| Exposure 0 (≈0.47 s), gain 200 | 2.10–2.15 fps | 302 / **324** / 360 KB | 97.6 % |
| Exposure −5 (≈14 ms), gain 100 | 30.0 fps | 346 / 358 / 365 KB | 43 % |

The MJPEG rows below use these: **~0.32 MB per frame**, recording **every frame at the maximum exposure (~2.1 fps)**.
Dark, noisy night frames may compress differently (noise usually makes JPEGs bigger), so check the first real
night's sidecar (`averageFrameBytes`) and update this. The earlier planning estimate was 0.8 MB per frame at 1 fps.

| Method | MB/s | GB/hour | **GB per 14 h night** | TB per 30 nights |
|---|---:|---:|---:|---:|
| Raw RGB24 4K @ 1 fps | 24.9 | 89.6 | **1,254** | 37.6 |
| Raw mono 8-bit 4K @ 1 fps | 8.3 | 29.9 | 418 | 12.5 |
| Raw RGB24 4K @ 30 fps | 746.5 | 2,687 | **37,623** | 1,129 |
| Raw RGB24 1080p @ 30 fps | 186.6 | 672 | 9,406 | 282 |
| **MJPEG passthrough 4K @ ~2.1 fps (every frame at max exposure), measured 0.32 MB/frame** | 0.69 | 2.5 | **35** | 1.0 |
| MJPEG passthrough 4K @ 1 fps (decimated: leaves ~half of each second unrecorded) | 0.32 | 1.2 | 16 | 0.5 |
| MJPEG passthrough 4K @ 30 fps, measured 0.36 MB/frame | 10.8 | 38.7 | 542 | 16.3 |
| H.265 4K @ 1 fps, 4 Mbit/s | 0.5 | 1.8 | 25 | 0.8 |
| H.265 4K @ 30 fps, 15 Mbit/s | 1.9 | 6.8 | 94 | 2.8 |
| H.264 4K @ 30 fps, 40 Mbit/s | 5.0 | 18.0 | 252 | 7.6 |
| RMS-style "FF" blocks 4K @ 30 fps (256 frames → 4 mono planes), raw | 3.9 | 14.0 | 196 | 5.9 |
| RMS-style FF blocks, ~3:1 lossless compression | 1.3 | 4.7 | 65 | 2.0 |
| FF-style blocks 4K @ 1 fps (32-frame blocks), raw | 1.0 | 3.7 | 52 | 1.6 |

### 9.3 Event-only storage

| Product | Size each | 50 events per night |
|---|---:|---:|
| Meteor clip, video mode (4K MJPEG 30 fps, 2 s pre + 4 s post) | ~144 MB | 7.2 GB |
| Meteor clip, streak mode (4K MJPEG 1 fps, 3 pre + 3 post frames) | ~5 MB | 0.2 GB |
| Lightning clip (4K MJPEG 30 fps, 1 s pre + 2 s post, brighter frames ≈1.5 MB) | ~135 MB | 6.8 GB |

Fifty events per night is a generous allowance that includes false positives. Real meteor counts for a 170° webcam will be lower, mostly bright meteors.

### 9.4 Aurora and summary products (per 14 h night)

| Product | Size |
|---|---:|
| 1-minute stacks as JPEG (~2.5 MB each, 840 per night) | ~2.1 GB |
| 1-minute stacks as PNG (~12 MB each) | ~10.5 GB |
| Keogram (one PNG) | ~3 MB |
| Night timelapse (4K H.265, ~34 s) | ~85 MB |

### 9.5 Pre-trigger ring buffer

**Keep encoded (JPEG) bytes in the ring buffer, not decoded frames.** One decoded 4K RGB frame is ~25 MB, so 10 s at 30 fps would need ~7.5 GB of RAM. The same 10 s as MJPEG is ~240 MB.

| Buffer | 1 min | 10 min | 60 min |
|---|---:|---:|---:|
| MJPEG 4K @ 30 fps | 1.4 GB | 14.4 GB | 86.4 GB |
| MJPEG 4K @ 1 fps | 0.05 GB | 0.5 GB | 2.9 GB |
| H.265 4K @ 30 fps, 15 Mbit/s | 0.1 GB | 1.1 GB | 6.8 GB |

The in-memory buffer only needs a few seconds. A longer rolling buffer, if wanted, belongs on disk.

### 9.6 Conclusions and recommended storage strategy

1. **Never record raw uncompressed video continuously.** At 4K it costs 1.25 TB per night even at 1 fps.
2. **Store the camera's MJPEG bytes directly (passthrough)** wherever possible. There is no re-encode, no CPU cost and no further quality loss. OpenCV does not expose the raw JPEG bytes on this camera under either backend (Phase 3), so the recorder uses **FlashCap**, which does (Phase 5): 4K MJPG at up to 30 fps, under 1 % of one CPU core at ~2 fps and ~7 % at 30 fps.
3. **Development corpus (the "recorder"):** record full nights as MJPEG passthrough, **every frame at the maximum exposure (~2.1 fps, ~98 % coverage)**, at **~35 GB per 14-hour night** (measured 0.32 MB/frame on a desk scene; night frames may differ). Decimating to 1 fps would halve that but leave about half of each second unrecorded, which loses meteors. A 2 TB disk holds ~55 winter nights.
   - **On the target machine's 1 TB SSD:** allowing ~150 GB for Windows, apps and updates and keeping the recorder's free-space guard (e.g. 50 GB) plus ~10 % margin, about **700 GB** is usable, so **~20 winter nights** (14 h) before it is full. Long-term running therefore depends on the **retention manager** (item 5), which must delete the oldest unflagged nights automatically.
4. **Continuous video-mode recording at 4K 30 fps is not viable** (~1.2 TB per night as MJPEG). Options instead:
   - event clips only (≈7 GB per night)
   - RMS-style FF blocks (~65 GB per night)
   - H.265 with hardware encoding (NVENC/QuickSync via FFmpeg, ~94 GB per night)
   - a short rolling disk buffer (e.g. the last 30–60 min) that is discarded unless flagged
5. **Retention manager:**
   - a disk quota (e.g. a maximum % of the volume)
   - automatic deletion of the oldest *unflagged* continuous recordings
   - events and flagged nights are never deleted automatically
   - a per-night summary of space used
6. **Disk throughput is not a concern** for any sensible method (≤ 25 MB/s). Even a USB hard disk sustains ~100+ MB/s. **Capacity is the constraint.**
7. Put recordings on a **separate data drive** from the OS, with the folder layout `YYYY\YYYY-MM-DD\{events,stacks,continuous,logs}`.

---

## 10. Risks and open questions

| Risk / question | How it will be resolved |
|---|---|
| Does the webcam honour manual exposure and gain, and in which format/backend? | **Resolved (step 1):** yes, in MJPEG, under both DSHOW and MSMF (MSMF read-back is stale) |
| What is the actual 4K frame rate and MJPEG frame size at night? | **Partly resolved (Phase 5):** 2.1 fps at exposure 0, 0.32 MB/frame on a desk scene. Confirm on real night frames from the first recorded nights; update §9 |
| Is the camera sensitive enough to detect anything but the brightest meteors? | Night sweep star counts; first real nights; simulator overlay tests |
| Is the ≈0.47 s exposure limit (measured; specified 1 s) fatal for aurora? | Stacking tests on an active night; compare against public aurora reports |
| Will in-camera noise reduction or auto features smear faint, fast objects? | Bench and night tests; disable if possible |
| Long-run USB stability | 8 h+ soak test; reconnect handling in `OpenCvWebcamSource` |
| Dew/frost | Heater that warms the dome; check via frame-sharpness monitoring |
| Dust, smears and ghost reflections from the perspex dome | Dome on/off/rotated test and cleaning (**parked**: the dome is hard to remove); clean with plastic-safe cleaner; centre the lens at the dome's centre of curvature; mask fixed ghosts of bright lights in detection |
| The user's WPF framework needs .NET 10 updates | Decide in Phase 0; keep UI layers thin either way |

---

## 11. References

- OpenCvSharp – https://github.com/shimat/opencvsharp
- FlashCap – https://github.com/kekyo/FlashCap
- RMS (Global Meteor Network) – https://github.com/CroatianMeteorNetwork/RMS
- FreeTure (FRIPON) – https://github.com/fripon/freeture
- International Meteor Organization software list – https://www.imo.net/resources/software/
- AuroraWatch UK – https://aurorawatch.lancs.ac.uk/
