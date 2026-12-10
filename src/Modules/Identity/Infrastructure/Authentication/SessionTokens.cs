using System.Security.Cryptography;
using System.Text;

namespace ChatServer.Modules.Identity.Infrastructure.Authentication;

/// <summary>Opaque session tokens: 256 random bits, base64url in the cookie, SHA-256 in the database (ADR-0005).</summary>
internal static class SessionTokens
{
    public static string Generate() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
