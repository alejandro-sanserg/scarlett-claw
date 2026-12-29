using Scarlett.Services.Devices;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The MSI Claw's fans and charge limit: what the firmware may be given and what its answers mean.</summary>
    public sealed class ClawFirmwareRulesTests
    {
        [Fact]
        public void EveryFanCurveIsOneTheHelperTakes()
        {
            foreach (var curve in new[] { ClawFans.Quiet, ClawFans.Of(null), ClawFans.Cool, ClawFans.Fit(new[] { 0, 0, 0, 0, 0, 0 }), ClawFans.Fit(new[] { 100, 0, 30, 10, 99, 1 }) })
            {
                var units = curve.Select(ClawFans.Units).ToArray();
                Assert.Equal(6, units.Length);
                Assert.All(units, u => Assert.True(u == 0 || u is >= ClawFans.Slowest and <= ClawFans.Fastest));
                Assert.Equal(units.OrderBy(u => u), units);
                Assert.Equal(ClawFans.Fastest, units[^1]); // hot is always full speed
                Assert.True(units[2] > 0);                 // and warm always turns
            }
        }

        [Fact]
        public void AStepCrossesWhereTheFansCannotTurn()
        {
            var quiet = ClawFans.Of(null);
            Assert.Equal(45, ClawFans.Stepped(quiet, 1, +1)[1]);
            Assert.Equal(0, ClawFans.Stepped(ClawFans.Stepped(quiet, 1, +1), 1, -1)[1]);
            Assert.Equal(45, ClawFans.Stepped(quiet, 2, -1)[2]); // may not stop there
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData(0u, 0)]
        [InlineData(181u, 2651)]
        [InlineData(89u, 5393)]
        [InlineData(3u, null)] // no fan turns that fast
        public void TheFansTurnTimeIsASpeed(uint? turn, int? rpm) => Assert.Equal(rpm, ClawFans.Rpm(turn));

        [Fact]
        public void ChargeLimitsAreTheFirmwares()
        {
            Assert.All(ClawCharge.Percentages, percent => Assert.True(ClawCharge.Allowed(percent)));
            Assert.All(new[] { 0, 55, 62, 101, 105 }, percent => Assert.False(ClawCharge.Allowed(percent)));
        }

        [Fact]
        public void ASavedCurveCountsAsAutomaticWhereCurvesAreOff()
        {
            Assert.Equal(ClawFans.Custom, ClawFans.Normalize(ClawFans.Custom, curve: true));
            Assert.Equal(ClawFans.Automatic, ClawFans.Normalize(ClawFans.Custom, curve: false));
            Assert.DoesNotContain(ClawFans.For(curve: false), choice => choice.Id == ClawFans.Custom);
            Assert.Equal(ClawFans.Automatic, ClawFans.Normalize("a mode of another device"));
        }
    }
}
