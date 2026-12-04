using RetroHub.Sync;

namespace RetroHub.App;

static class ArtworkPalette
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<string>> Cache = new();
    public static Task<string> ForGameAsync(LibraryEntry game)
    {
        string fallback = ArtworkRecipe.Theme(game.SystemName).Accent;
        string? path = LibraryText.CoverPath(game.Id); if (path is null) return Task.FromResult(fallback);
        var info = new FileInfo(path); string key = path + ":" + info.LastWriteTimeUtc.Ticks + ":" + info.Length;
        if (Cache.Count > 256) Cache.Clear();
        return Cache.GetOrAdd(key, _ => Task.Run(async () =>
        {
            try { return await ReadAsync(path, fallback); }
            catch (Exception) { return fallback; }
        }));
    }
    static async Task<string> ReadAsync(string path, string fallback)
    {
        var samples = new List<uint>();
#if WINDOWS
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.Read);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var transform = new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = 24, ScaledHeight = 24 };
        var data = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Rgba8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
            transform, Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        byte[] bytes = data.DetachPixelData();
        for (int i = 0; i + 3 < bytes.Length; i += 4) if (bytes[i + 3] > 160) samples.Add((uint)(bytes[i] << 16 | bytes[i + 1] << 8 | bytes[i + 2]));
#elif ANDROID
        using var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeFile(path, bounds)?.Dispose();
        int scale = 1; while (Math.Max(bounds.OutWidth, bounds.OutHeight) / scale > 48) scale *= 2;
        using var options = new Android.Graphics.BitmapFactory.Options { InSampleSize = scale };
        using var bitmap = Android.Graphics.BitmapFactory.DecodeFile(path, options);
        if (bitmap is not null)
            for (int y = 0; y < bitmap.Height; y += Math.Max(1, bitmap.Height / 24))
                for (int x = 0; x < bitmap.Width; x += Math.Max(1, bitmap.Width / 24))
                { uint c = (uint)bitmap.GetPixel(x, y); if (c >> 24 > 160) samples.Add(c & 0xFFFFFF); }
#elif MACCATALYST
        using var image = UIKit.UIImage.FromFile(path);
        if (image?.CGImage is { } cg)
        {
            byte[] bytes = new byte[24 * 24 * 4];
            using var space = CoreGraphics.CGColorSpace.CreateDeviceRGB();
            using var context = new CoreGraphics.CGBitmapContext(bytes, 24, 24, 8, 24 * 4, space, CoreGraphics.CGBitmapFlags.PremultipliedLast);
            context.DrawImage(new CoreGraphics.CGRect(0, 0, 24, 24), cg);
            for (int i = 0; i + 3 < bytes.Length; i += 4) if (bytes[i + 3] > 160) samples.Add((uint)(bytes[i] << 16 | bytes[i + 1] << 8 | bytes[i + 2]));
        }
#endif
        await Task.CompletedTask;
        return ArtworkColors.Dominant(samples, fallback);
    }
}
