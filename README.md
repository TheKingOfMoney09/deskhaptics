# DeskHaptics

Experimental Windows 11 desk vibration calibration for a dedicated Bluetooth speaker. The first milestone measures desk acceleration with a phone. Playback uses a single explicitly selected WASAPI shared-mode endpoint. The app starts disarmed. It leaves Windows routing and volume alone.

## Build and launch

Install the .NET 10 SDK with Windows Desktop support. Tested with SDK 10.0.302 and NAudio.Wasapi 2.2.1.

```powershell
dotnet restore DeskHaptics.slnx
dotnet build DeskHaptics.slnx --no-restore
dotnet run --project Checks --no-build
dotnet run --project DeskHaptics --no-build
```

The checks generate samples in memory and simulate endpoint notifications. Add `-- --devices` to the Checks command to enumerate active outputs or `-- --window` to open and close the GUI without playback.

## First measurement

1. Keep wired headphones as the normal output. Connect the Sony SRS-XB12 via Bluetooth. Stabilize the speaker and phone on the desk, away from edges. Clear loose objects. Use a moderate, fixed speaker volume. Note its setting, phone orientation, distance and contact materials.
2. Select the headphones and the Sony by name and endpoint ID. Confirm the setup checkbox. In phyphox choose [Acceleration with g](https://phyphox.org/experiment/acceleration-with-g/) and start recording. Leave the phone untouched.
3. Arm and start the initial sequence. It contains 10 seconds of silence, then 65 Hz at −36 dBFS peak with 0.5 s ramps, 3 s steady and 4 s rest. The −30 dBFS ceiling is a provisional digital limit. Physical sound and vibration depend on volume, placement and hardware.
4. Press Esc or Stop now for distortion, movement, overheating or discomfort. Bluetooth may retain buffered audio briefly. Pause interrupts the current trial and keeps remaining trials for manual rearming. Each completed or interrupted run disarms. Refresh and reselect after a disconnect.
5. Record observations and export the phone's timestamped x/y/z acceleration as CSV. Keep the matching JSON log from Export log or `%LOCALAPPDATA%\DeskHaptics\Runs`. Keep both private. Log timestamps describe software events and include setup and buffering delays.
6. Only after checking the first test, use Load sweep at a confirmed level. It starts with a baseline and tests 60, 65, 70, 75, 81 and 65 Hz. Verify each setting with a supervised single test before a batch. Keep placement and volume fixed. Check sampling rate before interpreting spectra. Resolving 81 Hz requires more than 162 samples/s and sufficiently regular timing.

## Status

Calibration prototype. Physical routing, disconnect behavior, Bluetooth latency, sensor sampling and desk response require local verification. Reactive playback and profile selection depend on validated measurements.
