# Unchudification

A Windows app that turns in-game deaths into push-ups. It watches the games you choose, recognizes
a death or game-over screen, and shows an overlay asking for a few push-ups. Your webcam can
count them with on-device pose estimation, or you can count them by hand.

Everything runs locally: no account, no cloud, no telemetry. The only network use is the optional
update check, which asks GitHub once a day whether there is a newer release.

## Features

- **Game recognition**: per-game profiles with colour, image-match and on-screen text (Windows OCR) rules,
  evaluated cheapest first. Automatic setup creates a profile from one event screenshot and one
  normal gameplay screenshot; a profile editor lets you fine-tune areas and thresholds.
- **Push-up challenges**: a full-screen overlay on the game's monitor with progress, audio cues and
  a grace period between challenges.
- **Webcam verification**: MoveNet pose estimation (ONNX Runtime, CPU) counts push-ups from your
  elbow angle, with a per-user calibration. The camera is on only during a challenge or calibration.
- **Low overhead**: nothing is captured unless a configured game is running and in the foreground,
  and screenshots are taken only every couple of seconds while it is.
- **Stays out of the way**: runs from the notification area (tray), can start with Windows, and
  closing the window keeps it watching (Exit from the tray icon quits).

## Safety and privacy

- A challenge can always be skipped: press **Esc**, click **Skip**, or use Alt+F4. The app never
  blocks Windows or locks you out of your computer.
- Webcam frames stay in memory and are discarded after the challenge. Nothing is recorded or uploaded.
- The app does not read or modify game memory and does not interact with anti-cheat software; it
  only takes screenshots of the game window.
- Settings, profiles, the death screen each profile was made from (shown on the Detection page), and an error log live in `%LOCALAPPDATA%\Unchudification`.

## Requirements

- Windows 10 version 2004 (build 19041) or later, 64-bit
- A webcam is optional

Games in exclusive fullscreen may not be capturable; borderless or windowed mode works best.

## Installing

Download `Unchudification-Setup-<version>.exe` from the
[latest release](https://github.com/Cymouz/Unchudification/releases/latest) and run it. It installs
for your user only (no administrator rights), includes everything it needs, adds a Start menu
shortcut, and can be removed from Settings > Apps. Your settings and game setups are kept unless
you choose to delete them when uninstalling.

Prefer not to install? The `-portable.zip` runs from any folder.

Windows may show a SmartScreen warning because the installer isn't code-signed: choose
More info > Run anyway.

### Updates

From version 0.1.2 the installed app keeps itself up to date (Settings > Updates; on by default).
It downloads a new release from this repository's GitHub releases, checks it against GitHub's
SHA-256, and installs it when no game is running and the window is closed, then starts again in
the tray. Turn it off to only update by hand. The portable copy just tells you when a new version
is out.

### Push-ups not counting?

Try Settings > Camera > Push-up sensitivity (Strict, Normal or Relaxed)
or calibrate. Each challenge adds a short line of numbers to
`%LOCALAPPDATA%\Unchudification\Logs\pushups.log` (elbow angles and which check passed or failed
on each camera frame; no images). It stays on your PC and shows why a push-up wasn't counted.

## Building

```powershell
dotnet build Unchudification
dotnet run --project Unchudification
```

Tests (a console program covering recognition, challenges, pose detection, calibration, sounds,
capture fallback, false triggers, sound-cue matching and the main window layout):

```powershell
dotnet run --project Unchudification.RecognitionTests
```

Release build (runs the tests, then puts `Unchudification-Setup-<version>.exe` and a portable zip in
`artifacts\`). Setup.exe needs [Inno Setup 6](https://jrsoftware.org/isinfo.php)
(`winget install JRSoftware.InnoSetup`):

```powershell
.\tools\publish.ps1
```

## Customizing sounds

Put WAV files with the same names as those in `Unchudification/Assets/Sounds` into
`%LOCALAPPDATA%\Unchudification\Sounds` to replace them without rebuilding.
`tools/generate_placeholder_sounds.py` regenerates the placeholder sounds.

## Project layout

| Folder | Contents |
|---|---|
| `Unchudification/Services` | Process monitoring, window capture, recognition strategies, challenge manager, settings, sounds |
| `Unchudification/ExerciseSystem` | Camera access, pose estimation, push-up detection and calibration |
| `Unchudification/ViewModels`, `Views` | WPF user interface (MVVM) |
| `Unchudification.RecognitionTests` | Test program and benchmarks |
| `tools` | Release script and sound generator |

## Third-party components

- [ONNX Runtime](https://github.com/microsoft/onnxruntime) (MIT License)
- MoveNet SinglePose Lightning by Google (Apache License 2.0), ONNX conversion from
  [Xenova/movenet-singlepose-lightning](https://huggingface.co/Xenova/movenet-singlepose-lightning)

## License

Unchudification is free software under the [GNU General Public License v3.0 or later](LICENSE).
You may use, study, share and modify it; if you distribute a modified version, you must share its
source code under the same licence.

The bundled ONNX Runtime (MIT) and MoveNet model (Apache 2.0) keep their own licences, both
compatible with the GPL.
