#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.System;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MouseHands;

internal sealed class SettingsWindow : Window
{
    public const string WindowTitle = "MouseHands Settings";

    private static readonly Lazy<ResourceDictionary> ThemeStyles = new(() => (ResourceDictionary)XamlReader.Load("""
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Style x:Key="SecondaryText" TargetType="TextBlock">
                <Setter Property="Foreground" Value="{ThemeResource TextFillColorSecondaryBrush}" />
            </Style>
            <Style x:Key="Card" TargetType="Border">
                <Setter Property="Background" Value="{ThemeResource CardBackgroundFillColorDefaultBrush}" />
                <Setter Property="BorderBrush" Value="{ThemeResource CardStrokeColorDefaultBrush}" />
            </Style>
            <Style x:Key="Divider" TargetType="Border">
                <Setter Property="BorderBrush" Value="{ThemeResource CardStrokeColorDefaultBrush}" />
            </Style>
        </ResourceDictionary>
        """));
    private static readonly (ButtonMode Mode, string Label, string Detail)[] ButtonModes =
    {
        (ButtonMode.PassThrough, "Pass through", "Send the original mouse button to Windows."),
        (ButtonMode.Action, "Run an action", "Run the assigned action when you release this button."),
        (ButtonMode.ThreeFingers, "3-finger gestures", "Short press within 1 second and 15 px, away from the screen edge. Drag for 3-finger swipes."),
        (ButtonMode.FourFingers, "4-finger gestures", "Short press within 1 second and 15 px, away from the screen edge. Drag for 4-finger swipes.")
    };

    private static readonly (SwipeDirection Direction, string Label, string Arrow)[] Directions =
    {
        (SwipeDirection.Up, "Up", "\u2191"),
        (SwipeDirection.UpRight, "Up-right", "\u2197"),
        (SwipeDirection.Right, "Right", "\u2192"),
        (SwipeDirection.DownRight, "Down-right", "\u2198"),
        (SwipeDirection.Down, "Down", "\u2193"),
        (SwipeDirection.DownLeft, "Down-left", "\u2199"),
        (SwipeDirection.Left, "Left", "\u2190"),
        (SwipeDirection.UpLeft, "Up-left", "\u2196")
    };

    private readonly AppSettings draft;
    private readonly Action<AppSettings> save;
    private readonly Func<bool, XamlRoot, Task<bool>> setStartup;
    private readonly Action togglePause;
    private readonly ScrollViewer page = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Button saveButton = new() { Content = "Save changes", MinWidth = 118, IsEnabled = false };
    private readonly TextBlock saveStatus = Label("");
    private readonly InfoBar feedback = new() { IsClosable = true, Margin = new Thickness(24, 0, 24, 12) };
    private readonly TextBlock runtimeStatus = Label("");
    private readonly Button pauseButton = new() { Content = "Pause", MinWidth = 90 };
    private StackPanel? generalPage;
    private ToggleSwitch? startupSwitch;
    private bool startupEnabled;
    private bool applyingStartup;
    private bool editingAction;
    private bool draftEdited;
    private int swipeFingers = 3;

    public SettingsWindow(AppSettings settings, bool startupEnabled, Action<AppSettings> save,
        Func<bool, XamlRoot, Task<bool>> setStartup, Action togglePause)
    {
        this.draft = settings.Copy();
        this.startupEnabled = startupEnabled;
        this.save = save;
        this.setStartup = setStartup;
        this.togglePause = togglePause;

        if (draft.RequiresReload)
        {
            saveStatus.Text = "Restart MouseHands to edit settings.";
        }
        else if (draft.RequiresRepair)
        {
            saveStatus.Text = "Review and save the settings to resume mouse actions.";
            saveButton.IsEnabled = true;
        }

        Title = WindowTitle;
        SystemBackdrop = new MicaBackdrop();

        if (Resource<Style>("AccentButtonStyle") is Style accentStyle)
        {
            saveButton.Style = accentStyle;
        }

        saveButton.Click += (_, _) => Save();
        pauseButton.Click += (_, _) =>
        {
            try
            {
                this.togglePause();
            }
            catch (Exception error)
            {
                ShowError("Could not change the pause state", error);
            }
        };

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(page);
        body.Children.Add(feedback);
        Grid.SetRow(feedback, 1);
        var footer = BuildFooter();
        body.Children.Add(footer);
        Grid.SetRow(footer, 2);

        var navigation = new NavigationView
        {
            PaneTitle = "MouseHands",
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            AlwaysShowHeader = false,
            OpenPaneLength = 216,
            ExpandedModeThresholdWidth = 750,
            CompactModeThresholdWidth = 480,
            Content = body
        };
        var buttons = NavigationItem("Side buttons", "\uE962", BuildButtonsPage);
        navigation.MenuItems.Add(buttons);
        navigation.MenuItems.Add(NavigationItem("Swipes", "\uE927", BuildSwipesPage));
        navigation.MenuItems.Add(NavigationItem("General", "\uE713", () => generalPage ??= BuildGeneralPage()));
        navigation.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem { Tag: Func<StackPanel> build })
            {
                page.Content = build();
                page.ChangeView(null, 0, null, true);
            }
        };
        Content = navigation;
        navigation.SelectedItem = buttons;
        page.Content ??= BuildButtonsPage();
        ConfigureTitleBar(navigation);
    }

    private void ConfigureTitleBar(FrameworkElement root)
    {
        var window = AppWindow;
        if (File.Exists(AppIcon.FilePath))
        {
            try
            {
                window.SetIcon(AppIcon.FilePath);
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or ExternalException)
            {
                // Keep the system window icon if the optional icon cannot be loaded.
            }
        }

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = window.TitleBar;
        var themeSettings = ThemeSettings.CreateForWindowId(window.Id);
        var dispatcher = DispatcherQueue;
        bool closed = false;
        root.ActualThemeChanged += OnThemeChanged;
        themeSettings.Changed += OnContrastChanged;
        Closed += (_, _) =>
        {
            closed = true;
            root.ActualThemeChanged -= OnThemeChanged;
            themeSettings.Changed -= OnContrastChanged;
        };
        ApplyTheme();

        void OnThemeChanged(FrameworkElement sender, object args) => ApplyTheme();
        void OnContrastChanged(ThemeSettings sender, object args) => dispatcher.TryEnqueue(ApplyTheme);

        void ApplyTheme()
        {
            if (closed)
            {
                return;
            }

            if (themeSettings.HighContrast)
            {
                titleBar.ResetToDefault();
                return;
            }

            bool dark = root.ActualTheme == ElementTheme.Dark;
            var background = Gray(dark ? 32 : 243);
            var foreground = Gray(dark ? 245 : 26);
            var inactiveBackground = Gray(dark ? 37 : 245);
            var inactiveForeground = Gray(dark ? 166 : 97);

            titleBar.BackgroundColor = titleBar.ButtonBackgroundColor = background;
            titleBar.ForegroundColor = titleBar.ButtonForegroundColor = foreground;
            titleBar.InactiveBackgroundColor = titleBar.ButtonInactiveBackgroundColor = inactiveBackground;
            titleBar.InactiveForegroundColor = titleBar.ButtonInactiveForegroundColor = inactiveForeground;
            titleBar.ButtonHoverBackgroundColor = Gray(dark ? 50 : 231);
            titleBar.ButtonPressedBackgroundColor = Gray(dark ? 61 : 217);
            titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = foreground;
        }

        static Color Gray(int value)
        {
            byte shade = (byte)value;
            return Color.FromArgb(255, shade, shade, shade);
        }
    }

    public void SetRuntimeStatus(string text)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => SetRuntimeStatus(text));
            return;
        }

        runtimeStatus.Text = text;
    }

    public bool HasUnsavedChanges => draftEdited || editingAction;

    public void UpdateStartup(bool enabled)
    {
        startupEnabled = enabled;
        if (startupSwitch != null)
        {
            applyingStartup = true;
            startupSwitch.IsOn = enabled;
            applyingStartup = false;
        }
    }

    public void ShowNotice(string title, string message)
    {
        feedback.Severity = InfoBarSeverity.Warning;
        feedback.Title = title;
        feedback.Message = message;
        feedback.IsOpen = true;
    }

    public void SetPaused(bool paused)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => SetPaused(paused));
            return;
        }

        pauseButton.Content = paused ? "Resume" : "Pause";
    }

    private Border BuildFooter()
    {
        var row = TwoColumns(GridUnitType.Star, GridUnitType.Auto);
        row.MinHeight = 60;
        row.Padding = new Thickness(24, 12, 24, 12);
        row.Children.Add(saveStatus);
        row.Children.Add(saveButton);
        saveButton.HorizontalAlignment = HorizontalAlignment.Right;
        StackPairWhenNarrow(row, saveButton, 340);
        return new Border
        {
            Style = ThemeStyle("Divider"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = row
        };
    }

    private StackPanel BuildButtonsPage()
    {
        var content = Page("Side buttons", "Choose what each mouse side button does.");
        content.Children.Add(BuildButtonCard("Button 4", draft.ButtonFour));
        content.Children.Add(BuildButtonCard("Button 5", draft.ButtonFive));
        return content;
    }

    private Border BuildButtonCard(string title, ButtonBinding binding)
    {
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(Heading(title, 18, AutomationHeadingLevel.Level2));
        var mode = new ComboBox
        {
            Header = "Mode",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = ButtonModes.Select(option => option.Label).ToArray(),
            IsEnabled = !draft.RequiresReload
        };
        AutomationProperties.SetName(mode, title + " mode");
        content.Children.Add(mode);
        var detail = Label("");
        content.Children.Add(detail);

        var actionRow = ActionRow("Action", title, binding.Action, false, chosen => binding.Action = chosen);
        var shortPressRow = ActionRow("Short press", title + " short press", binding.ShortPressAction, true,
            chosen => binding.ShortPressAction = chosen);
        content.Children.Add(actionRow);
        content.Children.Add(shortPressRow);

        var currentMode = Array.FindIndex(ButtonModes, option => option.Mode == binding.Mode);
        mode.SelectedIndex = currentMode;
        UpdateMode();
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex >= 0)
            {
                binding.Mode = ButtonModes[mode.SelectedIndex].Mode;
                UpdateMode();
                MarkEdited();
            }
        };
        return Card(content);

        void UpdateMode()
        {
            detail.Text = mode.SelectedIndex >= 0 ? ButtonModes[mode.SelectedIndex].Detail : "";
            actionRow.Visibility = binding.Mode == ButtonMode.Action ? Visibility.Visible : Visibility.Collapsed;
            shortPressRow.Visibility = binding.Mode is ButtonMode.ThreeFingers or ButtonMode.FourFingers
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private Grid ActionRow(string label, string target, MouseAction value, bool allowNative, Action<MouseAction> update)
    {
        var row = TwoColumns(GridUnitType.Auto, GridUnitType.Star);
        row.Margin = new Thickness(0, 5, 0, 0);
        row.Children.Add(Label(label));
        var button = ActionButton(target, value, allowNative, update);
        row.Children.Add(button);
        StackPairWhenNarrow(row, button, 320);
        return row;
    }

    private StackPanel BuildSwipesPage()
    {
        var content = Page("Swipes", "Assign an action to each direction for 3-finger and 4-finger swipes.");
        var fingers = new SelectorBar();
        var three = new SelectorBarItem { Text = "3 fingers" };
        var four = new SelectorBarItem { Text = "4 fingers" };
        fingers.Items.Add(three);
        fingers.Items.Add(four);
        fingers.SelectedItem = swipeFingers == 3 ? three : four;
        AutomationProperties.SetName(fingers, "Swipe mode");
        content.Children.Add(fingers);

        var directionHeading = Heading("", 18, AutomationHeadingLevel.Level2);
        var directions = new StackPanel();
        var directionSettings = new StackPanel { Spacing = 8 };
        directionSettings.Children.Add(directionHeading);
        directionSettings.Children.Add(Card(directions, new Thickness(0)));
        content.Children.Add(directionSettings);
        FillSwipeRows();
        fingers.SelectionChanged += (_, _) =>
        {
            if (fingers.SelectedItem != null)
            {
                swipeFingers = fingers.SelectedItem == four ? 4 : 3;
                FillSwipeRows();
            }
        };
        content.Children.Add(BuildDistanceCard());
        return content;

        void FillSwipeRows()
        {
            var fingerCount = swipeFingers;
            directionHeading.Text = $"{fingerCount}-finger swipe actions";
            directions.Children.Clear();
            foreach (var (direction, label, arrow) in Directions)
            {
                var row = TwoColumns(GridUnitType.Auto, GridUnitType.Star);
                row.MinHeight = 46;
                row.ColumnDefinitions[0].Width = new GridLength(125);
                row.Padding = new Thickness(16, 5, 16, 5);
                var directionLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                directionLabel.Children.Add(new TextBlock
                {
                    Text = arrow, Width = 20, FontSize = 19, VerticalAlignment = VerticalAlignment.Center
                });
                directionLabel.Children.Add(Label(label, false));
                row.Children.Add(directionLabel);
                var action = ActionButton(fingerCount + "-finger swipe " + label,
                    draft.GetSwipe(fingerCount, direction), true,
                    chosen => draft.SetSwipe(fingerCount, direction, chosen));
                row.Children.Add(action);
                StackPairWhenNarrow(row, action, 360);
                if (directions.Children.Count == 0)
                {
                    directions.Children.Add(row);
                }
                else
                {
                    directions.Children.Add(new Border
                    {
                        Style = ThemeStyle("Divider"),
                        BorderThickness = new Thickness(0, 1, 0, 0),
                        Child = row
                    });
                }
            }
        }
    }

    private Border BuildDistanceCard()
    {
        var content = new StackPanel { Spacing = 4 };
        var top = TwoColumns(GridUnitType.Star, GridUnitType.Auto);
        top.Children.Add(Heading("Swipe distance", 18, AutomationHeadingLevel.Level2));
        var current = Label(draft.SwipeDistance + " px", false);
        top.Children.Add(current);
        Grid.SetColumn(current, 1);
        content.Children.Add(top);
        content.Children.Add(Label("How far to move before a swipe starts. This applies to both finger counts."));

        var distance = new Slider
        {
            Minimum = 15,
            Maximum = 150,
            StepFrequency = 1,
            SmallChange = 1,
            LargeChange = 10,
            Value = draft.SwipeDistance,
            IsEnabled = !draft.RequiresReload
        };
        AutomationProperties.SetName(distance, "Swipe distance in pixels");
        distance.ValueChanged += (_, args) =>
        {
            draft.SwipeDistance = (int)Math.Round(args.NewValue);
            current.Text = draft.SwipeDistance + " px";
            MarkEdited();
        };
        content.Children.Add(distance);
        var range = TwoColumns(GridUnitType.Star, GridUnitType.Auto);
        range.Children.Add(Label("15 px"));
        var maximum = Label("150 px");
        range.Children.Add(maximum);
        Grid.SetColumn(maximum, 1);
        content.Children.Add(range);
        return Card(content);
    }

    private StackPanel BuildGeneralPage()
    {
        var content = Page("General", "Manage startup and background operation.");
        var startup = new ToggleSwitch
        {
            Header = "Start with Windows",
            IsOn = startupEnabled
        };
        startupSwitch = startup;
        var startupPanel = new StackPanel { Spacing = 6 };
        startupPanel.Children.Add(startup);
        startupPanel.Children.Add(Label("Launch MouseHands when you sign in."));
        startup.Toggled += async (_, _) =>
        {
            if (applyingStartup || !startup.IsEnabled || startup.IsOn == startupEnabled)
            {
                return;
            }

            startup.IsEnabled = false;
            try
            {
                UpdateStartup(await setStartup(startup.IsOn, startup.XamlRoot));
                feedback.IsOpen = false;
            }
            catch (Exception error)
            {
                UpdateStartup(startupEnabled);
                ShowError("Could not change Windows startup", error);
            }
            finally
            {
                startup.IsEnabled = true;
            }
        };
        content.Children.Add(Card(startupPanel));

        var runtimePanel = new StackPanel { Spacing = 8 };
        runtimePanel.Children.Add(Heading("Background operation", 18, AutomationHeadingLevel.Level2));
        runtimePanel.Children.Add(runtimeStatus);
        runtimePanel.Children.Add(pauseButton);
        content.Children.Add(Card(runtimePanel));
        return content;
    }

    private Button ActionButton(string target, MouseAction action, bool allowNative, Action<MouseAction> update)
    {
        var text = Label("", false);
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var button = new Button
        {
            Content = text,
            IsEnabled = !draft.RequiresReload,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        RefreshLabel();
        button.Click += async (_, _) =>
        {
            if (editingAction)
            {
                return;
            }

            editingAction = true;
            try
            {
                var chosen = await ChooseActionAsync(target, action, allowNative);
                if (chosen is not null && chosen != action)
                {
                    update(chosen);
                    action = chosen;
                    RefreshLabel();
                    MarkEdited();
                }
            }
            catch (Exception error)
            {
                ShowError("Could not choose an action", error);
            }
            finally
            {
                editingAction = false;
            }
        };
        return button;

        void RefreshLabel()
        {
            var label = ActionCatalog.Options.FirstOrDefault(option => option.Id == action.Id)?.Label ?? action.Id;
            text.Text = string.IsNullOrWhiteSpace(action.Argument) ? label : $"{label} ({action.Argument})";
            ToolTipService.SetToolTip(button, text.Text);
            AutomationProperties.SetName(button, $"{target} action, {text.Text}");
        }
    }

    private async Task<MouseAction?> ChooseActionAsync(string target, MouseAction current, bool allowNative)
    {
        var options = ActionCatalog.Options.Where(option => allowNative || option.Id != "native").ToArray();
        var search = new TextBox { PlaceholderText = "Search actions" };
        AutomationProperties.SetName(search, "Search actions");
        var available = page.XamlRoot.Size;
        var list = new ListView
        {
            Height = Math.Clamp(available.Height - 230, 80, 216),
            SelectionMode = ListViewSelectionMode.Single
        };
        AutomationProperties.SetName(list, "Available actions");
        var empty = Label("No actions found.");
        var argument = new TextBox
        {
            Text = current.Argument,
            IsSpellCheckEnabled = false
        };
        var validation = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(search);
        content.Children.Add(list);
        content.Children.Add(empty);
        content.Children.Add(argument);
        content.Children.Add(validation);
        var dialog = new ContentDialog
        {
            XamlRoot = page.XamlRoot,
            Title = target + " action",
            Content = new ScrollViewer
            {
                Content = content,
                MaxHeight = Math.Max(90, available.Height - 140),
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            PrimaryButtonText = "Use action",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (available.Width < 350)
        {
            dialog.Resources["ContentDialogMinWidth"] = 0d;
            dialog.Resources["ContentDialogPadding"] = new Thickness(12);
        }

        var chosen = options.FirstOrDefault(option => option.Id == current.Id);
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal) { [current.Id] = current.Argument };
        bool rebuilding = false;
        search.TextChanged += (_, _) => FillResults();
        list.SelectionChanged += (_, _) =>
        {
            if (!rebuilding && list.SelectedItem is ListViewItem { Tag: ActionOption selected })
            {
                if (chosen?.Id != selected.Id)
                {
                    if (chosen is not null && !string.IsNullOrEmpty(chosen.Prompt))
                    {
                        inputs[chosen.Id] = argument.Text;
                    }
                    chosen = selected;
                    argument.Text = inputs.GetValueOrDefault(chosen.Id) ?? "";
                }
                RefreshChoice();
            }
        };
        argument.TextChanged += (_, _) => RefreshChoice();
        dialog.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string error = "Choose an action.";
            if (chosen == null || !ActionCatalog.TryValidate(CreateAction(chosen), allowNative, out error))
            {
                args.Cancel = true;
                validation.Title = error;
                validation.IsOpen = true;
                if (argument.Visibility == Visibility.Visible)
                {
                    argument.Focus(FocusState.Programmatic);
                }
            }
        };
        FillResults();

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || chosen is null)
        {
            return null;
        }

        return CreateAction(chosen);

        MouseAction CreateAction(ActionOption option) =>
            new(option.Id, string.IsNullOrEmpty(option.Prompt) ? "" : argument.Text.Trim());

        void FillResults()
        {
            rebuilding = true;
            list.Items.Clear();
            var terms = search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (var option in options)
            {
                var searchable = $"{option.Label} {option.Group} {option.Id}";
                if (!terms.All(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var row = TwoColumns(GridUnitType.Star, GridUnitType.Auto);
                row.Children.Add(Label(option.Label, false));
                var group = Label(option.Group);
                row.Children.Add(group);
                Grid.SetColumn(group, 1);
                var item = new ListViewItem { Tag = option, Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(item, $"{option.Label}, {option.Group}");
                list.Items.Add(item);
                if (chosen?.Id == option.Id)
                {
                    list.SelectedItem = item;
                }
            }

            rebuilding = false;
            empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = list.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            RefreshChoice();
            if (list.SelectedItem is ListViewItem selectedItem)
            {
                list.ScrollIntoView(selectedItem);
            }
        }

        void RefreshChoice()
        {
            validation.IsOpen = false;
            bool selected = list.SelectedItem is not null && chosen is not null;
            bool needsArgument = selected && !string.IsNullOrWhiteSpace(chosen!.Prompt);
            argument.Visibility = needsArgument ? Visibility.Visible : Visibility.Collapsed;
            if (needsArgument)
            {
                argument.Header = chosen!.Prompt;
            }
            dialog.IsPrimaryButtonEnabled = selected && (!needsArgument || !string.IsNullOrWhiteSpace(argument.Text));
        }
    }

    private void MarkEdited()
    {
        draftEdited = true;
        saveButton.IsEnabled = !draft.RequiresReload;
        saveStatus.Text = "Unsaved changes";
    }

    private void Save()
    {
        try
        {
            save(draft);
            draftEdited = false;
            saveButton.IsEnabled = false;
            saveStatus.Text = "Changes saved";
            feedback.IsOpen = false;
        }
        catch (Exception error)
        {
            ShowError("Could not save settings", error);
        }
    }

    private void ShowError(string title, Exception error)
    {
        feedback.Severity = InfoBarSeverity.Error;
        feedback.Title = title;
        feedback.Message = error.Message;
        feedback.IsOpen = true;
    }

    private static NavigationViewItem NavigationItem(string label, string glyph, Func<StackPanel> build) =>
        new() { Content = label, Icon = new FontIcon { Glyph = glyph }, Tag = build };

    private static StackPanel Page(string title, string description)
    {
        var pageContent = new StackPanel { Spacing = 14, Margin = new Thickness(24, 20, 24, 26), MaxWidth = 850 };
        var header = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(Heading(title, 32, AutomationHeadingLevel.Level1));
        header.Children.Add(Label(description));
        pageContent.Children.Add(header);
        return pageContent;
    }

    private static TextBlock Heading(string text, double size, AutomationHeadingLevel level)
    {
        var heading = Label(text, false);
        heading.FontSize = size;
        heading.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(heading, level);
        return heading;
    }

    private static TextBlock Label(string text, bool secondary = true)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (secondary)
        {
            block.Style = ThemeStyle("SecondaryText");
        }
        return block;
    }

    private static Grid TwoColumns(GridUnitType left, GridUnitType right)
    {
        var grid = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, left) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, right) });
        return grid;
    }

    private static void StackPairWhenNarrow(Grid row, FrameworkElement second, double breakpoint)
    {
        var left = row.ColumnDefinitions[0].Width;
        var right = row.ColumnDefinitions[1].Width;
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.SizeChanged += (_, args) => Arrange(args.NewSize.Width < breakpoint);
        Arrange(true);

        void Arrange(bool stack)
        {
            row.ColumnDefinitions[0].Width = stack ? new GridLength(1, GridUnitType.Star) : left;
            row.ColumnDefinitions[1].Width = stack ? new GridLength(0) : right;
            row.ColumnSpacing = stack ? 0 : 12;
            row.RowSpacing = stack ? 6 : 0;
            Grid.SetColumn(second, stack ? 0 : 1);
            Grid.SetRow(second, stack ? 1 : 0);
        }
    }

    private static Style ThemeStyle(string name) => (Style)ThemeStyles.Value[name];

    private static Border Card(UIElement child, Thickness? padding = null) => new()
    {
        Style = ThemeStyle("Card"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding ?? new Thickness(16),
        Child = child
    };

    private static T? Resource<T>(string name) where T : class =>
        Application.Current.Resources.TryGetValue(name, out var value) ? value as T : null;
}
