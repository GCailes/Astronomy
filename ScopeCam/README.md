# ScopeCam

Live view and recording for two USB cameras on a telescope: one on the **finder scope** and one in the
**eyepiece** holder. Both pictures side by side, or either one filling the window (or the whole screen), and both
recorded from inside the app with one Record button. There is no separate recorder program.

Built with .NET 10 and WPF. It uses the SkyCam projects for the camera, recording, themes and dialogs (see
`../SkyCam`), so it looks and behaves like the SkyCam apps, night vision included.

## Layout

| Project | Purpose |
|---|---|
| `src/ScopeCam.Core` | No UI: which camera is which, saved settings, recording folders, exposure steps |
| `src/ScopeCam.App` | The WPF app |
| `tests/ScopeCam.Core.Tests` | Unit tests |
| `../SkyCam/src/SkyCam.Core` | Frames, the recorder (`ContinuousRecorder`), camera lists, single-instance |
| `../SkyCam/src/SkyCam.Capture.FlashCap` | Reads a USB camera's own MJPEG frames (no re-encoding), exposure and gain |
| `../SkyCam/src/SkyCam.Presentation` | Themes (Light, Dark, Night vision), picture display |
| `../SkyCam/src/SkyCam.Dialogs` | Themed folder picker and message boxes |

## Build and run

```
dotnet build ScopeCam.slnx
dotnet test ScopeCam.slnx
dotnet run --project src\ScopeCam.App
```

Options: `--AutoStart` starts both cameras when the window opens; `--Theme NightVision` (or `Light`, `Dark`) for
this run only.

## Using it

- **Choosing the cameras.** Each camera (Finder, Eyepiece) has its own camera and resolution drop-downs in the side
  panel. With nothing remembered, the first two cameras are used in Windows' order. Your choice is remembered by
  the camera's device id and name, not its number, so it survives plugging cameras in a different order. Picking
  for one role the camera the other role has swaps them. A remembered camera that isn't plugged in shows a note;
  ScopeCam never quietly uses a different camera instead. The list refreshes by itself when a camera is plugged in
  or removed (or press ⟳).
- **Start and stop.** Each camera has Start and Stop; *Start both* and *Stop both* are in the top bar.
- **What to show.** *Show: Both / Finder / Eyepiece* in the top bar (Ctrl+1, Ctrl+2, Ctrl+3). Double-click a picture
  to show that camera alone; double-click again for both. *Hide controls* (Ctrl+H) gives the pictures the whole
  window; *Full screen* (F11, Esc to leave) the whole screen. The overlay on each picture shows its name, mode and
  frame rate.
- **Exposure and gain.** Shown while a camera runs. Changes go to the camera at once. Times are the driver's
  nominal ones; a cheap camera's real times can differ.
- **Recording.** *● Record* (Ctrl+R) records every running camera that has *Record this camera* ticked; a camera
  started while Record is on joins in, and you can tick or untick a camera while recording. Each camera records
  into its own sub-folder of the recordings folder (default `%USERPROFILE%\ScopeCam\recordings`):

  ```
  <folder>\Finder\YYYY\YYYY-MM-DD\continuous\frame_yyyyMMdd_HHmmss_fff.jpg
  <folder>\Finder\YYYY\YYYY-MM-DD\logs\recording_<id>.json / .csv / .log
  <folder>\Eyepiece\...
  ```

  The frames are the camera's own JPEGs, saved unchanged, with UTC times in their names (so the two cameras'
  frames line up by name). It is the same layout as SkyCam's recorder, so SkyCam's **Viewer** can play either
  camera's recordings back. Recording stops if the drive has less than 10 GB free (`minFreeGb` in the settings
  file). The date folder is the *night's* date: frames before noon go in the previous evening's folder.
- **Night vision.** The theme is shared with the SkyCam apps (`%LOCALAPPDATA%\SkyCam\theme-settings.json`):
  switching to Night vision in any of them (or Ctrl+Shift+N) switches all. The pictures are shown in red, dimmed by
  the Image slider; recordings are not affected.
- **One copy.** Starting ScopeCam again brings the open window forward.

Settings are kept in `%LOCALAPPDATA%\ScopeCam\scopecam-settings.json`. If that file can't be read (e.g. a
hand-edited path with single backslashes), it is renamed to `scopecam-settings.json.unreadable` and the defaults
are used.

## Not done yet

- Not in the SkyCam launcher panel or in SkyCam's `deploy\publish.ps1` zip.
- No video-file (AVI/MP4) or SER output: recordings are JPEG frames.
- Exposure and gain are not remembered between runs (the camera driver usually keeps them).
