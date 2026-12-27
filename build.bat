@echo off
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
set "SPEECH="
for /r "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Speech" %%F in (System.Speech.dll) do if exist "%%F" set "SPEECH=%%F"
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /utf8output /codepage:65001 /out:GadgetGroove.exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%SPEECH%" Protocol.cs Bluetooth.cs Audio.cs App.cs Pair.cs Window.cs Voice.cs
if errorlevel 1 (echo Build failed. & pause & exit /b 1)
echo Built GadgetGroove.exe
start "" GadgetGroove.exe
