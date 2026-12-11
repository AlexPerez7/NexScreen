using NexScreen.Core.Net;

namespace NexScreen.Core.Tests;

public class NoticeThrottleTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FirstNoticeIsShown()
    {
        var throttle = new NoticeThrottle(TimeSpan.FromMinutes(5));

        Assert.True(throttle.ShouldShow("a", T0));
    }

    [Fact]
    public void SameNoticeInsideTheWindowIsSuppressed()
    {
        var throttle = new NoticeThrottle(TimeSpan.FromMinutes(5));
        throttle.ShouldShow("a", T0);

        Assert.False(throttle.ShouldShow("a", T0.AddSeconds(2)));
        Assert.False(throttle.ShouldShow("a", T0.AddMinutes(4)));
    }

    [Fact]
    public void SameNoticeAfterTheWindowIsShownAgain()
    {
        var throttle = new NoticeThrottle(TimeSpan.FromMinutes(5));
        throttle.ShouldShow("a", T0);

        Assert.True(throttle.ShouldShow("a", T0.AddMinutes(5)));
    }

    [Fact]
    public void DifferentNoticesAreIndependent()
    {
        var throttle = new NoticeThrottle(TimeSpan.FromMinutes(5));
        throttle.ShouldShow("a", T0);

        Assert.True(throttle.ShouldShow("b", T0.AddSeconds(1)));
    }

    [Fact]
    public void SuppressedNoticesDoNotExtendTheWindow()
    {
        var throttle = new NoticeThrottle(TimeSpan.FromMinutes(5));
        throttle.ShouldShow("a", T0);
        throttle.ShouldShow("a", T0.AddMinutes(4)); // suprimido: no debe correr la ventana

        Assert.True(throttle.ShouldShow("a", T0.AddMinutes(5)));
    }
}
