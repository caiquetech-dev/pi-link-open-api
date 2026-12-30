# Windows · PI-Link SDK

Run **PI-Link Scope** on an x64 Windows 10 build 19041 or newer, or Windows 11. The tester EXE includes its .NET runtime. No developer tools are needed to run it. The app starts on a synthetic signal with two FFT peaks.

- **Scan radars** lists nearby compatible advertisements. Choose your radar and its firmware profile, then **Connect radar**. A Bluetooth LE adapter is required. Close other radar apps first.
- **Scan QR** and **Read pitches** require separate access to PI Speed Live. The phone companion is outside the public beta. The sample reads the QR with the PC camera and keeps images in memory. You can also paste the pairing text. Keep the phone in the foreground.
- **Save pitch CSV** exports received rows. The sample keeps them in memory until the next successful pitch pairing or exit. Use the phone CSV for reconciliation if sharing stopped early.

## Build the source

Use the .NET 10 SDK. From the Windows project directory inside the source tree, run the commands below. The checks read the shared fixtures and also run on macOS or Linux. The UI and native Bluetooth transport require Windows.

```powershell
dotnet run --project Checks -c Release
dotnet run --project Scope -c Release
dotnet pack PiLink -c Release
dotnet publish Scope -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Use a local NuGet source containing the supplied package. In your .NET app targeting `net10.0-windows10.0.19041.0`, run `dotnet add package PiLink --version 1.0.0-beta.1 --source <local-folder>`. A project reference to `PiLink/PiLink.csproj` works in the source tree. The portable `net10.0` target includes decoding, FFT and the pitch client. The Windows target adds BLE.

## Read frames

```csharp
using PiLink;

static async Task PlotRadar(Radar chosen, Profile profile, CancellationToken ct)
{
    await foreach (var frame in RadarBluetooth.ReadFrames(chosen, profile, ct))
    {
        var bins = Spectrum.Compute(frame.Samples);
        var peak = Array.IndexOf(bins, bins.Max());
        double? hz = (double)peak * frame.SampleRateHz / frame.Samples.Length;
        Console.WriteLine($"Frame {frame.Sequence}   bin {peak}   Hz {hz}   gap {frame.Discontinuous}");
    }
}
```

Populate a picker with `RadarBluetooth.ScanRadars(ct)` and cancel the scan before connecting. Make the first connection from the UI thread. Choose `Profile.V3Unknown` if the sample rate is unknown. Cancel or break enumeration to release GATT. A slow reader that fills the frame queue must reconnect. If you own the transport, pass ordered fragments to one `FrameDecoder.Feed(bytes, elapsedUs)` per connection.

## Receive confirmed pitches

```csharp
static async Task Receive(string pairingText, int after, Action<PitchBatch> store, CancellationToken ct)
{
    using var client = new PitchClient(pairingText);
    while (!ct.IsCancellationRequested)
    {
        var batch = await client.ReadPitches(after, waitMs: 15000, cancellationToken: ct);
        store(batch); // Atomically store pitches and NextAfter for this SessionId.
        after = batch.NextAfter;
        if (batch.State == "full") return;
    }
}
```

Start at zero or the saved cursor for `client.SessionId`. Match cameras by session and pitch number. Each pitch has `Speed` in km/h, `Mph` for display, `ConfirmedAt` in UTC and optional `EstimatedPeakAt`. Retry temporary transport failures from the last stored cursor. Stop on certificate errors or an invalid token.

The repository contains the sample in `windows/Scope`, SDK in `windows/PiLink` and checks in `windows/Checks`. The [Windows GATT guide](https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/gatt-client) describes the native client APIs.
