using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

/// <summary>One caller owns one native preference dialog across its sequence of choices.</summary>
internal sealed class HostPreferencePages : IAsyncDisposable
{
    private HostChoiceDialog? dialog;
    private Task<string?>? lifetime;
    private TaskCompletionSource<string?>? pending;
    private bool ended;

    internal async Task<string?> ChooseAsync(string title, string message, IReadOnlyList<HostDialogChoice> choices,
        HostChoicePreference preference, Func<Action<HostChoiceDialog>, Task<string?>> open,
        Func<HostChoiceDialog, bool> current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ended) return null;
        if (pending is not null) throw new InvalidOperationException("A preference page is already awaiting a choice.");
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending = answer;
        try
        {
            if (lifetime is null)
            {
                lifetime = open(view =>
                {
                    dialog = view;
                    view.ConfigurePreferenceList(preference.CurrentChoiceId, preference.CloseLabel);
                    view.SetListHeight(preference.ListHeight);
                    view.EnablePreferencePages(id => pending?.TrySetResult(id));
                });
            }
            else
            {
                if (lifetime.IsCompleted || dialog is null || !current(dialog)) { ended = true; return null; }
                dialog.ChangePreferencePage(title, message, choices, preference);
            }
            await Task.WhenAny(lifetime, answer.Task).WaitAsync(token);
            if (lifetime.IsCompleted || dialog is null || !current(dialog))
            {
                ended = true;
                if (lifetime.IsCompleted) await lifetime;
                return null;
            }
            return await answer.Task;
        }
        finally { pending = null; }
    }

    // Leave the preference flow before starting a different native surface
    // (file picker, permission decision, shortcut capture or destructive action).
    internal async Task CloseAsync()
    {
        if (lifetime is not { } task) return;
        lifetime = null;
        var view = dialog;
        dialog = null;
        if (!task.IsCompleted) view?.Hide();
        await task;
    }

    public async ValueTask DisposeAsync()
    {
        ended = true;
        await CloseAsync();
    }
}

internal sealed partial class HostChoiceDialog
{
    private Action<string?>? answerPage;
    private bool pageAnswered;
    private int pageVersion;

    internal void EnablePreferencePages(Action<string?> answer)
    {
        answerPage = answer;
        KeepOpenOnChoice = id => { AnswerPage(id); return true; };
        CloseButtonClick += (_, args) => { args.Cancel = true; AnswerPage(null); };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape || Input.GamepadKeyBoundary.Owns(this, args)) return;
            args.Handled = true;
            if (!args.KeyStatus.WasKeyDown) AnswerPage(null);
        };
    }

    private void AnswerPage(string? id)
    {
        if (pageAnswered || closing || !opened) return;
        pageAnswered = true;
#if ENABLE_WIDGET_VALIDATION
        PageChoiceForValidation = id;
#endif
        ResetController();
        answerPage?.Invoke(id);
    }

    internal void ChangePreferencePage(string title, string message, IReadOnlyList<HostDialogChoice> source,
        HostChoicePreference preference)
    {
        if (!opened || closing || answerPage is null) return;
        pageVersion++;
        pageAnswered = false;
        ResetController();
        Title = title;
        SetListHeight(preference.ListHeight);
        if (details.Children.Count == 0 && !string.IsNullOrWhiteSpace(message))
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            if (descriptionBrush is not null) text.Foreground = descriptionBrush;
            details.Children.Add(text);
        }
        if (details.Children.FirstOrDefault() is TextBlock description)
        {
            description.Text = message;
            description.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        // A value edit can keep its realized rows and scroll position.
        if (sectionChildren.Count == 0 && source.All(entry => entry.Section is null) &&
            entries.Select(e => (e.Id, e.Group)).SequenceEqual(source.Select(e => (e.Id, e.Group))))
        {
            foreach (var entry in source) UpdateChoice(entry);
        }
        else
        {
            choices.SelectedIndex = -1;
            if (groupedChoices is not null)
            {
                choices.ItemsSource = null;
                groupedChoices = null;
                choices.GroupStyle.Clear();
                choices.ClearValue(ItemsControl.ItemsPanelProperty);
                choices.ItemsSource = choiceItems;
            }
            sectionChildren.Clear();
            sectionForChoice.Clear();
            expandedSection = null;
            entries.Clear();
            entries.AddRange(SectionHeaders(source));
            choiceItems.Clear();
            PopulateList();
        }
        ConfigurePreferenceList(preference.CurrentChoiceId, preference.CloseLabel);
        initialFocusRequired = true;
        initialChoiceScrolled = false;
        QueueInitialFocus();
        SelectionContextChanged?.Invoke();
    }
}
