using SkiaSharp;

namespace RetroHub.App;

// WinUI and Chromium composite gradients differently. Both surfaces display
// these same opaque pixels instead of independently approximating the glow.
static class WindowLibraryBackdrop
{
    const int Width=192,Height=128;
    static readonly float[] Alpha=Enumerable.Range(0,Width*Height).Select(i=>
    {
        double x=(i%Width+.5)/Width,y=(i/Width+.5)/Height;
        double distance=Math.Sqrt(Math.Pow((x-.5)/.95,2)+Math.Pow((y-.36)/.95,2));
        return (float)(distance<=.55?.14+(.055-.14)*distance/.55:Math.Max(0,.055*(1-distance)/.45));
    }).ToArray();

    public static (byte[] Png,string DataUri) Render(Color color,double opacity)
    {
        var background=LibraryPresentation.Background;
        var pixels=new SKColor[Width*Height];
        for(int i=0;i<pixels.Length;i++)
        {
            double alpha=Alpha[i]*Math.Clamp(opacity,0,1);
            byte Channel(float from,float to)=>(byte)Math.Clamp(Math.Round((from+(to-from)*alpha)*255),0,255);
            pixels[i]=new SKColor(Channel(background.Red,color.Red),Channel(background.Green,color.Green),Channel(background.Blue,color.Blue));
        }
        using var bitmap=new SKBitmap(Width,Height,SKColorType.Rgba8888,SKAlphaType.Opaque);
        bitmap.Pixels=pixels;
        using var image=SKImage.FromBitmap(bitmap);
        using var encoded=image.Encode(SKEncodedImageFormat.Png,100);
        byte[] png=encoded.ToArray();
        return (png,"data:image/png;base64,"+Convert.ToBase64String(png));
    }
}
