using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>Host-owned keyboard with buffered widget commits or incremental browser edits.</summary>
internal sealed partial class WidgetTextEntryDialog : FrameworkDialog
{
    private const string Letters = "1234567890qwertyuiopasdfghjkl-zxcvbnm,./";
    private const string Symbols = "!@#$%^&*()-_=+[]{}\\|;:'\",.<>/?`~?:+=_ ";
    private readonly TextBox? text;
    private readonly PasswordBox? password;
    private readonly Grid keys = new() { ColumnSpacing = 4, RowSpacing = 4 };
    private readonly List<Button> characters = [];
    private readonly List<(Button Key, FontIcon Icon, ControllerPrompt Prompt, string Label)> prompts = [];
    private readonly Dictionary<Button, Action> commands = [];
    private readonly int maximumLength;
    private readonly StackPanel body = new() { Spacing = 12 };
    private readonly StackPanel keyboardLayout = new();
    private readonly TextBlock heading = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
    private double interfaceScale = 1;
    private bool uppercase;
    private bool symbols;
    private readonly TextEntryInputKind inputKind;
    private bool NumericLayout => inputKind is TextEntryInputKind.Integer or TextEntryInputKind.Decimal;
    internal bool SupportsShift => !NumericLayout;
    private Button DefaultKey => characters[NumericLayout?4:10];
    private bool completed;
    private bool textCompositionActive;
    private bool needsInitialFocus = true;
    private bool keyboardInputStarted;
    private int secretCaret;
    private readonly Input.TextEntryRepeat repeat = new();
    private readonly Input.TextEntryUtilityShortcuts utilityShortcuts = new();
    private Button? rememberedKey;
    private Action<bool>? finish;
    internal IDisposable? ThemeLease { get; set; }
#if ENABLE_WIDGET_VALIDATION || ENABLE_TRIMMED_CONTROL_VALIDATION
    internal void InsertForValidation(string value) => Insert(value);
#endif
    internal bool IsSensitive => password is not null;
    internal bool PasswordVisible { get; private set; }
    private readonly bool multiline;
    private bool protectedInput;
    private ViewNode? completionDeclaration;
    private Windows.Data.Text.WordsSegmenter? wordSegmenter;
    internal bool SubmitRequested { get; private set; }
    internal string CommitLabel { get; }
    internal Action? GuideChanged { get; set; }

    internal WidgetTextEntryDialog(ViewNode node, Action<bool> finish, bool multiline = false, bool allowSubmit = false, string commitLabel = "Done", string? description = null,
        Func<KeyboardEdit, Task<KeyboardTextState>>? liveEdit = null, bool compact = false, Action? moveGameKeyboard = null)
    {
        if (moveGameKeyboard is not null && liveEdit is null) throw new ArgumentException(nameof(liveEdit));
        gameKeyboard = moveGameKeyboard is not null;
        this.liveEdit = liveEdit;
        inputKind = node.TextEntryInputKind ?? TextEntryInputKind.Ordinary;
        protectedInput = node.TextEntryInputKind == TextEntryInputKind.Sensitive;
        this.multiline = multiline && node.TextEntryInputKind != TextEntryInputKind.Sensitive;
        CommitLabel = commitLabel;
        Input.GamepadKeyBoundary.ObserveDialog(this);
        this.finish = finish;
        FocusBodies.Add(body, this);
        maximumLength = node.TextEntryMaximumLength ?? ProtocolConstants.MaximumTextEntryLength;
        heading.Text = node.AccessibilityLabel ?? node.TextEntryPlaceholder ?? "Enter text";
        var placeholder = string.Equals(node.TextEntryPlaceholder?.Trim(), heading.Text.Trim(), StringComparison.OrdinalIgnoreCase)
            ? string.Empty : node.TextEntryPlaceholder ?? string.Empty;
        Title = heading;
        if (IsLive) { Title = null; heading.Visibility = Visibility.Collapsed; body.Children.Add(heading); }
        AutomationProperties.SetName(this, heading.Text);
        AutomationProperties.SetAutomationId(this, "Widget.TextEntry.Dialog");
        DefaultButton = ContentDialogButton.None;
        IsPrimaryButtonEnabled = false;
        Resources["ContentDialogMaxWidth"] = 760d;
        if (!string.IsNullOrEmpty(description)) body.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        if (node.TextEntryInputKind == TextEntryInputKind.Sensitive && !IsLive)
        {
            password = new PasswordBox { MaxLength = maximumLength, PasswordRevealMode = PasswordRevealMode.Hidden,
                PlaceholderText = placeholder };
            password.PasswordChanged += (_, _) => secretCaret = password.Password.Length;
            body.Children.Add(password);
        }
        else
        {
            text = new TextBox { AcceptsReturn = this.multiline, TextWrapping = this.multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                Text = node.TextEntryValue ?? string.Empty, MaxLength = maximumLength,
                PlaceholderText = placeholder, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
                MaxHeight = this.multiline ? 160 : double.PositiveInfinity };
            text.Select(text.Text.Length, 0);
            text.TextCompositionStarted += (_, _) => textCompositionActive = true;
            text.TextCompositionEnded += (_, _) => textCompositionActive = false;
            if (IsLive) { text.IsReadOnly = true; text.IsTabStop = false; text.Header = null; }
            body.Children.Add(text);
        }
        var editor = (Control?)text ?? password!;
        AutomationProperties.SetAutomationId(editor, "Widget.TextEntry.Editor");
        AutomationProperties.SetName(editor, heading.Text);
        // Half-key columns keep character geometry while allowing narrower utility keys.
        for (var column = 0; column < 20; ++column) keys.ColumnDefinitions.Add(new());
        for (var row = 0; row < 6; ++row) keys.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var index = 0; index < Letters.Length; ++index)
        {
            var position = index;
            var key = AddKey("", "Key." + index, index / 10, index % 10 * 2, 2, () => Insert(Character(position)));
            characters.Add(key);
        }
        AddKey("Left", "CaretLeft", 4, 0, 4, () => MoveCaret(-1), ControllerPrompt.LeftBumper);
        AddKey("Right", "CaretRight", 4, 4, 4, () => MoveCaret(1), ControllerPrompt.RightBumper);
        AddKey("Shift", "Shift", 4, 8, 4, ToggleShift, ControllerPrompt.LeftTrigger);
        AddKey("Symbols", "Symbols", 4, 12, 4, () => { repeat.Reset(); symbols = !symbols; RefreshCharacters(); });
        spaceKey = AddKey("Space", "Space", 4, 16, 4, () => Insert(" "), gameKeyboard ? ControllerPrompt.Y : ControllerPrompt.Menu);
        if (moveGameKeyboard is not null)
        {
            AddKey("Backspace", "Backspace", 5, 0, 6, () => Backspace(), ControllerPrompt.X);
            AddKey("Move", "Move", 5, 6, 4, moveGameKeyboard);
            AddKey("Close", "Cancel", 5, 10, 5, () => Complete(false), ControllerPrompt.B);
            AddKey("Send Enter", "Submit", 5, 15, 5,
                () => SendLive(new(KeyboardEditKind.Key, Key: "Enter", KeyCode: 13)));
        }
        else
        {
            AddKey("Backspace", "Backspace", 5, 0, IsSensitive ? 4 : 5, () => Backspace(), ControllerPrompt.X);
            AddKey("Clear", "Clear", 5, IsSensitive ? 4 : 5, 3, Clear, ControllerPrompt.Y);
            if (IsSensitive) AddKey("Show", "Reveal", 5, 7, 3, TogglePassword, ControllerPrompt.RightStickPress);
            AddKey("Paste", "Paste", 5, IsSensitive ? 10 : 8, 4, () => _ = PasteAsync(), ControllerPrompt.View);
            AddKey(DismissLabel, "Cancel", 5, IsSensitive ? 14 : 12, IsSensitive ? 3 : 4, () => Complete(false), ControllerPrompt.B);
            AddKey(commitLabel, "Commit", 5, IsSensitive ? 17 : 16, IsSensitive ? 3 : 4, () => Complete(true), ControllerPrompt.RightTrigger);
            if (this.multiline || allowSubmit)
            {
                keys.RowDefinitions.Add(new() { Height = GridLength.Auto });
                if (this.multiline) AddKey("New line", "NewLine", 6, 0, allowSubmit ? 10 : 20, () => Insert("\n"));
                if (allowSubmit) AddKey(IsLive ? "Send Enter" : "Apply + Enter", "Submit", 6, this.multiline ? 10 : 0, this.multiline ? 10 : 20,
                    () => { if (IsLive) SendLive(new(KeyboardEditKind.Key, Key: "Enter", KeyCode: 13)); else { SubmitRequested = true; Complete(true); } });
            }
        }
        WidgetControllerPrompts.Changed += RefreshPrompts;
        RefreshPrompts();
        RefreshCharacters();
        ConfigureInputLayout();
        body.Children.Add(keys);
        InitializeCaret();
        InitializeAdaptiveEditor(compact);
        keyboardLayout.Children.Add(body);
        Content = new ScrollViewer { Content = keyboardLayout, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ApplyPopupMetrics(1, 16, new() { Weight = 400 }, null);
        GettingFocus += (_, args) =>
        {
            if (needsInitialFocus && !keyboardInputStarted && !completed && args.TrySetNewFocusedElement(InitialTarget)) needsInitialFocus=false;
        };
        Opened += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            // TrySetNewFocusedElement can inherit Programmatic or Pointer focus
            // from the previous popup. A controller key needs keyboard visuals.
            if (needsInitialFocus || (!IsCompact && DefaultKey.FocusState is FocusState.Pointer or FocusState.Programmatic))
                FocusInitialKey();
            needsInitialFocus = false;
        });
        GotFocus += (_, _) =>
        {
            if (FocusManager.GetFocusedElement(XamlRoot) is Button key && commands.ContainsKey(key))
            { if (!ReferenceEquals(rememberedKey, key)) ResetRepeat(); rememberedKey = key; key.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false }); }
            else ResetRepeat();
            RefreshCaret();
            RefreshSuggestionPrompt();
            GuideChanged?.Invoke();
        };
        Closing += (_, _) => { if (!completed) Complete(false); };
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (Input.GamepadKeyBoundary.Owns(this, args)) return;
            var control = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) &
                Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            var shift = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift) &
                Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
            if (HandleKeyboardKey(args.Key, control, shift)) args.Handled = true;
        }), true);
        CharacterReceived += (_, args) =>
        {
            // Space is handled once on key-down, never as virtual-key activation.
            if (!completed && args.Character > 32 && (IsLive || FocusManager.GetFocusedElement(XamlRoot) is Button key && (commands.ContainsKey(key) || suggestionButtons.Contains(key) || DesktopActionFocused)))
            {
                Insert(char.ConvertFromUtf32((int)args.Character));
                SwitchEditor(true);
                args.Handled = true;
            }
        };
        completionDeclaration=node;
    }

    internal bool HandleKeyboardKey(Windows.System.VirtualKey key, bool control = false, bool shift = false)
    {
        if (completed) return key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape;
        var editorFocused = XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), (Control?)text ?? password);
        // The native editor owns IME confirmation/cancellation. A physical Enter
        // must not finish the surrounding edit while composition is in progress.
        if (textCompositionActive && editorFocused && key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape) return false;
        keyboardInputStarted = true;
        ResetRepeat();
        if (key == Windows.System.VirtualKey.Escape) { Complete(false); return true; }
        if (key == Windows.System.VirtualKey.Space && DesktopActionFocused) return false;
        if (key == Windows.System.VirtualKey.Enter && (DesktopActionFocused || IsCompact && SuggestionsFocused)) return false;
        if (key == Windows.System.VirtualKey.Enter)
        {
            if (shift && multiline) Insert("\n");
            else Complete(true);
            return true;
        }
        if (HandleLiveKey(key, control, shift)) return true;
        if (HandleSuggestionKey(key)) return true;
        if (!IsLive && !IsCompact && editorFocused &&
            (key is Windows.System.VirtualKey.Back or Windows.System.VirtualKey.Delete or Windows.System.VirtualKey.Space ||
             key is >= Windows.System.VirtualKey.Number0 and <= Windows.System.VirtualKey.Z ||
             key is >= Windows.System.VirtualKey.NumberPad0 and <= Windows.System.VirtualKey.Divide))
            SwitchEditor(true);
        if (key == Windows.System.VirtualKey.Space && !editorFocused) { Insert(" "); SwitchEditor(true); return true; }
        // A physical paste from a virtual key should still use native paste
        // without reading or logging the clipboard here.
        if (!editorFocused && (control && key == Windows.System.VirtualKey.V || shift && key == Windows.System.VirtualKey.Insert))
        {
            SwitchEditor(true);
            NativeEditor.Focus(FocusState.Keyboard);
            if (text is not null) text.PasteFromClipboard();
            else password!.PasteFromClipboard();
            return true;
        }
        if (key == Windows.System.VirtualKey.Back && !editorFocused) { Backspace(); SwitchEditor(true); return true; }
        if (!editorFocused && !control && !shift && key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)
        { MoveCaret(key == Windows.System.VirtualKey.Left ? -1 : 1); return true; }
        return false;
    }

    internal void BindRoot(XamlRoot root)
    {
        XamlRoot = root;
        root.Changed += RootChanged;
        ConstrainWidth();
        if(completionDeclaration is {} completion){completionDeclaration=null;EnableWordCompletion(completion);}
        ApplyCaretMetrics();
    }
    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ConstrainWidth();
    private void ConstrainWidth()
    {
        if (XamlRoot is not { } root) return;
        body.Width = IsFloating ? Math.Max(1, floatingWidth - (IsLive ? 28 : 52) * interfaceScale) :
            Math.Max(1, Math.Min(640 * interfaceScale, root.Size.Width - (IsLive ? 28 : 120) * interfaceScale));
        foreach (var (key, _, _, _) in prompts)
        {
            var row = (StackPanel)key.Content;
            var label = (TextBlock)row.Children[1];
            label.Visibility = Visibility.Visible;
            row.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            var span = Grid.GetColumnSpan(key);
            var width = Math.Max(0, body.Width - keys.ColumnSpacing * 19) / 20 * span + keys.ColumnSpacing * (span - 1);
            label.Visibility = IsFloating && floatingWidth < 540 * interfaceScale ||
                row.DesiredSize.Width + key.Padding.Left + key.Padding.Right + 2 > width
                ? Visibility.Collapsed : Visibility.Visible;
        }
    }
    internal void ApplyPopupMetrics(double zoom, double size, Windows.UI.Text.FontWeight weight, FontFamily? family)
    {
        // ContentDialog lives in a popup outside the overlay's scale transform.
        // Scale owned native metrics once, retaining controls, edits and focus.
        interfaceScale = zoom;
        Resources["ContentDialogMaxWidth"] = 760 * zoom;
        Resources["ContentDialogMinWidth"] = 320 * zoom;
        Resources["ContentDialogPadding"] = new Thickness((IsLive ? 12 : 24) * zoom);
        Resources["ContentDialogTitleMargin"] = new Thickness(0, 0, 0, 12 * zoom);
        if (!IsLive)
        {
            editorHost.ColumnSpacing = desktopActions.ColumnSpacing = 8 * zoom;
            keyboardToggle.MinWidth = keyboardToggle.MinHeight = 36 * zoom;
            keyboardToggle.Padding = new Thickness(6 * zoom);
            ((FontIcon)keyboardToggle.Content).FontSize = size;
            foreach (var button in new[] { cancelEdit, acceptEdit })
            {
                button.MinHeight = 36 * zoom;
                button.Padding = new Thickness(8 * zoom, 4 * zoom, 8 * zoom, 4 * zoom);
                button.FontSize = size;
                button.FontWeight = weight;
                if (family is null) button.ClearValue(FontFamilyProperty);
                else button.FontFamily = family;
            }
        }
        keys.ColumnSpacing = keys.RowSpacing = 4 * zoom;
        body.Spacing = 12 * zoom;
        heading.FontSize = size * 1.25;
        heading.FontWeight = new() { Weight = Math.Max((ushort)600, weight.Weight) };
        if (family is null) heading.ClearValue(TextBlock.FontFamilyProperty);
        else heading.FontFamily = family;
        foreach (var control in commands.Keys.Cast<Control>().Append((Control?)text ?? password!))
        {
            control.FontSize = size;
            control.FontWeight = weight;
            control.MinHeight = (IsLive ? 30 : 36) * zoom;
            control.Padding = new Thickness(4 * zoom);
            if (family is null) control.ClearValue(Control.FontFamilyProperty);
            else control.FontFamily = family;
        }
        if (multiline && text is not null) { text.MinHeight = (IsLive ? 36 : 96) * zoom; text.MaxHeight = (IsLive ? 64 : 160) * zoom; }
        foreach (var (button, icon, _, _) in prompts)
        {
            icon.FontSize = 18 * zoom;
            var row = (StackPanel)button.Content;
            row.Spacing = 6 * zoom;
            var label = (TextBlock)row.Children[1];
            label.FontSize = size;
            label.FontWeight = weight;
            if (family is null) label.ClearValue(TextBlock.FontFamilyProperty);
            else label.FontFamily = family;
        }
        ConstrainWidth();
        if (IsFloating) { floatingWidth = 0; ArrangeKeyboard(); }
        ApplyCaretMetrics();
        ApplySuggestionMetrics(size, weight, family);
    }
    internal string TakeValue() => text?.Text ?? password?.Password ?? string.Empty;
    internal void Erase()
    {
        repeat.Reset();
        reveal?.Stop(); reveal = null;
        if (gameKeyboard) ClearGameWords();
        RetireSuggestions();
        RetireCaret();
        ThemeLease?.Dispose(); ThemeLease = null;
        completed = true;
        if (XamlRoot is { } root) root.Changed -= RootChanged;
        finish = null;
        liveEdit = null; liveQueue.Clear();
        completionContext=null;wordSegmenter=null;utilityShortcuts.Reset();
        GuideChanged = null;
        WidgetControllerPrompts.Changed -= RefreshPrompts;
        if (text is not null) text.Text = string.Empty;
        if (password is not null) password.Password = string.Empty;
    }
    internal void RestoreFocus()
    {
        if (completed) return;
        var focused=FocusManager.GetFocusedElement(XamlRoot);
        var editor=(Control?)text??password!;
        if(ReferenceEquals(focused,editor)){editor.Focus(FocusState.Keyboard);return;}
        if (focused is Button key && (commands.ContainsKey(key) || suggestionButtons.Contains(key))) key.Focus(FocusState.Keyboard);
        else if (!DesktopActionFocused) InitialTarget.Focus(FocusState.Keyboard);
    }
    private void FocusInitialKey()
    {
        // A late native opening callback must not undo navigation that the user
        // already made while the entrance animation was finishing.
        if (!completed && InitialTarget.IsLoaded && !keyboardInputStarted)
            InitialTarget.Focus(FocusState.Keyboard);
    }
    internal void MoveFocus(FocusNavigationDirection direction)
    {
        if (completed || direction == FocusNavigationDirection.None) return;
        keyboardInputStarted = true;
        if (ExpandForController() || NavigateSuggestions(direction)) return;
        if (SelectedKey is not Button key || !commands.ContainsKey(key))
        { (rememberedKey ?? DefaultKey).Focus(FocusState.Keyboard); return; }
        var row = Grid.GetRow(key);
        Button? target = null;
        if (direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right)
        {
            var peers = commands.Keys.Where(item => item.Visibility==Visibility.Visible && item.IsEnabled && Grid.GetRow(item) == row).OrderBy(Grid.GetColumn).ToArray();
            var index = Array.IndexOf(peers, key);
            target = peers[(index + peers.Length + (direction == FocusNavigationDirection.Left ? -1 : 1)) % peers.Length];
        }
        else if (direction is FocusNavigationDirection.Up or FocusNavigationDirection.Down)
        {
            var nextRow = (row + keys.RowDefinitions.Count + (direction == FocusNavigationDirection.Up ? -1 : 1)) % keys.RowDefinitions.Count;
            if (gameKeyboard && nextRow == 0 && !gameWords.Any(word => word.Visibility == Visibility.Visible))
                nextRow = direction == FocusNavigationDirection.Up ? keys.RowDefinitions.Count - 1 : 1;
            var center = Grid.GetColumn(key) + Grid.GetColumnSpan(key) / 2d;
            target = commands.Keys.Where(item => item.Visibility==Visibility.Visible && item.IsEnabled && Grid.GetRow(item) == nextRow)
                .OrderBy(item => Math.Abs(Grid.GetColumn(item) + Grid.GetColumnSpan(item) / 2d - center)).FirstOrDefault();
        }
        if (gameKeyboard) { if (target is not null) SelectGameKey(target); return; }
        target?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        target?.Focus(FocusState.Keyboard);
    }
    internal void Activate()
    {
        keyboardInputStarted = true;
        if (completed || ExpandForController() || ActivateSuggestion()) return;
        if (!completed && SelectedKey is Button key && commands.TryGetValue(key, out var action)) action();
    }
    internal void Handle(ControllerButton button, ControllerEventPhase phase, bool byWord = false)
    {
        if (completed || phase == ControllerEventPhase.Released) return;
        if (IsCompact)
        {
            if (textCompositionActive || phase != ControllerEventPhase.Pressed) return;
            if (button == ControllerButton.B) { Complete(false); return; }
            if (button == ControllerButton.RightTrigger) { Complete(true); return; }
            if (button is ControllerButton.Menu or ControllerButton.View) return;
            ExpandForController();
            waitForControllerRelease = true;
            return;
        }
        if (phase == ControllerEventPhase.Repeated && button is not (ControllerButton.A or ControllerButton.X or ControllerButton.LeftBumper or ControllerButton.RightBumper or ControllerButton.DPadUp or ControllerButton.DPadDown or ControllerButton.DPadLeft or ControllerButton.DPadRight)) return;
        if (!gameKeyboard && button is (ControllerButton.X or ControllerButton.LeftBumper or ControllerButton.RightBumper)) FocusControllerKey();
        switch (button)
        {
            case ControllerButton.A:
                if (phase != ControllerEventPhase.Repeated || CharacterRepeatIdentity is not null) Activate();
                break;
            case ControllerButton.B: Complete(false); break;
            case ControllerButton.X: Backspace(byWord); break;
            case ControllerButton.Menu:
            case ControllerButton.View: break; // Hardware release sampling preserves the global visibility chord.
            case ControllerButton.Y: if (gameKeyboard) Insert(" "); else Clear(); break;
            case ControllerButton.LeftTrigger: ToggleShift(); break;
            case ControllerButton.RightTrigger: Complete(true); break;
            case ControllerButton.LeftBumper: MoveCaret(-1,byWord); break;
            case ControllerButton.RightBumper: MoveCaret(1,byWord); break;
            case ControllerButton.RightStick:
                if (IsSensitive) TogglePassword(); else ToggleSuggestionFocus();
                break;
            case ControllerButton.LeftStick: AcceptFirstSuggestion(); break;
            case ControllerButton.DPadUp: MoveFocus(FocusNavigationDirection.Up); break;
            case ControllerButton.DPadDown: MoveFocus(FocusNavigationDirection.Down); break;
            case ControllerButton.DPadLeft: MoveFocus(FocusNavigationDirection.Left); break;
            case ControllerButton.DPadRight: MoveFocus(FocusNavigationDirection.Right); break;
        }
    }
    private Button AddKey(string label, string id, int row, int column, int span, Action action, ControllerPrompt? prompt = null)
    {
        var key = new Button { Content = label, Padding = new Thickness(4), MinWidth = 0, MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = true,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        AutomationProperties.SetAutomationId(key, "Widget.TextEntry." + id);
        // Visible key labels already name the action; prompted keys keep their explicit accessible names below.
        key.Click += (_, _) => { if (!completed) { keyboardInputStarted = true; if (gameKeyboard) SelectGameKey(key); action(); } };
        commands.Add(key, action);
        if (prompt is { } semantic)
        {
            var icon = new FontIcon { FontSize = 18 };
            key.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { icon, new TextBlock { Text = label } } };
            prompts.Add((key, icon, semantic, label));
        }
        Grid.SetRow(key, row); Grid.SetColumn(key, column); Grid.SetColumnSpan(key, span);
        keys.Children.Add(key);
        return key;
    }
    private void RefreshPrompts()
    {
        if (completed) return;
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(RefreshPrompts); return; }
        foreach (var (key, icon, prompt, label) in prompts)
        {
            WidgetGlyphs.Apply(icon, new ViewNode { Id = "keyboard.prompt", Kind = ViewNodeKind.ControllerGlyph, ControllerPrompt = prompt }, WidgetControllerPrompts.PlayStation);
            AutomationProperties.SetName(key, label + ", " + WidgetGlyphs.AccessibleName(prompt, WidgetControllerPrompts.PlayStation));
        }
        RefreshRevealLabel();
        RefreshSuggestionPrompt();
    }
    private void TogglePassword()
    {
        if (completed || password is null) return;
        repeat.Reset();
        PasswordVisible = !PasswordVisible;
        password.PasswordRevealMode = PasswordVisible ? PasswordRevealMode.Visible : PasswordRevealMode.Hidden;
        RefreshRevealLabel(); RefreshCaret(); GuideChanged?.Invoke();
    }
    private void RefreshRevealLabel()
    {
        foreach (var (key, _, prompt, _) in prompts)
            if (prompt == ControllerPrompt.RightStickPress)
            {
                var label = PasswordVisible ? "Hide" : "Show";
                ((TextBlock)((StackPanel)key.Content).Children[1]).Text = label;
                AutomationProperties.SetName(key, label + " password, " + WidgetGlyphs.AccessibleName(prompt, WidgetControllerPrompts.PlayStation));
                AutomationProperties.SetItemStatus(key, PasswordVisible ? "Visible" : "Hidden");
            }
    }
    private string Character(int index)
    {
        if(NumericLayout)return index<12?"789456123.0-"[index].ToString():"";
        var letters=inputKind==TextEntryInputKind.Url?Letters.Replace(',',':'):inputKind==TextEntryInputKind.Email?Letters.Replace(',','@').Replace('/','_'):Letters;
        return symbols?Symbols[index%Symbols.Length].ToString():uppercase?char.ToUpperInvariant(letters[index]).ToString():letters[index].ToString();
    }
    private void ConfigureInputLayout()
    {
        if(!NumericLayout)return;
        for(var index=0;index<characters.Count;index++)
        {
            var key=characters[index];
            key.Visibility=index<12&&(index!=9||inputKind==TextEntryInputKind.Decimal)?Visibility.Visible:Visibility.Collapsed;
            Grid.SetRow(key,index/3);Grid.SetColumn(key,1+(index%3)*6);Grid.SetColumnSpan(key,6);
        }
        foreach(var key in commands.Keys.Where(key=>Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(key) is "Widget.TextEntry.Shift" or "Widget.TextEntry.Symbols"))key.Visibility=Visibility.Collapsed;
        if (inputKind == TextEntryInputKind.Integer)
        {
            Grid.SetColumn(characters[10], 1);
            Grid.SetColumnSpan(characters[10], 12);
        }
        var utilities = commands.Keys.Where(key => key.Visibility == Visibility.Visible && Grid.GetRow(key) == 4)
            .OrderBy(Grid.GetColumn).ToArray();
        for (var index = 0; index < utilities.Length; index++)
        {
            var start = index * 20 / utilities.Length;
            Grid.SetColumn(utilities[index], start);
            Grid.SetColumnSpan(utilities[index], (index + 1) * 20 / utilities.Length - start);
        }
    }
    private void RefreshCharacters()
    {
        for (var index = 0; index < characters.Count; ++index) characters[index].Content = Character(index);
        foreach (var (key, _, prompt, label) in prompts)
            if (prompt == ControllerPrompt.LeftTrigger)
            {
                ((TextBlock)((StackPanel)key.Content).Children[1]).Text = uppercase && !symbols ? "ABC" : "Shift";
                AutomationProperties.SetItemStatus(key, uppercase && !symbols ? "Uppercase" : "Lowercase");
            }
        var symbolKey = commands.Keys.FirstOrDefault(key => AutomationProperties.GetAutomationId(key) == "Widget.TextEntry.Symbols");
        if (symbolKey is not null) { symbolKey.Content = symbols ? "ABC" : "Symbols"; AutomationProperties.SetItemStatus(symbolKey, symbols ? "Symbols" : "Letters"); }
    }
    private void ToggleShift() { if(NumericLayout)return; ResetRepeat(); uppercase = !uppercase; symbols = false; RefreshCharacters(); }
    private void Complete(bool commit)
    {
        if (completed) return;
        if (IsLive) { if (!finishingLive) _ = FinishLiveAsync(commit); return; }
        completed = true;
        ResetRepeat();
        finish?.Invoke(commit);
    }
    private void Clear()
    {
        ResetRepeat();
        RestoreKeyFromSuggestion();
        if (IsLive) { SendLive(new(KeyboardEditKind.Clear)); return; }
        if (text is not null) text.Text = string.Empty;
        if (password is not null) password.Password = string.Empty;
    }
    private void MoveCaret(int delta, bool byWord = false)
    {
        if (IsLive) { SendLive(new(KeyboardEditKind.Key, Key: delta < 0 ? "ArrowLeft" : "ArrowRight", KeyCode: delta < 0 ? 37 : 39, Modifiers: byWord&&!protectedInput?2:0, Wordwise:byWord)); return; }
        if (text is not null) text.Select(byWord&&!protectedInput ? TextEntryEditing.MoveWord(text.Text,text.SelectionStart,text.SelectionLength,delta,WordStarts(text.Text)) : TextEntryEditing.Move(text.Text, text.SelectionStart, text.SelectionLength, delta), 0);
        else if (password is not null) secretCaret = TextEntryEditing.Move(password.Password, secretCaret, 0, delta);
        RefreshCaret();
    }
    private void Insert(string value)
    {
        RestoreKeyFromSuggestion();
        if (IsLive) { SendLive(new(KeyboardEditKind.Insert, value)); return; }
        if (text is not null)
        {
            if (TextEntryEditing.Insert(text.Text, text.SelectionStart, text.SelectionLength, value, maximumLength) is not { } edit) return;
            text.Text = edit.Value;
            text.Select(edit.Caret, 0);
        }
        else if (password is not null)
        {
            if (TextEntryEditing.Insert(password.Password, secretCaret, 0, value, maximumLength) is not { } edit) return;
            password.Password = edit.Value;
            secretCaret = edit.Caret;
        }
        RefreshCaret();
    }
    private void Backspace(bool byWord = false)
    {
        RestoreKeyFromSuggestion();
        if (IsLive) { SendLive(new(KeyboardEditKind.Key, Key: "Backspace", KeyCode: 8, Modifiers: byWord&&!protectedInput?2:0, Wordwise:byWord)); return; }
        if (text is not null)
        {
            var edit = byWord&&!protectedInput ? TextEntryEditing.BackspaceWord(text.Text,text.SelectionStart,text.SelectionLength,WordStarts(text.Text)) : TextEntryEditing.Backspace(text.Text, text.SelectionStart, text.SelectionLength);
            text.Text = edit.Value; text.Select(edit.Caret, 0);
        }
        else if (password is not null && secretCaret > 0)
        {
            var edit = TextEntryEditing.Backspace(password.Password, secretCaret, 0);
            password.Password = edit.Value; secretCaret = edit.Caret;
        }
        RefreshCaret();
    }

    private int[] WordStarts(string value)
    {
        try
        {
            wordSegmenter ??= new Windows.Data.Text.WordsSegmenter(System.Globalization.CultureInfo.CurrentCulture.Name);
            return wordSegmenter.GetTokens(value).Select(token=>(int)token.SourceTextSegment.StartPosition).Prepend(0).Append(value.Length).Distinct().Order().ToArray();
        }
        catch(Exception error) when(error is ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // If Windows cannot segment this language, retain safe character edits.
            return [.. System.Globalization.StringInfo.ParseCombiningCharacters(value),value.Length];
        }
    }

    private readonly Button spaceKey;
    private object? CharacterRepeatIdentity => SelectedKey is Button key &&
        (characters.Contains(key) || ReferenceEquals(key, spaceKey)) ? (key, key.Content) : null;
    internal void ResetRepeat() { repeat.Reset(); utilityShortcuts.Reset(); }
    internal void SampleHeldButtons(ushort down, ushort pressed, long now)
    {
        if (completed) { ResetRepeat(); return; }
        if (waitForControllerRelease)
        {
            waitForControllerRelease = down != 0;
            ResetRepeat();
            return;
        }
        if(!gameKeyboard && utilityShortcuts.Sample(down,pressed) is {} utility)
        {
            repeat.Reset();
            if (ExpandForController()) return;
            if(utility==ControllerButton.Menu)Insert(" ");else _=PasteAsync();
        }
        if((down&0x30)!=0){repeat.Reset();return;}
        if (repeat.Sample(down, pressed, CharacterRepeatIdentity, now, allowWords:!protectedInput && !gameKeyboard) is { } button)
            Handle(button, ControllerEventPhase.Repeated, repeat.ByWord);
    }
    private void FocusControllerKey()
    {
        if (SelectedKey is not Button key || !commands.ContainsKey(key))
            (rememberedKey ?? DefaultKey).Focus(FocusState.Keyboard);
    }
}
