// Odor valve tester for the Harp Behavior board, Port2 (olfactometer, two Lee 3-way valves via MOSFET boards).
//   L/R = the MOUSE's left/right (same as the tasks, see Extensions/RigSides.cs).
//   Valve L (mouse's left) = DO1 = Harp output terminal block, terminal 3 ([GND][DO0][DO1][GND][DO2][DO3]), via MOSFET board (OutputSet bit 2048).
//   Valve R (mouse's right) = Port2 pin 3 = DOPort2 (OutputSet/OutputClear bit 4), via MOSFET board.
//            The DO1 valve was first on Port2 pin 2 (DIO2), but PortDIO output registers (38-42) are not implemented in the
//            firmware (harp-tech device.yml): writes are ACKed and ignored, so pin 2 cannot be an output.
// Off = blank (mineral oil) path, On = odor path. Talks to the board directly over the serial port,
// so Bonsai must be closed while this runs. Both valves are switched off on Disconnect and on close.
// Build with build.cmd (.NET Framework C# compiler, no extra packages).

using System;
using System.Drawing;
using System.IO.Ports;
using System.Windows.Forms;

class OdorValveTester : Form
{
    // Harp Behavior registers
    const byte OutputSet = 34, OutputClear = 35;           // U16 DigitalOutputs bitmask
    const byte OutputPulseEnable = 45;                     // U16, outputs that auto-shut after their pulse time
    const byte PortDIODirection = 42;                      // U8, 1 = output
    const ushort DOPort2 = 4, DO1 = 2048;
    const ushort WaterValvesPulsed = 8 | 16;               // SupplyPort0|1, same value the tasks write

    SerialPort port;
    readonly ComboBox portBox;
    readonly Button connectButton;
    readonly Label status;
    readonly Button leftButton, rightButton, cycleButton;
    readonly NumericUpDown onSeconds;
    bool leftOn, rightOn;
    Timer cycleTimer;
    int cycleStep;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new OdorValveTester());
    }

    OdorValveTester()
    {
        Text = "Odor valve tester, Port2 (close Bonsai first)";
        ClientSize = new Size(560, 250);
        Font = new Font("Segoe UI", 10f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        portBox = new ComboBox { Left = 12, Top = 12, Width = 90, DropDownStyle = ComboBoxStyle.DropDown };
        portBox.Items.AddRange(SerialPort.GetPortNames());
        portBox.Text = "COM4";
        connectButton = new Button { Left = 110, Top = 10, Width = 110, Height = 30, Text = "Connect" };
        connectButton.Click += delegate { ToggleConnection(); };
        status = new Label { Left = 230, Top = 16, Width = 320, Text = "Not connected", ForeColor = Color.Gray };

        leftButton = new Button { Left = 12, Top = 60, Width = 260, Height = 60 };
        leftButton.Click += delegate { SetLeft(!leftOn); };
        rightButton = new Button { Left = 288, Top = 60, Width = 260, Height = 60 };
        rightButton.Click += delegate { SetRight(!rightOn); };

        var cycleLabel = new Label { Left = 12, Top = 142, Width = 130, Text = "Seconds each:" };
        onSeconds = new NumericUpDown { Left = 140, Top = 139, Width = 60, Minimum = 0.2m, Maximum = 30, DecimalPlaces = 1, Increment = 0.5m, Value = 2 };
        cycleButton = new Button { Left = 210, Top = 135, Width = 338, Height = 32, Text = "Run cycle: L on, off, R on, off (x5)" };
        cycleButton.Click += delegate { ToggleCycle(); };

        var hint = new Label
        {
            Left = 12, Top = 180, Width = 540, Height = 60, ForeColor = Color.Gray, Font = new Font("Segoe UI", 8.5f),
            Text = "Mouse's L = DO1 (terminal block 3), mouse's R = Port2 pin 3 (DOPort2), each via a MOSFET board. Each switch should click, and the needle should smell of odor only while ON. "
                 + "Both valves go OFF on Disconnect and when this window closes."
        };

        Controls.AddRange(new Control[] { portBox, connectButton, status, leftButton, rightButton, cycleLabel, onSeconds, cycleButton, hint });
        RefreshButtons();
    }

    void RefreshButtons()
    {
        bool c = port != null;
        leftButton.Enabled = rightButton.Enabled = cycleButton.Enabled = c;
        Style(leftButton, "Valve L (mouse's left, DO1)", leftOn);
        Style(rightButton, "Valve R (mouse's right, pin 3)", rightOn);
    }

    static void Style(Button b, string name, bool on)
    {
        b.Text = name + "\n" + (on ? "ON: odor" : "OFF: blank");
        b.BackColor = on ? Color.FromArgb(232, 120, 70) : Color.FromArgb(235, 235, 235);
        b.ForeColor = on ? Color.White : Color.Black;
        b.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
    }

    void SetLeft(bool on)
    {
        if (port == null) return;
        WriteU16(on ? OutputSet : OutputClear, DO1);   // mouse's left
        leftOn = on;
        status.Text = "Valve L " + (on ? "ON" : "OFF");
        RefreshButtons();
    }

    void SetRight(bool on)
    {
        if (port == null) return;
        WriteU16(on ? OutputSet : OutputClear, DOPort2);   // mouse's right
        rightOn = on;
        status.Text = "Valve R " + (on ? "ON" : "OFF");
        RefreshButtons();
    }

    void ToggleCycle()
    {
        if (cycleTimer != null) { StopCycle(); return; }
        cycleStep = 0;
        cycleTimer = new Timer { Interval = (int)(onSeconds.Value * 1000) };
        cycleTimer.Tick += delegate { CycleTick(); };
        cycleButton.Text = "Stop cycle";
        CycleTick();
        cycleTimer.Start();
    }

    void CycleTick()
    {
        if (cycleStep >= 20) { StopCycle(); return; }
        switch (cycleStep % 4)
        {
            case 0: SetLeft(true); break;
            case 1: SetLeft(false); break;
            case 2: SetRight(true); break;
            case 3: SetRight(false); break;
        }
        status.Text += "   (cycle " + (cycleStep / 4 + 1) + "/5)";
        cycleStep++;
    }

    void StopCycle()
    {
        if (cycleTimer != null) { cycleTimer.Stop(); cycleTimer.Dispose(); cycleTimer = null; }
        cycleButton.Text = "Run cycle: L on, off, R on, off (x5)";
        SetLeft(false);
        SetRight(false);
    }

    void ToggleConnection()
    {
        if (port != null) { Disconnect(); return; }
        try
        {
            port = new SerialPort(portBox.Text.Trim(), 1000000, Parity.None, 8, StopBits.One);
            port.Handshake = Handshake.RequestToSend;
            port.DataReceived += delegate { try { port.DiscardInBuffer(); } catch { } };   // ignore board replies
            port.Open();
            WriteU8(PortDIODirection, 0);                     // all DIO inputs: stop driving pin 2
            WriteU16(OutputPulseEnable, WaterValvesPulsed);   // same as the tasks; DO1/DOPort2 not pulsed
            WriteU16(OutputClear, DOPort2 | DO1);
            leftOn = rightOn = false;
            connectButton.Text = "Disconnect";
            status.Text = "Connected to " + port.PortName + ", both valves OFF";
            status.ForeColor = Color.FromArgb(46, 160, 67);
        }
        catch (Exception e)
        {
            if (port != null) { try { port.Dispose(); } catch { } port = null; }
            status.Text = "Could not open port (Bonsai still open?)";
            status.ForeColor = Color.FromArgb(207, 34, 46);
            MessageBox.Show(this, e.Message, "Odor valve tester");
        }
        RefreshButtons();
    }

    void Disconnect()
    {
        if (cycleTimer != null) { cycleTimer.Stop(); cycleTimer.Dispose(); cycleTimer = null; cycleButton.Text = "Run cycle: L on, off, R on, off (x5)"; }
        try { WriteU16(OutputClear, DOPort2 | DO1); System.Threading.Thread.Sleep(50); } catch { }
        try { port.Close(); } catch { }
        port = null;
        leftOn = rightOn = false;
        connectButton.Text = "Connect";
        status.Text = "Not connected";
        status.ForeColor = Color.Gray;
        RefreshButtons();
    }

    // Harp write message: [type=2, length, address, port=255, payloadType, payload..., checksum]
    void WriteU8(byte address, byte value)
    {
        Send(new byte[] { 2, 5, address, 255, 1, value, 0 });
    }

    void WriteU16(byte address, ushort value)
    {
        Send(new byte[] { 2, 6, address, 255, 2, (byte)(value & 0xFF), (byte)(value >> 8), 0 });
    }

    void Send(byte[] msg)
    {
        byte sum = 0;
        for (int i = 0; i < msg.Length - 1; i++) sum += msg[i];
        msg[msg.Length - 1] = sum;
        try { port.Write(msg, 0, msg.Length); }
        catch (Exception e) { status.Text = "Write failed: " + e.Message; status.ForeColor = Color.FromArgb(207, 34, 46); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (port != null) Disconnect();
        base.OnFormClosing(e);
    }
}
