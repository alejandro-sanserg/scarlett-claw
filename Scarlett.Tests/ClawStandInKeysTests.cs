using Scarlett.Services;
using Scarlett.Services.Devices;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>An MSI Claw's back buttons, heard as the keys its controller types for them.</summary>
    public sealed class ClawStandInKeysTests
    {
        private const int F23 = ClawStandInKeys.F23, RightCtrl = ClawStandInKeys.RightCtrl;

        private static readonly ClawStandInKeys.Heard Passed = default, Swallowed = new(true);
        private static ClawStandInKeys.Heard Taken(string button, bool down) => new(true, (button, down));
        private static ClawStandInKeys.Heard Down(ClawStandInKeys keys, int key, long at) => keys.Key(key, true, win: false, shift: false, at);
        private static ClawStandInKeys.Heard Up(ClawStandInKeys keys, int key, long at) => keys.Key(key, false, win: false, shift: false, at);

        [Fact]
        public void TheTwoButtonsAreToldApart()
        {
            var keys = new ClawStandInKeys();
            Assert.Equal(Taken(DeviceButtons.ClawM1, true), Down(keys, F23, 0));
            Assert.Equal(Taken(DeviceButtons.ClawM1, false), Up(keys, F23, 50));

            Assert.Equal(Swallowed, Down(keys, RightCtrl, 100));
            Assert.Equal(Taken(DeviceButtons.ClawM2, true), Down(keys, F23, 101));
            Assert.Equal(Swallowed, Up(keys, RightCtrl, 200)); // whichever key goes up first
            Assert.Equal(Taken(DeviceButtons.ClawM2, false), Up(keys, F23, 201));
        }

        /// <summary>With M2 a game got a tap of Ctrl, which makes many a player crouch.</summary>
        [Fact]
        public void NoGameSeesM2sCtrl()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            Down(keys, F23, 1);
            Assert.Equal(ClawStandInKeys.Ctrl.Nothing, keys.WaitOver());
            Assert.Equal(Swallowed, Down(keys, RightCtrl, 600)); // it repeats
            Assert.Equal(Swallowed, Up(keys, RightCtrl, 700));
        }

        [Fact]
        public void AKeyboardsRightCtrlArrivesAMomentLater()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            Assert.True(keys.Waits);
            Assert.Equal(ClawStandInKeys.Ctrl.Down, keys.WaitOver());
            Assert.Equal(Passed, Down(keys, RightCtrl, 500));
            Assert.Equal(Passed, Up(keys, RightCtrl, 900));

            Down(keys, RightCtrl, 2000);
            Assert.Equal(new(true, Type: ClawStandInKeys.Ctrl.Tap), Up(keys, RightCtrl, 2005)); // shorter than the wait
        }

        [Fact]
        public void ACtrlTypedByAProgramNeverWaits()
        {
            var keys = new ClawStandInKeys();
            Assert.Equal(Passed, keys.Key(RightCtrl, true, win: false, shift: false, now: 0, typed: true));
            Assert.False(keys.Waits);
        }

        /// <summary>The F23 came late: the Ctrl is out already, so it is taken back.</summary>
        [Fact]
        public void ACtrlThatWasPassedOnIsLetGoForM2()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            keys.WaitOver();
            Assert.Equal(new(true, (DeviceButtons.ClawM2, true), ClawStandInKeys.Ctrl.Up), Down(keys, F23, 60));
            Assert.Equal(Swallowed, Up(keys, RightCtrl, 100));
        }

        [Fact]
        public void M1WithACtrlHeldOnAKeyboardIsM1()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            keys.WaitOver();
            Down(keys, RightCtrl, 900);
            Assert.Equal(Taken(DeviceButtons.ClawM1, true), Down(keys, F23, 1000));
        }

        [Fact]
        public void AHeldButtonIsPressedOnceAndItsKeyReachesNoGame()
        {
            var keys = new ClawStandInKeys();
            Down(keys, F23, 0);
            Assert.Equal(Swallowed, Down(keys, F23, 1000));
            Assert.Equal(Swallowed, keys.Key(F23, true, win: true, shift: true, 1030));
            Assert.Equal(Taken(DeviceButtons.ClawM1, false), Up(keys, F23, 1060));
            Assert.Equal(Passed, Up(keys, F23, 1070));
        }

        /// <summary>Its end isn't heard while a program with more rights is in front. The key the button holds down must not stay down for good.</summary>
        [Fact]
        public void APressWhoseEndWasLostEndsWithTheNext()
        {
            var keys = new ClawStandInKeys();
            Down(keys, F23, 0);
            Assert.Equal(new(true, (DeviceButtons.ClawM1, true), Lost: DeviceButtons.ClawM1), Down(keys, F23, 5000));
            Assert.Equal(Taken(DeviceButtons.ClawM1, false), Up(keys, F23, 5050));
        }

        [Fact]
        public void TheCopilotKeyOfAKeyboardStaysWindows()
        {
            var keys = new ClawStandInKeys();
            Assert.Equal(Passed, keys.Key(F23, true, win: true, shift: true, 0));
            Assert.Equal(Passed, Up(keys, F23, 50));
            // One of the two alone is a player who holds Shift, or the Windows key, and presses M1.
            Assert.Equal(Taken(DeviceButtons.ClawM1, true), keys.Key(F23, true, win: false, shift: true, 100));
        }

        /// <summary>The controller knows no second key of its own, so the one pressed first counts until it is let go.</summary>
        [Fact]
        public void BothHeldTogetherCountAsTheFirst()
        {
            var keys = new ClawStandInKeys();
            Down(keys, F23, 0);
            Assert.Equal(Swallowed, Down(keys, RightCtrl, 100));
            Assert.False(keys.Waits);
            Assert.Equal(Swallowed, Down(keys, F23, 101));
            Assert.Equal(Taken(DeviceButtons.ClawM1, false), Up(keys, F23, 200));
        }

        /// <summary>The screen went off with a button held: its key goes on repeating, which is no new press.</summary>
        [Fact]
        public void AButtonLetGoForASleepIsNotPressedAgainByItsRepeats()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            Down(keys, F23, 1);
            Assert.Equal((DeviceButtons.ClawM2, false), keys.LetGo());
            Assert.Null(keys.LetGo());
            Assert.Equal(Swallowed, Down(keys, F23, 500));
            Assert.Equal(Swallowed, Up(keys, F23, 530));
            Assert.Equal(Taken(DeviceButtons.ClawM1, true), Down(keys, F23, 700));
        }

        [Fact]
        public void AfterTheControllerWentAwayTheNextPressCounts()
        {
            var keys = new ClawStandInKeys();
            Down(keys, RightCtrl, 0);
            Down(keys, F23, 1);
            keys.LetGo(); // the ends of both keys are lost with it
            Assert.Equal(Taken(DeviceButtons.ClawM1, true), Down(keys, F23, 9000));
        }
    }
}
