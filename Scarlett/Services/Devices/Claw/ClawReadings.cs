using Scarlett.Services.Power;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The chip's temperature from Windows' own counters, which needs no rights, and the fan's speed from the helper. Both at
    /// most every two seconds and never on the caller's thread: a reading is the last one there is.
    /// </summary>
    internal sealed class ClawSensors : ISensorReadings
    {
        private const long EveryMs = 2000;
        private int? _chip, _fan;
        private long _readAt = long.MinValue / 2;
        private int _readingChip, _readingFan;
        private PerformanceCounter? _heat;
        private long _noHeatUntil = long.MinValue;

        public int? CpuTemperature { get { Refresh(); return _chip; } }
        public int? GpuTemperature => null;
        public int? FanRpm { get { Refresh(); return _fan; } }

        private void Refresh()
        {
            if (ClawLink.Preview || Environment.TickCount64 - _readAt < EveryMs) return;
            _readAt = Environment.TickCount64;
            // Apart, so a helper that answers late doesn't hold up the temperature.
            if (Interlocked.Exchange(ref _readingChip, 1) == 0) ThreadPool.QueueUserWorkItem(_ =>
            {
                try { _chip = ReadChip(); }
                finally { Volatile.Write(ref _readingChip, 0); }
            });
            if (Interlocked.Exchange(ref _readingFan, 1) == 0) ClawLink.Queue(() =>
            {
                try
                {
                    var values = LegionHelperProtocol.Values(ClawLink.Ready ? ClawLink.Call("sensors") : null);
                    _fan = ClawFans.Rpm(LegionHelperProtocol.Number(values, "turn"));
                }
                finally { Volatile.Write(ref _readingFan, 0); }
            });
        }

        /// <summary>The zone named THRM follows the chip within a second; the other one never moves.</summary>
        private int? ReadChip()
        {
            try
            {
                if (_heat == null)
                {
                    if (Environment.TickCount64 < _noHeatUntil) return null;
                    const string category = "Thermal Zone Information";
                    string? zone = new PerformanceCounterCategory(category).GetInstanceNames().FirstOrDefault(name => name.EndsWith("THRM", StringComparison.OrdinalIgnoreCase));
                    if (zone == null) { _noHeatUntil = Environment.TickCount64 + 30_000; return null; }
                    _heat = new PerformanceCounter(category, "High Precision Temperature", zone, readOnly: true);
                }
                double celsius = _heat.NextValue() / 10.0 - 273.15;
                return celsius is > 0 and < 125 ? (int)Math.Round(celsius) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Claw] chip temperature not readable: {ex.Message}");
                _heat?.Dispose();
                _heat = null;
                _noHeatUntil = Environment.TickCount64 + 30_000;
                return null;
            }
        }
    }

    /// <summary>How full the battery gets. The firmware keeps it.</summary>
    internal sealed class ClawChargeLimit : IChargeLimit
    {
        public int[] Choices => ClawCharge.Percentages;
        public string? UnsupportedReasonKey => !PowerService.ScarlettControl ? "NeedsScarlettPerformanceControl" : ClawLink.UnavailableReasonKey;

        public bool Set(int percent, Action<bool> answered)
        {
            if (!ClawCharge.Allowed(percent) || !ClawLink.Ready)
            {
                DebugLogger.Log($"[Claw] charge limit {percent}% not set: {(ClawLink.Ready ? "not one of the firmware's" : "no helper")}");
                return false;
            }
            ClawLink.Queue(() =>
            {
                string? answer = ClawLink.Call($"charge {percent}");
                DebugLogger.Log($"[Claw] charge limit {percent}%: {answer ?? "no answer"}");
                answered(LegionHelperProtocol.IsOk(answer));
            });
            return true;
        }
    }
}
