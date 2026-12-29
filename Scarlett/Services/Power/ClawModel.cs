using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// An MSI Claw Scarlett knows, told by its board. Only models whose firmware numbers were read on the device itself are
    /// listed: the Claws share an interface, but not their ranges, so another one stays "another handheld" until somebody
    /// has read its own.
    /// </summary>
    /// <param name="Id">The device profile's id.</param>
    /// <param name="MaxWatts">
    /// The highest sustained limit. Intel rates the Arc G3 Extreme at 8 to 35 W, and Handheld Companion sets 35 W with 45 W of
    /// boost on this board (ClawA1M.cs); both were run on the device.
    /// </param>
    /// <param name="Presets">Scarlett's three levels. MSI doesn't publish its own modes' watts, so these aren't called MSI's.</param>
    /// <param name="Boards">The board's product names (Windows' BaseBoardProduct).</param>
    internal sealed record ClawModel(string Id, string Name, int MaxWatts, (string Name, int Watts)[] Presets, params string[] Boards)
    {
        /// <summary>Its control hasn't been confirmed by players yet, and Scarlett says so, as for a <see cref="LegionModel"/>.</summary>
        internal bool IsExperimental => true;

        /// <summary>The lowest sustained limit: the bottom of the chip's own range.</summary>
        internal const int MinWatts = 8;
        /// <summary>The highest short boost.</summary>
        internal const int MaxBoost = 45;
        /// <summary>The firmware wants its boost limit above the sustained one, by at least this much.</summary>
        internal const int BoostAbove = 2;

        internal static IReadOnlyList<ClawModel> Models { get; } = new ClawModel[]
        {
            new("claw-8-ex", "MSI Claw 8 EX AI+", 35, new[] { ("Silent", 10), ("Performance", 17), ("Turbo", 30) }, "MS-1T91"),
        };

        /// <summary>
        /// How far each level may boost. The firmware has one boost limit, and holds it for about a minute and a half, so the
        /// slow and the fast one are both that. MSI publishes none; these are Scarlett's, enough for a scene to load without
        /// making Silent audible.
        /// </summary>
        internal BoostTable Boosts { get; } = new(LimitBasis.Scarlett, new(10, 15, 15), new(17, 25, 25), new(30, 40, 40), new(35, 45, 45), new(8, 12, 12));

        /// <summary>The two numbers the firmware gets for a limit: sustained inside the range, the boost above it.</summary>
        internal (int Steady, int Boost) Fit(BoostLimits limits)
        {
            int steady = Math.Clamp(limits.Steady, MinWatts, MaxWatts);
            return (steady, Math.Clamp(Math.Max(limits.Slow, limits.Fast), steady + BoostAbove, MaxBoost));
        }

        private static readonly Lazy<ClawModel?> Detected = new(Detect);

        /// <summary>Development: a board to pretend this device has. Hardware calls are logged, not made.</summary>
        internal static string? PreviewBoard { get; set; }

        public static ClawModel? Current => Detected.Value;

        internal static ClawModel? Match(string maker, string board)
        {
            if (!maker.Trim().StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)) return null;
            board = board.Trim();
            return Models.FirstOrDefault(model => model.Boards.Contains(board, StringComparer.OrdinalIgnoreCase));
        }

        private static ClawModel? Detect()
        {
            try
            {
                if (PreviewBoard is { } preview) return Match("Micro-Star International Co., Ltd.", preview);
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string Read(string field) => bios?.GetValue(field) as string ?? "";
                return Match(Read("BaseBoardManufacturer") is { Length: > 0 } maker ? maker : Read("SystemManufacturer"), Read("BaseBoardProduct"));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Claw model check failed: {ex.Message}");
                return null;
            }
        }
    }
}
