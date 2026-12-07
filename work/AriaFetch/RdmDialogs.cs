using System.Net.Http;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AriaFetch;

internal static class DialogUi
{
    public static FlowDirection ContentDirection => UiText.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    public static FontFamily AppFont => new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Vazirmatn");
    public static Window Create(Window owner, string title, double width, double height)
    {
        return new Window
        {
            Owner = owner, Title = title, Width = width, Height = height, MinWidth = width, MinHeight = height,
            MaxWidth = width, MaxHeight = height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("PhotoBackground"),
            Foreground = Brush("TextPrimary"), FontFamily = AppFont, FontSize = 12,
            FlowDirection = FlowDirection.LeftToRight
        };
    }

    public static Brush Brush(string key) => Application.Current.TryFindResource(key) as Brush ?? System.Windows.Media.Brushes.White;
    public static Border Surface(Window window, UIElement content)
    {
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = true;
        window.Background = Brushes.Transparent;
        var layout = new DockPanel();
        var bar = new DockPanel { Height = 34, Background = Brush("HeaderBg"), LastChildFill = true };
        var close = new Button
        {
            Style = (Style)Application.Current.FindResource("DialogActionButtonStyle"),
            Content = new System.Windows.Shapes.Path { Data = Geometry.Parse("M1,1 L10,10 M10,1 L1,10"), Stroke = Brushes.White, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round },
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            Height = 26
        };
        close.Click += (_, _) => window.Close();
        System.Windows.Automation.AutomationProperties.SetName(close, UiText.Get("Close"));
        close.Width = 32;
        close.MinWidth = 0;
        close.Padding = new Thickness(0);
        close.Margin = new Thickness(3);
        close.ToolTip = UiText.Get("Close");
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        var title = Label(window.Title, 12, true);
        title.TextAlignment = UiText.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left;
        title.Foreground = Brushes.White;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(12, 0, 12, 0);
        title.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) window.DragMove(); };
        bar.Children.Add(title);
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        layout.Children.Add(content);
        var frame = new Border { Child = layout, Background = Brush("ContentPanelBg"), BorderBrush = Brush("SidebarBg"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12) };
        layout.SizeChanged += (_, _) => layout.Clip = new RectangleGeometry(new Rect(layout.RenderSize), 11, 11);
        return frame;
    }
    public static TextBlock Label(string text, double size = 12, bool bold = false) => new() { Text = text, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Foreground = Brush("TextPrimary"), TextWrapping = TextWrapping.Wrap, FlowDirection = ContentDirection, Margin = new Thickness(0, 6, 0, 5) };
    public static Button Button(string text, RoutedEventHandler click, bool primary = false)
    {
        var normalBackground = primary ? Brush("SidebarSelected") : Brush("CardBg");
        var normalForeground = primary ? Brushes.White : Brush("TextPrimary");
        var button = new Button { Content = text, Tag = primary ? "primary" : text == UiText.Get("Cancel") ? "cancel" : null, Style = (Style)Application.Current.FindResource("DialogActionButtonStyle"), FlowDirection = ContentDirection, Foreground = normalForeground, Background = normalBackground, BorderBrush = Brush("BorderColor") };
        button.Margin = new Thickness(5, 3, 5, 3);
        button.Click += click;
        return button;
    }
    public static TextBox Input(string text = "", bool multiLine = false)
    {
        return new TextBox { Text = text, Padding = new Thickness(8), Background = Brush("InputBg"), Foreground = Brush("TextPrimary"), BorderBrush = Brush("BorderColor"), BorderThickness = new Thickness(1), CaretBrush = Brush("TextPrimary"), SelectionBrush = Brush("SidebarSelected"), SelectionTextBrush = Brush("TextOnDark"), AcceptsReturn = multiLine, TextWrapping = multiLine ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalScrollBarVisibility = multiLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, FlowDirection = FlowDirection.LeftToRight };
    }
    public static Border Card(UIElement child) => new() { Child = child, Background = Brush("CardBg"), BorderBrush = Brush("BorderColor"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11), Padding = new Thickness(11), Margin = new Thickness(0, 5, 0, 3) };
    public static StackPanel Column() => new() { Margin = new Thickness(14) };
    public static DateTimeOffset? ParseSchedule(DatePicker datePicker, TextBox timeBox)
    {
        if (datePicker.SelectedDate is not DateTime date) throw new InvalidOperationException(UiText.Get("FutureTimeRequired"));
        string text = NormalizeDigits(timeBox.Text.Trim());
        string input = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + text;
        if (!DateTime.TryParseExact(input, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) throw new InvalidOperationException(UiText.Get("TimeFormat"));
        var scheduled = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
        if (scheduled <= DateTimeOffset.Now) throw new InvalidOperationException(UiText.Get("FutureTimeRequired"));
        return scheduled;
    }
    internal static string NormalizeDigits(string value)
    {
        var chars = value.ToCharArray();
        for (int i = 0; i < chars.Length; i++) { int digit = (int)char.GetNumericValue(chars[i]); if (digit is >= 0 and <= 9 && char.GetUnicodeCategory(chars[i]) == UnicodeCategory.DecimalDigitNumber) chars[i] = (char)('0' + digit); }
        return new string(chars);
    }
}

internal sealed class AddLinksDialog : Window
{
    private readonly TextBox _links;
    public string[] Links => DownloadManager.TryParseUrlList(_links.Text, out var urls) ? urls : [];
    private readonly TextBox _expectedHash = DialogUi.Input();
    public string? ExpectedHash => string.IsNullOrWhiteSpace(_expectedHash.Text) ? null : _expectedHash.Text.Trim();
    public string? Folder { get; private set; }
    public bool RememberFolder { get; private set; } = true;
    public AddLinksDialog(Window owner, DownloadManager? manager = null) : base()
    {
        Owner = owner; Title = UiText.Get("AddLinkTitle"); Width = 540; Height = 530; MinWidth = Width; MaxWidth = Width; MinHeight = Height; MaxHeight = Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; Background = DialogUi.Brush("PhotoBackground"); FontFamily = DialogUi.AppFont; FlowDirection = FlowDirection.LeftToRight;
        var root = new DockPanel { Margin = new Thickness(16), FlowDirection = DialogUi.ContentDirection };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = UiText.IsRightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right, FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        footer.Children.Add(DialogUi.Button(UiText.Get("Cancel"), (_, _) => { DialogResult = false; Close(); }));
        footer.Children.Add(DialogUi.Button(UiText.Get("AddToQueue"), (_, _) => { if (ExpectedHash is string hash && (Links.Length != 1 || hash.Length != 64 || !hash.All(Uri.IsHexDigit))) { MessageBox.Show(this, UiText.Get("HashFormat")); return; } if (Links.Length == 0) { MessageBox.Show(this, UiText.Get("NoLinks"), Title, MessageBoxButton.OK, MessageBoxImage.Information); return; } DialogResult = true; Close(); }, true));
        var body = new StackPanel { FlowDirection = DialogUi.ContentDirection }; root.Children.Add(body);
        body.Children.Add(DialogUi.Label(UiText.Get("LinkInstructions")));
        _links = DialogUi.Input(multiLine: true); _links.Height = 125; _links.MaxLength = 1_048_576; _links.AcceptsTab = false; body.Children.Add(_links);
        body.Children.Add(DialogUi.Label(UiText.Get("ExpectedHash")));
        body.Children.Add(_expectedHash);
        var preview = DialogUi.Label("");
        CancellationTokenSource? pending = null;
        var choose = DialogUi.Button(UiText.Get("ChangeSaveFolder"), (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog();
            if (picker.ShowDialog(this) == true) { Folder = picker.FolderName; Refresh(); }
        });
        body.Children.Add(choose);
        var remember = new CheckBox { Content = UiText.Get("RememberType"), IsChecked = true, Foreground = DialogUi.Brush("TextPrimary") };
        remember.Checked += (_, _) => RememberFolder = true;
        remember.Unchecked += (_, _) => RememberFolder = false;
        body.Children.Add(remember);
        body.Children.Add(new ScrollViewer { Content = preview, MaxHeight = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Closed += (_, _) => pending?.Cancel();
        async void Refresh()
        {
            pending?.Cancel();
            if (manager == null || string.IsNullOrWhiteSpace(_links.Text)) { preview.Text = Folder ?? ""; return; }
            if (!DownloadManager.TryParseUrlList(_links.Text, out var urls))
            {
                var candidates = _links.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                int valid = candidates.Count(x => DownloadManager.TryParseUrlList(x, out _));
                preview.Text = $"{valid} / {candidates.Length} · {UiText.Get("LinkInstructions")}";
                return;
            }
            var seen = manager.Jobs.Where(j => j.Status != DownloadStatus.Completed).Select(j => j.Url).ToHashSet(StringComparer.Ordinal);
            int duplicates = 0;
            var summary = string.Join("\n", urls.Select(url =>
            {
                var item = manager.Preview(new Uri(url));
                var duplicate = seen.Add(item.Url) ? "" : $" · {UiText.Get("Duplicate")}";
                if (duplicate.Length > 0) duplicates++;
                return $"{item.FileName}{duplicate}\n{Folder ?? manager.GetDestinationFolder(item)}";
            }));
            preview.Text = UiText.Format("PreviewCount", urls.Length, duplicates) + "\n" + summary;
            if (urls.Length != 1) return;
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            pending = request;
            try
            {
                await Task.Delay(450, request.Token);
                var item = await manager.PreviewAsync(new Uri(urls[0]), request.Token);
                if (request.IsCancellationRequested) return;
                preview.Text = UiText.Format("PreviewCount", 1, duplicates) + $"\n{item.FileName} · {(item.TotalBytes < 0 ? UiText.Get("UnknownSize") : DownloadJob.FormatSize(item.TotalBytes))} · HTTP Range {(item.RangesSupported ? "✓" : "—")}\n{Folder ?? manager.GetDestinationFolder(item)}";
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or TimeoutException) { }
            finally { if (pending == request) pending = null; }
        }
        _links.TextChanged += (_, _) => Refresh();
        Content = DialogUi.Surface(this, root);
    }
}

internal sealed class ScheduleEditor : StackPanel
{
    private readonly TextBox _links;
    private readonly TextBox _time;
    private readonly TextBox _endTime;
    private readonly DatePicker _date;

    public ScheduleEditor()
    {
        FlowDirection = DialogUi.ContentDirection;
        Children.Add(DialogUi.Label(UiText.Get("Date"), 11, true));
        _date = new DatePicker { SelectedDate = DateTime.Today.AddDays(1), Height = 34, Background = DialogUi.Brush("InputBg"), Foreground = DialogUi.Brush("TextPrimary"), BorderBrush = DialogUi.Brush("BorderColor"), Language = System.Windows.Markup.XmlLanguage.GetLanguage(UiText.CultureInfoForUi().IetfLanguageTag), FlowDirection = FlowDirection.LeftToRight }; Children.Add(_date);
        var times = new Grid();
        times.ColumnDefinitions.Add(new ColumnDefinition()); times.ColumnDefinitions.Add(new ColumnDefinition());
        var start = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        var end = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        _time = DialogUi.Input(DateTime.Now.AddMinutes(5).ToString("HH:mm", CultureInfo.InvariantCulture));
        _endTime = DialogUi.Input();
        start.Children.Add(DialogUi.Label(UiText.Get("StartTime"), 11, true)); start.Children.Add(_time);
        end.Children.Add(DialogUi.Label(UiText.Get("EndTime"), 11, true)); end.Children.Add(_endTime);
        Grid.SetColumn(end, 1); times.Children.Add(start); times.Children.Add(end); Children.Add(times);
        Children.Add(DialogUi.Label(UiText.Get("ScheduleUrls"), 11, true));
        _links = DialogUi.Input(multiLine: true); _links.MinHeight = 96; Children.Add(_links);
        Children.Add(DialogUi.Label(UiText.Get("ScheduleHint"), 10));
    }

    public (string[] Links, DateTimeOffset Time, DateTimeOffset? End) ReadSchedule()
    {
        if (!DownloadManager.TryParseUrlList(_links.Text, out var links))
            throw new InvalidOperationException(UiText.Get("LinkInstructions"));
        var start = DialogUi.ParseSchedule(_date, _time)!.Value;
        if (string.IsNullOrWhiteSpace(_endTime.Text)) return (links, start, null);
        if (!TimeOnly.TryParseExact(DialogUi.NormalizeDigits(_endTime.Text.Trim()), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new InvalidOperationException(UiText.Get("TimeFormat"));
        var local = start.LocalDateTime.Date + end.ToTimeSpan();
        if (local == start.LocalDateTime) throw new InvalidOperationException(UiText.Get("EndEqualsStart"));
        if (local < start.LocalDateTime) local = local.AddDays(1);
        return (links, start, new DateTimeOffset(local));
    }


}

internal sealed class SchedulerWindow : Window
{
    private readonly ScheduleEditor _editor = new();
    public string[] Links { get; private set; } = [];
    public DateTimeOffset? ScheduledUntil { get; private set; }
    public DateTimeOffset ScheduledAt { get; private set; }

    public SchedulerWindow(Window owner) : base()
    {
        Owner = owner; Title = UiText.Get("SchedulerTitle"); Width = 540; Height = 475; MinWidth = Width; MaxWidth = Width; MinHeight = Height; MaxHeight = Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; Background = DialogUi.Brush("PhotoBackground"); FontFamily = DialogUi.AppFont; FlowDirection = FlowDirection.LeftToRight;
        var root = new DockPanel { Margin = new Thickness(14), FlowDirection = DialogUi.ContentDirection };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = UiText.IsRightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right, FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 11, 0, 0) }; DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        footer.Children.Add(DialogUi.Button(UiText.Get("Cancel"), (_, _) => { DialogResult = false; Close(); }));
        footer.Children.Add(DialogUi.Button(UiText.Get("SaveSchedule"), Save_Click, true));
        root.Children.Add(_editor);
        Content = DialogUi.Surface(this, root);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            (Links, ScheduledAt, ScheduledUntil) = _editor.ReadSchedule();
            DialogResult = true; Close();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}

internal sealed class SettingsWindow : Window
{
    private readonly StackPanel _page;
    private readonly Slider _min;
    private readonly Slider _max;
    private readonly Slider _speed;
    private readonly CheckBox _resume;
    private readonly CheckBox _hash;
    private readonly CheckBox _showCompletion;
    private readonly ComboBox _language;
    private readonly ComboBox _theme;
    private readonly TextBlock _minValue;
    private readonly TextBlock _maxValue;
    private readonly TextBlock _speedValue;
    private readonly TextBox _destination;
    private readonly ComboBox _activeDownloads;
    private readonly ComboBox _retryAttempts;
    private readonly ComboBox _accelerationPreset;
    private readonly ComboBox _defaultConnections;
    private readonly Dictionary<string, Button> _navigationButtons = new(StringComparer.Ordinal);
    private string _currentPage = "";
    private readonly string[] _pages = ["General", "Download", "Network", "Appearance", "Advanced"];

    public int MinimumLevel => (int)_min.Value;
    public int MaximumLevel => (int)_max.Value;
    public double SpeedLimit => _speed.Value;
    public bool AutoResume => _resume.IsChecked == true;
    public bool CalculateHash => _hash.IsChecked == true;
    public bool ShowCompletionDialog => _showCompletion.IsChecked == true;
    public string SelectedLanguage => UiText.Codes[_language.SelectedIndex];
    public string Theme => _theme.SelectedIndex == 1 ? "dark" : "light";
    public string DestinationFolder => _destination.Text.Trim();
    public int ActiveDownloads => _activeDownloads.SelectedIndex + 1;
    public int RetryAttempts => _retryAttempts.SelectedIndex + 1;
    public string AccelerationPreset => _accelerationPreset.SelectedIndex switch { 0 => "stable", 2 => "turbo", _ => "balanced" };
    public int DefaultConnections => _defaultConnections.SelectedIndex;



    public SettingsWindow(Window owner, DownloadManager manager) : base()
    {
        Owner = owner; Title = UiText.Get("SettingsTitle"); Width = 660; Height = 418; MinWidth = Width; MaxWidth = Width; MinHeight = Height; MaxHeight = Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; Background = DialogUi.Brush("PhotoBackground"); FontFamily = DialogUi.AppFont; FlowDirection = FlowDirection.LeftToRight;
        _min = Slider(manager.MinimumSpeedLevel, 1, 16); _max = Slider(manager.MaximumSpeedLevel, 1, 16); _speed = Slider(manager.SpeedLimitMBps, 0, 100); _resume = new CheckBox { IsChecked = manager.AutoResumeInterrupted, Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 6, 0, 2) }; _hash = new CheckBox { IsChecked = manager.CalculateSha256, Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 6, 0, 2) }; _showCompletion = new CheckBox { IsChecked = manager.ShowCompletionDialog, Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 7, 0, 2) };
        _language = new ComboBox { ItemsSource = new[] { "فارسی", "English", "العربية", "Español", "Français", "简体中文", "日本語", "한국어" }, SelectedIndex = Array.IndexOf(UiText.Codes, manager.UiLanguage), Height = 29, Background = DialogUi.Brush("InputBg"), Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, FocusVisualStyle = null };
        _theme = new ComboBox { ItemsSource = new[] { UiText.Get("Light"), UiText.Get("Dark") }, SelectedIndex = manager.UiTheme == "dark" ? 1 : 0, Height = 29, Background = DialogUi.Brush("InputBg"), Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, FocusVisualStyle = null };
        _destination = DialogUi.Input(manager.DestinationFolder); _destination.Height = 31;
        _activeDownloads = SettingsChoice(Enumerable.Range(1, DownloadManager.MaxConcurrentDownloads).Select(n => n.ToString(UiText.CultureInfoForUi())).ToArray(), manager.ActiveDownloadLimit - 1);
        _retryAttempts = SettingsChoice(Enumerable.Range(1, 8).Select(n => n.ToString(UiText.CultureInfoForUi())).ToArray(), manager.MaxRetryAttempts - 1);
        _accelerationPreset = SettingsChoice(new[] { UiText.Get("PresetStable"), UiText.Get("PresetBalanced"), UiText.Get("PresetTurbo") }, manager.AccelerationPreset switch { "stable" => 0, "turbo" => 2, _ => 1 });
        _defaultConnections = SettingsChoice(new[] { UiText.Get("SegmentAuto") }.Concat(Enumerable.Range(1, 16).Select(n => n.ToString(UiText.CultureInfoForUi()))).ToArray(), manager.DefaultConnections);
        _minValue = DialogUi.Label(MinimumLevel.ToString(), 11, true); _maxValue = DialogUi.Label(MaximumLevel.ToString(), 11, true); _speedValue = DialogUi.Label(SpeedValue(), 11, true);
        _min.ValueChanged += (_, _) => _minValue.Text = ((int)_min.Value).ToString(UiText.CultureInfoForUi());
        _max.ValueChanged += (_, _) => _maxValue.Text = ((int)_max.Value).ToString(UiText.CultureInfoForUi());
        _speed.ValueChanged += (_, _) => _speedValue.Text = SpeedValue();

        var root = new DockPanel { Margin = new Thickness(12), FlowDirection = DialogUi.ContentDirection };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = UiText.IsRightToLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right, FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        footer.Children.Add(DialogUi.Button(UiText.Get("Cancel"), (_, _) => { DialogResult = false; Close(); }));
        footer.Children.Add(DialogUi.Button(UiText.Get("Apply"), (_, _) => { DialogResult = true; Close(); }, true));
        var layout = new Grid { FlowDirection = DialogUi.ContentDirection };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(layout);
        var nav = new StackPanel { FlowDirection = DialogUi.ContentDirection };
        var navPadding = UiText.IsRightToLeft ? new Thickness(12, 0, 0, 0) : new Thickness(0, 0, 12, 0);
        var navContent = new Border { Background = DialogUi.Brush("BadgeBlue"), CornerRadius = new CornerRadius(8), Padding = navPadding, FlowDirection = FlowDirection.LeftToRight, Child = nav };
        var navHost = new ScrollViewer { Content = navContent, FlowDirection = DialogUi.ContentDirection, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false };
        EnableWheelScroll(navHost);
        Grid.SetRow(navHost, 0); Grid.SetColumn(navHost, 0); layout.Children.Add(navHost);
        _page = new StackPanel { Margin = UiText.IsRightToLeft ? new Thickness(2, 1, 8, 0) : new Thickness(8, 1, 2, 0), FlowDirection = DialogUi.ContentDirection };
        var pageHost = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false };
        EnableWheelScroll(pageHost);
        Grid.SetRow(pageHost, 0); Grid.SetColumn(pageHost, 1); layout.Children.Add(pageHost);
        foreach (var name in _pages)
        {
            var key = name switch { "General" => "General", "Download" => "Download", "Network" => "Network", "Appearance" => "Appearance", _ => "Advanced" };
            var button = new Button { Content = UiText.Get(key), Style = (Style)Application.Current.FindResource("DialogActionButtonStyle"), Height = 34, Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(10, 4, 10, 4), HorizontalContentAlignment = HorizontalAlignment.Left, Background = DialogUi.Brush("CardBg"), Foreground = DialogUi.Brush("TextPrimary"), BorderBrush = DialogUi.Brush("BorderColor"), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, FlowDirection = DialogUi.ContentDirection };
            button.Click += (_, _) => ShowPage(name);
            button.MouseEnter += (_, _) => { if (_currentPage != name) { button.Background = DialogUi.Brush("SidebarSelected"); button.Foreground = DialogUi.Brush("TextOnDark"); button.BorderBrush = DialogUi.Brush("SidebarSelected"); } };
            button.MouseLeave += (_, _) => ApplyNavigationState(name, button);
            button.PreviewMouseDown += (_, _) => { button.Background = DialogUi.Brush("SidebarBg"); button.Foreground = DialogUi.Brush("TextOnDark"); };
            button.PreviewMouseUp += (_, _) => { if (button.IsMouseOver) { button.Background = DialogUi.Brush("SidebarSelected"); button.Foreground = DialogUi.Brush("TextOnDark"); } };
            _navigationButtons[name] = button; nav.Children.Add(button);
        }
        ShowPage("General"); Content = DialogUi.Surface(this, root);
    }

    private void ShowPage(string name)
    {
        _currentPage = name;
        foreach (var pair in _navigationButtons) ApplyNavigationState(pair.Key, pair.Value);
        _page.Children.Clear();
        switch (name)
        {
            case "General":
                _page.Children.Add(DialogUi.Label(UiText.Get("SimultaneousDownloads"), 11, true)); DetachFromParent(_activeDownloads); _page.Children.Add(_activeDownloads);
                _page.Children.Add(DialogUi.Label(UiText.Get("RetryAttempts"), 11, true)); DetachFromParent(_retryAttempts); _page.Children.Add(_retryAttempts);
                _page.Children.Add(DialogUi.Label(UiText.Get("AccelerationPreset"), 11, true)); DetachFromParent(_accelerationPreset); _page.Children.Add(_accelerationPreset);
                _resume.Content = WrappedCheckLabel(UiText.Get("ResumeInterrupted")); _resume.HorizontalAlignment = HorizontalAlignment.Stretch; _resume.Foreground = DialogUi.Brush("TextPrimary"); DetachFromParent(_resume); _page.Children.Add(_resume);
                _page.Children.Add(DialogUi.Label(UiText.Get("SafeFileNames"), 11, true));
                _page.Children.Add(DialogUi.Card(new TextBlock { Text = "✓  " + UiText.Get("SafeFilesAlwaysOn"), TextWrapping = TextWrapping.Wrap, FlowDirection = DialogUi.ContentDirection, Foreground = DialogUi.Brush("TextPrimary"), FontSize = 10 }));
                _showCompletion.Content = WrappedCheckLabel(UiText.Get("ShowCompletionWindow")); _showCompletion.HorizontalAlignment = HorizontalAlignment.Stretch; DetachFromParent(_showCompletion); _page.Children.Add(_showCompletion); break;
            case "Download":
                _page.Children.Add(DialogUi.Label(UiText.Get("DefaultConnections"), 11, true)); DetachFromParent(_defaultConnections); _page.Children.Add(_defaultConnections);
                AddSlider(UiText.Get("Connections") + " • " + UiText.Get("MinimumLevel"), _min, _minValue); AddSlider(UiText.Get("Connections") + " • " + UiText.Get("MaximumLevel"), _max, _maxValue); _page.Children.Add(DialogUi.Label(UiText.Get("FiveFixed"), 10));
                _page.Children.Add(DialogUi.Label(UiText.Get("DownloadFolder"), 11, true));
                var folderRow = new Grid(); folderRow.ColumnDefinitions.Add(new ColumnDefinition()); folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var browse = DialogUi.Button(UiText.Get("Browse"), BrowseFolder_Click); var open = DialogUi.Button(UiText.Get("OpenFolder"), OpenFolder_Click); Grid.SetColumn(browse, 1); Grid.SetColumn(open, 2); Grid.SetColumn(_destination, 0); DetachFromParent(_destination); folderRow.Children.Add(_destination); folderRow.Children.Add(browse); folderRow.Children.Add(open); _page.Children.Add(folderRow); break;
            case "Network": AddSlider(UiText.Get("SpeedLimit"), _speed, _speedValue); _page.Children.Add(DialogUi.Label(UiText.Get("SpeedLimitHint"), 10)); break;
            case "Appearance":
                _page.Children.Add(DialogUi.Label(UiText.Get("Language"), 11, true)); DetachFromParent(_language); _page.Children.Add(_language); _page.Children.Add(DialogUi.Label(UiText.Get("Theme"), 11, true)); DetachFromParent(_theme); _page.Children.Add(_theme); break;
            default:
                _hash.Content = WrappedCheckLabel(UiText.Get("CalculateHash")); _hash.HorizontalAlignment = HorizontalAlignment.Stretch; _hash.Foreground = DialogUi.Brush("TextPrimary"); DetachFromParent(_hash); _page.Children.Add(_hash); _page.Children.Add(DialogUi.Label(UiText.Get("HashHint"), 10)); _page.Children.Add(DialogUi.Label(UiText.Get("QueueSavedEncrypted"), 10)); _page.Children.Add(DialogUi.Label(UiText.Get("NoTelemetry"), 10)); break;
        }
    }

    private static void EnableWheelScroll(ScrollViewer viewer)
    {
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (viewer.ScrollableHeight <= 0) return;
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta / 3d);
            e.Handled = true;
        };
    }

    private void ApplyNavigationState(string name, Button button)
    {
        bool selected = name == _currentPage;
        button.Background = selected ? DialogUi.Brush("SidebarSelected") : Brushes.Transparent;
        button.Foreground = DialogUi.Brush(selected ? "TextOnDark" : "TextPrimary");
        button.BorderBrush = Brushes.Transparent;
    }

    private static TextBlock WrappedCheckLabel(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FlowDirection = DialogUi.ContentDirection, Foreground = DialogUi.Brush("TextPrimary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 3, 6, 3) };
    private void AddSlider(string label, Slider slider, TextBlock value)
    {
        _page.Children.Add(DialogUi.Label(label, 11, true)); var row = new Grid { Margin = new Thickness(0, 0, 0, 8) }; row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) }); Grid.SetColumn(slider, 0); slider.Minimum = slider == _speed ? 0 : 1; slider.Maximum = slider == _speed ? 100 : 16; slider.TickFrequency = 1; slider.IsSnapToTickEnabled = slider != _speed; DetachFromParent(slider); DetachFromParent(value); row.Children.Add(slider); Grid.SetColumn(value, 1); value.VerticalAlignment = VerticalAlignment.Center; value.HorizontalAlignment = HorizontalAlignment.Center; row.Children.Add(value); _page.Children.Add(row);
    }
    private static void DetachFromParent(UIElement element)
    {
        var parent = LogicalTreeHelper.GetParent(element);
        if (parent is Panel panel) panel.Children.Remove(element);
        else if (parent is ContentControl content && ReferenceEquals(content.Content, element)) content.Content = null;
        else if (parent is Decorator decorator && ReferenceEquals(decorator.Child, element)) decorator.Child = null;
    }
    private static Slider Slider(double value, double min, double max) => new() { Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = max < 20, Margin = new Thickness(0, 0, 0, 3) };
    private string SpeedValue() => _speed.Value <= 0 ? UiText.Get("Unlimited") : _speed.Value.ToString("0.#", UiText.CultureInfoForUi()) + " MB/s";
    private static ComboBox SettingsChoice(string[] values, int selected) => new() { ItemsSource = values, SelectedIndex = Math.Clamp(selected, 0, values.Length - 1), Height = 30, Margin = new Thickness(0, 0, 0, 6), Background = DialogUi.Brush("InputBg"), Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, FocusVisualStyle = null };

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = UiText.Get("ChooseFolder"), InitialDirectory = Directory.Exists(_destination.Text) ? _destination.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        if (dialog.ShowDialog(this) == true) _destination.Text = dialog.FolderName;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_destination.Text); Process.Start(new ProcessStartInfo(_destination.Text) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("OpenFolder"), MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}

internal sealed class DownloadCompleteWindow : Window
{
    public event Action<bool>? ShowAgainChanged;
    public DownloadCompleteWindow(Window owner, DownloadJob job, string folder) : base()
    {
        Owner = owner; Title = UiText.Get("DownloadComplete"); Width = 440; Height = 410; MinWidth = Width; MaxWidth = Width; MinHeight = Height; MaxHeight = Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; Background = DialogUi.Brush("PhotoBackground"); FontFamily = DialogUi.AppFont; FlowDirection = FlowDirection.LeftToRight;
        var root = new DockPanel { Margin = new Thickness(8), FlowDirection = DialogUi.ContentDirection }; var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 8, 0, 0) }; DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        buttons.Children.Add(DialogUi.Button(UiText.Get("ShowFolder"), (_, _) => { try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, ex.Message, UiText.Get("ShowFolder"), MessageBoxButton.OK, MessageBoxImage.Error); } }, true));
        buttons.Children.Add(DialogUi.Button(UiText.Get("Close"), (_, _) => Close()));
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4), FlowDirection = DialogUi.ContentDirection };
        var hero = new Border { Width = 380, Height = 108, CornerRadius = new CornerRadius(13), ClipToBounds = true, BorderBrush = DialogUi.Brush("BorderColor"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
        hero.Child = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/ryuu-mascot.png")), Stretch = Stretch.UniformToFill };
        content.Children.Add(hero);
        var status = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = DialogUi.ContentDirection, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 3) };
        var successMark = new Grid { Width = 22, Height = 22, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(4, 0, 4, 0) };
        successMark.Children.Add(new System.Windows.Shapes.Ellipse { Fill = DialogUi.Brush("Success") });
        successMark.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M4,11 L9,16 L18,6"), Stroke = DialogUi.Brush("TextOnDark"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 15, Height = 15, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        status.Children.Add(successMark);
        status.Children.Add(new TextBlock { Text = UiText.Get("DownloadComplete"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = DialogUi.Brush("TextPrimary"), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(status);
        content.Children.Add(new TextBlock { Text = UiText.Get("SavedSuccessfully"), FontSize = 11, Foreground = DialogUi.Brush("Success"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) });
        content.Children.Add(new TextBlock { Text = job.FileName, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = job.OutputPath });
        content.Children.Add(new TextBlock { Text = DownloadJob.FormatSize(job.TotalBytes), FontSize = 10, Foreground = DialogUi.Brush("TextMuted"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
        if (!string.IsNullOrWhiteSpace(job.Sha256)) content.Children.Add(new TextBlock { Text = "SHA-256: " + job.Sha256, FontSize = 8, Foreground = DialogUi.Brush("TextMuted"), FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340, Margin = new Thickness(0, 6, 0, 0), ToolTip = job.Sha256 });
        var suppress = new CheckBox { Content = new TextBlock { Text = UiText.Get("DoNotShowAgain"), TextWrapping = TextWrapping.Wrap, FlowDirection = DialogUi.ContentDirection, Foreground = DialogUi.Brush("TextPrimary") }, Foreground = DialogUi.Brush("TextPrimary"), FlowDirection = DialogUi.ContentDirection, Margin = new Thickness(0, 9, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        suppress.Checked += (_, _) => ShowAgainChanged?.Invoke(false);
        suppress.Unchecked += (_, _) => ShowAgainChanged?.Invoke(true);
        content.Children.Add(suppress);
        root.Children.Add(content); Content = DialogUi.Surface(this, root);
    }
}
