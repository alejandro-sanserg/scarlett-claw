using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Which PC is an MSI Claw Scarlett can control, and the watts it is given.</summary>
    public sealed class ClawModelTests
    {
        private static ClawModel Ex => ClawModel.Models.Single(model => model.Id == "claw-8-ex");

        [Theory]
        [InlineData("Micro-Star International Co., Ltd.", "MS-1T91", "claw-8-ex")]
        [InlineData(" micro-star international co., ltd. ", " ms-1t91 ", "claw-8-ex")]
        [InlineData("Micro-Star International Co., Ltd.", "MS-1T52", null)] // another Claw: its numbers were never read
        [InlineData("Micro-Star International Co., Ltd.", "MS-1T910", null)]
        [InlineData("LENOVO", "MS-1T91", null)]
        [InlineData("", "", null)]
        public void OnlyAClawWhoseFirmwareWasReadIsOne(string maker, string board, string? id) => Assert.Equal(id, ClawModel.Match(maker, board)?.Id);

        [Fact]
        public void AClawIsAFamilyOfItsOwn() => Assert.Equal(HandheldFamily.Claw, Handheld.FamilyFor(null, null, Ex));

        [Theory]
        [InlineData(17, 17, 25, 17, 25)]
        [InlineData(30, 30, 40, 30, 40)]
        [InlineData(3, 3, 3, 8, 10)]      // never below the lowest
        [InlineData(60, 60, 90, 35, 45)]  // never above the highest
        [InlineData(20, 20, 20, 20, 22)]  // no boost: as close as the firmware takes it
        public void LimitsStayInsideTheFirmwaresRange(int steady, int slow, int fast, int first, int second) =>
            Assert.Equal((first, second), Ex.Fit(new BoostLimits(steady, slow, fast)));

        [Fact]
        public void EveryLevelMayBoostAndNoneBeyondTheMost()
        {
            foreach (var (_, watts) in Ex.Presets)
            {
                var (steady, boost) = Ex.Fit(PowerBoost.For(watts, Ex.Boosts, new BoostLimits?[3]));
                Assert.Equal(watts, steady);
                Assert.InRange(boost, watts + ClawModel.BoostAbove, ClawModel.MaxBoost);
            }
        }

        [Fact]
        public void ARefusedLimitIsSaidWithoutNumbersNobodyCanRead()
        {
            var refused = new LimitRefusal(17, null, null, null, Mode: null, Unreadable: true);
            Assert.Equal("LimitNotAppliedPlain0", LimitNoticeRules.Card(refused).Key);
            Assert.Equal("LimitNotAppliedPlainToast0", LimitNoticeRules.Toast(refused).Key);
        }

        /// <summary>The firmware has one boost, so the slow and the fast limit must never say two things.</summary>
        [Fact]
        public void EveryLevelHasOneBoostAndItIsScarlettsOwn()
        {
            var boosts = Ex.Boosts;
            Assert.Equal(LimitBasis.Scarlett, boosts.Basis);
            foreach (int watts in new[] { 8, 10, 17, 30, 35 })
            {
                var limits = PowerBoost.For(watts, boosts, new BoostLimits?[3]);
                Assert.Equal(limits.Slow, limits.Fast);
            }
            Assert.Equal(new BoostLimits(17, 25, 25), PowerBoost.For(17, boosts, new BoostLimits?[3]));
        }
    }
}
