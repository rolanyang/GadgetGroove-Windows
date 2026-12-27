// Voice, speed and pitch choices for Speak Text.
using System;
using System.Collections.Generic;
using System.Security;
using System.Speech.Synthesis;
using Microsoft.Win32;

partial class Tray
{
    static readonly string[] PitchNames = { "Very low (cyborg)", "Low", "Normal", "High", "Very high" };
    static readonly string[] PitchValues = { "x-low", "low", "medium", "high", "x-high" };

    readonly List<VoiceInfo> voices = new List<VoiceInfo>();
    string voiceName;
    int speed = -3, pitch = 0; // the cyborg defaults

    void LoadVoice()
    {
        foreach (var v in voice.GetInstalledVoices())
            if (v.Enabled) voices.Add(v.VoiceInfo);
        using (var k = Registry.CurrentUser.CreateSubKey(Key))
        {
            voiceName = (string)k.GetValue("Voice", "");
            speed = Math.Max(-10, Math.Min(10, (int)k.GetValue("Speed", -3)));
            pitch = Math.Max(0, Math.Min(4, (int)k.GetValue("Pitch", 0)));
        }
        if (voices.Exists(v => v.Name == voiceName) || voices.Count == 0) return;
        var male = voices.Find(v => v.Gender == VoiceGender.Male);
        voiceName = (male ?? voices[0]).Name;
    }

    string Ssml(string text)
    {
        var info = voices.Find(v => v.Name == voiceName);
        string lang = info == null ? "en-US" : info.Culture.Name;
        // The cyborg setting also flattens the intonation.
        string body = "<prosody pitch='" + PitchValues[pitch] + "'" + (pitch == 0 ? " range='x-low'" : "") + ">" +
            SecurityElement.Escape(text) + "</prosody>";
        if (info != null) body = "<voice name='" + SecurityElement.Escape(info.Name) + "'>" + body + "</voice>";
        return "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='" + lang + "'>" + body + "</speak>";
    }
}
