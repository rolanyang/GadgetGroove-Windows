GadgetGroove for Windows (port of github.com/hoffmabc/gadget-groove, MIT)

SETUP
1. Extract the whole zip to a folder.
2. Double-click build.bat. It uses the C# compiler included with Windows, then starts the app.
3. Hold the gadget's button until it is in pairing mode. In the tray menu (it may be under
   the ^ arrow) choose Device > Pair New Gadget..., click Scan, select it, click Pair.
4. Try Dance Now. Closing the window keeps the app in the tray; double-click the icon to reopen. A paired gadget may show "Not connected" in Windows Settings; that is
   fine, because the app opens its own connection.

DIFFERENCES FROM THE MAC APP
- "Apple Music & Spotify" is now "Spotify Only". For Apple Music use System Audio.
  Track BPM metadata is not read.
- Speak Text uses the Windows voice and its mouth-shape timing.
- Generic tray icon, no animation, no keyboard shortcuts.
- Device stars are based on the name only.

TROUBLESHOOTING
- Asleep / won't connect: tap the gadget's button, then Device > Reconnect Now.
  Disconnect it from phones or Echo devices first.
- Log: %LOCALAPPDATA%\GadgetGroove\GadgetGroove.log (tray menu > Open Logs).
