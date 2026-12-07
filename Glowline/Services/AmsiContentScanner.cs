using System;
using System.IO;
using System.Runtime.InteropServices;
using Glowline.Security;

namespace Glowline.Services;

/// <summary>
/// Asks the antivirus installed in Windows (Microsoft Defender or any other
/// engine that registers with AMSI) about a file's content. Content is passed
/// as a buffer, so nothing is executed and nothing is written for the scan.
/// Large files are checked at both ends; Defender's own real-time protection
/// also looks at every file written to the staging folder.
/// </summary>
public sealed class AmsiContentScanner : IContentScanner, IDisposable
{
    const int SliceBytes = 4 * 1024 * 1024;
    const long ScanEachEnd = 16L * 1024 * 1024;
    const int BlockedByAdminStart = 0x4000;

    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    static extern int AmsiInitialize(string appName, out IntPtr amsiContext);

    [DllImport("amsi.dll")]
    static extern void AmsiUninitialize(IntPtr amsiContext);

    [DllImport("amsi.dll")]
    static extern int AmsiOpenSession(IntPtr amsiContext, out IntPtr session);

    [DllImport("amsi.dll")]
    static extern void AmsiCloseSession(IntPtr amsiContext, IntPtr session);

    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    static extern int AmsiScanBuffer(IntPtr amsiContext, byte[] buffer, uint length, string contentName,
        IntPtr session, out int result);

    readonly object _gate = new();
    IntPtr _context;
    bool _tried;
    string _unavailable = "";

    /// <summary>True when an engine is reachable. Computed on first use.</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_gate) { EnsureContext(); return _context != IntPtr.Zero; }
        }
    }

    void EnsureContext()
    {
        if (_tried) return;
        _tried = true;
        try
        {
            var hr = AmsiInitialize("Glowline", out _context);
            if (hr < 0 || _context == IntPtr.Zero)
            {
                _context = IntPtr.Zero;
                _unavailable = "The Windows antivirus interface did not start.";
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _unavailable = "The Windows antivirus interface is not available on this system.";
        }
    }

    public ScanVerdict Scan(string path, string displayName)
    {
        lock (_gate)
        {
            EnsureContext();
            if (_context == IntPtr.Zero) return ScanVerdict.Unavailable(_unavailable);

            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000);
                var length = file.Length;
                var ranges = length <= ScanEachEnd * 2
                    ? new[] { (0L, length) }
                    : new[] { (0L, ScanEachEnd), (length - ScanEachEnd, ScanEachEnd) };
                var any = false;
                var open = AmsiOpenSession(_context, out var session);
                if (open < 0) return ScanVerdict.Unavailable("The Windows antivirus session did not open.");
                try
                {
                    foreach (var (start, count) in ranges)
                    {
                        file.Position = start;
                        var remaining = count;
                        var buffer = new byte[SliceBytes];
                        while (remaining > 0)
                        {
                            var want = (int)Math.Min(buffer.Length, remaining);
                            var read = 0;
                            while (read < want)
                            {
                                var n = file.Read(buffer, read, want - read);
                                if (n <= 0) break;
                                read += n;
                            }
                            if (read == 0) break;
                            any = true;
                            var verdict = ScanBuffer(buffer, read, displayName, session);
                            if (verdict is { } blocked) return blocked;
                            remaining -= read;
                            if (read < want) break;
                        }
                    }
                }
                finally
                {
                    AmsiCloseSession(_context, session);
                }
                return any ? ScanVerdict.Clean : ScanVerdict.Unavailable("The file was empty.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Real-time protection removes a detected file the moment it is touched.
                return ScanVerdict.Blocked("the file was removed or locked by the antivirus while it was being scanned");
            }
        }
    }

    /// <summary>Scans an in-memory buffer. Used by the self-test with the standard antivirus test string.</summary>
    public ScanVerdict ScanBytes(byte[] data, string displayName)
    {
        lock (_gate)
        {
            EnsureContext();
            if (_context == IntPtr.Zero) return ScanVerdict.Unavailable(_unavailable);
            if (AmsiOpenSession(_context, out var session) < 0)
                return ScanVerdict.Unavailable("The Windows antivirus session did not open.");
            try { return ScanBuffer(data, data.Length, displayName, session) ?? ScanVerdict.Clean; }
            finally { AmsiCloseSession(_context, session); }
        }
    }

    ScanVerdict? ScanBuffer(byte[] buffer, int length, string name, IntPtr session)
    {
        var hr = AmsiScanBuffer(_context, buffer, (uint)length, name, session, out var result);
        if (hr < 0) return ScanVerdict.Unavailable("The Windows antivirus could not scan this content.");
        if (result >= BlockedByAdminStart) return ScanVerdict.Blocked($"Windows antivirus verdict {result}");
        return null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_context != IntPtr.Zero) AmsiUninitialize(_context);
            _context = IntPtr.Zero;
            _tried = true;
        }
    }
}
