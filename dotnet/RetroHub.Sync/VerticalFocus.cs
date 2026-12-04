namespace RetroHub.Sync;

public readonly record struct FocusFrame(int Index,double X,double Y,double Width,double Height)
{
    public double CenterX=>X+Width/2;
    public double CenterY=>Y+Height/2;
}

public static class VerticalFocus
{
    // Pick the adjacent row before considering columns. A wide carousel must
    // not lose to a distant toolbar just because its center is farther sideways.
    public static int Next(FocusFrame origin,IEnumerable<FocusFrame> frames,int direction)
    {
        var candidates=frames.Where(f=>f.Index!=origin.Index&&
            (direction>0?f.CenterY-origin.CenterY>6:origin.CenterY-f.CenterY>6))
            .Select(f=>(Frame:f,Gap:Math.Max(0,direction>0?f.Y-origin.Y-origin.Height:origin.Y-f.Y-f.Height))).ToArray();
        if(candidates.Length==0)return -1;
        double nearest=candidates.Min(c=>c.Gap);
        return candidates.Where(c=>c.Gap<=nearest+28)
            .OrderBy(c=>Math.Abs(c.Frame.CenterX-origin.CenterX)).ThenBy(c=>c.Gap)
            .Select(c=>c.Frame.Index).First();
    }
}
