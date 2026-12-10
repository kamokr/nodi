using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Strom;

/// <summary>L1: a password is stored as a hash, whose text names its algorithm and iteration count: <c>pbkdf2-sha256$600000$salt$hash</c>.</summary>
public static class Passwords
{
    /// <summary>For each new hash, as OWASP recommends for PBKDF2 with HMAC-SHA256.</summary>
    internal const int Iterations = 600_000;

    internal const string Lengths = "A password has 15 to 1024 characters.";

    private const string Method = "pbkdf2-sha256";
    private const int SaltLength = 16, HashLength = 32;

    /// <summary>A hash for <see cref="Core.Password"/>, for the program that sets up the server and for a tool that recovers a forgotten password.</summary>
    /// <exception cref="ArgumentException">The password has fewer than 15 or more than 1024 characters.</exception>
    public static Secret Hash(string password) => Hash(password, Iterations);

    internal static Secret Hash(string password, int iterations)
    {
        if (!Fits(password))
            throw new ArgumentException(Lengths, nameof(password));
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        return new Secret($"{Method}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(password, salt, iterations))}");
    }

    /// <summary>Whether a new password has 15 to 1024 characters, counted as Unicode code points.</summary>
    internal static bool Fits(string password) => password.EnumerateRunes().Count() is >= 15 and <= 1024;

    /// <summary>Whether the text is a hash that <see cref="Matches"/> can check.</summary>
    internal static bool IsHash(string? text) => Parse(text, out _, out _, out _);

    /// <summary>Whether the password matches the hash. The time it takes depends only on the hash's iteration count. False if there is no hash.</summary>
    internal static bool Matches(string? hash, string password)
        => Parse(hash, out var iterations, out var salt, out var expected) && CryptographicOperations.FixedTimeEquals(Derive(password, salt, iterations), expected);

    private static bool Parse(string? text, out int iterations, out byte[] salt, out byte[] hash)
    {
        (iterations, salt, hash) = (0, [], []);
        if (text?.Split('$') is not [Method, var count, var salted, var hashed]
            || !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
        {
            return false;
        }
        try
        {
            (salt, hash) = (Convert.FromBase64String(salted), Convert.FromBase64String(hashed));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] Derive(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashLength);
}
