using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

// A separate process lets tests exercise actual launch, deadline and cleanup
// races without a delay switch in the shipping bridge or a real user profile.
var scenario = File.ReadAllText("widget-catalog.json");
using var exclusive = File.Open("owner", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
var first = !File.Exists("attempts");
File.AppendAllText("attempts", $"{Environment.ProcessId}\n");
if (scenario == "exit") return 42;
var delay = int.Parse(args[Array.IndexOf(args, "--accept-timeout-ms") + 1]) + 300;
if (scenario == "hang") await Task.Delay(60_000);
if (first && scenario == "late-pipe") await Task.Delay(delay);
using var pipe = new NamedPipeServerStream(args[Array.IndexOf(args, "--host-pipe") + 1],
    PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
using var reader = new BinaryReader(pipe);
using var writer = new BinaryWriter(pipe);
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
    await pipe.WaitForConnectionAsync(deadline.Token);
    var hello = Read();
    if (first && scenario == "late-hello") await Task.Delay(delay);
    Reply(hello, scenario == "reject" ? "rejected" : "hello-accepted");
    if (scenario != "reject") Reply(Read(), "acknowledged");
}
catch (Exception e) when (e is IOException or OperationCanceledException) { }
return 0;

JsonNode Read() => JsonNode.Parse(reader.ReadBytes(reader.ReadInt32()))!;
void Reply(JsonNode request, string type)
{
    request["type"] = type;
    request["payload"] = new JsonObject();
    var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
    writer.Write(bytes.Length);
    writer.Write(bytes);
}
