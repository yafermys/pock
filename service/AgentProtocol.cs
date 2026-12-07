using System.Text.Json;

namespace PhoneControl;

/// <summary>
/// Servis ile kullanıcı oturumu ajanı arasındaki mesaj (named pipe, satır başına bir JSON).
///
/// Ajan → servis: hello, password {id,password}, cancel {id}, time-request {target,minutes,note},
///                 status-request, ble-request {id,body}
/// Servis → ajan: notify {title,message}, prompt {id,title,app}, prompt-result {id,ok,message,attemptsLeft,close},
///                 prompt-close {id}, status {data}, ble-response {id,body}
/// </summary>
public sealed class AgentMessage
{
    public const string PipeName = "PhoneControlAgent";

    public string Type { get; set; } = "";
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Message { get; set; }
    public string? App { get; set; }
    public string? Password { get; set; }
    public string? Target { get; set; }
    public string? Note { get; set; }
    public string? Body { get; set; }
    public int? Minutes { get; set; }
    public int? AttemptsLeft { get; set; }
    public bool? Ok { get; set; }
    public bool? Close { get; set; }
    public JsonElement? Data { get; set; }
    /// <summary>Kapı ekranı: neden, QR içeriği, şifre alanı gösterilsin mi.</summary>
    public string? Reason { get; set; }
    public string? Qr { get; set; }
    public bool? HasPassword { get; set; }
    /// <summary>Kilitleme modu (input / suspend / close).</summary>
    public string? Mode { get; set; }
    /// <summary>Tema: system / light / dark.</summary>
    public string? Theme { get; set; }
    /// <summary>Language: system / tr / en.</summary>
    public string? Language { get; set; }

    public string ToLine() => JsonSerializer.Serialize(this, Protocol.Json);

    public static AgentMessage? FromLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.Length > 16 * 1024 * 1024) return null;
        try { return JsonSerializer.Deserialize<AgentMessage>(line, Protocol.Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Bilgisayarda gösterilen kalan süreler (pencere ve widget).</summary>
/// <param name="ScreenUsedSec">Bugün toplam kullanım.</param>
/// <param name="ScreenRemainingSec">Günlük toplam sınırdan kalan (sınır yoksa null).</param>
/// <param name="HoursEnd">Kullanım saati bitişi (yerel saat "21:00"), saat sınırı yoksa null.</param>
/// <param name="HoursRemainingSec">Kullanım saatinin bitmesine kalan.</param>
public sealed record AgentStatus(double ScreenUsedSec, double? ScreenRemainingSec, string? HoursEnd, double? HoursRemainingSec,
    List<AgentTarget> Targets);

/// <param name="Kind">group / app.</param>
public sealed record AgentTarget(string Id, string Name, string Kind, double UsedSec, double? LimitSec, double? RemainingSec,
    string? BlockReason);
