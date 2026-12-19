using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

internal static class TestAudio
{
    // Silent PCM, encoded by Windows. No downloaded media, external tools or device volume changes.
    public static async Task<string> CreateAsync(string directory)
    {
        string path = Path.Combine(directory, "silence.wav");
        const int rate = 44100, length = rate * 2 * 4;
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
        var input = await StorageFile.GetFileFromPathAsync(path);
        var folder = await StorageFolder.GetFolderFromPathAsync(directory);
        var outputFile = await folder.CreateFileAsync("silence.m4a");
        var job = await new MediaTranscoder().PrepareFileTranscodeAsync(input, outputFile,
            MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium));
        if (!job.CanTranscode) throw new InvalidOperationException("AAC encode failed: " + job.FailureReason);
        await job.TranscodeAsync();
        return outputFile.Path;
    }
}
