using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatServer.Modules.Identity.Application;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>Identity slice: registration, sessions, password reset, account deletion (INV-20..28, INV-52).</summary>
public sealed partial class IdentityApiTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Registration -----------------------------------------------------------------------

    [Fact]
    public async Task Register_creates_user_with_201()
    {
        var (email, name) = NewIdentity();
        using var response = await Post("/api/identity/register", new { email, username = name, password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(name, body.GetProperty("username").GetString());
    }

    [Fact]
    public async Task INV20_duplicate_email_differing_in_case_is_conflict()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var response = await Post("/api/identity/register",
            new { email = email.ToUpperInvariant(), username = name + "x", password = Password });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("identity.email_taken", await ProblemCode(response));
    }

    [Fact]
    public async Task INV21_duplicate_username_differing_in_case_is_conflict()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var response = await Post("/api/identity/register",
            new { email = "other-" + email, username = name.ToUpperInvariant(), password = Password });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("identity.username_taken", await ProblemCode(response));
    }

    [Fact]
    public async Task INV20_INV21_concurrent_registrations_leave_exactly_one_winner()
    {
        var (email, name) = NewIdentity();
        var tasks = Enumerable.Range(0, 6).Select(_ => Post("/api/identity/register", new { email, username = name, password = Password }));
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE normalized_email = upper($1)", email));
    }

    [Theory]
    [InlineData("not-an-email", "validuser", Password)]
    [InlineData("ok@example.test", "x", Password)]
    [InlineData("ok@example.test", "validuser", "short")]
    public async Task Register_rejects_invalid_input_with_400(string email, string username, string password)
    {
        using var response = await Post("/api/identity/register", new { email, username, password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task INV23_password_is_stored_only_as_hash()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        var stored = await fx.ScalarAsync<string>("SELECT password_hash FROM identity.users WHERE normalized_username = upper($1)", name);

        Assert.NotNull(stored);
        Assert.NotEqual(Password, stored);
        Assert.DoesNotContain(Password, stored, StringComparison.Ordinal);
    }

    // --- Sign-in ------------------------------------------------------------------------------

    [Fact]
    public async Task SignIn_sets_httponly_cookie_and_stores_only_sha256_hash_with_ua_and_ip()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var response = await SignInRaw(email, Password, keep: false, userAgent: "TestBrowser/1.0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var setCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);

        var token = CookieValue(setCookie);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        var row = await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id " +
            "WHERE u.normalized_username = upper($1) AND s.token_hash = $2 AND s.user_agent = 'TestBrowser/1.0' AND s.ip_address IS NOT NULL",
            name, hash);
        Assert.Equal(1L, row);
    }

    [Fact]
    public async Task SignIn_with_wrong_password_and_unknown_email_look_identical()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var wrongPassword = await SignInRaw(email, "wrong-password-1", keep: false);
        using var unknownEmail = await SignInRaw("nobody-" + email, Password, keep: false);

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal("identity.invalid_credentials", await ProblemCode(wrongPassword));
        Assert.Equal("identity.invalid_credentials", await ProblemCode(unknownEmail));
    }

    [Fact]
    public async Task SignIn_email_is_case_insensitive()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var response = await SignInRaw(email.ToUpperInvariant(), Password, keep: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task INV27_keep_signed_in_sets_persistent_cookie_otherwise_session_cookie()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        using var persistent = await SignInRaw(email, Password, keep: true);
        using var ephemeral = await SignInRaw(email, Password, keep: false);

        var p = persistent.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        var e = ephemeral.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
        Assert.Matches("(?i)expires=|max-age=", p);
        Assert.DoesNotMatch("(?i)expires=|max-age=", e);
        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id WHERE u.normalized_username = upper($1) AND s.is_persistent", name));
    }

    [Fact]
    public async Task Me_requires_a_session_and_returns_the_account()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);

        using var anonymous = await Get("/api/identity/me", token: null);
        using var authed = await Get("/api/identity/me", token);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, authed.StatusCode);
        var body = await authed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(name, body.GetProperty("username").GetString());
        Assert.Equal(email, body.GetProperty("email").GetString());
    }

    // --- Sign-out and sessions ---------------------------------------------------------------

    [Fact]
    public async Task INV24_sign_out_revokes_only_current_session()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var tokenA = await SignInAsync(email);
        var tokenB = await SignInAsync(email);

        using var signOut = await Send(HttpMethod.Post, "/api/identity/sign-out", tokenA, requestedWith: "chat-web");
        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);

        using var a = await Get("/api/identity/me", tokenA);
        using var b = await Get("/api/identity/me", tokenB);
        Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
        Assert.Equal(HttpStatusCode.OK, b.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("XMLHttpRequest")]
    [InlineData("Chat-Web")]
    [InlineData("chat-web, chat-web")]
    public async Task INV24_sign_out_without_the_custom_header_is_refused_and_the_session_stays_valid(string? requestedWith)
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);

        using var signOut = await Send(HttpMethod.Post, "/api/identity/sign-out", token, requestedWith: requestedWith);

        Assert.Equal(HttpStatusCode.BadRequest, signOut.StatusCode);
        Assert.Equal("identity.sign_out_header_required", await ProblemCode(signOut));
        Assert.False(signOut.Headers.Contains("Set-Cookie"), "a refused sign-out must not clear the cookie");
        using var me = await Get("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id WHERE u.normalized_email = upper($1) AND s.revoked_at IS NOT NULL", email));
    }

    [Fact]
    public async Task INV24_sign_out_with_the_header_sent_twice_is_refused()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);

        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-out", UriKind.Relative));
        request.Headers.Add("Cookie", $"chat_session={token}");
        request.Headers.TryAddWithoutValidation("X-Requested-With", ["chat-web", "chat-web"]);
        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var me = await Get("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task INV24_a_cross_site_form_post_cannot_sign_the_user_out()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);

        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-out", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([]),
        };
        request.Headers.Add("Cookie", $"chat_session={token}");
        request.Headers.TryAddWithoutValidation("Origin", "http://localhost:9999");
        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var me = await Get("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task INV24_sign_out_without_the_header_and_without_a_session_is_not_signed_in()
    {
        using var response = await Send(HttpMethod.Post, "/api/identity/sign-out", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task INV28_sessions_list_shows_browser_and_ip_and_marks_current()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var tokenA = await SignInAsync(email, userAgent: "Firefox/200");
        _ = await SignInAsync(email, userAgent: "Chrome/300");

        using var response = await Get("/api/identity/sessions", tokenA);
        var list = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(2, list.GetArrayLength());
        var agents = list.EnumerateArray().Select(s => s.GetProperty("userAgent").GetString()).Order().ToArray();
        Assert.Equal(["Chrome/300", "Firefox/200"], agents);
        Assert.All(list.EnumerateArray(), s => Assert.False(string.IsNullOrEmpty(s.GetProperty("ipAddress").GetString())));
        var current = list.EnumerateArray().Single(s => s.GetProperty("isCurrent").GetBoolean());
        Assert.Equal("Firefox/200", current.GetProperty("userAgent").GetString());
    }

    [Fact]
    public async Task INV28_revoking_a_selected_session_invalidates_it_and_hides_it_from_the_list()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var tokenA = await SignInAsync(email, userAgent: "KeepMe/1");
        var tokenB = await SignInAsync(email, userAgent: "KillMe/1");
        var victim = await SessionIdByAgent(name, "KillMe/1");

        using var revoke = await Send(HttpMethod.Delete, $"/api/identity/sessions/{victim}", tokenA);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);

        using var dead = await Get("/api/identity/me", tokenB);
        Assert.Equal(HttpStatusCode.Unauthorized, dead.StatusCode);
        using var list = await Get("/api/identity/sessions", tokenA);
        var json = await list.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(1, json.GetArrayLength());
    }

    [Fact]
    public async Task INV52_revoking_another_users_or_unknown_session_is_404_and_changes_nothing()
    {
        var (emailA, nameA) = NewIdentity();
        var (emailB, nameB) = NewIdentity();
        await RegisterAsync(emailA, nameA);
        await RegisterAsync(emailB, nameB);
        var tokenA = await SignInAsync(emailA);
        var tokenB = await SignInAsync(emailB, userAgent: "Victim/1");
        var victim = await SessionIdByAgent(nameB, "Victim/1");

        using var other = await Send(HttpMethod.Delete, $"/api/identity/sessions/{victim}", tokenA);
        using var unknown = await Send(HttpMethod.Delete, $"/api/identity/sessions/{Guid.NewGuid()}", tokenA);

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var stillValid = await Get("/api/identity/me", tokenB);
        Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
    }

    [Fact]
    public async Task INV26_an_old_but_unexpired_session_stays_valid_without_activity()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);
        await fx.ExecuteAsync(
            "UPDATE identity.sessions SET created_at = now() - interval '20 days', last_seen_at = now() - interval '20 days' " +
            "WHERE user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))", name);

        using var response = await Get("/api/identity/me", token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Expired_session_is_rejected()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);
        await fx.ExecuteAsync(
            "UPDATE identity.sessions SET expires_at = now() - interval '1 second' " +
            "WHERE user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))", name);

        using var response = await Get("/api/identity/me", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task INV26_activity_updates_last_seen_but_never_extends_the_absolute_expiry()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);
        const string where = "user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))";
        // Created before it was last seen, so the session counts as used and only the 5-minute granularity decides the write.
        await fx.ExecuteAsync($"UPDATE identity.sessions SET created_at = now() - interval '2 hours', last_seen_at = now() - interval '1 hour' WHERE {where}", name);
        var expiresBefore = await fx.ScalarAsync<string>($"SELECT expires_at::text FROM identity.sessions WHERE {where}", name);

        using var response = await Get("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(expiresBefore, await fx.ScalarAsync<string>($"SELECT expires_at::text FROM identity.sessions WHERE {where}", name));
        Assert.True(await fx.ScalarAsync<bool>($"SELECT last_seen_at > now() - interval '1 minute' FROM identity.sessions WHERE {where}", name));
    }

    [Fact]
    public async Task INV26_a_used_session_is_not_rewritten_within_the_granularity_window()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);
        const string where = "user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))";
        await fx.ExecuteAsync($"UPDATE identity.sessions SET created_at = now() - interval '2 hours', last_seen_at = now() - interval '1 minute' WHERE {where}", name);
        var before = await fx.ScalarAsync<string>($"SELECT last_seen_at::text FROM identity.sessions WHERE {where}", name);

        using var response = await Get("/api/identity/me", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(before, await fx.ScalarAsync<string>($"SELECT last_seen_at::text FROM identity.sessions WHERE {where}", name));
    }

    [Fact]
    public async Task INV28_expired_sessions_are_not_listed()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var live = await SignInAsync(email, userAgent: "Live/1");
        _ = await SignInAsync(email, userAgent: "Stale/1");
        await fx.ExecuteAsync("UPDATE identity.sessions SET expires_at = now() - interval '1 second' WHERE user_agent = 'Stale/1' AND user_id = (SELECT id FROM identity.users WHERE normalized_username = upper($1))", name);

        using var response = await Get("/api/identity/sessions", live);
        var list = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal("Live/1", list[0].GetProperty("userAgent").GetString());
    }

    [Fact]
    public async Task Oversized_passwords_are_rejected_by_validation_before_any_hashing()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var huge = new string('p', 1_000_000);

        using var signIn = await SignInRaw(email, huge, keep: false);
        var token = await SignInAsync(email);
        using var delete = await Send(HttpMethod.Delete, "/api/identity/account", token, new { password = huge });

        Assert.Equal(HttpStatusCode.BadRequest, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE normalized_username = upper($1)", name));
    }

    [Fact]
    public async Task Concurrent_confirmations_of_one_reset_token_succeed_exactly_once()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        (await Post("/api/identity/password-reset/request", new { email })).Dispose();
        var token = await ResetTokenSentToAsync(email);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(i => Post("/api/identity/password-reset/confirm", new { token, newPassword = $"Reset-pass-{i}-xyz" })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.NoContent), r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
    }

    [Fact]
    public async Task Concurrent_reset_requests_leave_exactly_one_live_token()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Post("/api/identity/password-reset/request", new { email })));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.password_reset_tokens t JOIN identity.users u ON u.id = t.user_id " +
            "WHERE u.normalized_username = upper($1) AND t.used_at IS NULL", name));
    }

    // --- Password change and reset ------------------------------------------------------------

    [Fact]
    public async Task INV24_password_change_leaves_every_session_valid()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var current = await SignInAsync(email);
        var other = await SignInAsync(email);

        using var wrong = await Send(HttpMethod.Post, "/api/identity/password/change", current,
            new { currentPassword = "not-the-password", newPassword = "Brand-new-pass1" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        using var ok = await Send(HttpMethod.Post, "/api/identity/password/change", current,
            new { currentPassword = Password, newPassword = "Brand-new-pass1" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        // Spec §2.2.4: other sessions stay valid until explicitly logged out or expired.
        using var currentStillValid = await Get("/api/identity/me", current);
        using var otherStillValid = await Get("/api/identity/me", other);
        Assert.Equal(HttpStatusCode.OK, currentStillValid.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherStillValid.StatusCode);
        using var signInNew = await SignInRaw(email, "Brand-new-pass1", keep: false);
        Assert.Equal(HttpStatusCode.OK, signInNew.StatusCode);
    }

    [Fact]
    public async Task INV24_password_reset_round_trip_leaves_existing_sessions_valid()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var oldSession = await SignInAsync(email);

        using var request = await Post("/api/identity/password-reset/request", new { email });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var token = await ResetTokenSentToAsync(email);

        using var confirm = await Post("/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" });
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        using var oldPassword = await SignInRaw(email, Password, keep: false);
        using var newPassword = await SignInRaw(email, "Reset-pass-123", keep: false);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);

        // Spec §2.2.4: a reset does not end sessions; only sign-out, revocation or expiry does.
        using var stillValid = await Get("/api/identity/me", oldSession);
        Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
    }

    [Fact]
    public async Task Password_reset_token_cannot_be_reused()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        (await Post("/api/identity/password-reset/request", new { email })).Dispose();
        var token = await ResetTokenSentToAsync(email);

        (await Post("/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" })).Dispose();
        using var again = await Post("/api/identity/password-reset/confirm", new { token, newPassword = "Another-pass-456" });

        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("identity.reset_token_invalid", await ProblemCode(again));
    }

    [Fact]
    public async Task Password_reset_token_that_expired_is_rejected_and_only_a_hash_is_stored()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        (await Post("/api/identity/password-reset/request", new { email })).Dispose();
        var token = await ResetTokenSentToAsync(email);

        var plainStored = await fx.ScalarAsync<long>("SELECT count(*) FROM identity.password_reset_tokens WHERE token_hash = $1", System.Text.Encoding.UTF8.GetBytes(token));
        Assert.Equal(0L, plainStored);

        await fx.ExecuteAsync("UPDATE identity.password_reset_tokens SET expires_at = now() - interval '1 second'");
        using var response = await Post("/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Password_reset_request_for_unknown_email_is_202_and_sends_nothing()
    {
        var email = $"ghost-{Guid.NewGuid():N}@example.test";

        using var response = await Post("/api/identity/password-reset/request", new { email });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await fx.Factory.Services.DrainAsync();
        Assert.DoesNotContain(Outbox().Messages, m => m.To == email);
    }

    [Fact]
    public async Task A_new_reset_request_invalidates_the_previous_token()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        (await Post("/api/identity/password-reset/request", new { email })).Dispose();
        var first = await ResetTokenSentToAsync(email);
        (await Post("/api/identity/password-reset/request", new { email })).Dispose();

        using var response = await Post("/api/identity/password-reset/confirm", new { token = first, newPassword = "Reset-pass-123" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // --- Account deletion ---------------------------------------------------------------------

    [Fact]
    public async Task Delete_account_requires_the_current_password()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);

        using var response = await Send(HttpMethod.Delete, "/api/identity/account", token, new { password = "wrong-password-1" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE normalized_username = upper($1)", name));
    }

    [Fact]
    public async Task INV25_INV70_delete_account_removes_user_sessions_owned_rooms_and_other_memberships()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var tokenA = await SignInAsync(email);
        var tokenB = await SignInAsync(email);
        var userId = await fx.ScalarAsync<Guid>("SELECT id FROM identity.users WHERE normalized_username = upper($1)", name);
        var otherOwner = Guid.CreateVersion7();

        var ownedRoom = await SeedRoomAsync(owner: userId);
        var ownedConversation = await SeedRoomConversationAsync(ownedRoom);
        await fx.ExecuteAsync("INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'in owned room', now())", ownedConversation, userId);
        var foreignRoom = await SeedRoomAsync(owner: otherOwner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", foreignRoom, userId);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_invitations (id, room_id, invitee_id, inviter_id, created_at) VALUES ($1, $2, $3, $4, now())",
            Guid.CreateVersion7(), foreignRoom, userId, otherOwner);

        using var response = await Send(HttpMethod.Delete, "/api/identity/account", tokenA, new { password = Password });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE id = $1", userId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = $1", userId));
        using var a = await Get("/api/identity/me", tokenA);
        using var b = await Get("/api/identity/me", tokenB);
        Assert.Equal(HttpStatusCode.Unauthorized, a.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, b.StatusCode);

        // Owned room: gone with its messages (INV-70).
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", ownedRoom));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", ownedConversation));
        // Someone else's room: still there, membership and invitations removed.
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", foreignRoom));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE user_id = $1", userId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_invitations WHERE invitee_id = $1", userId));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", foreignRoom, otherOwner));
    }

    [Fact]
    public async Task INV25_delete_account_keeps_authored_messages_in_other_rooms_and_dms_and_drops_social_links()
    {
        var (email, name) = NewIdentity();
        await RegisterAsync(email, name);
        var token = await SignInAsync(email);
        var userId = await fx.ScalarAsync<Guid>("SELECT id FROM identity.users WHERE normalized_username = upper($1)", name);
        var friend = Guid.CreateVersion7();

        var foreignRoom = await SeedRoomAsync(owner: Guid.CreateVersion7());
        var roomConversation = await SeedRoomConversationAsync(foreignRoom);
        await fx.ExecuteAsync("INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'room hello', now())", roomConversation, userId);

        var (low, high) = userId.CompareTo(friend) < 0 ? (userId, friend) : (friend, userId);
        var dm = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO messaging.conversations (id, kind, direct_user_low_id, direct_user_high_id, created_at) VALUES ($1, 2, $2, $3, now())", dm, low, high);
        await fx.ExecuteAsync("INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'dm hello', now())", dm, userId);
        await fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);
        await fx.ExecuteAsync("INSERT INTO social.friend_requests (id, from_user_id, to_user_id, created_at) VALUES ($1, $2, $3, now())", Guid.CreateVersion7(), userId, Guid.CreateVersion7());

        using var response = await Send(HttpMethod.Delete, "/api/identity/account", token, new { password = Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE author_id = $1 AND text = 'room hello'", userId));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE author_id = $1 AND text = 'dm hello'", userId));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", dm));

        // The directory no longer knows the author, so consumers render the tombstone.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<ChatServer.Shared.Contracts.IUserDirectory>();
        Assert.Null(await directory.FindByIdAsync(new ChatServer.Shared.Primitives.UserId(userId), Ct));

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1", userId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM social.friend_requests WHERE from_user_id = $1 OR to_user_id = $1", userId));
    }

    // --- helpers -----------------------------------------------------------------------------------

    private static (string Email, string Name) NewIdentity()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        return ($"user-{id}@example.test", "user" + id);
    }

    private DevEmailOutbox Outbox() => fx.Factory.Services.GetRequiredService<DevEmailOutbox>();

    /// <summary>The request only enqueues the mail (INV-99), so deliver what is due before reading the in-memory outbox.</summary>
    private async Task<string> ResetTokenSentToAsync(string email)
    {
        await fx.Factory.Services.DrainAsync();
        var message = Outbox().Messages.Last(m => m.To == email);
        var match = ResetTokenPattern().Match(message.Body);
        Assert.True(match.Success, "reset email carries a token");
        return match.Groups[1].Value;
    }

    [GeneratedRegex("token=([A-Za-z0-9_-]+)")]
    private static partial Regex ResetTokenPattern();

    private async Task RegisterAsync(string email, string username)
    {
        using var response = await Post("/api/identity/register", new { email, username, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<string> SignInAsync(string email, string? userAgent = null)
    {
        using var response = await SignInRaw(email, Password, keep: true, userAgent);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return CookieValue(response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal)));
    }

    private Task<HttpResponseMessage> SignInRaw(string email, string password, bool keep, string? userAgent = null)
        => Send(HttpMethod.Post, "/api/identity/sign-in", token: null, new { email, password, keepSignedIn = keep }, userAgent);

    private static string CookieValue(string setCookie)
        => setCookie.Split(';')[0]["chat_session=".Length..];

    private Task<HttpResponseMessage> Post(string path, object body) => Send(HttpMethod.Post, path, token: null, body);

    private Task<HttpResponseMessage> Get(string path, string? token) => Send(HttpMethod.Get, path, token);

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string? token, object? body = null, string? userAgent = null, string? requestedWith = null)
    {
        using var client = fx.Factory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (requestedWith is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Requested-With", requestedWith);
        }

        if (token is not null)
        {
            request.Headers.Add("Cookie", $"chat_session={token}");
        }

        if (userAgent is not null)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private async Task<Guid> SessionIdByAgent(string username, string agent)
        => await fx.ScalarAsync<Guid>(
            "SELECT s.id FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id WHERE u.normalized_username = upper($1) AND s.user_agent = $2",
            username, agent);

    private async Task<Guid> SeedRoomAsync(Guid owner)
    {
        var id = Guid.CreateVersion7();
        var name = "room-" + id.ToString("N");
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            id, name, owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", id, owner);
        return id;
    }

    private async Task<Guid> SeedRoomConversationAsync(Guid roomId)
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", id, roomId);
        return id;
    }
}
