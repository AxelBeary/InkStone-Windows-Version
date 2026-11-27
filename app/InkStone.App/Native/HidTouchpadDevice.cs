using System.Runtime.InteropServices;

namespace InkStone.App.Native;

/// <summary>Decodes a touchpad's own report descriptor, including parallel and hybrid reports.</summary>
internal sealed unsafe class HidTouchpadDevice
{
    private const int MaxContacts = 5;
    private readonly nint _handle;
    private readonly byte[] _descriptor;
    private readonly Action<nint, int, HidTouchpadContact, HidTouchpadContact> _frame;
    private readonly Dictionary<byte, ReportLayout> _layouts;
    private readonly HidData[] _data;
    private readonly uint[] _values;
    private readonly uint[] _ids = new uint[MaxContacts];
    private readonly ushort _reportBytes;
    private int _remaining, _seen, _active, _lastCount;
    private uint _scan;
    private bool _suppress, _buttonsOrPalm;
    private HidTouchpadContact _first, _second;

    private HidTouchpadDevice(nint handle, byte[] descriptor, Dictionary<byte, ReportLayout> layouts, Capabilities caps,
        Action<nint, int, HidTouchpadContact, HidTouchpadContact> frame)
    {
        _handle = handle;
        _descriptor = descriptor;
        _layouts = layouts;
        _frame = frame;
        _reportBytes = caps.InputReportBytes;
        _data = new HidData[caps.InputData];
        _values = new uint[caps.InputData];
    }

    internal static HidTouchpadDevice? TryCreate(nint handle, byte[] descriptor,
        Action<nint, int, HidTouchpadContact, HidTouchpadContact> frame)
    {
        fixed (byte* prep = descriptor)
        {
            if (HidP_GetCaps(prep, out var caps) < 0 || caps.Page != 0x0d || caps.Usage != 5 ||
                caps.InputReportBytes == 0 || caps.InputData is 0 or > 4096 ||
                caps.Buttons > 4096 || caps.Values > 4096) return null;
            var buttons = new HidCap[caps.Buttons];
            var values = new HidCap[caps.Values];
            fixed (HidCap* b = buttons, v = values)
            {
                if (HidP_GetButtonCaps(0, b, ref caps.Buttons, prep) < 0 ||
                    HidP_GetValueCaps(0, v, ref caps.Values, prep) < 0) return null;
            }
            var layouts = new Dictionary<byte, ReportLayout>();
            foreach (byte id in values.Select(c => c.ReportId).Distinct())
            {
                var reportValues = values.Where(c => c.ReportId == id && c.Alias == 0).ToArray();
                var reportButtons = buttons.Where(c => c.ReportId == id && c.Alias == 0).ToArray();
                var layout = ReportLayout.TryCreate(reportValues, reportButtons, caps.InputData);
                if (layout != null) layouts[id] = layout;
            }
            return layouts.Count == 0 ? null : new HidTouchpadDevice(handle, descriptor, layouts, caps, frame);
        }
    }

    internal bool Accepts(byte reportId, uint reportBytes) =>
        reportBytes == _reportBytes && _layouts.ContainsKey(reportId);

    internal void Read(byte* report, uint length)
    {
        if (length != _reportBytes || !_layouts.TryGetValue(report[0], out var layout)) return;
        uint found = (uint)_data.Length;
        fixed (byte* prep = _descriptor)
        fixed (HidData* data = _data)
        {
            if (HidP_GetData(0, data, ref found, prep, report, length) < 0 || found > _data.Length)
            {
                Cancel();
                return;
            }
        }
        Array.Clear(_values);
        for (int i = 0; i < found; i++)
            if (_data[i].Index < _values.Length) _values[_data[i].Index] = _data[i].Value;

        uint count = _values[layout.Count], scan = _values[layout.ScanTime];
        if (count > MaxContacts) { Cancel(); return; }
        if (count != 0)
        {
            if (_remaining != 0) Cancel(); // A new frame replaced a truncated hybrid frame.
            _remaining = (int)count;
            _active = _seen = 0;
            _buttonsOrPalm = false;
            _scan = scan;
        }
        else if (_remaining == 0 || _scan != scan)
        {
            Cancel();
            return;
        }

        foreach (int button in layout.Buttons) _buttonsOrPalm |= (_values[button] & 1) != 0;
        // The final packet may contain unused finger slots. Contact Count excludes that padding.
        foreach (var finger in layout.Fingers)
        {
            if (_remaining == 0) break;
            uint id = _values[finger.Id];
            if (Array.IndexOf(_ids, id, 0, _seen) >= 0) { Cancel(); return; }
            _ids[_seen++] = id;
            _remaining--;
            if ((_values[finger.Tip] & 1) == 0) continue;
            _active++;
            if ((_values[finger.Confidence] & 1) == 0) { _buttonsOrPalm = true; continue; }
            if (_active > 2) continue;
            var point = new HidTouchpadContact(id, finger.X.ToHimetric(_values[finger.X.Index]),
                finger.Y.ToHimetric(_values[finger.Y.Index]));
            if (_active == 1) _first = point;
            else _second = point;
        }
        if (_remaining != 0) return;
        if (_active < 2) _suppress = false;
        if (_active > 2 || _buttonsOrPalm) _suppress = true;
        int active = _suppress && _active >= 2 ? Math.Max(3, _active) : _active;
        if (active == 2 && _first.Id > _second.Id) (_first, _second) = (_second, _first);
        if (active != 2 && active == _lastCount) return;
        _lastCount = active;
        _frame(_handle, active, active == 2 ? _first : default, active == 2 ? _second : default);
    }

    internal void Cancel(bool notifyIdle = false)
    {
        bool notify = notifyIdle || _lastCount != 0 || _remaining != 0;
        _remaining = _seen = _active = _lastCount = 0;
        _suppress = _buttonsOrPalm = false;
        if (notify) _frame(_handle, 0, default, default);
    }

    private sealed record ReportLayout(int Count, int ScanTime, int[] Buttons, Finger[] Fingers)
    {
        internal static ReportLayout? TryCreate(HidCap[] values, HidCap[] buttons, int dataLimit)
        {
            // Every data index below belongs to this report's input caps.
            if (values.Concat(buttons).Any(c => c.LastIndex >= dataLimit)) return null;
            int count = Index(values, 0, 0x0d, 0x54), time = Index(values, 0, 0x0d, 0x56);
            if (count < 0 || time < 0) return null;
            var fingers = new List<Finger>();
            foreach (ushort link in values.Where(c => c.LinkPage == 0x0d && c.LinkUsage == 0x22)
                                           .Select(c => c.Link).Distinct().Order())
            {
                int id = Index(values, link, 0x0d, 0x51);
                int tip = Index(buttons, link, 0x0d, 0x42), confidence = Index(buttons, link, 0x0d, 0x47);
                var xc = values.FirstOrDefault(c => c.Link == link && c.Page == 1 && c.Contains(0x30));
                var yc = values.FirstOrDefault(c => c.Link == link && c.Page == 1 && c.Contains(0x31));
                if (id < 0 || tip < 0 || confidence < 0 || Axis.Create(xc, 0x30) is not Axis x ||
                    Axis.Create(yc, 0x31) is not Axis y) return null;
                fingers.Add(new Finger(id, tip, confidence, x, y));
            }
            if (fingers.Count is 0 or > MaxContacts) return null;
            var clickButtons = buttons.Where(c => c.Page == 9)
                .SelectMany(c => Enumerable.Range(c.Index, c.LastIndex - c.Index + 1)).ToArray();
            return new ReportLayout(count, time, clickButtons, fingers.ToArray());
        }

        private static int Index(HidCap[] caps, ushort link, ushort page, ushort usage)
        {
            foreach (var cap in caps)
                if (cap.Page == page && cap.Link == link && cap.Contains(usage))
                    return cap.IndexFor(usage);
            return -1;
        }
    }

    private readonly record struct Finger(int Id, int Tip, int Confidence, Axis X, Axis Y);
    private readonly record struct Axis(int Index, int LogicalMin, int Bits, double Offset, double Factor)
    {
        internal static Axis? Create(HidCap cap, ushort usage)
        {
            // The HID unit encodes SI Linear centimetres (0x11) or English Linear inches (0x13).
            double unit = cap.Units switch { 0x11 => 1000, 0x13 => 2540, _ => 0 };
            if (unit == 0 || cap.LogicalMax <= cap.LogicalMin || cap.PhysicalMax <= cap.PhysicalMin ||
                cap.Bits is 0 or > 32) return null;
            int exponent = ((int)(cap.UnitsExponent & 15) ^ 8) - 8;
            double himetric = unit * Math.Pow(10, exponent);
            double scale = himetric * ((double)cap.PhysicalMax - cap.PhysicalMin) / ((double)cap.LogicalMax - cap.LogicalMin);
            return new Axis(cap.IndexFor(usage), cap.LogicalMin, cap.Bits, himetric * cap.PhysicalMin, scale);
        }

        internal double ToHimetric(uint raw)
        {
            int shift = 32 - Bits;
            double logical = LogicalMin < 0 ? (int)(raw << shift) >> shift : (double)raw;
            return Offset + (logical - LogicalMin) * Factor;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct Capabilities
    {
        [FieldOffset(0)] internal ushort Usage;
        [FieldOffset(2)] internal ushort Page;
        [FieldOffset(4)] internal ushort InputReportBytes;
        [FieldOffset(46)] internal ushort Buttons;
        [FieldOffset(48)] internal ushort Values;
        [FieldOffset(50)] internal ushort InputData;
    }

    // HIDP_BUTTON_CAPS and HIDP_VALUE_CAPS share the header and usage / data-index range.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct HidCap
    {
        [FieldOffset(0)] internal ushort Page;
        [FieldOffset(2)] internal byte ReportId;
        [FieldOffset(3)] internal byte Alias;
        [FieldOffset(6)] internal ushort Link;
        [FieldOffset(8)] internal ushort LinkUsage;
        [FieldOffset(10)] internal ushort LinkPage;
        [FieldOffset(12)] internal byte IsRange;
        [FieldOffset(18)] internal ushort Bits;
        [FieldOffset(32)] internal uint UnitsExponent;
        [FieldOffset(36)] internal uint Units;
        [FieldOffset(40)] internal int LogicalMin;
        [FieldOffset(44)] internal int LogicalMax;
        [FieldOffset(48)] internal int PhysicalMin;
        [FieldOffset(52)] internal int PhysicalMax;
        [FieldOffset(56)] internal ushort Usage;
        [FieldOffset(58)] internal ushort UsageMax;
        [FieldOffset(68)] internal ushort Index;
        [FieldOffset(70)] internal ushort MaxIndex;
        internal readonly int LastIndex => IsRange == 0 ? Index : MaxIndex;
        internal readonly bool Contains(ushort usage) => usage == Usage || IsRange != 0 && usage > Usage && usage <= UsageMax;
        internal readonly int IndexFor(ushort usage) => Index + usage - Usage;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct HidData
    {
        [FieldOffset(0)] internal ushort Index;
        [FieldOffset(4)] internal uint Value;
    }

    [DllImport("hid")] private static extern int HidP_GetCaps(byte* p, out Capabilities caps);
    [DllImport("hid")] private static extern int HidP_GetButtonCaps(int type, HidCap* caps, ref ushort count, byte* p);
    [DllImport("hid")] private static extern int HidP_GetValueCaps(int type, HidCap* caps, ref ushort count, byte* p);
    [DllImport("hid")] private static extern int HidP_GetData(int type, HidData* data, ref uint count, byte* p, byte* report, uint bytes);
}
