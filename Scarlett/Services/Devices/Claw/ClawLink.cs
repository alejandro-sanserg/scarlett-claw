using Scarlett.Services.Power;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The way to the Claw's firmware: Scarlett's elevated helper, one request at a time and off the UI thread. The firmware's
    /// interface answers administrators only, so without the helper nothing is read or written.
    /// </summary>
    internal static class ClawLink
    {
        private static readonly object QueueGate = new();
        private static Task _work = Task.CompletedTask;
        private static LegionHelperClient? _client;
        private static volatile bool _paused, _installed, _started;
        private static int? _version;
        private static int _reconnecting;

        internal static bool Preview => ClawModel.PreviewBoard != null;
        /// <summary>The helper is installed: requests can be sent.</summary>
        internal static bool Ready => Preview || (_installed && !_paused);
        /// <summary>The helper is an older Scarlett's, until the handoff runs again.</summary>
        internal static bool HelperBehind => !Preview && _installed && _version < ClawHelperProtocol.Version;
        internal static string? UnavailableReasonKey => Ready ? null : "ClawHelperNeeded";

        /// <summary>The device woke, as the helper noticed it.</summary>
        internal static event Action? Resumed;
        /// <summary>The helper answers: for the first time, or again.</summary>
        internal static event Action? Answering;

        private static int? InstalledVersion()
        {
            try
            {
                if (!MsiCenter.HelperInstalled || !File.Exists(MsiCenter.HelperPath)) return null;
                using var reader = new StreamReader(MsiCenter.HelperPath);
                return LegionHelperProtocol.VersionOf(reader.ReadLine());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Claw] helper file not readable: {ex.Message}");
                return null;
            }
        }

        /// <summary>Looks for the helper and connects to it. At the start, and after every handoff.</summary>
        internal static void Refresh(string why)
        {
            _paused = false;
            if (Preview) return;
            int? version = InstalledVersion();
            if ((version != null) != _installed || version != _version || !_started)
                DebugLogger.Log($"[Claw] firmware reached through: {(version is int v ? $"Scarlett's helper (protocol {v})" : "nothing (Scarlett's helper isn't installed)")} ({why})");
            _started = true;
            _version = version;
            _installed = version != null;
            if (!_installed) { _client?.Close(); return; }
            if (_client == null)
            {
                _client = new LegionHelperClient(ClawHelperProtocol.PipeName, ClawScripts.HelperTask, logTag: "Claw");
                _client.EventLine += line =>
                {
                    if (line != "resume") return;
                    DebugLogger.Log("[Claw] the helper noticed a wake");
                    Raise(Resumed);
                };
                _client.Disconnected += Reconnect;
                _client.Answering += () => Raise(Answering);
            }
            Queue(() => _client?.EnsureConnected());
        }

        /// <summary>Before a handoff: the helper's file is about to change, so nothing is asked meanwhile.</summary>
        internal static void Pause()
        {
            _paused = true;
            _client?.Close();
        }

        /// <summary>One request and its answer; null without one. Blocks: only from <see cref="Queue"/>.</summary>
        internal static string? Call(string command)
        {
            if (Preview)
            {
                DebugLogger.Log($"[Claw] preview: would ask the firmware '{command}'");
                return "ok preview";
            }
            return _paused || !_installed ? null : _client?.Call(command);
        }

        internal static Task Pending { get { lock (QueueGate) return _work; } }

        internal static void Queue(Action action)
        {
            lock (QueueGate)
                _work = _work.ContinueWith(_ =>
                {
                    try { action(); }
                    catch (Exception ex) { DebugLogger.Log($"[Claw] firmware work failed: {ex.GetType().Name} {ex.Message}"); }
                }, TaskScheduler.Default);
        }

        private static void Raise(Action? handlers)
        {
            try { handlers?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Claw] after the helper's word: {ex.GetType().Name} {ex.Message}"); }
        }

        private static void Reconnect()
        {
            if (_paused || !_installed || Interlocked.Exchange(ref _reconnecting, 1) != 0) return;
            _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ =>
            {
                Volatile.Write(ref _reconnecting, 0);
                if (!_paused && _installed) Queue(() => _client?.EnsureConnected());
            }, TaskScheduler.Default);
        }
    }
}
