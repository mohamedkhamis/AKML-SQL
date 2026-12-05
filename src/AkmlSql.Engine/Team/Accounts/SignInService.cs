using System.Collections.Concurrent;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Audit;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>
/// Spec 048 (T054, research R7): failed sign-ins per source address, in memory, in the shape of <c>PairingService</c>'s
/// attempt history. After <c>10</c> failures within <c>5</c> minutes the address is throttled for <c>5</c> minutes. There is no
/// global breaker: one source must not be able to lock everyone out.
/// <para>
/// Review R22: one address's sign-ins also take turns — at most <see cref="PerAddressConcurrency"/> of them derive at once, the
/// rest wait asynchronously (<see cref="EnterAsync"/>) and are judged against the block when their turn comes. So a burst from
/// one address costs about as many derivations as the failures that block it, not one per connection, and nobody is refused
/// for merely signing in at the same moment as a colleague behind the same address.
/// </para>
/// </summary>
public sealed class SignInThrottle
{
    /// <summary>Review R22: by default half the derivation slots, so one address can never take every core.</summary>
    public static int DefaultPerAddressConcurrency => Math.Max(1, PasswordHasher.MaxConcurrentDerivations / 2);

    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxFailures;
    private readonly TimeSpan _window;
    private readonly TimeSpan _block;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Turn> _turns = new(StringComparer.OrdinalIgnoreCase);

    public SignInThrottle(Func<DateTimeOffset>? clock = null, int maxFailures = 10, TimeSpan? window = null, TimeSpan? block = null,
        int? perAddressConcurrency = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _maxFailures = maxFailures;
        _window = window ?? TimeSpan.FromMinutes(5);
        _block = block ?? TimeSpan.FromMinutes(5);
        PerAddressConcurrency = Math.Max(1, perAddressConcurrency ?? DefaultPerAddressConcurrency);
    }

    public int PerAddressConcurrency { get; }

    /// <summary>Review R22: waits, without holding a thread, for one of the address's turns. Pair with <see cref="Exit"/>.</summary>
    public Task EnterAsync(string? address)
    {
        Turn turn;
        lock (_turns)
        {
            if (!_turns.TryGetValue(Key(address), out turn!))
                _turns[Key(address)] = turn = new Turn(new SemaphoreSlim(PerAddressConcurrency, PerAddressConcurrency));
            turn.Holders++;
        }
        return turn.Gate.WaitAsync();
    }

    /// <summary>Ends a turn taken with <see cref="EnterAsync"/>.</summary>
    public void Exit(string? address)
    {
        lock (_turns)
        {
            if (!_turns.TryGetValue(Key(address), out var turn)) return;
            turn.Gate.Release();
            if (--turn.Holders == 0)
            {
                _turns.Remove(Key(address));
                turn.Gate.Dispose();
            }
        }
    }

    public bool IsThrottled(string? address)
    {
        if (!_buckets.TryGetValue(Key(address), out var bucket)) return false;
        lock (bucket) return bucket.BlockedUntil is { } until && until > _clock();
    }

    public void RecordFailure(string? address)
    {
        var now = _clock();
        var bucket = _buckets.GetOrAdd(Key(address), _ => new Bucket());
        lock (bucket)
        {
            while (bucket.Failures.Count > 0 && bucket.Failures.Peek() <= now - _window) bucket.Failures.Dequeue();
            bucket.Failures.Enqueue(now);
            if (bucket.Failures.Count >= _maxFailures)
            {
                bucket.BlockedUntil = now + _block;
                bucket.Failures.Clear();
            }
        }
        if (_buckets.Count > 10_000) Sweep(now);
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, bucket) in _buckets)
        {
            lock (bucket)
            {
                var idle = (bucket.BlockedUntil is null || bucket.BlockedUntil <= now)
                    && (bucket.Failures.Count == 0 || bucket.Failures.Peek() <= now - _window);
                if (idle) _buckets.TryRemove(key, out _);
            }
        }
    }

    private static string Key(string? address) => string.IsNullOrEmpty(address) ? "(unknown)" : address;

    private sealed class Turn(SemaphoreSlim gate)
    {
        public SemaphoreSlim Gate { get; } = gate;

        public int Holders { get; set; }
    }

    private sealed class Bucket
    {
        public Queue<DateTimeOffset> Failures { get; } = new();
        public DateTimeOffset? BlockedUntil { get; set; }
    }
}

/// <summary>The outcome of a sign-in: <see cref="SignInStatus"/>, the account when it succeeded, and whether it was the first.</summary>
public sealed record SignInOutcome(string Status, UserRecord? User, bool IsFirstSignIn, string? Message);

/// <summary>
/// Spec 048 (T054, FR-010, FR-011, research R6–R7): checks a username and password. Every failure — an unknown user, a wrong
/// password, a locked or disabled account, an account with no password — has one text; the audit log records the real
/// reason. Each attempt that reaches the check runs exactly one PBKDF2, known user or not. The policy's threshold of
/// consecutive failures locks the account for the policy's period; a success resets the count and upgrades an older hash.
/// </summary>
public sealed class SignInService
{
    public const string FailureText = "The username or password is not correct, or the account cannot sign in now.";
    public const string ThrottledText = "Too many failed sign-ins from this computer. Wait five minutes and try again.";

    private readonly AccountStore _accounts;
    private readonly PasswordHasher _hasher;
    private readonly SignInThrottle _throttle;
    private readonly IAuditLog _audit;
    private readonly TeamPolicyStore _policy;
    private readonly Func<DateTimeOffset> _clock;

    public SignInService(AccountStore accounts, PasswordHasher hasher, SignInThrottle throttle, IAuditLog audit, TeamPolicyStore policy,
        Func<DateTimeOffset>? clock = null)
    {
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _throttle = throttle ?? throw new ArgumentNullException(nameof(throttle));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Tests: runs just before each attempt's derivation, after its turn and its reservation.</summary>
    internal Action<string>? BeforeDerivation { get; set; }

    private readonly Dictionary<string, int> _inFlight = new(StringComparer.Ordinal);

    public SignInOutcome SignIn(string? username, string? password, string? sourceAddress) =>
        SignInAsync(username, password, sourceAddress).GetAwaiter().GetResult();

    /// <summary>
    /// Signs in. Review R22: the address's turn and the derivation slot are awaited, not blocked on, and the throttle is asked
    /// again when the turn comes. Review R07: no more attempts on one account are tested at once than it has failures left
    /// before the lock (an excess attempt costs the same derivation and fails), and the account is judged on its row as it is
    /// after the derivation, so an attempt that started before a lock, a disable or a password reset does not sign in.
    /// </summary>
    public async Task<SignInOutcome> SignInAsync(string? username, string? password, string? sourceAddress)
    {
        username = username?.Trim() ?? string.Empty;
        password ??= string.Empty;

        if (_throttle.IsThrottled(sourceAddress)) return Throttled(sourceAddress);
        await _throttle.EnterAsync(sourceAddress).ConfigureAwait(false);
        try
        {
            if (_throttle.IsThrottled(sourceAddress)) return Throttled(sourceAddress);

            var user = _accounts.FindByUsername(username);
            if (user == null)
            {
                BeforeDerivation?.Invoke(username);
                await _hasher.VerifyDummyAsync(password).ConfigureAwait(false);
                return Fail(null, username, sourceAddress, "unknown_user");
            }

            var policy = _policy.Get();
            var threshold = Math.Max(1, policy.LockoutThreshold);
            if (!TryReserve(user.Id, threshold))
            {
                BeforeDerivation?.Invoke(username);
                await _hasher.VerifyDummyAsync(password).ConfigureAwait(false);
                return Fail(user, username, sourceAddress, "attempts_in_flight");
            }

            try
            {
                BeforeDerivation?.Invoke(username);
                var verification = await _hasher.VerifyAsync(password, user.PasswordHash).ConfigureAwait(false);   // the one derivation

                var now = _clock();
                var current = _accounts.Get(user.Id);
                if (current == null || !current.IsActive) return Fail(user, username, sourceAddress, "disabled");
                if (current.IsLocked(now)) return Fail(user, username, sourceAddress, "locked");
                if (string.IsNullOrEmpty(current.PasswordHash)) return Fail(user, username, sourceAddress, "no_password");

                if (verification == PasswordVerification.Failed)
                {
                    if (_accounts.RecordFailure(user.Id, threshold, TimeSpan.FromMinutes(Math.Max(1, policy.LockoutMinutes))))
                    {
                        _audit.Write(new AuditEvent
                        {
                            Event = AuditEvents.AccountLocked,
                            Outcome = AuditOutcomes.Succeeded,
                            UserId = user.Id,
                            Username = user.Username,
                            SourceAddress = sourceAddress,
                            Target = "user:" + user.Id,
                            Details = JsonSerializer.Serialize(new { minutes = policy.LockoutMinutes }),
                        });
                    }
                    return Fail(user, username, sourceAddress, "wrong_password");
                }

                var rehash = verification == PasswordVerification.SucceededNeedsRehash ? _hasher.Hash(password) : null;
                // Written only if the row still holds the checked password and is still active and unlocked.
                if (!_accounts.TryRecordSuccess(user.Id, user.PasswordHash, rehash, out var first))
                    return Fail(user, username, sourceAddress, "changed");
                AuditSignIn(AuditOutcomes.Succeeded, user.Id, user.Username, sourceAddress, null);
                return new SignInOutcome(SignInStatus.Ok, _accounts.Get(user.Id), first, null);
            }
            finally
            {
                Release(user.Id);   // after the failure is counted, so count + in flight never undercounts
            }
        }
        finally
        {
            _throttle.Exit(sourceAddress);
        }
    }

    /// <summary>Review R07: reserves one of the account's remaining attempts (threshold minus failures counted).</summary>
    private bool TryReserve(string userId, int threshold)
    {
        lock (_inFlight)
        {
            var row = _accounts.Get(userId);
            var failed = row == null || row.LockedUntilUtc is { } until && until <= _clock() ? 0 : row.FailedCount;
            _inFlight.TryGetValue(userId, out var running);
            if (failed + running >= threshold) return false;
            _inFlight[userId] = running + 1;
            return true;
        }
    }

    private void Release(string userId)
    {
        lock (_inFlight)
        {
            if (!_inFlight.TryGetValue(userId, out var running)) return;
            if (running <= 1) _inFlight.Remove(userId);
            else _inFlight[userId] = running - 1;
        }
    }

    private SignInOutcome Throttled(string? sourceAddress)
    {
        AuditSignIn(AuditOutcomes.Refused, null, null, sourceAddress, "throttled");
        return new SignInOutcome(SignInStatus.Throttled, null, false, ThrottledText);
    }

    private SignInOutcome Fail(UserRecord? user, string username, string? sourceAddress, string reason)
    {
        _throttle.RecordFailure(sourceAddress);
        // An unknown name is not recorded: it may be a password typed in the wrong box (nothing secret is ever audited).
        AuditSignIn(AuditOutcomes.Failed, user?.Id, user?.Username, sourceAddress, reason);
        return new SignInOutcome(SignInStatus.Failed, null, false, FailureText);
    }

    private void AuditSignIn(string outcome, string? userId, string? username, string? sourceAddress, string? reason) =>
        _audit.Write(new AuditEvent
        {
            Event = AuditEvents.SignIn,
            Outcome = outcome,
            UserId = userId,
            Username = username,
            SourceAddress = sourceAddress,
            Details = reason == null ? null : JsonSerializer.Serialize(new { reason }),
        });
}
