using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

/// <summary>One shell destination and input/focus lifetime for every media renderer.</summary>
internal sealed partial class MediaFullscreenLayer : Grid
{
    private static readonly DependencyProperty HostProperty = DependencyProperty.RegisterAttached(
        "MediaFullscreenHost", typeof(MediaFullscreenLayer), typeof(MediaFullscreenLayer), new PropertyMetadata(null));
    private Presentation? current;
    private long generation;
    private readonly HashSet<ControllerButton> ownedButtons = [];
    private readonly Grid parking = new() { Visibility = Visibility.Collapsed };
    private IDisposable? theme;
    private bool closing;
    private PresentationLayers? layers;
    private readonly HashSet<MediaPresentationStage> stages = [];
    internal bool IsTransitioning { get; private set; }
    internal bool IsClosing => closing;
    // Reparenting focused chrome can cause native fallback focus before restoration.
    internal bool IsRestoringFocus { get; private set; }
    internal bool IsOpen => current is not null;
    internal object? Owner => current?.Owner;
    internal Func<bool>? CanRestoreFocus { get; set; }
#if ENABLE_WIDGET_VALIDATION
    internal Action<string>? TraceForValidation { get; set; }
#endif
    internal event Action? Changed;

    internal sealed record ReturnMotion(FrameworkElement Target, WidgetMotionPose From, WidgetMotionPose To);

    internal sealed record Presentation(object Owner, FrameworkElement Content,
        Func<ControllerButton, ControllerEventPhase, bool> Handle,
        Action<FocusNavigationDirection> Navigate, Action Focus, Action Restore, Action ReturnFocus,
        Func<short, short, bool>? AnalogMove = null, Action? Settled = null,
        Rect? Origin = null, Action? Prepare = null, FrameworkElement[]? Chrome = null,
        bool UseXamlTransform = false, Func<Rect?>? MediaBounds = null, FrameworkElement? MotionContent = null,
        Func<short, short, bool>? PointerMove = null, Func<Task>? BeforeDetach = null, Action? Detach = null,
        Action<FocusNavigationDirection, bool>? RepeatedNavigate = null, Func<Rect?>? ReturnOrigin = null,
        Func<Rect, ReturnMotion?>? PrepareReturn = null)
    {
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal MediaFullscreenLayer()
    {
        NativeMotionVisibility.Prepare(this);
        IsHitTestVisible = false;
        Children.Add(parking);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        InitializeTransition();
        AutomationProperties.SetAutomationId(this, "Overlay.MediaFullscreenLayer");
        Loaded += (_, _) => { theme?.Dispose(); theme = NativePopupTheme.FullscreenMedia(this); };
        Unloaded += (_, _) => { Close(restoreFocus: false); theme?.Dispose(); theme = null; };
    }

    internal void Attach(Grid root)
    {
        root.SetValue(HostProperty, this);
        layers = PresentationLayers.Attach(root);
        Children.Remove(backdrop);
        layers.Add(backdrop, PresentationLayer.FullscreenBackdrop);
        layers.Add(this, PresentationLayer.FullscreenChrome);
        // Media and its chrome are sibling paint layers, but share one input
        // boundary. A focused native video must obey Escape/transition gating too.
        root.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape && IsOpen) { args.Handled = true; Close(); }
        };
        root.PreviewKeyDown += (_, args) =>
        {
            if (!IsTransitioning) return;
            args.Handled = true;
            if (args.Key == Windows.System.VirtualKey.Escape) Close();
        };
    }
    internal void Park(FrameworkElement content) => parking.Children.Add(content);
    internal MediaPresentationStage CreateMediaStage(double aspectRatio)
    {
        var stage = new MediaPresentationStage(aspectRatio);
        if (layers is null) throw new InvalidOperationException("Attach the presentation host before creating resident media.");
        layers.Add(stage, PresentationLayer.ContentMedia);
        stages.Add(stage);
        stage.Released = () => stages.Remove(stage);
        stage.SetCovered(IsOpen);
        return stage;
    }
    internal static MediaFullscreenLayer? Find(DependencyObject source)
    {
        for (DependencyObject? item = source; item is not null; item = VisualTreeHelper.GetParent(item))
            if (item.GetValue(HostProperty) is MediaFullscreenLayer layer) return layer;
        return null;
    }

    internal Task ShowAsync(Presentation presentation)
    {
        if (IsOpen) throw new InvalidOperationException("A media presentation is already expanded.");
        var version = ++generation;
        current = presentation;
        IsRestoringFocus = false;
        foreach (var stage in stages)
            stage.SetCovered(!ReferenceEquals(stage, presentation.MotionContent));
        IsTransitioning = true;
        try
        {
            // Claim fullscreen ownership before detaching focused inline controls;
            // native fallback focus must not become an unrelated shell action.
            presentation.Detach?.Invoke();
            presentation.Content.IsHitTestVisible = false;
            var name = AutomationProperties.GetName(presentation.Owner as DependencyObject ?? presentation.Content);
            AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(name) ? "Fullscreen media" : name);
            if (ReferenceEquals(presentation.Content.Parent, parking)) parking.Children.Remove(presentation.Content);
            Children.Add(presentation.Content);
            IsHitTestVisible = true;
            backdrop.Visibility = Visibility.Visible;
            Changed?.Invoke();
            UpdateLayout();
            PrepareEntrance(presentation, version);
            return presentation.Completion.Task;
        }
        catch
        {
            Close(restoreFocus: false);
            throw;
        }
    }

    /// <summary>Retarget settled media paint while preserving the fullscreen owner and input boundary.</summary>
    internal void UpdateMedia(object owner, bool useXamlTransform, Func<Rect?>? bounds, FrameworkElement? motionContent, FrameworkElement[]? chrome = null)
    {
        if (current is not { } presentation || !ReferenceEquals(presentation.Owner, owner) || IsTransitioning) return;
        ResetTransition();
        current = presentation with { UseXamlTransform = useXamlTransform, MediaBounds = bounds, MotionContent = motionContent, Chrome = chrome ?? presentation.Chrome };
        foreach (var stage in stages) stage.SetCovered(!ReferenceEquals(stage, motionContent));
    }

    internal void Close(bool restoreFocus = true)
    {
#if ENABLE_WIDGET_VALIDATION
        TraceForValidation?.Invoke($"close restore={restoreFocus} allowed={CanRestoreFocus?.Invoke()} current={current is not null} closing={closing} callers=" + string.Join('/', new System.Diagnostics.StackTrace(1, false).GetFrames().Take(4).Select(frame => frame.GetMethod()?.Name)));
#endif
        if (current is not { } previous) return;
        if (closing && restoreFocus) return;
        var version = ++generation;
        closing = true;
        IsTransitioning = true;
        previous.Content.IsHitTestVisible = false;
        // In-tree gallery media inherits input gating from Content. Only a
        // separately hosted embedded stage needs its own pointer boundary.
        if (previous.MotionContent is MediaPresentationStage media) media.IsHitTestVisible = false;
        Changed?.Invoke();
        if (previous.ReturnOrigin is not null && restoreFocus) UpdateLayout();
        if (restoreFocus && !entranceQueued && IsLoaded && CanRestoreFocus?.Invoke() != false)
            _ = CloseTransitionAsync(previous, version);
        else _ = ReleaseAndCloseAsync(previous, version, restoreFocus);
    }

    private async Task ReleaseAndCloseAsync(Presentation previous, long version, bool restoreFocus)
    {
        if (version != generation || !ReferenceEquals(current, previous)) return;
        try { if (previous.BeforeDetach is { } release) await release(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("expanded-presentation-release", error); }
        CompleteClose(previous, version, restoreFocus);
    }

    private void CompleteClose(Presentation previous, long version, bool restoreFocus)
    {
        if (version != generation || !ReferenceEquals(current, previous)) return;
        IsRestoringFocus = true;
        var queued = false;
        try
        {
            ResetTransition();
            current = null;
            // The layer stays attached for future presentations. Leaving its
            // UI Automation name set exposes the last title in other widgets.
            ClearValue(AutomationProperties.NameProperty);
            closing = false;
            IsTransitioning = false;
            previous.Content.IsHitTestVisible = true;
            Children.Remove(previous.Content);
            IsHitTestVisible = false;
            backdrop.Visibility = Visibility.Collapsed;
            previous.Restore();
            foreach (var stage in stages) stage.SetCovered(false);
            Changed?.Invoke();
            queued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
#if ENABLE_WIDGET_VALIDATION
                TraceForValidation?.Invoke($"closed restore={restoreFocus} generation={generation == version} empty={current is null} allowed={CanRestoreFocus?.Invoke()}");
#endif
                try
                {
                    if (generation == version || !ReferenceEquals(current?.Owner, previous.Owner)) previous.Settled?.Invoke();
                    if (restoreFocus && generation == version && current is null && CanRestoreFocus?.Invoke() != false)
                        previous.ReturnFocus();
                }
                finally { FinishRestore(); }
            });
        }
        finally { if (!queued) FinishRestore(); }

        void FinishRestore()
        {
            if (generation == version) IsRestoringFocus = false;
            previous.Completion.TrySetResult();
        }
    }

    internal void FocusContent() { if (!IsTransitioning) current?.Focus(); }
    internal void MoveFocus(FocusNavigationDirection direction, bool repeated = false)
    {
        if (IsTransitioning || current is not { } presentation) return;
        if (presentation.RepeatedNavigate is { } navigate) navigate(direction, repeated);
        else presentation.Navigate(direction);
    }
    internal bool MoveAnalog(short x, short y) => !IsTransitioning && current?.AnalogMove?.Invoke(x, y) == true;
    internal bool MovePointer(short x, short y) => !IsTransitioning && current?.PointerMove?.Invoke(x, y) == true;
    internal bool Route(ControllerButton button, ControllerEventPhase phase)
    {
        if (phase == ControllerEventPhase.Released && ownedButtons.Remove(button))
        { current?.Handle(button, phase); return true; }
        if (current is not { } active) return false;
        if (phase == ControllerEventPhase.Pressed) ownedButtons.Add(button);
        if (IsTransitioning)
        {
            if (!closing && phase == ControllerEventPhase.Pressed && button is ControllerButton.B or ControllerButton.RightStick) Close();
            return true;
        }
        if (!active.Handle(button, phase) && button == ControllerButton.B && phase == ControllerEventPhase.Pressed) Close();
        return true;
    }
}
