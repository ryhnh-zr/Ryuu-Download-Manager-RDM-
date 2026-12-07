using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Threading;

namespace AriaFetch;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DispatcherTimer _timer;
    private readonly Queue<double> _speedHistory = new();
    private bool _closing;
    private bool _exitRequested;
    private System.Windows.Forms.NotifyIcon? _tray;

    public MainWindow()
    {
        InitializeComponent();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        _manager = new DownloadManager();
        UiText.SetLanguage(_manager.UiLanguage);
        ThemeManager.Apply(_manager.UiTheme);
        _manager.RefreshLocalizedJobs();
        JobsList.ItemsSource = _manager.Jobs;
        _manager.Message += ShowMessage;
        _manager.DownloadCompleted += OnDownloadCompleted;
        UpdateLanguageLabels();
        SetSelectedNavigation(DownloadsNav);
        StateChanged += (_, _) => UpdateMaximizeGlyph();
        UpdateMaximizeGlyph();
        FooterText.Text = _manager.StateLoadWarning ?? _manager.StateSaveWarning ?? UiText.Get("Ready");
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => { _manager.ProcessScheduledJobs(); foreach (var j in _manager.Jobs) j.RefreshRetryStatus(); UpdateSummary(); UpdateSpeedChart(); };
        _timer.Start();
        UpdateSummary();
        UpdateSpeedChart();
        _manager.StartQueuedJobs();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddLinksDialog(this, _manager);
        if (dialog.ShowDialog() != true) return;
        AddLinks(dialog.Links, null, dialog.Folder, dialog.RememberFolder, expectedSha256: dialog.ExpectedHash);
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;

        try
        {
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (!TryParseDirectUrlList(text, out var urls)) return;
            AddLinks(urls, null);
            e.Handled = true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            FooterText.Text = UiText.Get("ClipboardUnavailable");
        }
    }

    private static bool IsDirectHttpUrl(string value) =>
        value.Length <= 8192 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
        !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);

    internal static bool TryParseDirectUrlList(string? text, out string[] urls)
    {
        urls = [];
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1_048_576) return false;
        string[] candidates = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (candidates.Length == 0 || candidates.Length > 500 || candidates.Any(url => !IsDirectHttpUrl(url))) return false;
        urls = candidates;
        return true;
    }

    private void AddLinks(IEnumerable<string> urls, DateTimeOffset? scheduledAt, string? folder = null, bool rememberFolder = true, DateTimeOffset? scheduledUntil = null, string? expectedSha256 = null)
    {
        try
        {
            int count = _manager.AddUrls(urls, scheduledAt, folder, rememberFolder, scheduledUntil, expectedSha256);
            FooterText.Text = count == 0 ? UiText.Get("Duplicate") : scheduledAt is DateTimeOffset time
                ? UiText.Format("ScheduledAt", time.ToLocalTime().ToString("yyyy/MM/dd HH:mm", UiText.CultureInfoForUi()))
                : UiText.Format("AddedToQueue", count);
            UpdateSummary();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("AddLinkTitle"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void JobChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Parent is not ContextMenu menu || menu.PlacementTarget is not FrameworkElement target || target.Tag is not DownloadJob job) return;
        string currentFolder = _manager.GetDestinationFolder(job);
        string extension = Path.GetExtension(job.FileName).TrimStart('.').ToLowerInvariant();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = UiText.Format("SaveFolderForType", string.IsNullOrWhiteSpace(extension) ? "file" : extension),
            InitialDirectory = Directory.Exists(currentFolder) ? currentFolder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;
        try { await _manager.SetJobDestinationAsync(job, dialog.FolderName); FooterText.Text = UiText.Format("FolderChangedForFile", job.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("ChangeSaveFolder"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void JobToggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadJob job) return;
        if (job.Status == DownloadStatus.Downloading) await _manager.PauseAsync(job);
        else if (job.Status is DownloadStatus.Paused or DownloadStatus.Failed) await _manager.ResumeAsync(job);
        UpdateSummary();
    }

    private void JobMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not DownloadJob job) return;
        var menu = new ContextMenu { PlacementTarget = button, FlowDirection = DialogUi.ContentDirection };
        void Add(string key, RoutedEventHandler action, bool enabled = true)
        {
            var item = new MenuItem { Header = UiText.Get(key), Tag = job, IsEnabled = enabled };
            item.Click += action;
            menu.Items.Add(item);
        }
        Add("OpenFolder", JobFolder_Click);
        Add("ChangeSaveFolder", JobChangeFolder_Click);
        Add("RetryNow", async (_, _) => { if (job.IsRetrying) job.RetryNow(); else await _manager.ResumeAsync(job); }, job.IsRetrying || job.Status == DownloadStatus.Failed);
        Add("Settings", (_, _) =>
        {
            var dialog = DialogUi.Create(this, UiText.Get("Settings"), 400, 360);
            var body = DialogUi.Column();
            ComboBox Choice(string label, IEnumerable<string> values, int index)
            {
                body.Children.Add(DialogUi.Label(UiText.Get(label)));
                var box = new ComboBox { ItemsSource = values.ToArray(), SelectedIndex = index };
                body.Children.Add(box);
                return box;
            }
            var connections = Choice("Connections", Enumerable.Range(0, 17).Select(n => n == 0 ? UiText.Get("SegmentAuto") : n.ToString()), job.RequestedConnections);
            var priority = Choice("Priority", Enumerable.Range(0, 10).Select(n => n.ToString()), job.Priority);
            body.Children.Add(DialogUi.Label(UiText.Get("SpeedLimit") + " (MB/s)"));
            body.FlowDirection = DialogUi.ContentDirection;
            var limit = DialogUi.Input(job.SpeedLimitMBps.ToString(UiText.CultureInfoForUi()));
            body.Children.Add(limit);
            body.Children.Add(DialogUi.Button(UiText.Get("Apply"), (_, _) =>
            {
                if (!double.TryParse(limit.Text, System.Globalization.NumberStyles.Float, UiText.CultureInfoForUi(), out var speed) || !double.IsFinite(speed) || speed < 0 || speed > 100) { MessageBox.Show(dialog, UiText.Get("SpeedLimitHint")); return; }
                _manager.SetJobTuning(job, connections.SelectedIndex, speed, priority.SelectedIndex);
                dialog.DialogResult = true;
            }, true));
            dialog.Content = DialogUi.Surface(dialog, body);
            dialog.ShowDialog();
        });
        Add("RenewLink", async (_, _) =>
        {
            var dialog = DialogUi.Create(this, UiText.Get("RenewLink"), 510, 210);
            var body = DialogUi.Column();
            var input = DialogUi.Input();
            body.Children.Add(input);
            body.Children.Add(DialogUi.Button(UiText.Get("Apply"), (_, _) => {
                if (TryParseDirectUrlList(input.Text, out var links) && links.Length == 1) dialog.DialogResult = true;
                else MessageBox.Show(dialog, UiText.Get("LinkInstructions"));
            }, true));
            dialog.Content = DialogUi.Surface(dialog, body);
            if (dialog.ShowDialog() != true || job.Status is not (DownloadStatus.Paused or DownloadStatus.Failed)) return;
            await _manager.ReplaceLinkAsync(job, input.Text.Trim());
        }, job.Status is DownloadStatus.Paused or DownloadStatus.Failed);
        Add("Diagnostics", (_, _) => MessageBox.Show(this, job.MeasurementText + $"\n{UiText.Get("Retries")}: {job.RetryCount} · {job.ProbeLatencyMilliseconds:0} ms\n{job.Error}", UiText.Get("Diagnostics")));
        Add("Remove", JobRemove_Click);
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private async void JobRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DownloadJob job) await _manager.RemoveAsync(job);
        UpdateSummary();
    }

    private void JobFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadJob job) return;
        try
        {
            string folder = _manager.GetDestinationFolder(job);
            if (job.Status == DownloadStatus.Completed && File.Exists(job.OutputPath))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + Path.GetFullPath(job.OutputPath) + "\"") { UseShellExecute = true });
            else
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Path.GetFullPath(folder) + "\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("OpenFolder"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void StartAll_Click(object sender, RoutedEventArgs e)
    {
        await _manager.StartAllAsync();
        FooterText.Text = UiText.Get("StartedQueue");
        UpdateSummary();
    }

    private async void PauseAll_Click(object sender, RoutedEventArgs e)
    {
        await _manager.PauseAllAsync();
        FooterText.Text = UiText.Get("PausedAll");
        UpdateSummary();
    }

    private async void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        foreach (var job in _manager.Jobs.Where(j => j.Status == DownloadStatus.Completed).ToArray()) await _manager.RemoveAsync(job);
        FooterText.Text = UiText.Get("ClearedCompleted");
        UpdateSummary();
    }

    private void ShowHistory(object sender, RoutedEventArgs e)
    {
        var dialog = DialogUi.Create(this, UiText.Get("HistoryTitle"), 660, 540);
        var rows = DialogUi.Column();
        var entries = _manager.GetHistory();
        var panel = new DockPanel { FlowDirection = DialogUi.ContentDirection };
        var search = DialogUi.Input(); search.FlowDirection = DialogUi.ContentDirection;
        var type = new ComboBox { ItemsSource = new[] { UiText.Get("AllTypes") }.Concat(entries.Select(x => Path.GetExtension(x.FileName).ToLowerInvariant()).Distinct().Order()), SelectedIndex = 0 };
        var filters = DialogUi.Column();
        filters.Children.Add(DialogUi.Label(UiText.Get("SearchHistory")));
        filters.Children.Add(search);
        filters.Children.Add(type);
        var dates = new StackPanel { Orientation = Orientation.Horizontal };
        var from = new DatePicker(); var until = new DatePicker();
        dates.Children.Add(DialogUi.Label(UiText.Get("From"))); dates.Children.Add(from);
        dates.Children.Add(DialogUi.Label(UiText.Get("Until"))); dates.Children.Add(until);
        filters.Children.Add(dates);
        string? Source(DownloadManager.HistoryEntry entry) => entry.Url ?? _manager.Jobs.FirstOrDefault(j => j.Id == entry.Id)?.Url;
        string Host(DownloadManager.HistoryEntry entry) => Uri.TryCreate(Source(entry), UriKind.Absolute, out var u) ? u.Host : "";
        DockPanel.SetDock(filters, Dock.Top); panel.Children.Add(filters);
        void Refresh()
        {
            rows.Children.Clear();
            var matches = entries.Where(x => (x.FileName.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase) || Host(x).Contains(search.Text, StringComparison.OrdinalIgnoreCase)) && (!from.SelectedDate.HasValue || x.Finished.LocalDateTime.Date >= from.SelectedDate.Value.Date) && (!until.SelectedDate.HasValue || x.Finished.LocalDateTime.Date <= until.SelectedDate.Value.Date) && (type.SelectedIndex <= 0 || string.Equals(Path.GetExtension(x.FileName), type.SelectedItem as string, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length == 0) rows.Children.Add(DialogUi.Label(UiText.Get("EmptyHistory")));
            foreach (var entry in matches)
            {
                var details = new StackPanel { FlowDirection = DialogUi.ContentDirection };
                details.Children.Add(DialogUi.Label(entry.FileName, 13, true));
                details.Children.Add(DialogUi.Label(entry.Finished.ToLocalTime().ToString("g", UiText.CultureInfoForUi()), 11));
                details.Children.Add(new TextBlock { Text = entry.OutputPath, TextWrapping = TextWrapping.Wrap, Foreground = DialogUi.Brush("TextMuted"), FlowDirection = FlowDirection.LeftToRight });
                bool exists = File.Exists(entry.OutputPath);
                details.Children.Add(DialogUi.Label(Host(entry) + (exists ? "" : " · " + UiText.Get("MissingFile"))));
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var reveal = DialogUi.Button(UiText.Get("ShowFolder"), (_, _) => JobFolder_Click(new Button { Tag = new DownloadJob { OutputPath = entry.OutputPath, Status = DownloadStatus.Completed } }, new RoutedEventArgs()));
                reveal.IsEnabled = exists;
                actions.Children.Add(reveal);
                var again = DialogUi.Button(UiText.Get("Redownload"), (_, _) => { if (Source(entry) is string url) AddLinks([url], null); });
                again.IsEnabled = Source(entry) != null;
                actions.Children.Add(again);
                details.Children.Add(actions);
                rows.Children.Add(DialogUi.Card(details));
            }
        }
        from.SelectedDateChanged += (_, _) => Refresh(); until.SelectedDateChanged += (_, _) => Refresh();
        search.TextChanged += (_, _) => Refresh();
        type.SelectionChanged += (_, _) => Refresh();
        Refresh();
        panel.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = DialogUi.Surface(dialog, panel);
        dialog.ShowDialog();
    }

    private void DownloadsNav_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPanel.Visibility = Visibility.Visible;
        AboutPanel.Visibility = Visibility.Collapsed;
        SetSelectedNavigation(DownloadsNav);
    }

    private void AboutNav_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPanel.Visibility = Visibility.Collapsed;
        AboutPanel.Visibility = Visibility.Visible;
        SetSelectedNavigation((Button)sender);
    }

    private void AboutUpdates_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri?.AbsoluteUri, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath != "/ryhnh-zr/Ryuu-Download-Manager-RDM-/releases")
            return;

        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("About"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void SetSelectedNavigation(Button selected)
    {
        foreach (var button in new[] { DownloadsNav, SchedulerNav, SettingsNav, AboutNav })
        {
            button.SetResourceReference(Control.BackgroundProperty, "SidebarBg");
            button.SetResourceReference(Control.BorderBrushProperty, "SidebarBg");
            button.Foreground = Brushes.White;
            button.BorderThickness = new Thickness(1);
        }
        selected.SetResourceReference(Control.BackgroundProperty, "SidebarSelected");
        selected.SetResourceReference(Control.ForegroundProperty, "TextOnDark");
        selected.SetResourceReference(Control.BorderBrushProperty, "SidebarSelected");
        selected.BorderThickness = new Thickness(1);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_manager.DestinationFolder); Process.Start(new ProcessStartInfo(_manager.DestinationFolder) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("OpenFolder"), MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = UiText.Get("ChooseFolder"), InitialDirectory = Directory.Exists(_manager.DestinationFolder) ? _manager.DestinationFolder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        if (dialog.ShowDialog(this) != true) return;
        try { _manager.SetDestination(dialog.FolderName); FooterText.Text = UiText.Get("FolderChanged"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("ChooseFolder"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void UpdateLanguageLabels()
    {
        HistoryNav.Content = UiText.Get("History");
        HistoryNav.FlowDirection = DialogUi.ContentDirection;
        HistoryNav.HorizontalContentAlignment = HorizontalAlignment.Left;
        DownloadsNavText.Text = UiText.Get("Downloads"); SchedulerNavText.Text = UiText.Get("Scheduler"); SettingsNavText.Text = UiText.Get("Settings"); AboutNavText.Text = UiText.Get("About");
        LibraryLabel.Text = UiText.Get("Library"); AddLinkText.Text = UiText.Get("AddLink"); StartAllText.Text = UiText.Get("StartAll"); PauseAllText.Text = UiText.Get("PauseAll"); ClearCompletedText.Text = UiText.Get("ClearCompleted");
        TaglineText.Text = "Your free download manager"; AboutTagline.Text = UiText.Get("AboutTagline"); AboutPrivacy.Text = UiText.Get("NoTelemetry");
        AboutUpdatesLink.Inlines.OfType<System.Windows.Documents.Hyperlink>().Single().Inlines.OfType<System.Windows.Documents.Run>().Single().Text = UiText.Get("UpdatesLink");
        foreach (var button in FindVisualChildren<Button>(this))
        {
            if (button.ToolTip?.ToString() == "Minimize") button.ToolTip = UiText.Get("TitleMinimize");
            else if (button.ToolTip?.ToString() == "Maximize or restore") button.ToolTip = UiText.Get("TitleMaximize");
            else if (button.ToolTip?.ToString() == "Close") button.ToolTip = UiText.Get("TitleClose");
            else if (button.ToolTip?.ToString() == "Show Folder") { button.ToolTip = UiText.Get("ShowFolder"); AutomationProperties.SetName(button, UiText.Get("ShowFolder")); }
        }
        bool rtl = UiText.IsRightToLeft;
        FlowDirection direction = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        FontFamily englishDisplayFont = new("Segoe UI");
        FontFamily localizedFont = rtl ? (FontFamily)Application.Current.FindResource("AppFont") : englishDisplayFont;
        AboutPanel.FlowDirection = direction;
        AboutBrandTitle.Text = "RDM " + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        AboutBrandTitle.FlowDirection = FlowDirection.LeftToRight;
        AboutBrandTitle.FontFamily = englishDisplayFont;
        AboutTagline.FlowDirection = direction;
        AboutPrivacy.FlowDirection = direction;
        AboutUpdatesLink.FlowDirection = direction;
        AboutTagline.FontFamily = localizedFont;
        AboutPrivacy.FontFamily = localizedFont;
        AboutUpdatesLink.FontFamily = localizedFont;
        AboutTagline.FontStyle = FontStyles.Normal;
        TaglineText.FontFamily = localizedFont;
        TaglineText.FontStyle = FontStyles.Normal;
        FlowDirection = FlowDirection.LeftToRight; // Keep the standard Windows caption controls on the right.
        WorkspaceRoot.FlowDirection = FlowDirection.LeftToRight;
        WorkspaceLeftColumn.Width = rtl ? new GridLength(1, GridUnitType.Star) : new GridLength(128);
        WorkspaceRightColumn.Width = rtl ? new GridLength(128) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(SidebarPanel, rtl ? 1 : 0);
        SidebarPanel.CornerRadius = rtl ? new CornerRadius(0, 0, 14, 0) : new CornerRadius(0, 0, 0, 14);
        DownloadsPanel.CornerRadius = rtl ? new CornerRadius(0, 0, 0, 14) : new CornerRadius(0, 0, 14, 0);
        Grid.SetColumn(MainContentHost, rtl ? 0 : 1);
        DownloadsContent.FlowDirection = direction;
        ActionToolbar.FlowDirection = direction;
        ActionToolbar.HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        foreach (var button in new[] { DownloadsNav, SchedulerNav, SettingsNav, AboutNav })
        {
            button.FlowDirection = direction;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (button.Content is StackPanel content)
            {
                // HorizontalAlignment is mirrored by FlowDirection in WPF; Left places the group at the physical outer edge in both languages.
                content.HorizontalAlignment = HorizontalAlignment.Left;
                foreach (var label in content.Children.OfType<TextBlock>())
                    label.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
            }
        }
        DownloadsNavIcon.Margin = SchedulerNavIcon.Margin = SettingsNavIcon.Margin = AboutNavIcon.Margin = new Thickness(4, 0, 6, 0);
        TaglineText.FlowDirection = direction;
        SidebarFooter.FlowDirection = direction;
        ActiveSummary.HorizontalAlignment = HorizontalAlignment.Stretch;
        FooterText.HorizontalAlignment = HorizontalAlignment.Stretch;
        LibraryLabel.FlowDirection = direction; LibraryLabel.TextAlignment = TextAlignment.Left; // WPF mirrors the leading edge in RTL.
        LibraryLabel.HorizontalAlignment = HorizontalAlignment.Stretch;
        // WPF mirrors text alignment for RTL; Left anchors these labels to the physical right in Persian and to the physical left in English.
        ActiveSummary.FlowDirection = direction; ActiveSummary.TextAlignment = TextAlignment.Left;
        FooterText.FlowDirection = direction; FooterText.TextAlignment = TextAlignment.Left;
        TotalSpeedText.FlowDirection = direction; TotalSpeedText.TextAlignment = UiText.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left;
        QueueSummary.FlowDirection = direction; QueueSummary.HorizontalAlignment = UiText.IsRightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int active = _manager.Jobs.Count(j => j.Status == DownloadStatus.Downloading);
        int waiting = _manager.Jobs.Count(j => j.Status is DownloadStatus.Queued or DownloadStatus.Scheduled or DownloadStatus.Paused);
        double speed = _manager.Jobs.Where(j => j.Status == DownloadStatus.Downloading).Sum(j => j.SpeedBytesPerSecond);
        ActiveSummary.Text = UiText.Format("ActiveWaiting", active, waiting);
        TotalSpeedText.Text = UiText.Get("TotalSpeed") + ": " + DownloadJob.FormatSize((long)speed) + "/s";
        QueueSummary.Text = UiText.Format("FileCount", _manager.Jobs.Count, waiting);
    }

    private void UpdateSpeedChart()
    {
        double value = _manager.Jobs.Where(j => j.Status == DownloadStatus.Downloading).Sum(j => j.SpeedBytesPerSecond);
        _speedHistory.Enqueue(value);
        while (_speedHistory.Count > 36) _speedHistory.Dequeue();
        double max = Math.Max(1, _speedHistory.Max());
        double width = Math.Max(40, SpeedChart.ActualWidth);
        const double height = 26;
        var points = new PointCollection();
        int index = 0;
        foreach (double sample in _speedHistory)
        {
            double x = _speedHistory.Count <= 1 ? width : (double)index / (_speedHistory.Count - 1) * width;
            double y = height - Math.Clamp(sample / max, 0, 1) * (height - 4);
            points.Add(new Point(x, y)); index++;
        }
        SpeedLine.Points = points;
    }

    private void ShowMessage(string message) => Dispatcher.BeginInvoke(() => { if (!_closing) FooterText.Text = message; UpdateSummary(); });
    private void OnDownloadCompleted(DownloadJob job) => Dispatcher.BeginInvoke(() =>
    {
        if (!_closing && _manager.ShowCompletionDialog)
        {
            var window = new DownloadCompleteWindow(this, job, _manager.GetDestinationFolder(job));
            window.ShowAgainChanged += enabled => _manager.SetCompletionDialogEnabled(enabled);
            window.Show();
        }
    });

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2) ToggleMaximize(); else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null) { if (element is ButtonBase) return true; element = VisualTreeHelper.GetParent(element); }
        return false;
    }
    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void UpdateMaximizeGlyph() => MaximizeGlyph.Data = Geometry.Parse(WindowState == WindowState.Maximized ? "M 5,2 H 14 V 11 H 11 M 11,5 H 2 V 14 H 11 Z" : "M 3,3 H 13 V 13 H 3 Z");
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void HideToTray()
    {
        if (_tray == null)
        {
            _tray = new System.Windows.Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "Ryuu Download Manager" };
            _tray.DoubleClick += (_, _) => RestoreFromTray();
        }
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(UiText.Get("Downloads"), null, (_, _) => RestoreFromTray());
        menu.Items.Add(UiText.Get("ExitApp"), null, (_, _) => { _exitRequested = true; Close(); });
        _tray.ContextMenuStrip?.Dispose();
        _tray.ContextMenuStrip = menu;
        _tray.Visible = true;
        Hide();
    }

    private void RestoreFromTray()
    {
        Show(); Activate();
        if (_tray != null) _tray.Visible = false;
    }
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void SchedulerNav_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SchedulerWindow(this);
        if (dialog.ShowDialog() == true) AddLinks(dialog.Links, dialog.ScheduledAt, scheduledUntil: dialog.ScheduledUntil);
    }
    private void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this, _manager);
        if (dialog.ShowDialog() != true) return;
        try { _manager.SetDestination(dialog.DestinationFolder); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("ChooseFolder"), MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        _manager.SetPerformanceSettings(dialog.MinimumLevel, dialog.MaximumLevel, dialog.SpeedLimit);
        _manager.SetAccelerationSettings(dialog.ActiveDownloads, dialog.RetryAttempts, dialog.AccelerationPreset, dialog.DefaultConnections);
        _manager.SetUserPreferences(dialog.AutoResume, dialog.CalculateHash, dialog.SelectedLanguage, dialog.Theme, dialog.ShowCompletionDialog);
        UiText.SetLanguage(dialog.SelectedLanguage); _manager.RefreshLocalizedJobs(); ThemeManager.Apply(dialog.Theme);
        UpdateLanguageLabels(); FooterText.Text = UiText.Get("PreferencesSaved");
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_closing) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (!_exitRequested && _manager.Jobs.Any(j => j.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Scheduled))
        {
            var dialog = DialogUi.Create(this, UiText.Get("TitleClose"), 475, 295);
            var body = DialogUi.Column();
            var next = _manager.Jobs.Where(j => j.Status == DownloadStatus.Scheduled).Min(j => j.ScheduledAt);
            body.FlowDirection = DialogUi.ContentDirection;
            body.Children.Add(DialogUi.Label(UiText.Get("TrayHint") + (next.HasValue ? "\n" + UiText.Get("Scheduler") + " · " + next.Value.ToLocalTime().ToString("g", UiText.CultureInfoForUi()) : "")));
            bool background = false;
            body.Children.Add(DialogUi.Button(UiText.Get("Tray"), (_, _) => { background = true; dialog.DialogResult = true; }, true));
            body.Children.Add(DialogUi.Button(UiText.Get("StopExit"), (_, _) => dialog.DialogResult = true));
            body.Children.Add(DialogUi.Button(UiText.Get("Cancel"), (_, _) => dialog.DialogResult = false));
            dialog.Content = DialogUi.Surface(dialog, body);
            if (dialog.ShowDialog() != true) return;
            if (background) { _ = Dispatcher.BeginInvoke(HideToTray); return; }
        }
        _closing = true; _timer.Stop(); _tray?.Dispose(); await _manager.StopAllAsync(); await Task.Yield(); Application.Current?.Shutdown();
    }
}
