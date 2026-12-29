using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>An MSI Claw's two lower buttons: which press the firmware tells of, and what becomes of the Win+G and Win+Tab the left one types.</summary>
    public sealed class ClawButtonsTests
    {
        [Theory]
        [InlineData(88, AllyButtonGestures.LibraryPress)]
        [InlineData(0x0158, AllyButtonGestures.LibraryPress)] // only the low byte says which
        [InlineData(41, AllyButtonGestures.CommandCenterPress)]
        public void TheLowerButtonsAreHomeOnTheLeftAndTheMenuOnTheRight(long value, byte press) => Assert.Equal(press, ClawButtons.PressFor(value));

        [Theory]
        [InlineData(42)] // the left one held: Windows shows all windows
        [InlineData(50)]
        [InlineData(33)]
        public void OtherEventsAreNoPress(long value) => Assert.Null(ClawButtons.PressFor(value));

        [Fact]
        public void AShortPressLosesItsGAndLeavesNothingHeld()
        {
            var keys = new ClawWinKey();
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.LeftWin, true, false, 0));
            Assert.Equal(ClawWinKey.Do.DropAndLetGoWin, keys.Key(ClawWinKey.G, true, true, 10));
            Assert.Equal(ClawWinKey.Do.Drop, keys.Key(ClawWinKey.G, false, false, 20));
            Assert.Equal(ClawWinKey.Do.Drop, keys.Key(ClawWinKey.LeftWin, false, false, 30));
            // From then on a G is a G.
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, true, false, 40));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, false, false, 50));
        }

        [Fact]
        public void HoldingTheLeftButtonAlwaysShowsAllWindows()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.Tab, true, true, 10));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.LeftWin, false, true, 20));
            // Also when a G came first and took the Windows key away.
            keys.Key(ClawWinKey.LeftWin, true, false, 100);
            keys.Key(ClawWinKey.G, true, true, 110);
            Assert.Equal(ClawWinKey.Do.TypeWinTab, keys.Key(ClawWinKey.Tab, true, false, 120));
        }

        [Fact]
        public void OtherShortcutsWithGStayWindows()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0, more: true);
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, true, true, 10, more: true)); // Win+Alt+G records
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, false, true, 20, more: true));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.LeftWin, false, true, 30));
        }

        [Fact]
        public void ALostEndOfAPressDoesNotSwallowLetters()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            keys.Key(ClawWinKey.G, true, true, 10);
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, true, false, 10 + ClawWinKey.HeldMs + 1));
        }

        /// <summary>The button types the left Windows key. Taking the right one's G left that key held for Windows.</summary>
        [Fact]
        public void GameBarStaysOnTheRightWindowsKey()
        {
            var keys = new ClawWinKey();
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.RightWin, true, false, 0));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, true, winDown: false, 10, more: true));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, false, false, 20, more: true));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.RightWin, false, false, 30));
        }

        [Fact]
        public void TheRightWindowsKeyIsNotLetGoForTheLeftOne()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            keys.Key(ClawWinKey.G, true, true, 10);
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.RightWin, false, false, 20));
            Assert.Equal(ClawWinKey.Do.Drop, keys.Key(ClawWinKey.LeftWin, false, false, 30));
        }

        [Fact]
        public void AHeldTabOpensAllWindowsOnce()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            keys.Key(ClawWinKey.G, true, true, 10);
            Assert.Equal(ClawWinKey.Do.TypeWinTab, keys.Key(ClawWinKey.Tab, true, false, 20));
            Assert.Equal(ClawWinKey.Do.Drop, keys.Key(ClawWinKey.Tab, true, false, 50));
            Assert.Equal(ClawWinKey.Do.Drop, keys.Key(ClawWinKey.Tab, false, false, 60));
            keys.Key(ClawWinKey.LeftWin, false, false, 70);
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.Tab, true, false, 80)); // a Tab again
        }

        [Fact]
        public void TheEndOfAPassedGPassesToo()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            keys.Key(ClawWinKey.G, true, true, 10); // its end is lost
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, true, false, 20, more: true));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.G, false, false, 30, more: true));
        }

        /// <summary>The end of the Tab went by unheard, with a program of more rights in front. The next Win+Tab is Windows' again.</summary>
        [Fact]
        public void WinTabReachesWindowsAfterALostEnd()
        {
            var keys = new ClawWinKey();
            keys.Key(ClawWinKey.LeftWin, true, false, 0);
            keys.Key(ClawWinKey.G, true, true, 10);
            Assert.Equal(ClawWinKey.Do.TypeWinTab, keys.Key(ClawWinKey.Tab, true, false, 20));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.LeftWin, true, false, 9000));
            Assert.Equal(ClawWinKey.Do.Pass, keys.Key(ClawWinKey.Tab, true, winDown: true, 9010));
        }
    }
}
