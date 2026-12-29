using Scarlett.Models;
using System;
using static Scarlett.Controls.ControllerMapPreview;
using static Scarlett.Controls.LineDrawing;

namespace Scarlett.Controls
{
    /// <summary>Line drawings of the MSI Claw 8 EX, Scarlett's own like the Legion Go's (<see cref="LegionDrawing"/>, which shows them).</summary>
    internal static class ClawDrawing
    {
        /// <summary>
        /// The Claw 8 EX, measured on the device seen straight from the front: flared grips below the screen's frame, the
        /// bumpers showing behind the upper corners, a round D-pad, and on either side of the screen two small buttons one
        /// above the other (View and the lower left one, Menu and the lower right one).
        /// </summary>
        internal static void Front(Pen p)
        {
            p.Shell(Symmetric(27,
                (480, 27, 570, 27, 650, 27), (688, 27, 719, 36, 731, 67), (738, 98, 748, 134, 755, 167), (760, 196, 763, 226, 763, 252),
                (763, 290, 745, 319, 718, 319), (694, 319, 684, 298, 655, 297), (643, 296.3, 630, 296, 618, 296),
                (616, 304, 616, 319, 609, 319), (540, 319, 470, 319, 400, 319)));
            p.MarkPair("M70,64 C84,50 112,41 134,35 C141,33 146,30 150,27", 1.4);                                    // bumper behind the body
            p.MarkPair("M65,74 C61,104 55,140 51,172 C50,179 52,184 57,188 L165,269 C172,275 175,283 175,296", 1.4); // textured grip
            p.Screen(Box(192, 33, 416, 277, 6), outer: true);
            p.Mark(Box(200.5, 44, 397, 247, 2), 1.2);
            p.SmallPair(171.2, 66.8, 90, 19, 12);           // View, Menu
            p.SmallPair(171.2, 92, 90, 19, 12);             // the two lower buttons
            p.Ring(101.7, 96.5, 31);
            p.Stick(GamepadInputId.LS, "LS", 101.7, 96.5, 26, 19);
            p.DPad(149, 144.5, 7.5, 21, 27);
            p.Face(697.4, 94.3, 22.3, 11.4);
            p.Ring(651, 144.5, 31);
            p.Stick(GamepadInputId.RS, "RS", 651, 144.5, 26, 19);
            for (int slot = 0; slot < 8; slot++)            // speakers
                p.MarkPair(FormattableString.Invariant($"M{109.7 + slot * 8.2:0.#},208.5 L{127 + slot * 8.2:0.#},222"));
        }

        /// <summary>The Claw 8 EX from above: the triggers and bumpers at the corners, the vents, and the strip with the power button, ports and volume.</summary>
        internal static void Top(Pen p)
        {
            const string trigger = "M43,101 C60,106 78,105 95,100 C97,84 96,66 89,52 C84,44 76,41 67,42 C56,43 51,51 47,63 C43,76 42,90 43,101 Z";
            const string bumper = "M124,147 L98,141 C74,136 52,124 43,106 C58,110 76,108 97,104 C99,108 102,111 108,112 L118,115 L127,122 Z";
            p.StickEnd(102, 146); p.StickEnd(651, 146);
            p.Shell(Box(104, 84, 592, 46, 8));
            p.Slots(161, 95, 56, 17, 2, 1, 10); p.Slots(517, 95, 56, 17, 2, 1, 10);
            for (int bar = 0; bar < 14; bar++) p.MarkPair(FormattableString.Invariant($"M{297 + bar * 7},96 L{297 + bar * 7},111"));
            p.Shoulders(trigger, bumper, 69, 75, 82, 124);
            p.Shell("M124,121 L676,121 L676,148 L124,148 Z");
            p.Fixed(Box(182, 126, 36, 13, 4)); p.Ring(200, 132.5, 3.8);   // power, fingerprint
            p.Hole(229, 132.5, 1.8);                                      // battery light
            p.Small(254, 132.5, 0, 25, 8.5); p.Small(298, 132.5, 0, 25, 8.5); // Thunderbolt
            p.Mark("M487,132.5 L517,132.5");                              // microSD
            p.Hole(549, 132.5, 5);                                        // audio
            p.Fixed(Box(570, 127.5, 65, 10, 5)); p.Mark("M602.5,127.5 L602.5,137.5", 1.4); // volume
        }
    }
}
