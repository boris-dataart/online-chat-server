using ChatServer.Modules.Identity.Application;

namespace ChatServer.UnitTests;

public sealed class IdentityPasswordHasherTests
{
    [Fact]
    public void INV23_hash_is_salted_and_never_contains_the_password()
    {
        var hasher = new PasswordHashing();

        var h1 = hasher.Hash("correct horse battery");
        var h2 = hasher.Hash("correct horse battery");

        Assert.NotEqual(h1, h2);
        Assert.DoesNotContain("correct horse", h1, StringComparison.Ordinal);
        Assert.True(hasher.Verify(h1, "correct horse battery").Valid);
        Assert.False(hasher.Verify(h1, "wrong password").Valid);
    }
}
