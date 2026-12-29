using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What is said to an MSI Claw's controller, and what its answers mean.</summary>
    public sealed class ClawPadReportsTests
    {
        [Theory]
        [InlineData(@"\\?\HID#VID_0DB0&PID_1901&MI_02#8&1&0#{x}", true)]
        [InlineData(@"\\?\hid#vid_0db0&pid_1902&mi_00&col02#8&1&0#{x}", true)]
        [InlineData(@"\\?\HID#VID_0DB0&PID_0B30#8&1&0#{x}", false)] // another MSI device
        [InlineData(@"\\?\HID#VID_045E&PID_1901#8&1&0#{x}", false)]
        [InlineData(null, false)]
        public void OnlyTheClawsOwnControllerIsSpokenTo(string? path, bool its) => Assert.Equal(its, ClawPadReports.IsPadPath(path));

        [Fact]
        public void OnlyTheCommandLineOfTheControllerTakesCommands()
        {
            Assert.True(ClawPadReports.TakesCommands(0xFFA0, 0x01, 64));
            Assert.True(ClawPadReports.TakesCommands(0xFFF0, 0x40, 64));
            Assert.False(ClawPadReports.TakesCommands(0xFFF0, 0x40, 8));
            Assert.False(ClawPadReports.TakesCommands(0x01, 0x05, 64));
        }

        [Fact]
        public void ACommandNamesThePlaceAndTheLength()
        {
            byte[] write = ClawPadReports.Write(0x0164, new byte[] { 4, 0, 9 });
            Assert.Equal(64, write.Length);
            Assert.Equal("0F00003C21010164030400090000", Convert.ToHexString(write[..14]));
            Assert.Equal("0F00003C040100BB07", Convert.ToHexString(ClawPadReports.Read(0x00BB, 7)[..9]));
            Assert.Equal("0F00003C2401", Convert.ToHexString(ClawPadReports.BeXboxPad()[..6]));
            Assert.Throws<ArgumentOutOfRangeException>(() => ClawPadReports.Write(0, new byte[56]));
        }

        [Fact]
        public void NothingIsEverSavedInTheControllersOwnMemory()
        {
            // 0x22 would write to its flash, for good. No command here may be it.
            byte[][] all = { ClawPadReports.BeXboxPad(), ClawPadReports.Read(0x22, 2), ClawPadReports.Write(0x22, ClawPadReports.Rumble(50)) };
            Assert.All(all, report => Assert.NotEqual(0x22, report[4]));
        }

        [Fact]
        public void AnAnswerCountsOnlyForThePlaceThatWasAsked()
        {
            var report = new byte[64];
            Convert.FromHexString("1000003C05010022024B4B").CopyTo(report, 0);
            Assert.Equal(new byte[] { 0x4B, 0x4B }, ClawPadReports.Answered(report, 0x0022, 2));
            Assert.Null(ClawPadReports.Answered(report, 0x0023, 2));
            Assert.Null(ClawPadReports.Answered(report, 0x0022, 7));
            report[4] = 0x06;
            Assert.Null(ClawPadReports.Answered(report, 0x0022, 2));
        }

        [Fact]
        public void PiecesCoverABlockOnce()
        {
            var pieces = ClawPadReports.Pieces(ClawLights.Length).ToList();
            Assert.Equal(ClawLights.Length, pieces.Sum(p => p.Length));
            Assert.All(pieces, p => Assert.InRange(p.Length, 1, ClawPadReports.MostRead));
            Assert.Equal(pieces.Select(p => p.Offset), pieces.Select((_, i) => pieces.Take(i).Sum(p => p.Length)));
        }

        [Fact]
        public void ABackButtonIsAPadButtonOrAStandInKey()
        {
            Assert.Equal("040009FFFFFFFF", Convert.ToHexString(ClawBackButtons.EntryFor(DeviceButtons.ClawM1, GamepadInputId.A)!));
            Assert.Equal("04009CFFFFFFFF", Convert.ToHexString(ClawBackButtons.EntryFor(DeviceButtons.ClawM1, null)!));
            Assert.Equal("0400799CFFFFFF", Convert.ToHexString(ClawBackButtons.EntryFor(DeviceButtons.ClawM2, null)!));
            Assert.Null(ClawBackButtons.EntryFor("other", null));
            Assert.NotEqual(ClawBackButtons.PlaceOf(DeviceButtons.ClawM1), ClawBackButtons.PlaceOf(DeviceButtons.ClawM2));
        }

        [Fact]
        public void OnlyAnXboxPadIsWhatGamesKnow()
        {
            Assert.True(ClawPadReports.IsXboxPadPath(@"\\?\HID#VID_0DB0&PID_1901&MI_02#8&1&0#{x}"));
            Assert.False(ClawPadReports.IsXboxPadPath(@"\\?\HID#VID_0DB0&PID_1902&MI_00#8&1&0#{x}"));
            Assert.False(ClawPadReports.IsXboxPadPath(null));
        }

        /// <summary>
        /// Windows leaves a program's key hook out while its own window is in front, once that program takes keyboards as raw
        /// input. Then the lower left button opened Game Bar over Scarlett.
        /// </summary>
        [Fact]
        public void NoKeyboardIsAmongWhatScarlettListensTo() => Assert.DoesNotContain(ClawPadReports.CommandLines, line => line.Page == 0x01);

        /// <summary>Kept as the player's own, it would be "put back" when the device goes back to MSI, and the button would type F23 there.</summary>
        [Fact]
        public void AnEntryAnEarlierRunLeftIsNotTheControllersOwn()
        {
            Assert.True(ClawBackButtons.IsStandIn(DeviceButtons.ClawM1, Convert.FromHexString("04009CFFFFFFFF")));
            Assert.True(ClawBackButtons.IsStandIn(DeviceButtons.ClawM2, Convert.FromHexString("0400799CFFFFFF")));
            Assert.False(ClawBackButtons.IsStandIn(DeviceButtons.ClawM1, Convert.FromHexString("040009FFFFFFFF")));
            Assert.False(ClawBackButtons.IsStandIn("lights", Convert.FromHexString("04009CFFFFFFFF")));
        }
    }
}
