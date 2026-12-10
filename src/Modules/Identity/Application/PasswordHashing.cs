using ChatServer.Modules.Identity.Domain;
using Microsoft.AspNetCore.Identity;

namespace ChatServer.Modules.Identity.Application;

/// <summary>Salted password hashes via ASP.NET Core's <see cref="PasswordHasher{TUser}"/> (INV-23, ADR-0005).</summary>
internal sealed class PasswordHashing
{
    private readonly PasswordHasher<User> _hasher = new();

    // Verified against when the email is unknown, so unknown email and wrong password take similar time.
    private readonly string _dummyHash;

    public PasswordHashing() => _dummyHash = Hash(Guid.NewGuid().ToString("N"));

    public string Hash(string password) => _hasher.HashPassword(null!, password);

    public (bool Valid, bool NeedsRehash) Verify(string hash, string password)
        => _hasher.VerifyHashedPassword(null!, hash, password) switch
        {
            PasswordVerificationResult.Success => (true, false),
            PasswordVerificationResult.SuccessRehashNeeded => (true, true),
            _ => (false, false),
        };

    public void BurnTime(string password) => _ = Verify(_dummyHash, password);
}
