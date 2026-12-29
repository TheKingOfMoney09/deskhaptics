# DeskHaptics

Experimental Windows 11 desk vibration calibration for a dedicated Bluetooth speaker. A phone measures desk acceleration. Playback uses a single explicitly selected WASAPI shared-mode endpoint. The app starts disarmed and leaves Windows routing unchanged. Only automatic calibration adjusts the selected speaker's Windows volume.

## Build and launch

Install the .NET 10 SDK with Windows Desktop support. Tested with SDK 10.0.302 and NAudio.Wasapi 2.2.1.

```powershell
dotnet restore DeskHaptics.slnx
dotnet build DeskHaptics.slnx --no-restore
dotnet run --project Checks --no-build
dotnet run --project DeskHaptics --no-build
```

The checks generate samples in memory and simulate endpoint notifications. Add `-- --devices` to the Checks command to enumerate active outputs or `-- --window` to open and close the GUI without playback.

For an optional hardware check, close other audio on the Sony and set its Windows volume to 65%. Run `dotnet run --project Checks --no-build -- --verify-transition`. This uses the same WPF and audio threads as calibration. It sets the Sony to 70%, streams ten seconds of silence, then checks that the original 65% was restored.

## Live phone connection

Connect both devices to the same trusted Wi-Fi network. In phyphox open **Acceleration with g**, select **⋮ → Allow remote access**, and press Play. Enter the phone's Wi-Fi IPv4 address and port in DeskHaptics and click Connect. Keep the experiment in the foreground. Disconnect and disable remote access when finished. The app reads the [phyphox remote interface](https://phyphox.org/docs/remote-interface/) without controlling recording or sending data to a cloud service.

The meter uses the last 0.75 seconds of phone data and removes the mean of each axis before calculating combined RMS and peak in m/s². It reports the median timestamp-based sample rate. The response grid shows the latest measured RMS for the current endpoint, Windows volume, frequency and digital peak. A tilde marks slow or irregular sampling. Measurements are saved in the trial JSON, with no CSV transfer required. For each trial, alignment estimates phone time at WASAPI start using the most recent request midpoint. Bluetooth lag and Wi-Fi jitter can shift the window. Single tests use seconds 0.7–1.3, full tones 1–3 and baselines 2–8. Prefer full tones for comparisons. The app stops if the phone stream drops during a connected trial.

## Automatic calibration

Start phyphox and connect the Galaxy. Select the Sony SRS-XB12, check the physical setup, and arm at a Windows volume of 90% or below. Set the digital peak to −18 dBFS or lower. Use **Auto sweep** while present at the desk. The app changes only the selected Sony's Windows volume. It tries to restore the initial volume on completion or cancellation if the endpoint is still present and the volume has not been changed externally. Check the speaker setting after a disconnect.

The sweep covers 50–100 Hz in 1 Hz steps and Windows volume 60–95% in 5-point steps. Each row has 10 seconds of silence followed by 51 three-second tones with one second of rest. One start schedules all 408 points in about 29 minutes. Secure the speaker against sliding before starting. During a brief Wi-Fi interruption playback pauses for up to 30 seconds and retries the interrupted point up to twice if the same experiment recovers. A paused or changed experiment stops the run. Press Esc for movement, unwanted noise or discomfort. Automatic stop thresholds of 0.6 m/s² RMS or 1.5 m/s² peak are provisional. A phone cannot reliably detect speaker movement.

To pick up after closing the app, connect the original speaker and click **Load sweep**. Choose the original `*-grid.csv` in `%LOCALAPPDATA%\DeskHaptics\Runs`. Keep the JSON logs beside it, including logs created by later resumes. Check the restored count, placement, and digital peak. Once the live phone meter is back, confirm the setup, click **Arm → Resume sweep**, and accept the prompt. The app takes a new baseline for each remaining row and plays only missing points. When resuming in the same window, skip **Load sweep**.

Each completed trial saves its phone samples in a local CSV beside the JSON run log. **Results CSV** exports the grid summary. The heatmap uses the central second of each tone. It ranks the estimated RMS above the row baseline by subtracting baseline power, assuming uncorrelated noise. The strongest measured setting is a candidate for repeat tests, not a validated operating limit. Calibration requires regular sampling above 200 samples/s. Results depend on placement, signal level and Bluetooth timing.

## First measurement

If the low tone seems silent, arm the speaker and use **Check sound** before recording. This separate check plays three 2-second tones at −36 dBFS on a single stream, with one second of silence between them. The 440 Hz reference checks audibility and the 81 Hz and 65 Hz tones compare bass response at the same digital peak. The app disarms afterward. Keep the volume fixed. The check is excluded from calibration logs.

1. Keep wired headphones as the normal output. Connect the Sony SRS-XB12 via Bluetooth. Stabilize the speaker and phone on the desk, away from edges. Clear loose objects. Use a moderate, fixed speaker volume. Note its setting, phone orientation, distance and contact materials.
2. Select the headphones and the Sony by name and endpoint ID. Confirm the setup checkbox. In phyphox choose [Acceleration with g](https://phyphox.org/experiment/acceleration-with-g/) and start recording. Leave the phone untouched.
3. Use Arm → Single test for a 2-second preview. Start at 65 Hz and −18 dBFS (12.6% digital peak). If weak and clean, manually try −12 dBFS (25.1%) and then −6 dBFS (50.1% maximum). Recheck the setup and rearm for each test. The initial sequence follows the sliders until edited. Start the sequence at a confirmed level for 10 seconds of silence, then a tone with 0.5 s ramps, 3 s steady and 4 s rest. Physical sound and vibration depend on volume, placement and hardware. The analyzer skips previews.
4. Press Esc or Stop now for distortion, movement, overheating or discomfort. Bluetooth may retain buffered audio briefly. Pause interrupts the current trial and keeps remaining trials for manual rearming. Each completed or interrupted run disarms. Refresh and reselect after a disconnect.
5. Record observations and export the phone's timestamped x/y/z acceleration as CSV. Keep the matching JSON log from Export log or `%LOCALAPPDATA%\DeskHaptics\Runs`. Keep both private. Log timestamps describe software events and include setup and buffering delays.
6. For the response map, manually set the Sony's Windows volume to 60% and keep the digital peak fixed. The app allows 1–90% and stops a run if either volume changes. Click a frequency in the active row and use Single test. Rate the response after each test. A movement or distortion rating blocks that exact setting for the session. Repeat at a different Windows volume only after checking stability. The grid shows the latest rating and repeat count for this session. Ratings are saved in individual logs.
7. In Sequence editor, Load checked sweep uses only the rated, completed points at the current endpoint, volume and digital peak. It starts with a baseline and repeats the first frequency at the end. Use a separate recording per row. Verify placement and levels before running a batch. Resolving 100 Hz requires more than 200 samples/s and sufficiently regular timing.

## Analyze a recording

Extract the raw acceleration CSV from the phyphox export. Use the time column in seconds or milliseconds and acceleration x/y/z in m/s². Supply the phone recording time in seconds at the first logged trial start. The example uses 2.5 seconds. Check alignment against the quiet and active intervals before interpreting results.

```powershell
dotnet run --project Analyze --no-build -- local-data/acceleration.csv local-data/run.json 2.5 > local-data/results.csv
pwsh -NoProfile -File Checks/Analyze.ps1
```

The analyzer reports sample timing on stderr. It uses seconds 2–8 of the baseline, 1–3 of manual tones and 1–2 of automatic tones, with independent axis mean removal. Output includes Windows and app volume, axis and combined RMS, combined peak and the latest baseline RMS. The above-baseline estimate subtracts baseline power assuming uncorrelated noise. The tone columns estimate RMS at the commanded frequency using a Hann-weighted projection. They require a median rate above 200 Hz and all intervals within 20% of the median. Sensor filtering, clipping, timing offsets and Bluetooth lag still require review. The script tests synthetic data against the Debug build.

## Status

Calibration prototype. Physical routing, disconnect behavior, Bluetooth latency, sensor sampling and desk response require local verification. Reactive playback and profile selection depend on validated measurements.
