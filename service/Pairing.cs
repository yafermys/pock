using System.Security.Cryptography;
using System.Text.Json;

namespace PhoneControl;

/// <summary>Telefon eşleştirme: yeni cihaz anahtarı üretir, QR içeriğini döndürür.</summary>
public static class Pairing
{
    public static (Device Device, string Payload) Create(DeviceStore store, ServiceConfig config, string name,
        string? host = null, bool allowUnlock = true, bool allowPower = true, bool allowManage = true)
    {
        var (device, key) = store.Add(name, allowUnlock, allowPower, allowManage);
        string payload = JsonSerializer.Serialize(new
        {
            v = 1,
            id = device.Id,
            k = Convert.ToBase64String(key),
            h = host ?? Net.LanAddress() ?? "127.0.0.1",
            p = config.Port,
            n = Environment.MachineName,
            t = Net.TailscaleAddress(),
        });
        CryptographicOperations.ZeroMemory(key);
        return (device, payload);
    }
}
