using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// The MSI Claw's buttons: the two lower ones from the firmware's events (<see cref="ClawButtons"/>), the back
    /// ones from the keys the controller's own keyboard sends for them (<see cref="Devices.ClawStandInKeys"/>). They
    /// go out through the same events as the Legion Go's, which has press, back buttons and layer alike.
    /// <para>Two threads: the key hook's, which decides about each key and does nothing else, and the listener's with its
    /// window, to which the hook and the firmware's events only post, so everything is raised from there.</para>
    /// </summary>
    public static partial class AllyButtons
    {
        /// <summary>The Claw's controller is back (it restarts after sleep) and has forgotten what Scarlett set on it. Raised on the listener's thread.</summary>
        public static event Action? ClawControllerSeen;

        private static readonly HashSet<IntPtr> _clawPads = new();
        private static long _clawSeenAt = long.MinValue / 2, _clawKeyAt;
        private static bool _clawSeenOnce;
        /// <summary>Scarlett has the device: only then does it take keys. With MSI Center M in control they are MSI's.</summary>
        private static volatile bool _clawTakes;
        private static ManagementEventWatcher? _clawEvents;
        private static bool _clawEventsFailed;
        private static IntPtr _clawWindow;
        /// <summary>To the listener's window: an event of the firmware (its number), a back button (1 or 2, and whether it went down).</summary>
        private const uint ClawEventMessage = 0x8000 + 1, ClawBackMessage = 0x8000 + 2;

        // The hook's thread only.
        private static readonly Devices.ClawStandInKeys _clawKeys = new();
        private static readonly ClawWinKey _clawWin = new();
        private static readonly KeyHook _clawHookProc = ClawKeyHook; // kept alive: Windows holds only a pointer to it
        private static IntPtr _clawHook;
        private static uint _clawHookThread;
        private static IntPtr _clawWait; // the timer of a right Ctrl that waits for its F23
        /// <summary>To the hook's thread: set the hook anew, let go of a held back button.</summary>
        private const uint ClawRenewHook = 0x8000 + 1, ClawLetGo = 0x8000 + 2;

        private static void RunClaw()
        {
            _proc = ClawWindowProc;
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettClawButtons", hInstance = GetModuleHandle(null) };
            RegisterClassEx(ref wc);
            var hwnd = CreateWindowEx(0, "ScarlettClawButtons", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            _clawWindow = hwnd;
            Power.PowerService.ControlChanged += scarlett =>
            {
                _clawTakes = scarlett;
                if (!scarlett) LetGoClawButtons();
            };
            _clawTakes = Power.PowerService.ScarlettControl;
            StartClawHook();
            _ = Task.Run(StartClawEvents); // asking WMI takes a while, and the window's messages shouldn't wait for it
            // Only to learn when the controller comes and goes (ClawPadReports.CommandLines says why nothing else).
            var pads = Array.ConvertAll(Devices.ClawPadReports.CommandLines, its =>
                new RAWINPUTDEVICE { usUsagePage = its.Page, usUsage = its.Usage, dwFlags = 0x00000100 /* RIDEV_INPUTSINK */ | 0x00002000 /* RIDEV_DEVNOTIFY */, hwndTarget = hwnd });
            if (!RegisterRawInputDevices(pads, (uint)pads.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                DebugLogger.Log($"[AllyButtons] Claw: the controller coming back can't be noticed: {Marshal.GetLastWin32Error()}");
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private static IntPtr ClawWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case ClawEventMessage:
                    ClawEvent(wParam);
                    return IntPtr.Zero;
                case ClawBackMessage:
                    ClawChanged(wParam == 1 ? DeviceButtons.ClawM1 : DeviceButtons.ClawM2, lParam != IntPtr.Zero);
                    return IntPtr.Zero;
                case 0x00FE /* WM_INPUT_DEVICE_CHANGE */ when wParam == (IntPtr)1 /* GIDC_ARRIVAL */:
                    ClawArrived(lParam);
                    break;
                case 0x00FE when _clawPads.Remove(lParam):
                    DebugLogger.Log("[AllyButtons] Claw: the controller went away");
                    LetGoClawButtons();
                    break;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        // ---- The two lower buttons ----

        private static void StartClawEvents()
        {
            ManagementEventWatcher? watcher = null;
            try
            {
                watcher = new ManagementEventWatcher(new ManagementScope(ClawButtons.EventScope), new EventQuery(ClawButtons.EventQuery));
                watcher.EventArrived += (_, args) =>
                {
                    try { PostMessage(_clawWindow, ClawEventMessage, (IntPtr)Convert.ToInt64(args.NewEvent[ClawButtons.EventValue]), IntPtr.Zero); }
                    catch (Exception ex) { DebugLogger.Log($"[AllyButtons] Claw: an event that can't be read: {ex.Message}"); }
                    finally { args.NewEvent.Dispose(); }
                };
                watcher.Stopped += (sender, args) =>
                {
                    if (!ReferenceEquals(sender, _clawEvents)) return;
                    DebugLogger.Log($"[AllyButtons] Claw: Windows stopped the buttons' events ({args.Status}); starting them again");
                    AgainClawEvents(1000);
                };
                _clawEvents = watcher;
                watcher.Start();
                _clawEventsFailed = false;
                DebugLogger.Log("[AllyButtons] Claw: listening to the two lower buttons");
            }
            catch (Exception ex)
            {
                if (!_clawEventsFailed) DebugLogger.Log($"[AllyButtons] Claw: the two lower buttons can't be heard, trying again: {ex.Message}");
                _clawEventsFailed = true;
                AgainClawEvents(30_000);
            }
        }

        private static void AgainClawEvents(int delayMs)
        {
            var old = Interlocked.Exchange(ref _clawEvents, null);
            _ = Task.Delay(delayMs).ContinueWith(_ =>
            {
                try { old?.Dispose(); } catch { } // not from its own event
                StartClawEvents();
            }, TaskScheduler.Default);
        }

        private static void ClawEvent(long value)
        {
            if (ClawButtons.PressFor(value) is not { } code)
            {
                if (_rawLog) DebugLogger.Log($"[AllyButtons] Claw: event {value & 0xFF}");
                return;
            }
            NoteInput(); // Sleep when idle: a device button is input
            DebugLogger.Log($"[AllyButtons] Claw: {(code == LibraryPress ? "lower left" : "lower right")}");
            // The left button also types Win+G. No key heard with it: Windows dropped the hook (it does that when a hook was slow once).
            if (code == LibraryPress && Environment.TickCount64 - Interlocked.Read(ref _clawKeyAt) > 1500) ToClawHook(ClawRenewHook);
            if (BringsBackFrozenGame("Claw button")) return;
            LegionPressed?.Invoke(code, _legionLayer.Held);
        }

        // ---- The back buttons, and the controller coming back ----

        private static void ClawArrived(IntPtr device)
        {
            string? name = DeviceName(device);
            if (!Devices.ClawPadReports.IsPadPath(name) || !_clawPads.Add(device)) return;
            long now = Environment.TickCount64;
            if (now - _clawSeenAt < 1000) return; // more than one collection of the same controller
            _clawSeenAt = now;
            DebugLogger.Log("[AllyButtons] Claw: the controller is there");
            ToClawHook(ClawRenewHook);
            // Games know it only as an Xbox pad.
            if (_clawSeenOnce && Devices.ClawPadReports.IsXboxPadPath(name)) QuickResume.OnBuiltInControllerBack();
            _clawSeenOnce = true;
            try { ClawControllerSeen?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[AllyButtons] Claw: after the controller came back: {ex.Message}"); }
        }

        private static void ClawChanged(string button, bool down)
        {
            if (down) NoteInput();
            if (_rawLog) DebugLogger.Log($"[AllyButtons] Claw: {button} {(down ? "down" : "up")}");
            if (down) _legionLayer.Press(button, IsLayerButton?.Invoke(button) == true);
            else _legionLayer.Release(button);
            bool layer = _legionLayer.Held;
            _deviceLayerHeld = layer;
            long now = Environment.TickCount64;
            RaiseLegion(down ? _legionGestures.Press(button, now, false, layer) : _legionGestures.Release(button, now));
        }

        /// <summary>Let go of a held back button of an MSI Claw, as <see cref="LetGoLegionButtons"/>. Nothing happens on another device. Any thread.</summary>
        public static void LetGoClawButtons() => ToClawHook(ClawLetGo);

        // ---- The keys: Win+G, and those of the back buttons ----

        private static void StartClawHook()
        {
            var thread = new Thread(() =>
            {
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // from here on messages can be posted to this thread
                Volatile.Write(ref _clawHookThread, GetCurrentThreadId());
                SetClawHook();
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == ClawRenewHook) SetClawHook();
                    else if (msg.message == 0x0113 /* WM_TIMER */)
                    {
                        KillTimer(IntPtr.Zero, msg.wParam);
                        _clawWait = IntPtr.Zero;
                        TypeCtrl(_clawKeys.WaitOver());
                    }
                    else if (msg.message == ClawLetGo && _clawKeys.LetGo() is { } gone) PostClawBack(gone);
                }
            })
            // Windows waits for the hook at every key, so it has a thread that does nothing else.
            { IsBackground = true, Name = "ClawKeys", Priority = ThreadPriority.Highest };
            thread.Start();
        }

        private static void ToClawHook(uint message)
        {
            uint thread = Volatile.Read(ref _clawHookThread);
            if (thread != 0) PostThreadMessage(thread, message, IntPtr.Zero, IntPtr.Zero);
        }

        private static void PostClawBack((string Button, bool Down) change) =>
            PostMessage(_clawWindow, ClawBackMessage, change.Button == DeviceButtons.ClawM1 ? 1 : 2, change.Down ? 1 : 0);

        private static void SetClawHook()
        {
            if (_clawHook != IntPtr.Zero) UnhookWindowsHookEx(_clawHook);
            _clawHook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _clawHookProc, GetModuleHandle(null), 0);
            if (_clawHook == IntPtr.Zero) DebugLogger.Log($"[AllyButtons] Claw: the buttons' keys can't be held back: {Marshal.GetLastWin32Error()}");
        }

        /// <summary>Called by Windows for every key, before any program sees it.</summary>
        private static IntPtr ClawKeyHook(int code, IntPtr what, IntPtr data)
        {
            try
            {
                // Scarlett's own keys pass unseen, by its mark on them.
                if (code >= 0 && Marshal.ReadIntPtr(data, 16) /* dwExtraInfo */ != GameSession.OwnKey
                    && Marshal.ReadInt32(data, 8) is var flags
                    && TakesClawKey(Marshal.ReadInt32(data) /* vkCode */, down: (flags & 0x80 /* LLKHF_UP */) == 0, typed: (flags & 0x10 /* LLKHF_INJECTED */) != 0))
                    return 1;
            }
            catch { } // nothing may leave a hook
            return CallNextHookEx(IntPtr.Zero, code, what, data);
        }

        /// <summary>Whether the key goes no further. Scarlett does what is in its place. typed: by a program, not on a keyboard.</summary>
        private static bool TakesClawKey(int key, bool down, bool typed)
        {
            if (key is Devices.ClawStandInKeys.F23 or Devices.ClawStandInKeys.RightCtrl)
            {
                if (!_clawTakes) return false;
                var heard = _clawKeys.Key(key, down, win: Down(ClawWinKey.LeftWin), shift: Down(0x10), Environment.TickCount64, typed);
                TypeCtrl(heard.Type);
                if (_clawKeys.Waits) _clawWait = SetTimer(IntPtr.Zero, _clawWait, Devices.ClawStandInKeys.WaitMs, IntPtr.Zero);
                if (heard.Lost is { } lost) PostClawBack((lost, false));
                if (heard.Change is { } change) PostClawBack(change);
                return heard.Take;
            }
            if (key is not (ClawWinKey.LeftWin or ClawWinKey.G or ClawWinKey.Tab)) return false;
            Interlocked.Exchange(ref _clawKeyAt, Environment.TickCount64);
            if (!_clawTakes) return false;
            // Win+Alt+G and the like are shortcuts of their own (Windows records with it); the button types none.
            bool more = Down(0x10) || Down(0x11) || Down(0x12) || Down(ClawWinKey.RightWin);
            switch (_clawWin.Key(key, down, Down(ClawWinKey.LeftWin), Environment.TickCount64, more))
            {
                case ClawWinKey.Do.Drop:
                    return true;
                case ClawWinKey.Do.DropAndLetGoWin:
                    // A key that means nothing goes first, or Windows takes the lone Windows key for "open Start".
                    GameSession.SendKeys((0xFF, true), (0xFF, false), (ClawWinKey.LeftWin, false));
                    return true;
                case ClawWinKey.Do.TypeWinTab:
                    GameSession.SendKeys((ClawWinKey.LeftWin, true), (ClawWinKey.Tab, true), (ClawWinKey.Tab, false), (ClawWinKey.LeftWin, false));
                    return true;
                default:
                    return false;
            }

            static bool Down(int vk) => GetAsyncKeyState(vk) < 0;
        }

        private static void TypeCtrl(Devices.ClawStandInKeys.Ctrl what)
        {
            const ushort ctrl = Devices.ClawStandInKeys.RightCtrl;
            if (what == Devices.ClawStandInKeys.Ctrl.Tap) GameSession.SendKeys((ctrl, true), (ctrl, false));
            else if (what != Devices.ClawStandInKeys.Ctrl.Nothing) GameSession.SendKeys((ctrl, what == Devices.ClawStandInKeys.Ctrl.Down));
        }

        private delegate IntPtr KeyHook(int code, IntPtr what, IntPtr data);

        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, KeyHook hook, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hwnd, IntPtr id);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    }
}
