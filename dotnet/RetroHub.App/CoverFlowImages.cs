using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace RetroHub.App;

// The WebView bridge and GPU receive bounded thumbnails rather than full-size
// downloaded covers. Keep the originals for the detail page and device sync.
static class CoverFlowImages
{
    internal readonly record struct CaseTextures(string Image, string? Reflection = null, bool Wrapped = false);

    internal static CaseTextures ReadCase(string path, bool recent, bool shrinkWrap)
    {
        string cache = FileSystem.CacheDirectory;
        if (recent)
        {
            string directory = Path.Combine(FileSystem.Current.AppDataDirectory, "coverflow-reflections", "v1");
            if (Directory.Exists(directory))
            {
                using var cover = File.OpenRead(path);
                string hash = Convert.ToHexStringLower(SHA256.HashData(cover));
                string stem = Path.Combine(directory, hash);
                if (shrinkWrap && ReadReflection(stem + "-wrapped.png") is { } wrapped &&
                    File.Exists(stem + "-wrapped-face.jpg"))
                {
                    try { return new(Read(stem + "-wrapped-face.jpg", cache), wrapped, Wrapped: true); }
                    catch (IOException) { /* Use the bare cover if the wrap texture is unreadable. */ }
                }
                return new(Read(path, cache), ReadReflection(stem + ".png"));
            }
        }
        return new(Read(path, cache));
    }

    private static string? ReadReflection(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 256 * 1024 }) return null;
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.Info.Width > 256 || codec.Info.Height > 384) return null;
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null) return null;
            using var image = SKImage.FromBitmap(bitmap);
            using var compressed = image.Encode(SKEncodedImageFormat.Webp, 75);
            return compressed is null ? null : "data:image/webp;base64," + Convert.ToBase64String(compressed.ToArray());
        }
        catch (IOException) { return null; }
    }

    public static string Read(string path,string cacheDirectory)
    {
        var file=new FileInfo(path);
        string identity=$"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|384-v1";
        string folder=Path.Combine(cacheDirectory,"coverflow");
        string cached=Path.Combine(folder,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))+".jpg");
        if(!File.Exists(cached))
        {
            using var stream=File.OpenRead(path);
            using var codec=SKCodec.Create(stream)??throw new IOException("Cover format cannot be decoded.");
            double scale=Math.Min(1,Math.Min(384d/codec.Info.Width,576d/codec.Info.Height));
            var dimensions=codec.GetScaledDimensions((float)scale);
            using var decoded=SKBitmap.Decode(codec,new SKImageInfo(dimensions.Width,dimensions.Height))
                ??throw new IOException("Cover image cannot be decoded.");
            using var thumb=new SKBitmap(Math.Max(1,(int)(codec.Info.Width*scale)),Math.Max(1,(int)(codec.Info.Height*scale)));
            using(var canvas=new SKCanvas(thumb))
            {
                canvas.Clear(SKColors.Black);
                canvas.DrawBitmap(decoded,new SKRect(0,0,thumb.Width,thumb.Height));
            }
            using var image=SKImage.FromBitmap(thumb);
            using var jpeg=image.Encode(SKEncodedImageFormat.Jpeg,80);
            Directory.CreateDirectory(folder);
            // Multiple rows can reference the same game while rebuilding.
            string temporary=cached+"."+Guid.NewGuid().ToString("N");
            try{using(var output=File.Create(temporary))jpeg.SaveTo(output);File.Move(temporary,cached,true);}
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        return "data:image/jpeg;base64,"+Convert.ToBase64String(File.ReadAllBytes(cached));
    }
}
