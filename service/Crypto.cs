using System.Security.Cryptography;
using System.Text;

namespace PhoneControl;

/// <summary>
/// Protokol v2 içerik şifrelemesi ve PIN özetleme.
///
/// Şifreleme anahtarı, eşleşme anahtarından HKDF-SHA256 ile türetilir (HMAC anahtarı aynı kalır).
/// İçerik AES-256-GCM ile şifrelenir; isteğin nonce'u ek doğrulanan veri (AAD) olarak bağlanır,
/// böylece şifreli içerik başka bir isteğe taşınamaz.
/// </summary>
public static class Crypto
{
    private static readonly byte[] EncInfo = "pc-kontrol enc v1"u8.ToArray();
    private const int TagSize = 16;

    public static byte[] DeriveEncKey(byte[] pairingKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, pairingKey, 32, salt: Array.Empty<byte>(), info: EncInfo);

    /// <returns>(iv, şifreli metin + etiket), ikisi de base64.</returns>
    public static (string Iv, string Payload) Encrypt(byte[] encKey, byte[] plain, string aad)
    {
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] output = new byte[plain.Length + TagSize];
        using var gcm = new AesGcm(encKey, TagSize);
        gcm.Encrypt(iv, plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length), Encoding.UTF8.GetBytes(aad));
        return (Convert.ToBase64String(iv), Convert.ToBase64String(output));
    }

    /// <returns>Açık metin veya doğrulama başarısızsa null.</returns>
    public static byte[]? Decrypt(byte[] encKey, string? ivB64, string? payloadB64, string aad)
    {
        if (string.IsNullOrEmpty(ivB64) || string.IsNullOrEmpty(payloadB64)) return null;
        try
        {
            byte[] iv = Convert.FromBase64String(ivB64);
            byte[] input = Convert.FromBase64String(payloadB64);
            if (iv.Length != 12 || input.Length < TagSize) return null;
            byte[] plain = new byte[input.Length - TagSize];
            using var gcm = new AesGcm(encKey, TagSize);
            gcm.Decrypt(iv, input.AsSpan(0, plain.Length), input.AsSpan(plain.Length), plain, Encoding.UTF8.GetBytes(aad));
            return plain;
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>PBKDF2-SHA256 ile özetlenmiş PIN / şifre. Düz metin hiçbir yerde saklanmaz.</summary>
public sealed class PasswordHash
{
    public const int DefaultIterations = 200_000;

    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Iterations { get; set; } = DefaultIterations;

    public static PasswordHash Create(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, DefaultIterations, HashAlgorithmName.SHA256, 32);
        return new PasswordHash { Salt = Convert.ToBase64String(salt), Hash = Convert.ToBase64String(hash) };
    }

    public bool Verify(string password)
    {
        try
        {
            byte[] salt = Convert.FromBase64String(Salt);
            byte[] expected = Convert.FromBase64String(Hash);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
