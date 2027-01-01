using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Turns Legion Space's background pieces off (Scarlett power control) or back on (Legion Space control), the way
    /// Handheld Companion and GoPilot do for the Legion Go (the same service, and the programs it leaves running), in one
    /// elevated PowerShell command (one admin prompt), like <see cref="ArmouryCrateServices"/>.
    ///
    /// Taking over also installs Scarlett's helper (<see cref="LegionScripts.HelperScript"/>), or renews an older one.
    /// Lenovo's firmware interface refuses callers that aren't elevated, and Scarlett isn't, so the helper is a script in
    /// an administrators-only folder that a scheduled task starts elevated, without a prompt, when Scarlett asks: the way
    /// Handheld Companion and Lenovo Legion Toolkit get their own admin rights at sign-in. It stays running while Scarlett
    /// does and answers on a named pipe only the signed-in user can open (<see cref="Devices.LegionHelperProtocol"/>);
    /// Scarlett 0.2.4's helper instead ran once per request (a request file in, an answer in HKLM out) and is still
    /// served that way until the handoff runs again (LegionPower).
    /// </summary>
    internal static class LegionSpace
    {
        internal const string HelperTask = LegionScripts.HelperTask;

        private static readonly MakerParts Parts = new("Legion Space", LegionScripts.Services, LegionScripts.Processes, HelperTask);

        /// <inheritdoc cref="MakerParts.TakenBackReason"/>
        internal static string? TakenBackReason(bool helperNeeded) => Parts.TakenBackReason(helperNeeded);
        internal static bool Installed => Parts.Installed;
        internal static bool Running => Parts.Running;
        internal static bool HelperInstalled => Parts.HelperInstalled;

        /// <summary>Legion Space's service is disabled and stopped, whoever did that: nothing answers Legion L and R for it. False when that can't be read.</summary>
        internal static bool ServiceOff()
        {
            try { return UnfinishedSwitch.OemSwitchedOff(ArmouryCrateServices.StatesOf(LegionScripts.Services)); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: Legion Space is off the way Scarlett's handoff leaves it, whatever
        /// the setting says (<see cref="UnfinishedSwitch.LegionSpaceSwitchedOff"/>). The helper counts by its file, which every
        /// user can read; whether its task is registered can't always be told. False when anything can't be read.
        /// </summary>
        internal static bool SwitchedOff()
        {
            try
            {
                return UnfinishedSwitch.LegionSpaceSwitchedOff(ArmouryCrateServices.StatesOf(LegionScripts.Services),
                    helperLeft: Devices.LegionLink.InstalledHelperVersion() != null, running: Running);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Legion Space check failed: {ex.Message}");
                return false;
            }
        }

        /// <param name="onStep">Gets each progress marker the handoff writes (see <see cref="ArmouryCrateServices.RunElevatedAsync"/>).
        /// The markers go around <see cref="LegionScripts.ChangeScript"/>: one before it for Legion Space, and one at the
        /// start of the Game Bar slot change it runs last.</param>
        /// <param name="others">Run after Legion Space's own change, inside the same rollback (<see cref="LegionScripts.ChangeScript"/>).</param>
        /// <param name="fullFanOff">Handing back: full fan speed goes off (Scarlett had turned it on).</param>
        internal static Task<bool> SetEnabledAsync(bool enabled, LegionModel model, Action<string>? onStep = null, string others = "", bool fullFanOff = false)
        {
            string helperPath = Devices.LegionLink.HelperPath;
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            string user = identity.Name;
            string sid = identity.User?.Value ?? "";
            if (!enabled && !LegionScripts.ValidSid(sid))
            {
                DebugLogger.Log($"[Power] not handing control to Scarlett: this account's SID '{sid}' isn't a user's");
                return Task.FromResult(false);
            }
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Legion Space services (helper for {user} at {helperPath})");
            string helper = enabled ? "" : LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                Devices.LegionHelperProtocol.PipeName, sid, LegionModel.MinWatts, model.MaxWatts, model.FanCurveFloor,
                LowestWatts: model.LowestWatts, MaxSlow: model.MostBoost.Slow, MaxFast: model.MostBoost.Fast));
            string change = LegionScripts.ChangeScript(enabled, user, helperPath, helper,
                "Step 'widget'; " + ArmouryCrateServices.SlotScript(!enabled, makersWidget: null), others, fullFanOff);
            return ArmouryCrateServices.RunElevatedAsync($"Step '{(enabled ? "maker-on" : "maker-off")}'\n" + change, onStep);
        }
    }
}
