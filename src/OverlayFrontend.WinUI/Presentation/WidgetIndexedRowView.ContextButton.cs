using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Collections;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

public sealed partial class WidgetIndexedRowView
{
    private Button? contextButton;
    private WidgetIndexedRow? contextRow;

    private void SetContextButton(WidgetIndexedRow row, bool requested)
    {
        var node = row.Item.Root;
        if (!requested || contentRoot is null || readingGroup || node.IsCommandMenu == true || node.ContextActions.Count == 0)
        {
            RemoveContextButton();
            return;
        }

        // Never transfer a held pointer gesture to another occurrence when
        // ListView reuses its container or the backing lease changes.
        if (!ReferenceEquals(contextRow, row) && contextButton?.IsPressed == true) RemoveContextButton();
        if (contextButton == null)
        {
            if (contentRoot.ColumnDefinitions.Count == 2)
                contentRoot.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            contextButton = new Button
            {
                IsTabStop = false, AllowFocusOnInteraction = false,
                MinWidth = 0, Width = 36, Height = 36, Padding = new Thickness(0),
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Content = new SymbolIcon(Symbol.More)
            };
            Grid.SetColumn(contextButton, 2);
            NativePopupTheme.SetToolTip(contextButton, "More options");
            contextButton.Click += OnContextClick;
            contextButton.Tapped += (_, e) => e.Handled = true;
            contentRoot.Children.Add(contextButton);
        }
        contextRow = row;
        contextButton.IsEnabled = row.Lease.IsCurrent && node.IsDisabled != true && node.IsBusy != true &&
            node.ContextActions.Any(action => !action.IsDisabled && !action.IsBusy);
        AutomationProperties.SetName(contextButton, "More options for " + (node.AccessibilityLabel ?? node.Text ?? "item"));
        AutomationProperties.SetAutomationId(contextButton, "Widget." + node.Id + ".More");
    }

    private void OnContextClick(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, contextButton) && contextRow is { } row && ReferenceEquals(Row, row) &&
            styleContainer is { } container && !disposed)
            selectionCollection?.OpenRowMenu(row, container);
    }

    private void RemoveContextButton()
    {
        if (contextButton == null) return;
        contextButton.Click -= OnContextClick;
        contentRoot?.Children.Remove(contextButton);
        contextButton = null;
        contextRow = null;
    }
}
