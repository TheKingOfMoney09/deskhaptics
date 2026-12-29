# DeskHaptics

Windows 11 desk haptics for a dedicated Sony SRS-XB12. Use the bass in your normal playback device or the rumble a game sends to a virtual Xbox controller. The app opens idle. Live playback uses a saved phone calibration and works without the phone connected.

## Live playback

1. Keep the Sony secure and away from the desk edge. Use **Windows sound** to make your headphones the default playback and communications device. Leave game audio routed to them. **Refresh** checks the devices again. DeskHaptics does not change Windows defaults.
2. The latest usable local sweep loads automatically. **Load profile** also accepts an original `*-grid.csv` with its JSON logs or a standalone run JSON. Only complete 51-frequency rows are offered, and the original speaker endpoint ID must match. **Calibration** opens the measurement window.
3. Choose **Sound** or **Controller**. Select a measured Windows volume, start with low strength, then click **Start haptics**. Starting sets only the Sony's volume. Stopping restores its earlier level if the endpoint is still present and the volume is unchanged. Check the level after a disconnect. The digital peak stays at or below the calibration level.
4. Adjust strength while playing. Use **Stop haptics**, Esc in the window, or **Ctrl + Shift + F10** from a game when the shortcut is available. Stop for movement, heat or distortion. Bluetooth adds latency and can briefly retain buffered sound. The strength slider is a signal control, not a physical acceleration guarantee.

### Sound

Select the device where you hear the game. [WASAPI loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) reads its shared playback mix, including other apps on that device. Audio stays in memory. The app mixes the channels to mono, filters roughly 24–110 Hz, and applies the selected gain with a peak limiter. **Resonance mix** blends the amplified bass waveform at 0% with a tone following the bass envelope at 100%. The tone uses the strongest measured point from 50–92 Hz at the selected volume.

### Controller

This mode requires the [ViGEmBus 1.22 driver](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0). The [project is retired](https://docs.nefarius.at/projects/ViGEm/End-of-Life/). Use **Driver setup** for the optional installer or release page. After installing, refresh and start haptics before opening a game. Select the virtual Xbox 360 pad in the game and enable vibration.

The virtual gamepad stays neutral. No game files are modified. Only feedback sent to this pad is available. Some games suppress rumble when the keyboard or another controller is active. Use Sound for those games. Large and small motor speeds drive separate measured peaks from 50–92 and 95–100 Hz. The stronger response is attenuated to balance the motors. Unrefreshed commands expire after three seconds, including long steady effects. Stop disconnects the virtual pad.

## Build and launch

Install the .NET 10 SDK with Windows Desktop support. The project uses NAudio.Wasapi 2.2.1 and Nefarius.ViGEm.Client 1.21.256.

```powershell
dotnet restore DeskHaptics.slnx
dotnet build DeskHaptics.slnx --no-restore
dotnet run --project Checks --no-build
dotnet run --project DeskHaptics --no-build
dotnet publish DeskHaptics/DeskHaptics.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

The checks generate samples in memory and simulate endpoint notifications. Add `-- --devices` to the Checks command to enumerate active outputs or `-- --window` to open and close the GUI without playback.

Optional hardware tests include `-- --live-silent <path-to-export.json>` for four seconds of headphone loopback with silent Sony buffers at the current volume, and `-- --pad` for an XInput feedback check with ViGEmBus installed and physical controllers disconnected. The second test reports the missing driver when unavailable. The driver is separate from the build. If the original installer is available under `Drivers` beside the executable, the app verifies its SHA-256 digest before opening it on request.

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

Measurements reflect a specific desk, speaker placement and mixer level. Repeat calibration after changing placement. The app scales a measured tone response to the live signal. Verify physical strength and game timing locally.
