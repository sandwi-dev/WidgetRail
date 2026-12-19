using WidgetRail.WidgetProtocol;
using Windows.Media;
using Windows.Storage.Streams;
using Button = Windows.Media.SystemMediaTransportControlsButton;
using Operation = WidgetRail.WidgetProtocol.WidgetPlayerOperation;

// All model writes are made on the hidden window's thread. No playback engine or audio stream.
internal sealed class SyntheticPlayer : IDisposable
{
    private readonly Form window = new() { ShowInTaskbar = false };
    private readonly SystemMediaTransportControls? controls;
    private readonly SynchronizationContext owner;
    private IRandomAccessStream? thumbnail;
    private volatile WidgetPlayer? current;
    private int track = 1;
    internal WidgetPlayer Current => current ?? throw new InvalidOperationException("retired");
    private int callbacks;
    internal int Callbacks => Volatile.Read(ref callbacks);
    internal Button? LastButton { get; private set; }
    internal int Actions { get; private set; }
    internal bool HasArtwork => thumbnail != null;

    internal SyntheticPlayer(bool publish, bool playing, bool artwork = false, string? duplicateKey = null)
    {
        try
        {
            var hwnd = window.Handle;
            owner = SynchronizationContext.Current ?? throw new InvalidOperationException("No UI context");
            if (publish)
            {
                controls = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
                controls.ButtonPressed += OnButton;
                controls.IsEnabled = true;
            }
            Change(playing, artwork, duplicateKey);
        }
        catch { Dispose(); throw; }
    }

    private void Change(bool playing, bool artwork = false, string? duplicateKey = null)
    {
        // A fresh key identifies each occurrence, including repeated identical titles.
        current = new WidgetPlayer(duplicateKey ?? Guid.NewGuid().ToString("N"), $"Probe track {track}", "WidgetRail synthetic", playing)
        {
            CanPlay = true, CanPause = true, CanNext = true, CanPrevious = track > 1,
            DurationMilliseconds = 90000, PositionMilliseconds = 10000
        };
        if (controls == null) return;
        var updater = controls.DisplayUpdater;
        updater.ClearAll();
        updater.Type = MediaPlaybackType.Music;
        updater.MusicProperties.Artist = Current.Artist;
        updater.MusicProperties.Title = Current.Title;
        // Probe-only nonce lets the observer distinguish its synthetic tracks under one process ID.
        updater.MusicProperties.AlbumTitle = Current.Key;
        var previous = thumbnail;
        try
        {
            thumbnail = artwork ? Artwork() : null;
            if (thumbnail != null) updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(thumbnail);
            updater.Update();
        }
        finally { previous?.Dispose(); }
        UpdateState();
    }

    private static IRandomAccessStream Artwork()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var canvas = Graphics.FromImage(bitmap)) canvas.Clear(Color.Teal);
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var image = new InMemoryRandomAccessStream();
        try
        {
            using var output = image.GetOutputStreamAt(0).AsStreamForWrite();
            output.Write(png.ToArray());
            output.Flush();
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private void UpdateState()
    {
        if (controls == null) return;
        var model = Current;
        controls.IsPlayEnabled = model.Allows(new(model.Key, Operation.Play));
        controls.IsPauseEnabled = model.Allows(new(model.Key, Operation.Pause));
        controls.IsNextEnabled = model.CanNext;
        controls.IsPreviousEnabled = model.CanPrevious;
        controls.PlaybackStatus = model.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        controls.UpdateTimelineProperties(new()
        {
            StartTime = TimeSpan.Zero, Position = TimeSpan.FromMilliseconds(model.PositionMilliseconds),
            EndTime = TimeSpan.FromMilliseconds(model.DurationMilliseconds)
        });
    }

    private void OnButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        Interlocked.Increment(ref callbacks);
        var key = current?.Key;
        var button = args.Button;
        if (key != null) owner.Post(_ => Dispatch(key, button), null);
    }

    internal bool Dispatch(string key, Button button)
    {
        Operation? operation = button switch
        {
            Button.Play => Operation.Play,
            Button.Pause => Operation.Pause,
            Button.Next => Operation.Next,
            Button.Previous => Operation.Previous,
            _ => null
        };
        if (operation == null || current is not { } model || !model.Allows(new(key, operation.Value)))
            return false;
        Actions++;
        LastButton = button;
        if (operation is Operation.Play or Operation.Pause)
        {
            current = model with { Playing = operation == Operation.Play };
            UpdateState();
        }
        else
        {
            track += operation == Operation.Next ? 1 : -1;
            Change(model.Playing);
        }
        return true;
    }

    internal void Advance(bool playing)
    {
        track = track % 5 + 1;
        Change(playing);
    }

    public void Dispose()
    {
        current = null;
        try
        {
            if (controls == null) return;
            controls.ButtonPressed -= OnButton;
            controls.PlaybackStatus = MediaPlaybackStatus.Stopped;
            controls.IsEnabled = false;
            controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            controls.DisplayUpdater.ClearAll();
        }
        finally
        {
            thumbnail?.Dispose();
            thumbnail = null;
            window.Dispose();
        }
    }
}
