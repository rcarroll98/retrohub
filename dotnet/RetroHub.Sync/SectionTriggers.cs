namespace RetroHub.Sync;

// Hysteresis avoids multiple tab changes from analog trigger noise. Track while
// disabled too, so a trigger held during gameplay cannot switch the library later.
public sealed class SectionTriggers
{
    bool _left, _right;
    public int Update(float left, float right, bool enabled)
    {
        bool l = Held(left, _left), r = Held(right, _right);
        int direction = l && !_left && !r ? -1 : r && !_right && !l ? 1 : 0;
        _left = l; _right = r;
        return enabled ? direction : 0;
    }
    static bool Held(float value, bool held) => float.IsFinite(value) && value >= (held ? .35f : .65f);
    public void Reset() { _left = false; _right = false; }
    public static int Next(int current, int direction) => (current + Math.Sign(direction) + 4) % 4;
}
