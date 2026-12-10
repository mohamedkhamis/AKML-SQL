using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Accounts;

/// <summary>
/// Spec 048 (T041, FR-010, FR-011, research R7): signing in. One text for every failure — unknown user, wrong password,
/// locked, disabled — while the audit log records the real reason; an unknown user still costs one PBKDF2. The policy's
/// threshold of consecutive failures locks the account for its period; a success resets the count; the lock expires. Ten
/// failures from one address within five minutes throttle that address for five minutes.
/// </summary>
public sealed class SignInServiceTests : IDisposable
{
    private const string Password = "violet tangerine harbor";
    private const string Address = "10.0.0.7";

    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly PasswordHasher _hasher = new(iterations: 1_000);
    private readonly AccountStore _accounts;
    private readonly SignInService _signIn;
    private readonly string _userId;

    public SignInServiceTests()
    {
        var policy = new TeamPolicyStore(_kit.Store);
        _accounts = new AccountStore(_kit.Store, _hasher, _audit, policy);
        _signIn = new SignInService(_accounts, _hasher, new SignInThrottle(() => _kit.Now), _audit, policy, () => _kit.Now);
        var created = _accounts.Create(new UserEdit { Username = "sam", DisplayName = "Sam", RoleIds = new[] { BuiltInRoles.Developer } },
            Password, TeamStore.OwnerUserId);
        _userId = created.User!.Id;
    }

    public void Dispose() => _kit.Dispose();

    private string ReasonOfLast() =>
        System.Text.Json.JsonDocument.Parse(_audit.Of(AuditEvents.SignIn).Last().Details!).RootElement.GetProperty("reason").GetString()!;

    [Fact]
    public async Task The_right_password_signs_in()
    {
        var outcome = await _signIn.SignInAsync("SAM", Password, Address);

        Assert.Equal(SignInStatus.Ok, outcome.Status);
        Assert.Equal(_userId, outcome.User!.Id);
        Assert.Equal(AuditOutcomes.Succeeded, _audit.Of(AuditEvents.SignIn).Last().Outcome);
    }

    [Fact]
    public async Task Every_failure_has_the_same_text_and_the_audit_log_has_the_reason()
    {
        var unknown = await _signIn.SignInAsync("nobody", Password, Address);
        Assert.Equal("unknown_user", ReasonOfLast());
        var wrong = await _signIn.SignInAsync("sam", "wrong password", Address);
        Assert.Equal("wrong_password", ReasonOfLast());

        _accounts.Disable(_userId, TeamStore.OwnerUserId);
        var disabled = await _signIn.SignInAsync("sam", Password, Address);
        Assert.Equal("disabled", ReasonOfLast());
        _accounts.Enable(_userId, TeamStore.OwnerUserId);

        _kit.Exec("UPDATE users SET locked_until_utc = $t WHERE id = $u", ("$t", TeamStore.Iso(_kit.Now.AddMinutes(5))), ("$u", _userId));
        var locked = await _signIn.SignInAsync("sam", Password, Address);
        Assert.Equal("locked", ReasonOfLast());

        foreach (var outcome in new[] { unknown, wrong, disabled, locked })
        {
            Assert.Equal(SignInStatus.Failed, outcome.Status);
            Assert.Equal(SignInService.FailureText, outcome.Message);
            Assert.Null(outcome.User);
        }
        Assert.Equal("The username or password is not correct, or the account cannot sign in now.", SignInService.FailureText);
        Assert.All(_audit.Of(AuditEvents.SignIn), e => Assert.DoesNotContain(Password, e.Details ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unknown_username_is_not_recorded_because_it_may_be_a_password()
    {
        await _signIn.SignInAsync("Hunter2-typed-in-the-wrong-box", "", Address);

        var entry = _audit.Of(AuditEvents.SignIn).Last();
        Assert.Null(entry.Username);
        Assert.DoesNotContain(_audit.Entries, e => (e.Username + e.Details + e.Target).Contains("Hunter2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unknown_username_still_runs_one_derivation()
    {
        var before = _hasher.Derivations;

        await _signIn.SignInAsync("nobody", Password, Address);

        Assert.Equal(before + 1, _hasher.Derivations);
    }

    [Fact]
    public async Task A_locked_or_disabled_account_still_runs_one_derivation()
    {
        _accounts.Disable(_userId, TeamStore.OwnerUserId);
        var before = _hasher.Derivations;

        await _signIn.SignInAsync("sam", Password, Address);

        Assert.Equal(before + 1, _hasher.Derivations);
    }

    [Fact]
    public async Task The_threshold_of_failures_locks_the_account_for_the_policy_period()
    {
        for (var i = 0; i < 4; i++) await _signIn.SignInAsync("sam", "wrong", "10.0.0." + i);
        Assert.Null(_accounts.Get(_userId)!.LockedUntilUtc);

        await _signIn.SignInAsync("sam", "wrong", "10.0.0.9");

        Assert.Equal(_kit.Now.AddMinutes(15), _accounts.Get(_userId)!.LockedUntilUtc);
        Assert.Single(_audit.Of(AuditEvents.AccountLocked));
        Assert.Equal(SignInStatus.Failed, (await _signIn.SignInAsync("sam", Password, "10.0.0.10")).Status);
    }

    [Fact]
    public async Task The_lock_expires_and_the_count_starts_again()
    {
        for (var i = 0; i < 5; i++) await _signIn.SignInAsync("sam", "wrong", "10.0.1." + i);
        _kit.Advance(TimeSpan.FromMinutes(16));

        await _signIn.SignInAsync("sam", "wrong", "10.0.2.1");
        Assert.Null(_accounts.Get(_userId)!.LockedUntilUtc);

        Assert.Equal(SignInStatus.Ok, (await _signIn.SignInAsync("sam", Password, "10.0.2.2")).Status);
    }

    [Fact]
    public async Task A_success_resets_the_count()
    {
        for (var i = 0; i < 4; i++) await _signIn.SignInAsync("sam", "wrong", "10.0.3." + i);

        await _signIn.SignInAsync("sam", Password, "10.0.3.9");

        Assert.Equal(0, _accounts.Get(_userId)!.FailedCount);
        for (var i = 0; i < 4; i++) await _signIn.SignInAsync("sam", "wrong", "10.0.4." + i);
        Assert.Null(_accounts.Get(_userId)!.LockedUntilUtc);
    }

    [Fact]
    public async Task The_policy_threshold_and_period_are_used()
    {
        _kit.Exec("UPDATE policy SET lockout_threshold = 3, lockout_minutes = 60 WHERE id = 1");

        for (var i = 0; i < 3; i++) await _signIn.SignInAsync("sam", "wrong", "10.0.5." + i);

        Assert.Equal(_kit.Now.AddMinutes(60), _accounts.Get(_userId)!.LockedUntilUtc);
    }

    [Fact]
    public async Task Ten_failures_from_one_address_throttle_it_for_five_minutes()
    {
        for (var i = 0; i < 10; i++) await _signIn.SignInAsync("nobody" + i, "wrong", Address);

        var throttled = await _signIn.SignInAsync("sam", Password, Address);
        Assert.Equal(SignInStatus.Throttled, throttled.Status);
        Assert.Equal(SignInService.ThrottledText, throttled.Message);
        Assert.Equal(SignInStatus.Ok, (await _signIn.SignInAsync("sam", Password, "10.9.9.9")).Status);

        _kit.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));
        Assert.Equal(SignInStatus.Ok, (await _signIn.SignInAsync("sam", Password, Address)).Status);
    }

    [Fact]
    public async Task Failures_spread_over_more_than_five_minutes_do_not_throttle()
    {
        for (var i = 0; i < 9; i++) await _signIn.SignInAsync("nobody", "wrong", Address);
        _kit.Advance(TimeSpan.FromMinutes(6));
        await _signIn.SignInAsync("nobody", "wrong", Address);

        Assert.Equal(SignInStatus.Ok, (await _signIn.SignInAsync("sam", Password, Address)).Status);
    }

    [Fact]
    public async Task A_throttled_attempt_runs_no_derivation_and_is_audited()
    {
        for (var i = 0; i < 10; i++) await _signIn.SignInAsync("nobody", "wrong", Address);
        var before = _hasher.Derivations;

        await _signIn.SignInAsync("sam", Password, Address);

        Assert.Equal(before, _hasher.Derivations);
        Assert.Equal("throttled", ReasonOfLast());
    }

    [Fact]
    public async Task Only_the_first_success_is_the_first_sign_in()
    {
        Assert.True((await _signIn.SignInAsync("sam", Password, Address)).IsFirstSignIn);
        Assert.False((await _signIn.SignInAsync("sam", Password, Address)).IsFirstSignIn);
        Assert.NotNull(_accounts.Get(_userId)!.LastSignInUtc);
    }

    [Fact]
    public async Task A_hash_with_fewer_iterations_is_upgraded_at_sign_in()
    {
        var older = new PasswordHasher(iterations: 500).Hash(Password);
        _kit.Exec("UPDATE users SET password_hash = $h WHERE id = $u", ("$h", older), ("$u", _userId));

        Assert.Equal(SignInStatus.Ok, (await _signIn.SignInAsync("sam", Password, Address)).Status);

        Assert.StartsWith("pbkdf2-sha256$1000$", _accounts.Get(_userId)!.PasswordHash, StringComparison.Ordinal);
    }

    /// <summary>Review R07: a failure counted while the account is locked keeps the lock; it used to write it away.</summary>
    [Fact]
    public void A_failure_counted_while_locked_keeps_the_lock()
    {
        for (var i = 0; i < 5; i++) _accounts.RecordFailure(_userId, 5, TimeSpan.FromMinutes(15));
        var until = _accounts.Get(_userId)!.LockedUntilUtc;
        Assert.Equal(_kit.Now.AddMinutes(15), until);

        Assert.False(_accounts.RecordFailure(_userId, 5, TimeSpan.FromMinutes(15)));

        Assert.Equal(until, _accounts.Get(_userId)!.LockedUntilUtc);
    }

    /// <summary>
    /// Review R07: the account is judged on its row as it is when the derivation ends. An attempt that started before the
    /// lock was written does not sign in with the right password.
    /// </summary>
    [Fact]
    public async Task An_attempt_that_started_before_the_lock_does_not_sign_in()
    {
        _signIn.BeforeDerivation = _ =>
            _kit.Exec("UPDATE users SET locked_until_utc = $t WHERE id = $u", ("$t", TeamStore.Iso(_kit.Now.AddMinutes(15))), ("$u", _userId));

        var outcome = await _signIn.SignInAsync("sam", Password, Address);

        Assert.Equal(SignInStatus.Failed, outcome.Status);
        Assert.Equal("locked", ReasonOfLast());
        Assert.NotNull(_accounts.Get(_userId)!.LockedUntilUtc);
    }

    /// <summary>
    /// Review R07: no more attempts on one account are tested at once than it has failures left before the lock. With four
    /// failures counted (threshold five) and one attempt in flight, the right password in a second attempt is not tested.
    /// </summary>
    [Fact]
    public async Task Parallel_attempts_on_one_account_are_bounded_by_the_failures_left()
    {
        _kit.Exec("UPDATE users SET failed_count = 4 WHERE id = $u", ("$u", _userId));
        using var inFlight = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = 0;
        _signIn.BeforeDerivation = _ =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0) { inFlight.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
        };

        var held = Task.Run(() => _signIn.SignInAsync("sam", "wrong guess", "10.0.7.1"));
        Assert.True(inFlight.Wait(TimeSpan.FromSeconds(10)));
        var second = await Task.Run(() => _signIn.SignInAsync("sam", Password, "10.0.7.2"));
        release.Set();
        await held;

        Assert.Equal(SignInStatus.Failed, second.Status);
        Assert.NotNull(_accounts.Get(_userId)!.LockedUntilUtc);   // the held wrong guess was the fifth failure
    }

    /// <summary>
    /// Review R22: one address's sign-ins are answered a few at a time, and each is judged against the throttle when its turn
    /// comes, so a burst queued before the address was blocked derives nothing once it is.
    /// </summary>
    [Fact]
    public async Task A_burst_from_one_address_waits_its_turn_and_derives_nothing_once_blocked()
    {
        var throttle = new SignInThrottle(() => _kit.Now, perAddressConcurrency: 1);
        var signIn = new SignInService(_accounts, _hasher, throttle, _audit, new TeamPolicyStore(_kit.Store), () => _kit.Now);
        using var inFlight = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = 0;
        signIn.BeforeDerivation = _ =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0) { inFlight.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
        };

        var held = Task.Run(() => signIn.SignInAsync("nobody", "wrong", Address));
        Assert.True(inFlight.Wait(TimeSpan.FromSeconds(10)));
        var before = _hasher.Derivations;
        var burst = Enumerable.Range(0, 15).Select(i => Task.Run(() => signIn.SignInAsync("nobody" + i, "wrong", Address))).ToArray();
        await Task.Delay(300);
        for (var i = 0; i < 10; i++) throttle.RecordFailure(Address);
        release.Set();
        await held;
        var outcomes = await Task.WhenAll(burst);

        Assert.All(outcomes, o => Assert.Equal(SignInStatus.Throttled, o.Status));
        Assert.Equal(before + 1, _hasher.Derivations);   // only the held attempt's own derivation
    }

    [Fact]
    public async Task The_owner_without_a_password_cannot_sign_in()
    {
        // While Team mode was never on the owner has no password (data-model §1.3).
        Assert.Equal(SignInStatus.Failed, (await _signIn.SignInAsync("owner", "", Address)).Status);
    }
}
