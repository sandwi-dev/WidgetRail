using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;

namespace WidgetRail.WidgetPresentationSession.Tests;

[TestClass]
public sealed class BridgeStartupTests
{
    [TestMethod]
    [DataRow("normal", 1)]
    [DataRow("late-pipe", 2)]
    [DataRow("late-hello", 2)]
    public async Task ConnectsWithoutUserRetry(string scenario, int attempts)
    {
        using var fixture = new Fixture(scenario);
        await using var bridge = await OwnedBridgeProcess.StartAsync(fixture.Options);
        Assert.AreEqual(attempts, fixture.Attempts.Length);
        Assert.AreEqual(bridge.ProcessId.ToString(), fixture.Attempts[^1]);
        Assert.AreEqual($"bridge-{attempts}-handshake", fixture.Phases.Last());
        if (attempts == 2)
        {
            Assert.IsTrue(fixture.Phases.Contains("bridge-1-timeout"));
            Assert.IsTrue(fixture.Phases.IndexOf("bridge-1-cleaned") is var cleanup &&
                cleanup >= 0 && cleanup < fixture.Phases.IndexOf("bridge-2-launch"));
            Assert.AreEqual(scenario == "late-hello", fixture.Phases.Contains("bridge-1-pipe-connected"));
        }
    }

    [TestMethod]
    public async Task PermanentHangIsBoundedAndLeavesNoOwner()
    {
        using var fixture = new Fixture("hang");
        await Assert.ThrowsExactlyAsync<BridgeConnectionTimeoutException>(() =>
            OwnedBridgeProcess.StartAsync(fixture.Options).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.AreEqual(2, fixture.Attempts.Length);
        Assert.AreEqual("bridge-2-cleaned", fixture.Phases.Last());
        fixture.AssertOwnerReleased();
    }

    [TestMethod]
    public async Task QuitDuringHandshakeSuppressesRecovery()
    {
        using var fixture = new Fixture("late-hello");
        using var lifetime = new CancellationTokenSource();
        var options = fixture.Options with
        {
            StartupDiagnostic = stage => { if (stage == "bridge-1-pipe-connected") lifetime.Cancel(); },
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => OwnedBridgeProcess.StartAsync(options, lifetime.Token));
        Assert.AreEqual(1, fixture.Attempts.Length);
    }

    [TestMethod]
    public async Task RejectAndEarlyExitAreTerminal()
    {
        using var reject = new Fixture("reject");
        await Assert.ThrowsExactlyAsync<BridgeProtocolException>(() => OwnedBridgeProcess.StartAsync(reject.Options));
        Assert.AreEqual(1, reject.Attempts.Length);
        using var exit = new Fixture("exit");
        var failure = await Assert.ThrowsExactlyAsync<IOException>(() => OwnedBridgeProcess.StartAsync(exit.Options));
        StringAssert.Contains(failure.Message, "code 42");
        Assert.AreEqual(1, exit.Attempts.Length);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wrail-startup-");
        internal BridgeProcessOptions Options { get; }
        internal List<string> Phases { get; } = [];
        internal string[] Attempts => File.ReadAllLines(Path.Combine(root.FullName, "attempts"));

        internal Fixture(string scenario)
        {
            var directory = root.CreateSubdirectory("runtime/Bridge");
            foreach (var name in new[] { "exe", "dll", "runtimeconfig.json", "deps.json" })
            {
                var file = "BridgeStartupFixture." + name;
                File.Copy(Path.Combine(AppContext.BaseDirectory, file),
                    Path.Combine(directory.FullName, name == "exe" ? "WidgetBridge.exe" : file));
            }
            File.WriteAllText(Path.Combine(root.FullName, "widget-catalog.json"), scenario);
            Options = new(root.FullName, root.FullName, root.FullName)
            {
                ConnectTimeout = TimeSpan.FromMilliseconds(1200),
                RetryConnectionTimeout = true,
                StartupDiagnostic = Phases.Add,
            };
        }

        internal void AssertOwnerReleased()
        {
            // The fixture holds this file exclusively until its process exits.
            using var owner = File.Open(Path.Combine(root.FullName, "owner"), FileMode.Open, FileAccess.Read, FileShare.None);
        }

        public void Dispose()
        {
            // Windows can briefly deny deletion of the executable image after
            // process exit. Only retry file cleanup, never the owner assertion.
            for (var attempt = 0; ; ++attempt)
            {
                try { root.Delete(recursive: true); return; }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}
