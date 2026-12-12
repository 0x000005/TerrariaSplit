using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Audio;

internal static class Program
{
    private static readonly List<string> passed = [];
    private static string workspace = string.Empty;
    private static string root = string.Empty;
    private static string tools = string.Empty;
    private static string capture = string.Empty;
    private static readonly List<object> measurements = [];

    private static async Task<int> Main()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Run this suite on Linux.");
        workspace = FindWorkspace();
        root = Path.Combine(workspace, "test", "Temp", "LinuxAudio", Guid.NewGuid().ToString("N"));
        tools = Path.Combine(workspace, "test", "Temp", "LinuxAudio", "debian", "root");
        Directory.CreateDirectory(root);
        string runtime = Path.Combine("/tmp", "terrariasplit-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        File.SetUnixFileMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Process? server = null;
        Task<string>? serverError = null;
        try
        {
            ConfigureIsolatedEnvironment(runtime);
            server = StartServer(runtime);
            serverError = server.StandardError.ReadToEndAsync();
            await WaitUntilAsync(() => File.Exists(Path.Combine(runtime, "native")) || server.HasExited, "private PulseAudio socket");
            if (server.HasExited) throw new InvalidOperationException(await serverError);
            string sinks = await RunAsync(Path.Combine(tools, "usr", "bin", "pactl"), ["list", "short", "sinks"]);
            Assert(sinks.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1 && sinks.Contains("module-null-sink.c"),
                "private server exposes exactly one null sink; no hardware module is loaded");
            await TestSpeechAsync();
            await TestSoundsAsync();
            WriteReport("passed", null);
            Console.WriteLine($"PASS: {passed.Count} isolated Linux audio assertions; real espeak-ng/libsndfile/paplay; no physical output.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            WriteReport("failed", exception.ToString());
            return 1;
        }
        finally
        {
            if (server is not null)
            {
                if (!server.HasExited) server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync();
                if (serverError is not null) await File.WriteAllTextAsync(Path.Combine(root, "pulse-server.log"), await serverError);
                server.Dispose();
            }
            Directory.Delete(runtime, recursive: true);
        }
    }

    private static void ConfigureIsolatedEnvironment(string runtime)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux audio requires Linux.");
        string wrappers = Path.Combine(root, "bin");
        Directory.CreateDirectory(wrappers);
        // The production services resolve PATH themselves. These transparent adapters only
        // capture calls and redirect speech to a file; real CLI binaries do all audio work.
        File.WriteAllText(Path.Combine(wrappers, "espeak-ng"), """
            #!/bin/sh
            set -eu
            if [ "${1-}" = '--voices' ]; then exec /usr/bin/espeak-ng "$@"; fi
            printf '%s\n' "$$" > "$TERRARIA_SPLIT_AUDIO_CAPTURE.pid"
            printf '%s\n' "$@" > "$TERRARIA_SPLIT_AUDIO_CAPTURE.args"
            exec /usr/bin/espeak-ng -w "$TERRARIA_SPLIT_AUDIO_CAPTURE.wav" "$@"
            """ + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(wrappers, "paplay"), """
            #!/bin/sh
            set -eu
            printf '%s\n' "$$" > "$TERRARIA_SPLIT_AUDIO_CAPTURE.pid"
            printf '%s\n' "$@" > "$TERRARIA_SPLIT_AUDIO_CAPTURE.args"
            exec "$TERRARIA_SPLIT_TEST_PAPLAY" "$@"
            """ + "\n", new UTF8Encoding(false));
        foreach (string file in Directory.GetFiles(wrappers))
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("PATH", wrappers + ":/usr/bin:/bin");
        Environment.SetEnvironmentVariable("TERRARIA_SPLIT_TEST_PAPLAY", Path.Combine(tools, "usr", "bin", "paplay"));
        Environment.SetEnvironmentVariable("PULSE_SERVER", "unix:" + Path.Combine(runtime, "native"));
        Environment.SetEnvironmentVariable("PULSE_SINK", "terrariasplit_test");
        Environment.SetEnvironmentVariable("PULSE_RUNTIME_PATH", runtime);
        Environment.SetEnvironmentVariable("PULSE_STATE_PATH", runtime);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtime);
        string modules = Path.Combine(tools, "usr", "lib", "pulse-17.0+dfsg1", "modules");
        Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", string.Join(':',
            Path.Combine(tools, "usr", "lib", "x86_64-linux-gnu"),
            Path.Combine(tools, "usr", "lib", "x86_64-linux-gnu", "pulseaudio"), modules));
    }

    private static Process StartServer(string runtime) => Start(
        Path.Combine(tools, "usr", "bin", "pulseaudio"),
        ["-n", "--daemonize=no", "--use-pid-file=no", "--disable-shm", "--exit-idle-time=-1", "--log-target=stderr",
            "--dl-search-path=" + Path.Combine(tools, "usr", "lib", "pulse-17.0+dfsg1", "modules"),
            "-L", "module-null-sink sink_name=terrariasplit_test rate=44100 channels=1",
            "-L", "module-native-protocol-unix socket=" + Path.Combine(runtime, "native") + " auth-anonymous=1"]);

    private static async Task TestSpeechAsync()
    {
        using var speech = new LinuxRaceSpeechEngine();
        Assert(speech.Availability.CanSpeak, "production speech availability resolves the real espeak-ng adapter");
        IReadOnlyList<LinuxRaceVoiceOption> voices = await speech.GetInstalledVoicesAsync();
        LinuxRaceVoiceOption english = voices.First(voice => voice.CultureName.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        LinuxRaceVoiceOption chinese = voices.First(voice => voice.CultureName is "cmn" or "zh" or "zh-cmn");
        Assert(voices.Select(voice => voice.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == voices.Count,
            "real voice enumeration has unique selectable backend names");
        Assert(!string.IsNullOrWhiteSpace(english.DisplayName) && !string.IsNullOrWhiteSpace(chinese.DisplayName),
            $"English and Mandarin voices enumerate: {english.Name} ({english.CultureName}); {chinese.Name} ({chinese.CultureName})");
        var settings = new RaceVoiceSettings { VoiceName = english.Name, SpeedPercent = 100, Volume = 100 };
        SetCapture("preview-en");
        await speech.PreviewAsync(settings, isChinese: false);
        AudioInfo en = ReadAudio(capture + ".wav");
        Assert(en.Frames > 1000 && en.Rms > 10, "production English preview genuinely synthesizes non-silent WAV");
        settings.VoiceName = chinese.Name;
        SetCapture("preview-zh");
        await speech.PreviewAsync(settings, isChinese: true);
        AudioInfo zh = ReadAudio(capture + ".wav");
        Assert(zh.Frames > 1000 && zh.Rms > 10, "production Chinese preview genuinely synthesizes non-silent WAV");
        Assert(Arguments().Contains(chinese.Name), "selected Mandarin backend voice is passed to espeak-ng");

        const string text = "Player completed the Moon Lord split. The final time is one hour, one minute and two seconds. " +
            "The next player has entered the world and is ready to start the race.";
        settings.VoiceName = english.Name;
        settings.SpeedPercent = 50;
        SetCapture("speed-50");
        await speech.SpeakAsync(text, settings);
        AudioInfo slow = ReadAudio(capture + ".wav");
        Assert(ArgumentValue("-s") == "88", "50 percent speed maps to 88 words per minute");
        settings.SpeedPercent = 200;
        SetCapture("speed-200");
        await speech.SpeakAsync(text, settings);
        AudioInfo fast = ReadAudio(capture + ".wav");
        Assert(ArgumentValue("-s") == "350" && slow.DurationSeconds > fast.DurationSeconds * 2.5,
            "200 percent speed maps to 350 words per minute and substantially shortens synthesized speech");
        settings.SpeedPercent = 100;
        SetCapture("volume-100");
        await speech.SpeakAsync(text, settings);
        AudioInfo loud = ReadAudio(capture + ".wav");
        settings.Volume = 25;
        SetCapture("volume-25");
        await speech.SpeakAsync(text, settings);
        AudioInfo quiet = ReadAudio(capture + ".wav");
        Assert(ArgumentValue("-a") == "25" && loud.Rms > quiet.Rms * 2.5,
            "25 percent volume reduces the RMS amplitude of actual synthesized samples");
        measurements.Add(new { speech = new { english, chinese, slow, fast, loud, quiet } });

        settings.SpeedPercent = 1;
        settings.Volume = 200;
        SetCapture("clamped-settings");
        await speech.SpeakAsync("Clamp test.", settings);
        Assert(ArgumentValue("-s") == "88" && ArgumentValue("-a") == "100", "speech speed and volume clamp to supported bounds");
        settings.Volume = 0;
        SetCapture("muted");
        await speech.SpeakAsync(text, settings);
        Assert(!File.Exists(capture + ".pid"), "zero volume starts no synthesis process");
        settings.Volume = 100;
        SetCapture("blank");
        await speech.SpeakAsync("  ", settings);
        Assert(!File.Exists(capture + ".pid"), "blank text starts no synthesis process");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            await ExpectCanceledAsync(speech.SpeakAsync(text, settings, canceled.Token), "pre-canceled speech is canceled");
        }
        string longText = string.Concat(Enumerable.Repeat(text, 20000));
        using (var cancel = new CancellationTokenSource())
        {
            SetCapture("speech-cancel");
            Task pending = speech.SpeakAsync(longText, settings, cancel.Token);
            int pid = await WaitForRealBackendAsync("espeak-ng", pending);
            cancel.Cancel();
            await ExpectCanceledAsync(pending, "speech token cancellation interrupts actual running espeak-ng");
            await AssertExitedAsync(pid, "canceled espeak-ng is reaped");
        }
        SetCapture("speech-stop");
        Task stopping = speech.SpeakAsync(longText, settings);
        int stoppedPid = await WaitForRealBackendAsync("espeak-ng", stopping);
        speech.StopAll();
        await ExpectCanceledAsync(stopping, "speech StopAll interrupts actual running espeak-ng");
        await AssertExitedAsync(stoppedPid, "stopped espeak-ng is reaped");
        SetCapture("speech-dispose");
        var disposable = new LinuxRaceSpeechEngine();
        Task disposing = disposable.SpeakAsync(longText, settings);
        int disposedPid = await WaitForRealBackendAsync("espeak-ng", disposing);
        disposable.Dispose();
        await ExpectCanceledAsync(disposing, "speech disposal interrupts actual running espeak-ng");
        await AssertExitedAsync(disposedPid, "disposed espeak-ng is reaped");
    }

    private static async Task TestSoundsAsync()
    {
        using var sounds = new LinuxSoundPlayerService(root);
        Assert(sounds.Availability.CanPlaySounds && sounds.Availability.SoundBackend == "paplay",
            "production sound availability selects private real paplay");
        foreach ((string extension, int format) in new[]
        {
            ("wav", 0x010000 | 0x0002), ("mp3", 0x230000 | 0x0082),
            ("flac", 0x170000 | 0x0002), ("ogg", 0x200000 | 0x0060)
        })
        {
            string filename = "声音 with spaces." + extension;
            string path = Path.Combine(root, filename);
            WriteTone(path, format, 0.3);
            AudioInfo decoded = ReadAudio(path);
            Assert(decoded.Frames > 1000 && decoded.Rms > 100, extension.ToUpperInvariant() + " fixture is genuinely encoded and decoded by libsndfile");
            SetCapture("play-" + extension);
            await sounds.PlayAsync(filename).WaitAsync(TimeSpan.FromSeconds(8));
            Assert(Arguments().SequenceEqual([path]), extension.ToUpperInvariant() + " production playback passes one resolved Unicode path and real paplay exits successfully on null sink");
            measurements.Add(new { format = extension, decoded, encodedBytes = new FileInfo(path).Length });
        }
        string invalid = Path.Combine(root, "invalid.wav");
        await File.WriteAllTextAsync(invalid, "This is not audio.");
        SetCapture("invalid-audio");
        bool failed = false;
        try { await sounds.PlayAsync(invalid); }
        catch (InvalidOperationException exception) when (exception.Message.Contains("Sound backend paplay exited with code")) { failed = true; }
        Assert(failed, "real decoder failure is surfaced by production PlayAsync");
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var reporting = new LinuxSoundPlayerService(root, exception => reported.TrySetResult(exception)))
        {
            SetCapture("reported-audio-failure");
            reporting.Play(invalid);
            Assert(await reported.Task.WaitAsync(TimeSpan.FromSeconds(5)) is InvalidOperationException,
                "fire-and-forget playback delivers real backend failure to its failure callback");
        }
        string longSound = Path.Combine(root, "long.wav");
        WriteTone(longSound, 0x010000 | 0x0002, 30);
        using (var cancel = new CancellationTokenSource())
        {
            SetCapture("sound-cancel");
            Task pending = sounds.PlayAsync(longSound, cancel.Token);
            int pid = await WaitForRealBackendAsync("paplay", pending);
            cancel.Cancel();
            await ExpectCanceledAsync(pending, "sound token cancellation interrupts actual running paplay");
            await AssertExitedAsync(pid, "canceled paplay is reaped");
        }
        SetCapture("sound-stop");
        Task stopping = sounds.PlayAsync(longSound);
        int stoppedPid = await WaitForRealBackendAsync("paplay", stopping);
        sounds.StopAll();
        await ExpectCanceledAsync(stopping, "sound StopAll interrupts actual running paplay");
        await AssertExitedAsync(stoppedPid, "stopped paplay is reaped");
        SetCapture("sound-dispose");
        var disposable = new LinuxSoundPlayerService(root);
        Task disposing = disposable.PlayAsync(longSound);
        int disposedPid = await WaitForRealBackendAsync("paplay", disposing);
        disposable.Dispose();
        await ExpectCanceledAsync(disposing, "sound disposal interrupts actual running paplay");
        await AssertExitedAsync(disposedPid, "disposed paplay is reaped");
    }

    private static void SetCapture(string name)
    {
        capture = Path.Combine(root, name);
        Environment.SetEnvironmentVariable("TERRARIA_SPLIT_AUDIO_CAPTURE", capture);
    }

    private static string[] Arguments() => File.ReadAllLines(capture + ".args");

    private static string ArgumentValue(string name)
    {
        string[] arguments = Arguments();
        return arguments[Array.IndexOf(arguments, name) + 1];
    }

    private static async Task<int> WaitForRealBackendAsync(string expected, Task pending)
    {
        int pid = 0;
        await WaitUntilAsync(() =>
        {
            if (pending.IsCompleted) throw new InvalidOperationException("Audio completed before cancellation could be exercised.");
            if (!File.Exists(capture + ".pid") || !int.TryParse(File.ReadAllText(capture + ".pid").Trim(), out pid)) return false;
            string comm = "/proc/" + pid + "/comm";
            return File.Exists(comm) && File.ReadAllText(comm).Trim() == expected;
        }, "actual " + expected + " backend process");
        Assert(!pending.IsCompleted, "cancellation target is a live real " + expected + " process");
        return pid;
    }

    private static async Task AssertExitedAsync(int pid, string label)
    {
        await WaitUntilAsync(() => !Directory.Exists("/proc/" + pid), label);
        Assert(true, label);
    }

    private static async Task ExpectCanceledAsync(Task task, string label)
    {
        bool canceled = false;
        try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) { canceled = true; }
        Assert(canceled, label);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string label)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException(label);
            await Task.Delay(10);
        }
    }

    private static Process Start(string executable, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException("Failed to start " + executable);
    }

    private static async Task<string> RunAsync(string executable, IEnumerable<string> arguments)
    {
        using Process process = Start(executable, arguments);
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (process.ExitCode != 0) throw new InvalidOperationException(await error);
        return await output;
    }

    private static void WriteTone(string path, int format, double duration)
    {
        var info = new SndInfo { SampleRate = 44100, Channels = 1, Format = format };
        IntPtr file = SndFile.Open(path, 0x20, ref info);
        if (file == IntPtr.Zero) throw new InvalidOperationException("Cannot encode fixture: " + Marshal.PtrToStringUTF8(SndFile.Error(IntPtr.Zero)));
        try
        {
            short[] samples = Enumerable.Range(0, (int)(44100 * duration))
                .Select(index => (short)(Math.Sin(index * 2 * Math.PI * 440 / 44100) * 8000)).ToArray();
            if (SndFile.Write(file, samples, samples.Length) != samples.Length) throw new InvalidOperationException("Incomplete fixture encoding.");
        }
        finally { SndFile.Close(file); }
    }

    private static AudioInfo ReadAudio(string path)
    {
        var info = new SndInfo();
        IntPtr file = SndFile.Open(path, 0x10, ref info);
        if (file == IntPtr.Zero) throw new InvalidOperationException("Cannot decode " + path + ": " + Marshal.PtrToStringUTF8(SndFile.Error(IntPtr.Zero)));
        try
        {
            short[] buffer = new short[8192];
            double squareSum = 0;
            long sampleCount = 0;
            long count;
            while ((count = SndFile.Read(file, buffer, buffer.Length)) > 0)
            {
                for (int index = 0; index < count; index++) squareSum += (double)buffer[index] * buffer[index];
                sampleCount += count;
            }
            return new AudioInfo(info.Frames, info.SampleRate, info.Channels,
                info.Frames / (double)info.SampleRate, Math.Sqrt(squareSum / Math.Max(1, sampleCount)));
        }
        finally { SndFile.Close(file); }
    }

    private static void Assert(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("FAIL: " + label);
        passed.Add(label);
        Console.WriteLine("PASS: " + label);
    }

    private static void WriteReport(string status, string? error)
    {
        string directory = Path.Combine(workspace, "test", "Results", "LinuxAudio");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "last-run.json"), JsonSerializer.Serialize(
            new { status, utc = DateTimeOffset.UtcNow, assertions = passed.Count, passed, measurements, artifactDirectory = root, error },
            new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory = new(Environment.CurrentDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TerrariaSplit.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Run from the repository or a subdirectory.");
    }

    private sealed record AudioInfo(long Frames, int SampleRate, int Channels, double DurationSeconds, double Rms);

    [StructLayout(LayoutKind.Sequential)]
    private struct SndInfo
    {
        public long Frames;
        public int SampleRate;
        public int Channels;
        public int Format;
        public int Sections;
        public int Seekable;
    }

    private static class SndFile
    {
        [DllImport("libsndfile.so.1", EntryPoint = "sf_open")] internal static extern IntPtr Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode, ref SndInfo info);
        [DllImport("libsndfile.so.1", EntryPoint = "sf_write_short")] internal static extern long Write(IntPtr file, short[] samples, long items);
        [DllImport("libsndfile.so.1", EntryPoint = "sf_read_short")] internal static extern long Read(IntPtr file, short[] samples, long items);
        [DllImport("libsndfile.so.1", EntryPoint = "sf_close")] internal static extern int Close(IntPtr file);
        [DllImport("libsndfile.so.1", EntryPoint = "sf_strerror")] internal static extern IntPtr Error(IntPtr file);
    }
}
