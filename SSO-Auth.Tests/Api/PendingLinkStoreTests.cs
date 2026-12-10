using System;
using Jellyfin.Plugin.SSO_Auth.Api;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Api;

/// <summary>
/// A linking transaction's provider result is written only for the Jellyfin user who started it.
/// </summary>
public class PendingLinkStoreTests
{
    private static readonly Guid Starter = Guid.NewGuid();
    private static readonly Guid Victim = Guid.NewGuid();

    [Fact]
    public void AnotherUserCannotCompleteTheTransaction_AndTheTokenIsSpent()
    {
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10));
        string token = store.Add("oid", "pid", Starter, "victim-sub")!;

        Assert.Equal(PendingLinkOutcome.WrongUser, store.TryTake(token, "oid", "pid", Victim, out var link));
        Assert.Null(link);

        // The token is single-use: not even the starter can use it after a wrong-user attempt.
        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(token, "oid", "pid", Starter, out _));
    }

    [Fact]
    public void NoSessionUserCannotCompleteTheTransaction()
    {
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10));
        string token = store.Add("saml", "idp", Starter, "name-id")!;

        Assert.Equal(PendingLinkOutcome.WrongUser, store.TryTake(token, "saml", "idp", Guid.Empty, out _));
    }

    [Fact]
    public void TheStarterCompletesTheTransactionOnce()
    {
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10));
        string token = store.Add("OID", "pid", Starter, "starter-sub")!;

        Assert.Equal(PendingLinkOutcome.Accepted, store.TryTake(token, "oid", "pid", Starter, out var link));
        Assert.Equal(new PendingLink("oid", "pid", Starter, "starter-sub", link!.Created), link);
        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(token, "oid", "pid", Starter, out _));
    }

    [Theory]
    [InlineData("saml", "pid")]
    [InlineData("oid", "other")]
    public void ATokenOnlyCompletesItsOwnProtocolAndProvider(string mode, string provider)
    {
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10));
        string token = store.Add("oid", "pid", Starter, "sub")!;

        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(token, mode, provider, Starter, out _));
    }

    [Fact]
    public void AnExpiredTransactionCannotBeCompleted()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10), clock: () => now);
        string token = store.Add("oid", "pid", Starter, "sub")!;

        now = now.AddMinutes(11);

        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(token, "oid", "pid", Starter, out _));
    }

    [Fact]
    public void UnknownAndEmptyTokensAreRefused()
    {
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10));

        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake("nope", "oid", "pid", Starter, out _));
        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(string.Empty, "oid", "pid", Starter, out _));
        Assert.Equal(PendingLinkOutcome.Unknown, store.TryTake(null!, "oid", "pid", Starter, out _));
    }

    [Fact]
    public void TheStoreIsCapped_AndExpiredEntriesMakeRoom()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var store = new PendingLinkStore(TimeSpan.FromMinutes(10), capacity: 2, clock: () => now);

        Assert.NotNull(store.Add("oid", "pid", Starter, "a"));
        Assert.NotNull(store.Add("oid", "pid", Starter, "b"));
        Assert.Null(store.Add("oid", "pid", Starter, "c"));

        now = now.AddMinutes(11);
        Assert.NotNull(store.Add("oid", "pid", Starter, "d"));
        Assert.Equal(1, store.Count);
    }
}
