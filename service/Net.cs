using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PhoneControl;

public enum Transport { Lan, Tailscale, Bluetooth, Usb, Local }

/// <summary>Yerel ağ, Tailscale ve USB kablo adresleri.</summary>
public static class Net
{
    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) ||
               (b[0] == 169 && b[1] == 254);
    }

    /// <summary>Tailscale CGNAT aralığı: 100.64.0.0/10.</summary>
    public static bool IsTailscale(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 100 && (b[1] & 0xC0) == 64;
    }

    public static Transport Classify(IPAddress? remote) =>
        remote is null ? Transport.Local
        : IPAddress.IsLoopback(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote) ? Transport.Local
        : IsTailscale(remote) ? Transport.Tailscale
        : IsUsbPeer(remote, UsbLinks()) ? Transport.Usb
        : Transport.Lan;

    // ---- USB cable (the phone's "USB tethering") ---------------------------------------

    /// <summary>
    /// Is this adapter a phone shared over a USB cable? Android shows up as "Remote NDIS based
    /// Internet Sharing Device" (RNDIS) or as a USB NCM device; an iPhone as "Apple Mobile Device Ethernet".
    /// </summary>
    public static bool IsUsbTether(string? description, string? name)
    {
        string d = $"{description} {name}";
        return d.Contains("Remote NDIS", StringComparison.OrdinalIgnoreCase)
            || d.Contains("RNDIS", StringComparison.OrdinalIgnoreCase)
            || d.Contains("UsbNcm", StringComparison.OrdinalIgnoreCase)
            || d.Contains("USB NCM", StringComparison.OrdinalIgnoreCase)
            || d.Contains("Apple Mobile Device Ethernet", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUsbTether(NetworkInterface n) => IsUsbTether(n.Description, n.Name);

    /// <summary>A phone on a USB cable: the PC's address on that link and the link's prefix length.</summary>
    public sealed record UsbLink(IPAddress Local, int PrefixLength)
    {
        /// <summary>The link as CIDR, e.g. "192.168.42.0/24" (for the firewall rule).</summary>
        public string Cidr => $"{Mask(Local, PrefixLength)}/{PrefixLength}";
    }

    public static IReadOnlyList<UsbLink> UsbLinks()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && IsUsbTether(n))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address) && a.PrefixLength is >= 16 and <= 30)
                .Select(a => new UsbLink(a.Address, a.PrefixLength))
                .ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>Is <paramref name="remote"/> on one of the USB links, i.e. the phone at the other end of the cable?</summary>
    public static bool IsUsbPeer(IPAddress remote, IEnumerable<UsbLink> links)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;
        return links.Any(l => !remote.Equals(l.Local) && Mask(remote, l.PrefixLength).Equals(Mask(l.Local, l.PrefixLength)));
    }

    private static IPAddress Mask(IPAddress ip, int prefix)
    {
        byte[] b = ip.GetAddressBytes();
        for (int i = 0; i < 4; i++)
        {
            int bits = Math.Clamp(prefix - i * 8, 0, 8);
            b[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(b);
    }

    public static string? UsbAddress() => UsbLinks().Select(l => l.Local.ToString()).FirstOrDefault();

    private static IEnumerable<(IPAddress Addr, NetworkInterface Nic, bool HasGateway)> Ipv4Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            // A phone on a USB cable brings its own gateway; it must not be taken for the home network.
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && !IsUsbTether(n))
            .SelectMany(n =>
            {
                var props = n.GetIPProperties();
                bool gw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                return props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => (a.Address, n, gw));
            });

    public static string? LanAddress() =>
        Ipv4Addresses()
            .Where(x => !IsTailscale(x.Addr) && IsPrivate(x.Addr) && x.Nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .OrderByDescending(x => x.HasGateway)
            .Select(x => x.Addr.ToString())
            .FirstOrDefault();

    private static (IPAddress Addr, NetworkInterface Nic, bool HasGateway)? LanEntry() =>
        Ipv4Addresses()
            .Where(x => !IsTailscale(x.Addr) && IsPrivate(x.Addr) && x.Nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .OrderByDescending(x => x.HasGateway)
            .Cast<(IPAddress, NetworkInterface, bool)?>()
            .FirstOrDefault();

    /// <summary>MAC address of the LAN adapter ("AA:BB:CC:DD:EE:FF"), for Wake-on-LAN.</summary>
    public static string? LanMac()
    {
        if (LanEntry() is not var (_, nic, _)) return null;
        byte[] mac = nic.GetPhysicalAddress().GetAddressBytes();
        return mac.Length == 6 ? string.Join(":", mac.Select(b => b.ToString("X2"))) : null;
    }

    /// <summary>Directed broadcast address of the LAN (e.g. 192.168.1.255), for Wake-on-LAN.</summary>
    public static string? LanBroadcast()
    {
        if (LanEntry() is not var (addr, nic, _)) return null;
        var info = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.Equals(addr));
        if (info is null) return null;
        byte[] ip = addr.GetAddressBytes(), mask = info.IPv4Mask.GetAddressBytes();
        if (mask.Length != 4) return null;
        var b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
        return new IPAddress(b).ToString();
    }

    public static string? TailscaleAddress() =>
        Ipv4Addresses().Where(x => IsTailscale(x.Addr)).Select(x => x.Addr.ToString()).FirstOrDefault();
}
