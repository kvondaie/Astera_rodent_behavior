// Which Harp port is on which side of the MOUSE. Every task goes through this file, so the
// side <-> port mapping lives in one place.
//
// Side index used by all tasks: 0 = "L" = the mouse's LEFT, 1 = "R" = the mouse's RIGHT.
//
//   Mouse's left  (L): lick Port1 (DIPort1), water SupplyPort1, odor DO1 (terminal block terminal 3)
//   Mouse's right (R): lick Port0 (DIPort0), water SupplyPort0, odor Port2 pin 3 (DOPort2)
//
// HISTORY: before 2026-12-03 every task called Port0 "L" and Port1 "R" - that was the experimenter's
// view, so in all logs before that date "L" means the MOUSE'S RIGHT. New trial logs carry a
// "Sides" column = "mouse"; files without it use the old (reversed) labels. Lick CSVs from the
// workflows (licks_*, seq_licks_*, order_licks_*, odor_licks_*) switched on the same day.
// rig_valves.txt and valve_calibration.csv were relabeled to the mouse's view on 2026-12-03.
//
// Written for C# 5.

using Bonsai.Harp;
using Harp.Behavior;

public static class RigSides
{
    public const int Left = 0, Right = 1;

    // Logged in each trial row so post-flip files can be told apart from older ones.
    public const string Convention = "mouse";

    // Lick input bit for a side.
    public static DigitalInputs Lick(int side)
    {
        return side == Left ? DigitalInputs.DIPort1 : DigitalInputs.DIPort0;
    }

    // Water valve output bit for a side.
    public static DigitalOutputs Water(int side)
    {
        return side == Left ? DigitalOutputs.SupplyPort1 : DigitalOutputs.SupplyPort0;
    }

    // Pulse-length write for a side's water valve (ms already scaled by RigValves).
    public static HarpMessage WaterPulse(int side, ushort ms)
    {
        return side == Left ? PulseSupplyPort1.FromPayload(MessageType.Write, ms)
                            : PulseSupplyPort0.FromPayload(MessageType.Write, ms);
    }

    // Odor valve output bit for a side.
    public static DigitalOutputs Odor(int side)
    {
        return side == Left ? DigitalOutputs.DO1 : DigitalOutputs.DOPort2;
    }
}
