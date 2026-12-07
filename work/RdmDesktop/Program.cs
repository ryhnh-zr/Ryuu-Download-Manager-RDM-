using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using AriaFetch;
using System.Diagnostics;

internal class Program
{
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<RdmApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

internal sealed class RdmApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new DownloadsWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class DownloadsWindow : Window
{
    readonly DownloadManager manager = new();
    readonly TextBox urls = new() { AcceptsReturn = true, MinHeight = 62, MaxHeight = 100 };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    readonly ListBox jobs = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool stopping, stopped;

    static string T(string key) => UiText.Get(key);
    static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    static Button Action(string label, Func<Task> command, TextBlock feedback)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => { try { await command(); } catch (Exception ex) { feedback.Text = ex.Message; } };
        return button;
    }

    public DownloadsWindow()
    {
        Title = "RDM · Ryuu Download Manager";
        Width = 1040; Height = 680; MinWidth = 720; MinHeight = 510;
        jobs.ItemsSource = manager.Jobs;
        manager.Message += message => Dispatcher.UIThread.Post(() => status.Text = message);
        timer.Tick += (_, _) => { manager.ProcessScheduledJobs(); foreach (var j in manager.Jobs) j.RefreshRetryStatus(); };
        Build();
        timer.Start();
        Opened += async (_, _) =>
        {
            manager.StartQueuedJobs();
            var args = Environment.GetCommandLineArgs();
            if (args.Length != 4 || args[1] != "--smoke-test") return;
            try
            {
                if (Environment.GetEnvironmentVariable("ARIAFETCH_DATA_DIR") == null ||
                    Environment.GetEnvironmentVariable("ARIAFETCH_DOWNLOAD_DIR") == null)
                    throw new InvalidOperationException("Set isolated smoke-test directories first.");
                manager.AddUrls([args[2]]);
                var job = manager.Jobs[0];
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (job.Status is DownloadStatus.Downloading or DownloadStatus.Queued) await Task.Delay(50, timeout.Token);
                if (job.Status != DownloadStatus.Completed || !File.ReadAllBytes(job.OutputPath).SequenceEqual(File.ReadAllBytes(args[3])))
                    throw new IOException("Downloaded content did not match test fixture.");
                if (!manager.GetHistory().Any(h => h.Url == args[2])) throw new IOException("History entry missing.");
                Build();
                if (manager.StateSaveWarning != null) throw new IOException(manager.StateSaveWarning);
                Console.WriteLine("PASS: desktop startup, transfer, content, history and UI rebuild");
                Environment.ExitCode = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { Close(); }
        };
        Closing += async (_, e) =>
        {
            if (stopped) return;
            e.Cancel = true;
            if (stopping) return;
            stopping = true; timer.Stop();
            try { await manager.StopAllAsync(); } finally { stopped = true; Close(); }
        };
    }

    void Build()
    {
        foreach (var control in new Control[] { urls, jobs, status })
            if (control.Parent is Panel oldParent) oldParent.Children.Remove(control);
        UiText.SetLanguage(manager.UiLanguage);
        FlowDirection = UiText.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        RequestedThemeVariant = manager.UiTheme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(28) };
        var backdrop = new Grid();
        using var stream = AssetLoader.Open(new Uri("avares://RDM/Assets/sakura-night.png"));
        backdrop.Children.Add(new Image { Source = new Bitmap(stream), Stretch = Stretch.UniformToFill });
        backdrop.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#DB192D52")), CornerRadius = new CornerRadius(14), Margin = new Thickness(14) });
        backdrop.Children.Add(grid);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(0,0,0,12) };
        header.Children.Add(new TextBlock { Text = "RDM", FontWeight = FontWeight.Bold, FontSize = 22, Foreground = Brushes.White });
        var tagline = new TextBlock { Text = "Your free download manager", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White };
        Grid.SetColumn(tagline,1); header.Children.Add(tagline); grid.Children.Add(header);
        var add = new StackPanel { Spacing = 8 };
        urls.Watermark = T("LinkInstructions"); urls.FlowDirection = FlowDirection.LeftToRight;
        add.Children.Add(urls);
        var actions = Row();
        actions.Children.Add(Action(T("AddLink"), () => { Add(null); return Task.CompletedTask; }, status));
        actions.Children.Add(Action(T("Scheduler"), Schedule, status));
        actions.Children.Add(Action(T("StartAll"), manager.StartAllAsync, status));
        actions.Children.Add(Action(T("PauseAll"), manager.PauseAllAsync, status));
        actions.Children.Add(Action(T("Settings"), Settings, status));
        actions.Children.Add(Action(T("History"), History, status));
        add.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        Grid.SetRow(add,1); grid.Children.Add(add);
        jobs.Margin = new Thickness(0,12);
        jobs.ItemTemplate = new FuncDataTemplate<DownloadJob>((j, _) =>
        {
            var card = new StackPanel { Spacing = 4, Margin = new Thickness(8), MinWidth = 360 };
            TextBlock Bound(string property)
            {
                var text = new TextBlock(); text.Bind(TextBlock.TextProperty, new Binding(property)); return text;
            }
            card.Children.Add(Bound(nameof(j.FileName)));
            var progress = new ProgressBar { Maximum = 100, Height = 6, Foreground = Brush.Parse(j.FileAccent) };
            progress.Bind(ProgressBar.ValueProperty,new Binding(nameof(j.Progress))); card.Children.Add(progress);
            var info = Row();
            foreach (var prop in new[]{nameof(j.StatusText),nameof(j.ProgressText),nameof(j.SpeedText),nameof(j.RemainingText)}) info.Children.Add(Bound(prop));
            card.Children.Add(info);
            var buttons = Row();
            buttons.Children.Add(Action(T("Pause"), () => manager.PauseAsync(j), status));
            buttons.Children.Add(Action(T("Resume"), () => manager.ResumeAsync(j), status));
            buttons.Children.Add(Action(T("ShowFolder"), () => { Process.Start(new ProcessStartInfo(manager.GetDestinationFolder(j)) { UseShellExecute = true }); return Task.CompletedTask; }, status));
            buttons.Children.Add(Action(T("ChangeSaveFolder"), async () => { var folder = await Folder(); if (folder != null) await manager.SetJobDestinationAsync(j, folder); }, status));
            buttons.Children.Add(Action(T("Remove"), () => manager.RemoveAsync(j), status));
            card.Children.Add(buttons); return card;
        });
        Grid.SetRow(jobs,2); grid.Children.Add(jobs); status.Foreground = Brushes.White; Grid.SetRow(status,3); grid.Children.Add(status);
        // Reparent reusable controls when a language or theme change rebuilds the view.
        Content = backdrop;
    }

    void Add(DateTimeOffset? when)
    {
        if (!DownloadManager.TryParseUrlList(urls.Text, out var links)) { status.Text = T("LinkInstructions"); return; }
        var count = manager.AddUrls(links, when); status.Text = count == 0 ? T("Duplicate") : UiText.Format("AddedToQueue", count); urls.Clear();
    }

    Task<string?> Folder() => PickFolder();
    async Task<string?> PickFolder() => (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false })).FirstOrDefault()?.TryGetLocalPath();
    Window Dialog(string title, StackPanel body) => new() { Title = title, Width = 530, Height = 460, Content = new ScrollViewer { Content = body }, FlowDirection = FlowDirection, WindowStartupLocation = WindowStartupLocation.CenterOwner };
    static StackPanel Body() => new() { Margin = new Thickness(20), Spacing = 10 };

    async Task Schedule()
    {
        var body = Body(); var dialog = Dialog(T("Scheduler"),body);
        var date = new CalendarDatePicker { SelectedDate = DateTime.Today };
        var time = new TimePicker { SelectedTime = DateTime.Now.AddMinutes(5).TimeOfDay };
        body.Children.Add(date); body.Children.Add(time);
        var hint = new TextBlock(); body.Children.Add(hint);
        body.Children.Add(Action(T("SaveSchedule"), () => {
            if (date.SelectedDate == null || time.SelectedTime == null || date.SelectedDate.Value.Date + time.SelectedTime.Value <= DateTime.Now) hint.Text = T("FutureTimeRequired");
            else { Add(date.SelectedDate.Value.Date + time.SelectedTime.Value); dialog.Close(); }
            return Task.CompletedTask;
        },hint));
        await dialog.ShowDialog(this);
    }

    async Task Settings()
    {
        var body = Body(); var dialog = Dialog(T("Settings"),body);
        var language = new ComboBox { ItemsSource = UiText.Codes, SelectedItem = manager.UiLanguage };
        var jobsLimit = new NumericUpDown { Minimum=1, Maximum=5, Value=manager.ActiveDownloadLimit };
        var speed = new NumericUpDown { Minimum=0, Maximum=100, Value=(decimal)manager.SpeedLimitMBps };
        var dark = new CheckBox { Content=T("Dark"), IsChecked=manager.UiTheme=="dark" };
        string path = manager.DestinationFolder; var folder = new TextBlock { Text=path, TextWrapping=TextWrapping.Wrap };
        foreach (var (label,control) in new (string,Control)[]{("Language",language),("SimultaneousDownloads",jobsLimit),("SpeedLimit",speed)})
        { body.Children.Add(new TextBlock { Text=T(label) }); body.Children.Add(control); }
        body.Children.Add(dark); body.Children.Add(folder);
        body.Children.Add(Action(T("ChangeSaveFolder"),async () => { path=await Folder() ?? path; folder.Text=path; },status));
        body.Children.Add(Action(T("Apply"), () => {
            manager.SetDestination(path);
            manager.SetPerformanceSettings(manager.MinimumSpeedLevel,manager.MaximumSpeedLevel,(double)(speed.Value ?? 0));
            manager.SetAccelerationSettings((int)(jobsLimit.Value ?? 5),manager.MaxRetryAttempts,manager.AccelerationPreset,manager.DefaultConnections);
            manager.SetUserPreferences(manager.AutoResumeInterrupted,manager.CalculateSha256,(string)language.SelectedItem!,dark.IsChecked==true?"dark":"light",manager.ShowCompletionDialog);
            dialog.Close(); Build(); manager.RefreshLocalizedJobs(); return Task.CompletedTask;
        },status)); await dialog.ShowDialog(this);
    }

    async Task History()
    {
        var body = Body();
        foreach (var item in manager.GetHistory()) body.Children.Add(new TextBlock { Text = item.FileName + Environment.NewLine + item.OutputPath, TextWrapping=TextWrapping.Wrap });
        if (body.Children.Count==0) body.Children.Add(new TextBlock { Text=T("EmptyHistory") });
        await Dialog(T("HistoryTitle"),body).ShowDialog(this);
    }
}
