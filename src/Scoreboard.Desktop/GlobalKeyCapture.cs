using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Scoreboard.Desktop;

/// <summary>
/// Global keyboard capture for keyboard-class USB button panels (X-Keys boxes, macro pads, extra
/// numeric keypads, a Stream Deck in keyboard mode) while a ScorePlus window is in front. A low
/// level keyboard hook (WH_KEYBOARD_LL) runs on its own STA thread with a message loop.
/// <para>
/// Keys are never swallowed: every hook callback goes on to CallNextHookEx, so Windows typing is
/// unchanged. An event is raised only when the foreground window belongs to this process, Ctrl and
/// Alt are not held, and no text input field has keyboard focus; the key name is the WPF
/// <see cref="Key"/> enum name used by the switcher's <c>key:</c> controls (for example "F5",
/// "D1", "NumPad1"). Injected key presses and auto-repeat key-down messages are ignored, and a
/// press is always paired with one release. Events are raised on the WPF dispatcher, so no event
/// is raised when the application (and its dispatcher) has gone away. The hook is defensive: a
/// failure leaves <see cref="IsActive"/> false and never throws.
/// </para>
/// </summary>
public sealed class GlobalKeyCapture : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100;
    const int WM_KEYUP = 0x0101;
    const int WM_SYSKEYDOWN = 0x0104;
    const int WM_SYSKEYUP = 0x0105;
    const int WM_QUIT = 0x0012;
    const uint LLKHF_INJECTED = 0x10;
    const uint LLKHF_LOWER_IL_INJECTED = 0x02;

    // Keys that change the meaning of another key; tracked for Ctrl/Alt suppression but never
    // raised themselves.
    static readonly HashSet<int> ModifierKeys =
    [
        0x10, 0x11, 0x12, // Shift, Control, Alt
        0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, // left/right Shift, Control, Alt
        0x5B, 0x5C, 0x5D // left/right Windows, Apps
    ];

    readonly object _gate = new();
    readonly Dictionary<long, bool> _down = new(); // hook-installed key id -> true; guards repeats
    readonly HashSet<long> _raised = new();        // key ids whose press event was posted
    readonly ManualResetEventSlim _ready = new(false);
    Thread? _thread;
    uint _threadId;
    IntPtr _hook;
    HookProc? _hookProc;
    volatile bool _wanted;
    volatile bool _active;
    volatile bool _disposed;

    /// <summary>True while the keyboard hook is installed and its message loop is running.</summary>
    public bool IsActive => _active && !_disposed;

    /// <summary>
    /// Raised on the WPF dispatcher thread: the key name without the "key:" prefix (WPF
    /// <see cref="Key"/> enum name) and true for press, false for release. Only keys pressed while
    /// a ScorePlus window is in front and no text field has focus are raised.
    /// </summary>
    public event Action<string, bool>? KeyChanged;

    /// <summary>Creates the capture without installing the hook; call <see cref="Start"/> to hook.</summary>
    public GlobalKeyCapture() { }

    /// <summary>Installs the low level keyboard hook on its own STA thread with a message loop. Safe to call twice.</summary>
    public void Start()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_thread is not null) { _wanted = true; return; }
            _wanted = true;
            _ready.Reset();
            _thread = new Thread(HookThread) { IsBackground = true, Name = "ScorePlus global key capture" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
        try { _ready.Wait(2000); } catch { }
    }

    /// <summary>Removes the hook and stops the hook thread. Safe to call when not started.</summary>
    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            _wanted = false;
            thread = _thread;
            _thread = null;
        }
        if (thread is not null)
        {
            try { if (_threadId != 0) PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { }
            try { if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(1500); } catch { }
        }
        try { _ready.Reset(); } catch { }
        _active = false;
        _threadId = 0;
        lock (_gate)
        {
            _down.Clear();
            _raised.Clear();
        }
    }

    /// <summary>Removes the hook and closes the capture. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    void HookThread()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _hookProc = HookCallback;
            var module = GetModuleHandleW(null);
            _hook = SetWindowsHookExW(WH_KEYBOARD_LL, _hookProc, module, 0);
            _active = _hook != IntPtr.Zero;
        }
        catch
        {
            _active = false;
            _hook = IntPtr.Zero;
        }
        finally
        {
            try { _ready.Set(); } catch { }
        }
        if (_hook == IntPtr.Zero)
        {
            _active = false;
            return;
        }
        try
        {
            while (GetMessageW(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                try { TranslateMessage(ref message); DispatchMessageW(ref message); } catch { }
                if (!_wanted) break;
            }
        }
        catch { }
        try { UnhookWindowsHookEx(_hook); } catch { }
        _hook = IntPtr.Zero;
        _active = false;
    }

    IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && _wanted && !_disposed)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                HandleHook((int)wParam, info);
            }
        }
        catch { }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    void HandleHook(int message, KBDLLHOOKSTRUCT info)
    {
        var vk = (int)info.vkCode;
        if (vk == 0 || vk == 0xFF) return;
        var isDown = message is WM_KEYDOWN or WM_SYSKEYDOWN;
        var isUp = message is WM_KEYUP or WM_SYSKEYUP;
        if (!isDown && !isUp) return;
        // Injected key presses (remote control tools, automation, other apps) are ignored.
        if ((info.flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0) return;
        // Extend the key id with the scan code so two keyboards that share a virtual key (main
        // keyboard and a macro pad both sending 'A') stay separate presses and releases.
        var keyId = ((long)vk << 16) | (info.scanCode & 0xFFFF);
        if (isDown)
        {
            bool first;
            lock (_gate) first = _down.TryAdd(keyId, true);
            if (!first) return; // auto-repeat key-down
            if (ModifierKeys.Contains(vk)) return;
            if (ControlOrAltHeld(vk)) return;
            if (!ForegroundIsOurs()) return;
            if (!PostKey(vk, pressed: true, keyId)) return;
            lock (_gate) _raised.Add(keyId);
        }
        else
        {
            lock (_gate) _down.Remove(keyId);
            if (ModifierKeys.Contains(vk)) return;
            bool wasRaised;
            lock (_gate) wasRaised = _raised.Remove(keyId);
            if (!wasRaised) return;
            PostKey(vk, pressed: false, keyId);
        }
    }

    // Ctrl or Alt currently held: checked with GetAsyncKeyState so the state is right even when
    // this capture started while a modifier was already down. The key itself is never a modifier
    // here (those return before this check).
    static bool ControlOrAltHeld(int vk)
    {
        var control = (GetAsyncKeyState(0x11) & 0x8000) != 0 || vk is 0xA2 or 0xA3;
        var alt = (GetAsyncKeyState(0x12) & 0x8000) != 0 || vk is 0xA4 or 0xA5;
        return control || alt;
    }

    static bool ForegroundIsOurs()
    {
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out var processId);
            return processId == (uint)Environment.ProcessId;
        }
        catch { return false; }
    }

    /// <summary>
    /// True when the WPF keyboard focus is in a text field (text box, rich text box, password box or
    /// an editable combo box's text box). Must run on the WPF dispatcher.
    /// </summary>
    static bool IsTextEntryFocused()
    {
        try
        {
            var focused = Keyboard.FocusedElement;
            if (focused is TextBoxBase || focused is PasswordBox) return true;
            if (focused is ComboBox combo && combo.IsEditable) return true;
            return false;
        }
        catch { return true; }
    }

    /// <summary>Maps the virtual key to the WPF Key name and posts the event to the dispatcher.</summary>
    bool PostKey(int vk, bool pressed, long keyId)
    {
        try
        {
            var key = KeyInterop.KeyFromVirtualKey(vk);
            if (key == Key.None) return false;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            var name = key.ToString();
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                try
                {
                    if (_disposed) return;
                    if (pressed && IsTextEntryFocused())
                    {
                        // The key went to a text field: forget it so the release is not raised either.
                        lock (_gate) _raised.Remove(keyId);
                        return;
                    }
                    KeyChanged?.Invoke(name, pressed);
                }
                catch { }
            }));
            return true;
        }
        catch { return false; }
    }

    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
