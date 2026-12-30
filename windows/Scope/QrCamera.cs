using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using ZXing;

namespace Scope;

internal static class QrCamera
{
    // Only opened by the Scan QR action. Photos stay in memory.
    internal static async Task<string> Scan(PictureBox preview, CancellationToken ct)
    {
        using var camera = new MediaCapture();
        await camera.InitializeAsync(new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Video,
            PhotoCaptureSource = PhotoCaptureSource.VideoPreview
        }).AsTask(ct);
        var reader = new BarcodeReaderGeneric { AutoRotate = true };
        reader.Options.PossibleFormats = [BarcodeFormat.QR_CODE];
        reader.Options.TryHarder = true;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var memory = new InMemoryRandomAccessStream();
            await camera.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), memory).AsTask(ct);
            memory.Seek(0);
            using var stream = memory.AsStreamForRead();
            using var source = new Bitmap(stream);
            using var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (Graphics canvas = Graphics.FromImage(bitmap)) canvas.DrawImageUnscaled(source, 0, 0);
            preview.Image?.Dispose();
            preview.Image = new Bitmap(bitmap);
            var region = new Rectangle(Point.Empty, bitmap.Size);
            var data = bitmap.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new byte[data.Stride * data.Height];
            try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { bitmap.UnlockBits(data); }
            var lum = new RGBLuminanceSource(pixels, source.Width, source.Height,
                RGBLuminanceSource.BitmapFormat.BGRA32);
            var result = await Task.Run(() => reader.Decode(lum), ct);
            if (result?.Text is string pairing) return pairing;
            await Task.Delay(200, ct);
        }
    }
}
