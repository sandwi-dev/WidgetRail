using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

// No providers, profile paths, web sessions or audio devices. Run only in the native exchange scenario.
internal sealed class NativePlayerWidget : Widget
{
    private WidgetPlayer player = new("occurrence-0", "First", "Fixture", true)
    {
        Volume = .8, CanPause = true, CanNext = true,
        PositionMilliseconds = 3000, DurationMilliseconds = 90000
    };
    private int callbacks;
    private int occurrence;

    public override WidgetView Render() => new(UI.Text($"Callbacks {callbacks}", "fixture.count"));

    protected override async ValueTask OnActivatedAsync(CancellationToken token)
    {
        if (!await PublishAsync(token)) throw new InvalidOperationException("Fixture activity was rejected.");
    }

    private async ValueTask<bool> PublishAsync(CancellationToken token) =>
        (await HostServices.Activity.SetAsync("fixture", new() { Player = player }, token)).Accepted;

    protected override async ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token)
    {
        callbacks++;
        if (LifecycleState != WidgetLifecycleState.Background || !player.Allows(request)) return false;
        player = request.Operation switch
        {
            WidgetPlayerOperation.SetVolume => player with { Volume = request.Value },
            WidgetPlayerOperation.SetMuted => player with { Muted = request.Value == 1 },
            WidgetPlayerOperation.Pause => player with { Playing = false, CanPause = false, CanPlay = true },
            WidgetPlayerOperation.Play => player with { Playing = true, CanPause = true, CanPlay = false },
            WidgetPlayerOperation.Next => player with
            {
                Key = $"occurrence-{++occurrence}", Title = "Second", CanPrevious = true, CanNext = false
            },
            WidgetPlayerOperation.Previous => player with
            {
                Key = $"occurrence-{++occurrence}", Title = "First", CanPrevious = false, CanNext = true
            },
            _ => throw new InvalidOperationException()
        };
        return await PublishAsync(token);
    }
}
