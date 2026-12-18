using System.Net;
using System.Text.Json;
using PhoneControl;
using Xunit;

namespace PhoneControl.Tests;

public class UsbTests
{
    [Theory]
    [InlineData("Remote NDIS based Internet Sharing Device", "Ethernet 3", true)]
    [InlineData("Remote NDIS Compatible Device #2", "Ethernet 4", true)]
    [InlineData("UsbNcm Host Device", "Ethernet 5", true)]
    [InlineData("Apple Mobile Device Ethernet", "Ethernet 6", true)]
    [InlineData("Intel(R) Wi-Fi 6 AX201 160MHz", "Wi-Fi", false)]
    [InlineData("Realtek PCIe GbE Family Controller", "Ethernet", false)]
    [InlineData("Tailscale Tunnel", "Tailscale", false)]
    public void UsbTetherAdaptersAreRecognized(string description, string name, bool expected) =>
        Assert.Equal(expected, Net.IsUsbTether(description, name));

    [Fact]
    public void OnlyThePeerOnTheCableLinkCountsAsUsb()
    {
        var links = new[] { new Net.UsbLink(IPAddress.Parse("192.168.42.57"), 24) };
        Assert.True(Net.IsUsbPeer(IPAddress.Parse("192.168.42.129"), links));
        Assert.True(Net.IsUsbPeer(IPAddress.Parse("::ffff:192.168.42.129"), links));
        Assert.False(Net.IsUsbPeer(IPAddress.Parse("192.168.42.57"), links)); // the PC itself
        Assert.False(Net.IsUsbPeer(IPAddress.Parse("192.168.1.10"), links));
        Assert.False(Net.IsUsbPeer(IPAddress.Parse("192.168.42.129"), []));
    }

    [Fact]
    public void FirewallRuleIsLimitedToTheCableLink()
    {
        Assert.Null(UsbFirewall.RuleArguments([], 47800, @"C:\Program Files\Pock\Pock.exe"));
        string args = UsbFirewall.RuleArguments([new Net.UsbLink(IPAddress.Parse("10.71.5.20"), 24)], 47800, @"C:\Program Files\Pock\Pock.exe")!;
        Assert.Contains("name=PhoneControl-USB", args);
        Assert.Contains("localport=47800", args);
        Assert.Contains("localip=10.71.5.20", args);
        Assert.Contains("remoteip=10.71.5.0/24", args);
        Assert.Contains("program=\"C:\\Program Files\\Pock\\Pock.exe\"", args);
    }

    private static (UsbKeyEntry Entry, string File) NewKey(uint serial)
    {
        byte[] secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var entry = new UsbKeyEntry { Id = "a1b2c3d4", Name = "Anahtar", SecretHash = UsbKeyWatcher.HashSecret(secret), VolumeSerial = serial };
        string file = JsonSerializer.Serialize(new { v = 1, id = entry.Id, secret = Convert.ToBase64String(secret) });
        return (entry, file);
    }

    [Fact]
    public void UsbKeyMatchesOnlyOnItsOwnDrive()
    {
        var (entry, file) = NewKey(0x1234ABCD);
        Assert.Same(entry, UsbKeyWatcher.Match([entry], file, 0x1234ABCD));
        // The same file copied to another drive (different volume serial) doesn't work.
        Assert.Null(UsbKeyWatcher.Match([entry], file, 0x0BADF00D));
    }

    [Fact]
    public void WrongOrDamagedKeyFilesAreRejected()
    {
        var (entry, _) = NewKey(7);
        var (_, otherFile) = NewKey(7);
        Assert.Null(UsbKeyWatcher.Match([entry], otherFile, 7));
        Assert.Null(UsbKeyWatcher.Match([entry], "not json", 7));
        Assert.Null(UsbKeyWatcher.Match([entry], """{"v":1,"id":"a1b2c3d4","secret":"AAAA"}""", 7));
        Assert.Null(UsbKeyWatcher.Match([], otherFile, 7));
    }
}
