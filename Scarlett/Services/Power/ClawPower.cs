using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Power limits on an MSI Claw, through Scarlett's helper: a sustained limit and a short boost. The firmware can't be asked
    /// what limit it holds, so a limit counts as written when it took every step, and is given again whenever somebody else may
    /// have changed it (after sleep, when the charger comes or goes, when the helper starts anew).
    /// </summary>
    internal sealed class ClawPower : IPowerBackend
    {
        private sealed record Target(BoostLimits Limits, PowerSource Source);

        private readonly ClawModel _model;
        private volatile Target? _last;
        private volatile Target? _taken;
        private PowerSource? _sourceWritten;
        private int _newest, _finished;
        private long _queuedAt;
        private volatile bool _forget;
        private string? _said;
        private volatile bool _refused;
        private static readonly TimeSpan PendingAtMost = TimeSpan.FromSeconds(5), ReleaseAtMost = TimeSpan.FromSeconds(3);
        private static bool Preview => ClawModel.PreviewBoard != null;

        private ClawPower(ClawModel model)
        {
            _model = model;
            ClawLink.Resumed += () => Again("the device woke");
            ClawLink.Answering += () => Again("the helper answers");
        }

        internal static ClawPower? Detect() => ClawModel.Current is { } model ? new ClawPower(model) : null;

        public string DeviceName => _model.Name;
        public string OemSoftware => MsiCenter.Name;
        public int MaxWatts => _model.MaxWatts;
        public int MinWatts => ClawModel.MinWatts;
        public (string Name, int Watts)[] Presets => _model.Presets;
        public TimeSpan Enforce => TimeSpan.FromSeconds(15);
        public bool Busy => false;
        public bool LowerDarkLimit => false;
        public BoostTable? MakersLimits(PowerSource source) => _model.Boosts;
        public bool CanBoost => true;
        public int? OneBoostAbove => ClawModel.BoostAbove;
        public bool LimitConfirmed => Preview || !ClawLink.Ready || (_last is { } wanted && ReferenceEquals(wanted, _taken));
        public bool HelperOutdated => !Preview && PowerService.ScarlettControl && (!ClawLink.Ready || ClawLink.HelperBehind);
        public Task PendingWrite => ClawLink.Pending;
        public bool WritePending => Volatile.Read(ref _finished) != Volatile.Read(ref _newest)
            && Stopwatch.GetElapsedTime(Volatile.Read(ref _queuedAt)) < PendingAtMost;

        public string? Unavailable()
        {
            ClawLink.Refresh("start");
            return null;
        }

        public void Apply(BoostLimits limits, PowerSource source, bool changed, int floor, string? level)
        {
            var target = _last is { } last && last.Limits == limits && last.Source == source ? last : new Target(limits, source);
            _last = target;
            ClawThermal.TakeCurveOff();
            if (!ClawLink.Ready)
            {
                if (changed) DebugLogger.Log($"[Claw] {limits} W not written: Scarlett's helper isn't installed");
                return;
            }
            Queue(() => Write(target));
        }

        private void Write(Target target)
        {
            // The charger changes what the firmware makes of its limits, so they go in anew.
            if (_forget || _sourceWritten != target.Source)
            {
                if (ClawLink.Call("wake") == null) return;
                _forget = false;
                _sourceWritten = target.Source;
            }
            var (steady, boost) = _model.Fit(target.Limits);
            string? answer = ClawLink.Call(ClawHelperProtocol.Limits(steady, boost));
            bool ok = LegionHelperProtocol.IsOk(answer);
            string said = ok ? $"{steady}/{boost} W" : $"{steady}/{boost} W: {answer ?? "no answer"}";
            if (said != _said) DebugLogger.Log($"[Claw] limit {said}");
            _said = said;
            if (ok)
            {
                bool first = !ReferenceEquals(_taken, target);
                _taken = target;
                Refused(null);
                if (first) PowerService.MarkApplied();
            }
            else
            {
                _taken = null;
                _forget = true;
                // No answer is a helper that starts or restarts, and is asked again soon; "error" is the firmware's own no.
                if (answer != null) Refused(new LimitRefusal(steady, null, null, null, Mode: null, Unreadable: true));
            }
        }

        /// <summary>Announced once, until the firmware has taken a limit again: it is asked every few seconds.</summary>
        private void Refused(LimitRefusal? refusal)
        {
            PowerService.SetLimitNotApplied(refusal, announce: refusal != null && !_refused);
            _refused = refusal != null;
        }

        private void Again(string why)
        {
            _forget = true;
            if (!PowerService.ScarlettControl) return;
            ClawThermal.Reapply(why);
            if (_last is not { } last) return;
            DebugLogger.Log($"[Claw] limit written again: {why}");
            Queue(() => Write(last));
        }

        public void Woke() => Again("the device woke");

        public Task TakeBoostOff()
        {
            if (_taken is not { } taken || !taken.Limits.Boosts || !ClawLink.Ready) return Task.CompletedTask;
            var level = new Target(BoostLimits.Level(taken.Limits.Steady), taken.Source);
            _last = level;
            Queue(() => Write(level));
            return ClawLink.Pending;
        }

        public void Restore()
        {
            _last = _taken = null;
            Refused(null);
            if (ClawLink.Ready) Queue(() =>
            {
                _forget = true;
                DebugLogger.Log($"[Claw] limits back to the firmware: {ClawLink.Call("release") ?? "no answer"}");
            });
        }

        public void ControlChanged()
        {
            _last = _taken = null;
            _forget = true;
            Refused(null);
            ClawLink.Refresh("device control changed");
            // Handed to another app, the helper stays and would go on driving the fans.
            if (PowerService.ScarlettControl) ClawThermal.Reapply("Scarlett took the device");
            else ClawThermal.GiveBack();
        }

        /// <summary>Only the newest request runs: a limit that was overtaken while it waited is never written.</summary>
        private void Queue(Action action)
        {
            Volatile.Write(ref _queuedAt, Stopwatch.GetTimestamp());
            int mine = Interlocked.Increment(ref _newest);
            ClawLink.Queue(() =>
            {
                if (mine != Volatile.Read(ref _newest)) return;
                try { action(); }
                finally { Volatile.Write(ref _finished, mine); }
            });
        }

        public async Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null)
        {
            if (!enabled && !scarlett) return true;
            if (Preview)
            {
                DebugLogger.Log($"[Claw] preview: would switch MSI Center M {(enabled ? "back on" : "off")} (admin prompt)");
                return true;
            }
            // The limits go back while the helper can still be asked: it ends a minute after Scarlett lets go of it, and the
            // prompt may stay open longer. A handoff that doesn't go through writes them again (Again).
            if (enabled || ClawLink.HelperBehind)
            {
                ClawLink.Queue(() => DebugLogger.Log($"[Claw] limits back to the firmware before the handoff: {ClawLink.Call("release") ?? "no answer"}"));
                await Task.WhenAny(ClawLink.Pending, Task.Delay(ReleaseAtMost));
            }
            ClawLink.Pause();
            bool ok = false;
            try { ok = await MsiCenter.SetEnabledAsync(enabled, _model, onStep, others); }
            finally { ClawLink.Refresh(ok ? (enabled ? "handed back to MSI Center M" : "Scarlett took the device") : "the handoff didn't go through"); }
            return ok;
        }

        public string? TakenBackReason() => Preview ? null : MsiCenter.TakenBackReason();
        public bool OemSoftwareSwitchedOff() => false;
    }
}
