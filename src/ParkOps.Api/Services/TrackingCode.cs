using System.Security.Cryptography;

namespace ParkOps.Api.Services;

/// <summary>Short, unambiguous, unguessable public reference such as <c>PK-7K3M9Q2X</c>.</summary>
public static class TrackingCode
{
    // Crockford base32: no I, L, O, U to avoid misreading.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string New()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        Span<char> chars = stackalloc char[8];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[bytes[i] & 31];
        return "PK-" + new string(chars);
    }
}
