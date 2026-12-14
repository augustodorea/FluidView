using System.Runtime.InteropServices;
using static FluidView.Native;

namespace FluidView;

/// <summary>One complete touchpad frame: the fingers on the pad, in 0..1 pad coordinates.</summary>
internal readonly record struct TouchFrame(int Fingers, double X, double Y);

/// <summary>
/// Reads a Windows precision touchpad through Raw Input (digitizer page 0x0D, usage 0x05),
/// also while another app has focus, and turns its HID reports into finger frames.
/// </summary>
internal sealed class Touchpad
{
    private const ushort PageDigitizer = 0x0D, PageGeneric = 0x01;
    private const ushort UsageTouchpad = 0x05, UsageTip = 0x42, UsageContactId = 0x51, UsageContactCount = 0x54;
    private const ushort UsageX = 0x30, UsageY = 0x31;

    private sealed class Slot
    {
        public ushort Link;
        public int XMin, XMax, YMin, YMax;
        public bool HasId;
    }

    private sealed class Device
    {
        public IntPtr Preparsed;           // unmanaged, lives as long as the app
        public List<Slot> Slots = new();
        public ushort CountLink;
        public bool HasCount;
        // Hybrid reporting: one frame can span several reports.
        public int Expected, Received;
        public readonly Dictionary<uint, (bool Tip, double X, double Y)> Frame = new();
    }

    private readonly Dictionary<IntPtr, Device?> _devices = new();
    private readonly Action<string> _log;

    public event Action<TouchFrame>? FrameReady;

    public Touchpad(Action<string> log) => _log = log;

    public bool Register(IntPtr hwnd)
    {
        var dev = new[] { new RAWINPUTDEVICE { UsagePage = PageDigitizer, Usage = UsageTouchpad, Flags = RIDEV_INPUTSINK, Target = hwnd } };
        bool ok = RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        _log(ok ? "Raw input registrado para touchpad de precisao" : $"Falha ao registrar raw input: {Marshal.GetLastWin32Error()}");
        return ok;
    }

    public void Process(IntPtr lParam)
    {
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        uint size = 0;
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0) return;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) != size) return;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (header.Type != RIM_TYPEHID) return;

            var device = GetDevice(header.Device);
            if (device == null) return;

            int sizeHid = Marshal.ReadInt32(buf, (int)headerSize);
            int count = Marshal.ReadInt32(buf, (int)headerSize + 4);
            int offset = (int)headerSize + 8;
            var report = new byte[sizeHid];
            for (int i = 0; i < count; i++)
            {
                Marshal.Copy(buf + offset + i * sizeHid, report, 0, sizeHid);
                ParseReport(device, report);
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void ParseReport(Device d, byte[] report)
    {
        uint len = (uint)report.Length;
        if (d.HasCount && HidP_GetUsageValue(HidP_Input, PageDigitizer, d.CountLink, UsageContactCount, out uint cc, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS && cc > 0)
        {
            // First report of a new frame.
            d.Expected = (int)cc;
            d.Received = 0;
            d.Frame.Clear();
        }
        if (d.Expected == 0) return;

        var usages = new ushort[16];
        for (int s = 0; s < d.Slots.Count && d.Received < d.Expected; s++)
        {
            var slot = d.Slots[s];
            if (HidP_GetUsageValue(HidP_Input, PageGeneric, slot.Link, UsageX, out uint x, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) continue;
            if (HidP_GetUsageValue(HidP_Input, PageGeneric, slot.Link, UsageY, out uint y, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) continue;
            uint id = (uint)s;
            if (slot.HasId) HidP_GetUsageValue(HidP_Input, PageDigitizer, slot.Link, UsageContactId, out id, d.Preparsed, report, len);

            bool tip = false;
            uint n = (uint)usages.Length;
            if (HidP_GetUsages(HidP_Input, PageDigitizer, slot.Link, usages, ref n, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS)
                for (int k = 0; k < n; k++) if (usages[k] == UsageTip) tip = true;

            double nx = slot.XMax > slot.XMin ? (double)((int)x - slot.XMin) / (slot.XMax - slot.XMin) : 0;
            double ny = slot.YMax > slot.YMin ? (double)((int)y - slot.YMin) / (slot.YMax - slot.YMin) : 0;
            d.Frame[id] = (tip, nx, ny);
            d.Received++;
        }

        if (d.Received < d.Expected) return;   // rest of the frame comes in the next report

        int fingers = 0; double sx = 0, sy = 0;
        foreach (var c in d.Frame.Values)
            if (c.Tip) { fingers++; sx += c.X; sy += c.Y; }
        d.Expected = 0;
        FrameReady?.Invoke(fingers > 0 ? new TouchFrame(fingers, sx / fingers, sy / fingers) : new TouchFrame(0, 0, 0));
    }

    private Device? GetDevice(IntPtr handle)
    {
        if (_devices.TryGetValue(handle, out var known)) return known;
        Device? d = null;
        try { d = Describe(handle); }
        catch (Exception e) { _log("Erro ao ler o touchpad: " + e.Message); }
        _devices[handle] = d;
        return d;
    }

    private Device? Describe(IntPtr handle)
    {
        uint size = 0;
        GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
        if (size == 0) return null;
        IntPtr pre = Marshal.AllocHGlobal((int)size);
        if (GetRawInputDeviceInfo(handle, RIDI_PREPARSEDDATA, pre, ref size) == unchecked((uint)-1)) { Marshal.FreeHGlobal(pre); return null; }

        if (HidP_GetCaps(pre, out var caps) != HIDP_STATUS_SUCCESS) { Marshal.FreeHGlobal(pre); return null; }
        ushort n = caps.NumberInputValueCaps;
        var values = new HIDP_VALUE_CAPS[n];
        if (HidP_GetValueCaps(HidP_Input, values, ref n, pre) != HIDP_STATUS_SUCCESS) { Marshal.FreeHGlobal(pre); return null; }

        var d = new Device { Preparsed = pre };
        var byLink = new Dictionary<ushort, Slot>();
        foreach (var v in values.Take(n))
        {
            if (v.IsRange != 0) continue;
            if (v.UsagePage == PageDigitizer && v.Usage == UsageContactCount) { d.HasCount = true; d.CountLink = v.LinkCollection; continue; }
            if (!byLink.TryGetValue(v.LinkCollection, out var slot)) byLink[v.LinkCollection] = slot = new Slot { Link = v.LinkCollection };
            if (v.UsagePage == PageGeneric && v.Usage == UsageX) { slot.XMin = v.LogicalMin; slot.XMax = v.LogicalMax; }
            else if (v.UsagePage == PageGeneric && v.Usage == UsageY) { slot.YMin = v.LogicalMin; slot.YMax = v.LogicalMax; }
            else if (v.UsagePage == PageDigitizer && v.Usage == UsageContactId) slot.HasId = true;
        }
        d.Slots = byLink.Values.Where(s => s.XMax > s.XMin && s.YMax > s.YMin).OrderBy(s => s.Link).ToList();
        _log($"Touchpad {handle}: {d.Slots.Count} contatos por relatorio, contagem de contatos={(d.HasCount ? "sim" : "nao")}, X 0..{d.Slots.FirstOrDefault()?.XMax}, Y 0..{d.Slots.FirstOrDefault()?.YMax}");
        if (d.Slots.Count == 0 || !d.HasCount) { _log("Dispositivo ignorado: nao parece um touchpad de precisao"); return null; }
        return d;
    }
}
