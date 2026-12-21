using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.Samples.MusicLibrary;

// Retry-After outlives the process. The saved key identifies an origin without
// storing an account path or token. Writes happen only on provider throttling.
[JsonSerializable(typeof(Dictionary<string,long>))]
internal sealed partial class CooldownJson : JsonSerializerContext;

internal sealed class ProviderCooldowns
{
    private readonly Dictionary<string,long> deadlines = [];
    private string? file;
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal void Load(string directory)
    {
        lock (deadlines)
        {
            file = Path.Combine(directory,"retry.json");
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8192) return;
                var saved = JsonSerializer.Deserialize(File.ReadAllBytes(file),CooldownJson.Default.DictionaryStringInt64);
                if (saved == null) return;
                foreach (var entry in saved.Take(64))
                    if (Guid.TryParseExact(entry.Key,"N",out _) && entry.Value>Now && entry.Value<=Now+86400000)
                        deadlines[entry.Key] = entry.Value;
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    internal bool Waiting(string host) => Remaining(host) > TimeSpan.Zero;

    internal TimeSpan Remaining(string scope)
    {
        lock (deadlines) return TimeSpan.FromMilliseconds(Math.Max(0,deadlines.GetValueOrDefault(Library.Id(scope))-Now));
    }

    internal void Record(string host, TimeSpan delay)
    {
        lock (deadlines)
        {
            foreach (var key in deadlines.Where(p=>p.Value<=Now).Select(p=>p.Key).ToArray()) deadlines.Remove(key);
            var id = Library.Id(host);
            if (deadlines.Count>=64 && !deadlines.ContainsKey(id)) return;
            deadlines[id] = Math.Max(deadlines.GetValueOrDefault(id), Now+(long)Math.Clamp(delay.TotalMilliseconds,1000,86400000));
            if (file == null) return;
            var temp = file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(deadlines,CooldownJson.Default.DictionaryStringInt64));
                File.Move(temp,file,true);
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temp); }
                catch(Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
