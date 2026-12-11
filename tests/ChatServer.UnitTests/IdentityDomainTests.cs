using ChatServer.Modules.Identity.Domain;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.UnitTests;

public sealed class IdentityDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static string? ValueOf(Result<string> r) => r switch { Ok<string> ok => ok.Value, Fail => null };

    private static string? CodeOf(Result<string> r) => r switch { Fail f => f.Error.Code, Ok<string> => null };

    // --- Registration rules ---------------------------------------------------------------

    [Theory]
    [InlineData("a@b.co")]
    [InlineData("  Alice@Example.COM  ")]
    public void Email_accepts_valid_addresses_and_trims(string raw)
        => Assert.Equal(raw.Trim(), ValueOf(RegistrationRules.Email(raw)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-at-sign")]
    [InlineData("two@@example.com")]
    [InlineData("Alice <a@b.co>")]
    public void Email_rejects_invalid_addresses(string? raw)
        => Assert.Equal("identity.invalid_email", CodeOf(RegistrationRules.Email(raw)));

    [Fact]
    public void Email_rejects_more_than_320_characters()
    {
        var tooLong = new string('a', Limits.MaxEmailLength) + "@example.com";
        Assert.Equal("identity.invalid_email", CodeOf(RegistrationRules.Email(tooLong)));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(32)]
    public void Username_length_boundaries_are_accepted(int length)
        => Assert.NotNull(ValueOf(RegistrationRules.Username(new string('a', length))));

    [Theory]
    [InlineData(2)]
    [InlineData(33)]
    public void Username_length_outside_3_to_32_is_rejected(int length)
        => Assert.Equal("identity.invalid_username", CodeOf(RegistrationRules.Username(new string('a', length))));

    [Theory]
    [InlineData("has space")]
    [InlineData("emoji😀")]
    [InlineData("semi;colon")]
    [InlineData(null)]
    public void Username_rejects_illegal_characters(string? raw)
        => Assert.Equal("identity.invalid_username", CodeOf(RegistrationRules.Username(raw)));

    [Theory]
    [InlineData("a_b.c-d")]
    [InlineData("Alice99")]
    public void Username_allows_letters_digits_and_underscore_dot_dash(string raw)
        => Assert.Equal(raw, ValueOf(RegistrationRules.Username(raw)));

    [Theory]
    [InlineData(8)]
    [InlineData(128)]
    public void Password_length_boundaries_are_accepted(int length)
        => Assert.NotNull(ValueOf(RegistrationRules.Password(new string('p', length))));

    [Theory]
    [InlineData(7)]
    [InlineData(129)]
    public void Password_length_outside_8_to_128_is_rejected(int length)
        => Assert.Equal("identity.invalid_password", CodeOf(RegistrationRules.Password(new string('p', length))));

    [Fact]
    public void Password_is_not_trimmed()
        => Assert.Equal("  pass  word  ", ValueOf(RegistrationRules.Password("  pass  word  ")));

    [Fact]
    public void INV25_a_real_username_can_never_equal_the_tombstone_name()
        => Assert.Equal("identity.invalid_username", CodeOf(RegistrationRules.Username(UserSummary.DeletedUserName)));

    // --- User ---------------------------------------------------------------------------

    [Fact]
    public void Register_normalizes_email_and_username_case_insensitively()
    {
        var a = User.Register("Alice@Example.com", "Alice", "hash", Now);
        var b = User.Register("ALICE@example.COM", "ALICE", "hash", Now);

        Assert.Equal(a.NormalizedEmail, b.NormalizedEmail);
        Assert.Equal(a.NormalizedUsername, b.NormalizedUsername);
        Assert.Equal("Alice", a.Username);
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void INV22_username_is_immutable_it_has_no_public_setter()
    {
        var setter = typeof(User).GetProperty(nameof(User.Username))!.SetMethod!;
        var isInitOnly = setter.ReturnParameter.GetRequiredCustomModifiers()
            .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
        Assert.True(isInitOnly);

        var normalized = typeof(User).GetProperty(nameof(User.NormalizedUsername))!.SetMethod!;
        Assert.Contains(normalized.ReturnParameter.GetRequiredCustomModifiers(), m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
    }

    // --- Session ------------------------------------------------------------------------

    [Fact]
    public void Session_start_truncates_user_agent_and_ip_to_column_sizes()
    {
        var s = Session.Start(Guid.NewGuid(), [1], new string('u', 1000), new string('1', 100), persistent: true, Now, TimeSpan.FromDays(30));

        Assert.Equal(512, s.UserAgent!.Length);
        Assert.Equal(64, s.IpAddress!.Length);
        Assert.Equal(Now.AddDays(30), s.ExpiresAt);
        Assert.Equal(Now, s.LastSeenAt);
        Assert.Null(s.RevokedAt);
    }

    [Fact]
    public void INV26_session_has_absolute_expiry_and_no_idle_timeout()
    {
        var s = Session.Start(Guid.NewGuid(), [1], null, null, persistent: false, Now, TimeSpan.FromDays(30));

        // No activity for 29 days: still active, because there is no inactivity logout.
        Assert.True(s.IsActive(Now.AddDays(29)));
        Assert.False(s.IsActive(Now.AddDays(30)));
    }

    [Fact]
    public void Session_revoke_is_idempotent_and_keeps_first_timestamp()
    {
        var s = Session.Start(Guid.NewGuid(), [1], null, null, persistent: true, Now, TimeSpan.FromDays(30));

        s.Revoke(Now.AddMinutes(1));
        s.Revoke(Now.AddMinutes(9));

        Assert.Equal(Now.AddMinutes(1), s.RevokedAt);
        Assert.False(s.IsActive(Now.AddMinutes(2)));
    }

    // --- Password reset token ---------------------------------------------------------------

    [Fact]
    public void Reset_token_can_be_redeemed_once_before_expiry()
    {
        var t = PasswordResetToken.Issue(Guid.NewGuid(), [1], Now, TimeSpan.FromHours(1));

        Assert.IsType<Ok<Unit>>(t.Redeem(Now.AddMinutes(59)).GetOk());
        var second = t.Redeem(Now.AddMinutes(59));

        Assert.Equal("identity.reset_token_invalid", ErrorCode(second));
    }

    [Fact]
    public void Reset_token_is_rejected_at_and_after_expiry()
    {
        var t = PasswordResetToken.Issue(Guid.NewGuid(), [1], Now, TimeSpan.FromHours(1));

        Assert.Equal("identity.reset_token_invalid", ErrorCode(t.Redeem(Now.AddHours(1))));
        Assert.Null(t.UsedAt);
    }

    // --- Tombstone (INV-25, spec §2.1.5) ----------------------------------------------------------------------

    [Fact]
    public void INV25_tombstone_summary_marks_deleted_author()
    {
        var id = UserId.New();
        var t = UserSummary.Tombstone(id);

        Assert.Equal(id, t.Id);
        Assert.Equal("Deleted user", t.Username);
        Assert.True(t.IsTombstone);
        Assert.False(new UserSummary(id, "alice").IsTombstone);
    }

    private static string? ErrorCode(Result<Unit> r) => r switch { Fail f => f.Error.Code, Ok<Unit> => null };
}

internal static class ResultTestExtensions
{
    public static object? GetOk(this Result<Unit> r) => r switch { Ok<Unit> ok => ok, Fail => null };
}
