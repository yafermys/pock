using System.Text.Json;
using PhoneControl;
using Xunit;

public class MainStatusTests
{
    [Fact]
    public void MainStatusRoundTripsThroughAgentPipe()
    {
        var status = new AgentHost.MainStatus("3.0.0", "PC", "192.168.1.2", null, 47800,
            new() { new AgentHost.DeviceView("d1", "Tel", DateTimeOffset.UtcNow, true, true, true) },
            new GateStatus(false, "", "", DateTimeOffset.UtcNow, null, false, true, true),
            new UpdateStatus("3.0.0", null, null, null, false, null, null, "idle"),
            false, true, "system", "input", false, true);
        var msg = new AgentMessage { Type = "main-status-result", Id = "x", Ok = true,
            Data = JsonSerializer.SerializeToElement(status, Protocol.Json) };
        var back = AgentMessage.FromLine(msg.ToLine());
        Assert.NotNull(back);
        Assert.True(back!.Data is JsonElement);
        var d = (JsonElement)back.Data!;
        var s = d.Deserialize<AgentHost.MainStatus>(Protocol.Json);
        Assert.Equal("3.0.0", s!.Version);
    }
}
