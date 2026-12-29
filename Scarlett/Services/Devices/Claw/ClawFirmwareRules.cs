using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// What the Claw's helper is asked and answers. The lines are the Legion helper's (<see cref="LegionHelperProtocol"/>: a
    /// number and words, "ok" or "error" and words back), its pipe, task and version are the Claw's own.
    /// </summary>
    internal static class ClawHelperProtocol
    {
        /// <summary>
        /// Raised whenever the helper has to be renewed by the handoff. 2 gives the limits back with the device, remembers
        /// who set them before, and says when the firmware refuses one.
        /// </summary>
        internal const int Version = 2;
        internal const string PipeName = "ScarlettClawHelper";

        /// <summary>"limits": a sustained and a boost limit, in watts.</summary>
        internal static string Limits(int steady, int boost) => $"limits {steady} {boost}";

        /// <summary>"fans": six speeds in the firmware's unit, or its own curve.</summary>
        internal static string Fans(IReadOnlyList<int>? percent) => percent == null ? "fans auto" : "fans " + string.Join(",", percent.Select(ClawFans.Units));
    }

    /// <summary>The charge limits the firmware keeps, also while Windows is off.</summary>
    internal static class ClawCharge
    {
        internal const int Lowest = 60, Full = 100, Step = 5;
        /// <summary>The same three as on the other handhelds; the firmware takes every step of 5 in between.</summary>
        internal static readonly int[] Percentages = { 60, 80, 100 };
        internal static bool Allowed(int percent) => percent is >= Lowest and <= Full && percent % Step == 0;
    }

    /// <summary>
    /// The Claw's fan curve: six speeds at six temperatures of the chip. The firmware can run a curve by itself, but by a sensor
    /// far behind the chip (at 65 to 70 °C it still did what was set for less than 48 after a minute and a half), so the helper
    /// follows the chip and gives the firmware the speed that belongs to it.
    /// </summary>
    internal static class ClawFans
    {
        internal static readonly IReadOnlyList<int> Temperatures = new[] { 45, 55, 65, 75, 85, 95 };
        /// <summary>The firmware's own unit: 94 is the fastest (about 5,400 rpm), below 40 it turns no slower (about 2,650 rpm).</summary>
        internal const int Fastest = 94, Slowest = 40;
        internal const int Step = 5;
        /// <summary>The slowest that is offered at each point. Off only where the firmware's own fans are off too.</summary>
        internal static readonly IReadOnlyList<int> Lowest = new[] { 0, 0, 45, 45, 75, 100 };
        /// <summary>A quieter and a cooler curve than the firmware's own, which ends up at about 0, 0, 65, 75, 90 and 100 %.</summary>
        internal static readonly IReadOnlyList<int> Quiet = new[] { 0, 0, 45, 55, 80, 100 };
        internal static readonly IReadOnlyList<int> Cool = new[] { 0, 60, 75, 90, 100, 100 };

        /// <summary>A percentage in the firmware's unit. 0 is off, everything else at least the slowest it can turn.</summary>
        internal static int Units(int percent) => percent <= 0 ? 0 : Math.Clamp((int)Math.Round(percent * Fastest / 100.0), Slowest, Fastest);

        /// <summary>Never falling while it gets warmer, never under the lowest, and nothing between off and the slowest speed.</summary>
        internal static int[] Fit(IReadOnlyList<int> speeds)
        {
            if (speeds.Count != Temperatures.Count) throw new ArgumentException($"A Claw's fan curve has {Temperatures.Count} speeds, not {speeds.Count}", nameof(speeds));
            var fitted = new int[speeds.Count];
            for (int i = 0; i < fitted.Length; i++)
                fitted[i] = Math.Max(i > 0 ? fitted[i - 1] : 0, Math.Clamp(Turning(speeds[i]), Lowest[i], 100));
            return fitted;
        }

        private const int LeastPercent = 45;
        private static int Turning(int percent) => percent >= LeastPercent ? percent : percent * 2 < LeastPercent ? 0 : LeastPercent;

        /// <summary>The player's curve, or the quiet one as a start: whoever draws a curve mostly wants less noise.</summary>
        internal static int[] Of(IReadOnlyList<int>? saved) => Fit(saved?.Count == Temperatures.Count ? saved : Quiet);

        internal static int[] Stepped(IReadOnlyList<int> speeds, int index, int dir)
        {
            var now = Fit(speeds);
            int next = now[index] + Math.Sign(dir) * Step;
            // Between off and the slowest speed there is nothing: one step goes across.
            if (next > 0 && next < LeastPercent) next = dir > 0 ? LeastPercent : 0;
            return With(now, index, next);
        }

        /// <summary>One point moved; the others give way where the curve would fall.</summary>
        internal static int[] With(IReadOnlyList<int> speeds, int index, int speed)
        {
            var next = Fit(speeds);
            speed = Math.Clamp(Turning(speed), Lowest[index], 100);
            for (int i = 0; i < next.Length; i++)
                next[i] = i < index ? Math.Min(next[i], speed) : i > index ? Math.Max(next[i], speed) : speed;
            return Fit(next);
        }

        internal const string Automatic = "auto", Silent = "silent", Turbo = "turbo", Custom = "custom";
        internal static readonly (string Id, string Mode, string Key)[] Choices =
        {
            (Automatic, "", "FanModeAutomatic"), (Silent, "Silent", "Silent"), (Turbo, "Turbo", "Turbo"), (Custom, "", "Custom"),
        };
        /// <summary>The choices with or without the player's own curve (ExperimentalFeature.FanCurve).</summary>
        internal static (string Id, string Mode, string Key)[] For(bool curve) => curve ? Choices : Choices.Where(c => c.Id != Custom).ToArray();
        internal static string Normalize(string? id, bool curve = true) => For(curve).Any(c => c.Id == id) ? id! : Automatic;

        /// <summary>The curve a choice stands for, or null while the firmware decides.</summary>
        internal static int[]? CurveFor(string? choice, IReadOnlyList<int>? saved) => Normalize(choice) switch
        {
            Silent => Quiet.ToArray(),
            Turbo => Cool.ToArray(),
            Custom => Of(saved),
            _ => null,
        };

        /// <summary>The fan's time for one turn, as the firmware gives it, in turns per minute: 0 while it stands still.</summary>
        internal static int? Rpm(uint? turn) => turn switch
        {
            null => null,
            0 => 0,
            uint time => 480_000 / time is var rpm && rpm <= 12_000 ? (int)rpm : null,
        };
    }
}
