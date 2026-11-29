<p align="center"><img src="Assets/logo.png" width="128" alt="Capture Viewer logo"></p>

# Capture Viewer

Lightweight Windows app to view your capture card's video and audio with low latency. No Streamlabs or OBS needed.

## Features
- Low-latency video (DirectShow, no clock scheduling) and audio passthrough (WASAPI) with drift correction
- **Recording** up to 4K / 60 fps using NVIDIA NVENC (H.264 or HEVC) through FFmpeg, or CPU x264
  - Constant frame rate with audio locked to the same clock, so long recordings stay in sync
  - Records to MKV (crash-safe), then converts to MP4 automatically
- **Screenshots** at full capture resolution (PNG or JPG, optional copy to clipboard)
- Configurable hotkeys for every action, plus optional global hotkeys for screenshot and record
- Colour themes (Midnight, Ocean, Emerald, Sunset, Rose, Graphite, Light) with live preview
- Auto capture format that picks the best mode for your display
- Floating control bar that appears when you hover near the bottom, REC indicator while recording
- Fullscreen, always on top, hide cursor in fullscreen, remembers all settings

## Default hotkeys
All of these can be changed in Settings > Hotkeys.

| Key | Action |
| --- | --- |
| Space | Start / stop preview |
| S | Screenshot |
| R | Start / stop recording |
| F | Fullscreen (Esc exits) |
| M | Mute |
| Up / Down | Volume |
| [ / ] | Audio delay -10 / +10 ms |
| T | Always on top |
| Ctrl + , | Settings |
| F1 | About |
| Ctrl + Alt + S / R | Global screenshot / record (enable in Settings) |

## FFmpeg (included)
Recording uses FFmpeg, which ships with the app. The first build downloads it once (about 140 MB) into
`ffmpeg\ffmpeg.exe` in the project folder; every build, publish and the installer then include it automatically.
To use a different build, replace that file (or pick one in Settings > Recording).

## Logs
Logs are written to the `log` folder next to the app (or `%LocalAppData%\CaptureViewer\log` if that folder
is not writable). There is one file per day plus a full FFmpeg log for every recording. Logs older than
14 days are deleted automatically. Settings > Startup has an "Open log folder" button.

## Build
Requires the .NET 8 SDK (or newer) on Windows.

    dotnet build
    dotnet run

Standalone exe:

    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

Publish (self-contained, FFmpeg included):

    dotnet publish -c Release

Installer: publish first, then compile `installer.iss` with Inno Setup.

## Tips
- Close Streamlabs/OBS first; a capture card can only be used by one app at a time.
- Turn off "Listen to this device" on the capture card's audio input in Windows Sound settings, or you will hear the audio twice.
- Settings are stored in `%AppData%\CaptureViewer\settings.json`.
