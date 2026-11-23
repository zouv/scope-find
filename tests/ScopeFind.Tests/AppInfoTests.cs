using ScopeFind.Core;
using Xunit;

namespace ScopeFind.Tests;

public class AppInfoTests
{
    [Fact]
    public void NameIsStable()
    {
        Assert.Equal("ScopeFind", AppInfo.Name);
    }

    [Fact]
    public void VersionIsSemver()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", AppInfo.Version);
    }
}
