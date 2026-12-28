using OpenVerse.Common;

namespace OpenVerse.Tests;

public class LayoutTests
{
    [Fact]
    public void TheDataFolderCanBeMoved() =>
        Assert.Equal(Environment.GetEnvironmentVariable("OPENVERSE_DATA"), Layout.Data);

    [Fact]
    public void ACheckoutRunsOnWhatTheBuildPutNextToIt()
    {
        Assert.Equal(Path.Combine(Layout.Program, "data"), Layout.CardMasterDir);
        Assert.Equal(Layout.Program, Layout.Engine);
    }
}
