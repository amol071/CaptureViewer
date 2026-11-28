# Capture Viewer

Windows app that shows a capture card's video and plays its audio with minimal latency.

## Requirements
- Windows 10/11
- .NET 8 SDK (or Visual Studio 2022 with the .NET desktop workload)

## Build and run
    dotnet build
    dotnet run

Or open CaptureViewer.csproj in Visual Studio and press F5.

To produce a standalone exe:
    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true

## Usage
1. Close Streamlabs/OBS (the capture card can only be used by one app at a time).
2. Open Settings (gear icon) and pick the video device and its audio input.
3. Click Start (or press Space).
4. Adjust Audio sync with - / + (typically 30-60 ms) until lips match.
5. The control bar hides after a few seconds; move the mouse to bring it back.

Shortcuts: Space start/stop, F or F11 fullscreen, Esc exit fullscreen, M mute,
Up/Down volume, double-click video for fullscreen.

Turn off "Listen to this device" on the capture card's audio input in Windows Sound
settings, otherwise you will hear the audio twice.

Settings are saved to %AppData%\CaptureViewer\settings.json.
