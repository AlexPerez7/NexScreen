using NexScreen.Core.Display;

namespace NexScreen.Core.Tests;

public class VirtualDisplayDriverTests
{
    [Theory]
    [InlineData(true, true, "Working")]
    [InlineData(false, true, "Working")]
    [InlineData(true, false, "Broken")]
    [InlineData(false, false, "NotInstalled")]
    public void EvaluatesDriverState(bool deviceInstalled, bool adapterPresent, string expected)
    {
        Assert.Equal(Enum.Parse<DriverState>(expected), VirtualDisplayDriver.Evaluate(deviceInstalled, adapterPresent));
    }

    [Fact]
    public void RecognizesTheDriverByHardwareId()
    {
        Assert.True(VirtualDisplayDriver.IsDriverDevice(["Root\\MttVDD"]));
        Assert.True(VirtualDisplayDriver.IsDriverDevice(["ROOT\\OTRO", "root\\mttvdd"]));
        Assert.False(VirtualDisplayDriver.IsDriverDevice(["ROOT\\OTRO"]));
        Assert.False(VirtualDisplayDriver.IsDriverDevice([]));
    }

    [Fact]
    public void InstallArgumentsQuoteEveryPathSoSpacesAreSafe()
    {
        var args = VirtualDisplayDriver.BuildInstallArguments(
            @"C:\Program Files\NexScreen\driver\install-virtual-display.ps1",
            @"C:\Program Files\NexScreen\driver\VirtualDisplayDriver.zip",
            @"C:\Program Files\NexScreen\driver\nefcon.zip",
            @"C:\ProgramData\NexScreen\install-virtual-display.log");

        Assert.Contains("-File \"C:\\Program Files\\NexScreen\\driver\\install-virtual-display.ps1\"", args);
        Assert.Contains("-DriverZip \"C:\\Program Files\\NexScreen\\driver\\VirtualDisplayDriver.zip\"", args);
        Assert.Contains("-NefconZip \"C:\\Program Files\\NexScreen\\driver\\nefcon.zip\"", args);
        Assert.Contains("-LogPath \"C:\\ProgramData\\NexScreen\\install-virtual-display.log\"", args);
        Assert.Contains("-ExecutionPolicy Bypass", args);
    }
}
