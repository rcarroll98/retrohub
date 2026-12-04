namespace RetroHub.Sync;

public static class Ps2PadMap
{
    // PadDualshock2::Inputs order. All binds are normalized pressures.
    public static float[] Map(in XboxPadSource s, bool panelOwnsPad)
    {
        if (panelOwnsPad) return new float[26];
        static float B(bool value) => value ? 1 : 0;
        static float P(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
        return [B(s.Up), B(s.Right), B(s.Down), B(s.Left), B(s.North), B(s.East), B(s.South), B(s.West),
            B(s.Back), B(s.Start), B(s.LeftShoulder), P(s.LeftTrigger), B(s.RightShoulder), P(s.RightTrigger),
            B(s.LeftStick), B(s.RightStick), 0, 0,
            P(s.LeftY), P(s.LeftX), P(-s.LeftY), P(-s.LeftX),
            P(s.RightY), P(s.RightX), P(-s.RightY), P(-s.RightX)];
    }

    public static void Present(in XboxPadSource source, bool panelOwnsPad)
        => EmuLibrary.PresentPs2Pad(Map(source, panelOwnsPad));
}
