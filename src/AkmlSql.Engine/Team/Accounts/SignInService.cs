using System.Collections.Concurrent;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Audit;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>
/// Spec 048 (T054, research R7): failed sign-ins per source address, in memory, in the shape of <c>PairingService</c>'s
/// attempt history. After <c>10</c> failures within <c>5</c> minutes the address is throttled for <c>5</c> minutes. There is no
/// global breaker: one source must not be able to lock everyone out.
/// </summary>
public sealed class SignInThrottle
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxFailures;
    private readonly TimeSpan _window;
    private readonly TimeSpan _block;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);

    public SignInThrottle(Func<DateTimeOffset>? clock = null, int maxFailures = 10, TimeSpan? window = null, TimeSpan? block = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _maxFailures = maxFailures;
        _window = window ?? TimeSpan.FromMinutes(5);
        _block = block ?? TimeSpan.FromMinutes(5);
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

    public SignInOutcome SignIn(string? username, string? password, string? sourceAddress)
    {
        username = username?.Trim() ?? string.Empty;
        password ??= string.Empty;

        if (_throttle.IsThrottled(sourceAddress))
        {
            AuditSignIn(AuditOutcomes.Refused, null, null, sourceAddress, "throttled");
            return new SignInOutcome(SignInStatus.Throttled, null, false, ThrottledText);
        }

        var user = _accounts.FindByUsername(username);
        if (user == null)
        {
            _hasher.VerifyDummy(password);
            return Fail(null, username, sourceAddress, "unknown_user");
        }

        var now = _clock();
        var verification = _hasher.Verify(password, user.PasswordHash);   // the one derivation, whatever follows
        if (!user.IsActive) return Fail(user, username, sourceAddress, "disabled");
        if (user.IsLocked(now)) return Fail(user, username, sourceAddress, "locked");
        if (string.IsNullOrEmpty(user.PasswordHash)) return Fail(user, username, sourceAddress, "no_password");

        if (verification == PasswordVerification.Failed)
        {
            var policy = _policy.Get();
            if (_accounts.RecordFailure(user.Id, Math.Max(1, policy.LockoutThreshold), TimeSpan.FromMinutes(Math.Max(1, policy.LockoutMinutes))))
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
        var first = _accounts.RecordSuccess(user.Id, rehash);
        AuditSignIn(AuditOutcomes.Succeeded, user.Id, user.Username, sourceAddress, null);
        return new SignInOutcome(SignInStatus.Ok, _accounts.Get(user.Id), first, null);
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
