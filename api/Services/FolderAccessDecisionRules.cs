namespace DMS.Api.Services;

internal static class FolderAccessDecisionRules
{
    internal static bool Resolve(bool roleAllows, bool guaranteedFloor, IReadOnlyCollection<bool> direct, IReadOnlyCollection<bool> group)
    {
        if (guaranteedFloor) return true;
        if (direct.Count > 0) return !direct.Contains(false);
        if (group.Count > 0) return !group.Contains(false);
        return roleAllows;
    }
}
