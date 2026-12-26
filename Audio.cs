// WASAPI loopback capture of whatever the PC is playing, plus beat detection.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
    void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    void Activate(ref Guid iid, int ctx, IntPtr prms, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void OpenPropertyStore(int access, out IntPtr store);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    void Initialize(int share, int flags, long duration, long period, IntPtr format, IntPtr session);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint frames);
    void IsFormatSupported(int share, IntPtr format, out IntPtr closest);
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long def, out long min);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr h);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient
{
    void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpcPos);
    void ReleaseBuffer(uint frames);
    void GetNextPacketSize(out uint frames);
}

class AudioMonitor
{
    volatile bool running;
    Thread thread;
    public volatile float Rms;
    public volatile int Bpm = 128;
    public volatile string Error;

    readonly Queue<double> energy = new Queue<double>();
    readonly List<double> beats = new List<double>();
    readonly Stopwatch clock = Stopwatch.StartNew();

    public void Start()
    {
        if (running) return;
        running = true;
        thread = new Thread(Run) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Stop()
    {
        running = false;
        if (thread != null) thread.Join(2000);
        Rms = 0;
    }

    static IMMDevice DefaultOutput()
    {
        IMMDevice d;
        ((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 0, out d);
        return d;
    }

    void Run()
    {
        while (running)
        {
            try { Capture(); Error = null; }
            catch (Exception e)
            {
                Error = e.Message;
                Rms = 0;
                Log.Write("Audio capture: " + e.Message);
                Thread.Sleep(2000);
            }
        }
    }

    // Returns when stopped or when the default output device changes.
    void Capture()
    {
        IMMDevice device = DefaultOutput();
        string id;
        device.GetId(out id);
        Guid iid = typeof(IAudioClient).GUID;
        object o;
        device.Activate(ref iid, 23, IntPtr.Zero, out o);
        var client = (IAudioClient)o;

        IntPtr fmt;
        client.GetMixFormat(out fmt);
        int channels = Marshal.ReadInt16(fmt, 2);
        int rate = Marshal.ReadInt32(fmt, 4);
        int bits = Marshal.ReadInt16(fmt, 14);
        if (bits != 32) throw new NotSupportedException("Unsupported mix format: " + bits + "-bit");
        client.Initialize(0, 0x00020000 /* loopback */, 2000000, 0, fmt, IntPtr.Zero);
        Marshal.FreeCoTaskMem(fmt);
        iid = typeof(IAudioCaptureClient).GUID;
        client.GetService(ref iid, out o);
        var capture = (IAudioCaptureClient)o;
        client.Start();

        var buf = new float[0];
        double sum = 0;
        int count = 0, window = rate / 50 * channels; // 20 ms
        double lastData = 0, lastCheck = 0;
        try
        {
            while (running)
            {
                Thread.Sleep(10);
                uint next;
                capture.GetNextPacketSize(out next);
                while (next > 0)
                {
                    IntPtr data;
                    uint frames, flags;
                    ulong a, b;
                    capture.GetBuffer(out data, out frames, out flags, out a, out b);
                    int n = (int)frames * channels;
                    if (buf.Length < n) buf = new float[n];
                    if ((flags & 2) != 0) Array.Clear(buf, 0, n); // silent flag
                    else Marshal.Copy(data, buf, 0, n);
                    capture.ReleaseBuffer(frames);
                    for (int i = 0; i < n; i++)
                    {
                        sum += (double)buf[i] * buf[i];
                        if (++count >= window)
                        {
                            Window(sum / count);
                            sum = 0;
                            count = 0;
                        }
                    }
                    lastData = clock.Elapsed.TotalSeconds;
                    capture.GetNextPacketSize(out next);
                }
                double now = clock.Elapsed.TotalSeconds;
                // Loopback delivers no packets at all when nothing is playing.
                if (now - lastData > 0.2) Rms = 0;
                if (now - lastCheck > 1)
                {
                    lastCheck = now;
                    string current;
                    DefaultOutput().GetId(out current);
                    if (current != id) return;
                }
            }
        }
        finally { client.Stop(); }
    }

    void Window(double e)
    {
        Rms = (float)Math.Sqrt(e);
        double avg = 0;
        foreach (double x in energy) avg += x;
        if (energy.Count > 0) avg /= energy.Count;
        energy.Enqueue(e);
        if (energy.Count > 43) energy.Dequeue();

        double now = clock.Elapsed.TotalSeconds;
        if (energy.Count < 10 || e <= 0.00001 || e <= avg * 1.45) return;
        if (beats.Count > 0 && now - beats[beats.Count - 1] < 0.33) return;
        beats.Add(now);
        if (beats.Count > 12) beats.RemoveAt(0);

        var recent = beats.FindAll(t => now - t <= 8);
        var gaps = new List<double>();
        for (int i = 1; i < recent.Count; i++)
        {
            double d = recent[i] - recent[i - 1];
            if (d >= 0.33 && d <= 1.25) gaps.Add(d);
        }
        if (gaps.Count < 3) return;
        gaps.Sort();
        double bpm = 60 / gaps[gaps.Count / 2];
        while (bpm < 80) bpm *= 2;
        while (bpm > 160) bpm /= 2;
        Bpm = (int)Math.Max(80, Math.Min(160, Math.Round(bpm)));
    }
}
