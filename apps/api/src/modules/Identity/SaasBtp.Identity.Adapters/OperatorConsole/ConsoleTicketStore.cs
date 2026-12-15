using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// The console's session tickets, kept in the host's memory (ADR-ARCH-074 decision 2): the cookie carries only a
/// random key, so that removing the ticket ends its session whatever copy of the cookie exists. A restart ends
/// every one. Only the session scheme has a store: the passkey ceremony's state stays in its own protected
/// cookie, so that no anonymous request stores anything here.
/// </summary>
/// <remarks>
/// <para>
/// A renewal replaces only a ticket still present and unexpired, and keeps the instant of its sign-in: a
/// request authenticated before a sign-out that renews after it brings nothing back, and the 12-hour limit is
/// counted from the sign-in.
/// </para>
/// <para>
/// A sign-in never renews: ASP.NET Core's cookie handler renews the key the request's cookie names, when that
/// key resolves, instead of storing a new ticket, so that an old copy of the cookie would resolve to whoever
/// signs in next and the new session would keep the old one's deadline. The sign-in marks its request
/// (<see cref="MarkSignIn"/>) before it signs in; on a marked request the store removes the ticket the key
/// names and answers that there is none, so that the handler stores a new ticket under a new key, and the
/// former session ends.
/// </para>
/// <para>
/// The store is bounded: it removes its expired tickets at most once a minute, and when it is full; full of
/// unexpired tickets, it refuses to store one more, and the sign-in answers 500, while every ticket already held
/// stays valid. The check and the insertion are made under one lock, so that stores at once never exceed the
/// bound; reads, renewals and removals take no lock, and none of them adds a ticket.
/// </para>
/// </remarks>
internal sealed class ConsoleTicketStore(TimeProvider clock, int capacity = ConsoleTicketStore.DefaultCapacity) : ITicketStore
{
    /// <summary>The property of a ticket that holds its sign-in instant (ISO 8601), set when it is signed in.</summary>
    public const string SignedInItem = ".console.signed-in";

    /// <summary>The most tickets a store holds: a few megabytes.</summary>
    public const int DefaultCapacity = 10_000;

    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, AuthenticationTicket> _tickets = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();

    private DateTimeOffset _swept = DateTimeOffset.MinValue;

    /// <summary>The item of a request that marks it as a sign-in (<see cref="MarkSignIn"/>).</summary>
    private static readonly object SignInMark = new();

    /// <summary>
    /// Marks the request as a sign-in, before the sign-in reads its cookie: the store then answers no ticket for the
    /// key the cookie names, and removes it.
    /// </summary>
    public static void MarkSignIn(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Items[SignInMark] = true;
    }

    /// <summary>How many tickets the store holds: for the tests of its bound.</summary>
    internal int Count => _tickets.Count;

    public Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        lock (_gate)
        {
            if (_tickets.Count >= capacity || clock.GetUtcNow() - _swept >= SweepInterval)
                Sweep();
            if (_tickets.Count >= capacity)
                throw new InvalidOperationException("The console's ticket store is full.");

            string stored;
            do
            {
                stored = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            }
            while (!_tickets.TryAdd(stored, ticket));

            return Task.FromResult(stored);
        }
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        while (_tickets.TryGetValue(key, out var held))
        {
            if (IsExpired(held))
            {
                _tickets.TryRemove(new KeyValuePair<string, AuthenticationTicket>(key, held));
                break;
            }

            if (held.Properties.Items.TryGetValue(SignedInItem, out var signedIn))
                ticket.Properties.Items[SignedInItem] = signedIn;
            if (_tickets.TryUpdate(key, ticket, held))
                break;
        }

        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        if (!_tickets.TryGetValue(key, out var held))
            return Task.FromResult<AuthenticationTicket?>(null);
        if (IsExpired(held))
        {
            _tickets.TryRemove(new KeyValuePair<string, AuthenticationTicket>(key, held));
            return Task.FromResult<AuthenticationTicket?>(null);
        }

        return Task.FromResult<AuthenticationTicket?>(held);
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!httpContext.Items.ContainsKey(SignInMark))
            return RetrieveAsync(key);

        _tickets.TryRemove(key, out _);
        return Task.FromResult<AuthenticationTicket?>(null);
    }

    public Task RemoveAsync(string key)
    {
        _tickets.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    /// <summary>Removes the expired tickets; called under the gate.</summary>
    private void Sweep()
    {
        _swept = clock.GetUtcNow();
        foreach (var (key, held) in _tickets)
        {
            if (IsExpired(held))
                _tickets.TryRemove(new KeyValuePair<string, AuthenticationTicket>(key, held));
        }
    }

    private bool IsExpired(AuthenticationTicket ticket) =>
        ticket.Properties.ExpiresUtc is not { } expires || expires <= clock.GetUtcNow();
}
