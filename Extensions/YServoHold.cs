// Y (medial-lateral) servo on DO3: send pulses only while it is moving, then switch them off.
//
// Why: with pulses on, the L12-R actively holds its position and twitches side to side whenever the
// spout motor (DO2) runs (supply/ground dip or the spout carriage tugging on the Y stage; seen
// 2026-12-03). With no pulses the L12-R stops driving and its lead screw holds the position.
// Each Move() switches the DO3 servo output on (EnableServos), writes the pulse, and switches it
// off again (DisableServos) HoldSeconds after the last move - long enough for a full-stroke move.
// Every task's MoveY() goes through this.
//
// Written for C# 5.

using System;
using System.Threading;
using Bonsai.Harp;
using Harp.Behavior;

public sealed class YServoHold : IDisposable
{
    // Seconds the Y servo keeps getting pulses after a move. 0 = never switch off (always on).
    // Set to 0 on 2026-12-04: switching pulses off made Y fight the +/-5 buttons in the window
    // (it jumped away once pulses stopped), which was worse than the spout-move twitch.
    public static double HoldSeconds = 0;

    readonly Action<HarpMessage> send;
    readonly object gate;
    Timer timer;
    bool on, disposed;
    int moves;   // a timer from an earlier move must not switch off a newer one

    public YServoHold(Action<HarpMessage> send, object gate)
    {
        this.send = send;
        this.gate = gate;
    }

    // Call while holding the task's gate.
    public void Move(int pulse)
    {
        if (disposed) return;
        if (!on)
        {
            send(EnableServos.FromPayload(MessageType.Write, ServoOutputs.ServoOutput3));
            send(ServoMotor3Period.FromPayload(MessageType.Write, 20000));
            on = true;
        }
        send(ServoMotor3Pulse.FromPayload(MessageType.Write, (ushort)pulse));
        if (timer != null) { timer.Dispose(); timer = null; }
        if (HoldSeconds > 0)
            timer = new Timer(Off, ++moves, (int)(HoldSeconds * 1000), Timeout.Infinite);
    }

    void Off(object state)
    {
        lock (gate)
        {
            if (disposed || !on || (int)state != moves) return;
            send(DisableServos.FromPayload(MessageType.Write, ServoOutputs.ServoOutput3));
            on = false;
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (timer != null) { timer.Dispose(); timer = null; }
    }
}
