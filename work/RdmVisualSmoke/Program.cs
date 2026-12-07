using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AriaFetch;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string qaRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "qa-data"));
        Environment.SetEnvironmentVariable("ARIAFETCH_DATA_DIR", Path.Combine(qaRoot, "state"));
        Environment.SetEnvironmentVariable("ARIAFETCH_DOWNLOAD_DIR", Path.Combine(qaRoot, "downloads"));
        Directory.CreateDirectory(Path.Combine(qaRoot, "state"));
        Directory.CreateDirectory(Path.Combine(qaRoot, "downloads"));

        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000 };
        try
        {
            window.Show();
            var manager = (DownloadManager)typeof(MainWindow).GetField("_manager", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            manager.SetUserPreferences(true, true, "fa", "light", true);
            UiText.SetLanguage("fa");
            typeof(MainWindow).GetMethod("UpdateLanguageLabels", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            window.UpdateLayout();
            CheckLayout(window, "fa");
            double originalWidth = window.Width, originalHeight = window.Height;
            foreach (var size in new[] { (960, 600), (1280, 720), (1518, 761) })
            {
                window.Width = size.Item1; window.Height = size.Item2; window.UpdateLayout();
                var header = (FrameworkElement)window.FindName("TitleBar");
                var workspace = (Grid)window.FindName("WorkspaceRoot");
                var headerOrigin = header.TranslatePoint(new Point(), window);
                var mascot = (FrameworkElement)window.FindName("BrandMascot");
                Require(Math.Abs(headerOrigin.Y - mascot.TranslatePoint(new Point(), window).Y) <= 1, "panel and dragon share the same top edge at " + size);
                var contentOrigin = workspace.TranslatePoint(new Point(), window);
                Require(Math.Abs(header.ActualWidth - workspace.ActualWidth) < 1 &&
                    Math.Abs(headerOrigin.X - contentOrigin.X) < 1 &&
                    Math.Abs(header.TranslatePoint(new Point(0, header.ActualHeight), window).Y - contentOrigin.Y) < 1 &&
                    headerOrigin.X > window.ActualWidth * .12 &&
                    workspace.TranslatePoint(new Point(0, workspace.ActualHeight), window).Y < window.ActualHeight * .90,
                    "header and download workspace share edges at " + size);
            }
            window.Width = originalWidth; window.Height = originalHeight; window.UpdateLayout();
            var editorType = typeof(MainWindow).Assembly.GetType("AriaFetch.ScheduleEditor")!;
            var editor = Activator.CreateInstance(editorType)!;
            T Field<T>(string name) => (T)editorType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
            Field<TextBox>("_links").Text = "https://example.test/night.zip";
            Field<TextBox>("_time").Text = "۲۳:۳۰";
            var chosenDay = DateTime.Today.AddDays(1);
            Field<DatePicker>("_date").SelectedDate = chosenDay;
            (string[] Links, DateTimeOffset Start, DateTimeOffset? End) Read() =>
                ((string[], DateTimeOffset, DateTimeOffset?))editorType.GetMethod("ReadSchedule")!.Invoke(editor, null)!;
            Require(Read().End == null, "blank end time leaves the download unrestricted");
            Field<TextBox>("_endTime").Text = "۰۶:۰۰";
            Require(Read().End?.LocalDateTime == chosenDay.AddDays(1).AddHours(6), "overnight schedule accepts Persian digits and ends the following morning");
            TestActionIcons(window);
            PrintNavigationBounds(window);
            SaveScreenshot(window, Path.Combine(AppContext.BaseDirectory, "RDM-fa.png"));

            manager.SetUserPreferences(true, true, "en", "light", true);
            UiText.SetLanguage("en");
            typeof(MainWindow).GetMethod("UpdateLanguageLabels", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            window.UpdateLayout();
            CheckLayout(window, "en");
            SaveScreenshot(window, Path.Combine(AppContext.BaseDirectory, "RDM-en.png"));

            var list = (ItemsControl)window.FindName("JobsList");
            var original = list.ItemsSource;
            try
            {
                list.ItemsSource = new[] { "One Piece S1123.mp4", "Genshin_Impact.jpg", "Design_Files.zip", "Anime_OST.flac", "Python_Tutorials.pdf" }
                    .Select((name, i) => new DownloadJob { FileName = name, TotalBytes = 100000000, DownloadedBytes = (35 + i * 7) * 1000000, Progress = 35 + i * 7, Status = DownloadStatus.Downloading, SpeedBytesPerSecond = 1000000 }).ToArray();
                window.UpdateLayout();
                var more = FindVisualChildren<Button>(list).First(b => b.Content as string == "⋯");
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(more.ContextMenu?.IsOpen == true && more.ContextMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, UiText.Get("ChangeSaveFolder"))), "row actions open from the visible ellipsis");
                var tune = more.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, UiText.Get("Settings")));
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = window.OwnedWindows.Cast<Window>().Single(w => w.IsVisible);
                    var choices = FindVisualChildren<ComboBox>(dialog).ToArray();
                    choices[0].SelectedIndex = 3;
                    choices[1].SelectedIndex = 8;
                    FindVisualChildren<Button>(dialog).Single(b => Equals(b.Tag, "primary")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                tune.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(more.Tag is DownloadJob { Priority: 8, RequestedConnections: 3 }, "per-file controls apply queue priority and connections");
                more.ContextMenu.IsOpen = false;
                SaveScreenshot(window, Path.Combine(AppContext.BaseDirectory, "RDM-download-cards.png"));
            }
            finally { list.ItemsSource = original; }
            TestClipboardUrlParsing();
            TestSettingsNavigation(window, manager);
            TestAboutPresentation(window, manager);
            TestHistoryFilters(window, manager);
            TestBackgroundClose(window, manager);

            Console.WriteLine("PASS: RTL/LTR runtime layout, settings focus and scroll, clipboard URL parsing, and About page rendering");
            Console.WriteLine("FA screenshot: " + Path.Combine(AppContext.BaseDirectory, "RDM-fa.png"));
            Console.WriteLine("EN screenshot: " + Path.Combine(AppContext.BaseDirectory, "RDM-en.png"));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void TestHistoryFilters(MainWindow window, DownloadManager manager)
    {
        var entry = new DownloadJob { FileName = "history-check.zip", Url = "https://history.example/sample", OutputPath = Path.Combine(AppContext.BaseDirectory, "missing-history-check.zip") };
        typeof(DownloadManager).GetMethod("Remember", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(manager, [entry, DateTimeOffset.Now]);
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = window.OwnedWindows.Cast<Window>().Single(w => w.IsVisible);
            var search = FindVisualChildren<TextBox>(dialog).First();
            search.Text = "history.example";
            bool HasEntry() => FindVisualChildren<TextBlock>(dialog).Any(t => t.Text == entry.FileName);
            dialog.UpdateLayout();
            Require(HasEntry(), "history finds a file by its source domain");
            var dates = FindVisualChildren<DatePicker>(dialog).ToArray();
            dates[1].SelectedDate = DateTime.Today.AddDays(-1);
            dialog.UpdateLayout();
            Require(!HasEntry(), "history date range excludes later completions");
            dialog.Close();
        }));
        ((Button)window.FindName("HistoryNav")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void TestBackgroundClose(MainWindow window, DownloadManager manager)
    {
        var scheduled = new DownloadJob { Status = DownloadStatus.Scheduled, ScheduledAt = DateTimeOffset.Now.AddDays(1) };
        manager.Jobs.Add(scheduled);
        try
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.Cast<Window>().Single(w => w.IsVisible);
                FindVisualChildren<Button>(dialog).Single(b => Equals(b.Tag, "primary")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            window.Close();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(!window.IsVisible && scheduled.Status == DownloadStatus.Scheduled, "closing to the tray preserves scheduled work");
            typeof(MainWindow).GetMethod("RestoreFromTray", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            Require(window.IsVisible, "restoring from the tray shows the existing window");
        }
        finally { manager.Jobs.Remove(scheduled); }
    }

    private static void TestClipboardUrlParsing()
    {
        var parser = typeof(MainWindow).GetMethod("TryParseDirectUrlList", BindingFlags.Static | BindingFlags.NonPublic)!;
        object?[] validArgs = ["https://example.test/a.zip\r\nhttp://example.test/b.mp4", null];
        bool valid = (bool)parser.Invoke(null, validArgs)!;
        Require(valid && ((string[])validArgs[1]!).SequenceEqual(["https://example.test/a.zip", "http://example.test/b.mp4"]), "Ctrl+V parser accepts a whitespace-separated list of HTTP and HTTPS links");

        foreach (var url in new[] { "https://example.test/path%20with%20spaces", "https://example.test/video?token=a%2Fb&expires=42", "https://مثال.test/فایل.zip", "http://[::1]:8765/data" })
            Require(DownloadManager.TryParseUrlList(url, out var accepted) && accepted.Single() == url, "Accept URL without rewriting: " + url);
        foreach (var url in new[] { "ftp://example.test/file", "magnet:?xt=test", "file:///C:/data", "data:text/plain,test", "/relative.zip", "javascript:void(0)" })
            Require(!DownloadManager.TryParseUrlList(url, out _), "Reject unsupported URL: " + url);
        foreach (var (code, label, rtl) in new[] { ("ar", "سجل التنزيلات", true), ("es", "Historial de descargas", false), ("fa", "تاریخچهٔ دانلودها", true), ("en", "Download history", false), ("fr", "Historique des téléchargements", false), ("zh-Hans", "下载历史记录", false), ("ja", "ダウンロード履歴", false), ("ko", "다운로드 기록", false) })
        {
            UiText.SetLanguage(code);
            Require(UiText.Get("HistoryTitle") == label && UiText.IsRightToLeft == rtl, "Localized history: " + code);
        }
        object?[] credentialsArgs = ["https://user:secret@example.test/private.zip", null];
        bool credentialsAccepted = (bool)parser.Invoke(null, credentialsArgs)!;
        Require(!credentialsAccepted, "Ctrl+V parser rejects links that contain embedded credentials");

        object?[] textArgs = ["these are not download links", null];
        bool textAccepted = (bool)parser.Invoke(null, textArgs)!;
        Require(!textAccepted, "Ctrl+V parser leaves ordinary copied text untouched");
    }

    private static void TestSettingsNavigation(MainWindow owner, DownloadManager manager)
    {
        manager.SetUserPreferences(true, true, "fa", "light", true);
        UiText.SetLanguage("fa");
        var settingsType = typeof(MainWindow).Assembly.GetType("AriaFetch.SettingsWindow")!;
        var settings = (Window)Activator.CreateInstance(settingsType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [owner, manager], null)!;
        settings.Left = -12000;
        settings.Top = -12000;
        try
        {
            settings.Show();
            var navigation = (string[])settingsType.GetField("_pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            Require(!navigation.Contains("Scheduler"), "scheduler appears only in main navigation");
            settings.UpdateLayout();
            settingsType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, ["Advanced"]);
            settings.UpdateLayout();

            var scrollers = FindVisualChildren<ScrollViewer>(settings).ToArray();
            var nav = scrollers.Single(v => v.Content is Border border && border.Child is StackPanel panel && panel.Children.Count == navigation.Length);
            var navContent = (Border)nav.Content;
            var page = (StackPanel)settingsType.GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var pageScroll = scrollers.Single(v => ReferenceEquals(v.Content, page));
            Require(nav.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && nav.ViewportHeight > 0, "settings navigation has a bounded, vertically scrollable viewport");
            Require(pageScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && pageScroll.ViewportHeight > 0, "settings pages have a bounded, vertically scrollable viewport");
            Require(nav.FlowDirection == FlowDirection.RightToLeft && ((StackPanel)navContent.Child).Children.OfType<Button>().All(button => button.FlowDirection == FlowDirection.RightToLeft), "Persian settings navigation and its labels keep RTL direction");

            nav.ScrollToVerticalOffset(nav.ScrollableHeight);
            pageScroll.ScrollToVerticalOffset(pageScroll.ScrollableHeight);
            settings.UpdateLayout();
            var lastNav = (FrameworkElement)((StackPanel)navContent.Child).Children[^1];
            var lastPage = (FrameworkElement)page.Children[^1];
            Require(IsVisibleInside(lastNav, nav) && IsVisibleInside(lastPage, pageScroll), "the last navigation entry and Advanced setting remain fully reachable after scrolling");
            Require(FindVisualChildren<Button>(settings).Where(button => button.Content is string).All(button => button.FocusVisualStyle is null), "settings buttons do not show dotted focus rectangles");
            Require(UiText.IsRightToLeft ? navContent.Padding.Left >= 12 : navContent.Padding.Right >= 12, "settings navigation keeps a clear gap between its options and the scrollbar");

            var activeDownloads = (ComboBox)settingsType.GetField("_activeDownloads", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var retryAttempts = (ComboBox)settingsType.GetField("_retryAttempts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var accelerationPreset = (ComboBox)settingsType.GetField("_accelerationPreset", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var defaultConnections = (ComboBox)settingsType.GetField("_defaultConnections", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            Require(activeDownloads.Items.Count == 5 && retryAttempts.Items.Count == 8 && accelerationPreset.Items.Count == 3 && defaultConnections.Items.Count == 17, "Settings exposes active job count, retry count, acceleration profile, and Auto/1–16 connection controls");
            settingsType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, ["General"]);
            settings.UpdateLayout();
            Require(IsVisibleInside(activeDownloads, pageScroll) && IsVisibleInside(retryAttempts, pageScroll) && IsVisibleInside(accelerationPreset, pageScroll), "General settings visibly exposes the job concurrency and retry controls");
            settingsType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, ["Download"]);
            settings.UpdateLayout();
            Require(IsVisibleInside(defaultConnections, pageScroll), "Download settings visibly exposes the default segment count");

            var comboItemStyle = (Style)Application.Current.FindResource(typeof(ComboBoxItem));
            var comboTemplate = (ControlTemplate)comboItemStyle.Setters.OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value;
            var hover = comboTemplate.Triggers.OfType<Trigger>().Single(trigger => trigger.Property.Name == "IsHighlighted");
            var hoverBackground = (SolidColorBrush)hover.Setters.OfType<Setter>().Single(setter => setter.Property == Border.BackgroundProperty).Value;
            Require(hoverBackground.Color == Color.FromRgb(0x31, 0x4D, 0x86) && hover.Setters.OfType<Setter>().Any(setter => setter.Property == Control.ForegroundProperty), "highlighted language and theme options use #314D86 with readable light text");
            SaveScreenshot(settings, Path.Combine(AppContext.BaseDirectory, "RDM-settings-advanced.png"));

            settingsType.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, ["Appearance"]);
            settings.UpdateLayout();
            var appearanceCombos = FindVisualChildren<ComboBox>(settings).ToArray();
            Require(appearanceCombos.Length == 2 && appearanceCombos.All(combo => combo.FocusVisualStyle is null), "language and theme selectors have no dotted focus rectangle");
            Keyboard.Focus(appearanceCombos[0]);
            settings.UpdateLayout();
            SaveScreenshot(settings, Path.Combine(AppContext.BaseDirectory, "RDM-settings-appearance-focused.png"));
        }
        finally { settings.Close(); }
    }

    private static void TestAboutPresentation(MainWindow window, DownloadManager manager)
    {
        var updateLanguage = typeof(MainWindow).GetMethod("UpdateLanguageLabels", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var showAbout = typeof(MainWindow).GetMethod("AboutNav_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var aboutNav = (Button)typeof(MainWindow).GetField("AboutNav", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var frame = (Border)typeof(MainWindow).GetField("AboutMascotFrame", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var tagline = (TextBlock)typeof(MainWindow).GetField("AboutTagline", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var privacy = (TextBlock)typeof(MainWindow).GetField("AboutPrivacy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var updatesLink = (TextBlock)typeof(MainWindow).GetField("AboutUpdatesLink", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

        manager.SetUserPreferences(true, true, "fa", "light", true);
        UiText.SetLanguage("fa");
        updateLanguage.Invoke(window, null);
        showAbout.Invoke(window, [aboutNav, new RoutedEventArgs()]);
        window.UpdateLayout();
        Require(frame.Width >= 160 && frame.Height >= 160 && frame.CornerRadius.TopLeft >= 20 && frame.Child is null && frame.Background is ImageBrush && frame.BorderBrush is SolidColorBrush, "About mascot is enlarged in a rounded image frame without a square backing card");
        var brandTitle = (TextBlock)typeof(MainWindow).GetField("AboutBrandTitle", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        Require(tagline.FlowDirection == FlowDirection.RightToLeft && privacy.FlowDirection == FlowDirection.RightToLeft && brandTitle.FlowDirection == FlowDirection.LeftToRight, "About page localizes Persian text RTL while keeping the English brand LTR");
        var updateHyperlink = updatesLink.Inlines.OfType<Hyperlink>().Single();
        Require(tagline.Text == "Ryuu Download Manager" && updateHyperlink.NavigateUri?.AbsoluteUri == "https://github.com/ryhnh-zr/Ryuu-Download-Manager-RDM-/releases" && updatesLink.FlowDirection == FlowDirection.RightToLeft, "About page uses factual product copy and a Persian RTL GitHub releases link");
        Require(brandTitle.FontFamily.Source == "Segoe UI" && tagline.FontFamily.Equals((FontFamily)Application.Current.FindResource("AppFont")), "English brand uses Segoe UI and Persian copy keeps Vazirmatn");
        SaveScreenshot(window, Path.Combine(AppContext.BaseDirectory, "RDM-about-fa.png"));

        manager.SetUserPreferences(true, true, "en", "light", true);
        UiText.SetLanguage("en");
        updateLanguage.Invoke(window, null);
        window.UpdateLayout();
        Require(tagline.FlowDirection == FlowDirection.LeftToRight && privacy.FlowDirection == FlowDirection.LeftToRight && updatesLink.FlowDirection == FlowDirection.LeftToRight && tagline.FontFamily.Source == "Segoe UI" && tagline.FontStyle == FontStyles.Normal, "About page switches English copy and GitHub link to LTR Segoe UI");
        SaveScreenshot(window, Path.Combine(AppContext.BaseDirectory, "RDM-about-en.png"));
    }

    private static void TestActionIcons(MainWindow window)
    {
        var gear = (Geometry)window.FindResource("SettingsGlyph");
        var triangle = (Geometry)window.FindResource("PlayGlyph");
        var gearBounds = gear.Bounds;
        var trianglePath = triangle.GetFlattenedPathGeometry();
        Require(gearBounds.Width >= 23 && gearBounds.Height >= 23 && gear.FillContains(new Point(8, 2)) && !gear.FillContains(new Point(12, 12)), "settings icon is a complete filled gear with a clear center hole");
        var play = FindVisualChildren<System.Windows.Shapes.Path>((Button)window.FindName("StartAllButton")).Single();
        Require(trianglePath.Figures.Count == 1 && trianglePath.Figures[0].IsClosed && trianglePath.Figures[0].Segments.Count == 1 && play.Fill is SolidColorBrush fill && fill.Color.A == 0 && play.Stroke != null, "start icon is an outlined right-pointing triangle");
    }

    private static bool IsVisibleInside(FrameworkElement element, ScrollViewer viewer)
    {
        Rect bounds = element.TransformToAncestor(viewer).TransformBounds(new Rect(new Point(0, 0), element.RenderSize));
        return bounds.Top >= -1 && bounds.Bottom <= viewer.ViewportHeight + 1;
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

    private static void CheckLayout(MainWindow window, string language)
    {
        window.UpdateLayout();
        var left = (ColumnDefinition)typeof(MainWindow).GetField("WorkspaceLeftColumn", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var right = (ColumnDefinition)typeof(MainWindow).GetField("WorkspaceRightColumn", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var sidebar = (Border)typeof(MainWindow).GetField("SidebarPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var downloadPanel = (Border)typeof(MainWindow).GetField("DownloadsPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var mainContentHost = (Grid)typeof(MainWindow).GetField("MainContentHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var nav = (Button)typeof(MainWindow).GetField("DownloadsNav", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var activeSummary = (TextBlock)typeof(MainWindow).GetField("ActiveSummary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var sidebarFooter = (Grid)typeof(MainWindow).GetField("SidebarFooter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        if (language == "fa")
        {
            Require(Grid.GetColumn(sidebar) == 1 && Grid.GetColumn(mainContentHost) == 0, "Persian places navigation right and downloads left");
            Require(left.Width.IsStar && right.Width.IsAbsolute && Math.Abs(right.Width.Value - 128) < 0.1, "Persian swaps the fixed and flexible grid columns");
            Require(sidebar.ActualWidth <= 200 && downloadPanel.ActualWidth >= 700, "Persian keeps the navigation narrow and download panel wide");
            Require(nav.FlowDirection == FlowDirection.RightToLeft, "Persian navigation direction is RTL");
            Require(activeSummary.FlowDirection == FlowDirection.RightToLeft && activeSummary.TextAlignment == TextAlignment.Left && activeSummary.ActualWidth >= 96 && sidebarFooter.FlowDirection == FlowDirection.RightToLeft, "Persian active/waiting summary fills the footer and aligns to its right edge");
            Require(((SolidColorBrush)nav.Background).Color == Color.FromRgb(0x31, 0x4D, 0x86) && ((SolidColorBrush)nav.Foreground).Color == Colors.White, "Selected Persian navigation uses white text on the high-contrast dark blue");
            var settingsIcon = (Viewbox)typeof(MainWindow).GetField("SettingsNavIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var settingsPath = (System.Windows.Shapes.Path)settingsIcon.Child;
            Require(settingsPath.Data.Bounds.Width >= 18.7 && settingsPath.Data.Bounds.Height >= 19, "settings icon uses the complete SVGRepo gear outline");
        }
        else
        {
            Require(Grid.GetColumn(sidebar) == 0 && Grid.GetColumn(mainContentHost) == 1, "English places navigation left and downloads right");
            Require(left.Width.IsAbsolute && Math.Abs(left.Width.Value - 128) < 0.1 && right.Width.IsStar, "English keeps the fixed and flexible grid columns in LTR order");
            Require(sidebar.ActualWidth <= 200 && downloadPanel.ActualWidth >= 700, "English keeps the navigation narrow and download panel wide");
            Require(nav.FlowDirection == FlowDirection.LeftToRight, "English navigation direction is LTR");
            Require(activeSummary.FlowDirection == FlowDirection.LeftToRight && activeSummary.TextAlignment == TextAlignment.Left && sidebarFooter.FlowDirection == FlowDirection.LeftToRight, "English active/waiting summary remains left aligned in LTR");
        }
    }

    private static void SaveScreenshot(Window window, string path)
    {
        int width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void PrintNavigationBounds(MainWindow window)
    {
        var nav = (Button)typeof(MainWindow).GetField("DownloadsNav", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var content = (StackPanel)nav.Content;
        var text = (TextBlock)typeof(MainWindow).GetField("DownloadsNavText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var icon = (FrameworkElement)typeof(MainWindow).GetField("DownloadsNavIcon", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        Point textOrigin = text.TransformToAncestor(nav).Transform(new Point(0, 0));
        Point iconOrigin = icon.TransformToAncestor(nav).Transform(new Point(0, 0));
        Console.WriteLine($"FA nav bounds: button={nav.ActualWidth:0.0}, content={content.ActualWidth:0.0}, text=({textOrigin.X:0.0},{text.ActualWidth:0.0}), icon=({iconOrigin.X:0.0},{icon.ActualWidth:0.0}), align={text.TextAlignment}, flow={content.FlowDirection}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}







