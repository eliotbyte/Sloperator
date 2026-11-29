using System.Diagnostics;
using System.Runtime.InteropServices;
using Sloperator.Core.Media;

namespace Sloperator.Platform.Linux;

/// <summary>
/// Sound through the desktop's sound server: samples piped as 32-bit floats to its player
/// (pw-cat for PipeWire, which Kubuntu and most others run; pacat for PulseAudio; aplay for bare
/// ALSA). Pause stops the player process where it stands (SIGSTOP), so nothing queued is lost.
/// </summary>
internal sealed class LinuxAudioOutput : IAudioOutput
{
    private readonly object _gate = new();
    private Process? _player;
    private Thread? _feeder;
    private volatile bool _stop;
    private long _framesWritten;
    private int _rate = 48_000;
    private bool _paused;
    private readonly Stopwatch _clock = new();

    /// <summary>The first player found, or null where there is none.</summary>
    internal static string? Player => new[] { "pw-cat", "pacat", "aplay" }.FirstOrDefault(OnPath);

    private static bool OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, exe)));

    public void Play(IAudioReader source)
    {
        Stop();
        var player = Player ?? throw new InvalidOperationException("No sound player found (pw-cat, pacat or aplay).");
        var psi = new ProcessStartInfo(player) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        var rate = source.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var channels = source.Channels.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string[] args = player switch
        {
            "pw-cat" => ["--playback", "--format", "f32", "--rate", rate, "--channels", channels, "-"],
            "pacat" => ["--playback", "--format=float32le", "--rate=" + rate, "--channels=" + channels],
            _ => ["-q", "-t", "raw", "-f", "FLOAT_LE", "-r", rate, "-c", channels],
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        var process = Process.Start(psi) ?? throw new InvalidOperationException(player + " didn't start.");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        lock (_gate)
        {
            _player = process;
            _stop = false;
            _paused = false;
            _framesWritten = 0;
            _rate = source.SampleRate;
            _clock.Restart();
        }
        _feeder = new Thread(() => Feed(source, process)) { IsBackground = true, Name = "Sloperator sound" };
        _feeder.Start();
    }

    private void Feed(IAudioReader source, Process process)
    {
        var samples = new float[source.Channels * 2048];
        var bytes = new byte[samples.Length * 4];
        try
        {
            using (source)
            {
                var stdin = process.StandardInput.BaseStream;
                while (!_stop)
                {
                    var read = source.Read(samples, 0, samples.Length);
                    if (read <= 0)
                        break;
                    MemoryMarshal.AsBytes(samples.AsSpan(0, read)).CopyTo(bytes);
                    stdin.Write(bytes, 0, read * 4);
                    Interlocked.Add(ref _framesWritten, read / Math.Max(1, source.Channels));
                }
                stdin.Close();
            }
            process.WaitForExit();
        }
        catch (IOException) { }
        catch (InvalidOperationException) { }
        lock (_gate)
            _ended = !_stop;
    }

    private bool _ended;

    public void Pause()
    {
        lock (_gate)
        {
            if (_player is { HasExited: false } p && !_paused)
            {
                Libc.Kill(p.Id, Libc.SIGSTOP);
                _paused = true;
                _clock.Stop();
            }
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_player is { HasExited: false } p && _paused)
            {
                Libc.Kill(p.Id, Libc.SIGCONT);
                _paused = false;
                _clock.Start();
            }
        }
    }

    /// <summary>The time the player has had, at most what was written: the player's buffer is filled ahead of what is heard.</summary>
    public TimeSpan Played
    {
        get
        {
            var written = TimeSpan.FromSeconds((double)Interlocked.Read(ref _framesWritten) / Math.Max(1, _rate));
            return _clock.Elapsed < written ? _clock.Elapsed : written;
        }
    }

    public bool Ended
    {
        get
        {
            lock (_gate)
                return _ended;
        }
    }

    private void Stop()
    {
        _stop = true;
        lock (_gate)
        {
            if (_player is { } p)
            {
                try
                {
                    if (_paused)
                        Libc.Kill(p.Id, Libc.SIGCONT);
                    if (!p.HasExited)
                        p.Kill();
                }
                catch (InvalidOperationException) { }
                p.Dispose();
            }
            _player = null;
            _ended = false;
        }
        _feeder?.Join(1000);
        _feeder = null;
    }

    public void Dispose() => Stop();
}
