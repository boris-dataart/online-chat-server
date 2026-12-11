using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity.Application;

/// <summary>
/// Per-account back-off on sign-in attempts (ADR-0039, INV-102). In memory, one instance by design (ADR-0004). It caps the guesser's
/// rate (about 900 attempts a day per account at the defaults), not the owner's access: a guesser who takes every slot keeps the owner out until a reset.
/// </summary>
/// <remarks>
/// <para>
/// The key is the normalised email, so it works the same for a registered and an unknown address and never depends on the
/// client address. <see cref="Admit"/> charges the attempt <i>before</i> the password is checked, so a burst of parallel guesses
/// is cut off after the free ones instead of all slipping through; <see cref="Clear"/> refunds it when the password was right or
/// was reset. While an account is waiting, <see cref="Admit"/> refuses without looking at the password and without counting the
/// refusal, so an attacker who keeps knocking cannot make the wait longer than <c>MaxDelaySeconds</c> from the last real attempt.
/// </para>
/// <para>
/// Memory is bounded: entries are kept in order of last attempt, so those past the window are dropped from the front, and at
/// <c>MaxTrackedAccounts</c> the least recently attempted one that is not currently waiting makes room.
/// </para>
/// </remarks>
internal sealed class SignInBrake(IOptions<SignInBrakeOptions> options, TimeProvider clock)
{
    /// <summary>How far from the front to look for an entry that is not waiting before giving up and dropping the front.</summary>
    private const int EvictionScan = 64;

    private readonly SignInBrakeOptions _options = options.Value;
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _byLastAttempt = new();

    internal int TrackedAccounts
    {
        get
        {
            lock (_gate)
            {
                return _byKey.Count;
            }
        }
    }

    internal bool IsTracked(string normalizedEmail)
    {
        lock (_gate)
        {
            return _byKey.ContainsKey(normalizedEmail);
        }
    }

    /// <summary>Whole seconds until the account may be tried again, or <c>null</c> when this attempt is admitted (and counted).</summary>
    public int? Admit(string normalizedEmail)
    {
        if (!_options.Enabled)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        lock (_gate)
        {
            DropExpired(now);

            if (_byKey.TryGetValue(normalizedEmail, out var node))
            {
                if (node.Value.BlockedUntil > now)
                {
                    // The clamp covers a clock that stepped back: a wait never exceeds the configured maximum.
                    var remaining = Math.Min((node.Value.BlockedUntil - now).TotalSeconds, _options.MaxDelaySeconds);
                    return Math.Max(1, (int)Math.Ceiling(remaining));
                }

                _byLastAttempt.Remove(node);
            }
            else
            {
                MakeRoom(now);
                node = new LinkedListNode<Entry>(new Entry(normalizedEmail));
                _byKey[normalizedEmail] = node;
            }

            var entry = node.Value;
            entry.Failures = Math.Min(entry.Failures + 1, int.MaxValue - 1);
            entry.LastAttempt = now;
            entry.BlockedUntil = now + DelayAfter(entry.Failures);
            _byLastAttempt.AddLast(node);
            return null;
        }
    }

    /// <summary>The password was right, or was reset: forget the account's failures.</summary>
    public void Clear(string normalizedEmail)
    {
        if (!_options.Enabled)
        {
            return;
        }

        lock (_gate)
        {
            if (_byKey.Remove(normalizedEmail, out var node))
            {
                _byLastAttempt.Remove(node);
            }
        }
    }

    /// <summary>The wait after the n-th attempt in the window: none for the free ones, then base, 2 x base, 4 x base ... up to the maximum.</summary>
    internal TimeSpan DelayAfter(int failures)
    {
        if (failures < _options.FreeFailures)
        {
            return TimeSpan.Zero;
        }

        var seconds = (double)_options.BaseDelaySeconds;
        for (var doublings = failures - _options.FreeFailures; doublings > 0 && seconds < _options.MaxDelaySeconds; doublings--)
        {
            seconds *= 2;
        }

        return TimeSpan.FromSeconds(Math.Min(seconds, _options.MaxDelaySeconds));
    }

    private void DropExpired(DateTimeOffset now)
    {
        var window = TimeSpan.FromSeconds(_options.WindowSeconds);
        while (_byLastAttempt.First is { } oldest && IsExpired(oldest.Value, now, window))
        {
            Remove(oldest);
        }
    }

    private static bool IsExpired(Entry entry, DateTimeOffset now, TimeSpan window)
        => entry.LastAttempt > now || now - entry.LastAttempt >= window; // a last attempt in the future means the clock stepped back

    private void MakeRoom(DateTimeOffset now)
    {
        if (_byKey.Count < _options.MaxTrackedAccounts)
        {
            return;
        }

        var candidate = _byLastAttempt.First;
        for (var scanned = 0; candidate is not null && scanned < EvictionScan && candidate.Value.BlockedUntil > now; scanned++)
        {
            candidate = candidate.Next;
        }

        // Everything near the front is waiting: drop the front anyway, so the table can never exceed its cap.
        Remove(candidate is not null && candidate.Value.BlockedUntil <= now ? candidate : _byLastAttempt.First!);
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _byLastAttempt.Remove(node);
        _byKey.Remove(node.Value.Key);
    }

    private sealed class Entry(string key)
    {
        public string Key { get; } = key;

        public int Failures { get; set; }

        public DateTimeOffset LastAttempt { get; set; }

        public DateTimeOffset BlockedUntil { get; set; }
    }
}
