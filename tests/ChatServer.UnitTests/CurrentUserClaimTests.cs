using ChatServer.Modules.Identity;
using ChatServer.Shared.Http;

namespace ChatServer.UnitTests;

public sealed class CurrentUserClaimTests
{
    /// <summary>Social and Rooms read the claim through Shared; Identity writes it. They must never drift apart.</summary>
    [Fact]
    public void Shared_user_id_claim_matches_the_claim_identity_issues()
        => Assert.Equal(SessionAuthentication.UserIdClaim, CurrentUser.UserIdClaim);
}
