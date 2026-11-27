using System.Runtime.InteropServices;

namespace InkStone.App.Native;

internal readonly record struct HidTouchpadContact(uint Id, double X, double Y);

/// <summary>Foreground Precision Touchpad HID reports. The host decides which canvas owns a gesture.</summary>
internal sealed unsafe class HidTouchpad : IDisposable
{
    private const ushort Digitizer = 0x0d, Touchpad = 0x05;
    private const uint DeviceNotify = 0x2000, Remove = 1;
    private const uint DeviceInfo = 0x2000000b, PreparsedData = 0x20000005;
    private readonly Action<nint, int, HidTouchpadContact, HidTouchpadContact> _frame;
    private readonly Dictionary<nint, HidTouchpadDevice> _devices = [];
    private readonly HashSet<nint> _otherDevices = [];
    private readonly nint _window;
    private readonly SubclassProc _procedure;
    private byte[] _buffer = new byte[1024];
    private bool _ownsRegistration, _attached;

    private HidTouchpad(nint window, Action<nint, int, HidTouchpadContact, HidTouchpadContact> frame)
    {
        _window = window;
        _frame = frame;
        _procedure = WindowProc;
    }

    internal static IDisposable? TryAttach(nint root, Action<nint, int, HidTouchpadContact, HidTouchpadContact> frame)
    {
        var listener = new HidTouchpad(root, frame);
        if (root == 0 || !TryGetRegistration(out var previous)) return null;
        // Raw Input allows only one recipient per device class in a process.
        if (previous.Page != 0 && previous.Target != root) return null;
        if (!SetWindowSubclass(root, listener._procedure, 1, 0)) return null;
        listener._attached = true;
        if (previous.Page == 0)
        {
            var registration = new RawDevice { Page = Digitizer, Usage = Touchpad, Flags = DeviceNotify, Target = root };
            if (!RegisterRawInputDevices(&registration, 1, (uint)sizeof(RawDevice)))
            {
                listener.Dispose();
                return null;
            }
            listener._ownsRegistration = true;
        }
        listener.DiscoverDevices();
        return listener;
    }

    private static bool TryGetRegistration(out RawDevice found)
    {
        found = default;
        uint count = 0;
        uint result = GetRegisteredRawInputDevices(null, ref count, (uint)sizeof(RawDevice));
        if ((result == uint.MaxValue && Marshal.GetLastPInvokeError() != 122 /* ERROR_INSUFFICIENT_BUFFER */) || count > 4096)
            return false;
        if (count == 0) return true;
        var registered = new RawDevice[count];
        fixed (RawDevice* list = registered)
        {
            result = GetRegisteredRawInputDevices(list, ref count, (uint)sizeof(RawDevice));
            if (result > registered.Length) return false;
            for (int i = 0; i < result; i++)
            {
                if (list[i].Page == Digitizer && list[i].Usage == Touchpad)
                {
                    found = list[i];
                    break;
                }
            }
        }
        return true;
    }

    private void DiscoverDevices()
    {
        uint count = 0;
        if (GetRawInputDeviceList(null, ref count, (uint)sizeof(DeviceListItem)) == uint.MaxValue || count is 0 or > 4096) return;
        var entries = new DeviceListItem[count];
        fixed (DeviceListItem* list = entries)
        {
            uint result = GetRawInputDeviceList(list, ref count, (uint)sizeof(DeviceListItem));
            if (result > entries.Length) return;
            for (int i = 0; i < result; i++)
                if (list[i].Type == 2) AddDevice(list[i].Handle);
        }
    }

    private void AddDevice(nint handle)
    {
        if (handle == 0 || _devices.ContainsKey(handle) || _otherDevices.Contains(handle)) return;
        DeviceInformation info = default;
        uint size = info.Size = (uint)sizeof(DeviceInformation);
        if (GetRawInputDeviceInfoW(handle, DeviceInfo, &info, ref size) == uint.MaxValue) return;
        if (info.Type != 2 || info.Page != Digitizer || info.Usage != Touchpad)
        {
            _otherDevices.Add(handle);
            return;
        }
        size = 0;
        if (GetRawInputDeviceInfoW(handle, PreparsedData, null, ref size) == uint.MaxValue || size is 0 or > 1024 * 1024) return;
        var blob = new byte[size];
        fixed (byte* p = blob)
        {
            if (GetRawInputDeviceInfoW(handle, PreparsedData, p, ref size) == uint.MaxValue) return;
        }
        if (HidTouchpadDevice.TryCreate(handle, blob, _frame) is { } device)
            _devices.Add(handle, device);
    }

    private nint WindowProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case 0x00ff when (wParam & 0xff) == 0 && GetForegroundWindow() == window: // WM_INPUT, RIM_INPUT
                ReadInput(lParam);
                break;
            case 0x00fe when wParam == 1: // WM_INPUT_DEVICE_CHANGE, GIDC_ARRIVAL
                AddDevice(lParam);
                break;
            case 0x00fe when wParam == 2:
                _otherDevices.Remove(lParam);
                if (_devices.Remove(lParam, out var device)) device.Cancel(notifyIdle: true);
                break;
            case 0x0006 when (wParam & 0xffff) == 0: // WM_ACTIVATE, WA_INACTIVE
            case 0x001f: // WM_CANCELMODE
                foreach (var item in _devices.Values) item.Cancel(notifyIdle: true);
                break;
            case 0x0082: // WM_NCDESTROY
                Dispose();
                break;
        }
        // Foreground WM_INPUT must reach DefWindowProc for USER32 to release its buffer.
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ReadInput(nint raw)
    {
        const uint input = 0x10000003;
        uint headerSize = (uint)sizeof(RawHeader);
        RawHeader header = default;
        uint size = headerSize;
        if (GetRawInputData(raw, 0x10000005 /* RID_HEADER */, &header, ref size, headerSize) != headerSize ||
            header.Type != 2 || header.Size < headerSize + 8 || header.Size > 1024 * 1024) return;
        HidTouchpadDevice? source = null;
        if (header.Device != 0 && !_devices.TryGetValue(header.Device, out source))
        {
            AddDevice(header.Device);
            if (!_devices.TryGetValue(header.Device, out source)) return;
        }
        size = header.Size;
        if (size > _buffer.Length) Array.Resize(ref _buffer, (int)size);
        fixed (byte* buffer = _buffer)
        {
            uint read = GetRawInputData(raw, input, buffer, ref size, headerSize);
            if (read != header.Size) return;
            byte* hid = buffer + headerSize;
            uint bytes = *(uint*)hid, number = *(uint*)(hid + 4);
            if (bytes == 0 || (ulong)bytes * number > read - headerSize - 8) return;
            byte* report = hid + 8;
            for (uint i = 0; i < number; i++, report += bytes)
            {
                // Some Precision Touchpads report a null hDevice. Only use an unambiguous descriptor.
                var device = source ?? MatchAnonymousDevice(report[0], bytes);
                device?.Read(report, bytes);
            }
        }
    }

    private HidTouchpadDevice? MatchAnonymousDevice(byte reportId, uint bytes)
    {
        HidTouchpadDevice? match = null;
        foreach (var device in _devices.Values)
        {
            if (!device.Accepts(reportId, bytes)) continue;
            if (match != null) return null;
            match = device;
        }
        return match;
    }

    public void Dispose()
    {
        if (!_attached) return;
        _attached = false;
        RemoveWindowSubclass(_window, _procedure, 1);
        if (_ownsRegistration && TryGetRegistration(out var registered) &&
            registered.Target == _window && (registered.Flags & ~DeviceNotify) == 0)
        {
            var remove = new RawDevice { Page = Digitizer, Usage = Touchpad, Flags = Remove };
            RegisterRawInputDevices(&remove, 1, (uint)sizeof(RawDevice));
        }
        foreach (var device in _devices.Values) device.Cancel();
        _devices.Clear();
        _otherDevices.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { internal ushort Page, Usage; internal uint Flags; internal nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceListItem { internal nint Handle; internal uint Type; }
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct DeviceInformation
    {
        [FieldOffset(0)] internal uint Size;
        [FieldOffset(4)] internal uint Type;
        [FieldOffset(20)] internal ushort Page;
        [FieldOffset(22)] internal ushort Usage;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader { internal uint Type, Size; internal nint Device; internal nuint Param; }
    private delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool RegisterRawInputDevices(RawDevice* devices, uint count, uint size);
    [DllImport("user32", SetLastError = true)] private static extern uint GetRegisteredRawInputDevices(RawDevice* devices, ref uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputDeviceList(DeviceListItem* devices, ref uint count, uint size);
    [DllImport("user32", ExactSpelling = true)] private static extern uint GetRawInputDeviceInfoW(nint device, uint cmd, void* output, ref uint size);
    [DllImport("user32")] private static extern uint GetRawInputData(nint raw, uint cmd, void* output, ref uint size, uint headerSize);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
