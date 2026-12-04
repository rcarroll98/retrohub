namespace RetroHub.Sync;

public sealed record BindChoice(IPAddress Address, bool UsedTailscale, string Note);

public static class BindAddress
{
    public static bool IsTailscale(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    public static IReadOnlyList<IPAddress> LocalUnicast()
    {
        var list = new List<IPAddress>();
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    list.Add(unicast.Address);
            }
        }
        return list;
    }

    public static BindChoice Choose(IEnumerable<IPAddress> addresses)
    {
        var list = addresses
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Distinct()
            .ToList();
        var tailscale = list.FirstOrDefault(IsTailscale);
        if (tailscale is not null)
            return new BindChoice(tailscale, true, "tailscale");
        var other = list.FirstOrDefault(address => !IPAddress.IsLoopback(address));
        if (other is not null)
            return new BindChoice(other, false, "fallback");
        return new BindChoice(IPAddress.Loopback, false, "loopback");
    }
}
