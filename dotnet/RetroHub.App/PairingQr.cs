namespace RetroHub.App;

internal static partial class PairingQr
{
    public static async Task<string?> ReadAsync(bool camera)
    {
        FileResult? file;
        if (camera)
        {
            if (!MediaPicker.Default.IsCaptureSupported) throw new IOException("Use Import QR image or paste the pairing link on this device.");
            file = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = "Photograph the RetroHub pairing QR code" });
        }
        else file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a RetroHub pairing QR image", FileTypes = FilePickerFileType.Images });
        if (file is null) return null;
        await using var stream = await file.OpenReadAsync();
        using var bytes = new MemoryStream();
        // Bound the selected image before any native decoding allocation.
        byte[] buffer = new byte[65536]; int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        { if (bytes.Length + read > 24 * 1024 * 1024) throw new IOException("Choose a QR image smaller than 24 MB."); await bytes.WriteAsync(buffer.AsMemory(0, read)); }
        var (pixels, width, height) = await PixelsAsync(bytes.ToArray());
        return await Task.Run(() => Decode(pixels, width, height));
    }

    static async Task<(byte[] Pixels, int Width, int Height)> PixelsAsync(byte[] data)
    {
#if ANDROID
        using var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeByteArray(data, 0, data.Length, bounds);
        int sample = 1;
        while (bounds.OutWidth / sample > 2048 || bounds.OutHeight / sample > 2048) sample *= 2;
        using var options = new Android.Graphics.BitmapFactory.Options { InSampleSize = sample };
        using var bitmap = Android.Graphics.BitmapFactory.DecodeByteArray(data, 0, data.Length, options)
            ?? throw new IOException("Cannot read this QR image.");
        int w = bitmap.Width, h = bitmap.Height; int[] colors = new int[w * h]; bitmap.GetPixels(colors, 0, w, 0, 0, w, h);
        byte[] pixels = new byte[w * h * 4];
        for (int i = 0; i < colors.Length; i++) { pixels[i * 4] = (byte)(colors[i] >> 16); pixels[i * 4 + 1] = (byte)(colors[i] >> 8); pixels[i * 4 + 2] = (byte)colors[i]; pixels[i * 4 + 3] = 255; }
        await Task.CompletedTask; return (pixels, w, h);
#elif WINDOWS
        using var memory = new MemoryStream(data);
        using var input = memory.AsRandomAccessStream();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
        double scale = Math.Min(1, 2048d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        uint w = Math.Max(1, (uint)(decoder.PixelWidth * scale)), h = Math.Max(1, (uint)(decoder.PixelHeight * scale));
        var provider = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Rgba8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = w, ScaledHeight = h },
            Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        return (provider.DetachPixelData(), (int)w, (int)h);
#elif MACCATALYST
        using var ns = Foundation.NSData.FromArray(data);
        using var image = UIKit.UIImage.LoadFromData(ns);
        using var cg = image?.CGImage ?? throw new IOException("Cannot read this QR image.");
        double scale = Math.Min(1, 2048d / Math.Max((double)cg.Width, (double)cg.Height));
        int w = Math.Max(1, (int)(cg.Width * scale)), h = Math.Max(1, (int)(cg.Height * scale));
        byte[] pixels = new byte[w * h * 4];
        using var space = CoreGraphics.CGColorSpace.CreateDeviceRGB();
        using var context = new CoreGraphics.CGBitmapContext(pixels, w, h, 8, w * 4, space, CoreGraphics.CGImageAlphaInfo.PremultipliedLast);
        context.DrawImage(new CoreGraphics.CGRect(0, 0, w, h), cg);
        await Task.CompletedTask; return (pixels, w, h);
#else
        await Task.CompletedTask; throw new PlatformNotSupportedException();
#endif
    }
}
