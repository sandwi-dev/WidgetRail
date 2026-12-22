using System.Diagnostics;
using System.Runtime.CompilerServices;
using WidgetRail.OverlayFrontend.WinUI.Media;
using Windows.Media.Core;
using Windows.Media.Devices;
using Windows.Devices.Enumeration;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Media.Transcoding;
using Windows.Storage;

// Run the actual optional WinRT effect with the frontend's activation manifest.
// Never touch the system volume, change the selected endpoint or publish SMTC.
static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static async Task<StorageFile> Tone(StorageFolder folder, string format, int hz, int rate, int channels, int amplitude=8192)
{
    string name = "tone-" + hz;
    var original = await folder.CreateFileAsync(name+".wav");
    using (var w = new BinaryWriter(File.OpenWrite(original.Path)))
    {
        var size = 9 * rate * channels * 2;
        w.Write("RIFF"u8); w.Write(size+36); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate*channels*2);
        w.Write((short)(channels*2)); w.Write((short)16); w.Write("data"u8); w.Write(size);
        for (int i=0; i<9*rate; ++i)
        {
            double t=(double)i/rate;
            var amp = t is >= 1 and < 1.5 or >= 4 and < 4.5 ? 0 : amplitude;
            short sample=(short)(amp*Math.Sin(Math.Tau*hz*t));
            w.Write(sample);
            if (channels==2) w.Write((short)-sample);
        }
    }
    if (format=="wav") return original;
    var encoded=await folder.CreateFileAsync(name+"."+format);
    var profile=format switch
    {
        "flac"=>MediaEncodingProfile.CreateFlac(AudioEncodingQuality.High),
        "mp3"=>MediaEncodingProfile.CreateMp3(AudioEncodingQuality.High),
        "m4a"=>MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High),
        _=>throw new ArgumentException("Unknown test format")
    };
    var job=await new MediaTranscoder().PrepareFileTranscodeAsync(original,encoded,profile);
    Check(job.CanTranscode, "Cannot make fixture "+format);
    await job.TranscodeAsync();
    return encoded;
}

static MediaPlayer SilentPlayer()
{
    var p = new MediaPlayer { AutoPlay = false, IsMuted = true, Volume = 0 };
    p.CommandManager.IsEnabled=false;
    p.SystemMediaTransportControls.IsEnabled=false;
    return p;
}

static async Task Verify(string format)
{
    var dir=Directory.CreateTempSubdirectory("WidgetRail-SignalTest-");
    try
    {
        var folder=await StorageFolder.GetFolderFromPathAsync(dir.FullName);
        var low=await Tone(folder,format,400,44100,2);
        var high=await Tone(folder,format,2400,48000,1);
        using var first=SilentPlayer();
        using var second=SilentPlayer();
        using var a=NativeAudioSignals.Attach(first) ?? throw new Exception("First effect unavailable");
        using var b=NativeAudioSignals.Attach(second) ?? throw new Exception("Second effect unavailable");
        a.SetActive(true);
        b.SetActive(true);
        int failures=0;
        void Failed(MediaPlayer p,MediaPlayerFailedEventArgs args)=>Interlocked.Increment(ref failures);
        first.MediaFailed+=Failed; second.MediaFailed+=Failed;
        first.Source=new MediaPlaybackItem(MediaSource.CreateFromStorageFile(low));
        second.Source=new MediaPlaybackItem(MediaSource.CreateFromStorageFile(high));
        var timer=Stopwatch.StartNew();
        first.Play(); second.Play();
        int tones=0, silent=0, misses=0, wrong=0, left=0, right=0;
        void VerifyFrame(MediaPlayer p, NativeAudioSignals meter, bool bass)
        {
            var session=p.PlaybackSession;
            var position=session.Position;
            var t=position.TotalSeconds;
            if (session.PlaybackState!=MediaPlaybackState.Playing || t<.2 ||
                t is > .85 and < 1.15 or > 1.35 and < 1.65 or > 3.85 and < 4.15 or > 4.35 and < 4.65) return;
            if (!meter.TryRead(position,out var levels)) { misses++; return; }
            if (bass) left++; else right++;
            bool silentFrame = t is >= 1 and < 1.5 or >= 4 and < 4.5;
            if (silentFrame) silent++; else tones++;
            int strongest=0;
            for(int i=0;i<16;i++)
            {
                Check(levels.Bands[i] is >=0 and <=1,"Invalid band");
                if(levels.Bands[i]>levels.Bands[strongest]) strongest=i;
            }
            if(silentFrame ? levels.Rms>.008f : levels.Rms<.04f || levels.Peak<levels.Rms ||
                (bass ? strongest!=6 : strongest!=11)) wrong++;
        }
        bool paused=false, resumed=false, hidden=false, released=false;
        long requestedAt = -1, freshAfter = -1;
        TimeSpan stopped=default;
        while (timer.ElapsedMilliseconds<9000 && failures==0)
        {
            await Task.Delay(15);
            var now=second.PlaybackSession.Position;
            if (!paused && now.TotalSeconds>1.9)
            {
                first.Pause(); stopped=first.PlaybackSession.Position; paused=true;
            }
            if (paused && !resumed && now.TotalSeconds>2.2)
            {
                Check(Math.Abs((first.PlaybackSession.Position-stopped).TotalMilliseconds)<100,"Pause moved");
                first.PlaybackSession.Position=TimeSpan.FromSeconds(3.6);
                first.Play(); resumed=true;
            }
            if (!hidden && now.TotalSeconds>3.1)
            {
                b.SetActive(false); hidden=true;
                Check(!b.TryRead(now,out _),"Hidden player retained visible analysis");
            }
            if (hidden && requestedAt < 0 && now.TotalSeconds>3.7)
            {
                requestedAt = timer.ElapsedMilliseconds;
                b.SetActive(true);
            }
            if (requestedAt >= 0 && freshAfter < 0 && b.TryRead(now, out var fresh))
            {
                freshAfter = timer.ElapsedMilliseconds - requestedAt;
                if (now.TotalSeconds is >4.15 and <4.35)
                    Check(fresh.Rms < .008f, "Replayed a stale tone during silence");
            }
            if (freshAfter >= 0 && !released && now.TotalSeconds>4.9)
            {
                b.Dispose(); released=true;
            }
            if (released && now.TotalSeconds>5.25) break;
            VerifyFrame(first,a,true);
            if (!hidden) VerifyFrame(second,b,false);
        }
        Console.WriteLine($"{format} left={left} right={right} tones={tones} quiet={silent} misses={misses} wrong={wrong} playbackErrors={failures} resumedAfter={freshAfter}ms");
        Check(failures==0 && freshAfter>=0 && released && second.PlaybackSession.Position.TotalSeconds>5.2,"Playback stalled after release");
        Check(left>80 && right>50 && silent>=8 && tones>=125 && wrong==0 && misses<30, "Missing or mistimed signal");
        first.Source=null;
        second.Source=null;
    }
    finally { dir.Delete(true); }
}

static async Task Reconfigure(bool devices)
{
    var dir=Directory.CreateTempSubdirectory("WidgetRail-SignalSwitch-");
    try
    {
        var folder=await StorageFolder.GetFolderFromPathAsync(dir.FullName);
        var source=await Tone(folder,"wav",400,48000,2);
        using var player=SilentPlayer();
        using var meter=NativeAudioSignals.Attach(player) ?? throw new Exception("Effect unavailable");
        meter.SetActive(true);
        player.Source=new MediaPlaybackItem(MediaSource.CreateFromStorageFile(source));
        player.Play();
        var clock=player.PlaybackSession;
        async Task Observe(double target)
        {
            int samples=0;
            float peak=0, band=0;
            var wait=Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds<5000)
            {
                var t=clock.Position;
                if (t.TotalSeconds>=target && meter.TryRead(t,out var value))
                {
                    ++samples;peak=Math.Max(peak,value.Peak);band=Math.Max(band,value.Bands[6]);
                    if(value.Bands[6]>.03f && clock.PlaybackState==MediaPlaybackState.Playing) return;
                }
                await Task.Delay(20);
            }
            throw new Exception($"No synchronized signal after {target}s, state {clock.PlaybackState} at {clock.Position}, frames={samples} peak={peak} band={band}");
        }
        await Observe(.3);
        var alternative=(await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()))
            .FirstOrDefault(d=>d.IsEnabled && d.Id!=MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default));
        if (devices && alternative!=null)
        {
            player.AudioDevice=alternative;
            await Observe(1.7);
            player.AudioDevice=null;
            await Observe(2.3);
            Console.WriteLine("PASS muted per-player endpoint switch and return");
        }
        else if (devices) Console.WriteLine("No alternate audio render device was available");
        player.PlaybackRate=1.5;
        await Observe(2.9);
        player.PlaybackRate=1;
        await Observe(3.9);
        clock.Position=TimeSpan.FromSeconds(6.5);
        await Observe(6.8);
        clock.Position=TimeSpan.FromSeconds(.25);
        player.PlaybackRate=.75;
        var timer=Stopwatch.StartNew();
        while (clock.Position.TotalSeconds>3 && timer.ElapsedMilliseconds<2500) await Task.Delay(10);
        Check(clock.Position.TotalSeconds<3,"Backward seek failed");
        await Observe(.55);
        player.PlaybackRate=1;
        await Observe(1.65);
        meter.SetActive(false);
        Check(!meter.TryRead(clock.Position,out _),"Obsolete generation remained visible");
        await Task.Delay(220);
        meter.SetActive(true);
        await Observe(1.8);
        Console.WriteLine("PASS rates, backward seek, release and reacquisition");
        player.Source=null;
    }
    finally { dir.Delete(true); }
}

static async Task MeasureStream(bool trace = false, bool sustained = false)
{
    var dir=Directory.CreateTempSubdirectory("WidgetRail-SignalStream-");
    try
    {
        var folder=await StorageFolder.GetFolderFromPathAsync(dir.FullName);
        var source=await Tone(folder,"flac",400,44100,2);
        using var process=Process.GetCurrentProcess();
        foreach(var variant in trace || sustained ? new[]{"active"} : new[]{"baseline","active","hidden"})
        {
            // Feed a seekable stream via the same Windows media path as the
            // host. No third-party URLs, audio device selection or network.
            using var stream=await source.OpenReadAsync();
            using var player=SilentPlayer();
            player.IsLoopingEnabled=true;
            using var meter=variant=="baseline" ? null : NativeAudioSignals.Attach(player);
            bool visible=variant=="active";
            meter?.SetActive(visible);
            int errors=0;
            player.MediaFailed+=(_,_)=>Interlocked.Increment(ref errors);
            var start=Stopwatch.StartNew();
            player.Source=MediaSource.CreateFromStream(stream,"audio/flac");
            player.Play();
            var clock=player.PlaybackSession;
            while(clock.Position==TimeSpan.Zero && errors==0 && start.ElapsedMilliseconds<5000) await Task.Delay(10);
            Check(errors==0 && clock.Position>TimeSpan.Zero,"Stream failed to start");
            var first=start.ElapsedMilliseconds;
            var cpu=process.TotalProcessorTime;
            process.Refresh();
            var initial=process.PrivateMemorySize64;
            int reads=0, misses=0, wrong=0, loops=0;
            long maxGap=0, last=first;
            var previous=0d;
            int duration=sustained ? 185 : trace ? 21 : visible ? 38 : 11;
            int segment=-1;
            while (start.ElapsedMilliseconds-first<duration*1000)
            {
                await Task.Delay(30);
                var pos=clock.Position;
                var t=pos.TotalSeconds;
                if(previous>8 && t<1)
                {
                    loops++;
                    if (sustained && loops%5==0)
                    {
                        process.Refresh();
                        Console.WriteLine($"Loop {loops} private delta {(process.PrivateMemorySize64-initial)/1048576d:F1} MiB, missing {misses}, wrong {wrong}");
                    }
                }
                if(t!=previous)
                {
                    var ms=start.ElapsedMilliseconds;
                    maxGap=Math.Max(maxGap,ms-last);last=ms;
                }
                previous=t;
                if (meter==null) continue;
                var have=meter.TryRead(pos,out var level);
                if (trace && segment!=(int)(t*4))
                {
                    segment=(int)(t*4);
                    Console.WriteLine($"clock={t:F2}/{clock.NaturalDuration.TotalSeconds:F3} have={have} band={level.Bands[6]:F3} missed={misses} wrong={wrong}");
                }
                if (!visible) { Check(!have,"Hidden signal");continue; }
                if (t<.25 || t>8.8) continue;
                if(!have) { misses++;continue; }
                reads++;
                if(t is >1.15 and <1.35 or >4.15 and <4.35)
                {
                    if(level.Rms>.01) wrong++;
                }
                else if (t is <.85 or >1.65 and <3.85 or >4.65)
                {
                    if(level.Bands[6]<.03) wrong++;
                }
            }
            process.Refresh();
            double used=(process.TotalProcessorTime-cpu).TotalMilliseconds;
            Console.WriteLine($"{variant} first progress {first}ms CPU {used/duration:F2}ms/s private delta {(process.PrivateMemorySize64-initial)/1048576d:F1} MiB max clock gap {maxGap}ms reads {reads} missing {misses} wrong {wrong} loops {loops}");
            Check(errors==0 && loops>=duration/9 && maxGap<500,"Stream interrupted");
            Check(!visible || (reads>duration*18 && misses<20 && wrong==0),"Stream signal continuity");
            player.Source=null;
        }
    }
    finally { dir.Delete(true); }
}

Check(Unsafe.SizeOf<AudioLevels>()==72, "Audio signal ABI");
if (args is ["--ci"])
{
    // A hosted runner may have no audio device. Still require a working
    // native effect and session, without masking errors on machines with audio.
    var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
    if (!devices.Any(d => d.IsEnabled))
    {
        using var player = SilentPlayer();
        using var session = NativeAudioSignals.Attach(player)
            ?? throw new InvalidOperationException("Native audio effect not available");
        session.SetActive(true);
        Check(!session.TryRead(TimeSpan.Zero, out _), "Unexpected samples before playback");
        session.SetActive(false);
        Console.WriteLine("PASS effect attachment and idle session. No render device for muted playback.");
        return;
    }
    args = [];
}
if (args is ["--output"])
{
    // Opt-in. Limit the actual generated PCM to below -54 dBFS even before
    // the per-player gain. Use a new player, never unmute an existing session.
    var dir=Directory.CreateTempSubdirectory("WidgetRail-SignalOutput-");
    try
    {
        var file=await Tone(await StorageFolder.GetFolderFromPathAsync(dir.FullName),"wav",400,48000,1,60);
        foreach(bool inspect in new[]{false,true})
        {
            using var levels=new SessionPeak();
            levels.Open();
            using var p=new MediaPlayer { AutoPlay=false,Volume=.5 };
            p.CommandManager.IsEnabled=false;
            p.SystemMediaTransportControls.IsEnabled=false;
            using var tap=inspect ? NativeAudioSignals.Attach(p) : null;
            if (inspect && tap==null) throw new InvalidOperationException("Missing analyzer");
            tap?.SetActive(true);
            p.Source=new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
            var timer=Stopwatch.StartNew();
            p.Play();
            long first=-1;
            int tested=0, quiet=0, mismatched=0, missing=0;
            float maximum=0;
            while(timer.ElapsedMilliseconds < 5000)
            {
                await Task.Delay(8);
                var pos=p.PlaybackSession.Position;
                if (pos.TotalMilliseconds>2200) break;
                var value=levels.Measure();
                if (value is null) continue;
                maximum=Math.Max(maximum,value.Value);
                bool sound=value>1e-6;
                if(sound && first<0) first=timer.ElapsedMilliseconds;
                if (pos.TotalMilliseconds is < 210 or > 800 and < 1200 or > 1300 and < 1700) continue;
                bool expected=pos.TotalMilliseconds is <1000 or >=1500;
                if (!expected) quiet++;
                if (expected!=sound) mismatched++;
                if (tap!=null && (!tap.TryRead(pos,out var measurement) || (measurement.Peak>.0001)!=expected)) missing++;
                tested++;
            }
            p.Pause();
            p.Source=null;
            Console.WriteLine($"effect={inspect} first render={first}ms peak={maximum:F7} checks={tested} silent={quiet} unexpected={mismatched} missing={missing}");
            Check(first>=0 && tested>=40 && quiet>=3 && mismatched==0 && missing==0,"No valid per-process audio continuity measurement");
        }
    }
    finally {dir.Delete(true);}
    return;
}
if (args is ["--missing-effect"])
{
    Check(!File.Exists(Path.Combine(AppContext.BaseDirectory,"WinUiWindowPreviewNative.dll")),
        "Use an isolated test output directory with no signal module");
    var dir=Directory.CreateTempSubdirectory("WidgetRail-NoSignal-");
    try
    {
        var clip=await Tone(await StorageFolder.GetFolderFromPathAsync(dir.FullName),"wav",400,48000,2);
        using var player=SilentPlayer();
        using var optional=NativeAudioSignals.Attach(player);
        Check(optional==null,"Unexpected effect activation");
        player.Source=new MediaPlaybackItem(MediaSource.CreateFromStorageFile(clip));
        player.Play();
        var start=Stopwatch.StartNew();
        while(player.PlaybackSession.Position.TotalSeconds<.5 && start.ElapsedMilliseconds<4000) await Task.Delay(30);
        Check(player.PlaybackSession.Position.TotalSeconds>=.5,"Unavailable analysis prevented playback");
        player.Source=null;
        Console.WriteLine("PASS missing optional effect still played the media source");
    }
    finally { dir.Delete(true); }
    return;
}
if (args is ["--stream"] or ["--trace"] or ["--sustained"])
{
    await MeasureStream(trace: args[0]=="--trace", sustained: args[0]=="--sustained");
    return;
}
if (args is ["--devices"] or ["--rates"]) { await Reconfigure(args[0]=="--devices"); return; }
foreach(var format in args.Length==0 ? new[]{"wav","flac","mp3","m4a"} : args) await Verify(format);
