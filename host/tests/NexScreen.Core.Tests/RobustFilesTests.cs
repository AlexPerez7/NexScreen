using NexScreen.Core;
using NexScreen.Core.Display;
using NexScreen.Core.Security;
using Xunit;

namespace NexScreen.Core.Tests;

public class RobustFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"nexscreen_test_{Guid.NewGuid():N}");

    public RobustFilesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void SafeWriteReplacesTheFileAndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "a.json");
        SafeFile.WriteAllText(path, "uno");
        SafeFile.WriteAllText(path, "dos");

        Assert.Equal("dos", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void QuarantineMovesTheFileAside()
    {
        var path = Path.Combine(_dir, "a.json");
        File.WriteAllText(path, "{roto");

        var bad = SafeFile.Quarantine(path);

        Assert.Equal(path + ".bad", bad);
        Assert.False(File.Exists(path));
        Assert.Equal("{roto", File.ReadAllText(bad!));
    }

    [Fact]
    public void CorruptPairedDevicesAreKeptAsBadAndNotOverwritten()
    {
        var path = Path.Combine(_dir, "paired.json");
        File.WriteAllText(path, "[{\"name\": \"Tab\", \"fing");

        var devices = new PairedDevices(path);
        Assert.Empty(devices.All);
        devices.Add("Nueva", "AA");

        Assert.Equal("[{\"name\": \"Tab\", \"fing", File.ReadAllText(path + ".bad"));
        Assert.True(new PairedDevices(path).Contains("AA"));
    }

    [Fact]
    public void MissingVddSettingsAreRecreatedWithTheResolution()
    {
        var path = Path.Combine(_dir, "vdd_settings.xml");

        Assert.True(VddSettings.EnsureResolution(2304, 1440, 90, path));

        var first = System.Xml.Linq.XDocument.Load(path).Descendants("refresh_rate").First();
        Assert.Equal(90, (int)first);
    }

    [Fact]
    public void CorruptVddSettingsAreRecreatedAndTheOldOneKept()
    {
        var path = Path.Combine(_dir, "vdd_settings.xml");
        File.WriteAllText(path, "<vdd_settings><resolutions>");

        Assert.True(VddSettings.EnsureResolution(1920, 1080, 120, path));

        Assert.Equal("<vdd_settings><resolutions>", File.ReadAllText(path + ".bad"));
        Assert.Contains(System.Xml.Linq.XDocument.Load(path).Descendants("refresh_rate"), r => (int)r == 120);
    }

    [Fact]
    public void VddSettingsWithoutResolutionsAreRecreated()
    {
        var path = Path.Combine(_dir, "vdd_settings.xml");
        File.WriteAllText(path, "<vdd_settings><monitors><count>1</count></monitors></vdd_settings>");

        Assert.True(VddSettings.EnsureResolution(1920, 1080, 75, path));
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void UnwritableVddSettingsReportThePermissionProblem()
    {
        var path = Path.Combine(_dir, "vdd_settings.xml");
        File.WriteAllText(path, "<vdd_settings><resolutions/></vdd_settings>");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => VddSettings.EnsureResolution(2304, 1440, 90, path));
            Assert.Contains("Sin permiso de escritura", ex.Message);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}

public class VirtualDisplayWatchdogTests
{
    [Theory]
    [InlineData("--watchdog", "1234", true, 1234)]
    [InlineData("--watchdog", "abc", false, 0)]
    [InlineData("--watchdog", "0", false, 0)]
    [InlineData("--mode", "mirror", false, 0)]
    public void ParsesTheWatchdogArguments(string first, string second, bool expected, int pid)
    {
        Assert.Equal(expected, VirtualDisplayWatchdog.TryParseArguments([first, second], out var parsed));
        Assert.Equal(pid, parsed);
    }

    [Fact]
    public void NoArgumentsIsNotWatchdogMode()
    {
        Assert.False(VirtualDisplayWatchdog.TryParseArguments([], out _));
        Assert.False(VirtualDisplayWatchdog.TryParseArguments(["--watchdog"], out _));
    }

    [Fact]
    public void CleansUpAfterTheWatchedProcessEnds()
    {
        var order = new List<string>();

        VirtualDisplayWatchdog.Run(42, _ => order.Add("wait"), () => false, () => order.Add("cleanup"));

        Assert.Equal(["wait", "cleanup"], order);
    }

    [Fact]
    public void DoesNothingIfAnotherTrayAlreadyRuns()
    {
        var cleaned = false;

        VirtualDisplayWatchdog.Run(42, _ => { }, () => true, () => cleaned = true);

        Assert.False(cleaned);
    }

    [Fact]
    public void ACleanupFailureDoesNotThrow()
    {
        VirtualDisplayWatchdog.Run(42, _ => { }, () => false, () => throw new InvalidOperationException("boom"));
    }

    [Fact]
    public void PrefersTheConsoleExecutableNextToTheTray()
    {
        var tray = @"C:\NexScreen\NexScreen.exe";

        Assert.Equal(@"C:\NexScreen\nexscreen-host.exe", VirtualDisplayWatchdog.ChooseExecutable(tray, _ => true));
        Assert.Equal(tray, VirtualDisplayWatchdog.ChooseExecutable(tray, _ => false));
        Assert.Null(VirtualDisplayWatchdog.ChooseExecutable(null, _ => true));
    }
}
