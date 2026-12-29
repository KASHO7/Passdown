using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.PlacementSyncPreview;

/// <summary>Phase 43D3: the real screens and services over simulated computers. See the project file.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        if (args is ["--check"])
        {
            return CheckAsync().GetAwaiter().GetResult();
        }

        return AppBuilder.Configure<PreviewApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Prepares every scenario without a window and looks at it; for a first check of a new build.</summary>
    private static async Task<int> CheckAsync()
    {
        foreach (var (name, title, _) in PlacementSyncLab.Scenarios)
        {
            using var lab = await PlacementSyncLab.CreateAsync(name);
            var screen = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
            await screen.LoadCommand.ExecuteAsync(null);
            Console.WriteLine($"{title}: {screen.Stage}");
            if (screen.IsProblem)
            {
                return 1;
            }
        }

        using (var saved = await PlacementSyncLab.CreateAsync("NoBackupReady"))
        {
            var screen = new PlacementSyncViewModel(saved.Here.Workflow, saved.Folder);
            await screen.LoadCommand.ExecuteAsync(null);
            await screen.CheckCurrentCommand.ExecuteAsync(null);
            await screen.KeepCurrentCommand.ExecuteAsync(null);
            Console.WriteLine($"Without a usable backup: {saved.Here.Recovery.Check()}");
            if (saved.Here.Recovery.Check() != Carowinds.Passdown.Application.Placement.PlacementRestoreState.None)
            {
                return 1;
            }
        }

        using (var roles = await PlacementSyncLab.CreateAsync("RoleChanges"))
        {
            await roles.ExchangeAsync();
            var isRefused = (await roles.Here.Roster.LoadAsync()).Roster.IsUnsettled("Synthetic Kim");
            Console.WriteLine($"Admissions One after contradictory roles: {(isRefused ? "refused" : "allowed")}");
            if (!isRefused)
            {
                return 1;
            }
        }

        using var stopped = await PlacementSyncLab.CreateAsync("InterruptedRestore");
        var placement = new PlacementViewModel(stopped.Here.Placement, null, null, null, null, () => PlacementSyncLab.Day, rulesStore: stopped.Here.Rules, restore: stopped.Here.Recovery);
        await placement.ActivateAsync();
        await placement.FinishRestoreCommand.ExecuteAsync(null);
        var state = stopped.Here.Recovery.Check();
        Console.WriteLine($"Placement after finishing the restore: {state}");
        return state == Carowinds.Passdown.Application.Placement.PlacementRestoreState.None ? 0 : 1;
    }
}

/// <summary>The app's styles without the app: no services, settings, database or update check are created.</summary>
internal sealed class PreviewApp : Application
{
    public override void Initialize()
    {
        DataTemplates.Add(new ViewLocator());
        Resources.MergedDictionaries.Add(new ResourceInclude((Uri?)null) { Source = new Uri("avares://Carowinds.Passdown.Desktop/Themes/PassdownTokens.axaml") });
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Carowinds.Passdown.Desktop/Themes/PassdownStyles.axaml") });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new PreviewWindow();
            desktop.MainWindow = window;
            if (desktop.Args is ["--picture", var path])
            {
                window.Opened += async (_, _) => // one picture of the opened window, then close
                {
                    await Task.Delay(3000);
                    var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
                    bitmap.Render(window);
                    bitmap.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    window.Close();
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class PreviewWindow : Window
{
    private readonly ContentControl _screen = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _line = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _scenarios = new() { MinWidth = 300, ItemsSource = PlacementSyncLab.Scenarios.Select(s => s.Title).ToArray() };
    private readonly ToggleButtonPair _backups;
    private readonly ToggleButtonPair _folder;
    private readonly List<Button> _buttons = [];
    private PlacementSyncLab? _lab;
    private PlacementSyncViewModel? _current;
    private int _changes;

    public PreviewWindow()
    {
        Title = "TEST PROGRAM - Placement synchronization screens (synthetic data)";
        (Width, Height, MinWidth, MinHeight) = (1280, 960, 700, 500);
        this.Bind(BackgroundProperty, this.GetResourceObservable("PassdownAppBackgroundBrush"));
        Avalonia.Automation.AutomationProperties.SetName(_scenarios, "Scenario");

        _backups = new ToggleButtonPair(Button("Block backups", () => SetAsync(_backups!, on => _lab!.BlockBackups(on))), "Block backups", "Allow backups again");
        _folder = new ToggleButtonPair(Button("Hide sync folder", () => SetAsync(_folder!, on => _lab!.HideFolder(on))), "Hide sync folder", "Bring sync folder back");
        var tools = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        tools.Children.AddRange(
        [
            _scenarios,
            Button("Start again", () => OpenAsync(_scenarios.SelectedIndex)),
            Button("Open Placement", OpenPlacementAsync),
            Button("Close and reopen", () => { _lab!.Here.Restart(); return ShowAsync("Reopened with the same files."); }),
            Button("Other computer changes", async () =>
            {
                var name = $"Synthetic Change {++_changes}";
                await Task.Run(() => _lab!.OtherComputerChangesAsync(name));
                Say($"The other computer saved \"{name}\" (Guest Services, Closing, Oct 17) and its files arrived here. This screen was not told.");
            }),
            Button("This computer changes", async () =>
            {
                var name = $"Synthetic Local {++_changes}";
                await Task.Run(() => _lab!.Here.SetAsync(PlacementSyncLab.Day, Carowinds.Passdown.Application.Placement.PlacementField.Close("guest-services"), name));
                Say($"\"{name}\" was saved on this computer (Guest Services, Closing, Oct 17). This screen was not told.");
            }),
            Button("Switch folder", () => { _lab!.UseOtherFolder(); return ShowAsync("This computer now points at " + (_lab.Folder == _lab.Here.Folder ? "the first folder." : "a second folder.")); }),
            _folder.Button,
            _backups.Button,
            Button("Interrupt next confirm", () => { _lab!.Here.InterruptNextConfirm(); Say("The next confirmation will be interrupted part-way."); return Task.CompletedTask; }),
            Button("Interrupt next restore", () => { _lab!.Here.InterruptNextRestore(); Say("The next restore will be interrupted part-way."); return Task.CompletedTask; }),
            Button("Exchange with others", async () => { await Task.Run(() => _lab!.ExchangeAsync()); Say("Files were exchanged and every simulated computer synchronized."); }),
            Button("Show all data", ShowDataAsync),
            Button("Light / Dark", () =>
            {
                Avalonia.Application.Current!.RequestedThemeVariant = ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
                return Task.CompletedTask;
            }),
            Button("Small / Large", () => { (Width, Height) = Width > 1000 ? (960, 740) : (1280, 960); return Task.CompletedTask; }),
        ]);

        var top = new Border { Padding = new Thickness(12, 8), BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = Brushes.DarkOrange, Child = new StackPanel { Spacing = 6, Children = { tools, _line } } };
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Children = { top, _screen } };
        _scenarios.SelectionChanged += async (_, _) => await RunAsync(() => OpenAsync(_scenarios.SelectedIndex));
        Opened += (_, _) => _scenarios.SelectedIndex = 0;
        Closed += (_, _) => _lab?.Dispose();
    }

    private Button Button(string text, Func<Task> act)
    {
        var button = new Button { Content = text };
        button.Classes.Add("secondaryAction");
        button.Click += async (_, _) => await RunAsync(act);
        _buttons.Add(button);
        return button;
    }

    private async Task RunAsync(Func<Task> act)
    {
        _buttons.ForEach(b => b.IsEnabled = false);
        try
        {
            await act();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Say("The simulation could not do that now: " + ex.Message);
        }
        finally
        {
            _buttons.ForEach(b => b.IsEnabled = true);
        }
    }

    private async Task OpenAsync(int index)
    {
        _lab?.Dispose();
        _backups.Reset();
        _folder.Reset();
        _screen.Content = null;
        Say("Preparing the simulated computers…");
        _lab = await Task.Run(() => PlacementSyncLab.CreateAsync(PlacementSyncLab.Scenarios[index].Name));
        await ShowAsync("Everything here is synthetic and lives in " + _lab.Root);
    }

    private async Task ShowAsync(string text)
    {
        if (_current is not null)
        {
            _current.Closed -= OnScreenClosed;
        }

        _current = new PlacementSyncViewModel(_lab!.Here.Workflow, _lab.Folder);
        _current.Closed += OnScreenClosed;
        _screen.Content = new PlacementSyncView { DataContext = _current };
        Say(text);
        await _current.LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Phase 43D3A: the ordinary Placement section over the same files; an unfinished restore has to show there too.</summary>
    private async Task OpenPlacementAsync()
    {
        _lab!.Here.Restart();
        var here = _lab.Here;
        var placement = new PlacementViewModel(here.Placement, null, null, null, null, () => PlacementSyncLab.Day, rulesStore: here.Rules, roster: new Carowinds.Passdown.Desktop.Services.AdmissionsRosterState(here.Roster), restore: here.Recovery);
        _screen.Content = new PlacementView { DataContext = placement };
        await placement.ActivateAsync();
        Say("The ordinary Placement section of this computer (no park hours or picture here). \"Close and reopen\" goes back to synchronization.");
    }

    private void OnScreenClosed(object? sender, EventArgs e)
    {
        _screen.Content = null;
        Say("The screen was closed. Use \"Close and reopen\" to open it again, or \"Show all data\" to see what each computer has.");
    }

    private Task SetAsync(ToggleButtonPair pair, Action<bool> set)
    {
        set(!pair.IsOn);
        pair.Flip();
        Say(pair.IsOn ? $"On. Press \"{pair.Button.Content}\" to undo." : "Back to normal.");
        return Task.CompletedTask;
    }

    private async Task ShowDataAsync()
    {
        var columns = new List<(string Name, IReadOnlyList<string> Lines)> { ("This computer", await Task.Run(() => _lab!.Here.ShowAsync())) };
        for (var i = 0; i < _lab!.Others.Count; i++)
        {
            columns.Add(($"Other computer {i + 1}", await _lab.Others[i].ShowAsync()));
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 30, Margin = new Thickness(20) };
        foreach (var (name, lines) in columns)
        {
            row.Children.Add(new StackPanel { Width = 380, Spacing = 4, Children = { new TextBlock { Text = name, FontWeight = FontWeight.Bold }, new TextBlock { Text = string.Join(Environment.NewLine, lines), TextWrapping = TextWrapping.Wrap } } });
        }

        var window = new Window { Title = "What each simulated computer has", Width = 900, Height = 600, Content = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = row } };
        await window.ShowDialog(this);
    }

    private void Say(string text) => _line.Text = text;

    private sealed class ToggleButtonPair(Button button, string off, string on)
    {
        public Button Button { get; } = button;

        public bool IsOn { get; private set; }

        public void Flip()
        {
            IsOn = !IsOn;
            Button.Content = IsOn ? on : off;
        }

        public void Reset()
        {
            if (IsOn)
            {
                Flip();
            }
        }
    }
}
