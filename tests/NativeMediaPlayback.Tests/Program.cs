using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

var folder = Directory.CreateTempSubdirectory("WidgetRail-NativeMedia-");
try
{
    var path = await TestAudio.CreateAsync(folder.FullName).WaitAsync(TimeSpan.FromSeconds(20));
    var clip = await File.ReadAllBytesAsync(path);
    await CheckedMediaTests.RunAsync(clip, CheckPlayback);
    var file = await StorageFile.GetFileFromPathAsync(path);
    using var bytes = await file.OpenReadAsync();
    using var source = MediaSource.CreateFromStream(bytes, "audio/mp4");
    await CheckPlayback(source);
    await using var fixture = new FixtureStream(clip);
    using var remote = MediaSource.CreateFromUri(fixture.Address);
    await CheckPlayback(remote);
    if (fixture.Requests == 0) throw new InvalidOperationException("Missing fixture HTTP request");
    Console.WriteLine($"PASS streamed AAC via {fixture.Requests} loopback GET(s)");
}
finally
{
    foreach (var name in new[] { "silence.wav", "silence.m4a" }) File.Delete(Path.Combine(folder.FullName, name));
    folder.Delete();
}

static async Task CheckPlayback(MediaSource source)
{
    using var player = new MediaPlayer { AutoPlay = false, IsMuted = true };
    player.CommandManager.IsEnabled = false;
    player.SystemMediaTransportControls.IsEnabled = false;
    var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    player.MediaFailed += (_, args) => failure.TrySetResult(args.Error.ToString());
    var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    player.MediaEnded += (_, _) => ended.TrySetResult();
    var session = player.PlaybackSession;
    async Task Until(Func<bool> check, string label)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!check())
        {
            if (failure.Task.IsCompleted) throw new InvalidOperationException(await failure.Task);
            if (timeout.IsCancellationRequested) throw new TimeoutException(label);
            await Task.Delay(25);
        }
        Console.WriteLine("PASS " + label);
    }
    player.Source = source;
    await Until(() => session.NaturalDuration.TotalSeconds > 3.9 && session.PlaybackState == MediaPlaybackState.Paused, "AAC ready without autoplay");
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
