using AkmlSql.Engine.Team.Accounts;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Accounts;

/// <summary>
/// Spec 048 (T040, FR-009, research R6): at least the configured length (12 by default, never below 8), at most 128, not
/// containing the username, not on the embedded list of 10,000 common passwords — compared without case — and, on a
/// change, not the current one. No composition rules. Each problem has one fixed text.
/// </summary>
public class PasswordPolicyTests
{
    [Fact]
    public void The_problem_texts_are_fixed()
    {
        Assert.Equal("Use at least 12 characters.", PasswordPolicy.TooShortText(12));
        Assert.Equal("Use at most 128 characters.", PasswordPolicy.TooLongText);
        Assert.Equal("Don't include your username.", PasswordPolicy.ContainsUsernameText);
        Assert.Equal("This password is too common. Choose another one.", PasswordPolicy.TooCommonText);
        Assert.Equal("Choose a password different from the current one.", PasswordPolicy.SameAsCurrentText);
    }

    [Fact]
    public void A_good_password_has_no_problems()
    {
        Assert.Empty(PasswordPolicy.Check("violet tangerine harbor", "alice"));
    }

    [Fact]
    public void The_default_minimum_is_12()
    {
        Assert.Equal(12, PasswordPolicy.DefaultMinLength);
        Assert.Equal(new[] { "Use at least 12 characters." }, PasswordPolicy.Check("elevenchars", "alice"));
        Assert.Empty(PasswordPolicy.Check("twelve chars", "alice"));
    }

    [Theory]
    [InlineData(4, 8)]
    [InlineData(0, 8)]
    [InlineData(8, 8)]
    [InlineData(20, 20)]
    [InlineData(500, 128)]
    public void The_configured_minimum_is_kept_between_8_and_128(int configured, int effective)
    {
        Assert.Equal(effective, PasswordPolicy.EffectiveMinLength(configured));
        Assert.Contains($"Use at least {effective} characters.",
            PasswordPolicy.Check(new string('k', effective - 1) + "", "alice", configured));
    }

    [Fact]
    public void A_huge_password_is_refused_for_its_length_without_searching_the_list()
    {
        // Security review of 866f8008: digits around a letter made the common-list search try lead x trail substrings.
        var huge = new string('1', 200_000) + "a" + new string('2', 200_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var problems = PasswordPolicy.Check(huge, "alice");

        Assert.True(watch.ElapsedMilliseconds < 1000, $"took {watch.ElapsedMilliseconds} ms");
        Assert.Contains("Use at most 128 characters.", problems);
    }

    [Fact]
    public void At_most_128_characters()
    {
        Assert.Empty(PasswordPolicy.Check(new string('q', 128), "alice"));
        Assert.Equal(new[] { "Use at most 128 characters." }, PasswordPolicy.Check(new string('q', 129), "alice"));
    }

    [Theory]
    [InlineData("my alice password")]
    [InlineData("my ALICE password")]
    [InlineData("xxAlIcExxxxxxxxx")]
    public void Containing_the_username_is_refused_whatever_its_case(string password)
    {
        Assert.Contains("Don't include your username.", PasswordPolicy.Check(password, "alice"));
    }

    [Fact]
    public void An_empty_username_is_not_found_in_every_password()
    {
        Assert.Empty(PasswordPolicy.Check("violet tangerine harbor", ""));
    }

    [Theory]
    [InlineData("unbelievable")]
    [InlineData("UNBELIEVABLE")]
    [InlineData("Scandinavian")]
    public void An_entry_of_the_embedded_list_is_refused_whatever_its_case(string password)
    {
        Assert.Equal(new[] { "This password is too common. Choose another one." }, PasswordPolicy.Check(password, "alice"));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("iloveyou")]
    public void Short_common_passwords_are_refused_when_the_minimum_allows_them(string password)
    {
        Assert.Equal(new[] { "This password is too common. Choose another one." }, PasswordPolicy.Check(password, "bob", minLength: 8));
    }

    /// <summary>
    /// UI review 2026-12-03, TM5: only 10 entries of the list reach the default 12 characters, so the list alone refused almost
    /// nothing. An entry with digits or symbols added before or after it is as common as the entry.
    /// </summary>
    [Theory]
    [InlineData("password12345")]
    [InlineData("Password123!")]
    [InlineData("2024!dragon2024")]
    [InlineData("iloveyou1234")]
    [InlineData("!!!qwerty12345")]
    public void An_entry_with_digits_or_symbols_around_it_is_refused(string password)
    {
        Assert.Equal(new[] { "This password is too common. Choose another one." }, PasswordPolicy.Check(password, "alice"));
    }

    [Theory]
    [InlineData("violet harbor 1234")]
    [InlineData("passwordless lamp")]
    [InlineData("2024 dragon boat race")]
    public void A_list_entry_inside_other_words_is_not_refused(string password)
    {
        Assert.Empty(PasswordPolicy.Check(password, "alice"));
    }

    [Fact]
    public void The_embedded_list_holds_the_10000_entries()
    {
        Assert.True(CommonPasswords.Count >= 9_990, $"only {CommonPasswords.Count} entries");
        Assert.True(CommonPasswords.Contains("PASSWORD"));
        Assert.False(CommonPasswords.Contains("violet tangerine harbor"));
    }

    [Fact]
    public void A_change_to_the_current_password_is_refused()
    {
        Assert.Equal(new[] { "Choose a password different from the current one." },
            PasswordPolicy.Check("violet tangerine harbor", "alice", currentPassword: "violet tangerine harbor"));
        Assert.Empty(PasswordPolicy.Check("violet tangerine harbor", "alice", currentPassword: "something else entirely"));
    }

    [Fact]
    public void Several_problems_are_all_reported()
    {
        var problems = PasswordPolicy.Check("alice", "alice");

        Assert.Contains("Use at least 12 characters.", problems);
        Assert.Contains("Don't include your username.", problems);
    }

    [Fact]
    public void Composition_is_not_required()
    {
        Assert.Empty(PasswordPolicy.Check("alllowercaseletters", "bob"));
        Assert.Empty(PasswordPolicy.Check("12345678901234567890", "bob"));
    }
}
