using Windows.Devices.Enumeration;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

if (args is ["--expired-range"])
{
    await CheckedMediaTests.ExpiredRangeAsync();
    return;
}

var folder = Directory.CreateTempSubdirectory("WidgetRail-NativeMedia-");
try
{
    var path = await TestAudio.CreateAsync(folder.FullName).WaitAsync(TimeSpan.FromSeconds(20));
    var clip = await File.ReadAllBytesAsync(path);
    // Muted MediaPlayer still needs a render endpoint. Decide before opening
    // a source so a codec or transport error cannot downgrade the test.
    var outputs = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
    var renderCount = outputs.Count(device => device.IsEnabled);
    Console.WriteLine($"Enabled audio render endpoints: {renderCount}");
    var decodeOnly = renderCount == 0 || args.Contains("--decode-only");
    string codec = "AAC";
    async Task Verify(MediaSource media, Func<Task<IRandomAccessStream>> open)
    {
        if (!decodeOnly) { await CheckPlayback(media, codec); return; }
        using var stream = await open().WaitAsync(TimeSpan.FromSeconds(8));
        await CheckDecode(stream, codec);
    }
    await CheckedMediaTests.RunAsync(clip, Verify);
    var file = await StorageFile.GetFileFromPathAsync(path);
    using var bytes = await file.OpenReadAsync();
    using var source = MediaSource.CreateFromStream(bytes, "audio/mp4");
    await Verify(source, () => Task.FromResult(bytes.CloneStream()));
    await using var fixture = new FixtureStream(clip);
    using var remote = MediaSource.CreateFromUri(fixture.Address);
    await Verify(remote, async () => await RandomAccessStreamReference.CreateFromUri(fixture.Address).OpenReadAsync());
    if (fixture.Requests == 0) throw new InvalidOperationException("Missing fixture HTTP request");
    Console.WriteLine($"PASS streamed AAC via {fixture.Requests} loopback GET(s)");
    if (args.Contains("--extended-codecs"))
    {
        foreach (var extension in new[] { "mp3", "flac" })
        {
            codec = extension.ToUpperInvariant();
            string type = extension == "mp3" ? "audio/mpeg" : "audio/flac";
            var profile = extension == "mp3" ? MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium)
                : MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High);
            // Avoid a 44.1-to-48 kHz resample. Windows otherwise drops one
            // sample and reports the four-second FLAC as three seconds.
            if (extension == "flac") profile.Audio.SampleRate = TestAudio.SampleRate;
            var encoded = await TestAudio.EncodeAsync(folder.FullName,extension,profile);
            var data = await File.ReadAllBytesAsync(encoded);
            await CheckedMediaTests.RunAsync(data, Verify);
            var local = await StorageFile.GetFileFromPathAsync(encoded);
            using var cursor = await local.OpenReadAsync();
            using var media = MediaSource.CreateFromStream(cursor,type);
            await Verify(media,()=>Task.FromResult(cursor.CloneStream()));
            await using var loopback = new FixtureStream(data,extension,type);
            using var streamSource = MediaSource.CreateFromUri(loopback.Address);
            await Verify(streamSource,async()=>await RandomAccessStreamReference.CreateFromUri(loopback.Address).OpenReadAsync());
            if (loopback.Requests == 0) throw new InvalidOperationException("No HTTP request");
            Console.WriteLine($"PASS streamed {codec} via {loopback.Requests} loopback GET(s)");
        }
    }
}
finally
{
    foreach (var name in new[] { "silence.wav", "silence.m4a", "silence.mp3", "silence.flac" }) File.Delete(Path.Combine(folder.FullName, name));
    folder.Delete();
}

static async Task CheckDecode(IRandomAccessStream source, string format)
{
    // Verify the same host, file and HTTP sources end-to-end without a speaker.
    using var pcm = new InMemoryRandomAccessStream();
    var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Medium);
    var decoder = new MediaTranscoder { AlwaysReencode = true };
    var job = await decoder.PrepareStreamTranscodeAsync(source, pcm, profile)
        .AsTask().WaitAsync(TimeSpan.FromSeconds(8));
    if (!job.CanTranscode) throw new InvalidOperationException($"Cannot decode the audio fixture: {job.FailureReason}");
    await job.TranscodeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(12));
    var seconds = pcm.Size * 8d / profile.Audio.Bitrate;
    if (!double.IsFinite(seconds) || Math.Abs(seconds - 4) > .15) throw new InvalidDataException($"Unexpected PCM duration: {seconds:F2}s");
    Console.WriteLine($"PASS headless {format} decode to PCM ({seconds:F2}s)");
}

static async Task CheckPlayback(MediaSource source, string format)
{
    using var player = new MediaPlayer { AutoPlay = false, IsMuted = true };
    player.CommandManager.IsEnabled = false;
    player.SystemMediaTransportControls.IsEnabled = false;
    var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    player.MediaFailed += (_, args) => failure.TrySetResult(
        $"{args.Error}: {args.ErrorMessage} ({args.ExtendedErrorCode?.HResult:X8})");
    var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    player.MediaEnded += (_, _) => ended.TrySetResult();
    var session = player.PlaybackSession;
    async Task Until(Func<bool> check, string label)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!check())
        {
            if (failure.Task.IsCompleted) throw new InvalidOperationException(await failure.Task);
            if (timeout.IsCancellationRequested) throw new TimeoutException(
                $"{label}, state={session.PlaybackState}, duration={session.NaturalDuration.TotalSeconds}, position={session.Position.TotalSeconds}, seek={session.CanSeek}");
            await Task.Delay(25);
        }
        Console.WriteLine("PASS " + label);
    }
    player.Source = source;
    await Until(() => session.NaturalDuration.TotalSeconds > 3.9 && session.PlaybackState == MediaPlaybackState.Paused, format + " ready without autoplay");
    player.Play();
    await Until(() => session.PlaybackState == MediaPlaybackState.Playing && session.Position.TotalSeconds > .15, "Play");
    player.Pause();
    await Until(() => session.PlaybackState == MediaPlaybackState.Paused, "Pause");
    session.Position = TimeSpan.FromSeconds(3);
    await Until(() => Math.Abs(session.Position.TotalSeconds - 3) < .15, "Seek while paused");
    player.Play();
    await Until(() => session.PlaybackState == MediaPlaybackState.Playing && session.Position.TotalSeconds > 3.15, "Resume");
    await Until(() => ended.Task.IsCompleted, "End of track");
    player.Source = null;
}
