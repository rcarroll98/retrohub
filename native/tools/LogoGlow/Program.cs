using RetroHub.Sync;
using SkiaSharp;

const int scale=4,padding=12,height=30;
string source="dotnet/RetroHub.App/obj/Debug/net10.0-android/android-arm64/resizetizer/r/drawable-xxxhdpi";
string target="dotnet/RetroHub.App/Resources/Images";
if(args.FirstOrDefault()=="recent")
{
    using var typeface=SKTypeface.FromFile(args.ElementAtOrDefault(1)??"native/build/boot-render/HelveticaNeue Light.ttf");
    using var font=new SKFont(typeface,200);
    using var paint=new SKPaint {Color=SKColors.White,IsAntialias=true};
    using var text=new SKBitmap(1200,260);
    using(var c=new SKCanvas(text)){c.Clear(SKColors.Transparent);c.DrawText("Recent",24,210,font,paint);}
    var original=text.Pixels;var thin=new SKColor[original.Length];
    int left=text.Width,top=text.Height,right=0,bottom=0;
    for(int y=1;y<text.Height-1;y++)for(int x=1;x<text.Width-1;x++)
    {
        int i=y*text.Width+x;
        byte a=new[]{original[i].Alpha,original[i-1].Alpha,original[i+1].Alpha,original[i-text.Width].Alpha,original[i+text.Width].Alpha}.Min();
        thin[i]=new SKColor(255,255,255,a);
        if(a>8){left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);}
    }
    text.Pixels=thin;
    const int textHeight=20;
    int textWidth=(int)Math.Ceiling((right-left+1d)/(bottom-top+1)*textHeight);
    int logicalWidth=147;
    int w=logicalWidth*scale,h=(height+padding*2)*scale;
    using var mask=new SKBitmap(w,h);
    using(var c=new SKCanvas(mask)){c.Clear(SKColors.Transparent);c.DrawBitmap(text,new SKRect(left,top,right+1,bottom+1),new SKRect(padding*scale,17*scale,(padding+textWidth)*scale,37*scale));}
    var glow=OutlineGlow.Alpha(mask.Pixels.Select(p=>p.Alpha).ToArray(),w,h,padding*scale);
    using var halo=new SKBitmap(w,h,SKColorType.Rgba8888,SKAlphaType.Unpremul);
    halo.Pixels=glow.Select(a=>new SKColor(201,210,226,a)).ToArray();
    using var result=new SKBitmap(w,h);
    using(var c=new SKCanvas(result)){c.Clear(SKColors.Transparent);c.DrawBitmap(halo,0,0);c.DrawBitmap(mask,0,0);}
    using var image=SKImage.FromBitmap(result);using var data=image.Encode(SKEncodedImageFormat.Png,100);
    using var file=File.Create(Path.Combine(target,"console_recent_glow.png"));data.SaveTo(file);
    Console.WriteLine($"Recent heading: {logicalWidth} x {height+padding*2} dp, same font/mask inset as intro, 12dp edge glow.");
    return;
}
string? requested = args.FirstOrDefault();
bool externalWordmark = requested is "xbox360" or "wiiu";
var logos = requested switch
{
    "xbox360" => new[]{("xbox360","xbox360",157)},
    "wiiu" => new[]{("wiiu","wiiu",100)},
    _ => new[]{("gamecube","gamecube",200),("ps2","ps2",180),("psp","psp",210),("xbox","xbox",128),("wii","wii",65),("gba","gba",200)}
};
foreach(var (name,system,width) in logos)
{
    string path = externalWordmark ? args.ElementAtOrDefault(1) ?? throw new ArgumentException($"Pass the {name} wordmark PNG.")
        : Path.Combine(source,"console_"+name+".png");
    using var logo=SKBitmap.Decode(path)??throw new IOException($"Could not read the console wordmark at {path}.");
    if (externalWordmark) logo.Pixels = logo.Pixels.Select(p => new SKColor(255, 255, 255, p.Alpha)).ToArray();
    int w=(width+padding*2)*scale,h=(height+padding*2)*scale;
    using var mask=new SKBitmap(w,h);using(var c=new SKCanvas(mask))
    {
        c.Clear(SKColors.Transparent);float fit=Math.Min((float)width*scale/logo.Width,(float)height*scale/logo.Height);
        float lw=logo.Width*fit,lh=logo.Height*fit;
        c.DrawBitmap(logo,new SKRect((w-lw)/2,(h-lh)/2,(w+lw)/2,(h+lh)/2));
    }
    byte[] alpha=mask.Pixels.Select(p=>p.Alpha).ToArray();var glow=OutlineGlow.Alpha(alpha,w,h,padding*scale);
    var color=SKColor.Parse(ArtworkRecipe.Theme(system).Accent);
    using var halo=new SKBitmap(w,h,SKColorType.Rgba8888,SKAlphaType.Unpremul);
    halo.Pixels=glow.Select(a=>new SKColor(color.Red,color.Green,color.Blue,a)).ToArray();
    using var result=new SKBitmap(w,h);using(var c=new SKCanvas(result)){c.Clear(SKColors.Transparent);c.DrawBitmap(halo,0,0);c.DrawBitmap(mask,0,0);}
    using var image=SKImage.FromBitmap(result);using var data=image.Encode(SKEncodedImageFormat.Png,100);
    using var file=File.Create(Path.Combine(target,"console_"+name+"_glow.png"));data.SaveTo(file);
    Console.WriteLine($"{name}: {w}x{h}, uniform {padding}dp outline fade");
}
