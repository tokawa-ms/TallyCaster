// PlayoutProbe: the Phase 1 spike (TASK-002). It drives the production media path without the UI.
//
//   describe                          TEST-001: list the linked FFmpeg runtime and check it.
//   selftest                          CON-004: the startup check the app runs.
//   register <file>...                Probe files as the media pool does.
//   send <out> <clip>[@in] [seconds]  Send one clip. <out> is a .flv path or an rtmp(s) URL (--key).
//   cut <out> --a <A> --b <B> [--a-in t] [--b-in t] [--switch-after s] [--tail s] [--cycles n]
//                                     RunCutProbe: A, then B at its in-point (and back, --cycles times).
//
// Common options: --key <stream key> (or env TALLYCASTER_PROBE_KEY), --video <kbps>, --audio <kbps>,
// --log <file> (JSON lines of takes, read by analyze_cut.py).
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TallyCaster.Core;
using TallyCaster.Media;

return await Probe.RunAsync(args).ConfigureAwait(false);

internal static class Probe
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: PlayoutProbe describe | selftest | register <file>... | send <out> <clip>[@in] [seconds] | cut <out> --a <A> --b <B> ...");
            return 2;
        }

        Options options = Options.Parse(args[1..]);
        try
        {
            return args[0] switch
            {
                "describe" => Describe(),
                "selftest" => await SelfTestAsync().ConfigureAwait(false),
                "register" => Register(options.Positional),
                "send" => await SendAsync(options).ConfigureAwait(false),
                "cut" => await RunCutProbeAsync(options).ConfigureAwait(false),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'."),
            };
        }
        catch (MediaException ex)
        {
            Console.Error.WriteLine($"media error: {ex.Error} (0x{ex.NativeCode:X8})");
            return 1;
        }
        catch (OutputException ex)
        {
            Console.Error.WriteLine($"output error: {ex.Error} at {ex.Stage} (0x{ex.NativeCode:X8})");
            return 1;
        }
    }

    private static int Describe()
    {
        RuntimeDescription runtime = MediaRuntime.Describe();
        Console.WriteLine($"version        {runtime.Version}");
        Console.WriteLine($"configuration  {runtime.Configuration}");
        foreach ((string library, string license) in runtime.Licenses)
        {
            Console.WriteLine($"license        {library}: {license}");
        }

        Console.WriteLine($"encoders       {string.Join(' ', runtime.Encoders)}");
        Console.WriteLine($"decoders       {string.Join(' ', runtime.Decoders)}");
        Console.WriteLine($"parsers        {string.Join(' ', runtime.Parsers)}");
        Console.WriteLine($"muxers         {string.Join(' ', runtime.Muxers)}");
        Console.WriteLine($"demuxers       {string.Join(' ', runtime.Demuxers)}");
        Console.WriteLine($"protocols-in   {string.Join(' ', runtime.InputProtocols)}");
        Console.WriteLine($"protocols-out  {string.Join(' ', runtime.OutputProtocols)}");
        Console.WriteLine($"bsfs           {string.Join(' ', runtime.BitstreamFilters)}");

        List<string> problems = [];
        string[] encoders = [.. runtime.Encoders.Order(StringComparer.Ordinal)];
        if (!encoders.SequenceEqual(["aac_mf", "h264_mf"]))
        {
            problems.Add("encoders must be exactly h264_mf and aac_mf");
        }

        if (runtime.Decoders.Count != 0)
        {
            problems.Add("decoders must be empty");
        }

        if (runtime.Parsers.Count != 0)
        {
            problems.Add("parsers must be empty");
        }

        foreach (string forbidden in new[] { "--enable-gpl", "--enable-nonfree", "--enable-version3" })
        {
            if (runtime.Configuration.Contains(forbidden, StringComparison.Ordinal))
            {
                problems.Add($"configuration contains {forbidden}");
            }
        }

        foreach ((string library, string license) in runtime.Licenses)
        {
            if (!license.StartsWith("LGPL version 2.1", StringComparison.Ordinal))
            {
                problems.Add($"{library} license is '{license}'");
            }
        }

        if (!runtime.Muxers.Contains("flv"))
        {
            problems.Add("muxer flv missing");
        }

        foreach (string needed in new[] { "rtmp", "rtmps", "file" })
        {
            if (!runtime.OutputProtocols.Contains(needed))
            {
                problems.Add($"output protocol {needed} missing");
            }
        }

        if (!runtime.BitstreamFilters.Contains("h264_metadata"))
        {
            problems.Add("bsf h264_metadata missing");
        }

        Console.WriteLine(problems.Count == 0 ? "TEST-001 runtime: PASS" : "TEST-001 runtime: FAIL\n  " + string.Join("\n  ", problems));
        return problems.Count == 0 ? 0 : 1;
    }

    private static async Task<int> SelfTestAsync()
    {
        MediaEngine engine = new();
        Stopwatch watch = Stopwatch.StartNew();
        EngineStatus status = await engine.CheckAsync().ConfigureAwait(false);
        Console.WriteLine($"selftest: {status.Health} media={status.MediaError} output={status.OutputError} native=0x{status.NativeCode:X8} ({watch.ElapsedMilliseconds} ms)");
        return status.IsReady ? 0 : 1;
    }

    private static int Register(IReadOnlyList<string> files)
    {
        int failures = 0;
        foreach (string file in files)
        {
            RegistrationResult result = MediaEngine.Register(file);
            if (result.Asset is { } a)
            {
                Console.WriteLine(
                    $"{Path.GetFileName(file)}: {a.Duration} {a.Video.Width}x{a.Video.Height} {a.Video.FrameRate:0.###} fps {a.Video.Profile}" +
                    $" audio={(a.Audio is { } au ? $"{au.SampleRate} Hz {au.Channels} ch" : "none")}" +
                    $" offsets v={a.Timing.VideoOffset.TotalMilliseconds:0.###} ms a={a.Timing.AudioOffset.TotalMilliseconds:0.###} ms first={a.Timing.FirstVideoTime.TotalMilliseconds:0.###} ms");
            }
            else
            {
                failures++;
                Console.WriteLine($"{Path.GetFileName(file)}: {result.Error} (0x{result.NativeCode:X8})");
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> SendAsync(Options options)
    {
        if (options.Positional.Count < 2)
        {
            throw new ArgumentException("send <out> <clip>[@in] [seconds]");
        }

        (string clip, TimeSpan inPoint) = SplitClip(options.Positional[1]);
        double seconds = options.Positional.Count > 2 ? double.Parse(options.Positional[2], CultureInfo.InvariantCulture) : 10;
        MediaEngine engine = new();
        MediaAsset asset = RegisterOrThrow(clip);
        await using IPlayoutSession session = CreateSession(engine, options);
        using TakeLog log = new(options.Get("log"));
        session.ProgramEvent += (_, e) => Console.WriteLine($"event: {e.Kind} gen={e.Generation} {e.MediaError} {e.OutputError} {e.Stage}");
        await session.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
        await TakeAsync(engine, session, asset, inPoint, log).ConfigureAwait(false);
        await WaitAsync(session, TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        await session.StopAsync().ConfigureAwait(false);
        Console.WriteLine($"stopped. last {session.LastSentPosition?.Position}");
        return 0;
    }

    /// <summary>TASK-002: A from its in-point, then B at its in-point, alternating for --cycles takes.</summary>
    private static async Task<int> RunCutProbeAsync(Options options)
    {
        if (options.Positional.Count < 1)
        {
            throw new ArgumentException("cut <out> --a <A> --b <B>");
        }

        MediaEngine engine = new();
        MediaAsset a = RegisterOrThrow(options.Get("a") ?? throw new ArgumentException("--a"));
        MediaAsset b = RegisterOrThrow(options.Get("b") ?? throw new ArgumentException("--b"));
        TimeSpan aIn = ParseTime(options.Get("a-in") ?? "0:00");
        TimeSpan bIn = ParseTime(options.Get("b-in") ?? "2:35");
        TimeSpan interval = TimeSpan.FromSeconds(double.Parse(options.Get("switch-after") ?? "5", CultureInfo.InvariantCulture));
        TimeSpan tail = TimeSpan.FromSeconds(double.Parse(options.Get("tail") ?? "5", CultureInfo.InvariantCulture));
        int cycles = int.Parse(options.Get("cycles") ?? "1", CultureInfo.InvariantCulture);

        await using IPlayoutSession session = CreateSession(engine, options);
        using TakeLog log = new(options.Get("log"));
        session.ProgramEvent += (_, e) => Console.WriteLine($"event: {e.Kind} gen={e.Generation} {e.MediaError} {e.OutputError} {e.Stage}");
        Stopwatch connect = Stopwatch.StartNew();
        await session.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine($"connected in {connect.ElapsedMilliseconds} ms");

        List<double> latencies = [];
        await TakeAsync(engine, session, a, aIn, log).ConfigureAwait(false);
        for (int i = 0; i < cycles; i++)
        {
            bool toB = i % 2 == 0;
            MediaAsset next = toB ? b : a;
            // Later takes start at other points so the cuts land on different, mostly non-key frames.
            TimeSpan nextIn = toB
                ? bIn + TimeSpan.FromSeconds(i / 2 * 7.3)
                : aIn + TimeSpan.FromSeconds(1.1 + (i / 2 * 3.7));
            if (nextIn >= next.Duration - TimeSpan.FromSeconds(interval.TotalSeconds + 1))
            {
                nextIn = TimeSpan.FromSeconds(next.Duration.TotalSeconds / 3);
            }

            using CancellationTokenSource prepareTimeout = new(TimeSpan.FromSeconds(10));
            Task<IPreparedMedia> prepared = engine.PrepareAsync(next, nextIn, prepareTimeout.Token);
            await Task.Delay(interval).ConfigureAwait(false);
            latencies.Add(await TakeAsync(session, await prepared.ConfigureAwait(false), log).ConfigureAwait(false));
        }

        await WaitAsync(session, tail).ConfigureAwait(false);
        await session.StopAsync().ConfigureAwait(false);
        if (latencies.Count > 0)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"take latency ms: max {latencies.Max():0.0} avg {latencies.Average():0.0} ({latencies.Count} takes)"));
        }

        Console.WriteLine($"status: {Describe(session.Status)}");
        return 0;
    }

    private static async Task TakeAsync(MediaEngine engine, IPlayoutSession session, MediaAsset asset, TimeSpan inPoint, TakeLog log)
    {
        IPreparedMedia media = await engine.PrepareAsync(asset, inPoint, CancellationToken.None).ConfigureAwait(false);
        await TakeAsync(session, media, log).ConfigureAwait(false);
    }

    private static async Task<double> TakeAsync(IPlayoutSession session, IPreparedMedia media, TakeLog log)
    {
        string name = Path.GetFileName(media.Asset.Path);
        TimeSpan requested = media.RequestedIn;
        TimeSpan effective = media.EffectiveIn;
        Stopwatch watch = Stopwatch.StartNew();
        long generation = await session.TakeAsync(media, CancellationToken.None).ConfigureAwait(false);
        double ms = watch.Elapsed.TotalMilliseconds;
        long frame = (long)Math.Round(effective.TotalSeconds * 30);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"take {generation}: {name} requested {requested} effective {effective} (frame {frame}) in {ms:0.0} ms"));
        log.Write(generation, name, requested, effective, frame, ms);
        return ms;
    }

    private static async Task WaitAsync(IPlayoutSession session, TimeSpan duration)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (duration - watch.Elapsed > TimeSpan.FromMilliseconds(20))
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(1, (duration - watch.Elapsed).TotalSeconds))).ConfigureAwait(false);
            Console.WriteLine($"  {Describe(session.Status)}");
        }
    }

    private static string Describe(ProgramStatus s) => string.Create(
        CultureInfo.InvariantCulture,
        $"{(s.Asset is null ? "-" : Path.GetFileName(s.Asset.Path))} pos {s.Position:hh\\:mm\\:ss\\.fff} hold={s.IsHolding}" +
        $" level={(s.AudioLevelDbfs is { } l ? l.ToString("0.0", CultureInfo.InvariantCulture) : "-")} dBFS" +
        $" video={(s.MeasuredVideoKbps is { } k ? k.ToString(CultureInfo.InvariantCulture) : "measuring")} kbps" +
        $" target={s.Quality.VideoKbps}{(s.MeasuredAboveTarget ? " ABOVE" : string.Empty)}");

    private static IPlayoutSession CreateSession(MediaEngine engine, Options options)
    {
        string output = options.Positional[0];
        OutputQuality quality = OutputQuality.TryRestore(
            options.Get("video") is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : null,
            options.Get("audio") is { } au ? int.Parse(au, CultureInfo.InvariantCulture) : null,
            out bool corrected);
        if (corrected && (options.Get("video") is not null || options.Get("audio") is not null))
        {
            Console.WriteLine($"quality corrected to {quality.VideoKbps}/{quality.AudioKbps} kbps");
        }

        if (!output.Contains("://", StringComparison.Ordinal))
        {
            Console.WriteLine($"output: file {output} at {quality.VideoKbps}/{quality.AudioKbps} kbps");
            return engine.CreateFileSession(Path.GetFullPath(output), quality);
        }

        string key = options.Get("key") ?? Environment.GetEnvironmentVariable("TALLYCASTER_PROBE_KEY")
            ?? throw new ArgumentException("--key or TALLYCASTER_PROBE_KEY is required for a server.");
        IngestTargetError error = IngestTarget.TryCreate(output, key, out IngestTarget? target);
        if (error != IngestTargetError.None || target is null)
        {
            throw new ArgumentException($"Invalid target: {error}");
        }

        Console.WriteLine($"output: {target} at {quality.VideoKbps}/{quality.AudioKbps} kbps");
        return engine.CreateSession(target, quality);
    }

    private static MediaAsset RegisterOrThrow(string path)
    {
        RegistrationResult result = MediaEngine.Register(path);
        return result.Asset ?? throw new MediaException(result.Error, result.NativeCode);
    }

    private static (string Clip, TimeSpan In) SplitClip(string value)
    {
        int at = value.LastIndexOf('@');
        return at > 1 ? (value[..at], ParseTime(value[(at + 1)..])) : (value, TimeSpan.Zero);
    }

    /// <summary>Accepts the UI's m:ss or plain seconds.</summary>
    private static TimeSpan ParseTime(string value) =>
        InPoint.TryParse(value, out TimeSpan parsed) == InPointError.None
            ? parsed
            : TimeSpan.FromSeconds(double.Parse(value, CultureInfo.InvariantCulture));

    private sealed class Options
    {
        private readonly Dictionary<string, string> _named = new(StringComparer.Ordinal);

        public List<string> Positional { get; } = [];

        public static Options Parse(string[] args)
        {
            Options options = new();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
                {
                    options._named[args[i][2..]] = args[++i];
                }
                else
                {
                    options.Positional.Add(args[i]);
                }
            }

            return options;
        }

        public string? Get(string name) => _named.TryGetValue(name, out string? value) ? value : null;
    }

    private sealed class TakeLog(string? path) : IDisposable
    {
        private readonly StreamWriter? _writer = path is null ? null : new StreamWriter(path, append: false);

        public void Write(long generation, string clip, TimeSpan requested, TimeSpan effective, long frame, double latencyMs)
        {
            _writer?.WriteLine(JsonSerializer.Serialize(new
            {
                generation,
                clip,
                requested = requested.TotalSeconds,
                effective = effective.TotalSeconds,
                frame,
                latencyMs,
            }));
            _writer?.Flush();
        }

        public void Dispose() => _writer?.Dispose();
    }
}
