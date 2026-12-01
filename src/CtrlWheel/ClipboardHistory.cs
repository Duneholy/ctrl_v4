using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CtrlWheel;

/// <summary>
/// The last <see cref="Capacity"/> texts copied on this PC, newest first. A repeat of the same text moves
/// back to the front and blank copies are ignored — the same rules as the clipboard list in Succubus Pet,
/// kept in memory only (never written to the log or to disk). Windows tells us when the clipboard changes;
/// if that listener can't start, the list is polled instead.
/// </summary>
internal static class ClipboardHistory
{
    public const int Capacity = 10;

    static readonly object Gate = new();
    static readonly List<string> Items = new();
    static int _suspend;
    static HwndSource? _src;
    static DispatcherTimer? _poll;

    const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    public static void Start()
    {
        try
        {
            _src = new HwndSource(new HwndSourceParameters("CtrlWheel.Clipboard")
            {
                WindowStyle = 0,
                Width = 0,
                Height = 0,
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            });
            _src.AddHook(WndProc);
            if (!AddClipboardFormatListener(_src.Handle))
            {
                Log.Write($"clipboard listener failed ({Marshal.GetLastWin32Error()})");
                StartPoll();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"clipboard listener: {ex.GetType().Name}: {ex.Message}");
            StartPoll();
        }
        Note(ReadText());
    }

    public static void Stop()
    {
        _poll?.Stop();
        _poll = null;
        if (_src == null) return;
        RemoveClipboardFormatListener(_src.Handle);
        _src.Dispose();
        _src = null;
    }

    /// <summary>Ignore clipboard changes caused by our own paste, until <see cref="Resume"/>.</summary>
    public static void Suspend() => Interlocked.Increment(ref _suspend);

    public static void Resume()
    {
        if (Interlocked.Decrement(ref _suspend) < 0)
            Interlocked.Exchange(ref _suspend, 0);
    }

    /// <summary>Read whatever is on the clipboard now and remember it if it is text.</summary>
    public static void NoteCurrent() => Note(ReadText());

    public static List<string> Snapshot()
    {
        lock (Gate) return Items.ToList();
    }

    static void StartPoll()
    {
        if (_poll != null) return;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _poll.Tick += (_, _) =>
        {
            if (Volatile.Read(ref _suspend) == 0) Note(ReadText());
        };
        _poll.Start();
    }

    static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && Volatile.Read(ref _suspend) == 0)
            Note(ReadText());
        return IntPtr.Zero;
    }

    static string? ReadText()
    {
        string? text = null;
        Paster.Try(() =>
        {
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                text = Clipboard.GetText(TextDataFormat.UnicodeText);
        });
        return text;
    }

    static void Note(string? text)
    {
        if (Volatile.Read(ref _suspend) > 0 || string.IsNullOrWhiteSpace(text)) return;
        text = text.Replace("\0", "");
        if (text.Length > 200_000) text = text[..200_000];
        lock (Gate)
        {
            int existing = Items.FindIndex(t => t == text);
            if (existing == 0) return;
            if (existing > 0) Items.RemoveAt(existing);
            Items.Insert(0, text);
            if (Items.Count > Capacity) Items.RemoveAt(Items.Count - 1);
        }
    }
}
