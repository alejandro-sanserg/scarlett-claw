using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>What Scarlett remembers about the Claw's own controller.</summary>
    public sealed class ClawControllerSettings
    {
        /// <summary>The back buttons' own entries as they were before Scarlett's first write, as hex by button id. Put back when the device goes back to its maker.</summary>
        public Dictionary<string, string>? BackButtonsOriginal { get; set; }
        /// <summary>The lights as they were before Scarlett's first write, as hex.</summary>
        public string? LightsOriginal { get; set; }
        /// <summary>The rumble strength (left, right) before Scarlett's first write, as hex.</summary>
        public string? RumbleOriginal { get; set; }
        /// <summary>The device the player chose a rumble strength on. Without it nothing is written.</summary>
        public string? VibrationSetOn { get; set; }
    }
}
