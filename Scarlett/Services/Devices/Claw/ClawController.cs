using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Everything Scarlett sets on the Claw's controller: back buttons, rumble strength and lights. The controller
    /// forgets all of it when it restarts (after sleep, for one), so there is one list of what is wanted and it is
    /// written again whenever the controller comes back. What stood there before the first write is kept and put back
    /// when the device goes back to its maker.
    /// </summary>
    internal static class ClawController
    {
        private static readonly object Gate = new();
        private static IReadOnlyDictionary<string, GamepadInputId?>? _buttons;
        private static int? _rumble;
        private static bool _hasRumble, _started, _queued;
        private static ClawLights.Look? _lights;
        private static readonly Dictionary<string, string> Written = new();
        private static int _tries;
        private static string? _heldLogged;

        private static ClawControllerSettings Saved => SettingsStore.Data.ClawController ??= new ClawControllerSettings();

        /// <summary>Follows the controller and who has it, from the first thing wanted of it on (or at start, for the back buttons).</summary>
        internal static void Start()
        {
            lock (Gate)
            {
                if (_started) return;
                _started = true;
            }
            AllyButtons.ClawControllerSeen += () => Again("the controller is back", 1000);
            PowerService.ControlChanged += scarlett =>
            {
                if (scarlett) Again("Scarlett has the controller", 0);
                else _ = Task.Run(HandBackAsync);
            };
            PowerService.ControlStatusChanged += () => Write("control apps changed", 0);
        }

        internal static void WantButtons(IReadOnlyDictionary<string, GamepadInputId?> wanted)
        {
            Start();
            lock (Gate) _buttons = wanted;
            Write("back buttons' maps", 0);
        }

        /// <summary>Null = as it came.</summary>
        internal static void WantRumble(int? percent)
        {
            Start();
            lock (Gate)
            {
                if (_hasRumble && _rumble == percent) return;
                (_hasRumble, _rumble) = (true, percent);
            }
            Write("rumble strength", 0);
        }

        internal static void WantLights(ClawLights.Look look, string why)
        {
            Start();
            lock (Gate) _lights = look;
            Write(why, 0);
        }

        /// <summary>Forgets what the controller was last told, so all of it is written again.</summary>
        internal static void Again(string why, int delayMs)
        {
            lock (Gate) { Written.Clear(); _tries = 0; }
            Write(why, delayMs);
        }

        private static void Write(string why, int delayMs)
        {
            lock (Gate)
            {
                if (_queued && delayMs == 0) return; // the write that waits takes this along
                _queued = true;
            }
            _ = Task.Run(async () =>
            {
                await Task.Delay(Math.Max(30, delayMs));
                lock (Gate) _queued = false;
                try { WriteNow(why); }
                catch (Exception ex) { DebugLogger.Log($"[Claw] {why}: {ex.GetType().Name} {ex.Message}"); }
            });
        }

        private static void WriteNow(string why)
        {
            if (!PowerService.ScarlettControl) return;
            if (ControlSoftware.LightingHeldBy(PowerService.ControlStatus, ControlApps.GHelperControllerMode) is { } app)
            {
                if (_heldLogged != app.Name) DebugLogger.Log($"[Claw] {why}: the controller is left alone, {app.Name} has it");
                _heldLogged = app.Name;
                return;
            }
            _heldLogged = null;
            var jobs = Jobs();
            if (jobs.Count == 0) return;
            string? outcome = ClawPad.With(why, line => Run(line, jobs, why));
            if (outcome == "") return;
            int tries;
            lock (Gate) tries = ++_tries;
            // The controller answers late right after a wake; a write that failed is tried a few more times, then left until it comes back.
            if (tries <= 5 && ClawModel.PreviewBoard == null) Write($"{why}, try {tries + 1}", 1500 * tries);
        }

        private sealed record Job(string Name, int Place, byte[] Data);

        /// <summary>What the controller hasn't been told yet.</summary>
        private static List<Job> Jobs()
        {
            var jobs = new List<Job>();
            lock (Gate)
            {
                if (_buttons is { } buttons)
                    foreach (var (button, target) in buttons)
                        if (ClawBackButtons.PlaceOf(button) is { } place && ClawBackButtons.EntryFor(button, target) is { } entry) jobs.Add(new Job(button, place, entry));
                if (_hasRumble && (_rumble is not null || Saved.RumbleOriginal != null))
                    jobs.Add(new Job("rumble", ClawPadReports.RumblePlace, _rumble is { } percent ? ClawPadReports.Rumble(percent) : Convert.FromHexString(Saved.RumbleOriginal!)));
                if (_lights is { } look) jobs.Add(new Job("lights", ClawLights.Place, ClawLights.Block(look)));
                jobs.RemoveAll(job => Written.TryGetValue(job.Name, out var last) && last == Convert.ToHexString(job.Data));
            }
            return jobs;
        }

        /// <summary>Empty when all went through, else what didn't.</summary>
        private static string Run(ClawPad.Line line, List<Job> jobs, string why)
        {
            // Asked again with the line in hand: a hand-back that came in between has the last word.
            if (!PowerService.ScarlettControl) return "";
            if (line.Product == ClawPadReports.PlainProduct)
            {
                // Games know the controller only as an Xbox pad. It leaves and comes back as one, and all is written then.
                DebugLogger.Log($"[Claw] {why}: the controller is not an Xbox pad; asking it to be one");
                line.Write(ClawPadReports.BeXboxPad());
                return "mode";
            }
            var failed = new List<string>();
            foreach (var job in jobs)
            {
                bool ok = Remember(line, job) && line.WriteChecked(job.Place, job.Data);
                if (ok) lock (Gate) Written[job.Name] = Convert.ToHexString(job.Data);
                else failed.Add(job.Name);
            }
            DebugLogger.Log($"[Claw] {why}: wrote {string.Join(", ", jobs.Select(job => job.Name).Except(failed).DefaultIfEmpty("nothing"))}"
                + (failed.Count > 0 ? $"; NOT written: {string.Join(", ", failed)}" : ""));
            if (failed.Count == 0) lock (Gate) _tries = 0;
            return string.Join(", ", failed);
        }

        /// <summary>Keeps what stands at the job's place before Scarlett's first write there. False when it can't be read or isn't what belongs there.</summary>
        private static bool Remember(ClawPad.Line line, Job job)
        {
            var saved = Saved;
            if (job.Name == "lights" ? saved.LightsOriginal != null : job.Name == "rumble" ? saved.RumbleOriginal != null : saved.BackButtonsOriginal?.ContainsKey(job.Name) == true)
                return true;
            var before = line.Read(job.Place, job.Data.Length);
            if (before == null) return false;
            bool known = job.Name == "lights" ? ClawLights.LooksLikeLights(before)
                : job.Name == "rumble" ? before.All(strength => strength <= 100)
                : ClawBackButtons.LooksLikeEntry(before);
            if (!known)
            {
                DebugLogger.Log($"[Claw] {job.Name}: what stands there ({Convert.ToHexString(before.AsSpan(0, Math.Min(12, before.Length)))}) isn't known, so nothing is written");
                return false;
            }
            if (ClawBackButtons.IsStandIn(job.Name, before)) return true;
            string hex = Convert.ToHexString(before);
            if (job.Name == "lights") saved.LightsOriginal = hex;
            else if (job.Name == "rumble") saved.RumbleOriginal = hex;
            else (saved.BackButtonsOriginal ??= new())[job.Name] = hex;
            SettingsStore.Save();
            DebugLogger.Log($"[Claw] {job.Name}: kept as it was");
            return true;
        }

        /// <summary>
        /// Scarlett is closing: a back button that types a key only Scarlett listens for gets back what it had. The rest stays as
        /// the player has it. Waited for, but only a moment.
        /// </summary>
        internal static void Close()
        {
            if (!PowerService.ScarlettControl || ClawModel.PreviewBoard != null) return;
            var work = Task.Run(() => ClawPad.With("closing", line =>
            {
                if (line.Product == ClawPadReports.PlainProduct) return "";
                var back = Originals().Where(job => line.Read(job.Place, job.Data.Length) is { } now && ClawBackButtons.IsStandIn(job.Name, now)
                    && line.WriteChecked(job.Place, job.Data)).Select(job => job.Name).ToList();
                if (back.Count > 0) DebugLogger.Log($"[Claw] Scarlett is closing: {string.Join(", ", back)} as before");
                return "";
            }));
            if (!work.Wait(1500)) DebugLogger.Log("[Claw] Scarlett is closing: the controller didn't answer in time");
        }

        /// <summary>The controller as it was before Scarlett took it.</summary>
        private static async Task HandBackAsync()
        {
            lock (Gate) Written.Clear();
            // It may be asleep or busy with the maker's software starting; after a few tries its own restart clears it.
            for (int tries = 1; tries <= 5 && !PowerService.ScarlettControl; tries++)
            {
                if (HandBack()) return;
                await Task.Delay(1500 * tries);
            }
        }

        /// <summary>What was kept before Scarlett's first write.</summary>
        private static List<Job> Originals()
        {
            var saved = Saved;
            var jobs = new List<Job>();
            foreach (var (button, hex) in saved.BackButtonsOriginal ?? new())
                if (ClawBackButtons.PlaceOf(button) is { } place) jobs.Add(new Job(button, place, Convert.FromHexString(hex)));
            if (saved.RumbleOriginal is { } rumble) jobs.Add(new Job("rumble", ClawPadReports.RumblePlace, Convert.FromHexString(rumble)));
            if (saved.LightsOriginal is { } lights) jobs.Add(new Job("lights", ClawLights.Place, Convert.FromHexString(lights)));
            return jobs;
        }

        /// <summary>True when nothing is left to put back.</summary>
        private static bool HandBack()
        {
            if (ClawModel.PreviewBoard != null) return true;
            return ClawPad.With("handing the controller back", line =>
            {
                if (PowerService.ScarlettControl) return "";
                var jobs = Originals(); // with the line in hand: a last write of Scarlett's may just have kept them
                if (jobs.Count == 0) return "";
                if (line.Product == ClawPadReports.PlainProduct) return "mode"; // its settings are at other places then
                var failed = jobs.Where(job => !line.WriteChecked(job.Place, job.Data)).Select(job => job.Name).ToList();
                DebugLogger.Log($"[Claw] handed the controller back{(failed.Count > 0 ? $"; NOT taken: {string.Join(", ", failed)}" : "")}");
                if (failed.Count == 0)
                {
                    // What the maker's software sets from here on is what stands there before the next time.
                    var saved = Saved;
                    (saved.BackButtonsOriginal, saved.RumbleOriginal, saved.LightsOriginal) = (null, null, null);
                    SettingsStore.Save();
                }
                return string.Join(", ", failed);
            }) == "";
        }
    }

    /// <summary>The Claw's back buttons as buttons of the pad, or as keys Scarlett listens for.</summary>
    internal sealed class ClawBackButtonRemap : IBackButtonRemap
    {
        public string? NoteKey => "BackButtonsClawNote";
        public string DescriptionKey => "DeviceBackButtonsClawDescription";
        public string SecondaryNoteKey => "SecondaryBackButtonClawNote";
        public void Start() => ClawController.Start();
        public void Close() => ClawController.Close();
        public void Apply(IReadOnlyDictionary<string, GamepadInputId?> wanted) => ClawController.WantButtons(wanted);
    }

    /// <summary>The Claw's rumble strength: one number for both grips.</summary>
    internal sealed class ClawVibrationStrength : IVibrationStrength
    {
        private static string Device => Handheld.Current.Name;
        public string? NoteKey => null;

        public void UserChanged() => (SettingsStore.Data.ClawController ??= new ClawControllerSettings()).VibrationSetOn = Device;

        public void Apply(int? percent)
        {
            if (SettingsStore.Data.ClawController?.VibrationSetOn != Device) return;
            ClawController.WantRumble(percent is { } p ? ControllerFeel.ClampVibration(p) : null);
        }
    }

    /// <summary>The Claw's lights. The controller plays the effects by itself; Windows' Dynamic Lighting doesn't know them.</summary>
    internal sealed class ClawControllerLights : IControllerLights
    {
        public bool Supported => true;
        public bool IsOwnLampArray(string deviceId) => ClawPadReports.IsPadPath(deviceId);
        public StickLightingMode DefaultMode => StickLightingMode.Controller;
        public bool BrightnessDims(string? effect) => true;
        public void Send(StickLighting lighting, bool dark, string why, bool user) => ClawController.WantLights(ClawLights.LookFor(lighting, dark), why);
        public void Forget() { }
    }

    internal sealed class ClawStickLighting : IStickLighting
    {
        public bool Supported => AllyLighting.Supported;
        public void SetDark(bool dark) => AllyLighting.SetDark(dark);
        public string? UnsupportedReasonKey => null;
        public string? NoteKey => null;
        public IControllerLights? Controller { get; } = new ClawControllerLights();
    }

    internal sealed class ClawControllerConfig : IControllerConfig
    {
        public bool HardwareRemapping => false;
        public bool TriggerRanges => false;
        public bool Feel => false;
        public bool IsBackButton(GamepadInputId id) => Handheld.IsBackButton(id);
        public bool IsBuiltInGamepad(ushort vendorId, ushort productId) => ClawPadReports.IsBuiltInGamepad(vendorId, productId);
        public IVibrationStrength? Vibration { get; } = new ClawVibrationStrength();
        public ITouchpadSwitch? Touchpad => null;
        public IBackButtonRemap? BackButtons { get; } = new ClawBackButtonRemap();
    }

    internal sealed class ClawDeviceButtons : IDeviceButtons
    {
        public DeviceButtonFamily? Family => DeviceButtonFamily.Claw;
        public bool OemOwnsButtonsWhileOemInControl => true;
        public string MenuButtonName => L10n.Get("ClawMenuButton");
        public ISystemButton? SystemButton => null;
    }

    internal sealed class ClawPowerButton : IPowerButton
    {
        public bool CanRun => true;
        public bool? HasXboxButton => null;
        public bool NeedsTraceFamily => true;
        // The button is just past the screen's corner, as on the Xbox Ally: the hint sits in the corner.
        public double HintInset => 0.058;
        public HintSide HintEdgeSide => HintSide.Left;
        public string NeedsApprovalKey => "EnhancedSleepNeedsApprovalHandheld";
        public string SetUpDescriptionKey => "SetUpEnhancedSleepDescriptionHandheld";
    }
}
