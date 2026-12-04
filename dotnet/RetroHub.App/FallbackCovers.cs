using RetroHub.Sync;
using SkiaSharp;

namespace RetroHub.App;

// A deterministic, locally rendered image. Real artwork always takes precedence.
static class FallbackCovers
{
    public static string? PathFor(LibraryEntry game,Catalog? catalog)
    {
        try
        {
            var spec=catalog?.FallbackCover(game)??FallbackCoverSpec.Create(game.Title,game.SystemName,"");
            string root=Path.Combine(FileSystem.CacheDirectory,"genre-covers"),path=Path.Combine(root,spec.Key+".png");
            if(File.Exists(path))return path;
            Directory.CreateDirectory(root);
            using var bitmap=new SKBitmap(512,768,SKColorType.Rgba8888,SKAlphaType.Premul);
            using var canvas=new SKCanvas(bitmap);canvas.Clear(SKColor.Parse(spec.Dark));
            using var face=SKTypeface.FromFamilyName("sans-serif",SKFontStyle.Bold);
            using var font=new SKFont(face,34);using var text=new SKPaint { IsAntialias=true,Color=SKColor.Parse("#F3F5FA") };
            DrawTitle(canvas,font,text,spec.Title);
            canvas.Save();canvas.Translate(128,276);canvas.Scale(2.56f);
            using(var icon=new SKPaint { IsAntialias=true,Color=SKColor.Parse(spec.Accent),Style=SKPaintStyle.Stroke,StrokeWidth=4.5f,StrokeCap=SKStrokeCap.Round,StrokeJoin=SKStrokeJoin.Round })DrawSymbol(canvas,icon,spec.Symbol);
            canvas.Restore();
            if(spec.Genre.Length>0)
            {
                using var genreFont=new SKFont(face,26);text.Color=SKColor.Parse(spec.Accent);
                canvas.DrawText(spec.Genre,(512-genreFont.MeasureText(spec.Genre))/2,687,genreFont,text);
            }
            using var image=SKImage.FromBitmap(bitmap);using var png=image.Encode(SKEncodedImageFormat.Png,100);
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try { using(var output=File.Create(temporary))png.SaveTo(output);File.Move(temporary,path,true); }
            finally {if(File.Exists(temporary))File.Delete(temporary);}
            return path;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DllNotFoundException or TypeInitializationException){return null;}
    }
    static void DrawTitle(SKCanvas c,SKFont font,SKPaint paint,string title)
    {
        const float width=428;var lines=new List<string>();string line="";
        foreach(string word in title.Split(' ',StringSplitOptions.RemoveEmptyEntries))
        {
            string next=line.Length==0?word:line+" "+word;
            if(line.Length>0&&font.MeasureText(next)>width){lines.Add(line);line=word;}else line=next;
        }
        if(line.Length>0)lines.Add(line);
        for(int i=0;i<Math.Min(4,lines.Count);i++)
        {
            string value=lines[i];bool truncated=i==3&&lines.Count>4;
            while(value.Length>0&&font.MeasureText(value+(truncated?"…":""))>width){value=value[..^1];truncated=true;}
            if(truncated)value+="…";
            c.DrawText(value,(512-font.MeasureText(value))/2,70+i*44,font,paint);
        }
    }
    static void DrawSymbol(SKCanvas c,SKPaint p,string symbol)
    {
        void Line(params float[] xy){using var path=new SKPath();path.MoveTo(xy[0],xy[1]);for(int i=2;i<xy.Length;i+=2)path.LineTo(xy[i],xy[i+1]);c.DrawPath(path,p);}
        void Fill(params float[] xy){var old=p.Style;p.Style=SKPaintStyle.Fill;using var path=new SKPath();path.MoveTo(xy[0],xy[1]);for(int i=2;i<xy.Length;i+=2)path.LineTo(xy[i],xy[i+1]);path.Close();c.DrawPath(path,p);p.Style=old;}
        switch(symbol)
        {
            case "wheel":
                c.DrawCircle(50,50,34,p);c.DrawCircle(50,50,8,p);Line(17,45,42,48);Line(83,45,58,48);Line(50,58,50,83);break;
            case "fist":
                using(var fist=new SKPath())
                {
                    fist.MoveTo(31,75);fist.LineTo(21,57);fist.CubicTo(15,44,20,38,28,42);fist.LineTo(33,47);fist.LineTo(33,29);
                    fist.CubicTo(33,19,44,19,44,29);fist.LineTo(44,24);fist.CubicTo(44,14,55,14,55,24);
                    fist.LineTo(55,27);fist.CubicTo(55,17,66,17,66,27);fist.LineTo(66,33);fist.CubicTo(66,24,77,25,77,34);
                    fist.LineTo(77,56);fist.CubicTo(77,69,66,73,64,83);fist.LineTo(34,83);fist.Close();c.DrawPath(fist,p);
                    Line(44,30,44,43);Line(55,28,55,43);Line(66,34,66,45);Line(32,48,44,61,39,69);
                }break;
            case "jump":
                c.DrawCircle(54,21,7,p);Line(49,33,43,51,59,63,72,49);Line(43,51,33,72,19,72);Line(48,36,66,29,72,16);Line(48,36,33,42,24,34);Line(9,85,36,85);Line(72,73,93,73);break;
            case "target":
                c.DrawCircle(50,50,25,p);c.DrawCircle(50,50,5,p);Line(50,9,50,32);Line(50,68,50,91);Line(9,50,32,50);Line(68,50,91,50);break;
            case "puzzle":
                Line(17,18,44,18,44,28);c.DrawCircle(50,31,8,p);Line(58,28,58,18,83,18,83,45,72,45);c.DrawCircle(69,52,8,p);Line(72,60,83,60,83,83,57,83,57,73);c.DrawCircle(50,70,8,p);Line(42,73,42,83,17,83,17,57,28,57);c.DrawCircle(31,50,8,p);Line(28,42,17,42,17,18);break;
            case "pawn":
                c.DrawCircle(50,23,12,p);Line(40,39,60,39);Line(44,40,39,63,29,76,71,76,61,63,56,40);Line(26,85,74,85);break;
            case "ball":
                c.DrawCircle(50,50,34,p);Line(23,29,78,73);Line(20,73,79,27);using(var curve=new SKPath()){curve.MoveTo(50,16);curve.CubicTo(23,36,23,65,50,84);c.DrawPath(curve,p);curve.Reset();curve.MoveTo(50,16);curve.CubicTo(77,36,77,65,50,84);c.DrawPath(curve,p);}break;
            case "sword":Fill(50,10,61,25,55,60,69,66,65,74,54,70,54,88,46,88,46,70,35,74,31,66,45,60,39,25);break;
            case "compass":
                c.DrawCircle(50,50,35,p);Fill(65,27,56,57,35,73,44,43);break;
            case "bolt":Fill(58,9,25,55,46,55,39,91,76,43,54,43);break;
            case "sliders":
                Line(25,15,25,85);Line(50,15,50,85);Line(75,15,75,85);c.DrawCircle(25,35,7,p);c.DrawCircle(50,65,7,p);c.DrawCircle(75,42,7,p);break;
            default:
                c.DrawRoundRect(new SKRect(14,30,86,73),14,14,p);Line(27,51,43,51);Line(35,43,35,59);c.DrawCircle(66,46,3,p);c.DrawCircle(74,55,3,p);break;
        }
    }
}
