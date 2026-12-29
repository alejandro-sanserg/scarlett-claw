using Scarlett.Services.Power;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The MSI Claws with an Intel Arc G3 (<see cref="ClawModel"/>). Watts, fans and the charge limit go through
    /// Scarlett's helper to the firmware, buttons and lights to the controller itself.
    /// </summary>
    internal sealed class ClawHandheld : IHandheld
    {
        private readonly ClawModel _model;

        internal ClawHandheld(ClawModel model)
        {
            _model = model;
            PowerLevels = new ClawPowerLevels(model);
        }

        public string Name => _model.Name;
        public HandheldFamily Family => HandheldFamily.Claw;
        public bool Experimental => _model.IsExperimental;
        public string? OemSoftware => MsiCenter.Name;
        public IThermalControl? Thermal { get; } = new ClawThermal();
        public IChargeLimit? ChargeLimit { get; } = new ClawChargeLimit();
        /// <summary>The graphics chip shares the memory and takes what it needs; there is nothing to set.</summary>
        public IGraphicsMemory? GraphicsMemory => null;
        public ISensorReadings? Sensors { get; } = new ClawSensors();
        public IControllerPower? ControllerPower => null;
        public IPowerButton? PowerButton { get; } = new ClawPowerButton();
        public IStickLighting? Lighting { get; } = new ClawStickLighting();
        public IPowerLight? PowerLight => null;
        public IControllerConfig? ControllerConfig { get; } = new ClawControllerConfig();
        public IDeviceButtons? DeviceButtons { get; } = new ClawDeviceButtons();
        public IPowerLevels? PowerLevels { get; }
    }
}
