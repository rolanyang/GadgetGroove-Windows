using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

class Device
{
    public string Name;
    public ulong Address;
    public bool IsGadget;
}

static partial class Paired
{
    [StructLayout(LayoutKind.Sequential)]
    struct SearchParams
    {
        public int Size;
        public int Authenticated, Remembered, Unknown, Connected, Inquiry;
        public byte Timeout;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Info
    {
        public int Size;
        public ulong Address;
        public uint Class;
        public int Connected, Remembered, Authenticated;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public ushort[] Times;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }

    [DllImport("bthprops.cpl", SetLastError = true)] static extern IntPtr BluetoothFindFirstDevice(ref SearchParams p, ref Info i);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindNextDevice(IntPtr h, ref Info i);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindDeviceClose(IntPtr h);

    public static List<Device> List()
    {
        var list = new List<Device>();
        var p = new SearchParams { Authenticated = 1, Remembered = 1, Connected = 1 };
        p.Size = Marshal.SizeOf(typeof(SearchParams));
        var i = new Info();
        i.Size = Marshal.SizeOf(typeof(Info));
        IntPtr h = BluetoothFindFirstDevice(ref p, ref i);
        if (h == IntPtr.Zero) return list;
        do
        {
            string name = string.IsNullOrEmpty(i.Name) ? i.Address.ToString("X12") : i.Name;
            string low = name.ToLowerInvariant();
            bool gadget = false;
            foreach (string k in new[] { "twerking", "billy", "bass", "echo", "gadget", "gemmy", "wall clock" })
                if (low.Contains(k)) gadget = true;
            list.Add(new Device { Name = name, Address = i.Address, IsGadget = gadget });
        } while (BluetoothFindNextDevice(h, ref i));
        BluetoothFindDeviceClose(h);
        list.Sort((a, b) => a.IsGadget != b.IsGadget ? (a.IsGadget ? -1 : 1) : string.Compare(a.Name, b.Name, true));
        return list;
    }
}

// Winsock SOCKADDR_BTH (packed, 30 bytes)
class BthEndPoint : EndPoint
{
    readonly ulong address;
    readonly int channel;
    public BthEndPoint(ulong a, int c) { address = a; channel = c; }
    public override AddressFamily AddressFamily { get { return (AddressFamily)32; } }
    public override SocketAddress Serialize()
    {
        var s = new SocketAddress(AddressFamily, 30);
        for (int i = 0; i < 8; i++) s[2 + i] = (byte)(address >> (8 * i));
        for (int i = 0; i < 4; i++) s[26 + i] = (byte)(channel >> (8 * i));
        return s;
    }
}

// All socket work runs on one thread, so the UI never blocks and frames never interleave.
class Gadget
{
    const int Channel = 4;
    readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
    readonly Thread worker;
    Socket socket;
    DateTime retryAfter = DateTime.MinValue, nextKeepalive;
    volatile bool dancing;
    volatile int bpm = 128;
    volatile string state = "Disconnected";
    public ulong Address;

    volatile string move; // "Twerking" or "Swaying"; null for a normal dance
    public string Move { get { return move; } }
    public bool Dancing { get { return dancing; } }
    public int Bpm { get { return bpm; } }
    public string State { get { return state; } }

    public Gadget()
    {
        worker = new Thread(Run) { IsBackground = true };
        worker.Start();
    }

    void Run()
    {
        while (!queue.IsCompleted)
        {
            Action a;
            try
            {
                if (queue.TryTake(out a, 250)) a();
                if (dancing && move != "Twerking" && DateTime.UtcNow >= nextKeepalive)
                {
                    nextKeepalive = DateTime.UtcNow.AddSeconds(8);
                    if (move == "Swaying") Send(Agt.Tempo(bpm));
                    else if (Send(Agt.Timers(true))) { Thread.Sleep(150); Send(Agt.Tempo(bpm)); }
                }
                Drain();
            }
            catch (Exception e) { Log.Write("Bluetooth: " + e.Message); Close("Disconnected"); }
        }
    }

    // Read and discard replies; a zero-byte read means the gadget hung up.
    void Drain()
    {
        if (socket == null || !socket.Poll(0, SelectMode.SelectRead)) return;
        var buffer = new byte[1024];
        int n = socket.Receive(buffer);
        if (n == 0) Close("Disconnected");
        else Log.Write("RX " + BitConverter.ToString(buffer, 0, n));
    }

    void Close(string newState)
    {
        if (socket != null) socket.Close();
        socket = null;
        dancing = false;
        move = null;
        state = newState;
    }

    bool Connect(bool force)
    {
        if (socket != null) return true;
        if (Address == 0 || (!force && DateTime.UtcNow < retryAfter)) return false;
        state = "Connecting";
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var s = new Socket((AddressFamily)32, SocketType.Stream, (ProtocolType)3); // RFCOMM
            try
            {
                s.SendTimeout = 3000;
                s.Connect(new BthEndPoint(Address, Channel));
                socket = s;
                Thread.Sleep(300);
                if (!Send(Agt.Discover())) return false;
                Thread.Sleep(400);
                state = "Connected";
                return true;
            }
            catch (SocketException e)
            {
                Log.Write("Connect attempt " + attempt + " failed: " + e.SocketErrorCode + " " + e.Message);
                s.Close();
                Thread.Sleep(600);
            }
        }
        state = "Asleep";
        retryAfter = DateTime.UtcNow.AddSeconds(10);
        return false;
    }

    bool Send(byte[] frame)
    {
        if (socket == null) return false;
        try { socket.Send(frame); return true; }
        catch (SocketException e) { Log.Write("Send failed: " + e.Message); Close("Disconnected"); return false; }
    }

    static int Clamp(int b) { return b < 60 ? 128 : Math.Min(b, 200); }

    public void Post(Action a) { if (!queue.IsAddingCompleted) queue.Add(a); }
    public void Reconnect() { Post(() => { Close("Disconnected"); Connect(true); }); }
    public void Select(ulong a) { Post(() => { Stop_(); Close("Disconnected"); Address = a; retryAfter = DateTime.MinValue; }); }

    public void Dance(int tempo, bool force)
    {
        Post(() =>
        {
            if (dancing || !Connect(force)) return;
            bpm = Clamp(tempo);
            if (!Send(Agt.Timers(true))) return;
            Thread.Sleep(150);
            if (!Send(Agt.Tempo(bpm))) return;
            dancing = true;
            nextKeepalive = DateTime.UtcNow.AddSeconds(8);
        });
    }

    public void UpdateTempo(int tempo)
    {
        tempo = Clamp(tempo);
        if (!dancing || Math.Abs(tempo - bpm) < 15) return;
        bpm = tempo;
        Post(() => { if (dancing) Send(Agt.Tempo(bpm)); });
    }

    void Stop_()
    {
        if (!dancing) return;
        dancing = false;
        bool indicator = move == "Twerking";
        move = null;
        if (indicator) { Send(Agt.ClearIndicator()); return; }
        Send(Agt.Timers(false));
        Thread.Sleep(100);
        Send(Agt.Tempo(0));
    }

    public void Stop() { Post(Stop_); }

    // Changes the speed of a sway that is already running.
    public void SwayTempo(int tempo)
    {
        Post(() =>
        {
            if (move != "Swaying" || !Send(Agt.Tempo(tempo))) return;
            Log.Write("Sent MusicData.Tempo " + tempo);
            bpm = tempo;
        });
    }

    public void Twerk()
    {
        Post(() =>
        {
            Stop_();
            if (!Connect(true)) return;
            if (!Send(Agt.SetIndicator())) return;
            Log.Write("Sent Notifications.SetIndicator");
            move = "Twerking";
            dancing = true;
        });
    }

    public void Sway(int tempo)
    {
        Post(() =>
        {
            Stop_();
            if (!Connect(true) || !Send(Agt.Tempo(tempo))) return;
            Log.Write("Sent MusicData.Tempo " + tempo);
            bpm = tempo;
            move = "Swaying";
            dancing = true;
            nextKeepalive = DateTime.UtcNow.AddSeconds(8);
        });
    }
    public void BeginTalk() { Post(() => { Stop_(); if (Connect(true)) Send(Agt.Wakeword(true)); }); }
    public void Viseme(string v) { Post(() => Send(Agt.Viseme(v))); }
    public void EndTalk() { Post(() => { if (Send(Agt.Viseme("sil"))) { Thread.Sleep(100); Send(Agt.Wakeword(false)); } }); }

    public void Shutdown()
    {
        Post(() => { Stop_(); Close("Disconnected"); });
        queue.CompleteAdding();
        worker.Join(3000);
    }
}
