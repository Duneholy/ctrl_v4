using System.Runtime.InteropServices;
using System.Windows.Automation;
using static CtrlWheel.Native;

namespace CtrlWheel;

/// <summary>
/// Watches Ctrl+V without ever breaking it.
///
/// When V goes down with Ctrl held (and no Alt/Shift/Win), the V is held back for a moment:
///   • V comes up before the hold time → a normal Ctrl+V is sent straight away (V down + up, plus Ctrl if
///     you'd already let go of it), so a quick paste behaves exactly as before, a few ms after the key-up.
///   • Another key goes down first (fast typing: Ctrl+V, Enter) → the paste is sent first and that key is
///     re-sent right after it, so the order never changes.
///   • V is still down at the hold time → the wheel opens; key repeats are swallowed; letting go of V (or a
///     left click) picks, Esc or a right click cancels.
///
/// Everything injected (our own paste, any other tool's) goes straight through.
/// Nothing is held back when CtrlWheel is off, when the clipboard has nothing the wheel can use, or
/// (at the moment the wheel would open) in a password field: then you just get the normal paste.
///
/// The hooks live on their own thread with its own message loop, so the wheel's animations on the UI
/// thread can never make Windows drop them for being slow.
/// </summary>
internal sealed class CtrlVHook : IDisposable
{
    const int VK_V = 0x56, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
    /// <summary>Marks CtrlWheel's own SendInput keys.</summary>
    static readonly IntPtr Mine = new(0x9A57E);
    static readonly IntPtr TestMark = new(0x7E57AB1E);

    enum State { Idle, Pending, Open, Consumed }

    readonly object _gate = new();
    readonly HookProc _keyProc, _mouseProc;   // kept so the GC can't collect them while Windows holds them
    readonly Thread _thread;
    uint _threadId;
    IntPtr _keyHook, _mouseHook;
    Timer? _timer;

    State _state;
    int _gen;
    int _swallowKeyUp;          // a key whose next key-up we keep (Esc after a cancel)
    bool _swallowMouseUp;
    volatile int _password;     // -1 unknown, 0 no, 1 yes (for the current press)

    /// <summary>Wheel should open (on the hook's timer thread; marshal it).</summary>
    public event Action? Open;
    /// <summary>V let go (false) or a left click (true) while the wheel is up.</summary>
    public event Action<bool>? Release;
    /// <summary>Esc or right click while the wheel is up.</summary>
    public event Action? Cancel;

    public CtrlVHook()
    {
        _keyProc = OnKey;
        _mouseProc = OnMouse;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, GetModuleHandle(null), 0);
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
            ready.Set();
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) { }
            if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        }) { IsBackground = true, Name = "CtrlWheel hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(3000);
        Log.Write(_keyHook != IntPtr.Zero ? "keyboard hook on" : $"keyboard hook failed ({Marshal.GetLastWin32Error()})");

        // UI Automation is slow the very first time; warm it up so the first password check is quick.
        Task.Run(() => { try { _ = AutomationElement.FocusedElement; } catch { } });
    }

    // Snapshot of the settings the hook needs (set from the UI thread).
    public volatile bool Enabled = true;
    public volatile int HoldMs = 300;
    public volatile bool TextSections = true;

    // ---- the keyboard ----------------------------------------------------------------------------------
    // Keep this fast: Windows quietly removes a low-level hook that takes too long.

    IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code < 0) return CallNextHookEx(IntPtr.Zero, code, w, l);
        try
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
            // Injected keys pass straight through — except ones carrying the test marker, which the test
            // scripts use to stand in for real key presses (nothing else sends that value).
            if ((k.flags & LLKHF_INJECTED) != 0 && k.extra != TestMark) return CallNextHookEx(IntPtr.Zero, code, w, l);
            int msg = (int)w, vk = (int)k.vkCode;
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN, up = msg is WM_KEYUP or WM_SYSKEYUP;

            lock (_gate)
            {
                if (up && _swallowKeyUp == vk) { _swallowKeyUp = 0; return 1; }

                switch (_state)
                {
                    case State.Idle:
                        if (vk == VK_V && down && Wanted())
                        {
                            _state = State.Pending;
                            int gen = ++_gen;
                            _password = -1;
                            CheckPassword(gen);
                            _timer?.Dispose();
                            _timer = new Timer(_ => HoldReached(gen), null, HoldMs, Timeout.Infinite);
                            return 1;
                        }
                        break;

                    case State.Pending:
                        if (vk == VK_V)
                        {
                            if (up) { _state = State.Idle; _timer?.Dispose(); SendPaste(); }
                            return 1;                                           // repeats too
                        }
                        if (down && vk is not (VK_CONTROL or VK_LCONTROL or VK_RCONTROL))
                        {
                            // Typing on before letting go of V: paste first, then this key, so the order holds.
                            _state = State.Consumed;
                            _timer?.Dispose();
                            SendPaste(new KeyAgain((ushort)vk, (ushort)k.scanCode, (k.flags & LLKHF_EXTENDED) != 0));
                            return 1;
                        }
                        break;

                    case State.Consumed:
                        if (vk == VK_V)
                        {
                            if (up) _state = State.Idle;
                            return 1;
                        }
                        break;

                    case State.Open:
                        if (vk == VK_V)
                        {
                            if (up) { _state = State.Idle; Release?.Invoke(false); }
                            return 1;
                        }
                        if (vk == VK_ESCAPE)
                        {
                            if (down) { _state = State.Consumed; _swallowKeyUp = VK_ESCAPE; Cancel?.Invoke(); }
                            return 1;
                        }
                        break;
                }
            }
        }
        catch (Exception ex) { lock (_gate) _state = State.Idle; Log.Write($"hook: {ex.GetType().Name}"); }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            int msg = (int)w;
            lock (_gate)
            {
                if (_swallowMouseUp && msg is WM_LBUTTONUP or WM_RBUTTONUP) { _swallowMouseUp = false; return 1; }
                if (_state == State.Open && msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
                {
                    _state = State.Consumed;       // V is still down: its key-up is ours
                    _swallowMouseUp = true;
                    if (msg == WM_LBUTTONDOWN) Release?.Invoke(true); else Cancel?.Invoke();
                    return 1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    /// <summary>Only Ctrl+V on its own, only when on, and only when the clipboard holds text a section can use.</summary>
    bool Wanted()
    {
        if (!Enabled) return false;
        if (!Down(VK_CONTROL)) return false;
        if (Down(0x10) || Down(0x12) || Down(0x5B) || Down(0x5C)) return false;    // Shift / Alt / Win: someone else's shortcut
        return IsClipboardFormatAvailable(CF_UNICODETEXT) && TextSections;
    }

    void HoldReached(int gen)
    {
        lock (_gate)
        {
            if (_state != State.Pending || gen != _gen) return;
            if (_password == 1)
            {
                _state = State.Consumed;
                SendPaste();
                Log.Write("password field: normal paste");
                return;
            }
            _state = State.Open;
        }
        Open?.Invoke();
    }

    /// <summary>The wheel couldn't open after all (nothing usable on the clipboard): paste normally instead.</summary>
    public void PasteNormally()
    {
        lock (_gate)
            if (_state == State.Open) _state = State.Consumed;
        Task.Run(SendPaste);   // off the UI thread (see Paster.Paste)
    }

    /// <summary>True while V is still held for the wheel.</summary>
    public bool Holding { get { lock (_gate) return _state == State.Open; } }

    void CheckPassword(int gen)
    {
        try
        {
            if (IsClassicPasswordBox(FocusedControl())) { _password = 1; return; }
        }
        catch { }
        Task.Run(() =>
        {
            bool pw = false;
            try { pw = AutomationElement.FocusedElement?.Current.IsPassword ?? false; } catch { }
            if (gen == _gen) _password = pw ? 1 : 0;
        });
    }

    // ---- sending -------------------------------------------------------------------------------------

    readonly record struct KeyAgain(ushort Vk, ushort Scan, bool Extended);

    /// <summary>A plain Ctrl+V into whatever has the focus (Ctrl added only if it isn't held right now).</summary>
    public static void SendPaste() => SendPaste(null);

    static void SendPaste(KeyAgain? then)
    {
        bool ctrl = Down(VK_CONTROL);
        var list = new List<INPUT>(8);
        if (!ctrl) list.Add(Key(VK_LCONTROL, 0, 0));
        list.Add(Key(VK_V, 0, 0));
        list.Add(Key(VK_V, 0, KEYEVENTF_KEYUP));
        if (!ctrl) list.Add(Key(VK_LCONTROL, 0, KEYEVENTF_KEYUP));
        if (then is { } k) list.Add(Key(k.Vk, k.Scan, k.Extended ? KEYEVENTF_EXTENDEDKEY : 0));
        var arr = list.ToArray();
        if (SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>()) != arr.Length)
            Log.Write($"SendInput was blocked ({Marshal.GetLastWin32Error()}): the window may be running as admin");
    }

    static INPUT Key(int vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = flags, dwExtraInfo = Mine },
    };

    public void Dispose()
    {
        _timer?.Dispose();
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
    }
}
