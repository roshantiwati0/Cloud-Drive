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
            // Windows records at 11 kHz, 8 bit unless told otherwise: fine for a beep, too rough for speech to be
            // written down correctly. 16 kHz, 16 bit, one channel is what speech recognition expects. Some sound
            // drivers refuse the settings in one go, so they are also tried one at a time; if all are refused the
            // recording still happens at the default quality.
            if (SendMci("set recsound bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2") != 0)
            {
                SendMci("set recsound channels 1");
                SendMci("set recsound samplespersec 16000");
                SendMci("set recsound bitspersample 16");
                SendMci("set recsound alignment 2");
                SendMci("set recsound bytespersec 32000");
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
                // One voice for the whole app, kept alive: the old code made a new one per call, started speaking
                // "in the background" and let go of it at once, so Windows could cut the speech off mid-sentence.
                // A new text stops the one being spoken (flag 2) instead of talking over it.
                lock (VoiceGate)
                {
                    if (_sapiVoice == null)
                    {
                        var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                        if (sapiType == null) return;
                        _sapiVoice = Activator.CreateInstance(sapiType);
                    }
                    dynamic voice = _sapiVoice!;
                    var spoken = ForSpeech(text);
                    voice.Speak(spoken.Length > 1500 ? spoken[..1500] : spoken, 1 | 2); // SVSFlagsAsync | SVSFPurgeBeforeSpeak
                }
            }
            catch { }
        });
    }

    private static readonly object VoiceGate = new();
    private static object? _sapiVoice;

    /// <summary>Stops whatever is being read aloud.</summary>
    public static void StopSpeaking()
    {
        try
        {
            lock (VoiceGate)
            {
                if (_sapiVoice == null) return;
                dynamic voice = _sapiVoice;
                voice.Speak("", 1 | 2);
            }
        }
        catch { }
    }

    /// <summary>An answer as it should be said: without the formatting marks and web addresses that are for the eye.</summary>
    public static string ForSpeech(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("```", StringComparison.Ordinal)) continue;
            line = line.TrimStart('#', '>', ' ');
            if (line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("- ", StringComparison.Ordinal)) line = line[2..];
            line = line.Replace("**", "").Replace("`", "").Replace("*", "");
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !w.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !w.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
            var clean = string.Join(' ', words);
            if (clean.Length > 0) sb.Append(clean).Append(". ");
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Attempts Windows WIA camera acquisition (or opens Windows Camera app if no WIA scanner/cam dialog exists).
    /// Returns captured image file path, or null + message if unavailable.
    /// </summary>
    public static (string? FilePath, string Message, bool CameraAppOpened) TryCaptureFromCamera()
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
                    if (File.Exists(outPath)) return (outPath, "Captured photo from Windows camera.", false);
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
            return (null, "Windows Camera is open. Take a photo: it is attached here by itself.", true);
        }
        catch
        {
            return (null, "No camera device detected on this PC. Use Photos or Upload File instead.", false);
        }
    }

    /// <summary>The folder the Windows Camera app saves photos to.</summary>
    public static string CameraRollFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Camera Roll");

    private FileSystemWatcher? _cameraWatcher;
    private Timer? _cameraWatchEnd;

    /// <summary>
    /// After the Windows Camera app is opened: waits (a few minutes at most) for the next photo it saves and hands
    /// its path over, so "Camera" ends with a photo attached instead of with "now go and find the file yourself".
    /// A laptop's built-in camera is not a device the old scanner-style capture can use, so this is the path that
    /// actually runs on today's PCs.
    /// </summary>
    public bool WatchForNextCameraPhoto(Action<string> onPhoto, TimeSpan? giveUpAfter = null, string? folder = null)
    {
        StopCameraWatch();
        folder ??= CameraRollFolder;
        try
        {
            Directory.CreateDirectory(folder);
            var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName };
            var taken = 0;
            watcher.Created += (_, e) =>
            {
                var ext = Path.GetExtension(e.FullPath).ToLowerInvariant();
                if (ext is not (".jpg" or ".jpeg" or ".png")) return;
                if (Interlocked.Exchange(ref taken, 1) == 1) return;
                _ = Task.Run(async () =>
                {
                    // The app is still writing the file when the folder reports it: wait until it can be read.
                    for (var i = 0; i < 20; i++)
                    {
                        try
                        {
                            using var probe = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            if (probe.Length > 0) break;
                        }
                        catch (IOException) { }
                        await Task.Delay(300);
                    }
                    StopCameraWatch();
                    onPhoto(e.FullPath);
                });
            };
            watcher.EnableRaisingEvents = true;
            _cameraWatcher = watcher;
            _cameraWatchEnd = new Timer(_ => StopCameraWatch(), null, giveUpAfter ?? TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public void StopCameraWatch()
    {
        Interlocked.Exchange(ref _cameraWatcher, null)?.Dispose();
        Interlocked.Exchange(ref _cameraWatchEnd, null)?.Dispose();
    }

    private static int SendMci(string command) => mciSendStringW(command, null, 0, IntPtr.Zero);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendStringW(string lpszCommand, StringBuilder? lpszReturnString, int cchReturn, IntPtr hwndCallback);

    public void Dispose()
    {
        if (_recording) StopRecording();
        SendMci("close recsound");
        StopCameraWatch();
    }
}
