# ScopeCam

Two-camera live view and recorder for a telescope (finder scope camera and eyepiece camera). Usage and layout are in
`README.md`; keep it up to date when a feature lands.

## Build and test

```
dotnet build ScopeCam.slnx
dotnet test ScopeCam.slnx
```

`Directory.Build.props` and `Directory.Packages.props` import SkyCam's, so package versions are set in
`../SkyCam/Directory.Packages.props` only.

## Rules

- Reuse SkyCam projects by `ProjectReference` (`SkyCam.Core`, `SkyCam.Capture.FlashCap`, `SkyCam.Presentation`,
  `SkyCam.Dialogs`); don't copy their code. A change ScopeCam needs in a shared project must keep SkyCam building
  and its tests passing (`dotnet test ../SkyCam/SkyCam.slnx`).
- WPF and MVVM-framework types only in `ScopeCam.App`. `ScopeCam.Core` has no UI and holds anything worth testing.
- Recording happens inside the app (Gary asked for no separate recorder, 2026-12-07). Each camera records with its
  own `ContinuousRecorder` into `<root>\Finder` / `<root>\Eyepiece`, in SkyCam's recording layout, so SkyCam's
  Viewer can read it.
- Single instance per user, name `ScopeCam` (`SingleInstanceApp.Claim`). It can run alongside SkyCam's Live view:
  ScopeCam's cameras are not the all-sky camera.
- The toolbar clock is `SevenSegmentDisplay` from `SkyCam.Presentation.Controls`, shared with SkyCam's Live view.
- A remembered camera that isn't connected is shown as missing, never replaced by another one.

## Night vision (most important UI rule, same as SkyCam)

Gary uses the apps at night while dark-adapted. Night vision must stay strictly red on black.

- UI colours only via `{DynamicResource Theme.*}`; never hard-coded.
- Every picture goes through SkyCam's `FramePreviewRenderer` (one per camera), which tints it for the theme. The one
  exception is Gary's own choice (2026-12-09): a camera with *Red in night vision* unticked keeps its colours
  (`FramePreviewRenderer.Tinted = false`). It is on by default; the window itself always stays red.
- Folder pickers and message boxes only through `SkyCam.Dialogs`, never the Windows dialogs.
- The theme file is SkyCam's, so a theme change in any SkyCam app or ScopeCam switches them all.
