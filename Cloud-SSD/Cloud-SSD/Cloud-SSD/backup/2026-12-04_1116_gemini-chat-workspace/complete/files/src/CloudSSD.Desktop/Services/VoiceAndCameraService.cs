using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CloudSSD.Desktop.Services;

/// <summary>
/// Native Windows microphone WAV recording (winmm.dll mciSendStringW) and read-aloud TTS (SAPI.SpVoice)
/// plus Windows Camera / WIA snapshot helper — zero external NuGet packages required.
/// </summary>
public sealed class VoiceAndCameraService : IDisposable
{
    private string? _activeWavPath;
    private bool _recording;

    public bool IsRecording => _recording;

    public bool StartRecording(out string error)
    {
        error = "";
        if (_recording) return true;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "cloudssd-voice");
            Directory.CreateDirectory(dir);
            _activeWavPath = Path.Combine(dir, $"voice_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.wav");

            SendMci("close recsound");
            var openRc = SendMci("open new Type waveaudio Alias recsound");
            if (openRc != 0)
            {
                error = $"Could not open Windows microphone (MCI error {openRc}). Check microphone permissions.";
                return false;
            }
            var recRc = SendMci("record recsound");
            if (recRc != 0)
            {
                SendMci("close recsound");
                error = $"Could not start recording (MCI error {recRc}).";
                return false;
            }
            _recording = true;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public string? StopRecording()
    {
        if (!_recording || _activeWavPath == null) return null;
        _recording = false;
        try
        {
            SendMci("stop recsound");
            SendMci($"save recsound \"{_activeWavPath}\"");
            SendMci("close recsound");
            return File.Exists(_activeWavPath) && new FileInfo(_activeWavPath).Length > 44 ? _activeWavPath : null;
        }
        catch
        {
            return null;
        }
    }

    public static void SpeakAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _ = Task.Run(() =>
        {
            try
            {
                var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (sapiType == null) return;
                dynamic voice = Activator.CreateInstance(sapiType)!;
                voice.Speak(text.Length > 1500 ? text[..1500] : text, 1); // SVSFlagsAsync = 1
            }
            catch { }
        });
    }

    /// <summary>
    /// Attempts Windows WIA camera acquisition (or opens Windows Camera app if no WIA scanner/cam dialog exists).
    /// Returns captured image file path, or null + message if unavailable.
    /// </summary>
    public static (string? FilePath, string Message) TryCaptureFromCamera()
    {
        try
        {
            var wiaType = Type.GetTypeFromProgID("WIA.CommonDialog");
            if (wiaType != null)
            {
                dynamic dlg = Activator.CreateInstance(wiaType)!;
                dynamic? img = dlg.ShowAcquireImage();
                if (img != null)
                {
                    var dir = Path.Combine(Path.GetTempPath(), "cloudssd-cam");
                    Directory.CreateDirectory(dir);
                    var outPath = Path.Combine(dir, $"cam_{DateTime.UtcNow:yyyyMMdd_HHmmss}.jpg");
                    img.SaveFile(outPath);
                    if (File.Exists(outPath)) return (outPath, "Captured photo from Windows camera.");
                }
            }
        }
        catch (COMException)
        {
            // No WIA camera device or user cancelled: offer Windows Camera app so user can take a photo & attach.
        }
        catch { }

        try
        {
            Process.Start(new ProcessStartInfo("microsoft.windows.camera:") { UseShellExecute = true });
            return (null, "Opened Windows Camera app — capture a photo and pick it from Photos/Camera Roll.");
        }
        catch
        {
            return (null, "No camera device detected on this PC. Use Photos or Upload File instead.");
        }
    }

    private static int SendMci(string command) => mciSendStringW(command, null, 0, IntPtr.Zero);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendStringW(string lpszCommand, StringBuilder? lpszReturnString, int cchReturn, IntPtr hwndCallback);

    public void Dispose()
    {
        if (_recording) StopRecording();
        SendMci("close recsound");
    }
}
