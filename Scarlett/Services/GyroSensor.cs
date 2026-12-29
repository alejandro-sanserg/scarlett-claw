using System;
using Windows.Devices.Sensors;

namespace Scarlett.Services
{
    /// <summary>The device's gyroscope as gyro aiming reads it: Windows' own, or one Windows shows another way (<see cref="ClawGyro"/>).</summary>
    internal interface IGyroSensor
    {
        /// <summary>Degrees per second about right, top and out of the screen in landscape, and the sensor's own time. On the sensor's thread.</summary>
        event Action<double, double, double, DateTimeOffset>? Reading;
        /// <summary>It gave up for good: another one has to be looked for.</summary>
        bool Lost { get; }
        /// <summary>Readings from now on, as often as it can. Says how, for the log. Throws when it can't.</summary>
        string Start();
        void Stop();
    }

    /// <summary>Windows' own gyroscope (Windows.Devices.Sensors.Gyrometer).</summary>
    internal sealed class WindowsGyro(Gyrometer sensor) : IGyroSensor
    {
        public event Action<double, double, double, DateTimeOffset>? Reading;
        public bool Lost => false;

        public string Start()
        {
            // The fastest the sensor goes (never below its minimum: the documentation says that throws or
            // behaves undefined). The output no longer depends on the rate, but fresher samples are closer to
            // the hand.
            sensor.ReportInterval = Math.Max(sensor.MinimumReportInterval, 1u);
            string threshold = ClearThreshold();
            sensor.ReadingChanged += OnReading;
            return $"reading every {sensor.ReportInterval} ms, {threshold}";
        }

        /// <summary>Setting the interval back to 0 when done is what the documentation asks, for power.</summary>
        public void Stop()
        {
            sensor.ReadingChanged -= OnReading;
            sensor.ReportInterval = 0;
        }

        /// <summary>
        /// Ask for every reading, not only changes past the sensor's change sensitivity: a steady turn must keep
        /// reporting, or the output would see it as a stalled sensor and stop. Best effort.
        /// </summary>
        private string ClearThreshold()
        {
            try
            {
                var threshold = sensor.ReportThreshold;
                threshold.XAxisInDegreesPerSecond = 0;
                threshold.YAxisInDegreesPerSecond = 0;
                threshold.ZAxisInDegreesPerSecond = 0;
                return "change threshold cleared";
            }
            catch (Exception ex) { return $"change threshold can't be cleared: {ex.Message}"; }
        }

        private void OnReading(Gyrometer sender, GyrometerReadingChangedEventArgs args)
        {
            var reading = args.Reading;
            Reading?.Invoke(reading.AngularVelocityX, reading.AngularVelocityY, reading.AngularVelocityZ, reading.Timestamp);
        }
    }
}
