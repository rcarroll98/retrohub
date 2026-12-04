namespace RetroHub.Sync;

public static class Ancestry
{
    public static HashSet<string> Ancestors(string id, IReadOnlyDictionary<string, IReadOnlyList<string>> parents)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!set.Add(current)) continue;
            if (!parents.TryGetValue(current, out var list)) continue;
            foreach (var parent in list)
                stack.Push(parent);
        }
        return set;
    }

    public static bool IsStrictAncestor(string ancestor, string node, IReadOnlyDictionary<string, IReadOnlyList<string>> parents) =>
        ancestor != node && Ancestors(node, parents).Contains(ancestor);

    public static string? CommonAncestor(string left, string right, IReadOnlyDictionary<string, IReadOnlyList<string>> parents)
    {
        var shared = Ancestors(left, parents);
        shared.IntersectWith(Ancestors(right, parents));
        if (shared.Count == 0) return null;
        return shared
            .OrderByDescending(id => Ancestors(id, parents).Count)
            .ThenBy(id => id, StringComparer.Ordinal)
            .First();
    }

    public static bool Branched(string left, string right, IReadOnlyDictionary<string, IReadOnlyList<string>> parents)
    {
        if (left == right) return false;
        if (IsStrictAncestor(left, right, parents) || IsStrictAncestor(right, left, parents)) return false;
        return true;
    }
}
