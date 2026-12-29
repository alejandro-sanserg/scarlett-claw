using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // Settings → Performance → Boost limits: the slow and fast limits of each power level, on battery and plugged in, for
    // players who want to set them. What they mean and where they start is BoostSettings' and PowerBoost's.
    internal sealed partial class PerformanceSettingsRows
    {
        private static readonly PowerSource[] Sources = { PowerSource.Battery, PowerSource.Plugged };

        /// <summary>The row under Stop boosting that opens the page; none until some limits are known here (a Legion Go reads them after a start).</summary>
        private IEnumerable<PadRow> BoostLimitsRow()
        {
            if (Sources.Select(PowerService.MakersLimits).FirstOrDefault(t => t != null) is not { } table) yield break;
            string from = table.Basis switch
            {
                LimitBasis.Read => L10n.Format("BoostLimitsLike0", PowerService.MakersSoftware),
                LimitBasis.Published => L10n.Format("BoostLimitsBasedOn0", PowerService.MakersSoftware),
                _ => Whose(table),
            };
            yield return new PadRow
            {
                Label = L10n.Get("BoostLimits"), Glyph = "\uE9D9", Indent = true, OpensPage = true,
                Detail = L10n.Get("BoostLimitsDescription"),
                Blocked = NeedsPerformanceControl,
                Value = () => PowerService.BoostLimitsChanged ? L10n.Format("PowerLevelsChanged0", from) : from,
                Note = BoostLimitsUnused,
                Invoke = OpenBoostLimitsPage,
            };
        }

        /// <summary>Whose limits the table holds: Scarlett's own where the maker publishes none.</summary>
        private static string Whose(BoostTable table) => table.Basis == LimitBasis.Scarlett ? "Scarlett" : PowerService.MakersSoftware;

        private static string? BoostLimitsUnused() => SettingsStore.Data.StopBoosting ? L10n.Get("BoostLimitsUnused") : null;

        private void OpenBoostLimitsPage()
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("PerformanceSection"), L10n.Get("BoostLimits"), settingsRows: true);
            var rows = new List<PadRow>();
            string whose = PowerService.MakersSoftware;
            foreach (var source in Sources)
            {
                if (PowerService.MakersLimits(source) is not { } table) continue;
                whose = Whose(table);
                foreach (string level in BoostSettings.Levels)
                {
                    int watts = LevelWatts.Of(level, source);
                    if (watts <= 0) continue;
                    rows.Add(PadRow.Section($"{L10n.Get(source == PowerSource.Battery ? "OnBattery" : "PluggedIn")} · {L10n.Get(LevelWatts.NameKey(level))} · {watts} W"));
                    if (PowerService.Backend is { OneBoostAbove: { } above })
                    {
                        rows.Add(BoostLimitRow(level, source, table, fast: false, above));
                        continue;
                    }
                    rows.Add(BoostLimitRow(level, source, table, fast: false));
                    rows.Add(BoostLimitRow(level, source, table, fast: true));
                }
            }
            rows.Add(new PadRow
            {
                Label = L10n.Format("ResetPowerLevelsTo0", whose), Glyph = "\uE777",
                Dimmed = () => !PowerService.BoostLimitsChanged,
                Invoke = () =>
                {
                    PowerService.ResetBoostLimits();
                    HostEvents.SettingChanged(nameof(ScarlettSettingsData.BoostLimits));
                    panel.List.RefreshValues();
                },
            });
            panel.List.SetRows(rows);
            Settings.OpenPage(panel, L10n.Get("BoostLimits"), L10n.Get("BoostLimitsDescription"));
        }

        /// <summary>One limit of a level: stepped a watt at a time between the other limits, with the maker's own under it once changed. Y puts it back.</summary>
        private static PadRow BoostLimitRow(string level, PowerSource source, BoostTable table, bool fast, int? above = null)
        {
            bool one = above != null;
            int Of(BoostLimits limits) => above is { } least ? BoostSettings.One(limits, least) : fast ? limits.Fast : limits.Slow;
            BoostLimits Now() => PowerService.LevelBoost(level, source) ?? default;
            BoostLimits Makers() => PowerService.MakersLevelBoost(level, source) ?? default;
            void Set(BoostLimits limits)
            {
                if (limits == Now()) return;
                PowerService.SetLevelBoost(level, source, limits);
                HostEvents.SettingChanged(nameof(ScarlettSettingsData.BoostLimits));
            }
            return new PadRow
            {
                Label = L10n.Get(one ? "OneBoost" : fast ? "FastBoost" : "SlowBoost"), Glyph = fast ? "\uE945" : "\uEC4A", Stepper = true,
                Detail = L10n.Get(one ? "OneBoostDescription" : fast ? "FastBoostDescription" : "SlowBoostDescription"),
                Value = () => $"{Of(Now())} W",
                Note = () => Of(Now()) != Of(Makers()) ? $"{Whose(table)}: {Of(Makers())} W" : BoostLimitsUnused(),
                Fraction = () => Math.Clamp((Of(Now()) - PowerService.MinWatts) / (double)Math.Max(1, Of(table.Highest) - PowerService.MinWatts), 0, 1),
                Adjust = dir => Set(above is { } least ? BoostSettings.StepOne(Now(), dir, table.Highest, least) : BoostSettings.Step(Now(), fast, dir, table.Highest)),
                ExtraLabel = () => Of(Now()) != Of(Makers()) ? L10n.Get("Reset") : null,
                // Back as far as the other limit lets it: the slow one never ends above the fast one.
                ExtraAction = () => Set(one ? Makers() : fast ? Now() with { Fast = Math.Max(Now().Slow, Makers().Fast) } : Now() with { Slow = Math.Min(Now().Fast, Makers().Slow) }),
            };
        }
    }
}
