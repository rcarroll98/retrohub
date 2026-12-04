namespace RetroHub.Sync;

public static class CoverFlowRepeat
{
    // Gentle initial browsing, then a continuous ramp to ten games per second.
    public static int IntervalMilliseconds(double heldMilliseconds)
    {
        double t=Math.Clamp((heldMilliseconds-420)/1800,0,1);
        double eased=t*t*(3-2*t);
        return (int)Math.Round(240-140*eased);
    }
}
