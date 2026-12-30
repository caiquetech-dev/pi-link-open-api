# PI-Link Scope · First test

[Download the developer kit for Windows and Android](https://github.com/caiquetech-dev/pi-link-open-api/releases/download/v1.0.0-beta.1/PI-Link-Developer-Kit-1.0.0-beta.1.zip) and extract the ZIP. The kit includes prebuilt sample apps. GitHub's automatic source archives are for building the apps yourself.

## 1. Check the demo

- **Windows x64** — Run `Windows/PI-Link Scope.exe` on Windows 10 build 19041 or later, or Windows 11. The executable includes its .NET runtime and is unsigned.
- **Android 8 or newer** — Install `Android/PI-Link Scope.apk` on a test device. This is a test-signed beta build.

Both open in **Demo**. Look for a green ADC waveform and a blue FFT spectrum. The larger peak should be at **488.3 Hz** and the smaller one at **1,831.1 Hz**. Choose **Freeze** to pause the display and **All samples** to view the full 2,048-sample frame. No radar or account is required.

## 2. Connect your radar

1. Disconnect the radar from other apps. Use one receiver at a time.
2. On **Windows**, choose **Scan radars**, select your device and firmware profile, then choose **Connect radar**. On **Android**, tap **Radar**, choose a profile, allow the requested Bluetooth permissions and select your device.
3. If you have a v3 radar but don't know the sampling rate, select the unknown-rate v3 profile. The axes show sample numbers and FFT bins until you choose a confirmed rate. The firmware rate cannot be inferred from the frame bytes.
4. Watch for **LIVE**, advancing frame numbers and a changing waveform. Try a few pitches and check the gap counter. Select **Stop** to release the connection.

Direct Bluetooth provides ADC samples. The FFT peak is a signal frequency. Live calculated pitch speeds and session CSV export require the separate PI Speed Live companion, which is **not included in this release**.

## 3. Match pitches to two cameras offline

Use `source/fixtures/pitches.json` from the developer kit or [fixtures/pitches.json](https://github.com/caiquetech-dev/pi-link-open-api/blob/v1.0.0-beta.1/fixtures/pitches.json) from the repository. This file is a sample API response to load in your own software. It does not require the companion or a pairing code.

The sample resumes after pitch 11. Pitches **12 and 13 both read 128.4 km/h**. Use `(session_id, pitch_number)` to identify each throw and attach both camera clips to that key. Loading the file twice should still give you two throws with four clip references in total.

| Pitch | Timestamp to try first (UTC) | Reason |
| --- | --- | --- |
| 12 | 12:00:07.210 | `estimated_peak_at` is available |
| 13 | 12:00:14.810 | The observation estimate is null, so use `confirmed_at` with a wider search window |

The example times are synthetic. For existing clips, shift them to your video timeline while keeping the 7.6-second interval. With live readings, the radar observation may differ from the instant of release or contact. Check each camera's offset separately.

### Windows C#

Run from the extracted kit directory with a reference to the PiLink package.

```csharp
using PiLink;
var body = File.ReadAllText("source/fixtures/pitches.json");
var batch = PitchClient.ParseBatch(body, "c9acbacec3ba48dabed47c1cf9fdf28a", 11);
foreach (var pitch in batch.Pitches)
    Console.WriteLine($"{batch.SessionId}/{pitch.PitchNumber} {pitch.EstimatedPeakAt ?? pitch.ConfirmedAt:O}");
```

### Android Kotlin

Copy the fixture into your app's `src/main/assets/pitches.json`. In an activity with the SDK installed, load the response as follows.

```kotlin
val body = assets.open("pitches.json").bufferedReader().use { it.readText() }
val batch = us.pispeedlab.pilink.PitchClient.parseBatch(body, "c9acbacec3ba48dabed47c1cf9fdf28a", 11)
for (pitch in batch.pitches) {
    val time = pitch.estimatedPeakAt ?: pitch.confirmedAt
    println("${batch.sessionId}/${pitch.pitchNumber} $time")
}
```

## 4. Share feedback

Please include your OS, selected firmware profile, whether the frame counter advanced, any gaps and whether the two example pitches mapped correctly. A short description is enough. Keep pairing codes, device identifiers and personal video out of public reports.

[Windows SDK](https://github.com/caiquetech-dev/pi-link-open-api/tree/v1.0.0-beta.1/windows) · [Android SDK](https://github.com/caiquetech-dev/pi-link-open-api/tree/v1.0.0-beta.1/android) · [Bluetooth UUIDs and frame layout](https://github.com/caiquetech-dev/pi-link-open-api/blob/v1.0.0-beta.1/raw-ble.md) · [Camera timing notes](https://github.com/caiquetech-dev/pi-link-open-api/blob/v1.0.0-beta.1/README.md#match-two-cameras)
