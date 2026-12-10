using System;
using System.Collections.Concurrent;

namespace Jellyfin.Plugin.SSO_Auth.Api;

/// <summary>
/// Limits anonymous sign-in starts per client address. Each start stores an authorization state and
/// can send a pushed authorization request to the identity provider, so an unlimited loop would grow
/// the state store and load the provider.
/// </summary>
internal sealed class SignInStartLimiter
{
    /// <summary>Starts allowed per client address in one window.</summary>
    internal const int DefaultLimit = 30;

    /// <summary>The most client addresses tracked at once; past it every start is refused until windows end.</summary>
    internal const int DefaultTrackedClients = 10000;

    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly int _trackedClients;
    private readonly Func<DateTime> _clock;
    private readonly object _sync = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SignInStartLimiter"/> class.
    /// </summary>
    /// <param name="limit">Starts allowed per client address in one window.</param>
    /// <param name="window">The window length.</param>
    /// <param name="trackedClients">The most client addresses tracked at once.</param>
    /// <param name="clock">The UTC clock; tests substitute it.</param>
    internal SignInStartLimiter(int limit, TimeSpan window, int trackedClients = DefaultTrackedClients, Func<DateTime> clock = null)
    {
        _limit = limit;
        _window = window;
        _trackedClients = trackedClients;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Counts a start for the client and answers whether it is allowed.
    /// </summary>
    /// <param name="client">The client address; null or empty counts as one shared "unknown" client.</param>
    /// <returns>True when the start is within the limit.</returns>
    internal bool TryStart(string client)
    {
        client = string.IsNullOrEmpty(client) ? "unknown" : client;
        DateTime now = _clock();

        lock (_sync)
        {
            if (!_windows.ContainsKey(client) && _windows.Count >= _trackedClients)
            {
                foreach (var entry in _windows)
                {
                    if (now - entry.Value.Started >= _window)
                    {
                        _windows.TryRemove(entry.Key, out _);
                    }
                }

                if (_windows.Count >= _trackedClients)
                {
                    return false;
                }
            }

            var current = _windows.GetValueOrDefault(client);
            if (current is null || now - current.Started >= _window)
            {
                _windows[client] = new Window(now, 1);
                return true;
            }

            if (current.Count >= _limit)
            {
                return false;
            }

            _windows[client] = current with { Count = current.Count + 1 };
            return true;
        }
    }

    private sealed record Window(DateTime Started, int Count);
}
