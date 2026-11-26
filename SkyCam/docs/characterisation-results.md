# Webcam characterisation results

*Phase 3 of the plan (§7). This file collects the findings; raw data is in `docs/characterisation/`.*

## Step 1 – Enumerate (26 Nov 2026) ✅

**Setup.** The camera was on Gary's desk, indoors, before dawn (about 08:00–08:50 UK). The room was dark, lit by monitors and a desk lamp. The camera saw the room and ceiling, not the sky. PC: Windows 11, OpenCV 5.1.0 (OpenCvSharp5).

**Tool.** `SkyCam.Tools.CameraProbe` (run `CameraProbe --help`). To repeat the run:

```powershell
dotnet run --project src\SkyCam.Tools.CameraProbe -- --device 1 --backend both --out docs\characterisation\camera-capabilities.json
```

It also has `list` (devices with their DSHOW/MSMF indexes), `reanalyse` (recompute the analysis from a saved JSON) and `restore` (write a saved driver snapshot back to the camera).

**Files**

- `docs/characterisation/camera-capabilities.json`: everything measured (both backends).
- `docs/characterisation/camera-capabilities.md`: the generated summary, with all the tables.
- `docs/characterisation/samples/`:
  - `desk-auto-dshow-3840x2160.jpg` and `desk-auto-msmf-3840x2160.jpg`: the driver's own auto settings.
  - `desk-exp0-gain100-dshow-3840x2160.jpg`: the longest exposure (≈0.47 s), gain 100.

### Which camera

| | |
|---|---|
| Name | **HD USB CAMERA** (USB VID 32E4, PID 0317; also has a USB audio interface) |
| OpenCV index | **1 on DSHOW and 1 on MSMF** |
| Other cameras | Index 0 on both is the laptop's "USB2.0 HD UVC WebCam" (1280×720). The 2592×1944 camera seen in Phase 1 was the BRI-S90AF, now unplugged. |
| Bus | Behaves as USB 2.0: YUY2 is bandwidth-limited (4K at ~1 fps). |

The device order can change when cameras are plugged in or out. `CameraProbe list` shows the current indexes.

### Image

- **The picture fills the whole 16:9 frame.** There is no visible fisheye circle and no black corners. So "170°" is probably the diagonal (or horizontal) field, and the sky will be cut off at the frame's short sides. This matters for an all-sky mount: the vertical field is the smallest. Measure it in the bench tests (§7.2), for example by photographing a room corner or a ruler at a known distance.
- **There are out-of-focus blobs in the image, most likely on the perspex (acrylic) dome rather than the lens.** See "The dome" below.
- Focus is fixed. The driver offers focus 0–1023 and autofocus, but neither changes the image.

### The dome (blobs, ghosts and glare)

The camera sits under a perspex (acrylic) dome. A second look at the samples, with that in mind:

- **What the blobs are.** In `desk-exp0-gain100-dshow-3840x2160.jpg` the evenly lit ceiling carries dozens of soft, round, *bright* discs of similar size, plus fainter ones. They are densest on the left (the side the desk lamp is on) and thin out towards the centre and right. With them comes a milky haze over the left half of the frame.
- **Not ghost reflections.** A ghost of a bright source off the dome's inner surface would be one (or a few) copies of that source, roughly mirrored through the image centre. Here there are dozens of identical discs, not copies of the lamp or the monitors. In both auto-exposure samples the lamp is a bright patch at the lower left; the mirrored position (upper right) holds only real monitor edges, with no ghost of the lamp. The monitors don't produce mirrored copies either.
- **Most likely dust, smears or water spots on the dome.** Specks a few centimetres from a short-focal-length lens are far out of focus and show up as discs of about the same size. Lit from the side by the lamp, they scatter light into the lens and look brighter than the background. Dust on the front of the lens itself would be almost in focus and much less visible. The lamp's ragged halo in the auto samples and the haze on the lamp side are the same scattered light (veiling glare from a dirty or lightly scuffed surface).
- **Off-centre flare: not ruled out, but not needed to explain anything.** The haze sits on the lamp side, which scatter alone explains. Centring the lens (below) removes the question.

**Status: PARKED (open item, not a blocker).** The dome is hard to remove, so the on/off/rotate test and the cleaning are parked for now. Recording real nights doesn't depend on them; the blobs stay a known artefact to mask. Revisit when the camera is next taken apart (for example to fit the heater).

**Test to confirm (parked; 5 minutes, daytime or with the lamp on):** take one frame with the dome on and one with it off, with the camera and lamp not moved. Then put the dome back rotated by about 90° and take a third. If the blobs vanish without the dome and move when it's rotated, they're on the dome. If they stay put, they're on the lens (clean it with a lens cloth).

**What to do about the dome:**

- **Clean it inside and out** with a plastic-safe cleaner (mild soapy water or an acrylic cleaner and a microfibre cloth). No alcohol, ammonia (most glass cleaners) or solvents: they craze acrylic. Rinse off dust before wiping, so it isn't dragged into scratches.
- **Centre the lens at the dome's centre of curvature.** For a hemispherical dome that's the centre of its base circle, with the lens's entrance pupil (roughly the front element) at that height. There the dome acts almost like a flat window to every ray: least distortion and least off-axis flare, and the weakest ghosts. Off-centre, a ghost of a bright source tends to land roughly mirrored through the image centre.
- **Reflections will matter at night.** The Moon, street lights and passing headlights are the bright sources outdoors. Even with a clean, centred dome, a faint ghost of a bright source can still appear. The detector should mask fixed ghosts and expect moving ones (for example a car's headlights) to make a mirrored track.
- **Dew and frost on the dome are the bigger heater concern.** A dome cools by radiating to the clear sky and fogs before the lens does. The heater (or a fan) should warm the dome, not just the camera.
- **Acrylic absorbs some UV and a little deep blue.** It's minor for meteors and aurora (the green 557.7 nm line is unaffected), but it slightly reduces blue response. Note it if star colours are ever calibrated.

### Modes and real frame rates

The driver advertises MJPG and YUY2 at 320×240 up to 3840×2160 (11 sizes; 2560×1440 isn't offered and snaps to 2592×1944). The real rates were counted as *unique* frames, because MSMF repeats frames (see below). The scene was at default (auto) exposure in a dim room.

| Mode | DSHOW | MSMF | Notes |
|---|---|---|---|
| 3840×2160 MJPG | **20–22 fps** | **24–28 fps** (30 reported) | DSHOW is limited by OpenCV's JPEG decoding. MSMF reached 28 unique fps at short exposures. |
| 2592×1944 … 320×240 MJPG | 24.7 fps | 24–30 fps | In the dark room, auto exposure held ~1/25 s. |
| 3840×2160 / 2592×1944 YUY2 | 0.5–1 fps | – | USB 2 bandwidth |
| 1920×1080 YUY2 | 2.3 fps | – | |
| 1280×720 YUY2 | 10 fps | – | |
| 640×480 YUY2 | 25 fps | – | |

Under MSMF the format can't be chosen (see the backend quirks). It delivers MJPG-decoded frames at every size.

### Exposure

- **Range −13 … 0, step 1, default −6, auto available.** Values above 0 are clamped to 0.
- **Units: log₂-like but shifted.** Each step roughly doubles the exposure, but **0 gives about 0.46 s, not 1 s**. The fit to the frame intervals gives seconds ≈ 2^(value − 1.12). Measured frame intervals (both backends agree within 1 %):

  | Exposure value | 0 | −1 | −2 | −3 and shorter |
  |---|---|---|---|---|
  | Frame interval | **467 ms** (2.13 fps) | 205 ms (4.9 fps) | 97 ms (10 fps) | mode-limited (~45 ms DSHOW, ~32 ms MSMF) |

- **True maximum exposure ≈ 0.47 s** (the frame interval at 0, which is an upper bound). The plan assumed 1 s. This halves the light per frame for aurora and faint stars, so stacking needs about twice as many frames. Brightness rose about 2.3–2.6× per step at the long end, which is consistent with the timing.
- Manual exposure **does** work in MJPG mode (no "ignores exposure in MJPEG" quirk).

### Controls

The tests ran at 1920×1080 with manual exposure −5 and auto white balance off. Each control was set to several values, read back, then returned to its starting value. "Changed" means beyond 4σ of the frame-to-frame noise, measured on the whole frame and on the brightest stable region (the lamp-lit ceiling). The generated summary has the per-trial data.

| Control | Driver range (default) | DSHOW | MSMF |
|---|---|---|---|
| Exposure | −13…0 (−6) | **works**, reads back | **works**, read-back stuck |
| Auto exposure | on/off | **works**: 0.75 or 1 = on; 0, 0.25 or 3 = off | **works**: any non-zero = on, 0 = off |
| Gain | 0…255 (100) | **works**, reads back | **works**, read-back stuck |
| Brightness | −64…64 (0) | works | works |
| Contrast | 0…95 (default 1, was 50) | works (weak) | works (weak) |
| Gamma | 64…300 (100) | works | works |
| Saturation | 0…100 (60) | works | works |
| Hue | −2000…2000 (0) | works | works |
| White balance (temperature) | 2800…6500 K (4600, auto) | works through `WB_TEMPERATURE`; `WHITE_BALANCE_BLUE_U` doesn't read back | inconclusive: auto WB can't be switched off under MSMF |
| Auto white balance | on/off | works | **can't be turned off** (the driver stays on auto) |
| Sharpness | 0…7 (0) | works | works |
| Backlight compensation | 0…100 (64) | no visible effect | no visible effect |
| Focus / autofocus | 0…1023 / on | flags change, **no visible effect** (fixed focus) | same |
| Zoom | (not in the driver's list) | works (digital zoom) | works |
| Pan / tilt | (not in the driver's list) | inconclusive (probably only when zoomed) | small effect |
| Roll, iris | – | unsupported | unsupported |

**Read-back under MSMF is broken:** `Get` returns the value from when the device was opened (exposure −6, gain 100 …), whatever was set. The settings themselves do take effect.

### MJPEG passthrough

**Not possible through OpenCV on either backend:**

- DSHOW ignores `CONVERT_RGB=0` and `FORMAT=−1` for MJPG and always returns decoded BGR.
- MSMF with `CONVERT_RGB=0` returns NV12, which is already decoded.
- MSMF with a FOURCC or `FORMAT=−1` breaks reads.

A re-encoded JPEG at quality 85 is 250–800 KB at 4K for these indoor scenes, but that isn't the camera's own stream.

**Update (Phase 5, 26 Nov 2026): passthrough works through FlashCap.** FlashCap 1.13 (DirectShow) lists 3840×2160 MJPG at 30, 25, 20, 15, 10, 5 and 1 fps on this camera, and hands over the camera's own JPEG bytes: valid JPEGs at **30 fps** (no decoding, so faster than OpenCV's ~21). FlashCap has no public control API, but the driver's control interfaces can be used **while FlashCap streams**, and the settings stick. The real bytes per frame (indoors, desk scene, `SkyCam.Recorder`, 2 min each, every frame):

| Setting | Frame rate | Bytes per frame (min / avg / max) | Coverage | CPU |
|---|---:|---:|---:|---:|
| Exposure 0, gain 200 | 2.10–2.15 fps | 302 / 324 / 360 KB | 97.6 % | < 1 % of one core |
| Exposure −5, gain 100 | 30.0 fps | 346 / 358 / 365 KB | 43 % | ~7 % of one core |
| Auto exposure (first spike) | 30 fps | 312 / 347 / 349 KB | – | – |

Night frames (dark and noisy) may compress differently, so take the figure again from the first recorded night's sidecar.

### Backend quirks (surprises)

1. **DSHOW: set the size before the FOURCC.** Setting MJPG first and then the size silently falls back to **YUY2 at 1 fps**. The Phase 1 webcam source did exactly that. It's fixed in `OpenCvWebcamSource.Apply`.
2. **MSMF: setting any FOURCC breaks capture.** Every read throws `_step >= minstep`. The source no longer sets one under MSMF, and MSMF picks MJPG itself.
3. **MSMF repeats frames.** When the camera is slower than 30 fps (long exposures), MSMF hands back the previous frame. At exposure 0 it gives "4.5–5 fps", of which only 2.13 fps are new frames. SkyCam.App's fps counter includes the repeats, so it reads ~30 fps under MSMF whatever the exposure. **Any detector on MSMF must drop duplicates** (or use DSHOW).
4. **MSMF is slow to start:** ~25 s to open, plus ~45–50 s for the first switch to 4K, so about 70 s to the first frame in SkyCam.App. DSHOW takes ~5 s. The webcam source's open timeout was raised from 30 s to 120 s.
5. **MSMF read-back is stale** for every control (see Controls).
6. **Auto exposure values:** the usual OpenCV "0.25 = manual" turns auto *on* under MSMF. The source now uses 0 for manual (correct on both backends), and no longer reports the auto flag, because neither backend reads it back.
7. **Gain is strongly non-linear.** At exposure −5, the dark parts of the frame (mean above black) brightened about 16× between gain 128 and 255, but only about 2.5× between 0 and 128. Measuring dB per unit needs the dark-frame and LED tests.
8. The driver keeps settings between applications: the probe found gain 10 and contrast 50, not the defaults (100 and 1). **CameraProbe restores everything it changes, and the run was checked afterwards.** SkyCam.App doesn't restore yet. After the App runs, the camera was put back with `CameraProbe restore`.

### SkyCam.App at 3840×2160 MJPG

| | MSMF | DSHOW |
|---|---|---|
| First frame | after **70 s** | after **6 s** |
| Frame rate (App counter) | 30 fps (includes MSMF's repeated frames) | **20–21 fps** |
| Dropped frames (30 s) | 0 | 0 |
| Manual exposure/gain from the camera panel | **take effect** (gain 255 visibly brightens the preview), but "Applied" shows stale values | **take effect and read back correctly** (exposure −11 nearly black, −5 with gain 255 bright) |
| Stop and close | clean, exit code 0 | clean, exit code 0 |

**Recommendation for now: DSHOW.** It starts in seconds, its read-back is truthful and it never repeats frames. Its 4K rate (~21 fps) is limited by decoding, not by the camera. At night the exposure (not the backend) will set the rate: 2 fps at the 0.47 s maximum. MSMF is worth revisiting only if decoding speed becomes the bottleneck for 4K meteor video, and then with duplicate-frame filtering.

### First look at noise at the longest exposure (preliminary)

At exposure 0 (≈0.47 s) and gain 100, the darkest 7 % of the indoor frame had a mean of 7.3 DN and a temporal noise of ≈2.1 DN, with 28 hot-pixel candidates. At gain 255 nothing in the room stayed dark. These numbers come from a lit room and **are not a substitute for dark frames**. The darkest 4K frames (exposure −13) had a mean of 2.3 DN, so the black level is at most ~2 DN (provisional in the profile).

### Inputs to the emulation profile

`src/SkyCam.Simulation/Profiles/webcam-4k-fisheye.json` now holds the measured values for:

- modes and their frame rates
- exposure: range, default, `log2Offset` −1.12 and `maxSeconds` 0.47
- the gain range (0–255, default 100)
- the quirks
- black level (provisional)

These are still estimates: gain dB per unit, the electrons-per-DN conversion, zero point, read noise, dark current, hot pixels and JPEG quality.

## Still to do

**With the lens cap on (dark frames, any time of day):**

- Dark frames at each exposure × gain: black level, read noise, hot-pixel map and in-camera noise reduction (§7.2). The first look above doesn't count.
- Gain linearity and dB per unit (dark frames plus a dim LED).

**With a light on, or in daylight:**

- **Parked (open item, not a blocker):** the dome test (one frame with the dome on, one with it off, one with it rotated; see "The dome") and cleaning the dome inside and out. The dome is hard to remove. Centring the lens under it goes with them.
- The controls marked inconclusive or "no visible effect": white balance under MSMF, backlight compensation (probably needs auto exposure), pan/tilt, and focus (to confirm it's fixed).
- Field of view and the image shape: how much of the 170° falls inside 16:9.
- Exposure linearity with a dim LED (does "0" really integrate for ~0.47 s?).
- A fake meteor (an LED or laser swept across a dark room).

**Needs new code:**

- ~~Real MJPEG bytes per frame~~ **done** (Phase 5 basic recorder, FlashCap; see "MJPEG passthrough"). Repeat on real night frames.
- An 8-hour stability run (a recorded night with `SkyCam.Recorder` will do).

**Needs a clear night:**

- The night settings sweep (§7.3). Note that exposure tops out at ≈0.47 s, so the sweep's "1 s" column becomes exposure 0.
