#if WINDOWS
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace PiLink;

public record Radar(ulong Address, string Name, short Rssi)
{
    public override string ToString() => $"{Name}    {Address:X12}    {Rssi} dBm";
}

public static class RadarBluetooth
{
    static readonly Guid ServiceId = new("0783b03e-8535-b5a0-7140-a304d2495cb7");
    static readonly Guid DataId = new("0783b03e-8535-b5a0-7140-a304d2495cb8");

    public static async IAsyncEnumerable<Radar> ScanRadars(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var queue = Channel.CreateBounded<Radar>(32);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        void Found(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            var ad = args.Advertisement;
            string name = ad.LocalName;
            if (ad.ServiceUuids.Contains(ServiceId) || name.Contains("CELLAB", StringComparison.OrdinalIgnoreCase))
                queue.Writer.TryWrite(new(args.BluetoothAddress, name.Length == 0 ? "Radar" : name,
                    args.RawSignalStrengthInDBm));
        }
        void Stopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            queue.Writer.TryComplete(args.Error == BluetoothError.Success
                ? null : new IOException($"Bluetooth scan stopped ({args.Error})."));
        }
        watcher.Received += Found;
        watcher.Stopped += Stopped;
        try
        {
            watcher.Start();
            await foreach (var item in queue.Reader.ReadAllAsync(cancellationToken)) yield return item;
        }
        finally
        {
            watcher.Received -= Found;
            watcher.Stopped -= Stopped;
            watcher.Stop();
        }
    }

    public static async IAsyncEnumerable<Frame> ReadFrames(Radar radar, Profile profile,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(radar.Address)
            .AsTask(cancellationToken) ?? throw new IOException("Radar unavailable. Check Bluetooth access.");
        var services = await device.GetGattServicesForUuidAsync(ServiceId, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken);
        if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            throw new IOException($"No radar service ({services.Status}).");
        using var service = services.Services[0];
        foreach (var extra in services.Services.Skip(1)) extra.Dispose();
        var result = await service.GetCharacteristicsForUuidAsync(DataId, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken);
        var data = result.Characteristics.FirstOrDefault(c =>
            c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify));
        if (result.Status != GattCommunicationStatus.Success || data is null)
            throw new IOException("The selected radar does not support notifications.");

        var decoder = new FrameDecoder(profile);
        var clock = Stopwatch.StartNew();
        var frames = Channel.CreateBounded<Frame>(32);
        void Receive(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            lock (decoder)
            {
                using var reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] bytes = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(bytes);
                foreach (var f in decoder.Feed(bytes, clock.Elapsed.Ticks / 10))
                    if (!frames.Writer.TryWrite(f))
                        frames.Writer.TryComplete(new IOException("Frame consumer fell behind. Reconnect."));
            }
        }
        void Changed(BluetoothLEDevice sender, object _)
        {
            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                frames.Writer.TryComplete(new IOException("Radar disconnected."));
        }
        data.ValueChanged += Receive;
        device.ConnectionStatusChanged += Changed;
        try
        {
            var status = await data.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(cancellationToken);
            if (status != GattCommunicationStatus.Success)
                throw new IOException($"Cannot enable notifications ({status}).");
            while (true)
            {
                var frame = await frames.Reader.ReadAsync(cancellationToken).AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                yield return frame;
            }
        }
        finally
        {
            data.ValueChanged -= Receive;
            device.ConnectionStatusChanged -= Changed;
            frames.Writer.TryComplete();
            try
            {
                await data.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None)
                    .AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception) when (device.ConnectionStatus == BluetoothConnectionStatus.Disconnected ||
                cancellationToken.IsCancellationRequested) { }
        }
    }
}
#endif
