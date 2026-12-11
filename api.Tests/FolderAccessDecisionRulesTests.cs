using DMS.Api.Services;
using Xunit;

namespace DMS.Api.Tests;

public class FolderAccessDecisionRulesTests
{
    [Fact]
    public void Folder_administrator_baseline_is_used_without_overrides()
    {
        Assert.True(FolderAccessDecisionRules.Resolve(true, false, [], []));
        Assert.False(FolderAccessDecisionRules.Resolve(false, false, [], []));
    }

    [Fact]
    public void Explicit_deny_restricts_folder_administrator_baseline()
    {
        Assert.False(FolderAccessDecisionRules.Resolve(true, false, [false], []));
        Assert.False(FolderAccessDecisionRules.Resolve(true, false, [], [true, false]));
    }

    [Fact]
    public void Direct_decision_takes_precedence_over_group_decisions()
    {
        Assert.True(FolderAccessDecisionRules.Resolve(false, false, [true], [false]));
        Assert.False(FolderAccessDecisionRules.Resolve(true, false, [false], [true]));
        Assert.False(FolderAccessDecisionRules.Resolve(true, false, [true, false], []));
    }

    [Fact]
    public void An_independent_global_guarantee_retains_its_existing_behavior()
    {
        Assert.True(FolderAccessDecisionRules.Resolve(true, true, [false], [false]));
    }
}
