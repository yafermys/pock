using System.Text;
using System.Threading.Channels;

namespace PhoneControl;

/// <summary>
/// Named pipe'a satır yazan kuyruk. Gönderen hiçbir zaman beklemez: satırlar kuyruğa alınır,
/// ayrı bir görev sırayla yazar. Böylece iki taraf aynı anda yazarken (karşı taraf henüz
/// okumuyorken) birbirini kilitleyemez ve arayüz iş parçacığı donmaz.
/// </summary>
public sealed class PipeOutbox
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1024) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public PipeOutbox(Stream stream, CancellationToken ct) => _ = Task.Run(() => PumpAsync(stream, ct));

    /// <summary>Satırı kuyruğa ekler. Bağlantı kapandıysa veya kuyruk doluysa false.</summary>
    public bool Post(string line) => _queue.Writer.TryWrite(line);

    public void Complete() => _queue.Writer.TryComplete();

    private async Task PumpAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            await foreach (string line in _queue.Reader.ReadAllAsync(ct))
            {
                byte[] bytes = Utf8.GetBytes(line + "\n");
                await stream.WriteAsync(bytes, ct);
                await stream.FlushAsync(ct);
            }
        }
        catch (Exception)
        {
            // Bağlantı koptu: okuma tarafı da kapanır ve yeniden bağlanılır.
        }
        finally
        {
            _queue.Writer.TryComplete();
        }
    }
}
