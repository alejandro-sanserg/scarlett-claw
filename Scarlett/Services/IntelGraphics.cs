using Scarlett.Services.Power;
using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The frame rate limit of Intel's graphics driver, for an MSI Claw, through ControlLib.dll (installed with the driver;
    /// the layouts below are from Intel's published Graphics Control Library interface). It answers in <see cref="AmdGraphics"/>'s
    /// terms, so everything that keeps, shows and applies a limit works the same on either driver.
    /// <para>Read on a Claw 8 EX AI+ (driver 32.0.101.9261): 30 to 300 FPS, changeable while a game runs, for DirectX 9 and 11.
    /// Newer games are held by Scarlett's own limiter (GameLimiter). The driver has no sharpening for this chip.</para>
    /// </summary>
    internal static unsafe class IntelGraphics
    {
        private const string Library = "ControlLib.dll";
        private const uint Version = 1u << 16 | 1, FrameLimitFeature = 2, WholeNumber = 2;
        private const int InitLength = 36, CapsLength = 24, DetailsLength = 72, ChangeLength = 56, MostFeatures = 64;

        private static readonly object Gate = new();
        private static IntPtr _device;
        private static (int Min, int Max)? _range;
        /// <summary>Not asked again before this: the driver isn't ready right after a start, or is being updated.</summary>
        private static long _nextTry = long.MinValue;
        private static bool _noLimitLogged;

        /// <summary>A device whose graphics are Intel's. AMD's interface isn't asked there.</summary>
        internal static bool Here => ClawModel.Current != null && ClawModel.PreviewBoard == null && !SafeStart.Active;

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlInit(byte* arguments, out IntPtr session);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlEnumerateDevices(IntPtr session, ref uint count, IntPtr* devices);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlGetSupported3DCapabilities(IntPtr device, byte* capabilities);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint ctlGetSet3DFeature(IntPtr device, byte* change);

        /// <summary>
        /// The driver's limit, after writing <paramref name="on"/> and <paramref name="fps"/> where given. Off keeps the
        /// driver's number for the next time. <paramref name="refused"/>: the driver didn't take the write.
        /// </summary>
        internal static AmdGraphics.FrameRate FrameLimit(bool? on, int? fps, out bool refused)
        {
            refused = false;
            lock (Gate)
            {
                try
                {
                    if (!Open() || _range is not { } range) return new(false, false);
                    if (Get() is not { } now)
                    {
                        _device = IntPtr.Zero; // the driver restarted: found again at the next try
                        return new(false, false);
                    }
                    if (on != null || fps != null)
                    {
                        int wanted = fps is int f and > 0 ? f : now.Fps;
                        // Before the first limit the driver answers 0, which is outside its own range.
                        var next = (On: on ?? now.On, Fps: Math.Clamp(wanted, range.Min, range.Max));
                        if (next != now)
                        {
                            uint result = Set(next.On, next.Fps);
                            now = Get() ?? now;
                            refused = result != 0 || now.On != next.On || (next.On && now.Fps != next.Fps);
                            DebugLogger.Log($"[Intel] frame rate limit {(next.On ? next.Fps + " FPS" : "off")}: {(refused ? $"not taken ({result:X})" : "set")}");
                        }
                    }
                    return new(true, now.On, now.Fps, range.Min, range.Max);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Intel] frame rate limit: {ex.Message}");
                    return new(false, false);
                }
            }
        }

        private static bool Open()
        {
            if (_device != IntPtr.Zero) return true;
            if (Environment.TickCount64 < _nextTry) return false;
            _nextTry = Environment.TickCount64 + 30_000;
            byte* arguments = stackalloc byte[InitLength];
            new Span<byte>(arguments, InitLength).Clear();
            *(uint*)arguments = InitLength;
            *(uint*)(arguments + 8) = Version;
            uint result = ctlInit(arguments, out IntPtr session);
            if (result != 0) { DebugLogger.Log($"[Intel] graphics library not ready ({result:X})"); return false; }
            uint count = 1;
            IntPtr device;
            result = ctlEnumerateDevices(session, ref count, &device);
            if (result != 0 || count == 0) { DebugLogger.Log($"[Intel] no graphics device ({result:X})"); return false; }
            if (RangeOf(device) is not { } range)
            {
                if (!_noLimitLogged) DebugLogger.Log("[Intel] the driver names no frame rate limit (yet)");
                _noLimitLogged = true;
                return false;
            }
            (_range, _device) = (range, device);
            DebugLogger.Log($"[Intel] frame rate limit {range.Min}-{range.Max} FPS");
            return true;
        }

        /// <summary>The limits the driver takes, from its list of features: asked once for their number, once for them.</summary>
        private static (int Min, int Max)? RangeOf(IntPtr device)
        {
            byte* list = stackalloc byte[CapsLength];
            new Span<byte>(list, CapsLength).Clear();
            *(uint*)list = CapsLength;
            if (ctlGetSupported3DCapabilities(device, list) != 0) return null;
            int count = (int)Math.Min(*(uint*)(list + 8), MostFeatures);
            if (count == 0) return null;
            byte* details = stackalloc byte[MostFeatures * DetailsLength];
            new Span<byte>(details, MostFeatures * DetailsLength).Clear();
            *(uint*)(list + 8) = (uint)count;
            *(IntPtr*)(list + 16) = (IntPtr)details;
            if (ctlGetSupported3DCapabilities(device, list) != 0) return null;
            for (byte* one = details; one < details + count * DetailsLength; one += DetailsLength)
            {
                if (*(uint*)one != FrameLimitFeature || *(uint*)(one + 4) != WholeNumber) continue;
                int min = *(int*)(one + 12), max = *(int*)(one + 16);
                return min > 0 && max > min ? (min, max) : null;
            }
            return null;
        }

        private static (bool On, int Fps)? Get()
        {
            byte* change = stackalloc byte[ChangeLength];
            byte everyGame = 0;
            Fill(change, &everyGame);
            return ctlGetSet3DFeature(_device, change) == 0 ? (change[32] != 0, *(int*)(change + 36)) : null;
        }

        private static uint Set(bool on, int fps)
        {
            byte* change = stackalloc byte[ChangeLength];
            byte everyGame = 0;
            Fill(change, &everyGame);
            change[25] = 1;
            change[32] = (byte)(on ? 1 : 0);
            *(int*)(change + 36) = fps;
            return ctlGetSet3DFeature(_device, change);
        }

        /// <summary>A question about the frame limit of every game (an empty program name).</summary>
        private static void Fill(byte* change, byte* everyGame)
        {
            new Span<byte>(change, ChangeLength).Clear();
            *(uint*)change = ChangeLength;
            *(uint*)(change + 8) = FrameLimitFeature;
            *(IntPtr*)(change + 16) = (IntPtr)everyGame;
            *(uint*)(change + 28) = WholeNumber;
        }
    }
}
