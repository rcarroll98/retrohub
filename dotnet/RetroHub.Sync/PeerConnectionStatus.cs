namespace RetroHub.Sync;

public static class PeerConnectionStatus
{
    public static string Summary(IReadOnlyList<PeerRecord> peers)
    {
        if (peers.Count == 0) return "No paired devices";
        int connected = peers.Count(p => p.ConnectionState == "reached");
        string paired = peers.Count == 1 ? "1 device paired" : peers.Count + " devices paired";
        if (connected > 0) return paired + " · " + connected + " connected";
        return paired + (peers.Any(p => p.ConnectionState == "paired") ? " · checking connection" : " · offline");
    }
    public static string Detail(PeerRecord peer) => peer.ConnectionState switch
    {
        "reached" => "Paired · connected",
        "unreachable" => "Paired · offline; will retry automatically",
        _ => "Paired · checking connection"
    };
}
