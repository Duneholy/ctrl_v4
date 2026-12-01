using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace CtrlWheel;

/// <summary>
/// Pastes a result into the app you were in: the result goes on the clipboard (marked so Windows'
/// clipboard history and cloud clipboard skip it), Ctrl+V is pressed, and a moment later your own clipboard
/// — every format that can be read back — is put back, unless you've copied something new meanwhile.
/// </summary>
internal static class Paster
{
    /// <summary>Paste <paramref name="r"/> now. Returns false if the clipboard was busy.</summary>
    public static bool Paste(ClipOut r)
    {
        IDataObject? saved = SaveClipboard();
        var data = Build(r, markPrivate: true);
        // The result and the restore are our own writes. Don't file them as new copies.
        ClipboardHistory.Suspend();
        if (!Try(() => Clipboard.SetDataObject(data, true)))
        {
            ClipboardHistory.Resume();
            Log.Write("clipboard busy; nothing pasted");
            return false;
        }
        // Pressed from another thread: while the keys go through every keyboard hook on the PC, this thread
        // must stay free, because apps that react to Ctrl+V may ask the clipboard's owner (us) for the data.
        Task.Run(CtrlVHook.SendPaste);

        // Give the app time to read it, then put the old clipboard back, only while it still holds ours.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                string? now = null;
                Try(() => now = Clipboard.ContainsText() ? Clipboard.GetText() : null);
                if (now != r.Text) { Log.Write("clipboard changed after the paste; left as it is"); return; }
                bool ok = saved != null ? Try(() => Clipboard.SetDataObject(saved, true)) : Try(Clipboard.Clear);
                Log.Write(ok ? "clipboard put back" : "couldn't put the clipboard back (busy)");
            }
            finally
            {
                ClipboardHistory.Resume();
                ClipboardHistory.NoteCurrent();
            }
        };
        timer.Start();
        return true;
    }

    /// <summary>Leave the result on the clipboard (when the window you were in has gone away).</summary>
    public static bool Keep(ClipOut r) => Try(() => Clipboard.SetDataObject(Build(r, markPrivate: false), true));

    static DataObject Build(ClipOut r, bool markPrivate)
    {
        var data = new DataObject();
        data.SetText(r.Text, TextDataFormat.UnicodeText);
        if (r.Html != null)
        {
            // "HTML Format" is UTF-8 with byte offsets in its header; hand Windows the exact bytes.
            var bytes = Encoding.UTF8.GetBytes(r.Html + "\0");
            data.SetData(DataFormats.Html, new MemoryStream(bytes), false);
        }
        if (r.Rtf != null) data.SetData(DataFormats.Rtf, r.Rtf, false);
        if (markPrivate) MarkPrivate(data);
        return data;
    }

    /// <summary>A copy of every format on the clipboard that can be read back (text, images, files…).</summary>
    static IDataObject? SaveClipboard()
    {
        IDataObject? src = null;
        if (!Try(() => src = Clipboard.GetDataObject()) || src == null) return null;
        var copy = new DataObject();
        int n = 0;
        foreach (string f in src.GetFormats(false))
        {
            try
            {
                object? d = src.GetData(f, false);
                if (d == null) continue;
                copy.SetData(f, d, false);
                n++;
            }
            catch { /* some formats can't be copied out; skip them */ }
        }
        if (n == 0) return null;
        MarkPrivate(copy);   // putting it back shouldn't add a second entry to clipboard history
        return copy;
    }

    static void MarkPrivate(DataObject d)
    {
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]), false);
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]), false);
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]), false);
    }

    public static bool Try(Action a)
    {
        for (int i = 0; i < 6; i++)
        {
            try { a(); return true; }
            catch (Exception ex) when (ex is COMException or ExternalException) { Thread.Sleep(40); }
            catch (Exception ex) { Log.Write($"clipboard: {ex.GetType().Name}: {ex.Message}"); return false; }
        }
        return false;
    }
}
