using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>The watts behind Silent, Performance and Turbo on an MSI Claw. MSI publishes none for its modes, so there is one set, and the player's changes.</summary>
    internal sealed class ClawPowerLevels : IPowerLevels
    {
        private const string Ours = "claw";
        private static readonly string[] OnlyPreset = { Ours };
        private readonly ClawModel _model;
        private readonly int[] _own;

        internal ClawPowerLevels(ClawModel model)
        {
            _model = model;
            _own = Array.ConvertAll(model.Presets, preset => preset.Watts);
        }

        private static IReadOnlyDictionary<string, int> SavedWatts => SettingsStore.Data.PowerLevelWatts ?? new Dictionary<string, int>();
        private int[] All() => PowerLevelRules.Watts(_own, SavedWatts, ClawModel.MinWatts, _model.MaxWatts);

        public string[] Presets => OnlyPreset;
        public string Preset => Ours;
        public string PresetKey(string preset) => "PowerLevelsClaw";
        public string DescriptionKey => "ClawPowerLevelsDescription";
        public int? Watts(string level) => PowerLevelRules.IndexOf(level) is >= 0 and var i ? All()[i] : null;
        public (int Min, int Max) Range(string level) => PowerLevelRules.Range(level, All(), ClawModel.MinWatts, _model.MaxWatts);
        public bool Changed => PowerLevelRules.Changed(_own, SavedWatts, ClawModel.MinWatts, _model.MaxWatts);
        public void SetPreset(string preset) => Reset();
        public IReadOnlyList<int> PresetWatts(string preset) => _own;

        public void SetWatts(string level, int watts)
        {
            if (Watts(level) is not int now) return;
            var (low, high) = Range(level);
            watts = Math.Clamp(watts, low, high);
            if (watts == now) return;
            SettingsStore.Data.PowerLevelWatts = PowerLevelRules.WithLevel(SavedWatts, level, watts, _own);
            Saved($"level {level} set to {watts} W");
        }

        public void Reset()
        {
            if (SavedWatts.Count == 0) return;
            SettingsStore.Data.PowerLevelWatts = new();
            Saved("power levels as they came");
        }

        private void Saved(string what)
        {
            SettingsStore.Save();
            DebugLogger.Log($"[Claw] {what}: {string.Join("/", All())} W");
            PowerService.Reapply();
        }

        public string? LevelNoteKey(string level) => null;
        public bool HoldsOverHome => true;
    }
}
