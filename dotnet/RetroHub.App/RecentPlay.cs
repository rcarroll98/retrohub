namespace RetroHub.App;

// Games this device has actually opened, newest first.
// The continue card reads Id. The Last played shelf reads Ids.
static class RecentPlay
{
    const string Key = "continueGameId";
    const string OrderKey = "recentPlayIds";
    const char Separator = '\n';

    public static void Remember(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return;
        var order = new List<string> { gameId };
        foreach (var id in ReadOrder())
        {
            if (!string.Equals(id, gameId, StringComparison.Ordinal))
                order.Add(id);
        }
        WriteOrder(order);
        Preferences.Set(Key, gameId);
    }

    public static string? Id
    {
        get
        {
            var value = Preferences.Get(Key, "");
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    public static IReadOnlyList<string> Ids => ReadOrder();

    public static void Clear() => Preferences.Remove(Key);

    public static void Forget(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return;
        var order = new List<string>();
        foreach (var id in ReadStoredOrder())
        {
            if (!string.Equals(id, gameId, StringComparison.Ordinal))
                order.Add(id);
        }
        WriteOrder(order);
        if (string.Equals(Id, gameId, StringComparison.Ordinal))
            Clear();
    }

    static List<string> ReadOrder()
    {
        var order = ReadStoredOrder();
        var current = Id;
        if (current is not null && !order.Exists(id => string.Equals(id, current, StringComparison.Ordinal)))
            order.Insert(0, current);
        return order;
    }

    static List<string> ReadStoredOrder()
    {
        var raw = Preferences.Get(OrderKey, "");
        var order = new List<string>();
        if (string.IsNullOrEmpty(raw))
            return order;
        foreach (var part in raw.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (order.Exists(id => string.Equals(id, part, StringComparison.Ordinal)))
                continue;
            order.Add(part);
        }
        return order;
    }

    static void WriteOrder(List<string> order)
    {
        if (order.Count == 0)
            Preferences.Remove(OrderKey);
        else
            Preferences.Set(OrderKey, string.Join(Separator, order));
    }
}
