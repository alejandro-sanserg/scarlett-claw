using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.ServiceProcess;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The background pieces of a maker's software that a handoff switches off (its services and programs) and the task of
    /// Scarlett's helper: whether they are there, and whether they run. Asked without admin rights.
    /// </summary>
    internal sealed class MakerParts(string software, string[] services, string[] processes, string helperTask)
    {
        /// <summary>
        /// With Scarlett in control, why the maker's software is no longer switched off (or Scarlett's helper is gone), or
        /// null when everything is as Scarlett left it.
        /// </summary>
        internal string? TakenBackReason(bool helperNeeded)
        {
            try
            {
                foreach (var name in services)
                {
                    using var sc = new ServiceController(name);
                    ServiceControllerStatus status;
                    ServiceStartMode start;
                    try { status = sc.Status; start = sc.StartType; }
                    catch (InvalidOperationException) { continue; } // not installed
                    if (status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) return $"{name} is running";
                    if (start != ServiceStartMode.Disabled) return $"{name} is set to start ({start})";
                }
                if (RunningProgram() is { } program) return $"{program} is running";
                if (helperNeeded && !HelperInstalled) return "Scarlett's helper is not installed";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] {software} check failed: {ex.Message}");
            }
            return null;
        }

        /// <summary>True when one of the services is on this PC.</summary>
        internal bool Installed
        {
            get
            {
                foreach (var name in services)
                {
                    try
                    {
                        using var sc = new ServiceController(name);
                        _ = sc.Status;
                        return true;
                    }
                    catch { } // not installed
                }
                return false;
            }
        }

        /// <summary>True when one of the services or programs is running.</summary>
        internal bool Running
        {
            get
            {
                try
                {
                    foreach (var name in services)
                    {
                        try
                        {
                            using var sc = new ServiceController(name);
                            if (sc.Status == ServiceControllerStatus.Running) return true;
                        }
                        catch (InvalidOperationException) { } // not installed
                    }
                    return RunningProgram() != null;
                }
                catch (Exception ex) { DebugLogger.Log($"[Power] {software} check failed: {ex.Message}"); }
                return false;
            }
        }

        /// <summary>True when the helper task is registered (or that can't be told).</summary>
        internal bool HelperInstalled
        {
            get
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\" + helperTask);
                    return key != null;
                }
                catch { return true; }
            }
        }

        private string? RunningProgram()
        {
            foreach (var name in processes)
            {
                var running = Process.GetProcessesByName(name);
                foreach (var process in running) process.Dispose();
                if (running.Length > 0) return name;
            }
            return null;
        }
    }
}
