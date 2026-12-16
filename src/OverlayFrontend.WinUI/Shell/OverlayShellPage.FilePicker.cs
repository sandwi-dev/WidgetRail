using WidgetRail.OverlayFrontend.WinUI.Browser;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using System.Globalization;
using WidgetRail.Internal;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private Task? filePickerPump, choosingWidgetFiles;
    private Func<WidgetRail.OverlayPlatformClient.ControllerFrame, bool>? identifyButton;

    private async Task PumpFilePickersAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(350));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                if (choosingWidgetFiles is { IsCompleted: false } || HostChoiceActive || LocalInstallActive || SystemFilePickerOpen) continue;
                try
                {
                    var next = await owner!.Session.TakeFilePickerAsync(lifetime.Token);
                    if (next.Prompt is { } request) choosingWidgetFiles = ChooseWidgetFilesAsync(request);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
                catch (Exception error) when (BridgeDisconnected && error is not OutOfMemoryException) { break; }
                catch (Exception error) when (error is not OutOfMemoryException)
                { if (!retired) Diagnostics.FrontendFailureLog.Current.Write("file-picker-pump", error); }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task ChooseWidgetFilesAsync(BridgeFilePickerPrompt request)
    {
        var paths = Array.Empty<string>();
        string? windowMatch = null;
        ControllerButton? button = null, output = null;
        var session = owner!.Session;
        var selection = selectionVersion;
        var sourcePin = PinnedInputActive && pinned?.WidgetId == request.WidgetId ? pinned : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cancellation.CancelAfter(TimeSpan.FromSeconds(115));
        var token = cancellation.Token;
        Task? monitor = null;
        bool CurrentOwner() => !retired && visible && ReferenceEquals(owner?.Session, session) && (sourcePin is not null
            ? ReferenceEquals(pinned, sourcePin) && sourcePin.IsCurrent && PinnedInputActive
            : activeWidget == request.WidgetId && selectionVersion == selection);
        async Task<bool> Current() => CurrentOwner() && await session.IsFilePickerCurrentAsync(request.RequestId, token) && CurrentOwner();
        try
        {
            if (!CurrentOwner() || sourcePin is null && (!foreground || !interactive) || HostChoiceActive || LocalInstallActive || SystemFilePickerOpen ||
                !await Current()) return;
            var root = sourcePin is null ? XamlRoot : sourcePin.Window.AutomationRoot.XamlRoot;
            if (root is null) return;
            monitor = MonitorAsync();
            if (request.IsButtonChoice)
            {
                if (sourcePin is not null || request.WidgetId != "controller-mapper") return;
                var prompt = request.ButtonPrompt ?? new();
                ControllerButton? source = prompt.Source, candidate = null;
                ControllerButtonChoice? result = null;
                var sony = WidgetControllerPrompts.PlayStation;
                var cancel = sony ? "Options" : "Menu";
                var manual = sony ? "Create" : "View";
                var chord = false;
                var sawController = false;
                try
                {
                    await ShowHostChoiceAsync(prompt.Remap ? "Remap button" : "Identify button", "", [], token,
                        configure: dialog =>
                        {
                            var instruction = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 19 };
                            var help = new TextBlock { TextWrapping = TextWrapping.Wrap };
                            dialog.CloseButtonText = "Cancel";
                            dialog.AddDetails(instruction);
                            dialog.AddDetails(help);
                            void UpdateStep()
                            {
                                var destination = prompt.Remap && source.HasValue;
                                instruction.Text = !prompt.Remap ? "Press and release a button." :
                                    source is { } from
                                        ? WidgetGlyphs.AccessibleName(ControllerGuideModel.Prompt(from), sony) + "  →  Press the button the game should receive."
                                        : "Press the button you want to change.";
                                help.Text = destination ? $"{manual}   Choose from list or disable     ·     {cancel}   Cancel"
                                    : $"{cancel}   Cancel";
                                dialog.PrimaryButtonText = destination ? "Choose from list" : "";
                            }
                            void ChooseManually()
                            {
                                if (!prompt.Remap || source is null || result is not null) return;
                                result = new(source);
                                dialog.Hide();
                            }
                            dialog.PrimaryButtonClick += (_, args) => { args.Cancel = true; ChooseManually(); };
                            UpdateStep();
                            identifyButton = frame =>
                            {
                                if (!ReferenceEquals(dialog, hostChoiceDialog)) return false;
                                if (!sawController && frame.Connected == 0 && prompt.Remap && prompt.Source.HasValue &&
                                    CurrentOwner() && foreground)
                                {
                                    ChooseManually();
                                    return true;
                                }
                                sawController |= frame.Connected != 0;
                                if (!CurrentOwner() || !foreground || frame.Connected == 0)
                                {
                                    result = null;
                                    dialog.Hide();
                                    return true;
                                }
                                shellGestures.CaptureFrame(frame);
                                if (result is not null) return true;
                                if ((frame.PressedButtons & 0x10) != 0) { dialog.Hide(); return true; }
                                if ((frame.PressedButtons & 0x20) != 0)
                                {
                                    if (prompt.Remap && source.HasValue && frame.State.Buttons == 0x20) ChooseManually();
                                    else dialog.Hide();
                                    return true;
                                }
                                if (System.Numerics.BitOperations.PopCount((uint)frame.State.Buttons) > 1 ||
                                    candidate.HasValue && frame.PressedButtons != 0) chord = true;
                                if (chord)
                                {
                                    candidate = null;
                                    if (frame.State.Buttons == 0) chord = false;
                                    return true;
                                }
                                if (candidate is null && frame.PressedButtons == frame.State.Buttons && frame.PressedButtons != 0)
                                {
                                    foreach (var key in ControllerLayout.Buttons)
                                        if (ControllerLayoutCompiler.Mask(key) == frame.PressedButtons) candidate = key;
                                }
                                if (candidate is { } pressed && frame.State.Buttons == 0)
                                {
                                    candidate = null;
                                    if (prompt.Remap && !source.HasValue)
                                    {
                                        source = pressed;
                                        UpdateStep();
                                    }
                                    else
                                    {
                                        result = prompt.Remap ? new(source, pressed) : new(pressed);
                                        dialog.Hide();
                                    }
                                }
                                return true;
                            };
                        });
                }
                finally { identifyButton = null; }
                if (await Current() && foreground && !token.IsCancellationRequested && result is not null)
                    (button, output) = (result.Button, result.Output);
                return;
            }
            if (request.IsWindowChoice)
            {
                var target = await ChooseApplicationWindowAsync(request.Title, sourcePin, token);
                if (target != null && await Current() && ulong.TryParse(target.ProcessCreated, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var created) && ulong.TryParse(target.Handle, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var hwnd) && created != 0 && hwnd != 0 && target.ProcessId != 0)
                    windowMatch = CaptureProcessKey.Window(target.ProcessId, created, hwnd);
                return;
            }
            var selected = await WithNativeFilePickerAsync(root, sourcePin, pickerToken =>
                ChooseBrowserPathsAsync(root, sourcePin, new(false, request.Multiple), request.Title,
                    request.Multiple ? WidgetFileContract.MaximumFiles : 1, pickerToken, request.CommitLabel), token);
            if (await Current())
            {
                if (selected.Length > WidgetFileContract.MaximumFiles)
                    await ShowHostChoiceAsync("Too many files", $"Choose up to {WidgetFileContract.MaximumFiles} files at a time.",
                        [], token, pinnedOwner: sourcePin);
                else paths = selected;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!retired) Diagnostics.FrontendFailureLog.Current.Write("file-picker", error); }
        finally
        {
            cancellation.Cancel();
            if (monitor is not null) await monitor;
            try
            {
                if (!retired && request.IsButtonChoice) await session.CompleteButtonPickerAsync(request.RequestId,
                    CurrentOwner() && foreground ? button : null, lifetime.Token,
                    CurrentOwner() && foreground ? output : null);
                else if (!retired && request.IsWindowChoice) await session.CompleteWindowPickerAsync(request.RequestId, windowMatch, lifetime.Token);
                else if (!retired) await session.CompleteFilePickerAsync(request.RequestId, paths, lifetime.Token);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { if (!retired) Diagnostics.FrontendFailureLog.Current.Write("file-picker-completion", error); }
        }
        async Task MonitorAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
                while (await timer.WaitForNextTickAsync(token))
                    if (!await Current()) { cancellation.Cancel(); break; }
            }
            catch (Exception error) when (error is not OutOfMemoryException) { cancellation.Cancel(); }
        }
    }

    private async Task<NativeWindowPreviewTarget?> ChooseApplicationWindowAsync(string title, PinnedSurface? pin, CancellationToken token)
    {
        var windows = (await TaskWindows.GetWindowsAsync(token)).Where(w => w.PreviewTarget is { } target &&
            target.ProcessId != Environment.ProcessId).ToArray();
        var foregroundWindow = ForegroundBeforeOverlay?.Invoke();
        var current = windows.FirstOrDefault(w => w.PreviewTarget == foregroundWindow)?.WindowId;
        var choices = await Task.Run(() => windows.Select(window =>
        {
            var label = window.ApplicationName;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(checked((int)window.PreviewTarget!.ProcessId));
                label = process.ProcessName + ".exe";
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return new HostDialogChoice(window.WindowId, window.Title, Value: label);
        }).ToArray(), token);
        var selected = await ShowHostPreferenceAsync(title, choices.Length == 0 ? "No application windows are available." : "",
            choices, token, pin, current, "Cancel");
        if (selected == null) return null;
        var chosen = windows.FirstOrDefault(window => window.WindowId == selected)?.PreviewTarget;
        return chosen != null && (await TaskWindows.GetWindowsAsync(token)).Any(window => window.PreviewTarget == chosen) ? chosen : null;
    }
}
