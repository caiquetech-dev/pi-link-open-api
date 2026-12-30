# Android · PI-Link SDK

The SDK is a Kotlin Android library for API 26 or later. The sample uses native Android views. The SDK has no camera dependency. The sample uses ZXing only when you choose **Scan QR**.

## Try it

Install the supplied **PI-Link Scope** APK on an Android test device. It opens in Demo and requires no permissions for synthetic data. Choose **Radar** to select a wire profile and your radar. **Pitches** requires a separate phone running the PI Speed Live companion, which is outside the public beta.

To build from source, open this directory in Android Studio with JDK 17 or 21 and Android SDK 36. From the directory containing `gradlew`, run the following. On Windows use `gradlew.bat`. Keep the adjacent `../fixtures` folder for the tests.

```sh
./gradlew :sdk:testDebugUnitTest :sdk:assembleRelease :sample:assembleRelease
```

The AAR is in `sdk/build/outputs/aar/`. The sample APK in `sample/build/outputs/apk/release/` uses local test signing. To use the supplied AAR in your Kotlin app, copy it into your module's `libs` directory and add `implementation(files("libs/PI-Link.aar"))`. When building in this project, use `implementation(project(":sdk"))` instead.

## Read ADC samples

The [activity](sample/src/main/java/us/pispeedlab/scope/ScopeActivity.kt) demonstrates scan cancellation, explicit selection and permissions. Android 12 or newer requires nearby device scan and connect permissions. Earlier systems require fine location permission for scanning. Ask only when the user starts a scan. Stop the scan before subscribing.

```kotlin
import android.content.Context
import java.io.Closeable
import us.pispeedlab.pilink.*

fun observe(context: Context, selected: Radar, profile: Profile): Closeable =
    readFrames(context, selected.device, profile, onFrame = { frame ->
        val counts = frame.samples
        val bins = spectrum(counts)
        val peak = bins.indices.maxBy { bins[it] }
        val peakHz = frame.sampleRateHz?.let { peak.toDouble() * it / counts.size }
        println("Frame ${frame.sequence}, bin $peak, Hz $peakHz, gap ${frame.discontinuous}")
    }, failed = { message -> println(message) })
```

Keep the returned handle and call `close()` on stop. Callbacks run on the main thread. Offload expensive work. See [Plot.kt](sample/src/main/java/us/pispeedlab/scope/Plot.kt) for the graph axes. Use `FrameDecoder(profile).feed(bytes, elapsedUs)` on an existing decoder instance for ordered fragments when your application already owns the BLE connection.

## Receive confirmed pitches

Run blocking reads on a worker. Keep one client per sharing period. `close()` cancels a pending read. The pairing text is the QR contents obtained directly from PI Speed Live.

```kotlin
fun readNext(client: PitchClient, savedAfter: Int, store: (PitchBatch) -> Unit) {
    val batch = client.readPitches(savedAfter, waitMs = 15000)
    store(batch) // Commit pitches and batch.nextAfter together, keyed by batch.sessionId.
}
```

Use `PitchClient(pairingText)` to open the client. Each `Pitch` includes `pitchNumber`, `speed`, `unit`, `mph`, `confirmedAt` and nullable `estimatedPeakAt`. The [example](sample/src/main/java/us/pispeedlab/scope/ScopeActivity.kt) displays the latest ten readings in memory. A simulator should persist its cursor with the video references. See [session recovery](../README.md#resume-without-losing-a-pitch).

[Android Bluetooth LE](https://developer.android.com/develop/connectivity/bluetooth/ble/transfer-ble-data) · [SDK source](sdk/src/main/java/us/pispeedlab/pilink/) · [Tests](sdk/src/test/java/us/pispeedlab/pilink/SdkTest.kt)
