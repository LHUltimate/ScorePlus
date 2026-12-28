using System.Runtime.InteropServices;

namespace Scoreboard.Desktop;

/// <summary>
/// Generic USB HID game controller / button box reader. Any HID top-level collection that reports
/// buttons or axes as a joystick, game pad, multi-axis controller or vendor-defined button box
/// (programmable keypads, foot pedals, button panels, gamepad-style switcher boxes) is opened and
/// its buttons and axes become events for the switcher. Elgato Stream Deck and Loupedeck panels are
/// skipped here because they have their own drivers, and mice, keyboards and keypads are skipped so
/// normal input devices are not captured.
/// <para>
/// The device is read on its own background thread with blocking ReadFile calls; the buttons are
/// read with HidP_GetUsages (all link collections) and up to eight absolute axes (X, Y, Z, Rx,
/// Slider, Dial, Ry, Rz) with HidP_GetUsageValue. A physical device is opened once per process
/// and shared between the switcher console and the replay controller input. Nothing in this
/// class was tested on real hardware; every method is defensive and a missing, busy or unplugged
/// device simply does nothing.
/// </para>
/// </summary>
public sealed class UsbHidController : IDisposable
{
    const ushort ElgatoVendor = 0x0FD9;
    const ushort LoupedeckVendor = 0x2EC2;
    // Razer Stream Controllers share Razer's vendor id with gamepads, so only those two products
    // are skipped (Razer gamepads stay usable as generic controllers).
    const ushort RazerVendor = 0x1532;
    const ushort RazerStreamController = 0x0D06;
    const ushort RazerStreamControllerX = 0x0D09;

    const int HIDP_STATUS_SUCCESS = 0x00110000;
    const ushort ButtonUsagePage = 0x09;

    // One physical device is opened only once per process. The switcher console and the replay
    // controller input both call Discover(); a shared controller multicasts its events to both
    // callers and closes the handle only when the last caller disposes it. This prevents a
    // gamepad from being opened twice (which makes both readers miss input on many devices).
    static readonly object PoolGate = new();
    static readonly Dictionary<string, UsbHidController> Pool = new(StringComparer.OrdinalIgnoreCase);

    readonly string _name;
    readonly string _devicePath;
    int _owners = 1;
    readonly IntPtr _handle;
    readonly IntPtr _preparsed;
    readonly int _inputLength;
    readonly int _buttonCount;
    readonly int _axisCount;
    readonly (ushort UsagePage, ushort Usage, int LogicalMin, int LogicalMax)[] _axisCaps;
    readonly Dictionary<ushort, int> _buttonIndex = new();
    readonly bool[] _buttons;
    readonly double[] _axes;
    readonly Thread _readThread;
    volatile bool _open;
    volatile bool _disposed;

    UsbHidController(string name, string devicePath, IntPtr handle, IntPtr preparsed, int inputLength,
        Dictionary<ushort, int> buttonIndex, int buttonCount,
        (ushort UsagePage, ushort Usage, int LogicalMin, int LogicalMax)[] axisCaps)
    {
        _name = name;
        _devicePath = devicePath ?? "";
        _handle = handle;
        _preparsed = preparsed;
        _inputLength = inputLength;
        _buttonIndex = buttonIndex;
        _buttonCount = buttonCount;
        _axisCount = axisCaps.Length;
        _axisCaps = axisCaps;
        _buttons = new bool[buttonCount];
        _axes = new double[axisCaps.Length];
        _open = true;
        _readThread = new Thread(ReadLoop) { IsBackground = true, Name = $"USB HID {name} input" };
        _readThread.Start();
    }

    /// <summary>Product name the device reports, or a usage description when it has none.</summary>
    public string Name => _name;

    /// <summary>Stable Windows device-interface path, used to share one open handle between inputs.</summary>
    public string DeviceKey => _devicePath;

    /// <summary>Number of 0-based button indices this device reports.</summary>
    public int ButtonCount => _buttonCount;

    /// <summary>Number of 0-based axes this device reports (at most 8), each 0..1.</summary>
    public int AxisCount => _axisCount;

    /// <summary>The HID usage name of an axis: X, Y, Z, Rx, Ry, Rz, Slider or Dial.</summary>
    public string AxisName(int axis) => axis >= 0 && axis < _axisCaps.Length
        ? _axisCaps[axis].Usage switch
        {
            0x30 => "X", 0x31 => "Y", 0x32 => "Z", 0x33 => "Rx",
            0x34 => "Ry", 0x35 => "Rz", 0x36 => "Slider", 0x37 => "Dial",
            _ => "Axis " + (axis + 1)
        }
        : "";

    /// <summary>True while the device is open and its read loop is running.</summary>
    public bool IsOpen => _open && !_disposed;

    /// <summary>Raised on the reader thread when a button changes: 0-based index and pressed state.</summary>
    public event Action<int, bool>? ButtonChanged;

    /// <summary>Raised on the reader thread when an axis moves: 0-based axis index and normalized value 0..1.</summary>
    public event Action<int, double>? AxisChanged;

    /// <summary>
    /// Finds and opens every connected USB HID joystick, game pad, multi-axis controller or
    /// vendor-defined HID button box that has at least one button or axis. Never throws; caller
    /// owns the returned devices and must dispose them.
    /// </summary>
    public static IReadOnlyList<UsbHidController> Discover()
    {
        var found = new List<UsbHidController>();
        lock (PoolGate)
        {
            var paths = EnumerateHidPaths();
            foreach (var path in paths)
            {
                if (Pool.TryGetValue(path, out var existing) && existing.IsOpen)
                {
                    // Another input already owns this physical device: share its reader.
                    existing._owners++;
                    found.Add(existing);
                    continue;
                }
                IntPtr handle = IntPtr.Zero;
            IntPtr preparsed = IntPtr.Zero;
            try
            {
                handle = OpenDevice(path);
                if (handle == IntPtr.Zero) continue;
                var attributes = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                if (!HidD_GetAttributes(handle, ref attributes))
                {
                    CloseHandle(handle);
                    continue;
                }
                if (attributes.VendorID == ElgatoVendor || attributes.VendorID == LoupedeckVendor
                    || (attributes.VendorID == RazerVendor
                        && attributes.ProductID is RazerStreamController or RazerStreamControllerX))
                {
                    CloseHandle(handle);
                    continue;
                }
                if (!HidD_GetPreparsedData(handle, out preparsed) || preparsed == IntPtr.Zero)
                {
                    CloseHandle(handle);
                    continue;
                }
                if (HidP_GetCaps(preparsed, out var caps) != HIDP_STATUS_SUCCESS)
                {
                    FreePreparsed(preparsed);
                    CloseHandle(handle);
                    continue;
                }
                if (!IsSupportedCollection(caps))
                {
                    FreePreparsed(preparsed);
                    CloseHandle(handle);
                    continue;
                }
                if (caps.InputReportByteLength == 0 || caps.NumberInputButtonCaps == 0 && caps.NumberInputValueCaps == 0)
                {
                    FreePreparsed(preparsed);
                    CloseHandle(handle);
                    continue;
                }
                var buttonIndex = ReadButtonMap(preparsed, caps.NumberInputButtonCaps);
                var axisCaps = ReadAxisCaps(preparsed, caps.NumberInputValueCaps);
                if (buttonIndex.Count == 0 && axisCaps.Length == 0)
                {
                    FreePreparsed(preparsed);
                    CloseHandle(handle);
                    continue;
                }
                var name = ReadProductName(handle);
                if (name.Length == 0) name = DescribeUsage(caps);
                var controller = new UsbHidController(name, path, handle, preparsed, caps.InputReportByteLength,
                    buttonIndex, buttonIndex.Count, axisCaps);
                Pool[path] = controller;
                found.Add(controller);
                handle = IntPtr.Zero;
                preparsed = IntPtr.Zero;
                }
                catch
                {
                    if (preparsed != IntPtr.Zero) FreePreparsed(preparsed);
                    if (handle != IntPtr.Zero) CloseHandle(handle);
                }
            }
        }
        return found;
    }

    static void FreePreparsed(IntPtr preparsed)
    {
        try { HidD_FreePreparsedData(preparsed); } catch { }
    }

    /// <summary>Only joystick, game pad, multi-axis and vendor-defined button-box collections are accepted.</summary>
    static bool IsSupportedCollection(HIDP_CAPS caps)
    {
        // Generic Desktop: joystick (4), game pad (5), multi-axis controller (8).
        if (caps.UsagePage == 0x01 && caps.Usage is 0x04 or 0x05 or 0x08) return true;
        // Mice (2), keyboards (6) and keypads (7) are never captured.
        if (caps.UsagePage == 0x01 && caps.Usage is 0x02 or 0x06 or 0x07) return false;
        // Vendor-defined top-level collections (programmable button boxes) are accepted when they
        // carry buttons; their axes are ignored below unless they use the generic desktop page.
        if (caps.UsagePage >= 0xFF00 && caps.NumberInputButtonCaps > 0) return true;
        return false;
    }

    static string DescribeUsage(HIDP_CAPS caps) => caps.UsagePage == 0x01
        ? caps.Usage switch
        {
            0x04 => "USB HID joystick",
            0x05 => "USB HID game pad",
            0x08 => "USB HID multi-axis controller",
            _ => "USB HID controller"
        }
        : "USB HID button box";

    /// <summary>Maps every input button usage on page 0x09 to a stable 0-based index in report order.</summary>
    static Dictionary<ushort, int> ReadButtonMap(IntPtr preparsed, int capCount)
    {
        var map = new Dictionary<ushort, int>();
        if (capCount <= 0) return map;
        var caps = new HIDP_BUTTON_CAPS[Math.Min(capCount, 64)];
        var length = (ushort)caps.Length;
        if (HidP_GetButtonCaps(0, caps, ref length, preparsed) != HIDP_STATUS_SUCCESS) return map;
        for (var index = 0; index < length && index < caps.Length; index++)
        {
            var cap = caps[index];
            if (cap.UsagePage != ButtonUsagePage) continue;
            if (cap.IsRange != 0)
            {
                var min = cap.U0;
                var max = cap.U1;
                if (max < min || max - min > 512) continue;
                for (var usage = (int)min; usage <= max && map.Count < 128; usage++)
                    if (!map.ContainsKey((ushort)usage)) map[(ushort)usage] = map.Count;
            }
            else if (map.Count < 128 && !map.ContainsKey(cap.U0))
            {
                map[cap.U0] = map.Count;
            }
        }
        return map;
    }

    /// <summary>Picks up to eight generic desktop axes: X, Y, Z, Rx, Slider, Dial, then Ry and Rz.</summary>
    static (ushort UsagePage, ushort Usage, int LogicalMin, int LogicalMax)[] ReadAxisCaps(IntPtr preparsed, int capCount)
    {
        var result = new List<(ushort, ushort, int, int)>();
        if (capCount <= 0) return [];
        var caps = new HIDP_VALUE_CAPS[Math.Min(capCount, 64)];
        var length = (ushort)caps.Length;
        if (HidP_GetValueCaps(0, caps, ref length, preparsed) != HIDP_STATUS_SUCCESS) return [];
        // Keep the first four indices stable for the switcher's generic-hid profile (X, Y, Z, Rx),
        // then add twist/throttle axes used by joysticks and HOTAS controllers.
        var wanted = new ushort[] { 0x30, 0x31, 0x32, 0x33, 0x36, 0x37, 0x34, 0x35 };
        foreach (var usageWanted in wanted)
        {
            if (result.Count >= 8) break;
            for (var index = 0; index < length && index < caps.Length; index++)
            {
                var cap = caps[index];
                if (cap.UsagePage != 0x01 || cap.IsRange != 0) continue;
                if (cap.U0 != usageWanted) continue;
                if (cap.LogicalMax <= cap.LogicalMin) continue;
                result.Add((cap.UsagePage, cap.U0, cap.LogicalMin, cap.LogicalMax));
                break;
            }
        }
        return [.. result];
    }

    static string ReadProductName(IntPtr handle)
    {
        try
        {
            var buffer = new byte[512];
            if (!HidD_GetProductString(handle, buffer, (uint)buffer.Length)) return "";
            var text = System.Text.Encoding.Unicode.GetString(buffer);
            var end = text.IndexOf('\0');
            if (end >= 0) text = text[..end];
            return text.Trim();
        }
        catch { return ""; }
    }

    // ---------------------------------------------------------------------------------------------
    // Input reports
    // ---------------------------------------------------------------------------------------------

    void ReadLoop()
    {
        var buffer = new byte[Math.Max(1, _inputLength)];
        while (!_disposed && _open)
        {
            int read;
            try
            {
                if (!ReadFile(_handle, buffer, buffer.Length, out read, IntPtr.Zero)) break;
            }
            catch { break; }
            if (read <= 0) break;
            try { ParseInput(buffer, read); } catch { }
        }
        _open = false;
    }

    void ParseInput(byte[] report, int length)
    {
        // Buttons: HidP_GetUsages with LinkCollection 0 returns usages from every link collection
        // on the requested page, so multi-collection gamepads are read in one call.
        if (_buttonCount > 0)
        {
            var usages = new ushort[256];
            var usageLength = (ushort)usages.Length;
            var status = HidP_GetUsages(0, ButtonUsagePage, 0, usages, ref usageLength, _preparsed, report, length);
            if (status == HIDP_STATUS_SUCCESS)
            {
                var pressed = new bool[_buttonCount];
                for (var index = 0; index < usageLength && index < usages.Length; index++)
                {
                    if (_buttonIndex.TryGetValue(usages[index], out var button) && button >= 0 && button < pressed.Length)
                        pressed[button] = true;
                }
                for (var button = 0; button < _buttonCount; button++)
                {
                    if (pressed[button] == _buttons[button]) continue;
                    _buttons[button] = pressed[button];
                    try { ButtonChanged?.Invoke(button, pressed[button]); } catch { }
                }
            }
        }
        // Axes: normalized 0..1 from the usage's logical minimum and maximum.
        for (var axis = 0; axis < _axisCaps.Length; axis++)
        {
            var cap = _axisCaps[axis];
            var status = HidP_GetUsageValue(0, cap.UsagePage, 0, cap.Usage, out var raw, _preparsed, report, length);
            if (status != HIDP_STATUS_SUCCESS) continue;
            var range = (double)cap.LogicalMax - cap.LogicalMin;
            if (range <= 0) continue;
            // A signed logical range arrives sign-extended in the 32-bit value; a negative logical
            // minimum (for example a centred joystick axis from -127..127) is read as signed.
            var rawValue = cap.LogicalMin < 0 ? unchecked((int)raw) : (double)raw;
            var value = Math.Clamp((rawValue - cap.LogicalMin) / range, 0, 1);
            if (Math.Abs(value - _axes[axis]) < 0.01) continue;
            _axes[axis] = value;
            try { AxisChanged?.Invoke(axis, value); } catch { }
        }
    }

    /// <summary>Releases this caller's share of the controller; the handle closes when the last owner calls Dispose. Safe to call more than once.</summary>
    public void Dispose()
    {
        lock (PoolGate)
        {
            if (_owners > 1)
            {
                _owners--;
                return;
            }
            _owners = 0;
            if (_devicePath.Length > 0 && Pool.TryGetValue(_devicePath, out var pooled) && ReferenceEquals(pooled, this))
                Pool.Remove(_devicePath);
            if (_disposed) return;
            _disposed = true;
            _open = false;
            try { CancelIoEx(_handle, IntPtr.Zero); } catch { }
            try { CloseHandle(_handle); } catch { }
            try { FreePreparsed(_preparsed); } catch { }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Windows HID (SetupAPI / hid.dll / kernel32)
    // ---------------------------------------------------------------------------------------------

    static List<string> EnumerateHidPaths()
    {
        var paths = new List<string>();
        IntPtr deviceInfo = IntPtr.Zero;
        try
        {
            HidD_GetHidGuid(out var hidGuid);
            deviceInfo = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (deviceInfo == IntPtr.Zero || deviceInfo == new IntPtr(-1)) return paths;
            var interfaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfo, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetailW(deviceInfo, ref interfaceData, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required == 0) continue;
                var detail = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize is 8 on 64-bit Windows (uint cbSize + padding + IntPtr path); the path
                    // string starts right after the pointer-sized field.
                    Marshal.WriteInt32(detail, 0, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(deviceInfo, ref interfaceData, detail, required, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, IntPtr.Size == 8 ? 8 : 4));
                    if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        catch { }
        finally
        {
            if (deviceInfo != IntPtr.Zero && deviceInfo != new IntPtr(-1)) SetupDiDestroyDeviceInfoList(deviceInfo);
        }
        return paths;
    }

    static IntPtr OpenDevice(string path)
    {
        try
        {
            var handle = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle == new IntPtr(-1)) handle = IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                // Some HID stacks only grant write access when read/write is asked for together.
                handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (handle == new IntPtr(-1)) handle = IntPtr.Zero;
            }
            return handle;
        }
        catch { return IntPtr.Zero; }
    }

    const uint DIGCF_PRESENT = 0x00000002;
    const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x00000001;
    const uint FILE_SHARE_WRITE = 0x00000002;
    const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    /// <summary>HIDP_BUTTON_CAPS (hidpi.h, current SDK layout; the union is split into U0..U7).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_BUTTON_CAPS
    {
        public ushort UsagePage;
        public byte ReportID;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public ushort ReportCount;
        public ushort Reserved2;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)]
        public uint[] Reserved;
        public ushort U0; // UsageMin / Usage
        public ushort U1; // UsageMax / Reserved1
        public ushort U2; // StringMin / StringIndex
        public ushort U3; // StringMax / Reserved2
        public ushort U4; // DesignatorMin / DesignatorIndex
        public ushort U5; // DesignatorMax / Reserved3
        public ushort U6; // DataIndexMin / DataIndex
        public ushort U7; // DataIndexMax / Reserved4
    }

    /// <summary>HIDP_VALUE_CAPS (hidpi.h; the union is split into U0..U7).</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage;
        public byte ReportID;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)]
        public ushort[] Reserved2;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        public ushort U0; // UsageMin / Usage
        public ushort U1;
        public ushort U2;
        public ushort U3;
        public ushort U4;
        public ushort U5;
        public ushort U6;
        public ushort U7;
    }

    [DllImport("hid.dll")]
    static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll")]
    static extern bool HidD_GetAttributes(IntPtr device, ref HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll")]
    static extern bool HidD_GetPreparsedData(IntPtr device, out IntPtr preparsedData);
    [DllImport("hid.dll")]
    static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    static extern bool HidD_GetProductString(IntPtr device, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);
    [DllImport("hid.dll")]
    static extern int HidP_GetButtonCaps(int reportType, [Out] HIDP_BUTTON_CAPS[] caps, ref ushort capsLength, IntPtr preparsedData);
    [DllImport("hid.dll")]
    static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] caps, ref ushort capsLength, IntPtr preparsedData);
    [DllImport("hid.dll")]
    static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, [Out] ushort[] usageList,
        ref ushort usageLength, IntPtr preparsedData, byte[] report, int reportLength);
    [DllImport("hid.dll")]
    static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
        out uint usageValue, IntPtr preparsedData, byte[] report, int reportLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfo, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
        uint interfaceIndex, ref SP_DEVICE_INTERFACE_DATA interfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfo, ref SP_DEVICE_INTERFACE_DATA interfaceData,
        IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation,
        uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr handle, byte[] buffer, int bytesToRead, out int bytesRead, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(IntPtr handle, IntPtr overlapped);
}
