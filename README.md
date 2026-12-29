# DeskHaptics

Turn bass or gamepad rumble into desk vibration with a **dedicated Windows playback device**. Choose a wired or Bluetooth speaker, or a bass shaker connected through its own audio output. Start in Basic mode without a phone, or measure your desk to tune the response.

**[Download the Windows x64 installer](https://github.com/TheKingOfMoney09/deskhaptics/releases/latest/download/DeskHaptics-Setup-x64.msi)** · [SHA-256 checksum](https://github.com/TheKingOfMoney09/deskhaptics/releases/latest/download/DeskHaptics-Setup-x64.msi.sha256) · [Releases](https://github.com/TheKingOfMoney09/deskhaptics/releases) · [Calibration guide](docs/Calibration.md)

## Choose a mode

| | Sound | Controller |
|---|---|---|
| Input | The shared audio mix playing through your headphones | Rumble sent by a game to a virtual Xbox 360 controller |
| Output | Amplified bass around 24–110 Hz, blended with your desk’s resonance | Separate tones for the large and small rumble motors |
| Controls | Strength, bass gain, resonance mix | Strength and live motor meters |
| Extra driver | None | Optional [ViGEmBus 1.22](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0) |

## Install

1. On Windows 11 x64, download **DeskHaptics-Setup-x64.msi** from the release link above. The MSI includes the .NET runtime. The installer is unsigned, so Windows may show an unknown publisher warning. You can compare the following PowerShell result with the release checksum.

   ```powershell
   Get-FileHash "$HOME\Downloads\DeskHaptics-Setup-x64.msi" -Algorithm SHA256
   ```
2. Run the MSI and follow the setup wizard. It installs for your Windows account and adds **DeskHaptics** to the Start menu.
3. Connect the haptic device. Use **Windows sound** in DeskHaptics to set your normal headphones or speakers as the default playback and communications device. Click **Refresh**.
4. Secure the speaker away from the desk edge. Check for loose objects before playing anything.

To remove the app, use **Settings → Apps → Installed apps → DeskHaptics → Uninstall**. Your calibration files stay in `%LOCALAPPDATA%\DeskHaptics\Runs`. ViGEmBus is managed separately.

## Change the haptic output

1. If playback is running, click **Stop haptics**. The routing controls unlock when playback stops.
2. In **Sound** mode, set **Game audio** to the device where you hear the game. In either mode, open **Haptic output** and choose the separate device that should vibrate. The dropdown lists active Windows playback devices with their endpoint IDs so you can distinguish identical names.
3. Set the haptic device low in Windows, between 1% and 95%. Keep headphones you are wearing out of the haptic path. Choose **Start haptics** and increase strength gradually.

DeskHaptics remembers the haptic output on this PC. If that device disconnects, reconnect it and click **Refresh** or select another one. The app will not silently switch to another speaker. Windows playback and communications defaults are reserved for regular audio.

**Basic mode** works immediately when the selected device has no measured profile. It keeps Windows volume unchanged, limits the signal to −24 dBFS and uses 75 Hz for resonance and the large motor, and 95 Hz for the small motor. These are presets. Actual desk response depends on your hardware.

**Already calibrated?** Select the original device. DeskHaptics finds its most recent usable grid. **Load profile** also accepts a standalone run JSON with complete rows, or an original `*-grid.csv` with its matching JSON logs beside it. Measurements are specific to the exact Windows endpoint, including when two devices have the same name.

## Optional calibration

Use a phone with [phyphox](https://phyphox.org/) on the same trusted Wi-Fi network. The sensor needs to deliver steady readings above 200 samples per second. The selected haptic output carries over to Calibration.

1. Place the phone flat on your desk. In phyphox open **Acceleration with g → ⋮ → Allow remote access**, then press **Play**.
2. Open **Calibration**, enter the phone’s local address and port, and choose **Connect**. Check the main audio device and the haptic output. Confirm the physical setup and use **Check sound** to verify routing.
3. Set the digital peak to −18 dBFS or lower, confirm the setup again and choose **Arm → Auto sweep**. The app measures 50–100 Hz in 1 Hz steps at 60–95% haptic output volume in 5-point steps. A full sweep takes about 29 minutes.
4. Stay nearby. Press **Esc** for movement, distortion, heat or discomfort. You can resume an interrupted sweep with **Load sweep**. One complete 51-frequency row is enough to use that volume in live mode.
5. Close Calibration to load your profile. Disconnect the phone and disable remote access in phyphox.

See the [calibration guide](docs/Calibration.md) for manual checks, recovery, measurement windows and CSV analysis.

## Play

Select a mode, start with low **Strength** and click **Start haptics**. With a measured profile, select a calibrated **Output volume** first. In that case the app sets only the selected haptic device’s volume and restores its prior level when stopped if the device remains connected and the volume is unchanged. Check the volume manually after a disconnect.

**Stop** with **Stop haptics**, **Esc** in the app, or **Ctrl + Shift + F10** from a game when the global shortcut is available. Bluetooth can add a short delay. Recalibrate if you move the speaker or change desks.

### Sound

Select the output where you hear the game. [WASAPI loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) includes other applications playing on that output. Live audio is processed in memory.

- **Bass gain** boosts the filtered waveform before the peak limiter.
- **Resonance mix** at 0% sends filtered bass alone. At 100%, the bass envelope drives a 75 Hz tone in Basic mode or the strongest measured frequency between 50 and 92 Hz with a profile. Intermediate values blend the two.
- The output meter is relative to the current digital peak limit. It does not measure physical acceleration.

### Controller

Choose **Driver setup** for the [official ViGEmBus release](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0). The [driver project is retired](https://docs.nefarius.at/projects/ViGEm/End-of-Life/). The MSI leaves it out. If you choose to install it, click **Refresh** afterward.

Start haptics **before opening the game**. Select the virtual Xbox 360 pad in the game and turn on vibration. The virtual pad sends no button presses. The game must send rumble to that pad. Some games stop rumble during keyboard play or send it only to a physical controller. Try Sound mode if both motor meters stay at zero.

With a measured profile, the large and small motors drive peaks in the 50–92 Hz and 95–100 Hz ranges. DeskHaptics attenuates the stronger response to balance the motors. Commands expire after three seconds without an update. Stopping disconnects the virtual pad.

## Troubleshooting

| Symptom | What to check |
|---|---|
| Start is disabled | Select a haptic output separate from your Windows defaults and game audio. Controller mode also needs ViGEmBus. |
| Missing device or measurements | Connect the device and click **Refresh**. Re-pairing can change the endpoint ID. Choose the new entry to use Basic mode or recalibrate. |
| No input in Sound | Select the device actually playing the audio and check that the game uses shared audio. |
| Vibration feels weak | Check the DeskHaptics mixer level and placement. Increase strength gradually or try more resonance mix. |
| Playback stops unexpectedly | Check for a disconnected device, mute, a Windows output change, or a change to the haptic output or app mixer volume. |

## Build from source

Use Windows x64 with the .NET 10 SDK and PowerShell 7.2 or newer.

```powershell
dotnet restore DeskHaptics.slnx
dotnet build DeskHaptics.slnx --no-restore
dotnet run --project Checks --no-build
pwsh -NoProfile -File Checks/Analyze.ps1
dotnet run --project DeskHaptics --no-build
```

The default checks use synthetic signals and simulated feedback. They do not play tones. To create the self-contained MSI and checksum, run the following command from the repository root.

```powershell
pwsh -NoProfile -File installer/Build.ps1
```

The script restores WiX 5.0.2 and its UI extension under `dist/tools`, publishes the Windows x64 app, and writes the installer and SHA-256 file under `dist`. Local recordings, calibration profiles and driver installers are excluded.

<details>
<summary>Optional diagnostics</summary>

Append one option to `dotnet run --project Checks --no-build --` after the Debug build.

| Option | Effect |
|---|---|
| `--devices` | Lists active playback devices. |
| `--window` | Opens and closes the calibration window without playback. |
| `--live-silent <path-to-export.json>` | Checks the export against the local grid and runs four seconds of headphone loopback with silent output on the calibrated device. |
| `--basic-silent "<device name>"` | Tests the selected non-default output with silent buffers and no profile or volume changes. |
| `--pad` | Exercises XInput feedback with ViGEmBus installed and other controllers disconnected. |
| `--verify-transition` | Requires a Sony starting at 65%. Temporarily sets it to 70%, streams ten seconds of silence and checks restoration. Close other audio on the speaker first. |

</details>
