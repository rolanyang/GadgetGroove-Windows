// Scan and pair from inside the app, for gadgets that Windows Settings won't pair.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static partial class Paired
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate bool AuthCallback(IntPtr context, IntPtr prms);

    [DllImport("bthprops.cpl")] static extern uint BluetoothRemoveDevice(ref ulong address);
    [DllImport("bthprops.cpl")] static extern uint BluetoothRegisterForAuthenticationEx(ref Info i, out IntPtr reg, AuthCallback cb, IntPtr context);
    [DllImport("bthprops.cpl")] static extern bool BluetoothUnregisterAuthentication(IntPtr reg);
    [DllImport("bthprops.cpl")] static extern uint BluetoothAuthenticateDeviceEx(IntPtr window, IntPtr radio, ref Info i, IntPtr oob, int requirement);
    [DllImport("bthprops.cpl")] static extern uint BluetoothSendAuthenticationResponseEx(IntPtr radio, IntPtr response);

    // Inquiry of about 10 seconds. Includes devices Windows has never seen.
    static List<Info> Inquire()
    {
        var found = new List<Info>();
        var p = new SearchParams { Authenticated = 1, Remembered = 1, Unknown = 1, Connected = 1, Inquiry = 1, Timeout = 8 };
        p.Size = Marshal.SizeOf(typeof(SearchParams));
        var i = new Info();
        i.Size = Marshal.SizeOf(typeof(Info));
        IntPtr h = BluetoothFindFirstDevice(ref p, ref i);
        if (h == IntPtr.Zero) { Log.Write("Scan found nothing, error " + Marshal.GetLastWin32Error()); return found; }
        do { found.Add(i); } while (BluetoothFindNextDevice(h, ref i));
        BluetoothFindDeviceClose(h);
        return found;
    }

    // "Just Works" pairing: the gadget has no screen or keypad. Returns 0 on success.
    static uint Authenticate(Info info, string pin)
    {
        if (info.Authenticated != 0) return 0;
        AuthCallback cb = (context, prms) =>
        {
            // Offsets into BLUETOOTH_AUTHENTICATION_CALLBACK_PARAMS
            long address = Marshal.ReadInt64(prms, 8);
            int method = Marshal.ReadInt32(prms, 560);
            IntPtr r = Marshal.AllocHGlobal(48); // BLUETOOTH_AUTHENTICATE_RESPONSE
            for (int n = 0; n < 48; n++) Marshal.WriteByte(r, n, 0);
            Marshal.WriteInt64(r, 0, address);
            Marshal.WriteInt32(r, 8, method);
            if (method == 1) // legacy PIN
            {
                for (int n = 0; n < pin.Length; n++) Marshal.WriteByte(r, 12 + n, (byte)pin[n]);
                Marshal.WriteByte(r, 28, (byte)pin.Length);
            }
            else Marshal.WriteInt32(r, 12, Marshal.ReadInt32(prms, 572));
            uint result = BluetoothSendAuthenticationResponseEx(IntPtr.Zero, r);
            Log.Write("Pairing method " + method + ", response " + result);
            Marshal.FreeHGlobal(r);
            return true;
        };
        IntPtr reg;
        uint status = BluetoothRegisterForAuthenticationEx(ref info, out reg, cb, IntPtr.Zero);
        if (status != 0) return status;
        status = BluetoothAuthenticateDeviceEx(IntPtr.Zero, IntPtr.Zero, ref info, IntPtr.Zero, 2 /* bonding, no MITM */);
        BluetoothUnregisterAuthentication(reg);
        GC.KeepAlive(cb);
        return status;
    }

    // Tries each way in until one works, logging how long each takes.
    static uint PairOrConnect(Info info)
    {
        if (info.Authenticated != 0) return 0;
        uint status = 0;
        foreach (string pin in new[] { "0000", "1234" })
        {
            ulong address = info.Address;
            Log.Write("Removing old record: " + BluetoothRemoveDevice(ref address));
            Thread.Sleep(1000);
            Log.Write("Pairing with PIN " + pin);
            status = Authenticate(info, pin);
            Log.Write("Pairing result " + status);
            if (status == 0 || status == 259) return 0;
        }
        // Some devices accept the data connection directly, or ask to pair only once it opens.
        Log.Write("Trying a direct connection to channel 4");
        using (var s = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3))
        {
            try
            {
                s.Connect(new BthEndPoint(info.Address, 4));
                Log.Write("Direct connection worked");
                return 0;
            }
            catch (SocketException e) { Log.Write("Direct connection failed: " + e.SocketErrorCode + " " + e.Message); }
        }
        return status;
    }

    public static void ShowPairing(Action<Device> paired)
    {
        var f = new Form { Text = "Pair New Gadget", ClientSize = new Size(420, 300),
            StartPosition = FormStartPosition.CenterScreen };
        var label = new Label { Left = 10, Top = 8, Width = 400, Height = 32,
            Text = "Put the gadget in pairing mode, then click Scan." };
        var list = new ListBox { Left = 10, Top = 44, Width = 400, Height = 210 };
        var scan = new Button { Text = "Scan", Left = 250, Top = 264 };
        var pair = new Button { Text = "Pair", Left = 335, Top = 264, Enabled = false };
        f.Controls.AddRange(new Control[] { label, list, scan, pair });
        var found = new List<Info>();

        // Run slow Bluetooth calls off the UI thread.
        Action<Action> background = work =>
        {
            scan.Enabled = pair.Enabled = false;
            var t = new Thread(() => work()) { IsBackground = true };
            t.Start();
        };
        Action<Action> ui = a => { if (!f.IsDisposed) f.BeginInvoke(a); };

        scan.Click += (s, e) =>
        {
            label.Text = "Scanning (about 10 seconds)...";
            list.Items.Clear();
            background(() =>
            {
                var result = Inquire();
                ui(() =>
                {
                    found = result;
                    foreach (var i in found)
                    {
                        string name = string.IsNullOrEmpty(i.Name) ? "(no name)" : i.Name;
                        string line = name + "  " + i.Address.ToString("X12") + (i.Authenticated != 0 ? "  [paired]" : "");
                        list.Items.Add(line);
                        Log.Write("Scan: " + line + "  class " + i.Class.ToString("X6"));
                    }
                    label.Text = found.Count == 0
                        ? "Nothing found. Check pairing mode, then scan again."
                        : "Select the gadget, then click Pair.";
                    scan.Enabled = true;
                });
            });
        };
        list.SelectedIndexChanged += (s, e) => pair.Enabled = scan.Enabled && list.SelectedIndex >= 0;
        pair.Click += (s, e) =>
        {
            if (list.SelectedIndex < 0) return;
            Info info = found[list.SelectedIndex];
            label.Text = "Connecting (up to 2 minutes). Keep the gadget in pairing mode.";
            background(() =>
            {
                uint status = PairOrConnect(info);
                ui(() =>
                {
                    scan.Enabled = pair.Enabled = true;
                    if (status != 0)
                    {
                        label.Text = "Pairing failed, Windows error " + status + ". Retry in pairing mode.";
                        return;
                    }
                    label.Text = "Ready. Close this window and try Dance Now.";
                    string name = string.IsNullOrEmpty(info.Name) ? info.Address.ToString("X12") : info.Name;
                    paired(new Device { Name = name, Address = info.Address, IsGadget = true });
                });
            });
        };
        f.Show();
        f.Activate();
    }
}
