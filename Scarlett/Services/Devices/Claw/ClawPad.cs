using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The line to the Claw's controller: finds the collection that takes commands, reads and writes its memory.
    /// One caller at a time; every wait ends. What is said is in <see cref="ClawPadReports"/>.
    /// </summary>
    internal static class ClawPad
    {
        private static readonly object Gate = new();
        private const int WriteMs = 500, AnswerMs = 1000;
        private static string? _lastFound, _lastMissing;

        internal sealed class Line : IDisposable
        {
            private readonly SafeFileHandle _handle;
            private readonly int _output, _input;
            internal ushort Product { get; }

            internal Line(SafeFileHandle handle, ushort product, int output, int input) => (_handle, Product, _output, _input) = (handle, product, output, input);

            internal bool Write(byte[] report)
            {
                var sized = new byte[_output];
                Array.Copy(report, sized, Math.Min(report.Length, _output));
                return Io(_handle, write: true, sized, WriteMs, out _);
            }

            /// <summary>Reads a block, asking again once per piece: the controller sometimes drops a question while it is busy.</summary>
            internal byte[]? Read(int place, int length)
            {
                var block = new byte[length];
                foreach (var (offset, size) in ClawPadReports.Pieces(length))
                {
                    var piece = ReadPiece(place + offset, size) ?? ReadPiece(place + offset, size);
                    if (piece == null) return null;
                    piece.CopyTo(block, offset);
                }
                return block;
            }

            private byte[]? ReadPiece(int place, int length)
            {
                HidD_FlushQueue(_handle);
                if (!Write(ClawPadReports.Read(place, length))) return null;
                long deadline = Environment.TickCount64 + AnswerMs;
                var buffer = new byte[Math.Max(_input, ClawPadReports.Length)];
                while (deadline - Environment.TickCount64 is > 0 and var left)
                {
                    if (!Io(_handle, write: false, buffer, (int)left, out int got) || got <= 0) return null;
                    if (ClawPadReports.Answered(buffer.AsSpan(0, got), place, length) is { } data) return data;
                }
                return null;
            }

            /// <summary>Writes a block and reads it back. Only what reads back the same counts as written.</summary>
            internal bool WriteChecked(int place, byte[] data)
            {
                foreach (var (offset, size) in ClawPadReports.Pieces(data.Length))
                    if (!Write(ClawPadReports.Write(place + offset, data.AsSpan(offset, size)))) return false;
                return Read(place, data.Length) is { } now && now.AsSpan().SequenceEqual(data);
            }

            public void Dispose() => _handle.Dispose();
        }

        /// <summary>Does the work with the line open. Null when the controller isn't there or the work failed.</summary>
        internal static T? With<T>(string what, Func<Line, T?> work) where T : class
        {
            if (Power.ClawModel.PreviewBoard != null)
            {
                DebugLogger.Log($"[Claw] preview: {what} (nothing sent)");
                return null;
            }
            lock (Gate)
            {
                try
                {
                    using var line = Open();
                    if (line == null)
                    {
                        if (_lastMissing != what) DebugLogger.Log($"[Claw] {what}: the controller's command line wasn't found");
                        _lastMissing = what;
                        return null;
                    }
                    _lastMissing = null;
                    return work(line);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Claw] {what} failed: {ex.GetType().Name} {ex.Message}");
                    return null;
                }
            }
        }

        private static Line? Open()
        {
            foreach (var path in Paths())
            {
                var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, FileFlagOverlapped, IntPtr.Zero);
                if (handle.IsInvalid) { handle.Dispose(); continue; }
                HidCaps caps = default;
                bool read = HidD_GetPreparsedData(handle, out var data);
                if (read)
                {
                    HidP_GetCaps(data, out caps);
                    HidD_FreePreparsedData(data);
                }
                if (!read || !ClawPadReports.TakesCommands(caps.UsagePage, caps.Usage, caps.OutputReportByteLength)) { handle.Dispose(); continue; }
                ushort product = ProductOf(path);
                string found = $"{product:X4}, usage 0x{caps.UsagePage:X4}/0x{caps.Usage:X2}";
                if (found != _lastFound) DebugLogger.Log($"[Claw] controller found: {found}");
                _lastFound = found;
                return new Line(handle, product, caps.OutputReportByteLength, caps.InputReportByteLength);
            }
            return null;
        }

        private static ushort ProductOf(string path)
        {
            int at = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
            return at >= 0 && at + 8 <= path.Length
                && ushort.TryParse(path.AsSpan(at + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out ushort product) ? product : (ushort)0;
        }

        private static bool Io(SafeFileHandle handle, bool write, byte[] data, int timeoutMs, out int moved)
        {
            moved = 0;
            IntPtr buffer = Marshal.AllocHGlobal(data.Length), overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
            using var done = new ManualResetEvent(false);
            try
            {
                if (write) Marshal.Copy(data, 0, buffer, data.Length);
                Marshal.StructureToPtr(new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() }, overlapped, false);
                bool ok = write ? WriteFile(handle, buffer, data.Length, IntPtr.Zero, overlapped) : ReadFile(handle, buffer, data.Length, IntPtr.Zero, overlapped);
                if (!ok && Marshal.GetLastWin32Error() != ErrorIoPending) return false;
                if (!done.WaitOne(timeoutMs))
                {
                    CancelIoEx(handle, overlapped);
                    GetOverlappedResult(handle, overlapped, out _, true); // the buffer is the driver's until the cancel is through
                    return false;
                }
                if (!GetOverlappedResult(handle, overlapped, out moved, false)) return false;
                if (!write) Marshal.Copy(buffer, data, 0, Math.Min(moved, data.Length));
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(overlapped);
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static List<string> Paths()
        {
            var paths = new List<string>();
            HidD_GetHidGuid(out var guid);
            var set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12 /* present, with an interface */);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
            try
            {
                for (int i = 0; ; i++)
                {
                    var entry = new DeviceInterfaceData { cbSize = Marshal.SizeOf<DeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref entry)) break;
                    SetupDiGetDeviceInterfaceDetail(set, ref entry, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                    if (size <= 0) continue;
                    var detail = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref entry, detail, size, out _, IntPtr.Zero)
                            && Marshal.PtrToStringUni(detail + 4) is { } path && ClawPadReports.IsPadPath(path)) paths.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }

        private const int ErrorIoPending = 997;
        private const uint FileFlagOverlapped = 0x40000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInterfaceData { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct HidCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)] public ushort[] Numbers;
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] private static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, string? e, IntPtr p, int f);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr d, ref Guid g, int i, ref DeviceInterfaceData did);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref DeviceInterfaceData did, IntPtr buf, int size, out int req, IntPtr d);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
    }
}
