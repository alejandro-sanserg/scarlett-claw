using Scarlett.Services.Power;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>The Claw's fans: the firmware's own way, a quiet and a cool curve, and the player's own.</summary>
    internal sealed class ClawThermal : IThermalControl, IFanCurve
    {
        private static volatile bool _refused;
        /// <summary>The helper drives the fans, or may: a return to the firmware is owed until it is confirmed.</summary>
        private static volatile bool _written;
        /// <summary>What the helper follows is the player's own curve.</summary>
        private static volatile bool _ownCurve;

        /// <summary>The player's own curve can be chosen (ExperimentalFeature.FanCurve). Off, a saved Custom counts as Automatic.</summary>
        private static bool CurveOffered => ExperimentalFeatures.IsOn(ExperimentalFeature.FanCurve);
        private static string Chosen => ClawFans.Normalize(SettingsStore.Data.FanMode, CurveOffered);
        private static int[] SpeedsNow => ClawFans.Of(SettingsStore.Data.FanCurve);

        public bool Available => true;
        public (string Id, string Mode, string Key)[] Choices => ClawFans.For(CurveOffered);
        public string Normalize(string? id) => ClawFans.Normalize(id, CurveOffered);
        public string KeyFor(string? id) => ClawFans.Choices.First(c => c.Id == Normalize(id)).Key;
        public string? UnsupportedReasonKey => PowerService.ScarlettControl ? ClawLink.UnavailableReasonKey : null;
        public string DescriptionKey => CurveOffered ? "ClawFanModeWithCurveDescription" : "ClawFanModeDescription";
        public IFanCurve? Curve => CurveOffered ? this : null;
        string IFanCurve.DescriptionKey => "ClawFanCurveDescription";

        public string? Set(string? id)
        {
            if (!PowerService.ScarlettControl) return "Fan mode needs Scarlett to control performance";
            if (UnsupportedReasonKey is { } reason) return L10n.Get(reason);
            string choice = Normalize(id);
            if (Chosen == choice) return null;
            SettingsStore.Data.FanMode = choice;
            SettingsStore.Save();
            DebugLogger.Log($"[Claw] fan mode → {choice}");
            Write();
            return null;
        }

        public IReadOnlyList<int> Temperatures => ClawFans.Temperatures;
        public IReadOnlyList<int> Lowest => ClawFans.Lowest;
        public IReadOnlyList<int> Speeds => SpeedsNow;
        public bool Changed => SettingsStore.Data.FanCurve != null;
        public bool InUse => Chosen == ClawFans.Custom;
        public bool Refused => InUse && _refused;
        public void Step(int index, int dir) => Save(ClawFans.Stepped(SpeedsNow, index, dir));
        public bool Set(IReadOnlyList<int> from, int index, int speed) => Save(ClawFans.With(from, index, speed));

        public void Reset()
        {
            if (!Changed) return;
            SettingsStore.Data.FanCurve = null;
            Saved();
        }

        private bool Save(int[] speeds)
        {
            if (speeds.SequenceEqual(SpeedsNow)) return false;
            SettingsStore.Data.FanCurve = speeds.ToList();
            Saved();
            return true;
        }

        private void Saved()
        {
            SettingsStore.Save();
            DebugLogger.Log($"[Claw] fan curve → {string.Join("/", SpeedsNow)}{(Changed ? "" : " (as it came)")}");
            if (InUse) Write();
        }

        /// <summary>The choice given to the helper again: it started anew, or the device slept.</summary>
        internal static void Reapply(string why)
        {
            if (!_written && ClawFans.CurveFor(Chosen, SettingsStore.Data.FanCurve) == null) return;
            DebugLogger.Log($"[Claw] fan mode {Chosen} given again: {why}");
            Write();
        }

        /// <summary>With the next limits, as on the Allys: the player's own curve goes once it is no longer offered (the Stable channel).</summary>
        internal static void TakeCurveOff()
        {
            if (_ownCurve && Chosen != ClawFans.Custom) Write();
        }

        private static int _asked;

        private static void Write()
        {
            int mine = System.Threading.Interlocked.Increment(ref _asked);
            ClawLink.Queue(() =>
            {
                if (mine != System.Threading.Volatile.Read(ref _asked) || !PowerService.ScarlettControl || !ClawLink.Ready) return;
                var curve = ClawFans.CurveFor(Chosen, SettingsStore.Data.FanCurve);
                if (curve == null && !_written) return;
                string? answer = ClawLink.Call(ClawHelperProtocol.Fans(curve));
                bool ok = LegionHelperProtocol.IsOk(answer);
                _refused = answer != null && !ok;
                _written = curve != null || !ok;
                if (ok) _ownCurve = curve != null && Chosen == ClawFans.Custom;
                DebugLogger.Log($"[Claw] fans: {answer ?? "no answer"}");
            });
        }

        /// <summary>Another app controls the device now: the fans go back to the firmware.</summary>
        internal static void GiveBack()
        {
            System.Threading.Interlocked.Increment(ref _asked);
            ClawLink.Queue(() =>
            {
                if (PowerService.ScarlettControl || !ClawLink.Ready) return;
                string? answer = ClawLink.Call(ClawHelperProtocol.Fans(null));
                _written = !LegionHelperProtocol.IsOk(answer);
                DebugLogger.Log($"[Claw] fans back to the firmware: {answer ?? "no answer"}");
            });
        }
    }
}
