// Alexa Gadgets frames. Ported from AGTProtocol.m (MIT, (c) 2026 Brian Hoffman).
using System;
using System.Collections.Generic;
using System.Text;

static class Agt
{
    static byte seq = 1;

    static byte NextSeq()
    {
        byte s = seq++;
        while (seq >= 0xF0 && seq <= 0xF2) seq++;
        return s;
    }

    static void Escape(List<byte> o, byte b)
    {
        if (b >= 0xF0 && b <= 0xF2) { o.Add(0xF2); o.Add((byte)(b ^ 0xF2)); }
        else o.Add(b);
    }

    // F0 02 00 seq escaped(payload, checksum) F1
    static byte[] Frame(byte[] p)
    {
        var o = new List<byte> { 0xF0, 0x02, 0x00, NextSeq() };
        int sum = 2;
        foreach (byte b in p) { sum += b; Escape(o, b); }
        Escape(o, (byte)(sum >> 8));
        Escape(o, (byte)sum);
        o.Add(0xF1);
        return o.ToArray();
    }

    // Minimal protobuf writers
    static byte[] Cat(params byte[][] parts)
    {
        var o = new List<byte>();
        foreach (var p in parts) o.AddRange(p);
        return o.ToArray();
    }

    static byte[] Varint(uint v)
    {
        var o = new List<byte>();
        while (v >= 0x80) { o.Add((byte)((v & 0x7F) | 0x80)); v >>= 7; }
        o.Add((byte)v);
        return o.ToArray();
    }

    static byte[] Num(int field, uint v) { return Cat(new[] { (byte)(field << 3) }, Varint(v)); }
    static byte[] Bytes(int field, byte[] d) { return Cat(new[] { (byte)((field << 3) | 2) }, Varint((uint)d.Length), d); }
    static byte[] Str(int field, string s) { return Bytes(field, Encoding.ASCII.GetBytes(s)); }

    static byte[] Directive(string ns, string name, byte[] payload)
    {
        byte[] header = Cat(Str(1, ns), Str(2, name));
        byte[] body = payload == null ? Bytes(1, header) : Cat(Bytes(1, header), Bytes(2, payload));
        return Frame(Bytes(1, body));
    }

    static byte[] State(string name, string value)
    {
        return Directive("Alexa.Gadget.StateListener", "StateUpdate", Bytes(1, Cat(Str(1, name), Str(2, value))));
    }

    public static byte[] Discover() { return Directive("Alexa.Discovery", "Discover", null); }
    public static byte[] Timers(bool active) { return State("timers", active ? "active" : "cleared"); }
    public static byte[] Wakeword(bool active) { return State("wakeword", active ? "active" : "cleared"); }

    // persistVisualIndicator and playAudioIndicator both on
    public static byte[] SetIndicator() { return Directive("Notifications", "SetIndicator", Cat(Num(1, 1), Num(2, 1))); }
    public static byte[] ClearIndicator() { return Directive("Notifications", "ClearIndicator", new byte[0]); }

    public static byte[] Tempo(int bpm)
    {
        bpm = Math.Max(0, Math.Min(250, bpm));
        byte[] data = Cat(Num(1, (uint)bpm), Num(2, 0));
        return Directive("Alexa.Gadget.MusicData", "Tempo", Cat(Num(1, 0), Bytes(2, data)));
    }

    // One viseme per directive: the gadget ignores batches.
    public static byte[] Viseme(string v)
    {
        byte[] mark = Cat(Str(1, v), Str(2, "VISEME"), Num(3, 0));
        return Directive("Alexa.Gadget.SpeechData", "Speechmarks", Bytes(2, mark));
    }
}
