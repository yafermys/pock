using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace PhoneControl.Agent;

/// <summary>
/// Bluetooth LE GATT sunucusu. Telefon, HTTP ile gönderdiği imzalı + şifreli isteğin aynısını
/// BLE üzerinden gönderir; ajan isteği servise iletir ve yanıtı bildirim (notify) olarak döndürür.
///
/// Çerçeve: [mesaj no (1 bayt)][parça sırası (1)][parça sayısı (1)][veri…]
/// İçerik (UTF-8 JSON): istek {"sig":"…","body":"…"}, yanıt {"status":200,"sig":"…","body":"…"}.
/// </summary>
internal sealed class BleServer : IDisposable
{
    public static readonly Guid ServiceUuid = Guid.Parse("7e1a0001-5c2b-4c8e-9a51-2f7d3c9b8a10");
    public static readonly Guid RxUuid = Guid.Parse("7e1a0002-5c2b-4c8e-9a51-2f7d3c9b8a10");
    public static readonly Guid TxUuid = Guid.Parse("7e1a0003-5c2b-4c8e-9a51-2f7d3c9b8a10");
    private const int MaxMessageBytes = 64 * 1024;

    private readonly AgentPipe _pipe;
    private readonly Dictionary<byte, (byte Count, SortedDictionary<byte, byte[]> Parts)> _incoming = new();
    private GattServiceProvider? _provider;
    private GattLocalCharacteristic? _tx;

    public BleServer(AgentPipe pipe) => _pipe = pipe;

    public async Task<bool> StartAsync()
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null || !adapter.IsPeripheralRoleSupported) return false;

        var created = await GattServiceProvider.CreateAsync(ServiceUuid);
        if (created.Error != BluetoothError.Success) return false;
        _provider = created.ServiceProvider;

        var rx = await _provider.Service.CreateCharacteristicAsync(RxUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse,
            WriteProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "Pock istek",
        });
        if (rx.Error != BluetoothError.Success) return false;
        rx.Characteristic.WriteRequested += OnWriteRequested;

        var tx = await _provider.Service.CreateCharacteristicAsync(TxUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Notify | GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "Pock yanıt",
        });
        if (tx.Error != BluetoothError.Success) return false;
        _tx = tx.Characteristic;

        _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = true });
        return true;
    }

    private async void OnWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null) return;
            byte[] data = new byte[request.Value.Length];
            DataReader.FromBuffer(request.Value).ReadBytes(data);
            if (request.Option == GattWriteOption.WriteWithResponse) request.Respond();

            if (Assemble(data) is (byte id, string message))
            {
                string response = await _pipe.BleRequestAsync(message)
                                  ?? """{"status":503,"body":"{\"ok\":false,\"error\":\"agent-unavailable\"}"}""";
                await NotifyAsync(id, Encoding.UTF8.GetBytes(response));
            }
        }
        catch (Exception)
        {
            // Bağlantı koptu veya hatalı çerçeve: yok say.
        }
        finally
        {
            deferral.Complete();
        }
    }

    private (byte Id, string Message)? Assemble(byte[] frame)
    {
        if (frame.Length < 3) return null;
        byte id = frame[0], index = frame[1], count = frame[2];
        if (count == 0 || index >= count) return null;

        lock (_incoming)
        {
            if (!_incoming.TryGetValue(id, out var entry) || entry.Count != count || index == 0)
                _incoming[id] = entry = (count, new SortedDictionary<byte, byte[]>());
            entry.Parts[index] = frame[3..];
            if (entry.Parts.Values.Sum(p => p.Length) > MaxMessageBytes)
            {
                _incoming.Remove(id);
                return null;
            }
            if (entry.Parts.Count < count) return null;
            _incoming.Remove(id);
            return (id, Encoding.UTF8.GetString(entry.Parts.Values.SelectMany(p => p).ToArray()));
        }
    }

    private async Task NotifyAsync(byte id, byte[] payload)
    {
        if (_tx is null) return;
        int mtu = _tx.SubscribedClients.Count == 0 ? 20 : _tx.SubscribedClients.Min(c => (int)c.MaxNotificationSize);
        int chunk = Math.Max(17, mtu - 3);
        int count = (payload.Length + chunk - 1) / chunk;
        if (count > 255) return;

        for (int i = 0; i < count; i++)
        {
            var part = payload.AsSpan(i * chunk, Math.Min(chunk, payload.Length - i * chunk));
            var writer = new DataWriter();
            writer.WriteBytes([id, (byte)i, (byte)count]);
            writer.WriteBytes(part.ToArray());
            await _tx.NotifyValueAsync(writer.DetachBuffer());
        }
    }

    public void Dispose()
    {
        try { _provider?.StopAdvertising(); }
        catch (Exception) { }
    }
}
