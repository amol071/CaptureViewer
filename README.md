<p align="center"><img src="Assets/logo.png" width="128" alt="Capture Viewer logo"></p>

# Capture Viewer

Lightweight Windows app to view your capture card's video and audio with low latency. No Streamlabs or OBS needed.

## Features
- Low-latency video (DirectShow, no clock scheduling) and audio passthrough (WASAPI) with drift correction
- Adjustable audio sync, volume and live level meter
- Auto capture format that picks the best mode for your display
- Floating control bar that appears when you hover near the bottom
- Fullscreen, always on top, hide cursor in fullscreen
- Settings window (devices, audio latency, display, startup) and About window with build and git details
- Splash screen, remembers window position and all settings

## Shortcuts
| Key | Action |
| --- | --- |
| Space | Start / stop |
| F or F11 | Fullscreen |
| Esc | Exit fullscreen |
| M | Mute |
| Up / Down | Volume |
| T | Always on top |
| Ctrl + , | Settings |
| F1 | About |
| Double-click video | Fullscreen |

## Build
Requires the .NET 8 SDK (or newer) on Windows.

    dotnet build
    dotnet run

Standalone exe:

    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true

Installer: publish first, then compile `installer.iss` with Inno Setup.

## Tips
- Close Streamlabs/OBS first; a capture card can only be used by one app at a time.
- Turn off "Listen to this device" on the capture card's audio input in Windows Sound settings, or you will hear the audio twice.
- Settings are stored in `%AppData%\CaptureViewer\settings.json`.
