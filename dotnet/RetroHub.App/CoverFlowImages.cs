using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace RetroHub.App;

// The WebView bridge and GPU receive bounded thumbnails rather than full-size
// downloaded covers. Keep the originals for the detail page and device sync.
static class CoverFlowImages
{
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
