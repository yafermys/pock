using System.IO.Pipes;
using PhoneControl;
using Xunit;

namespace PhoneControl.Tests;

public class PipeOutboxTests
{
    /// <summary>İki taraf aynı anda büyük mesaj yazarken (kimse okumuyorken) kilitlenmemeli.</summary>
    [Fact]
    public async Task BothSidesWritingAtOnceDoesNotDeadlock()
    {
        string name = "pock-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var accept = server.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await accept;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var a = new PipeOutbox(server, cts.Token);
        var b = new PipeOutbox(client, cts.Token);
        string big = new('x', 300_000);
        // Gönderim hiç beklememeli.
        Assert.True(a.Post(big));
        Assert.True(b.Post(big));
        Assert.True(a.Post("hello"));
        using var ra = new StreamReader(server);
        using var rb = new StreamReader(client);
        Assert.Equal(big, await rb.ReadLineAsync(cts.Token));
        Assert.Equal("hello", await rb.ReadLineAsync(cts.Token));
        Assert.Equal(big, await ra.ReadLineAsync(cts.Token));
    }
}
