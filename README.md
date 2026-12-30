# PI-Link Open API

**[Download the Beta 1 developer kit](https://github.com/caiquetech-dev/pi-link-open-api/releases/download/v1.0.0-beta.1/PI-Link-Developer-Kit-1.0.0-beta.1.zip)** · [First test](QUICKSTART.md) · [Windows C#](windows/README.md) · [Android Kotlin](android/README.md) · [MIT](LICENSE)

PI-Link Scope plots raw ADC samples and their FFT spectrum on Windows and Android. Open the sample in **Demo** without a radar, or connect to your own PI-Link over Bluetooth LE. The kit includes both sample apps, the C# NuGet package, the Kotlin AAR and source code.

**For simulator developers** · [Try two example pitches](QUICKSTART.md#3-match-pitches-to-two-cameras-offline) with your camera software. The public beta includes the pitch client and synthetic readings. Live calculated speeds and session CSV export require a separate PI Speed Live companion app, which is outside this release.

| Goal | Connect the radar to | What your application receives |
| --- | --- | --- |
| Work with the Doppler signal | Your own Windows or Android BLE client | [RAW frames and ADC samples](raw-ble.md) |
| Test camera matching offline | No radar needed | [Two example pitches](fixtures/pitches.json) with the same speed and distinct timestamps |
| Receive live pitch speeds with companion access | PI Speed Live on a separate phone | [Pitch API](openapi.yaml) over local HTTPS, or a session CSV |

Use one route at a time. The radar sends samples. The closed-source companion app computes speeds on the phone. No cloud service or upload of video is required for either route.

## First run

1. Launch Scope. In **Demo**, the 2,048 synthetic ADC samples contain tones at bins 64 and 240. At 15,625 samples/s the peaks should be near 488.3 and 1,831.1 Hz. Select **Freeze** to inspect a trace. **All samples** switches the waveform between a 256-sample detail and the whole frame. FFT always uses the whole frame.
2. For direct BLE, close any other radar app. On Android tap **Radar** and choose a profile. On Windows click **Scan radars**, choose your device and profile, then **Connect radar**. Select the rate for your firmware. If unknown, leave it unset. The axes then show sample and bin numbers. The gap counter counts detected discontinuities since connection.
3. Press **Stop** to release BLE. If you have separate access to the companion app, follow the pairing steps below.

The waveform shows original counts. The FFT subtracts the frame mean, applies a periodic Hann window and displays one-sided linear peak amplitude in counts. For an N-point FFT, the scale factor is 4/N for interior bins and 2/N for DC and Nyquist. The displayed frequency peak can come from noise or other motion. It is not a confirmed pitch.

## Client SDKs

The Kotlin functions use lower camel case. The C# equivalents are `RadarBluetooth.ReadFrames` and `PitchClient.ReadPitches`. Sample source is in [ScopeActivity.kt](android/sample/src/main/java/us/pispeedlab/scope/ScopeActivity.kt) and [Program.cs](windows/Scope/Program.cs).

| Operation | Input | Result |
| --- | --- | --- |
| `readFrames` | Selected BLE device and wire profile | Validated frame bytes, sequence, encoding, integer samples, `sampleRateHz` from the firmware profile (null if unknown), elapsed receipt time in microseconds and a discontinuity flag. Cancelling releases BLE. |
| `readPitches` | Paired session, last saved pitch number and maximum wait | One [pitch batch](openapi.yaml). Cancelling the request leaves the session and its history intact. |

## Receive pitch speeds

These instructions require the closed-source companion. To test the client with this release alone, use the [offline example](QUICKSTART.md#3-match-pitches-to-two-cameras-offline).

1. Install the PI Speed Live **pitch beta** on an Android phone. Older scoreboard-only versions cannot provide this endpoint. Connect the phone and your Windows PC or second Android device to the same private IPv4 Wi-Fi network. Keep the companion app in the foreground.
2. In PI Speed Live tap **Connect radar**, select your own radar, choose **Pitch speed**, then **Start session**. Tap **Share on Wi-Fi** only if you want live access. A reader can see every pitch recorded since the session started. Leave the separate scoreboard off.
3. In Scope choose **Pitches → Scan QR** on Android, or **Scan QR** on Windows. Aim at the code shown on the phone. The QR is UTF-8 JSON with `host` (private IPv4), `port` (integer), `session_id`, `certificate` (base64 DER) and `token` (unpadded base64url). You can also transfer the pairing text directly between trusted devices. Never post it or send it to a QR website. The client pins the supplied certificate to this connection, checks validity and address, and refuses redirects.
4. The sample starts at `after=0`. For a custom receiver send the token in the header and use an HTTP timeout longer than the requested wait. Stopping sharing revokes the token. Sharing also ends after 12 hours, on a Wi-Fi address change or when the app leaves the foreground. Pair again after re-enabling sharing.

```http
GET /v1/pitches?after=11&wait_ms=15000 HTTP/1.1
Host: 192.0.2.1:8443
Authorization: Bearer <session-read-token>
Accept: application/json
```

The address is an example. The request above resumes after pitch 11. When a pitch is already available, the phone responds immediately. Otherwise it waits up to 15 seconds for a pitch or state change.

```json
{
  "session_id": "c9acbacec3ba48dabed47c1cf9fdf28a",
  "state": "measuring",
  "server_time": "2026-12-29T12:00:14.840Z",
  "pitches": [
    {
      "pitch_number": 12,
      "speed": 128.4,
      "unit": "kmh",
      "confirmed_at": "2026-12-29T12:00:07.460Z",
      "estimated_peak_at": "2026-12-29T12:00:07.210Z"
    },
    {
      "pitch_number": 13,
      "speed": 128.4,
      "unit": "kmh",
      "confirmed_at": "2026-12-29T12:00:14.810Z",
      "estimated_peak_at": null
    }
  ],
  "next_after": 13
}
```

Both pitches count, even though their speeds are equal. Use the pair `(session_id, pitch_number)` as the unique key. Convert to mph for display with `speed / 1.609344`. A pitch number counts confirmed readings only. A pitch missed by the radar has no number.

### Resume without losing a pitch

```text
after = saved cursor for the paired session, or 0
repeat:
    batch = readPitches(after, wait_ms=15000)
    require batch.session_id equals the paired session ID
    require consecutive numbers from after + 1 through batch.next_after
    in one local transaction:
        store each pitch by (session_id, pitch_number), ignoring duplicates
        save batch.next_after for this session
    after = batch.next_after
    if batch.state is full: stop
```

* A timeout returns HTTP 200 with an empty list and the same cursor. A disconnected radar gives `waiting_for_radar`. Keep reading with the last saved cursor.
* On transport failure, back off and retry that cursor while sharing remains active. Respect `Retry-After` on 429. Stop on certificate failure or 401. For 409, check the paired session and the stored cursor before replaying. See the [OpenAPI contract](openapi.yaml) for parameter bounds and errors.
* At 1,000 pitches the session becomes `full`. Read the final batch before stopping. Ending the session or leaving the foreground closes live access. Obtain the CSV for any unread pitches. A new session starts at 1 with a new ID.

## Match two cameras

Use one receiver for both video streams and keep a rolling video buffer. Confirmation happens after the radar observation, and a network retry can deliver older pitches.

* Use `estimated_peak_at` when available. The radar observation can occur at a different time from ball release or bat contact. Otherwise use `confirmed_at` and allow a wider search window. Both timestamps use the phone's session clock. Never use HTTP arrival time as the pitch time.
* To align with the PC, request `wait_ms=0`. Record PC times `t0` and `t1` around the call. Estimate the phone's lead as `server_time − (t0 + t1) / 2` in milliseconds. Prefer a short round trip. Repeat during long sessions. Process any returned pitches under the same cursor rules.
* Subtract that lead from the chosen timestamp. Map this PC time to each camera's video timeline using a separately measured offset for each camera. Check alignment against visible calibration throws. If clocks drift, clips overlap, or the observation is outside the buffer, flag it for review. Frame-level accuracy is unverified.

## Export without a live connection

In the separate PI Speed Live companion, start a session with local sharing disabled. Tap **End session → Export CSV** before discarding the session or closing the app. The UTF-8 CSV uses the same IDs, values and timestamps as the live response. An empty final field means no timing estimate.

```csv
session_id,pitch_number,speed,unit,confirmed_at,estimated_peak_at
c9acbacec3ba48dabed47c1cf9fdf28a,12,128.4,kmh,2026-12-29T12:00:07.460Z,2026-12-29T12:00:07.210Z
c9acbacec3ba48dabed47c1cf9fdf28a,13,128.4,kmh,2026-12-29T12:00:14.810Z,
```

## Test and reuse

Both SDKs test against the same [synthetic BLE stream](fixtures/v3.bin) and [pitch response](fixtures/pitches.json). The stream starts with the three [documented vectors](raw-ble.md#decoder-test-vectors) and adds sequence 2, cycling through all five Delta64 widths. Its blocks start at zero and alternate 0 and −1.

The original SDK code, examples, fixtures and specifications in this directory are under the [MIT license](LICENSE). PI Speed Live, its speed calculation, radar firmware and product branding are outside this grant. See [third-party notices](THIRD-PARTY.md) for dependencies. Never include pairing text, customer recordings, video or device addresses in public bug reports.
