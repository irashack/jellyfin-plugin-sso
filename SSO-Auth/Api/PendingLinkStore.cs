using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.SSO_Auth.Api;

/// <summary>
/// The outcome of presenting a pending link for completion.
/// </summary>
internal enum PendingLinkOutcome
{
    /// <summary>The link may be written for the session user.</summary>
    Accepted,

    /// <summary>No pending link with that token, or it expired, or it belongs to another provider.</summary>
    Unknown,

    /// <summary>The session user is not the user who started the linking transaction.</summary>
    WrongUser,
}

/// <summary>
/// Identity-provider results of linking transactions, waiting for the Jellyfin user who started the
/// transaction to confirm them.
/// </summary>
/// <remarks>
/// The provider's callback can be completed by any browser that holds the provider URL, so it must not
/// write a link itself: user A could start a transaction and hand the URL to user B, whose provider
/// session would then be linked to A's account. The callback only parks its result here; the link is
/// written by an authenticated request whose Jellyfin user matches the user who started the transaction.
/// </remarks>
internal sealed class PendingLinkStore
{
    /// <summary>The most pending links held at once.</summary>
    internal const int DefaultCapacity = 1000;

    private readonly ConcurrentDictionary<string, PendingLink> _pending = new(StringComparer.Ordinal);
    private readonly TimeSpan _lifetime;
    private readonly int _capacity;
    private readonly Func<DateTime> _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="PendingLinkStore"/> class.
    /// </summary>
    /// <param name="lifetime">How long a pending link stays valid.</param>
    /// <param name="capacity">The most pending links held at once.</param>
    /// <param name="clock">The UTC clock; tests substitute it.</param>
    internal PendingLinkStore(TimeSpan lifetime, int capacity = DefaultCapacity, Func<DateTime> clock = null)
    {
        _lifetime = lifetime;
        _capacity = capacity;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Gets the number of pending links held, expired ones included until the next sweep.
    /// </summary>
    internal int Count => _pending.Count;

    /// <summary>
    /// Parks an identity-provider result until the user who started the transaction confirms it.
    /// </summary>
    /// <param name="mode">The protocol, "oid" or "saml".</param>
    /// <param name="provider">The provider name.</param>
    /// <param name="jellyfinUserId">The Jellyfin user who started the linking transaction.</param>
    /// <param name="providerUserId">The identity-provider side of the link.</param>
    /// <returns>A random single-use completion token, or null when the store is full.</returns>
    internal string Add(string mode, string provider, Guid jellyfinUserId, string providerUserId)
    {
        Sweep();
        if (_pending.Count >= _capacity)
        {
            return null;
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var link = new PendingLink(mode.ToLowerInvariant(), provider, jellyfinUserId, providerUserId, _clock());
        return _pending.TryAdd(token, link) ? token : null;
    }

    /// <summary>
    /// Takes a pending link for the session user. The token is consumed whatever the outcome, so a
    /// token presented by the wrong user can't be retried.
    /// </summary>
    /// <param name="token">The completion token.</param>
    /// <param name="mode">The protocol of the completion route.</param>
    /// <param name="provider">The provider of the completion route.</param>
    /// <param name="sessionUserId">The Jellyfin user of the authenticated request.</param>
    /// <param name="link">The pending link when the outcome is <see cref="PendingLinkOutcome.Accepted"/>.</param>
    /// <returns>The outcome.</returns>
    internal PendingLinkOutcome TryTake(string token, string mode, string provider, Guid sessionUserId, out PendingLink link)
    {
        link = null;
        if (string.IsNullOrEmpty(token) || !_pending.TryRemove(token, out var pending))
        {
            return PendingLinkOutcome.Unknown;
        }

        if (IsExpired(pending)
            || !string.Equals(pending.Mode, mode?.ToLowerInvariant(), StringComparison.Ordinal)
            || !string.Equals(pending.Provider, provider, StringComparison.Ordinal))
        {
            return PendingLinkOutcome.Unknown;
        }

        if (sessionUserId == Guid.Empty || pending.JellyfinUserId != sessionUserId)
        {
            return PendingLinkOutcome.WrongUser;
        }

        link = pending;
        return PendingLinkOutcome.Accepted;
    }

    private bool IsExpired(PendingLink link) => _clock() - link.Created > _lifetime;

    private void Sweep()
    {
        foreach (var entry in _pending)
        {
            if (IsExpired(entry.Value))
            {
                _pending.TryRemove(entry.Key, out _);
            }
        }
    }
}

/// <summary>
/// An identity-provider result waiting for confirmation.
/// </summary>
/// <param name="Mode">The protocol, "oid" or "saml".</param>
/// <param name="Provider">The provider name.</param>
/// <param name="JellyfinUserId">The Jellyfin user who started the linking transaction.</param>
/// <param name="ProviderUserId">The identity-provider side of the link.</param>
/// <param name="Created">When the provider's callback parked it.</param>
internal sealed record PendingLink(string Mode, string Provider, Guid JellyfinUserId, string ProviderUserId, DateTime Created);
