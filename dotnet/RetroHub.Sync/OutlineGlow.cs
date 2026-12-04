namespace RetroHub.Sync;

// Exact Euclidean distance to the alpha silhouette, not a blur of its bounding
// rectangle. Equal distance from a letter edge always produces equal opacity.
public static class OutlineGlow
{
    public static byte[] Alpha(byte[] mask,int width,int height,double radius,double opacity=.24)
    {
        if(width<=0||height<=0||mask.Length!=width*height||radius<=0)throw new ArgumentException("Invalid glow mask.");
        var vertical=new double[mask.Length];var line=new double[Math.Max(width,height)];var distance=new double[line.Length];
        for(int x=0;x<width;x++)
        {
            for(int y=0;y<height;y++)line[y]=mask[y*width+x]>=128?0:1e12;
            Transform(line,distance,height);
            for(int y=0;y<height;y++)vertical[y*width+x]=distance[y];
        }
        var result=new byte[mask.Length];
        for(int y=0;y<height;y++)
        {
            for(int x=0;x<width;x++)line[x]=vertical[y*width+x];
            Transform(line,distance,width);
            for(int x=0;x<width;x++)
            {
                double t=Math.Clamp(Math.Max(0,Math.Sqrt(distance[x])-.5)/radius,0,1);
                double smooth=t*t*t*(t*(t*6-15)+10);
                result[y*width+x]=(byte)Math.Clamp(Math.Round(255*opacity*(1-smooth)),0,255);
            }
        }
        return result;
    }
    static void Transform(double[] input,double[] output,int length)
    {
        var sites=new int[length];var edges=new double[length+1];int k=0;
        edges[0]=double.NegativeInfinity;edges[1]=double.PositiveInfinity;
        for(int q=1;q<length;q++)
        {
            double Split()=>((input[q]+(double)q*q)-(input[sites[k]]+(double)sites[k]*sites[k]))/(2*(q-sites[k]));
            double s=Split();while(s<=edges[k]){k--;s=Split();}
            sites[++k]=q;edges[k]=s;edges[k+1]=double.PositiveInfinity;
        }
        k=0;
        for(int q=0;q<length;q++){while(edges[k+1]<q)k++;double delta=q-sites[k];output[q]=delta*delta+input[sites[k]];}
    }
}
