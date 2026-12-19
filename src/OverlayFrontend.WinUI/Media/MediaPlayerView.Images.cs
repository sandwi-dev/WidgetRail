using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    private readonly Grid imageCanvas = new();
    private readonly ScrollViewer imageViewport = new()
    {
        ZoomMode = ZoomMode.Enabled, MinZoomFactor = .1f, MaxZoomFactor = 8,
        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Enabled,
        IsTabStop = true, UseSystemFocusVisuals = true, Visibility = Visibility.Collapsed,
    };
    private readonly Grid imageTools = new() { ColumnSpacing = 8, RowSpacing = 8, Padding = new(8),
        HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly Button zoomOut = new() { Content = "−" };
    private readonly Button zoomIn = new() { Content = "+" };
    private readonly Button imageFit = new() { Content = "Fit" };
    private readonly TextBlock imageZoom = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button imageExpand = new() { Content = new SymbolIcon(Symbol.FullScreen) };
    private Control[] imageControls = [];
    private string ImageActionLabel => XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is Control focused && imageControls.Contains(focused)
        ? AutomationProperties.GetName(focused) : "Fit image";

    private void InitializeImages()
    {
        // Give the image a finite layout slot. ScrollViewer otherwise measures
        // its direct image content for scrolling, leaving aspect-fit pixels at
        // the leading edge even when content alignment is Center.
        imageCanvas.Children.Add(image);
        imageViewport.Content = imageCanvas;
        imageViewport.GettingFocus += (_, args) =>
        {
            if (!ReferenceEquals(args.NewFocusedElement, imageViewport) || (!IsExpanded && !IsCarouselImagePreview)) return;
            if (!IsExpanded || !args.TrySetNewFocusedElement(imageFit)) args.TryCancel();
        };
        imageViewport.Loaded += CompletePendingImageViewportRestore;
        imageViewport.PreviewKeyDown += (_, _) => { if (input) ClearPendingImageViewportRestore(); };
        // Image replacement disables the zoom toolbar while decoding. Park
        // keyboard focus on the persistent pager so the next key still works.
        imageFit.PreviewKeyDown += PageImage;
        galleryControls.PreviewKeyDown += PageImage;
        void PageImage(object sender, KeyRoutedEventArgs args)
        {
            if (args.Handled || !input || !IsExpanded || !HasGallery || !IsImage ||
                imageViewport.ZoomFactor > 1 || Input.GamepadKeyBoundary.Owns(this, args) ||
                args.Key is not (Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)) return;
            args.Handled = true;
            if (args.KeyStatus.WasKeyDown) return;
            var previous = args.Key == Windows.System.VirtualKey.Left;
            var arrow = previous ? galleryPrevious : galleryNext;
            if (!arrow.IsEnabled) return;
            arrow.Focus(FocusState.Keyboard);
            SelectGalleryOffset(previous ? -1 : 1);
        }
        imageViewport.SizeChanged += (_, _) =>
        {
            imageCanvas.Width = Math.Max(1, imageViewport.ActualWidth);
            imageCanvas.Height = Math.Max(1, imageViewport.ActualHeight);
            UpdateImageZoomLabel();
            TraceImageViewportState("size-changed", null, null, null);
        };
        imageControls = [zoomOut, zoomIn, imageFit, imageExpand, imagePlay];
        Label(zoomOut, "Zoom out", "MediaPlayer.Image.ZoomOut");
        Label(zoomIn, "Zoom in", "MediaPlayer.Image.ZoomIn");
        Label(imageFit, "Fit image", "MediaPlayer.Image.Fit", showToolTip: false);
        Label(imageExpand, "Expand image", "MediaPlayer.Image.Expand");
        AutomationProperties.SetName(imageViewport, "Image · use triggers to zoom, right stick to pan, and left stick or D-pad to navigate");
        AutomationProperties.SetAutomationId(imageViewport, "MediaPlayer.Image.Viewport");
        foreach (var control in imageControls)
        {
            control.MinHeight = 44; control.MinWidth = 44; control.IsTabStop = true;
            control.UseSystemFocusVisuals = true;
            imageTools.Children.Add(control);
            control.GotFocus += (_, _) => { rememberedControl = control; InteractionChanged?.Invoke(); };
        }
        imageTools.Children.Add(imageZoom);
        imageTools.SizeChanged += (_, _) => LayoutImageTools();
        body.SizeChanged += (_, _) => LayoutImageTools();
        imageViewport.ViewChanged += (_, _) => UpdateImageZoomLabel();
        imageViewport.PointerWheelChanged += (_, args) =>
        {
            if (!input) return;
            ZoomImage(args.GetCurrentPoint(imageViewport).Properties.MouseWheelDelta > 0 ? 1 : -1);
            args.Handled = true;
        };
        imageViewport.PointerPressed += (_, args) =>
        {
            if (input) { ClearPendingImageViewportRestore(); EnterCurrentChrome(); }
            // Leave touch manipulation/pinch to ScrollViewer's native gesture path.
            if (!input || args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
                !args.GetCurrentPoint(imageViewport).Properties.IsLeftButtonPressed) return;
            if (!IsExpanded) imageViewport.Focus(FocusState.Pointer);
            imageDrag = args.GetCurrentPoint(imageViewport).Position;
            imageDragOffset = new(imageViewport.HorizontalOffset, imageViewport.VerticalOffset);
            imageViewport.CapturePointer(args.Pointer); args.Handled = true;
        };
        imageViewport.PointerMoved += (_, args) =>
        {
            if (imageDrag is not { } start || !input) return;
            var point = args.GetCurrentPoint(imageViewport).Position;
            imageViewport.ChangeView(Math.Max(0, imageDragOffset.X + start.X - point.X), Math.Max(0, imageDragOffset.Y + start.Y - point.Y), null, true);
            args.Handled = true;
        };
        imageViewport.PointerReleased += (_, args) =>
        {
            if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            imageDrag = null; imageViewport.ReleasePointerCapture(args.Pointer);
        };
        imageViewport.PointerCaptureLost += (_, _) => imageDrag = null;
        zoomOut.Click += (_, _) => ZoomImage(-1);
        zoomIn.Click += (_, _) => ZoomImage(1);
        imageFit.Click += (_, _) => FitImage();
        imageExpand.Click += async (_, _) => await ToggleExpandedAsync();
        imagePlay.Click += (_, _) => ToggleImageAnimation();
    }

    private int imageToolsLayoutCount;
    private void LayoutImageTools()
    {
        var visible = imageTools.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        var availableWidth = Math.Max(0, body.ActualWidth - (IsExpanded ? 48 : 0) - 16);
        var columns = Math.Clamp((int)(availableWidth / (80 * Math.Max(1, imageFit.FontSize / 14))), 2, Math.Max(2, visible.Length));
        if (imageTools.ColumnDefinitions.Count == columns && imageToolsLayoutCount == visible.Length) return;
        imageToolsLayoutCount = visible.Length;
        imageTools.ColumnDefinitions.Clear(); imageTools.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++) imageTools.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        for (var i = 0; i < (visible.Length + columns - 1) / columns; i++) imageTools.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var i = 0; i < visible.Length; i++) { Grid.SetColumn(visible[i], i % columns); Grid.SetRow(visible[i], i / columns); }
    }

    private Windows.Foundation.Point? imageDrag;
    private Windows.Foundation.Point imageDragOffset;
    private long lastImagePan;
    internal bool PanImage(short x, short y)
    {
        if (!input || !IsImage || XamlRoot is null || (!IsExpanded && !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), imageViewport)))
        { lastImagePan = 0; return false; }
        if (Math.Abs((int)x) > 5898 || Math.Abs((int)y) > 5898) ClearPendingImageViewportRestore();
        // Consume at Fit too: a pan gesture must not scroll the containing page.
        if (imageViewport.ScrollableWidth < 1 && imageViewport.ScrollableHeight < 1)
        { lastImagePan = 0; return true; }
        var now = Environment.TickCount64;
        var elapsed = lastImagePan == 0 ? 0 : Math.Clamp((now - lastImagePan) / 1000d, 0, .05);
        lastImagePan = now;
        static double Axis(short raw) => Math.Abs(raw / 32768d) < .18 ? 0 : Math.Sign(raw) * (Math.Abs(raw / 32768d) - .18) / .82;
        imageViewport.ChangeView(Math.Clamp(imageViewport.HorizontalOffset + Axis(x) * elapsed * 700, 0, imageViewport.ScrollableWidth),
            Math.Clamp(imageViewport.VerticalOffset - Axis(y) * elapsed * 700, 0, imageViewport.ScrollableHeight), null, true);
        return true;
    }
    private double ImageFitScale => resolved is { Width: > 0, Height: > 0 }
        ? Math.Min(Math.Max(1, imageCanvas.Width) / resolved.Width, Math.Max(1, imageCanvas.Height) / resolved.Height) : 1;
    private sealed record ImageViewportMemory(bool Fit, double Scale, double X, double Y, CancellationToken Lifetime);
    private sealed record PendingImageViewportRestore(ImageViewportMemory Memory, MediaFullscreenLayer? Placement);
    private PendingImageViewportRestore? pendingImageViewportRestore;
    private ImageViewportMemory? RememberImageViewport()
    {
        if (!IsImage || resolved is not { Width: > 0, Height: > 0 }) return null;
        var zoom = imageViewport.ZoomFactor;
        var scale = ImageFitScale;
        var x = (imageViewport.HorizontalOffset + imageViewport.ViewportWidth / 2 - (imageCanvas.Width - resolved.Width * scale) * zoom / 2) / (resolved.Width * scale * zoom);
        var y = (imageViewport.VerticalOffset + imageViewport.ViewportHeight / 2 - (imageCanvas.Height - resolved.Height * scale) * zoom / 2) / (resolved.Height * scale * zoom);
        if (imageViewport.ScrollableWidth < 1) x = .5;
        if (imageViewport.ScrollableHeight < 1) y = .5;
        return new(Math.Abs(zoom - 1) < .01, scale * zoom, x, y, lifetime.Token);
    }
    private bool ImageViewportMemoryIsCurrent(ImageViewportMemory memory) =>
        !disposed && active && input && IsImage && !memory.Lifetime.IsCancellationRequested && memory.Lifetime == lifetime.Token;
    private ImageViewportMemory? CaptureImageViewportForPlacement() =>
        pendingImageViewportRestore is { } pending && ReferenceEquals(pending.Placement, expandedHost) && ImageViewportMemoryIsCurrent(pending.Memory)
            ? pending.Memory : RememberImageViewport();
    private void ClearPendingImageViewportRestore()
    {
        pendingImageViewportRestore = null;
        imageViewport.LayoutUpdated -= CompletePendingImageViewportRestore;
    }
    private void RestoreImageViewport(ImageViewportMemory? memory)
    {
        ClearPendingImageViewportRestore();
        if (memory is null || !ImageViewportMemoryIsCurrent(memory) || resolved is not { Width: > 0, Height: > 0 }) return;
        pendingImageViewportRestore = new(memory, expandedHost);
        CompletePendingImageViewportRestore(null, null!);
    }
    private void CompletePendingImageViewportRestore(object? sender, object args)
    {
        if (pendingImageViewportRestore is not { } pending) return;
        if (!ImageViewportMemoryIsCurrent(pending.Memory) || !ReferenceEquals(pending.Placement, expandedHost) ||
            resolved is not { Width: > 0, Height: > 0 } currentImage)
        { ClearPendingImageViewportRestore(); return; }
        // ScrollViewer can accept ChangeView while detached, then discard it on
        // Loaded. Keep the exact source/placement checkpoint until native layout
        // is ready; later input or retirement revokes it instead of retrying it.
        if (!imageViewport.IsLoaded || imageViewport.ActualWidth <= 0 || imageViewport.ActualHeight <= 0 ||
            imageViewport.ViewportWidth <= 0 || imageViewport.ViewportHeight <= 0)
        {
            imageViewport.LayoutUpdated -= CompletePendingImageViewportRestore;
            imageViewport.LayoutUpdated += CompletePendingImageViewportRestore;
            TraceImageViewportState("restore-awaiting-layout", pending.Memory.Scale, null, null);
            return;
        }
        var memory = pending.Memory;
        ClearPendingImageViewportRestore();
        if (memory.Fit) { FitImage(); TraceImageViewportState("restore-fit", memory.Scale, 1, null); return; }
        var scale = ImageFitScale;
        var zoom = (float)Math.Clamp(memory.Scale / scale, imageViewport.MinZoomFactor, imageViewport.MaxZoomFactor);
        var x = ((imageCanvas.Width - currentImage.Width * scale) / 2 + memory.X * currentImage.Width * scale) * zoom - imageViewport.ViewportWidth / 2;
        var y = ((imageCanvas.Height - currentImage.Height * scale) / 2 + memory.Y * currentImage.Height * scale) * zoom - imageViewport.ViewportHeight / 2;
        var accepted = imageViewport.ChangeView(Math.Max(0, x), Math.Max(0, y), zoom, true);
        TraceImageViewportState("restore-scale", memory.Scale, zoom, accepted);
    }
    partial void TraceImageViewportState(string phase, double? expectedScale, float? targetZoom, bool? changeAccepted);
    private void UpdateImageZoomLabel() => imageZoom.Text = $"{ImageFitScale * imageViewport.ZoomFactor * (XamlRoot?.RasterizationScale ?? 1):P0}";

    private void FitImage() { ClearPendingImageViewportRestore(); imageViewport.ChangeView(0, 0, 1, disableAnimation: true); UpdateImageZoomLabel(); }
    private void ZoomImage(int direction)
    {
        if (!input || !IsImage) return;
        ClearPendingImageViewportRestore();
        var old = imageViewport.ZoomFactor;
        var next = Math.Clamp(old * (direction > 0 ? 1.2f : 1 / 1.2f), imageViewport.MinZoomFactor, imageViewport.MaxZoomFactor);
        var x = (imageViewport.HorizontalOffset + imageViewport.ViewportWidth / 2) * next / old - imageViewport.ViewportWidth / 2;
        var y = (imageViewport.VerticalOffset + imageViewport.ViewportHeight / 2) * next / old - imageViewport.ViewportHeight / 2;
        imageViewport.ChangeView(Math.Max(0, x), Math.Max(0, y), next, disableAnimation: true);
    }
    private void ActivateImageControl()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (ReferenceEquals(focused, zoomOut)) ZoomImage(-1);
        else if (ReferenceEquals(focused, zoomIn)) ZoomImage(1);
        else if (ReferenceEquals(focused, imageExpand)) _ = ToggleExpandedAsync();
        else if (ReferenceEquals(focused, imagePlay)) ToggleImageAnimation();
        else FitImage();
    }
    private bool MoveImageFocus(FocusNavigationDirection direction)
    {
        if (!input || XamlRoot is null || IsCarouselImagePreview) return false;
        RevealImageControls();
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (ReferenceEquals(focused, imageViewport) || ReferenceEquals(focused, this))
            return direction == FocusNavigationDirection.Down ? imageFit.Focus(FocusState.Keyboard) : IsExpanded;
        if (direction == FocusNavigationDirection.Up) return IsExpanded || imageViewport.Focus(FocusState.Keyboard);
        var index = Array.IndexOf(imageControls, focused as Control);
        var next = index + (direction == FocusNavigationDirection.Left ? -1 : 1);
        if (direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right && next >= 0 && next < imageControls.Length)
            return imageControls[next].Focus(FocusState.Keyboard);
        return IsExpanded;
    }
    private bool HandleImage(ControllerButton button, ControllerEventPhase phase)
    {
        if (IsCarouselImagePreview)
        {
            if (button != ControllerButton.RightStick) return false;
            if (phase == ControllerEventPhase.Pressed) _ = ToggleExpandedAsync();
            return true;
        }
        if (HasImageAnimation && button == ControllerButton.X)
        { if (phase == ControllerEventPhase.Pressed) ToggleImageAnimation(); return true; }
        if (button is not (ControllerButton.A or ControllerButton.LeftTrigger or ControllerButton.RightTrigger or ControllerButton.LeftBumper or ControllerButton.RightBumper or ControllerButton.RightStick)) return IsExpanded;
        if (phase == ControllerEventPhase.Released) return true;
        RevealImageControls();
        if (button == ControllerButton.LeftTrigger) ZoomImage(-1);
        else if (button == ControllerButton.RightTrigger) ZoomImage(1);
        else if (phase == ControllerEventPhase.Pressed)
        {
            if (button == ControllerButton.A) ActivateImageControl();
            if (button == ControllerButton.LeftBumper) FitImage();
            if (button == ControllerButton.RightBumper)
                (IsExpanded || ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), imageViewport) ? (Control)imageFit : imageViewport).Focus(FocusState.Keyboard);
            if (button == ControllerButton.RightStick) _ = ToggleExpandedAsync();
        }
        return true;
    }
}
