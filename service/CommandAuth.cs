using System.Collections.Concurrent;

namespace PhoneControl;

public enum AuthResult { Ok, UnknownDevice, BadSignature, Expired, Replay, BadNonce }

/// <summary>
/// Imza, zaman penceresi ve nonce dogrulamasi. Hatali imza denemeleri IP basina sayilir;
/// 5 dakikada 5 hata olursa o IP 15 dakika engellenir.
/// </summary>
public sealed class CommandAuth
{
    private const long WindowMs = 30_000;
    private const long NonceTtlMs = 2 * WindowMs;
    private const int MaxFailures = 5;
    private const long FailureWindowMs = 5 * 60_000;
    private const long LockoutMs = 15 * 60_000;

    private readonly DeviceStore _store;
    private readonly ConcurrentDictionary<string, long> _nonces = new();
    private readonly ConcurrentDictionary<string, FailureState> _failures = new();

    private sealed class FailureState
    {
        public int Count;
        public long FirstMs;
        public long LockedUntilMs;
    }

    public CommandAuth(DeviceStore store) => _store = store;

    public bool IsLockedOut(string ip) =>
        _failures.TryGetValue(ip, out var f) && Volatile.Read(ref f.LockedUntilMs) > Protocol.NowMs();

    public AuthResult Verify(CommandRequest req, byte[] body, string? signature, string ip,
                             out Device? device, out byte[]? key)
    {
        key = null;
        device = _store.Find(req.DeviceId);
        if (device is null)
        {
            RecordFailure(ip);
            return AuthResult.UnknownDevice;
        }

        key = _store.GetKey(device);
        if (!Protocol.VerifySignature(key, body, signature))
        {
            key = null;
            RecordFailure(ip);
            return AuthResult.BadSignature;
        }

        // Imza gecerli: istek gercekten bu cihazdan. Saat kaymasi saldiri sayilmaz.
        long now = Protocol.NowMs();
        if (Math.Abs(now - req.Ts) > WindowMs) return AuthResult.Expired;

        if (!IsValidNonce(req.Nonce)) return AuthResult.BadNonce;

        PurgeNonces(now);
        if (!_nonces.TryAdd(device.Id + ":" + req.Nonce, now + NonceTtlMs)) return AuthResult.Replay;

        _failures.TryRemove(ip, out _);
        return AuthResult.Ok;
    }

    private static bool IsValidNonce(string nonce)
    {
        if (string.IsNullOrEmpty(nonce) || nonce.Length > 128) return false;
        Span<byte> buf = stackalloc byte[96];
        return Convert.TryFromBase64String(nonce, buf, out int n) && n >= 16;
    }

    private void PurgeNonces(long now)
    {
        foreach (var kv in _nonces)
            if (kv.Value < now) _nonces.TryRemove(kv.Key, out _);
    }

    private void RecordFailure(string ip)
    {
        long now = Protocol.NowMs();
        var state = _failures.GetOrAdd(ip, _ => new FailureState { FirstMs = now });
        lock (state)
        {
            if (now - state.FirstMs > FailureWindowMs)
            {
                state.Count = 0;
                state.FirstMs = now;
            }
            state.Count++;
            if (state.Count >= MaxFailures)
            {
                Volatile.Write(ref state.LockedUntilMs, now + LockoutMs);
                state.Count = 0;
                state.FirstMs = now;
            }
        }
    }
}
