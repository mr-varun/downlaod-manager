using System;
using System.IO;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Vdm.App;

/// <summary>Volume, processor, memory and battery for the PC page on the phone. Use it from one thread.</summary>
internal sealed class PcStatus
{
    [StructLayout(LayoutKind.Sequential)] private struct Memory { public int Size, Load; public ulong Total, Free, a, b, c, d, e; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Memory m);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    private long _idle, _all;

    public object Read()
    {
        GetSystemTimes(out var idle, out var kernel, out var user); // kernel time includes the idle time
        long all = kernel + user, part = all - _all;
        int cpu = _all == 0 || part <= 0 ? 0 : (int)Math.Clamp(100 - 100 * (idle - _idle) / part, 0, 100);
        (_idle, _all) = (idle, all);
        var m = new Memory { Size = Marshal.SizeOf<Memory>() };
        GlobalMemoryStatusEx(ref m);
        var power = Forms.SystemInformation.PowerStatus;
        bool battery = (power.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) == 0 && power.BatteryLifePercent <= 1;
        var (volume, muted) = Volume();
        return new
        {
            cpu,
            memory = m.Load,
            memoryText = $"{(m.Total - m.Free) / 1073741824.0:0.0} of {m.Total / 1073741824.0:0} GB",
            battery = battery ? (int)Math.Round(power.BatteryLifePercent * 100) : (int?)null,
            charging = power.PowerLineStatus == Forms.PowerLineStatus.Online,
            volume,
            muted,
        };
    }

    // ------------------------------------------------------------------ volume of the speakers in use now

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice { [PreserveSig] int Activate(in Guid iid, int context, IntPtr p, [MarshalAs(UnmanagedType.Interface)] out IEndpointVolume? volume); }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
        [PreserveSig] int GetChannelCount(out int n);
        [PreserveSig] int SetMasterVolumeLevel(float db, IntPtr context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float db, IntPtr context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, IntPtr context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Null when the PC has no speakers at the moment.</summary>
    private static T? WithSpeakers<T>(Func<IEndpointVolume, T> work) where T : struct
    {
        try
        {
            var all = (IDeviceEnumerator)new DeviceEnumerator();
            if (all.GetDefaultAudioEndpoint(0, 1, out var device) != 0 || device == null) return null;
            if (device.Activate(typeof(IEndpointVolume).GUID, 23, IntPtr.Zero, out var volume) != 0 || volume == null) return null;
            return work(volume);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
    }

    private static (int? Volume, bool Muted) Volume()
    {
        var v = WithSpeakers(e => { e.GetMasterVolumeLevelScalar(out var level); e.GetMute(out var mute); return ((int)Math.Round(level * 100), mute); });
        return v is { } x ? (x.Item1, x.mute) : (null, false);
    }

    public static void SetVolume(int percent) => WithSpeakers(e =>
    {
        e.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, IntPtr.Zero);
        return percent > 0 ? e.SetMute(false, IntPtr.Zero) : 0;
    });
}
