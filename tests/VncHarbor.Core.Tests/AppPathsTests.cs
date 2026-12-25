using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class AppPathsTests
{
    [Fact]
    public void OverrideUsesProductSubdirectoryWithoutCreatingIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "VncHarbor.Tests", Guid.NewGuid().ToString("N"));
        var result = AppPaths.GetDataDirectory(root);

        Assert.Equal(Path.Combine(root, "VncHarbor"), result);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void OverrideNormalizesPathWithoutLeavingApplicationData()
    {
        var root = Path.Combine(Path.GetTempPath(), "profile-data");
        var noncanonicalRoot = Path.Combine(root, "a", "..");
        Assert.Equal(Path.Combine(root, "VncHarbor"), AppPaths.GetDataDirectory(noncanonicalRoot));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData(".")]
    [InlineData("../outside")]
    public void RelativeOverrideIsRejected(string value)
    {
        var error = Assert.Throws<ArgumentException>(() => AppPaths.GetDataDirectory(value));
        Assert.Equal("localApplicationData", error.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyOverrideDoesNotFallBackToWorkingDirectory(string value)
    {
        Assert.Throws<InvalidOperationException>(() => AppPaths.GetDataDirectory(value));
    }

    [Fact]
    public void WindowsDefaultUsesCurrentUsersLocalApplicationData()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.True(Path.IsPathFullyQualified(localAppData));
        Assert.Equal(Path.Combine(Path.GetFullPath(localAppData), "VncHarbor"), AppPaths.DataDirectory);
    }
}
