namespace RetroHub.Sync;

public static class ArtworkColors
{
    public static string Dominant(IEnumerable<uint> samples, string fallback)
    {
        var buckets = new Dictionary<int, (double Weight, double R, double G, double B)>();
        foreach (uint color in samples)
        {
            int r = (int)(color >> 16) & 255, g = (int)(color >> 8) & 255, b = (int)color & 255;
            double maximum = Math.Max(r, Math.Max(g, b)), minimum = Math.Min(r, Math.Min(g, b));
            if (maximum < 35 || maximum - minimum < 22) continue;
            double weight = (maximum - minimum) / 255 + .1;
            int key = (r >> 5) << 6 | (g >> 5) << 3 | b >> 5;
            var old = buckets.GetValueOrDefault(key);
            buckets[key] = (old.Weight + weight, old.R + r * weight, old.G + g * weight, old.B + b * weight);
        }
        if (buckets.Count == 0) return fallback;
        var best = buckets.Values.MaxBy(v => v.Weight);
        return $"#{(int)Math.Round(best.R / best.Weight):X2}{(int)Math.Round(best.G / best.Weight):X2}{(int)Math.Round(best.B / best.Weight):X2}";
    }
}
