using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Devices.Radios;

namespace PhoneControl.Agent;

/// <summary>Kapı ekranından Wi-Fi / Bluetooth radyolarını açıp kapatma (telefonun bağlanabilmesi için).</summary>
internal static class RadioSwitch
{
    public static async Task<bool?> GetAsync(RadioKind kind)
    {
        try
        {
            var radio = await FindAsync(kind);
            return radio is null ? null : radio.State == RadioState.On;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static async Task<bool> SetAsync(RadioKind kind, bool on)
    {
        try
        {
            var radio = await FindAsync(kind);
            if (radio is null) return false;
            return await radio.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task<Radio?> FindAsync(RadioKind kind)
    {
        if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return null;
        var radios = await Radio.GetRadiosAsync();
        return radios.FirstOrDefault(r => r.Kind == kind);
    }
}

/// <summary>Varsayılan ses çıkışını sessize alır ve eski haline döndürür (Core Audio).</summary>
internal static class AudioMute
{
    private static bool? _previous;

    public static void Mute()
    {
        try
        {
            var vol = Endpoint();
            if (vol is null) return;
            vol.GetMute(out bool muted);
            _previous ??= muted;
            vol.SetMute(true, Guid.Empty);
        }
        catch (Exception) { }
    }

    public static void Restore()
    {
        try
        {
            if (_previous is bool prev) Endpoint()?.SetMute(prev, Guid.Empty);
        }
        catch (Exception) { }
        _previous = null;
    }

    private static IAudioEndpointVolume? Endpoint()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out IMMDevice device) != 0) return null;
        Guid iid = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out object o);
        return (IAudioEndpointVolume)o;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    // Not: Tüm yöntemler [PreserveSig]; sıra Windows SDK'daki vtable sırasıyla aynı olmalı.
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, [MarshalAs(UnmanagedType.LPStruct)] Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

/// <summary>Ön plandaki pencerenin sürecini bulur (ayarlara izin verilen pencere denetimi için).</summary>
internal static class Foreground
{
    public static string? ProcessName()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool IsOwn()
    {
        IntPtr hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == Environment.ProcessId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
