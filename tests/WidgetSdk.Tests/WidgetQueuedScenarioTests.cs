using WidgetRail.WidgetSdk;

internal static class WidgetQueuedScenarioTests
{
    public static async Task Run()
    {
        var probe = new Probe();
        var result = await new WidgetScenario("queued", new(probe, new WidgetTestHostServicesBuilder().Build()))
            .Activate()
            .Press("block", "hold")
            .Wait("entered", token => new(probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token)))
            .Press("clicked", "row")
            .Wait("replace", _ => { probe.RowRevision++; probe.Release.SetResult(); return ValueTask.CompletedTask; })
            .WaitForActions("drain")
            .ExpectText("stale", "status", "0")
            .Press("disabled", "off", expectedAccepted: false)
            .Press("fresh", "row")
            .WaitForActions("end")
            .ExpectText("played", "status", "1")
            .Deactivate()
            .RunAsync();
        if (!result.Passed) throw new Exception(string.Join(", ", result.Steps.Where(s => !s.Passed)));
    }

    private sealed class Probe : Widget
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int RowRevision;
        private int _count;
        private readonly WidgetCollectionItems<int> _rows = new(i => new($"item.{i}"),
            (_, actions) => UI.Button("Play", actions.Bind("play"), "row"));
        public override WidgetView Render() => new(UI.Stack("root",
            UI.Button("Hold", "hold", "hold"), _rows.Capture([RowRevision])[0],
            UI.Button("Disabled", "off", "off").Disabled(true), UI.Text(_count.ToString(), "status")));
        public override async ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
        {
            if (action.ActionId == "hold")
            {
                Entered.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            else if (_rows.TryResolve(action.ActionId, [RowRevision], out _)) _count++;
        }
    }
}
