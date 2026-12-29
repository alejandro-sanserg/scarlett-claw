using System;
using System.IO;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>MSI Center M, the Claw's own control software: whether it is there, whether it runs, and the handoff between it and Scarlett.</summary>
    internal static class MsiCenter
    {
        internal const string Name = "MSI Center M";

        internal static string HelperPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Scarlett", "claw-power.ps1");

        private static readonly MakerParts Parts = new(Name, ClawScripts.Services, ClawScripts.Processes, ClawScripts.HelperTask);

        /// <summary>Why Scarlett no longer has the device, or null while it does. An update of MSI's can switch its parts back on.</summary>
        internal static string? TakenBackReason() => Parts.TakenBackReason(helperNeeded: true);
        internal static bool Installed => Parts.Installed;
        internal static bool Running => Parts.Running;
        internal static bool HelperInstalled => Parts.HelperInstalled;

        internal static Task<bool> SetEnabledAsync(bool enabled, ClawModel model, Action<string>? onStep = null, string others = "")
        {
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            string sid = identity.User?.Value ?? "";
            if (!enabled && !HelperScripts.ValidSid(sid))
            {
                DebugLogger.Log("[Power] not handing control to Scarlett: this account's SID isn't a user's");
                return Task.FromResult(false);
            }
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} MSI Center M (helper at {HelperPath})");
            string helper = enabled ? "" : ClawScripts.HelperScript(new ClawScripts.HelperSettings(
                Devices.ClawHelperProtocol.PipeName, sid, ClawModel.MinWatts, model.MaxWatts, ClawModel.MaxBoost));
            string change = ClawScripts.ChangeScript(enabled, identity.Name, HelperPath, helper,
                "Step 'widget'; " + ArmouryCrateServices.SlotScript(!enabled, makersWidget: null), others);
            return ArmouryCrateServices.RunElevatedAsync($"Step '{(enabled ? "maker-on" : "maker-off")}'\n" + change, onStep);
        }
    }
}
