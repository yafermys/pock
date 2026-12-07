using System.Text;
using System.Text.Json;

namespace PhoneControl;

public sealed record ProcessResult(int Status, byte[] Body, string? Signature);

/// <summary>
/// İmzalı (ve v2'de şifreli) bir isteği işler. HTTP ve Bluetooth aynı yolu kullanır.
/// </summary>
public sealed class CommandProcessor
{
    private readonly CommandAuth _auth;
    private readonly Actions _actions;
    private readonly ActivityLog _activity;
    private readonly ILogger<CommandProcessor> _log;

    public CommandProcessor(CommandAuth auth, Actions actions, ActivityLog activity, ILogger<CommandProcessor> log)
    {
        _auth = auth;
        _actions = actions;
        _activity = activity;
        _log = log;
    }

    public async Task<ProcessResult> ProcessAsync(byte[] body, string? signature, Transport transport, string remote)
    {
        if (_auth.IsLockedOut(remote))
            return Plain(429, CommandResponse.Fail("locked-out", L.T("Çok fazla hatalı deneme.", "Too many failed attempts.")));
        if (body.Length > Protocol.MaxBodyBytes)
            return Plain(413, CommandResponse.Fail("too-large"));

        CommandRequest? req = null;
        try { req = JsonSerializer.Deserialize<CommandRequest>(body, Protocol.Json); }
        catch (JsonException) { }
        if (req is null) return Plain(400, CommandResponse.Fail("bad-request"));

        var auth = _auth.Verify(req, body, signature, remote, out Device? device, out byte[]? key);
        if (auth != AuthResult.Ok || device is null || key is null)
        {
            _log.LogWarning("Rejected: {Result} {Transport} {Remote} device={Device}", auth, transport, remote, req.DeviceId);
            return Plain(401, CommandResponse.Fail(auth switch
            {
                AuthResult.Expired => "expired",
                AuthResult.Replay => "replay",
                AuthResult.BadNonce => "bad-nonce",
                _ => "unauthorized",
            }));
        }

        byte[]? encKey = null;
        string? lang = null;
        if (req.V >= 2)
        {
            encKey = Crypto.DeriveEncKey(key);
            byte[]? plain = Crypto.Decrypt(encKey, req.Iv, req.Payload, req.Nonce);
            CommandInner? inner = null;
            if (plain is not null)
            {
                try { inner = JsonSerializer.Deserialize<CommandInner>(plain, Protocol.Json); }
                catch (JsonException) { }
            }
            if (inner is null) return Plain(400, CommandResponse.Fail("bad-payload"));
            req.Cmd = inner.Cmd;
            req.DelaySec = inner.DelaySec;
            req.Args = inner.Args;
            lang = inner.Lang;
        }
        using var language = L.Use(lang);

        var ctx = new CommandContext(device, transport, remote);
        _log.LogInformation("Command {Cmd} from {Name} via {Transport} {Remote}", req.Cmd, device.Name, transport, remote);
        CommandResponse response = await _actions.ExecuteAsync(req, ctx);
        response.Nonce = req.Nonce;
        response.Ts = Protocol.NowMs();
        if (!response.Ok) _log.LogInformation("Result {Cmd}: {Error}", req.Cmd, response.Error);
        if (IsNotable(req.Cmd))
            _activity.Add("remote-command", $"{device.Name}: {req.Cmd}{(response.Ok ? "" : $" ({response.Error})")}", transport.ToString());

        byte[] responseBody;
        if (encKey is not null)
        {
            var (iv, payload) = Crypto.Encrypt(encKey, JsonSerializer.SerializeToUtf8Bytes(response, Protocol.Json), req.Nonce);
            responseBody = JsonSerializer.SerializeToUtf8Bytes(
                new EncryptedResponse { Nonce = req.Nonce, Ts = response.Ts, Iv = iv, Payload = payload }, Protocol.Json);
        }
        else
        {
            responseBody = JsonSerializer.SerializeToUtf8Bytes(response, Protocol.Json);
        }

        int status = response.Error == "forbidden" ? 403 : 200;
        return new ProcessResult(status, responseBody, Protocol.Sign(key, responseBody));
    }

    private static bool IsNotable(string cmd) =>
        cmd is "lock" or "unlock" or "shutdown" or "restart" or "process-kill" or "relock";

    private static ProcessResult Plain(int status, CommandResponse response)
    {
        response.Ts = Protocol.NowMs();
        return new ProcessResult(status, JsonSerializer.SerializeToUtf8Bytes(response, Protocol.Json), null);
    }

    /// <summary>Bluetooth çerçevesi: {"sig": "...", "body": "&lt;ham gövde&gt;"} → {"status":..,"sig":..,"body":..}.</summary>
    public async Task<string> ProcessFramedAsync(string framed, Transport transport, string remote)
    {
        string? sig = null, body = null;
        try
        {
            using var doc = JsonDocument.Parse(framed);
            sig = doc.RootElement.TryGetProperty("sig", out var s) ? s.GetString() : null;
            body = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() : null;
        }
        catch (JsonException) { }

        ProcessResult r = body is null
            ? Plain(400, CommandResponse.Fail("bad-request"))
            : await ProcessAsync(Encoding.UTF8.GetBytes(body), sig, transport, remote);
        return JsonSerializer.Serialize(new { status = r.Status, sig = r.Signature, body = Encoding.UTF8.GetString(r.Body) });
    }
}
