using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneControl;

/// <summary>
/// Telefon -> PC isteği. Gövde (ham bayt) HMAC-SHA256 ile imzalanır, imza base64 olarak
/// "X-PC-Signature" başlığında gönderilir. PC yanıtı da aynı anahtarla imzalar.
///
/// v1: cmd/args/delaySec açık metin.
/// v2: cmd/args/delaySec, AES-GCM ile şifrelenmiş "payload" içinde (bkz. <see cref="Crypto"/>).
/// </summary>
public sealed class CommandRequest
{
    public string DeviceId { get; set; } = "";
    /// <summary>Unix zaman damgası (ms). PC saatiyle en fazla 30 sn fark kabul edilir.</summary>
    public long Ts { get; set; }
    /// <summary>Her istekte yeni, en az 16 bayt rastgele değer (base64). Tekrar oynatmayı engeller.</summary>
    public string Nonce { get; set; } = "";

    public int V { get; set; } = 1;
    public string? Iv { get; set; }
    public string? Payload { get; set; }

    public string Cmd { get; set; } = "";
    public int? DelaySec { get; set; }
    public JsonElement? Args { get; set; }
}

/// <summary>v2 şifreli içeriğin açılmış hali.</summary>
public sealed class CommandInner
{
    public string Cmd { get; set; } = "";
    public int? DelaySec { get; set; }
    public JsonElement? Args { get; set; }
    /// <summary>Phone language (tr / en): messages in the reply use it.</summary>
    public string? Lang { get; set; }
}

public sealed class CommandResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    /// <summary>Konsol oturumu kilitli mi? null = bilinmiyor.</summary>
    public bool? Locked { get; set; }
    /// <summary>İstekteki nonce; telefon yanıtı kendi isteğine bağlar.</summary>
    public string? Nonce { get; set; }
    public long Ts { get; set; }
    /// <summary>Komuta özel veri.</summary>
    public object? Data { get; set; }

    public static CommandResponse Fail(string error, string? message = null) =>
        new() { Ok = false, Error = error, Message = message };
}

/// <summary>v2 yanıt zarfı: asıl <see cref="CommandResponse"/> şifreli "payload" içindedir.</summary>
public sealed class EncryptedResponse
{
    public int V { get; set; } = 2;
    public string Nonce { get; set; } = "";
    public long Ts { get; set; }
    public string Iv { get; set; } = "";
    public string Payload { get; set; } = "";
}

/// <summary>Komutu işleyen bağlam: hangi cihaz, hangi yoldan geldi.</summary>
public sealed record CommandContext(Device Device, Transport Transport, string Remote);

public static class Protocol
{
    public const int Version = 2;
    public const string SignatureHeader = "X-PC-Signature";
    public const string CommandPath = "/v1/command";
    public const int MaxBodyBytes = 64 * 1024;

    public static readonly string[] Features =
    [
        "encryption", "tailscale", "bluetooth", "groups", "schedules", "passwords",
        "processes", "installed-apps", "activity", "time-requests", "settings",
        "sites", "users", "alerts", "wake-on-lan", "language", "usb", "usb-keys",
    ];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Sign(byte[] key, byte[] body) =>
        Convert.ToBase64String(HMACSHA256.HashData(key, body));

    public static bool VerifySignature(byte[] key, byte[] body, string? signatureB64)
    {
        if (string.IsNullOrEmpty(signatureB64)) return false;
        byte[] given;
        try { given = Convert.FromBase64String(signatureB64); }
        catch (FormatException) { return false; }
        byte[] expected = HMACSHA256.HashData(key, body);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
