namespace Scarlett.Services
{
    /// <summary>
    /// The Claw's two lower buttons. The firmware tells Windows about each press as an event with a number; it never
    /// tells of the release. The left one also types Win+G, which would open Game Bar, and Win+Tab when it is held.
    /// </summary>
    internal static class ClawButtons
    {
        internal const string EventScope = @"root\WMI", EventQuery = "SELECT * FROM MSI_Event", EventValue = "MSIEvt";
        private const int LowerLeft = 88, LowerRight = 41;

        /// <summary>
        /// The press an event stands for. The right button has the menu's place and the left one the library's: home is
        /// left and the menu right, as on a Steam Deck.
        /// </summary>
        internal static byte? PressFor(long value) => (value & 0xFF) switch
        {
            LowerLeft => AllyButtonGestures.LibraryPress,
            LowerRight => AllyButtonGestures.CommandCenterPress,
            _ => null,
        };
    }

    /// <summary>
    /// Takes the G out of the Win+G that the lower left button types, so the button does only what Scarlett gives it. A
    /// keyboard's left Win+G looks the same and is taken too; Game Bar stays on the right Windows key, and on a button the
    /// player gives it. Win+Tab, which the firmware types when the button is held, always reaches Windows: it is the way to
    /// all windows. Pure: it says what to do with each key, the hook in AllyButtons.Claw.cs does it.
    /// </summary>
    internal sealed class ClawWinKey
    {
        /// <summary>The Windows key the firmware types is the left one.</summary>
        internal const int LeftWin = 0x5B, RightWin = 0x5C, G = 0x47, Tab = 0x09;

        internal enum Do
        {
            /// <summary>The key goes on to Windows.</summary>
            Pass,
            /// <summary>The key is dropped.</summary>
            Drop,
            /// <summary>The G is dropped, and the held Windows key is let go without opening Start.</summary>
            DropAndLetGoWin,
            /// <summary>The Tab is dropped and Win+Tab typed anew, because the Windows key was let go before.</summary>
            TypeWinTab,
        }

        /// <summary>
        /// How long the button may be held after its G. The end of a press isn't heard while a program with more
        /// rights is in front, and a G typed long after must be a G again.
        /// </summary>
        internal const long HeldMs = 2000;

        private bool _taken, _gDown, _tabDown;
        private long _takenAt;

        /// <summary>Any key but Scarlett's own. winDown: Windows holds the left Windows key for down; more: another key that makes a shortcut as well (Shift, Ctrl, Alt, right Windows).</summary>
        internal Do Key(int key, bool down, bool winDown, long now, bool more = false)
        {
            bool taken = _taken && now - _takenAt <= HeldMs;
            switch (key)
            {
                case LeftWin:
                    _taken = false;
                    if (down) _tabDown = false; // a Tab whose end went by unheard
                    return !down && taken ? Do.Drop : Do.Pass; // Windows already saw it go up
                case G when !down:
                    bool dropped = _gDown;
                    _gDown = false;
                    return dropped ? Do.Drop : Do.Pass;
                case G:
                    _gDown = !more && (winDown || taken);
                    if (!_gDown) return Do.Pass;
                    if (!winDown) return Do.Drop; // it repeats
                    (_taken, _takenAt) = (true, now);
                    return Do.DropAndLetGoWin;
                case Tab when !down:
                    bool typed = _tabDown;
                    _tabDown = false;
                    return typed ? Do.Drop : Do.Pass;
                case Tab:
                    if (_tabDown) return Do.Drop; // it repeats
                    _tabDown = taken && !winDown;
                    return _tabDown ? Do.TypeWinTab : Do.Pass;
                default:
                    return Do.Pass;
            }
        }
    }
}
