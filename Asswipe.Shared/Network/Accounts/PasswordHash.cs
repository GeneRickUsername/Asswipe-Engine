using System.Security.Cryptography;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>Salted PBKDF2-SHA256, stored as <c>iterations.salt.hash</c>. Slow on purpose: don't call it on a tick thread.</summary>
public static class PasswordHash
{
    private const int Iterations = 600_000, SaltSize = 16, HashSize = 32;

    public static string Create(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    /// <summary>A null <paramref name="stored"/> (no such user) takes as long as a wrong password, and fails.</summary>
    public static bool Verify(string password, string? stored)
    {
        var parts = stored?.Split('.');
        bool real = parts is { Length: 3 };
        int iterations = real ? int.Parse(parts![0]) : Iterations;
        byte[] salt = real ? Convert.FromBase64String(parts![1]) : new byte[SaltSize];
        byte[] expected = real ? Convert.FromBase64String(parts![2]) : new byte[HashSize];
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected) && real;
    }
}
