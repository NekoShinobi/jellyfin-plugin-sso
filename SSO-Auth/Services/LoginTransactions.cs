#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.SSO_Auth.Config;

namespace Jellyfin.Plugin.SSO_Auth.Services;

public sealed record LoginTransaction(string Mode, string Provider, string Callback, string BrowserHash, Guid? TargetUser, string SettingsHash, ProviderConfig Settings, AuthorizeState? OidState = null, string? SamlRequestId = null, string? Nonce = null);

public sealed record LoginCompletion(LoginTransaction Transaction, ExternalIdentity Identity);

// All transitions are atomic; protocol callbacks and final completions use separate namespaces.
// Anonymous sign-in starts may use only part of the store, so callbacks, completions
// and SAML replay records always have room even when starts fill their share.
public sealed class LoginTransactions : IDisposable
{
    public const int Capacity = 4096;
    public const int FlowCapacity = 3072;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _flowsByClient = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private int _flows;

    public LoginTransactions(TimeProvider clock)
    {
        _clock = clock;
        _timer = clock.CreateTimer(_ => Prune(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                Prune();
                return _entries.Count;
            }
        }
    }

    public static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Groups addresses the way one client usually holds them: a whole IPv4 address,
    // or the /64 prefix of an IPv6 address, which a single home or host is normally given.
    public static string? ClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public int OpenFlows(string client)
    {
        lock (_gate)
        {
            Prune();
            return _flowsByClient.GetValueOrDefault(client);
        }
    }

    // Stores an unfinished sign-in. perClientLimit is 0 when the per-address limit is off.
    public void AddFlow(string key, LoginTransaction value, TimeSpan lifetime, string? client, int perClientLimit)
    {
        lock (_gate)
        {
            Prune();
            if (client is not null && perClientLimit > 0 && _flowsByClient.GetValueOrDefault(client) >= perClientLimit)
            {
                throw new SsoException("Too many unfinished sign-ins from this network address. Finish one, or try again in a few minutes.", 429);
            }

            if (_flows >= FlowCapacity || _entries.Count >= Capacity)
            {
                throw new SsoException("Too many sign-in attempts. Try again later.", 429);
            }

            if (!_entries.TryAdd(key, new Entry(value, _clock.GetUtcNow() + lifetime, true, client)))
            {
                throw new SsoException("Too many sign-in attempts. Try again later.", 429);
            }

            _flows++;
            if (client is not null)
            {
                _flowsByClient[client] = _flowsByClient.GetValueOrDefault(client) + 1;
            }
        }
    }

    public void Add<T>(string key, T value, TimeSpan lifetime)
        where T : class
    {
        lock (_gate)
        {
            Prune();
            if (_entries.Count >= Capacity)
            {
                throw new SsoException("The server is busy finishing other sign-ins. Try again in a minute.", 503);
            }

            if (!_entries.TryAdd(key, new Entry(value, _clock.GetUtcNow() + lifetime)))
            {
                throw new SsoException("Too many sign-in attempts. Try again later.", 429);
            }
        }
    }

    public T Take<T>(string key, Func<T, bool> matches)
        where T : class
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Expires <= _clock.GetUtcNow())
            {
                Remove(key);
                throw new SsoException("Sign-in expired or already used. Start again.");
            }

            if (entry.Value is not T value || !matches(value))
            {
                throw new SsoException("Sign-in does not match this browser, provider, or operation.", 403);
            }

            Remove(key);
            return value;
        }
    }

    // False means the assertion was already seen. A full store is reported as busy rather than as a replay.
    public bool RememberReplay(string key, DateTimeOffset expires)
    {
        lock (_gate)
        {
            Prune();
            if (expires <= _clock.GetUtcNow())
            {
                return false;
            }

            if (_entries.ContainsKey("replay:" + key))
            {
                return false;
            }

            if (_entries.Count >= Capacity)
            {
                throw new SsoException("The server is busy finishing other sign-ins. Try again in a minute.", 503);
            }

            _entries.Add("replay:" + key, new Entry(key, expires));
            return true;
        }
    }

    private void Remove(string key)
    {
        if (!_entries.Remove(key, out var entry) || !entry.Flow)
        {
            return;
        }

        _flows--;
        if (entry.Client is not null && --_flowsByClient[entry.Client] == 0)
        {
            _flowsByClient.Remove(entry.Client);
        }
    }

    private void Prune()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var key in _entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToArray())
            {
                Remove(key);
            }
        }
    }

    public void Dispose() => _timer.Dispose();

    private sealed record Entry(object Value, DateTimeOffset Expires, bool Flow = false, string? Client = null);
}
