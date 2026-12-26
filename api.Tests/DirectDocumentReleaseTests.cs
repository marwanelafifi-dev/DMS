using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class DirectDocumentReleaseTests
{
    [Theory]
    [InlineData("Evidence", "Internal", true)]
    [InlineData(" template ", "Internal", true)]
    [InlineData("Templates", "Internal", true)]
    [InlineData("Certificate", "External", true)]
    [InlineData("Process", "Internal", false)]
    [InlineData("Evidence Plan", "Internal", false)]
    [InlineData(null, null, false)]
    public void DeterminesTheReleaseAndDocumentIdRule(string? category, string? origin, bool exempt)
    {
        Assert.Equal(exempt, DirectDocumentRelease.Applies(category, origin));
    }
}
