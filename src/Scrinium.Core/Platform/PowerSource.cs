using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Scrinium.Core.Platform
{
    /// <summary>
    /// Whether the computer is running on its battery, so that work that can wait (the daily update of the indexes) waits for the mains. Unknown is
    /// <c>null</c>, and callers go ahead then: a desktop has no battery to ask about.
    /// </summary>
    public static class PowerSource
    {
        public static bool? OnBattery()
        {
            try
            {
                if (OperatingSystem.IsWindows()) return Windows();
                if (OperatingSystem.IsMacOS()) return Mac();
                if (OperatingSystem.IsLinux()) return Linux("/sys/class/power_supply");
            }
            catch (Exception) { } // a missing API or an unreadable file is «unknown», never a reason to stop the update
            return null;
        }

        // --- Windows: GetSystemPowerStatus, ACLineStatus 0 offline, 1 online, 255 unknown

        [StructLayout(LayoutKind.Sequential)]
        struct SystemPowerStatus
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        static bool? Windows()
        {
            if (!GetSystemPowerStatus(out var status)) return null;
            return status.ACLineStatus switch { 0 => true, 1 => false, _ => null };
        }

        // --- macOS: IOKit says which source is providing power: «AC Power», «Battery Power» or «UPS Power»

        const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
        const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        const uint Utf8 = 0x08000100;

        [DllImport(IOKit)] static extern IntPtr IOPSCopyPowerSourcesInfo();
        [DllImport(IOKit)] static extern IntPtr IOPSGetProvidingPowerSourceType(IntPtr snapshot); // not owned: «Get» rule
        [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);
        [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.U1)] static extern bool CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);

        static bool? Mac()
        {
            var snapshot = IOPSCopyPowerSourcesInfo();
            if (snapshot == IntPtr.Zero) return null;
            try
            {
                var type = IOPSGetProvidingPowerSourceType(snapshot);
                if (type == IntPtr.Zero) return null;
                var buffer = new byte[64];
                if (!CFStringGetCString(type, buffer, buffer.Length, Utf8)) return null;
                var text = System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0) is var end and >= 0 ? end : buffer.Length);
                return FromMacSource(text);
            }
            finally { CFRelease(snapshot); }
        }

        /// <summary>A UPS also means the mains are gone, and it should not be drained by an update either.</summary>
        public static bool? FromMacSource(string source) => source switch
        {
            "AC Power" => false,
            "Battery Power" or "UPS Power" => true,
            _ => null,
        };

        // --- Linux: /sys/class/power_supply, one folder per supply with «type», «online» (mains) and «status» (batteries)

        /// <summary>One supply as the kernel describes it; <see cref="Scope"/> «Device» is the battery of a mouse or a headset, not of the computer.</summary>
        public sealed record Supply(string Type, string? Online = null, string? Status = null, string? Scope = null);

        static bool? Linux(string root)
        {
            if (!Directory.Exists(root)) return null;
            string? Read(string folder, string name)
            {
                var path = Path.Combine(folder, name);
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            var supplies = Directory.EnumerateDirectories(root)
                .Select(folder => new Supply(Read(folder, "type") ?? "", Read(folder, "online"), Read(folder, "status"), Read(folder, "scope")));
            return FromLinuxSupplies(supplies);
        }

        public static bool? FromLinuxSupplies(IEnumerable<Supply> supplies)
        {
            var list = supplies.ToList();
            var mains = list.Where(s => s.Type is "Mains" or "USB" or "USB_C" or "USB_PD" or "USB_PD_DRP" or "BrickID" or "Wireless").ToList();
            if (mains.Any(s => s.Online == "1")) return false;
            var batteries = list.Where(s => s.Type == "Battery" && s.Scope != "Device").ToList();
            if (batteries.Count == 0) return null; // a desktop, or a computer that does not say
            if (batteries.Any(s => s.Status == "Discharging")) return true;
            return mains.Count > 0 ? true : null; // every charger offline; without one to ask, «Full» or «Unknown» say nothing
        }
    }
}
