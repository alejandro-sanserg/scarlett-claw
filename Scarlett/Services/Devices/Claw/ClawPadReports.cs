using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What is said to a Claw's controller and how its answers read. Pure: no device is touched here.
    /// The controller keeps its settings in a small memory; a write counts at once and is gone after a
    /// restart of the controller, because Scarlett never tells it to save (saving wears the chip).
    /// Command numbers, places and key codes are facts of the hardware, as in the Linux kernel's drivers/hid/hid-msi.c
    /// and hhd (https://github.com/hhd-dev/hhd).
    /// </summary>
    internal static class ClawPadReports
    {
        internal const ushort VendorId = 0x0DB0;
        /// <summary>The controller as an Xbox pad, and as a plain Windows controller (the way MSI's desktop mode and some tools leave it).</summary>
        internal const ushort XboxProduct = 0x1901, PlainProduct = 0x1902;
        private static readonly ushort[] Products = { XboxProduct, PlainProduct, 0x1903, 0x1904 };

        internal const int Length = 64;
        /// <summary>Most bytes one read or write carries.</summary>
        internal const int MostRead = 0x24, MostWrite = 55;

        private const byte Ask = 0x0F, Answer = 0x10, Mark = 0x3C;
        private const byte ReadMemory = 0x04, MemoryRead = 0x05, WriteMemory = 0x21, SwitchMode = 0x24;

        internal static bool IsBuiltInGamepad(ushort vendorId, ushort productId) =>
            vendorId == VendorId && Array.IndexOf(Products, productId) >= 0;

        /// <summary>A path or instance id of the Claw's own controller.</summary>
        internal static bool IsPadPath(string? path) => path != null && path.Contains("VID_0DB0", StringComparison.OrdinalIgnoreCase)
            && Array.Exists(Products, product => path.Contains($"PID_{product:X4}", StringComparison.OrdinalIgnoreCase));

        /// <summary>The same as an Xbox pad, the way games know it.</summary>
        internal static bool IsXboxPadPath(string? path) => IsPadPath(path) && path!.Contains($"PID_{XboxProduct:X4}", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The collections that take commands: one for the Xbox way, one for the plain way. Scarlett also listens to them (and
        /// to nothing else of the Claw's) to learn when the controller comes and goes. Never to a keyboard: a program that takes
        /// keyboards as raw input gets no more calls to its key hook while a window of its own is in front, and the lower left
        /// button then opens Game Bar over Scarlett.
        /// </summary>
        internal static readonly (ushort Page, ushort Usage)[] CommandLines = { (0xFFA0, 0x0001), (0xFFF0, 0x0040) };
        internal static bool TakesCommands(ushort usagePage, ushort usage, int outputLength) =>
            outputLength >= Length && Array.IndexOf(CommandLines, (usagePage, usage)) >= 0;

        private static byte[] Command(params byte[] body)
        {
            var report = new byte[Length];
            report[0] = Ask;
            report[3] = Mark;
            body.CopyTo(report, 4);
            return report;
        }

        /// <summary>The controller becomes an Xbox pad.</summary>
        internal static byte[] BeXboxPad() => Command(SwitchMode, 1);

        internal static byte[] Read(int place, int length)
        {
            if (length is < 1 or > MostRead) throw new ArgumentOutOfRangeException(nameof(length));
            return Command(ReadMemory, 1, (byte)(place >> 8), (byte)place, (byte)length);
        }

        internal static byte[] Write(int place, ReadOnlySpan<byte> data)
        {
            if (data.Length is < 1 or > MostWrite) throw new ArgumentOutOfRangeException(nameof(data));
            return Command(new byte[] { WriteMemory, 1, (byte)(place >> 8), (byte)place, (byte)data.Length }.Concat(data.ToArray()).ToArray());
        }

        /// <summary>The bytes an answer brings from this place, or null when the report is another one.</summary>
        internal static byte[]? Answered(ReadOnlySpan<byte> report, int place, int length)
        {
            if (report.Length < 9 + length || report[0] != Answer || report[3] != Mark || report[4] != MemoryRead) return null;
            if ((report[6] << 8 | report[7]) != place || report[8] < length) return null;
            return report.Slice(9, length).ToArray();
        }

        /// <summary>The pieces a longer block is written or read in: where each starts and how long it is.</summary>
        internal static IEnumerable<(int Offset, int Length)> Pieces(int length)
        {
            for (int at = 0; at < length; at += MostRead) yield return (at, Math.Min(MostRead, length - at));
        }

        // Rumble: two bytes, left and right, each 0-100.
        internal const int RumblePlace = 0x0022;
        internal static byte[] Rumble(int percent)
        {
            byte strength = (byte)Math.Clamp(percent, 0, 100);
            return new[] { strength, strength };
        }
    }

    /// <summary>What the two back buttons send. M1 is the right one, M2 the left one, seen from the front.</summary>
    internal static class ClawBackButtons
    {
        internal const int EntryLength = 7;
        private const byte Unused = 0xFF, RightCtrl = 0x79, F23 = 0x9C;

        /// <summary>Where a button's entry is kept while the controller is an Xbox pad.</summary>
        internal static int? PlaceOf(string button) => button switch
        {
            DeviceButtons.ClawM1 => 0x00BB,
            DeviceButtons.ClawM2 => 0x0164,
            _ => null,
        };

        internal static byte? CodeOf(GamepadInputId target) => target switch
        {
            GamepadInputId.DPadUp => 0x01, GamepadInputId.DPadDown => 0x02, GamepadInputId.DPadLeft => 0x03, GamepadInputId.DPadRight => 0x04,
            GamepadInputId.LB => 0x05, GamepadInputId.RB => 0x06, GamepadInputId.LS => 0x07, GamepadInputId.RS => 0x08,
            GamepadInputId.A => 0x09, GamepadInputId.B => 0x0A, GamepadInputId.Y => 0x0B, GamepadInputId.X => 0x0C,
            GamepadInputId.View => 0x0E, GamepadInputId.Menu => 0x0F, GamepadInputId.LT => 0x13, GamepadInputId.RT => 0x14,
            _ => null,
        };

        private static byte[] Entry(params byte[] codes)
        {
            var entry = new byte[EntryLength];
            entry[0] = 0x04;
            for (int i = 0; i < 5; i++) entry[2 + i] = i < codes.Length ? codes[i] : Unused;
            return entry;
        }

        /// <summary>
        /// The entry for a button: another button of the pad, or the key Scarlett listens for. The controller
        /// never reports the back buttons themselves in the Xbox way, so each gets a key no keyboard has:
        /// F23 for M1, right Ctrl + F23 for M2 (<see cref="ClawStandInKeys"/>). F23 is the only such key the controller
        /// knows (its list ends there), so both held together count as the one pressed first.
        /// </summary>
        internal static byte[]? EntryFor(string button, GamepadInputId? target) =>
            target is { } pad ? CodeOf(pad) is { } code ? Entry(code) : null
            : button switch
            {
                DeviceButtons.ClawM1 => Entry(F23),
                DeviceButtons.ClawM2 => Entry(RightCtrl, F23),
                _ => null,
            };

        /// <summary>The entry is the one Scarlett writes for its own keys: an earlier run left it, so it isn't what stood there before Scarlett.</summary>
        internal static bool IsStandIn(string button, byte[] entry) => EntryFor(button, null) is { } own && entry.AsSpan().SequenceEqual(own);

        /// <summary>These bytes look like an entry, so they may be kept as the button's own one and be put back later.</summary>
        internal static bool LooksLikeEntry(byte[]? entry) => entry is { Length: EntryLength } && entry[0] is >= 0x01 and <= 0x04;
    }

    /// <summary>
    /// Tells the back buttons apart by the keys the controller's own keyboard sends (<see cref="ClawBackButtons.EntryFor"/>),
    /// and says which of those keys go no further. Pure; used on the key hook's thread alone.
    /// <para>M2's right Ctrl comes a moment before its F23, and a game must see neither. So a right Ctrl waits
    /// <see cref="WaitMs"/> for an F23; without one it is a keyboard's and is typed after all.</para>
    /// </summary>
    internal sealed class ClawStandInKeys
    {
        internal const int F23 = 0x86, RightCtrl = 0xA3;
        internal const int WaitMs = 20;
        /// <summary>A held key repeats after a second at the latest. Down again later than that is a new press: the end of the last one went by unheard.</summary>
        private const long RepeatMs = 1100;
        /// <summary>A Ctrl held for longer isn't M2's.</summary>
        private const long TogetherMs = 500;

        /// <summary>What to type of the right Ctrl.</summary>
        internal enum Ctrl { Nothing, Down, Up, Tap }

        /// <param name="Take">The key is a back button's, or may be: no other program gets it.</param>
        /// <param name="Change">The back button that went down or up with it.</param>
        /// <param name="Type">What other programs are owed of the right Ctrl.</param>
        /// <param name="Lost">A back button that was let go of unheard, before the change.</param>
        internal readonly record struct Heard(bool Take, (string Button, bool Down)? Change = null, Ctrl Type = Ctrl.Nothing, string? Lost = null);

        private enum CtrlIs { Up, Waiting, Passed, Taken }
        private CtrlIs _ctrl;
        private long _ctrlSince, _ctrlAt = long.MinValue / 2, _f23At = long.MinValue / 2;
        private string? _held;
        private bool _ignored;

        /// <summary>
        /// A key went down or up. win, shift: held as well, which with F23 is the Copilot key of a keyboard and stays Windows'.
        /// typed: by a program, so not the controller's.
        /// </summary>
        internal Heard Key(int key, bool down, bool win, bool shift, long now, bool typed = false)
        {
            if (key == RightCtrl) return down ? CtrlDown(now, typed) : CtrlUp();
            if (key != F23) return default;
            bool repeats = now - _f23At <= RepeatMs;
            _f23At = now;
            if (!down)
            {
                bool ignored = _ignored;
                _ignored = false;
                return LetGoHeld() is { } up ? new(true, up) : new(ignored);
            }
            if (repeats && (_held != null || _ignored)) return new(true);
            if (win && shift) return default;
            string? lost = _held;
            _ignored = false;
            bool second = _ctrl != CtrlIs.Up && now - _ctrlSince <= TogetherMs;
            var type = second && _ctrl == CtrlIs.Passed ? Ctrl.Up : Ctrl.Nothing;
            if (second) _ctrl = CtrlIs.Taken;
            _held = second ? DeviceButtons.ClawM2 : DeviceButtons.ClawM1;
            return new(true, (_held, true), type, lost);
        }

        private Heard CtrlDown(long now, bool typed)
        {
            bool repeats = _ctrl != CtrlIs.Up && now - _ctrlAt <= RepeatMs;
            _ctrlAt = now;
            if (repeats) return new(_ctrl != CtrlIs.Passed);
            _ctrlSince = now;
            // Beside a held back button it is the other one's.
            _ctrl = typed ? CtrlIs.Passed : _held != null ? CtrlIs.Taken : CtrlIs.Waiting;
            return new(!typed);
        }

        private Heard CtrlUp()
        {
            var was = _ctrl;
            _ctrl = CtrlIs.Up;
            return was switch { CtrlIs.Waiting => new(true, Type: Ctrl.Tap), CtrlIs.Taken => new(true), _ => default };
        }

        /// <summary>A right Ctrl waits for its F23: <see cref="WaitOver"/> is due in <see cref="WaitMs"/>.</summary>
        internal bool Waits => _ctrl == CtrlIs.Waiting;

        /// <summary>No F23 came: the Ctrl is a keyboard's.</summary>
        internal Ctrl WaitOver()
        {
            if (!Waits) return Ctrl.Nothing;
            _ctrl = CtrlIs.Passed;
            return Ctrl.Down;
        }

        /// <summary>The controller went away or the screen off: what was held is held no longer, also when its key goes on repeating.</summary>
        internal (string Button, bool Down)? LetGo()
        {
            _ignored |= _held != null;
            return LetGoHeld();
        }

        private (string Button, bool Down)? LetGoHeld()
        {
            if (_held is not { } button) return null;
            _held = null;
            return (button, false);
        }
    }

    /// <summary>
    /// The lights around the sticks and under the four face buttons: a list of up to eight pictures the controller
    /// plays by itself. Nine lights: four around the left stick, four around the right one, one for the buttons.
    /// </summary>
    internal static class ClawLights
    {
        internal const int Place = 0x024A, Head = 5, Lights = 9, Frame = Lights * 3, MostFrames = 8;
        internal const int Length = Head + MostFrames * Frame;
        private const byte Effect = 9;
        private const int Slowest = 20;

        /// <summary>Four corners of one ring, in the order the light travels round it, by their place in a picture.</summary>
        private static readonly int[] LeftRing = { 0, 3, 2, 1 }, RightRing = { 6, 5, 4, 7 };

        internal sealed record Look(IReadOnlyList<LightRgb[]> Frames, int Speed, int Brightness);
        internal readonly record struct LightRgb(byte R, byte G, byte B);

        internal static Look LookFor(StickLighting lighting, bool dark)
        {
            if (dark || StickLightingReports.IsOff(lighting)) return new Look(new[] { All(default) }, 0, 0);
            int brightness = StickLightingReports.LevelPercent[StickLightingReports.Level(lighting)];
            var colour = Of(StickLightingReports.ColourOf(lighting.Colour));
            var wheel = StickLightingLamps.Wheel.Select(Of).ToArray();
            return StickLightingReports.Effects[StickLightingReports.EffectIndex(lighting.Effect)].Id switch
            {
                StickLightingReports.Breathing => new Look(new[] { All(default), All(colour) }, 15, brightness),
                StickLightingReports.ColourCycle => new Look(wheel.Select(All).ToArray(), 15, brightness),
                StickLightingReports.Rainbow => new Look(Enumerable.Range(0, wheel.Length).Select(step => Round(wheel, step)).ToArray(), 8, brightness),
                _ => new Look(new[] { All(colour) }, 0, brightness),
            };
        }

        private static LightRgb Of(StickColour colour) => new(colour.R, colour.G, colour.B);
        private static LightRgb[] All(LightRgb colour) => Enumerable.Repeat(colour, Lights).ToArray();

        private static LightRgb[] Round(LightRgb[] wheel, int step)
        {
            var frame = All(wheel[step]);
            for (int corner = 0; corner < 4; corner++)
            {
                var colour = wheel[(step + corner * wheel.Length / 4) % wheel.Length];
                frame[LeftRing[corner]] = colour;
                frame[RightRing[corner]] = colour;
            }
            return frame;
        }

        /// <summary>The look as the controller keeps it. Unused pictures stay as zeros and are never played.</summary>
        internal static byte[] Block(Look look)
        {
            if (look.Frames.Count is < 1 or > MostFrames) throw new ArgumentException($"A Claw plays 1 to {MostFrames} pictures", nameof(look));
            var block = new byte[Length];
            block[1] = (byte)look.Frames.Count;
            block[2] = Effect;
            block[3] = (byte)Math.Clamp(look.Speed, 0, Slowest);
            block[4] = (byte)Math.Clamp(look.Brightness, 0, 100);
            int at = Head;
            foreach (var frame in look.Frames)
                foreach (var light in frame) { block[at++] = light.R; block[at++] = light.G; block[at++] = light.B; }
            return block;
        }

        /// <summary>
        /// These bytes read like lights. Older controller firmware keeps other things at this place, so nothing is
        /// written until what stands there has been read and passes this.
        /// </summary>
        internal static bool LooksLikeLights(byte[]? block) => block is { Length: >= Head }
            && block[0] < MostFrames && block[1] is >= 1 and <= MostFrames && block[2] == Effect && block[3] <= Slowest && block[4] <= 100;
    }
}
