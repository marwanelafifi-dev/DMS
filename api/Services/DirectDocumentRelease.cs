namespace DMS.Api.Services;

internal static class DirectDocumentRelease
{
    internal const string DocumentIdError = "Evidence, Template, and External documents are exempt from DMS Document IDs.";

    internal static bool Applies(string? category, string? origin) =>
        string.Equals(origin, "External", StringComparison.OrdinalIgnoreCase)
        || string.Equals(category?.Trim(), "Evidence", StringComparison.OrdinalIgnoreCase)
        || string.Equals(category?.Trim(), "Template", StringComparison.OrdinalIgnoreCase)
        || string.Equals(category?.Trim(), "Templates", StringComparison.OrdinalIgnoreCase);
}
