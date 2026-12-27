using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Speech.Synthesis;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

static class Log
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GadgetGroove");
    public static readonly string File_ = Path.Combine(Folder, "GadgetGroove.log");
    static readonly object Gate = new object();

    public static void Write(string s)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(File_, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + s + Environment.NewLine);
            }
        }
        catch (IOException) { }
    }
}

enum Mode { SystemAudio, Spotify, Manual }

partial class Tray : ApplicationContext
{
    const string Key = @"Software\GadgetGroove";
    readonly NotifyIcon icon = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly Gadget gadget = new Gadget();
    readonly AudioMonitor audio = new AudioMonitor();
    readonly Timer timer = new Timer { Interval = 100 };
    readonly SpeechSynthesizer voice = new SpeechSynthesizer();

    Mode mode;
    int swayBpm = 60;
    int sensitivity = 1; // 0 high, 1 medium, 2 low
    string deviceName = "No gadget", track, lastText = "Hello! I'm ready to groove.";
    bool active, manual, userStopped, speaking;
    DateTime above, below, nextSpotify, lastViseme;
    Prompt prompt;

    // Signalled when a second copy is launched.
    readonly EventWaitHandle showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "GadgetGrooveShow");

    public Tray()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Key))
        {
            mode = (Mode)(int)k.GetValue("Mode", 0);
            sensitivity = (int)k.GetValue("Sensitivity", 1);
            swayBpm = Math.Max(1, Math.Min(250, (int)k.GetValue("SwayBpm", 60)));
            ulong saved;
            if (ulong.TryParse((string)k.GetValue("Address", ""), out saved)) gadget.Address = saved;
            deviceName = (string)k.GetValue("Name", deviceName);
        }
        if (gadget.Address == 0)
        {
            var found = Paired.List().Find(d => d.IsGadget);
            if (found != null) Select(found);
        }

        voice.SetOutputToDefaultAudioDevice();
        LoadVoice();
        voice.VisemeReached += OnViseme;
        voice.SpeakCompleted += OnSpoken;

        icon.Icon = SystemIcons.Application;
        icon.ContextMenuStrip = menu;
        icon.Visible = true;
        menu.Opening += (s, e) => { Build(); e.Cancel = false; };
        Build();
        ApplyMode();
        timer.Tick += (s, e) => Tick();
        CreateWindow();
        ShowWindow();
        icon.DoubleClick += (s, e) => ShowWindow();
        timer.Start();
    }

    void Save(string name, object value)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value);
    }

    void Select(Device d)
    {
        deviceName = d.Name;
        gadget.Select(d.Address);
        Save("Address", d.Address.ToString());
        Save("Name", d.Name);
        if (deviceBox != null)
        {
            devices = new List<Device> { d };
            deviceBox.Items.Clear();
            deviceBox.Items.Add(d.Name);
            deviceBox.SelectedIndex = 0;
        }
    }

    static ToolStripMenuItem Item(string text, Action click, bool check = false)
    {
        var i = new ToolStripMenuItem(text) { Checked = check };
        if (click != null) i.Click += (s, e) => click();
        else i.Enabled = false;
        return i;
    }

    string Status()
    {
        if (speaking) return "Talking";
        if (gadget.Dancing) return (gadget.Move ?? "Dancing") + (gadget.Move == "Twerking" ? "" : " (" + gadget.Bpm + " BPM)");
        if (gadget.State == "Asleep") return "Gadget asleep: tap its button";
        if (gadget.Address == 0) return "Pair and select a gadget";
        return gadget.State + ": " + deviceName;
    }

    void Build()
    {
        menu.Items.Clear();
        menu.Items.Add(Item("Open GadgetGroove", ShowWindow));
        menu.Items.Add(Item(Status(), null));
        if (mode == Mode.SystemAudio)
        {
            double db = audio.Rms > 1e-6 ? 20 * Math.Log10(audio.Rms) : -120;
            int bars = (int)Math.Round(Math.Max(0, Math.Min(1, (db + 55) / 49)) * 16);
            menu.Items.Add(Item(audio.Error != null ? "Audio capture error (see log)"
                : "Audio: " + new string('█', bars) + new string('░', 16 - bars) + "  " + audio.Bpm + " BPM", null));
        }
        else if (track != null) menu.Items.Add(Item("Track: " + track.Replace("&", "&&"), null));
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(Item(gadget.Dancing || singing ? "Stop Dancing" : "Dance Now", ToggleDance));
        menu.Items.Add(Item("Twerk", Twerk));
        menu.Items.Add(Item("Sway (" + swayBpm + " BPM)", Sway));
        menu.Items.Add(Item("Dance and Sing", DanceAndSing));
        menu.Items.Add(Item("Mouth Talk (Test)", MouthTest));
        menu.Items.Add(Item("Speak Text...", AskSpeak));
        if (speaking) menu.Items.Add(Item("Stop Speaking", () => voice.SpeakAsyncCancelAll()));
        menu.Items.Add(new ToolStripSeparator());

        var modes = new ToolStripMenuItem("Mode");
        string[] mn = { "System Audio (Any App)", "Spotify Only", "Manual Only" };
        for (int i = 0; i < 3; i++)
        {
            Mode m = (Mode)i;
            modes.DropDownItems.Add(Item(mn[i], () => { mode = m; Save("Mode", (int)m); ApplyMode(); }, mode == m));
        }
        menu.Items.Add(modes);

        var sens = new ToolStripMenuItem("Sensitivity");
        string[] sn = { "High (Quiet Audio)", "Medium (Default)", "Low (Loud Only)" };
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            sens.DropDownItems.Add(Item(sn[i], () => { sensitivity = n; Save("Sensitivity", n); }, sensitivity == n));
        }
        menu.Items.Add(sens);

        var devices = new ToolStripMenuItem("Device");
        foreach (var d in Paired.List())
        {
            var dev = d;
            devices.DropDownItems.Add(Item((d.IsGadget ? "★ " : "") + d.Name.Replace("&", "&&"),
                () => Select(dev), d.Address == gadget.Address));
        }
        if (devices.DropDownItems.Count == 0) devices.DropDownItems.Add(Item("No paired Bluetooth devices", null));
        devices.DropDownItems.Add(new ToolStripSeparator());
        devices.DropDownItems.Add(Item("Pair New Gadget...", () => Paired.ShowPairing(Select)));
        devices.DropDownItems.Add(Item("Reconnect Now", () => gadget.Reconnect()));
        menu.Items.Add(devices);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Open Logs", OpenLogs));
        menu.Items.Add(Item("Quit GadgetGroove", Quit));
    }

    void ApplyMode()
    {
        StopMouth();
        active = manual = userStopped = false;
        track = null;
        gadget.Stop();
        if (mode == Mode.SystemAudio) audio.Start(); else audio.Stop();
    }

    void ToggleDance()
    {
        bool wasSinging = singing;
        StopMouth();
        if (gadget.Dancing || wasSinging) { manual = false; userStopped = true; gadget.Stop(); }
        else { manual = true; userStopped = false; gadget.Dance(mode == Mode.SystemAudio ? audio.Bpm : 128, true); }
    }

    // A chosen move holds off automatic dancing until Stop Dancing or a mode change.
    void Perform(Action move)
    {
        if (speaking) return;
        manual = true;
        userStopped = false;
        move();
    }

    void Tick()
    {
        string tip = "GadgetGroove - " + Status();
        icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        if (showRequest.WaitOne(0)) ShowWindow();
        if (window.Visible) RefreshWindow();
        // Stop singing if the movement ends on its own, such as when the gadget disconnects.
        if (singing && gadget.Dancing) sawDancing = true;
        if (singing && sawDancing && !gadget.Dancing) StopMouth();
        if (speaking || mode == Mode.Manual) return;

        DateTime now = DateTime.UtcNow;
        bool was = active;
        if (mode == Mode.SystemAudio)
        {
            float threshold = new[] { 0.0025f, 0.008f, 0.025f }[sensitivity];
            bool loud = audio.Rms >= threshold;
            if (loud) below = DateTime.MinValue; else above = DateTime.MinValue;
            if (loud && !active)
            {
                if (above == DateTime.MinValue) above = now;
                else if ((now - above).TotalSeconds >= 0.35) active = true;
            }
            if (!loud && active)
            {
                if (below == DateTime.MinValue) below = now;
                else if ((now - below).TotalSeconds >= 2) active = false;
            }
        }
        else if (now >= nextSpotify)
        {
            nextSpotify = now.AddSeconds(2);
            track = SpotifyTrack();
            active = track != null;
        }

        if (was && !active) { userStopped = false; if (!manual) gadget.Stop(); }
        if (active && !manual && !userStopped)
        {
            int bpm = mode == Mode.SystemAudio ? audio.Bpm : 128;
            if (gadget.Dancing) gadget.UpdateTempo(bpm);
            else if (gadget.State != "Connecting" && now >= nextDance)
            {
                nextDance = now.AddSeconds(2);
                gadget.Dance(bpm, false);
            }
        }
    }

    DateTime nextDance;

    // While playing, Spotify's window title is "Artist - Song"; when paused it starts with "Spotify".
    static string SpotifyTrack()
    {
        string title = null;
        foreach (var p in Process.GetProcessesByName("Spotify"))
        {
            using (p)
            {
                string t = p.MainWindowTitle;
                if (t.Length > 0 && !t.StartsWith("Spotify")) title = t;
            }
        }
        return title;
    }

    Timer mouth;
    bool singing, sawDancing;

    // BeginTalk stops any movement, so the sway has to start after it.
    void DanceAndSing()
    {
        if (speaking) return;
        StartMouth(true);
        Perform(() => gadget.Sway(swayBpm));
    }

    void MouthTest() { StartMouth(false); }

    // Runs the mouth test once, or over and over until StopMouth.
    void StartMouth(bool repeat)
    {
        StopMouth();
        gadget.BeginTalk();
        string[] shapes = "a sil o sil a u sil o a sil e sil o a u sil".Split(' ');
        int next = 0;
        singing = repeat;
        sawDancing = false;
        mouth = new Timer { Interval = 180 };
        mouth.Tick += (s, e) =>
        {
            if (next == shapes.Length && !repeat) StopMouth();
            else gadget.Viseme(shapes[next++ % shapes.Length]);
        };
        mouth.Start();
    }

    void StopMouth()
    {
        if (mouth == null) return;
        mouth.Dispose();
        mouth = null;
        singing = false;
        gadget.EndTalk();
    }

    void Twerk() { StopMouth(); Perform(gadget.Twerk); }
    void Sway() { StopMouth(); Perform(() => gadget.Sway(swayBpm)); }

    void AskSpeak()
    {
        using (var f = new Form { Text = "Speak Text", ClientSize = new Size(380, 80), TopMost = true,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen })
        {
            var box = new TextBox { Text = lastText, Left = 10, Top = 12, Width = 360 };
            var ok = new Button { Text = "Speak", Left = 210, Top = 44, DialogResult = DialogResult.OK };
            var no = new Button { Text = "Cancel", Left = 295, Top = 44, DialogResult = DialogResult.Cancel };
            f.Controls.AddRange(new Control[] { box, ok, no });
            f.AcceptButton = ok;
            f.CancelButton = no;
            if (f.ShowDialog() != DialogResult.OK) return;
            Speak(box.Text);
        }
    }

    void Speak(string text)
    {
        if (text.Trim().Length == 0) return;
        lastText = text.Trim();
        speakBox.Text = lastText;
        voice.SpeakAsyncCancelAll();
        StopMouth();
        speaking = true;
        manual = false;
        gadget.BeginTalk();
        voice.Rate = speed;
        prompt = voice.SpeakSsmlAsync(Ssml(lastText));
    }

    // Windows' 22 SAPI viseme ids mapped to the gadget's mouth shapes
    static readonly string[] Shapes = {
        "sil", "a", "a", "o", "e", "r", "i", "u", "o", "a", "o",
        "a", "k", "r", "t", "s", "s", "t", "f", "t", "k", "p" };
    string lastShape;

    void OnViseme(object sender, VisemeReachedEventArgs e)
    {
        if (!speaking || e.Viseme >= Shapes.Length) return;
        string v = Shapes[e.Viseme];
        // Limit the rate so the gadget's motor can keep up.
        if (v == lastShape || (v != "sil" && (DateTime.UtcNow - lastViseme).TotalMilliseconds < 110)) return;
        lastShape = v;
        lastViseme = DateTime.UtcNow;
        gadget.Viseme(v);
    }

    void OnSpoken(object sender, SpeakCompletedEventArgs e)
    {
        if (e.Prompt != prompt) return; // replaced by newer text
        gadget.EndTalk();
        var t = new Timer { Interval = 400 };
        t.Tick += (s, a) =>
        {
            t.Dispose();
            if (e.Prompt != prompt) return;
            speaking = active = userStopped = false;
            nextSpotify = DateTime.MinValue;
        };
        t.Start();
    }

    void Quit()
    {
        timer.Stop();
        StopMouth();
        voice.SpeakAsyncCancelAll();
        audio.Stop();
        gadget.Shutdown();
        icon.Visible = false;
        ExitThread();
    }

    [STAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "GadgetGroove", out first))
        {
            if (!first) { using (var e = new EventWaitHandle(false, EventResetMode.AutoReset, "GadgetGrooveShow")) e.Set(); return; }
            Application.EnableVisualStyles();
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Fatal: " + e.ExceptionObject);
            Log.Write("=== GadgetGroove for Windows starting ===");
            Application.Run(new Tray());
        }
    }
}
