using System;
using Jellyfin.Plugin.SSO_Auth.Api;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Api;

public class SignInStartLimiterTests
{
    [Fact]
    public void StartsPastTheLimitAreRefusedUntilTheWindowEnds()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var limiter = new SignInStartLimiter(3, TimeSpan.FromMinutes(1), clock: () => now);

        Assert.True(limiter.TryStart("198.51.100.7"));
        Assert.True(limiter.TryStart("198.51.100.7"));
        Assert.True(limiter.TryStart("198.51.100.7"));
        Assert.False(limiter.TryStart("198.51.100.7"));

        // Another client has its own allowance.
        Assert.True(limiter.TryStart("203.0.113.9"));

        now = now.AddMinutes(1);
        Assert.True(limiter.TryStart("198.51.100.7"));
    }

    [Fact]
    public void TrackedClientsAreCapped()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var limiter = new SignInStartLimiter(10, TimeSpan.FromMinutes(1), trackedClients: 2, clock: () => now);

        Assert.True(limiter.TryStart("a"));
        Assert.True(limiter.TryStart("b"));
        Assert.False(limiter.TryStart("c"));
        Assert.True(limiter.TryStart("a"));

        now = now.AddMinutes(1);
        Assert.True(limiter.TryStart("c"));
    }

    [Fact]
    public void AMissingAddressCountsAsOneClient()
    {
        var limiter = new SignInStartLimiter(1, TimeSpan.FromMinutes(1));

        Assert.True(limiter.TryStart(null!));
        Assert.False(limiter.TryStart(string.Empty));
    }
}
