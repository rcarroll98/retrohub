using System.Buffers.Binary;
using System.IO.Compression;
using System.Globalization;
namespace RetroHub.Sync;

public enum ArtworkFormat { Compact, Cover, Banner }
public static class ArtworkDimensions
{
    public static (int Width,int Height) Size(ArtworkFormat format) => format switch
    { ArtworkFormat.Cover => (512,768), ArtworkFormat.Banner => (1536,512), _ => (512,320) };
}

// Generic polygon rasterizer: the model supplies all subjects and object geometry.
public static class AbstractArtwork
{
    static IReadOnlyList<SilhouetteShape> Layout(SilhouettePlan plan, ArtworkFormat format)
    {
        var points = plan.Shapes.Where(s => !s.Cutout).SelectMany(s => s.Points).ToArray();
        double left=points.Min(p=>p.X), right=points.Max(p=>p.X), top=points.Min(p=>p.Y), bottom=points.Max(p=>p.Y);
        var size=ArtworkDimensions.Size(format);
        double centerX=format==ArtworkFormat.Banner?size.Width*.67:size.Width*.5,centerY=size.Height*.48;
        double maxW=format==ArtworkFormat.Banner?size.Width*.4:format==ArtworkFormat.Cover?size.Width*.68:180;
        double maxH=format==ArtworkFormat.Compact?180:size.Height*.68;
        double scale=Math.Min(maxW/Math.Max(1,right-left),maxH/Math.Max(1,bottom-top));
        return plan.Shapes.Select(s=>new SilhouetteShape(s.Cutout,s.Points.Select(p=>new SilhouettePoint(centerX+(p.X-(left+right)/2)*scale,centerY+(p.Y-(top+bottom)/2)*scale)).ToArray(),s.Smooth)).ToArray();
    }
    static SilhouettePoint Mix(SilhouettePoint a, SilhouettePoint b, double t) => new(a.X+(b.X-a.X)*t,a.Y+(b.Y-a.Y)*t);
    static (SilhouettePoint Entry,SilhouettePoint Control,SilhouettePoint Exit) Corner(IReadOnlyList<SilhouettePoint> points,int i)
    { var p=points[i]; return (Mix(p,points[(i+points.Count-1)%points.Count],.16),p,Mix(p,points[(i+1)%points.Count],.16)); }
    static IReadOnlyList<SilhouettePoint> Outline(SilhouetteShape shape)
    {
        if(!shape.Smooth) return shape.Points;
        var result=new List<SilhouettePoint>();
        for(int i=0;i<shape.Points.Count;i++)
        {
            var c=Corner(shape.Points,i); result.Add(c.Entry);
            for(int step=1;step<=6;step++)
            { double t=step/6d; result.Add(Mix(Mix(c.Entry,c.Control,t),Mix(c.Control,c.Exit,t),t)); }
        }
        return result;
    }
    static string SvgShape(SilhouetteShape shape,string color)
    {
        static string P(SilhouettePoint p)=>p.X.ToString("0.###",CultureInfo.InvariantCulture)+","+p.Y.ToString("0.###",CultureInfo.InvariantCulture);
        if(!shape.Smooth) return "<polygon fill=\""+color+"\" points=\""+string.Join(" ",shape.Points.Select(P))+"\"/>";
        var path=new System.Text.StringBuilder("M"+P(Corner(shape.Points,0).Entry));
        for(int i=0;i<shape.Points.Count;i++) { var c=Corner(shape.Points,i); if(i>0) path.Append(" L"+P(c.Entry)); path.Append(" Q"+P(c.Control)+" "+P(c.Exit)); }
        return "<path fill=\""+color+"\" d=\""+path+" Z\"/>";
    }
    public static string Svg(LibraryEntry game, SilhouettePlan plan, ArtworkFormat format = ArtworkFormat.Compact)
    {
        var theme=ArtworkRecipe.Theme(game.SystemName);
        var size=ArtworkDimensions.Size(format);
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {size.Width} {size.Height}\"><rect width=\"{size.Width}\" height=\"{size.Height}\" fill=\"{theme.Dark}\"/>"
            +string.Join("",Layout(plan,format).Select(s=>SvgShape(s,s.Cutout?theme.Dark:theme.Accent)))+"</svg>";
    }
    public static byte[] Render(LibraryEntry game, SilhouettePlan plan, ArtworkFormat format = ArtworkFormat.Compact)
    {
        var (w,h)=ArtworkDimensions.Size(format);
        var theme=ArtworkRecipe.Theme(game.SystemName);
        byte[] background=Convert.FromHexString(theme.Dark.TrimStart('#')),accent=Convert.FromHexString(theme.Accent.TrimStart('#'));
        byte[] pixels=new byte[w*h*3];
        for(int p=0;p<pixels.Length;p++) pixels[p]=background[p%3];
        foreach(var shape in Layout(plan,format))
        {
            byte[] color=shape.Cutout?background:accent; var points=Outline(shape);
            int x0=Math.Clamp((int)Math.Floor(points.Min(p=>p.X)),0,w-1), x1=Math.Clamp((int)Math.Ceiling(points.Max(p=>p.X)),0,w-1);
            int y0=Math.Clamp((int)Math.Floor(points.Min(p=>p.Y)),0,h-1), y1=Math.Clamp((int)Math.Ceiling(points.Max(p=>p.Y)),0,h-1);
            for(int y=y0;y<=y1;y++) for(int x=x0;x<=x1;x++)
            {
                bool inside=false; double px=x+.5,py=y+.5;
                for(int i=0,j=points.Count-1;i<points.Count;j=i++)
                {
                    var a=points[i]; var b=points[j];
                    if((a.Y>py)!=(b.Y>py)&&px<(b.X-a.X)*(py-a.Y)/(b.Y-a.Y)+a.X) inside=!inside;
                }
                if(inside) for(int c=0;c<3;c++) pixels[(y*w+x)*3+c]=color[c];
            }
        }
        if (!Enumerable.Range(0,w*h).Any(p=>pixels[p*3]==accent[0] && pixels[p*3+1]==accent[1] && pixels[p*3+2]==accent[2]))
            throw new IOException("The AI silhouette is empty after its cutouts. Retry or choose another local model.");
        using var png = new MemoryStream(); png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), w); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), h); header[8] = 8; header[9] = 2;
        Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
            for (int y = 0; y < h; y++) { zlib.WriteByte(0); zlib.Write(pixels, y * w * 3, w * 3); }
        Chunk("IDAT", compressed.ToArray()); Chunk("IEND", []); return png.ToArray();

        void Chunk(string type, byte[] bytes)
        {
            byte[] name = System.Text.Encoding.ASCII.GetBytes(type), size = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length);
            png.Write(size); png.Write(name); png.Write(bytes);
            uint crc = 0xffffffff;
            foreach (byte b in name.Concat(bytes)) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0); }
            BinaryPrimitives.WriteUInt32BigEndian(size, ~crc); png.Write(size);
        }
    }
}
