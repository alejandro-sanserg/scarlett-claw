using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The lights round an MSI Claw's sticks, as its controller keeps them.</summary>
    public sealed class ClawLightsTests
    {
        [Fact]
        public void EveryLightingEffectFitsTheController()
        {
            foreach (var effect in StickLightingReports.Effects)
            {
                byte[] block = ClawLights.Block(ClawLights.LookFor(new StickLighting { Effect = effect.Id }, dark: false));
                Assert.Equal(ClawLights.Length, block.Length);
                Assert.True(ClawLights.LooksLikeLights(block), effect.Id);
            }
            byte[] dark = ClawLights.Block(ClawLights.LookFor(new StickLighting(), dark: true));
            Assert.True(ClawLights.LooksLikeLights(dark));
            Assert.All(dark[ClawLights.Head..], value => Assert.Equal(0, value));
            Assert.Equal(0, dark[4]);
        }
    }
}
