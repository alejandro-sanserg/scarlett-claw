using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The Claw's gyroscope. Windows shows it only through its older sensor interface (sensorsapi.h); the newer
    /// Windows.Devices.Sensors.Gyrometer finds none here. It is asked again and again on a thread of its own while
    /// someone listens, and each new reading goes out in Windows' own axes for a screen in landscape.
    /// </summary>
    internal sealed class ClawGyro : IGyroSensor
    {
        public event Action<double, double, double, DateTimeOffset>? Reading;
        public bool Lost { get; private set; }

        /// <summary>The Claw's driver files its gyroscope under the custom sensors, known by its name, its axes under custom values 7 to 9.</summary>
        private static readonly Guid CustomKind = new("E83AF229-8640-4D18-A213-E22675EBB2C3"), CustomValues = new("B14C764F-07CF-41E8-9D82-EBE3D0776A6F");
        private const string DriversName = "Physical Gyrometer";
        private static readonly PropertyKey[] Axes = { new(CustomValues, 7), new(CustomValues, 8), new(CustomValues, 9) };
        private const int NoData = unchecked((int)0x800700E8), Ready = 0;
        /// <summary>It has something new many times a second, lying still too. Silent for this long, it went with a sleep.</summary>
        private const long SilentMs = 5000;

        private readonly ISensor _sensor;
        private int _turn;

        private ClawGyro(ISensor sensor) => _sensor = sensor;

        /// <summary>Not on the window's thread, which the sensor would bind itself to.</summary>
        internal static ClawGyro? Find()
        {
            var manager = (ISensorManager)new SensorManager();
            if (manager.GetSensorsByType(CustomKind, out var all) < 0 || all == null || all.GetCount(out uint count) < 0) return null;
            for (uint i = 0; i < count; i++)
            {
                if (all.GetAt(i, out var sensor) < 0 || sensor == null) continue;
                if (sensor.GetFriendlyName(out string? name) < 0 || !string.Equals(name, DriversName, StringComparison.OrdinalIgnoreCase)) continue;
                if (sensor.GetState(out int state) >= 0 && state == Ready) return new ClawGyro(sensor);
            }
            return null;
        }

        public string Start()
        {
            int turn = Interlocked.Increment(ref _turn);
            new Thread(() => Read(turn)) { IsBackground = true, Name = "ClawGyro", Priority = ThreadPriority.AboveNormal }.Start();
            return "reading the Claw's gyroscope";
        }

        /// <summary>Returns at once; the thread finds out with its next reading.</summary>
        public void Stop() => Interlocked.Increment(ref _turn);

        private void Read(int turn)
        {
            // Sleep(1) lasts up to 16 ms; the sensor has something new more often than that.
            IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x00000002 /* CREATE_WAITABLE_TIMER_HIGH_RESOLUTION */, 0x001F0003 /* TIMER_ALL_ACCESS */);
            try
            {
                SystemTime last = default;
                long heard = Environment.TickCount64;
                while (Volatile.Read(ref _turn) == turn)
                {
                    int answer = _sensor.GetData(out var report);
                    if (Environment.TickCount64 - heard > SilentMs) throw new TimeoutException("nothing new for a while");
                    if (answer == NoData || report == null) { Rest(timer); continue; }
                    Marshal.ThrowExceptionForHR(answer);
                    try
                    {
                        Marshal.ThrowExceptionForHR(report.GetTimestamp(out var time));
                        if (time.Equals(last)) { Rest(timer); continue; } // the same reading again
                        (last, heard) = (time, Environment.TickCount64);
                        double x = Value(report, 0), y = Value(report, 1), z = Value(report, 2);
                        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) continue;
                        (x, y, z) = GyroAim.OnItsSide(x, y, z);
                        Reading?.Invoke(x, y, z, time.ToOffset());
                    }
                    finally { Marshal.ReleaseComObject(report); }
                }
            }
            catch (Exception ex)
            {
                Lost = true; // after a sleep Windows gives the sensor out anew
                DebugLogger.Log($"[Gyro] the Claw's gyroscope stopped: {ex.GetType().Name} {ex.Message}");
            }
            finally { if (timer != IntPtr.Zero) CloseHandle(timer); }
        }

        /// <summary>About two milliseconds.</summary>
        private static void Rest(IntPtr timer)
        {
            long due = -20_000;
            if (timer != IntPtr.Zero && SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 100);
            else Thread.Sleep(1);
        }

        private static double Value(ISensorDataReport report, int axis)
        {
            Marshal.ThrowExceptionForHR(report.GetSensorValue(Axes[axis], out var value));
            try
            {
                return value.Kind switch
                {
                    3 => value.Int, 4 => value.Float, 5 => value.Double, 19 => (uint)value.Int, _ => double.NaN,
                };
            }
            finally { PropVariantClear(ref value); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct PropertyKey(Guid kind, uint number) { private readonly Guid _kind = kind; private readonly uint _number = number; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemTime
        {
            public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
            public readonly DateTimeOffset ToOffset()
            {
                try { return new DateTimeOffset(Year, Month, Day, Hour, Minute, Second, Milliseconds, TimeSpan.Zero); }
                catch (ArgumentOutOfRangeException) { return DateTimeOffset.UtcNow; }
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct Variant
        {
            [FieldOffset(0)] public ushort Kind;
            [FieldOffset(8)] public int Int;
            [FieldOffset(8)] public float Float;
            [FieldOffset(8)] public double Double;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

        [ComImport, Guid("77A1C827-FCD2-4689-8915-9D613CC5FA3E")]
        private class SensorManager { }

        [ComImport, Guid("BD77DB67-45A8-42DC-8D00-6DCF15F8377A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISensorManager
        {
            [PreserveSig] int GetSensorsByCategory(in Guid category, out ISensorCollection? sensors);
            [PreserveSig] int GetSensorsByType(in Guid type, out ISensorCollection? sensors);
        }

        [ComImport, Guid("23571E11-E545-4DD8-A337-B89BF44B10DF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISensorCollection
        {
            [PreserveSig] int GetAt(uint index, out ISensor? sensor);
            [PreserveSig] int GetCount(out uint count);
        }

        [ComImport, Guid("5FA08F80-2657-458E-AF75-46F73FA6AC5C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISensor
        {
            [PreserveSig] int GetID(out Guid id);
            [PreserveSig] int GetCategory(out Guid category);
            [PreserveSig] int GetType(out Guid type);
            [PreserveSig] int GetFriendlyName([MarshalAs(UnmanagedType.BStr)] out string? name);
            [PreserveSig] int GetProperty(in PropertyKey key, out Variant value);
            [PreserveSig] int GetProperties(IntPtr keys, out IntPtr values);
            [PreserveSig] int GetSupportedDataFields(out IntPtr fields);
            [PreserveSig] int SetProperties(IntPtr properties, out IntPtr results);
            [PreserveSig] int SupportsDataField(in PropertyKey key, out short supported);
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetData(out ISensorDataReport? report);
        }

        [ComImport, Guid("0AB9DF9B-C4B5-4796-8898-0470706A2E1D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISensorDataReport
        {
            [PreserveSig] int GetTimestamp(out SystemTime time);
            [PreserveSig] int GetSensorValue(in PropertyKey key, out Variant value);
            [PreserveSig] int GetSensorValues(IntPtr keys, out IntPtr values);
        }
    }
}
