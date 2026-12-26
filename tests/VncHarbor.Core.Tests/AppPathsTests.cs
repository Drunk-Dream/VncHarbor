using VncHarbor.Core;
using Xunit;

namespace VncHarbor.Core.Tests;

public sealed class AppPathsTests
{
    [Fact]
    public void OverrideUsesPortableSubdirectoryWithoutCreatingIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "VncHarbor.Tests", Guid.NewGuid().ToString("N"));
        var result = AppPaths.GetDataDirectory(root);

        Assert.Equal(Path.Combine(root, "data"), result);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void OverrideNormalizesPathRelativeToApplication()
    {
        var root = Path.Combine(Path.GetTempPath(), "profile-data");
        var noncanonicalRoot = Path.Combine(root, "a", "..");
        Assert.Equal(Path.Combine(root, "data"), AppPaths.GetDataDirectory(noncanonicalRoot));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData(".")]
    [InlineData("../outside")]
    public void RelativeOverrideIsRejected(string value)
    {
        var error = Assert.Throws<ArgumentException>(() => AppPaths.GetDataDirectory(value));
        Assert.Equal("applicationDirectory", error.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyOverrideDoesNotFallBackToWorkingDirectory(string value)
    {
        Assert.Throws<InvalidOperationException>(() => AppPaths.GetDataDirectory(value));
    }

    [Fact]
    public void DefaultPathUsesApplicationBaseNotWorkingDirectory()
    {
        Assert.Equal(Path.Combine(Path.GetFullPath(AppContext.BaseDirectory), "data"), AppPaths.DataDirectory);
    }

    [Fact]
    public void EnsureWritableCreatesDataAndLeavesExistingFilesUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "VncHarbor.Tests", Guid.NewGuid().ToString("N"));
        var data = AppPaths.GetDataDirectory(root);
        try
        {
            AppPaths.EnsureWritable(data);
            Assert.Empty(Directory.EnumerateFileSystemEntries(data));
            var settings = Path.Combine(data, "application.json");
            File.WriteAllText(settings, "existing");
            AppPaths.EnsureWritable(data);
            Assert.Equal("existing", File.ReadAllText(settings));
            Assert.Equal(new[] { settings }, Directory.GetFileSystemEntries(data));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void EnsureWritableDoesNotOverwriteAnExistingDataFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "VncHarbor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var data = AppPaths.GetDataDirectory(root);
        try
        {
            File.WriteAllText(data, "existing");
            Assert.ThrowsAny<IOException>(() => AppPaths.EnsureWritable(data));
            Assert.Equal("existing", File.ReadAllText(data));
        }
        finally { Directory.Delete(root, true); }
    }
}

