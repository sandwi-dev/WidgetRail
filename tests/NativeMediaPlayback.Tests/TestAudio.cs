using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

internal static class TestAudio
{
    internal const int SampleRate = 44100;
    // Silent PCM, encoded by Windows. No downloaded media, external tools or device volume changes.
    public static async Task<string> CreateAsync(string directory)
    {
        string path = Path.Combine(directory, "silence.wav");
        const int rate = SampleRate, length = rate * 2 * 4;
        using (var output = new BinaryWriter(File.Create(path)))
        {
            output.Write("RIFF"u8);
            output.Write(length + 36);
            output.Write("WAVEfmt "u8);
            output.Write(16);
            output.Write((short)1);
            output.Write((short)1);
            output.Write(rate);
            output.Write(rate * 2);
            output.Write((short)2);
            output.Write((short)16);
            output.Write("data"u8);
            output.Write(length);
            output.Write(new byte[length]);
        }
        return await EncodeAsync(directory, "m4a", MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium));
    }

    internal static async Task<string> EncodeAsync(string directory, string extension, MediaEncodingProfile profile)
    {
        var input = await StorageFile.GetFileFromPathAsync(Path.Combine(directory, "silence.wav"));
        var folder = await StorageFolder.GetFolderFromPathAsync(directory);
        var outputFile = await folder.CreateFileAsync("silence." + extension);
        var job = await new MediaTranscoder().PrepareFileTranscodeAsync(input, outputFile, profile);
        if (!job.CanTranscode) throw new InvalidOperationException(extension + " encode failed: " + job.FailureReason);
        await job.TranscodeAsync();
        return outputFile.Path;
    }
}
