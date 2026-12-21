using System.Diagnostics;
using System.Runtime.InteropServices;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.PlatformBroker;
using WidgetRail.Shared;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

if (args.Length is < 1 or > 2 || !Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("Pass the absolute path of the newly built WinUiWindowPreviewNative.dll.");
var fixtures = args.Length==2 ? Path.GetFullPath(args[1]) : null;
if (fixtures!=null)
{
    if (Directory.Exists(fixtures)) throw new IOException("Supply a fresh fixture folder");
    Directory.CreateDirectory(fixtures);
}
var dll = NativeLibrary.Load(args[0]);
NativeLibrary.SetDllImportResolver(typeof(NativeAudioPeaks).Assembly, (name,_,_) =>
    name == "WinUiWindowPreviewNative.dll" ? dll : 0);
var dir = Directory.CreateTempSubdirectory("WidgetRail-AudioPeaks-");
try
{
    const int seconds = 6;
    var length = TimeSpan.FromSeconds(seconds);
    var input = Wave("pulse.wav",seconds, .8);
    var folder = await StorageFolder.GetFolderFromPathAsync(dir.FullName);
    var source = await StorageFile.GetFileFromPathAsync(input);
    var quality = AudioEncodingQuality.High;
    foreach (var type in new[] {"wav","flac","mp3","m4a"})
    {
        var path = input;
        if (type!="wav")
        {
            var encoded = await folder.CreateFileAsync("pulse."+type);
            var encoding = type switch {
                "flac" => MediaEncodingProfile.CreateFlac(quality),
                "mp3" => MediaEncodingProfile.CreateMp3(quality),
                _ => MediaEncodingProfile.CreateM4a(quality)
            };
            var job = await new MediaTranscoder().PrepareFileTranscodeAsync(source,encoded,encoding);
            if (!job.CanTranscode) throw new Exception(type + " fixture: " + job.FailureReason);
            await job.TranscodeAsync();
            path = encoded.Path;
        }
        if (fixtures!=null) File.Copy(path,Path.Combine(fixtures,"Pulse."+type));
        var sw = Stopwatch.StartNew();
        var peaks = await Analyze(path,length) ?? throw new Exception(type+" was not decoded");
        var maximum = peaks.Max();
        var center = Array.IndexOf(peaks,maximum);
        Console.WriteLine($"{type} {sw.Elapsed.TotalMilliseconds:F1} ms, peak {maximum} at {center}, intro {peaks.Take(30).Max()}");
        if (type=="flac")
        {
            // On Windows the native playback timeline can finish at a whole
            // second even when the source reader returns the next partial block.
            var clipped = await Analyze(path,TimeSpan.FromSeconds(5)) ??
                throw new Exception("A shorter native seek timeline must retain its playable FLAC peaks");
            int slot = Array.IndexOf(clipped,clipped.Max());
            Require(slot is >= 97 and <= 110 && clipped[^1] is > 5 and < 70,
                "The three-second pulse must align to the five-second slider, without rescaling the decoded tail");
            Require(await Analyze(path,TimeSpan.FromSeconds(3))==null, "Excessive duration mismatch accepted");
        }
        Require(maximum > 120 && center is >= 79 and <= 94 && peaks.Take(30).Max() < 6 &&
            peaks.Skip(125).Max() is > 5 and < 70,type+" envelope did not match the generated audio");
    }
    // A few full-scale transients per window are common in mastered music.
    // Retain the contrast between a quiet verse and a loud chorus even when
    // their absolute maxima are identical. Opposite phases must not cancel.
    var mastered = await Analyze(Wave("mastered.wav",seconds,.80,transients:true),length);
    Require(mastered != null && mastered[85] > 165 && mastered[85] > 2*mastered[130] &&
        mastered[130] > mastered[25] && mastered[25] > 0, "Full-scale hits flattened quieter sections");
    Require((await Analyze(Wave("silence.wav",seconds,0),length))!.Max()==0,"Silence");
    Require((await Analyze(Wave("quiet.wav",seconds,.04),length))!.Max() is >= 8 and <= 12,"Quiet");
    Require(await Analyze(input,TimeSpan.FromMinutes(21))==null,"Unbounded duration");
    Require(await Analyze(input,TimeSpan.FromSeconds(20))==null,"Mismatched timeline");
    var bad = Path.Combine(dir.FullName,"bad.mp3");
    await File.WriteAllBytesAsync(bad, new byte[2048]);
    Require(await Analyze(bad,length)==null,"Invalid MP3");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try { await Analyze(input,length,cancelled.Token); throw new Exception("Cancellation ignored"); }
    catch(OperationCanceledException) {}
    var extended = Wave("extended.wav",180,.55);
    using (var pin = CapturePinnedFile.Open(extended))
    {
        var clock = Stopwatch.StartNew();
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var managed = GC.GetAllocatedBytesForCurrentThread();
        var full = NativeAudioPeaks.Analyze(pin,TimeSpan.FromMinutes(3),default);
        var allocated = GC.GetAllocatedBytesForCurrentThread()-managed;
        Require(full != null && full.Length==173 && full[2]>100 && full[^1] is > 6 and < 35,"Three-minute track");
        Console.WriteLine($"180s stereo WAV: {clock.Elapsed.TotalMilliseconds:F1} ms wall, {(Process.GetCurrentProcess().TotalProcessorTime-cpu).TotalMilliseconds:F1} ms process CPU, {allocated} managed bytes on worker");
        using var stop = new CancellationTokenSource();
        stop.CancelAfter(4);
        clock.Restart();
        try
        {
            NativeAudioPeaks.Analyze(pin,TimeSpan.FromMinutes(3),stop.Token);
            throw new Exception("Long decode completed before cancellation could be tested");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Console.WriteLine($"Cancelled long analysis after {clock.Elapsed.TotalMilliseconds:F1} ms");
        }
        Require((await Analyze(input,length))?.Max() > 120,"Cancellation affected the next song");
    }
    Console.WriteLine("PASS local timeline, codecs, silence, quiet, malformed, duration and cancellation");
    var profile = dir.CreateSubdirectory("cache-fixture").FullName;
    const string package="test.player";
    var app = Directory.CreateDirectory(Path.Combine(profile,"applications",package));
    var clip = Path.Combine(app.FullName,"private-title.wav");
    File.Copy(input,clip);
    var target = AudioPeakFiles.Location(profile,package,clip);
    var cache = new NativeAudioPeakCache(profile,3);
    int decodes = 0;
    byte[]? Load(string file, string publisher = "owner", Action? during=null, CancellationToken token=default)
    {
        using var pin = CapturePinnedFile.Open(file);
        return cache.Resolve(package,publisher,pin,length,token,(source,duration,ct)=>
        {
            ++decodes;
            var measured = NativeAudioPeaks.Analyze(source,duration,ct);
            during?.Invoke();
            return measured;
        });
    }
    var cold = Load(clip);
    Require(cold!=null && decodes==1 && new FileInfo(target).Length==205,"Cold decode or disk bytes");
    cache = new NativeAudioPeakCache(profile,3);
    Require(Load(clip)!.SequenceEqual(cold!) && decodes==1,"Cold restart repeated the decoder");
    var corrupt = File.ReadAllBytes(target);
    corrupt[^1]^=1;
    File.WriteAllBytes(target,corrupt);
    Require(Load(clip)!.SequenceEqual(cold!) && decodes==2,"Bad file did not recover");
    Require(Load(clip,"other")!=null && decodes==3,"Publisher scope reused");
    var stamp=File.GetLastWriteTimeUtc(clip);
    File.Delete(clip);
    File.Copy(Path.Combine(dir.FullName,"silence.wav"),clip);
    File.SetLastWriteTimeUtc(clip,stamp);
    Require(Load(clip,"other")!.Max()==0 && decodes==4,"Same-length replacement hit prior waveform");
    File.Delete(target);
    Require(Load(clip,during:()=>File.WriteAllText(clip+".remove",""))==null && !File.Exists(target),"Late eviction resurrected analysis");
    File.Delete(clip+".remove");
    using var late = new CancellationTokenSource();
    try { Load(clip,during:late.Cancel,token:late.Token); throw new Exception("Stale completion"); }
    catch(OperationCanceledException) when (late.IsCancellationRequested) { }
    Require(!File.Exists(target),"Cancelled result persisted");
    var abandoned = Path.Combine(AudioPeakFiles.Folder(profile),Guid.NewGuid().ToString("N")+".part");
    File.WriteAllText(abandoned,"unfinished");
    File.SetLastWriteTimeUtc(abandoned,DateTime.UtcNow.AddDays(-2));
    for(int i=0;i<6;++i)
    {
        var edition=Path.Combine(app.FullName,"rendition-"+i+".wav");
        File.Copy(input,edition);
        Require(Load(edition)!=null,"Eligible recording unavailable");
    }
    Require(!File.Exists(abandoned) && Directory.GetFiles(AudioPeakFiles.Folder(profile),"*.peak").Length==3,
        "Interrupted write or excess entries");
    Console.WriteLine("PASS restart, file replacement, damage, publisher isolation, retirement, cancellation and disk cap");
}
finally
{
    dir.Delete(recursive:true);
}

static Task<byte[]?> Analyze(string path,TimeSpan duration,CancellationToken token=default) => Task.Run(() =>
{
    using var pin = CapturePinnedFile.Open(path);
    return NativeAudioPeaks.Analyze(pin,duration,token);
});

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

string Wave(string name,int seconds,double gain,bool transients=false)
{
    var path = Path.Combine(dir.FullName,name);
    const int hz=44100;
    int samples = seconds*hz;
    using var output = new BinaryWriter(File.Create(path));
    output.Write("RIFF"u8); output.Write(36+samples*4); output.Write("WAVEfmt "u8);
    output.Write(16); output.Write((short)1); output.Write((short)2); output.Write(hz); output.Write(hz*4);
    output.Write((short)4); output.Write((short)16); output.Write("data"u8); output.Write(samples*4);
    for (int i=0;i<samples;i++)
    {
        var t=(double)i/hz;
        var amp = t is > 2.85 and < 3.15 ? gain : t > 4 ? gain/7 : 0;
        var pulse = (short)(Math.Sin(t*440*2*Math.PI)*amp*short.MaxValue);
        if (transients && i % 1100 == 0) pulse = short.MaxValue;
        output.Write(pulse);
        output.Write((short)-pulse);
    }
    return path;
}
