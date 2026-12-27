// Main window. Mirrors the tray menu; closing it leaves the app running in the tray.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

partial class Tray
{
    Form window;
    Label statusLabel, audioLabel;
    ProgressBar meter;
    Button danceButton, stopSpeakButton;
    TextBox speakBox;
    ComboBox modeBox, sensitivityBox, deviceBox;
    List<Device> devices = new List<Device>();
    bool hinted;

    T Add<T>(T c, string text, int x, int y, int w, int h = 26) where T : Control
    {
        c.Text = text;
        c.SetBounds(x, y, w, h);
        window.Controls.Add(c);
        return c;
    }

    Button AddButton(string text, int x, int y, int w, Action click)
    {
        var b = Add(new Button(), text, x, y, w, 30);
        b.Click += (s, e) => click();
        return b;
    }

    ComboBox AddCombo(string label, int y, int w, string[] items)
    {
        Add(new Label(), label, 12, y + 4, 80, 20);
        var c = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, "", 96, y, w);
        c.Items.AddRange(items);
        return c;
    }

    void CreateWindow()
    {
        window = new Form { Text = "GadgetGroove", ClientSize = new Size(440, 534),
            FormBorderStyle = FormBorderStyle.FixedSingle, MaximizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, Icon = icon.Icon };

        statusLabel = Add(new Label { Font = new Font("Segoe UI", 12, FontStyle.Bold), AutoEllipsis = true }, "", 12, 12, 416);
        audioLabel = Add(new Label { AutoEllipsis = true }, "", 12, 44, 416, 20);
        meter = Add(new ProgressBar { Maximum = 100 }, "", 12, 66, 416, 14);

        danceButton = AddButton("Dance Now", 12, 92, 204, ToggleDance);
        AddButton("Mouth Talk (Test)", 224, 92, 204, MouthTest);
        AddButton("Twerk", 12, 130, 204, Twerk);
        AddButton("Sway", 224, 130, 112, Sway);
        var tempo = Add(new NumericUpDown { Minimum = 1, Maximum = 250, Value = swayBpm }, "", 342, 135, 52);
        tempo.Text = swayBpm.ToString();
        tempo.ValueChanged += (s, e) =>
        {
            swayBpm = (int)tempo.Value;
            Save("SwayBpm", swayBpm);
            gadget.SwayTempo(swayBpm);
        };
        Add(new Label(), "BPM", 398, 137, 32, 20);
        AddButton("Dance and Sing", 12, 168, 416, DanceAndSing);

        speakBox = Add(new TextBox(), lastText, 12, 212, 416);
        var speak = AddButton("Speak", 224, 242, 100, () => Speak(speakBox.Text));
        stopSpeakButton = AddButton("Stop Speaking", 328, 242, 100, () => voice.SpeakAsyncCancelAll());
        window.AcceptButton = speak;

        var voiceBox = AddCombo("Voice", 288, 332, new string[0]);
        foreach (var v in voices) voiceBox.Items.Add(v.Name);
        voiceBox.SelectedIndex = voices.FindIndex(v => v.Name == voiceName);
        voiceBox.SelectionChangeCommitted += (s, e) =>
        {
            voiceName = voices[voiceBox.SelectedIndex].Name;
            Save("Voice", voiceName);
        };
        Add(new Label(), "Speed", 12, 326, 80, 20);
        var speedBox = Add(new NumericUpDown { Minimum = -10, Maximum = 10, Value = speed }, "", 96, 322, 60);
        speedBox.Text = speed.ToString();
        speedBox.ValueChanged += (s, e) => { speed = (int)speedBox.Value; Save("Speed", speed); };
        Add(new Label(), "-10 slowest, 10 fastest", 164, 326, 260, 20);
        var pitchBox = AddCombo("Pitch", 356, 332, PitchNames);
        pitchBox.SelectedIndex = pitch;
        pitchBox.SelectionChangeCommitted += (s, e) => { pitch = pitchBox.SelectedIndex; Save("Pitch", pitch); };

        modeBox = AddCombo("Mode", 390, 332, new[] { "System Audio (Any App)", "Spotify Only", "Manual Only" });
        modeBox.SelectionChangeCommitted += (s, e) =>
        {
            mode = (Mode)modeBox.SelectedIndex;
            Save("Mode", (int)mode);
            ApplyMode();
        };
        sensitivityBox = AddCombo("Sensitivity", 424, 332, new[] { "High (Quiet Audio)", "Medium (Default)", "Low (Loud Only)" });
        sensitivityBox.SelectionChangeCommitted += (s, e) =>
        {
            sensitivity = sensitivityBox.SelectedIndex;
            Save("Sensitivity", sensitivity);
        };
        deviceBox = AddCombo("Gadget", 458, 332, new string[0]);
        deviceBox.DropDown += (s, e) => FillDevices();
        deviceBox.SelectionChangeCommitted += (s, e) => Select(devices[deviceBox.SelectedIndex]);

        AddButton("Pair New...", 96, 494, 108, () => Paired.ShowPairing(Select));
        AddButton("Reconnect", 208, 494, 108, () => gadget.Reconnect());
        AddButton("Open Logs", 320, 494, 108, OpenLogs);

        window.FormClosing += (s, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            window.Hide();
            if (!hinted) icon.ShowBalloonTip(3000, "GadgetGroove is still running", "Double-click the tray icon to reopen it.", ToolTipIcon.Info);
            hinted = true;
        };
        FillDevices();
        RefreshWindow();
    }

    void FillDevices()
    {
        devices = Paired.List();
        // A gadget that connected without pairing is not in the Windows list.
        if (gadget.Address != 0 && !devices.Exists(d => d.Address == gadget.Address))
            devices.Insert(0, new Device { Name = deviceName, Address = gadget.Address, IsGadget = true });
        deviceBox.Items.Clear();
        foreach (var d in devices) deviceBox.Items.Add(d.Name);
        deviceBox.SelectedIndex = devices.FindIndex(d => d.Address == gadget.Address);
    }

    void ShowWindow()
    {
        window.Show();
        window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    void RefreshWindow()
    {
        statusLabel.Text = Status().Replace("&", "&&");
        bool listening = mode == Mode.SystemAudio;
        double db = audio.Rms > 1e-6 ? 20 * Math.Log10(audio.Rms) : -120;
        meter.Visible = listening;
        meter.Value = (int)(100 * Math.Max(0, Math.Min(1, (db + 55) / 49)));
        audioLabel.Text = listening
            ? (audio.Error != null ? "Audio capture error (see log)" : "Listening to PC audio: " + audio.Bpm + " BPM")
            : track != null ? "Track: " + track.Replace("&", "&&") : "";
        danceButton.Text = gadget.Dancing || singing ? "Stop Dancing" : "Dance Now";
        stopSpeakButton.Enabled = speaking;
        if (!modeBox.DroppedDown) modeBox.SelectedIndex = (int)mode;
        if (!sensitivityBox.DroppedDown) sensitivityBox.SelectedIndex = sensitivity;
    }

    void OpenLogs()
    {
        Log.Write("Log opened");
        Process.Start("notepad.exe", "\"" + Log.File_ + "\"");
    }
}
