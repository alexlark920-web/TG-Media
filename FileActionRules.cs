namespace TExplorer;

[Flags]
internal enum DeleteRights
{
    None = 0,
    OnlyForSelf = 1,
    ForEveryone = 2
}

/// <summary>What deleting a group of files will really do, so the question to the user can say it.</summary>
internal sealed class DeletePlan<T>(IReadOnlyList<(T Item, DeleteRights Rights)> items)
{
    public int LockedCount => items.Count(i => i.Rights == DeleteRights.None);
    public int DeletableCount => items.Count - LockedCount;

    /// <summary>In channels and large groups a file can only disappear for everyone.</summary>
    public int AlwaysForEveryoneCount => items.Count(i => i.Rights == DeleteRights.ForEveryone);

    /// <summary>Whether there is a choice between "only for me" and "for everyone".</summary>
    public bool CanChoose => items.Any(i => i.Rights == (DeleteRights.OnlyForSelf | DeleteRights.ForEveryone));

    public IEnumerable<(T Item, bool ForEveryone)> Resolve(bool forEveryone) => items
        .Where(i => i.Rights != DeleteRights.None)
        .Select(i => (i.Item, i.Rights == DeleteRights.ForEveryone || forEveryone && i.Rights.HasFlag(DeleteRights.ForEveryone)));
}

internal static class FileNames
{
    /// <summary>Makes the names of one group different, as Explorer does: "a.jpg", "a (1).jpg".</summary>
    public static IReadOnlyList<string> MakeUnique(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in names)
        {
            var candidate = name;
            for (var i = 1; !used.Add(candidate); i++)
                candidate = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            result.Add(candidate);
        }
        return result;
    }
}
