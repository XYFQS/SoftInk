using System.Runtime.InteropServices;
using System.Text;

namespace SoftInk.Services;

/// <summary>
/// Ultra-fast native Win32 clipboard helper (microsecond-level, zero COM/OLE overhead).
/// Avoids WPF System.Windows.Clipboard's notorious 10x100ms UI-thread sleep stalls and heavy BitmapFrame decoding.
/// </summary>
public static class Win32Clipboard
{
    private const uint CF_UNICODETEXT = 13;
    private const uint CF_DIB = 8;
    private const uint CF_HDROP = 15;
    private const uint CF_DIBV5 = 17;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const int MaxBackupImageBytes = 32 * 1024 * 1024; // 32 MB safety cap

    public sealed record Snapshot(uint Format, byte[] RawBytes, string? Text = null);

    public static uint GetSequenceNumber() => GetClipboardSequenceNumber();

    /// <summary>
    /// Reads CF_UNICODETEXT directly via Win32 with a short non-blocking retry budget (max ~25ms).
    /// Safe to call from any background thread.
    /// </summary>
    public static string? TryGetTextFast(int maxWaitMs = 25)
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
        if (!TryOpenClipboard(maxWaitMs)) return null;

        try
        {
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero) return null;

            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>
    /// Fast raw snapshot of clipboard Text, FileDropList (CF_HDROP), or Bitmap (CF_DIBV5/CF_DIB).
    /// Takes &lt;0.1ms for text/files and ~1-3ms for screenshots without touching the UI thread.
    /// </summary>
    public static Snapshot? TryBackupFast(int maxWaitMs = 20)
    {
        var hasDrop = IsClipboardFormatAvailable(CF_HDROP);
        var hasText = IsClipboardFormatAvailable(CF_UNICODETEXT);
        var hasDibV5 = !hasDrop && !hasText && IsClipboardFormatAvailable(CF_DIBV5);
        var hasDib = !hasDrop && !hasText && !hasDibV5 && IsClipboardFormatAvailable(CF_DIB);

        if (!hasDrop && !hasText && !hasDibV5 && !hasDib) return null;
        if (!TryOpenClipboard(maxWaitMs)) return null;

        try
        {
            if (hasDrop)
            {
                var bytes = ReadRawFormatBytes(CF_HDROP, MaxBackupImageBytes);
                return bytes is not null ? new Snapshot(CF_HDROP, bytes) : null;
            }

            if (hasText)
            {
                var handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return null;
                var ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    var text = Marshal.PtrToStringUni(ptr);
                    return text is not null ? new Snapshot(CF_UNICODETEXT, [], text) : null;
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }

            if (hasDibV5)
            {
                var bytes = ReadRawFormatBytes(CF_DIBV5, MaxBackupImageBytes);
                return bytes is not null ? new Snapshot(CF_DIBV5, bytes) : null;
            }

            if (hasDib)
            {
                var bytes = ReadRawFormatBytes(CF_DIB, MaxBackupImageBytes);
                return bytes is not null ? new Snapshot(CF_DIB, bytes) : null;
            }
        }
        catch
        {
        }
        finally
        {
            CloseClipboard();
        }

        return null;
    }

    /// <summary>
    /// Restores a previously captured snapshot on a background thread.
    /// If expectedSequence is supplied and the clipboard was already modified by the user (e.g. Copy button),
    /// skips restoration so user data is never overwritten.
    /// </summary>
    public static bool TryRestoreFast(Snapshot snapshot, uint? expectedSequence = null, int maxWaitMs = 40)
    {
        if (expectedSequence.HasValue && GetClipboardSequenceNumber() != expectedSequence.Value)
            return false;

        if (!TryOpenClipboard(maxWaitMs)) return false;

        try
        {
            if (expectedSequence.HasValue && GetClipboardSequenceNumber() != expectedSequence.Value)
                return false;

            if (snapshot.Format == CF_UNICODETEXT && snapshot.Text is not null)
            {
                var bytes = Encoding.Unicode.GetBytes(snapshot.Text + "\0");
                return WriteRawFormatBytes(CF_UNICODETEXT, bytes);
            }

            if (snapshot.RawBytes.Length > 0)
            {
                return WriteRawFormatBytes(snapshot.Format, snapshot.RawBytes);
            }
        }
        catch
        {
        }
        finally
        {
            CloseClipboard();
        }

        return false;
    }

    public static bool TrySetTextFast(string text, int maxWaitMs = 30)
    {
        if (!TryOpenClipboard(maxWaitMs)) return false;
        try
        {
            var bytes = Encoding.Unicode.GetBytes(text + "\0");
            return WriteRawFormatBytes(CF_UNICODETEXT, bytes);
        }
        catch
        {
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static byte[]? ReadRawFormatBytes(uint format, int maxBytes)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;

        var size = (long)GlobalSize(handle);
        if (size <= 0 || size > maxBytes) return null;

        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var buf = new byte[(int)size];
            Marshal.Copy(ptr, buf, 0, (int)size);
            return buf;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static bool WriteRawFormatBytes(uint format, byte[] bytes)
    {
        var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
        if (hGlobal == IntPtr.Zero) return false;

        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }

        if (!EmptyClipboard())
        {
            GlobalFree(hGlobal);
            return false;
        }

        if (SetClipboardData(format, hGlobal) == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return false;
        }

        // System owns hGlobal after SetClipboardData succeeds
        return true;
    }

    private static bool TryOpenClipboard(int maxWaitMs)
    {
        if (OpenClipboard(IntPtr.Zero)) return true;

        var deadline = Environment.TickCount64 + Math.Max(1, maxWaitMs);
        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(3);
            if (OpenClipboard(IntPtr.Zero)) return true;
        }

        return false;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr hMem);
}
