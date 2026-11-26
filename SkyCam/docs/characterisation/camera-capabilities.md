# Camera capabilities: HD USB CAMERA

Probed 2026-11-26 08:27 UTC with OpenCV 5.1.0. DSHOW index 1, MSMF index 1.
Scene: Indoors on a desk before dawn (08:00-08:45 UK, 26 Nov 2026): dark room lit by monitors and a desk lamp. No sky in view.

## Advertised formats (DirectShow)

- **MJPG**: 3840×2160@30, 1920×1080@30, 2592×1944@30, 2048×1536@30, 1600×1200@30, 1280×960@30, 1280×720@30, 1024×768@30, 800×600@30, 640×480@30, 320×240@30, 1920×1080@1, 3840×2160@1, 2592×1944@1, 2048×1536@1, 1600×1200@1, 1280×960@1, 1280×720@1, 1024×768@1, 800×600@1, 640×480@1, 320×240@1
- **YUY2**: 3840×2160@1, 1920×1080@3, 2592×1944@1, 2048×1536@3, 1600×1200@3, 1280×960@5, 1280×720@10, 1024×768@10, 800×600@20, 640×480@30, 320×240@30, 1920×1080@1, 2048×1536@1, 1600×1200@1, 1280×960@1, 1280×720@1, 1024×768@1, 800×600@1, 640×480@1, 320×240@1

## Driver controls

| Control | Range | Step | Default | Initial | Auto |
|---|---|---|---|---|---|
| Brightness | -64 … 64 | 1 | 0 | 0 | no |
| Contrast | 0 … 95 | 1 | 1 | 50 | no |
| Hue | -2000 … 2000 | 1 | 0 | 0 | no |
| Saturation | 0 … 100 | 1 | 60 | 60 | no |
| Sharpness | 0 … 7 | 1 | 0 | 0 | no |
| Gamma | 64 … 300 | 1 | 100 | 100 | no |
| WhiteBalance | 2800 … 6500 | 1 | 4600 | 4600 | yes (on) |
| BacklightCompensation | 0 … 100 | 1 | 64 | 64 | no |
| Gain | 0 … 255 | 1 | 100 | 100 | no |
| Exposure | -13 … 0 | 1 | -6 | 0 | yes (on) |
| Focus | 0 … 1023 | 1 | 0 | 0 | yes (on) |

## DSHOW (index 1)

| Mode | Measured fps (unique frames) | Reported fps | Jitter (ms) | Gaps | Repeated frames |
|---|---|---|---|---|---|
| 3840×2160 MJPG | 20.2 | – | 2.4 | 0 | 0 |
| 2592×1944 MJPG | 24.6 | – | 7.9 | 0 | 0 |
| 2048×1536 MJPG | 24.6 | – | 8.1 | 0 | 0 |
| 1920×1080 MJPG | 24.6 | – | 8.5 | 0 | 0 |
| 1600×1200 MJPG | 24.6 | – | 8.3 | 0 | 0 |
| 1280×960 MJPG | 24.7 | – | 8.6 | 0 | 0 |
| 1280×720 MJPG | 24.6 | – | 8.4 | 0 | 0 |
| 1024×768 MJPG | 24.6 | – | 9.1 | 0 | 0 |
| 800×600 MJPG | 24.7 | – | 8.5 | 0 | 0 |
| 640×480 MJPG | 24.7 | – | 8.2 | 0 | 0 |
| 320×240 MJPG | 24.7 | – | 7.8 | 0 | 0 |
| 3840×2160 YUY2 | 0.5 | – | 1211.9 | 1 | 5 |
| 2592×1944 YUY2 | 0.5 | – | 1212.5 | 1 | 5 |
| 2048×1536 YUY2 | 1.9 | – | 175.8 | 1 | 1 |
| 1920×1080 YUY2 | 2.3 | – | 10.5 | 0 | 0 |
| 1600×1200 YUY2 | 2.3 | – | 8.4 | 0 | 0 |
| 1280×960 YUY2 | 4.9 | – | 8.2 | 0 | 0 |
| 1280×720 YUY2 | 10.0 | – | 7.0 | 0 | 0 |
| 1024×768 YUY2 | 10.0 | – | 7.5 | 0 | 0 |
| 800×600 YUY2 | 20.1 | – | 5.6 | 0 | 0 |
| 640×480 YUY2 | 24.6 | – | 8.5 | 0 | 0 |
| 320×240 YUY2 | 24.7 | – | 8.1 | 0 | 0 |

Not accepted (snapped): 2560×1440 MJPG→2592×1944, 2560×1440 YUY2→2592×1944

MJPEG passthrough: **not available** (CONVERT_RGB=0: set True/True, frame 3840x2160 CV_8UC3 -> decoded image; FORMAT=-1: set False/False, frame 3840x2160 CV_8UC3 -> decoded image).

| Control | Verdict | Reads back | Trials (requested→read back [changed]) |
|---|---|---|---|
| Exposure | works | yes | -10→-10 [mean,region,sigma,blueRed,sharpness]; -7→-7 [mean,region,sigma,blueRed,sharpness]; -3→-3 [mean,region,sigma,sharpness,diff] |
| Gain | works | yes | 0→0 [region,sigma,sharpness]; 128→128 [region,sigma,sharpness]; 255→255 [mean,region,sigma,saturation,sharpness,diff] |
| Brightness | works | yes | -64→-64 [region,sigma]; 64→64 [mean,region,sigma,saturation,sharpness,diff] |
| Contrast | works | yes | 0→0 [mean,sigma,saturation,sharpness,diff]; 48→48 []; 95→95 [sharpness] |
| Gamma | works | yes | 64→64 [region,sigma]; 182→182 [mean,region,sigma,sharpness]; 300→300 [mean,region,sigma,sharpness,diff] |
| BacklightCompensation | works | yes | 0→0 [blueRed]; 50→50 []; 100→100 [blueRed] |
| Saturation | works | yes | 0→0 [saturation,blueRed]; 50→50 []; 100→100 [saturation] |
| Hue | works | yes | -2000→-2000 [saturation,blueRed,diff]; 2000→2000 [saturation,blueRed,diff] |
| WhiteBalanceBlueU | inconclusive | no | 2800→-1 []; 4650→-1 []; 6500→-1 [] |
| WbTemperature | works | yes | 2800→2800 [saturation,blueRed,sharpness]; 4650→4650 []; 6500→6500 [mean,saturation,blueRed,diff] |
| Sharpness | works | yes | 4→4 [sharpness]; 7→7 [sharpness] |
| Focus | inconclusive | yes | 512→512 []; 1023→1023 [] |
| Zoom | works | yes | 1→1 [region]; 10→10 [region,sigma,sharpness,diff] |
| Pan | inconclusive | yes | 1→1 []; 10→10 [] |
| Tilt | inconclusive | yes | 1→1 []; 10→10 [] |
| Roll | unsupported | no | 0→-1 []; 9→-1 [] |
| Iris | unsupported | no | 0→-1 []; 9→-1 [] |
| AutoExposure | works | no | NaN→-1 man [(manual reference)]; 0.75→-1 auto [mean,region,sigma,saturation,blueRed,sharpness,diff]; 0.25→-1 man []; 1→-1 auto [mean,region,sigma,saturation,blueRed,sharpness,diff]; 0→-1 man []; 3→-1 man [blueRed] |
| AutoWb | works | yes | NaN→0 man [(manual reference)]; 1→1 auto [mean,saturation,blueRed,diff]; 0→0 man [mean,saturation,blueRed,diff] |
| AutoFocus | works | yes | NaN→2 man [(manual reference)]; 1→1 auto []; 0→2 man [] |

Exposure sweep at 3840×2160 MJPG, gain 100: units **Log2SecondsOffset**, interval slope 1.132, intercept -1.116 (log2 s), max accepted value 0, frame interval there 0.467 s.

| Exposure | Read back | Median interval (ms) | fps (unique) | Repeated | Mean | Saturated |
|---|---|---|---|---|---|---|
| -13 | -13 | 44.8 | 22.08 | 0 | 2.3 | 0.0002 |
| -12 | -12 | 45.2 | 21.90 | 0 | 2.3 | 0.0006 |
| -11 | -11 | 45.1 | 21.96 | 0 | 2.4 | 0.0009 |
| -10 | -10 | 45.4 | 21.87 | 0 | 2.4 | 0.0010 |
| -9 | -9 | 45.0 | 22.07 | 0 | 2.4 | 0.0011 |
| -8 | -8 | 45.5 | 21.82 | 0 | 2.6 | 0.0012 |
| -7 | -7 | 45.7 | 21.70 | 0 | 2.8 | 0.0015 |
| -6 | -6 | 45.6 | 21.74 | 0 | 3.2 | 0.0018 |
| -5 | -5 | 46.6 | 21.34 | 0 | 4.2 | 0.0024 |
| -4 | -4 | 47.2 | 21.02 | 0 | 8.1 | 0.0032 |
| -3 | -3 | 48.2 | 19.97 | 0 | 10.9 | 0.0044 |
| -2 | -2 | 97.2 | 9.92 | 0 | 29.8 | 0.0173 |
| -1 | -1 | 205.1 | 4.96 | 0 | 65.2 | 0.0450 |
| 0 | 0 | 467.3 | 2.12 | 0 | 160.7 | 0.1978 |
| 1 | 0 | 471.6 | 2.12 | 0 | 161.3 | 0.1997 |
| 2 | 0 | 468.3 | 2.12 | 0 | 164.4 | 0.1990 |
- Doubles per step like log2 seconds, but value 0 gives 0.46 s, not 1 s (seconds ≈ 2^(value -1.12)).
- Frame interval stops growing above exposure 0.

Long-exposure look (exp 0, gain 100): dark fraction 0.07, dark mean 7.3 DN, temporal σ 2.09 DN, hot-pixel candidates 28. Indoor scene, not a dark frame: a first look only. Repeat with the lens cap on (bench test).

## MSMF (index 1)

| Mode | Measured fps (unique frames) | Reported fps | Jitter (ms) | Gaps | Repeated frames |
|---|---|---|---|---|---|
| 3840×2160 ???? | 24.0 | 30 | 10.6 | 2 | 19 |
| 2592×1944 ???? | 24.4 | 30 | 9.0 | 1 | 17 |
| 2048×1536 ???? | 24.0 | 30 | 10.9 | 2 | 18 |
| 1920×1080 ???? | 24.0 | 30 | 11.7 | 2 | 19 |
| 1600×1200 ???? | 24.3 | 30 | 10.0 | 1 | 17 |
| 1280×960 ???? | 24.5 | 30 | 9.9 | 1 | 18 |
| 1280×720 ???? | 24.3 | 30 | 10.0 | 1 | 18 |
| 1024×768 ???? | 24.3 | 30 | 9.6 | 1 | 17 |
| 800×600 ???? | 24.1 | 30 | 10.7 | 2 | 17 |
| 640×480 ???? | 24.3 | 30 | 9.6 | 1 | 17 |
| 320×240 ???? | 24.0 | 30 | 10.2 | 2 | 18 |

Not accepted (snapped): 2560×1440 auto→2048×1536

MJPEG passthrough: **not available** (FOURCC=MJPG: set False/False, frame 3840x2160 CV_8UC3 -> decoded image; FORMAT=-1: set False/False, frame 3840x2160 CV_8UC3 -> decoded image; CONVERT_RGB=0: set True/True, frame 12441600x1 CV_8UC1 -> decoded image).

| Control | Verdict | Reads back | Trials (requested→read back [changed]) |
|---|---|---|---|
| Exposure | works | no | -10→-6 [mean,region,sigma,blueRed,sharpness,diff]; -7→-6 [mean,region,sigma]; -3→-6 [mean,region,sigma,sharpness,diff] |
| Gain | works | no | 0→100 [region,sigma]; 128→100 [region,sigma,sharpness]; 255→100 [mean,region,sigma,saturation,sharpness,diff] |
| Brightness | works | no | -64→0 [region,sigma,sharpness]; 64→0 [mean,region,sigma,saturation,sharpness,diff] |
| Contrast | works | no | 0→1 [mean,sigma,saturation,diff]; 48→1 []; 95→1 [saturation,blueRed,sharpness] |
| Gamma | works | no | 64→100 [mean,region,sigma,sharpness]; 182→100 [mean,region,sigma,sharpness]; 300→100 [mean,region,sigma,saturation,sharpness,diff] |
| BacklightCompensation | ignored | no | 0→64 []; 50→64 []; 100→64 [] |
| Saturation | works | no | 0→60 [saturation]; 50→60 []; 100→60 [saturation] |
| Hue | works | no | -2000→0 [saturation,blueRed,diff]; 2000→0 [region,saturation,blueRed,diff] |
| WhiteBalanceBlueU | inconclusive | no | 2800→1 []; 4650→1 []; 6500→1 [] |
| WbTemperature | inconclusive | no | 2800→-1 []; 4650→-1 []; 6500→-1 [] |
| Sharpness | works | no | 4→0 [sharpness]; 7→0 [saturation,blueRed,sharpness] |
| Focus | inconclusive | no | 512→0 []; 1023→0 [] |
| Zoom | works | yes | 0→0 []; 9→0 [region,sigma,sharpness,diff] |
| Pan | works | yes | 0→0 []; 9→0 [region] |
| Tilt | works | yes | 0→0 []; 9→0 [region] |
| Roll | unsupported | no | 0→-1 [saturation,blueRed]; 9→-1 [saturation,blueRed] |
| Iris | unsupported | no | 0→-1 []; 9→-1 [] |
| AutoExposure | works | no | NaN→0 man [(manual reference)]; 0.75→0 auto [mean,region,sigma,saturation,blueRed,sharpness,diff]; 0.25→0 auto [mean,region,sigma,saturation,blueRed,sharpness,diff]; 1→0 auto [mean,region,sigma,saturation,blueRed,sharpness,diff]; 0→0 man [mean,region,sigma,saturation,blueRed,sharpness,diff]; 3→0 auto [mean,region,sigma,saturation,blueRed,sharpness,diff] |
| AutoWb | works | no | NaN→-1 auto [(manual reference)]; 1→-1 auto []; 0→-1 auto [] |
| AutoFocus | works | yes | NaN→0 man [(manual reference)]; 1→0 auto []; 0→0 man [] |

Exposure sweep at 3840×2160 ????, gain 100: units **Log2SecondsOffset**, interval slope 1.091, intercept -1.148 (log2 s), max accepted value –, frame interval there 0.466 s.

| Exposure | Read back | Median interval (ms) | fps (unique) | Repeated | Mean | Saturated |
|---|---|---|---|---|---|---|
| -13 | -6 | 32.1 | 29.25 | 2 | 2.8 | 0.0000 |
| -12 | -6 | 32.2 | 28.05 | 5 | 2.9 | 0.0003 |
| -11 | -6 | 32.1 | 30.25 | 0 | 3.1 | 0.0008 |
| -10 | -6 | 32.3 | 27.39 | 7 | 3.5 | 0.0011 |
| -9 | -6 | 32.2 | 30.05 | 0 | 4.2 | 0.0012 |
| -8 | -6 | 32.0 | 28.07 | 6 | 5.8 | 0.0012 |
| -7 | -6 | 32.1 | 29.71 | 1 | 9.0 | 0.0014 |
| -6 | -6 | 32.1 | 28.76 | 4 | 12.3 | 0.0015 |
| -5 | -6 | 32.2 | 28.76 | 4 | 20.7 | 0.0019 |
| -4 | -6 | 46.1 | 24.31 | 17 | 35.1 | 0.0029 |
| -3 | -6 | 48.1 | 19.69 | 31 | 41.3 | 0.0033 |
| -2 | -6 | 96.7 | 10.05 | 61 | 66.4 | 0.0067 |
| -1 | -6 | 205.0 | 4.98 | 30 | 104.9 | 0.0147 |
| 0 | -6 | 465.6 | 2.15 | 13 | 159.6 | 0.0806 |
| 1 | -6 | 469.5 | 2.14 | 24 | 159.7 | 0.0813 |
| 2 | -6 | 469.8 | 2.13 | 46 | 160.4 | 0.0814 |
- Read-back doesn't follow the requested value, so the accepted range comes from timing only.
- Doubles per step like log2 seconds, but value 0 gives 0.45 s, not 1 s (seconds ≈ 2^(value -1.15)).
- Frame interval stops growing above exposure 0.

Long-exposure look (exp -6, gain 0): dark fraction 0.09, dark mean 9.8 DN, temporal σ 1.73 DN, hot-pixel candidates 28. Indoor scene, not a dark frame: a first look only. Repeat with the lens cap on (bench test).

All driver controls were restored to their initial values.
