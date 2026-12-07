using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyFileVersion("1.5.1.0")]

internal sealed class SetupForm : Form
{
    private const string AppName = "RDM";
    private const string AppDisplayName = "RDM - Ryuu Download Manager";
    private readonly string installDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    private readonly CheckBox desktopShortcut;
    private readonly Button installButton;
    private readonly Button cancelButton;
    private readonly ComboBox languageSelector;
    private readonly Label subtitleLabel;
    private readonly Label languageLabel;
    private readonly Label infoLabel;
    private readonly Label installPathLabel;
    private readonly TextBox installPathBox;
    private readonly PrivateFontCollection embeddedFonts = new PrivateFontCollection();
    private FontFamily appFontFamily;
    private readonly Image mascotImage;
    private bool isEnglish;

    public SetupForm()
    {
        Text = "نصب RDM • Ryuu Download Manager";
        ClientSize = new Size(684, 448);
        MinimumSize = new Size(700, 486);
        MaximumSize = new Size(700, 486);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = false;
        BackColor = Color.FromArgb(255, 249, 247);
        ForeColor = Color.FromArgb(30, 49, 94);
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        LoadEmbeddedFonts();
        mascotImage = LoadEmbeddedImage("RDM.RyuuMascot.png");
        Font = new Font(appFontFamily, 10F, FontStyle.Regular, GraphicsUnit.Point);

        var header = new Panel { Dock = DockStyle.Top, Height = 94, BackColor = Color.FromArgb(38, 59, 112) };
        var mascot = new PictureBox { Image = mascotImage, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(64, 64), Location = new Point(18, 15), BackColor = Color.Transparent };
        var title = new Label { Text = "RDM", Font = new Font(appFontFamily, 23F, FontStyle.Bold), AutoSize = true, Location = new Point(96, 10), ForeColor = Color.White, BackColor = Color.Transparent };
        subtitleLabel = new Label { Text = "Ryuu Download Manager  •  نصب برای حساب فعلی ویندوز", AutoSize = false, Size = new Size(410, 28), Location = new Point(101, 50), ForeColor = Color.FromArgb(234, 242, 255), BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft, RightToLeft = RightToLeft.Yes };
        header.Controls.Add(mascot);
        header.Controls.Add(title);
        header.Controls.Add(subtitleLabel);
        Controls.Add(header);

        languageLabel = new Label
        {
            Text = "زبان / Language",
            AutoSize = false,
            Size = new Size(116, 30),
            Location = new Point(407, 108),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(30, 49, 94),
            BackColor = Color.FromArgb(255, 249, 247)
        };
        Controls.Add(languageLabel);
        languageSelector = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font(appFontFamily, 9F, FontStyle.Regular, GraphicsUnit.Point),
            Size = new Size(132, 30),
            Location = new Point(526, 108),
            BackColor = Color.White,
            ForeColor = Color.FromArgb(30, 49, 94)
        };
        languageSelector.Items.AddRange(new object[] { "فارسی", "English" });
        languageSelector.SelectedIndex = 0;
        languageSelector.SelectedIndexChanged += LanguageChanged;
        Controls.Add(languageSelector);

        infoLabel = new Label
        {
            Text = "مدیر دانلود ریو با طراحی برگرفته از طرح اصلی.\nنصب برای حساب فعلی ویندوز است و دسترسی مدیر نمی‌خواهد.\nبا حذف برنامه، صف و فایل‌های دانلودشده حفظ می‌شوند.",
            AutoSize = false, Size = new Size(632, 82),
            Location = new Point(26, 145),
            ForeColor = Color.FromArgb(30, 49, 94), BackColor = Color.FromArgb(255, 249, 247),
            TextAlign = ContentAlignment.MiddleRight, RightToLeft = RightToLeft.Yes
        };
        Controls.Add(infoLabel);

        installPathLabel = new Label
        {
            Text = "مسیر نصب:",
            AutoSize = false,
            Width = 632,
            Height = 23,
            Location = new Point(26, 236),
            ForeColor = Color.FromArgb(57, 75, 105),
            BackColor = Color.FromArgb(255, 249, 247),
            TextAlign = ContentAlignment.MiddleRight,
            RightToLeft = RightToLeft.Yes
        };
        Controls.Add(installPathLabel);
        installPathBox = new TextBox
        {
            Text = installDirectory,
            ReadOnly = true,
            Width = 632,
            Height = 38,
            Location = new Point(26, 260),
            ForeColor = Color.FromArgb(57, 75, 105), BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Left,
            RightToLeft = RightToLeft.No
        };
        Controls.Add(installPathBox);

        desktopShortcut = new CheckBox
        {
            Text = "ساخت میان‌بر روی دسکتاپ",
            Checked = true,
            AutoSize = false, Size = new Size(632, 32),
            Location = new Point(26, 310),
            ForeColor = Color.FromArgb(30, 49, 94), BackColor = Color.FromArgb(255, 249, 247),
            RightToLeft = RightToLeft.Yes,
            TextAlign = ContentAlignment.MiddleRight,
            CheckAlign = ContentAlignment.MiddleRight
        };
        Controls.Add(desktopShortcut);

        installButton = new Button
        {
            Text = "نصب",
            Width = 142,
            Height = 42,
            Location = new Point(516, 378),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(94, 143, 227), ForeColor = Color.FromArgb(20, 34, 61),
            Font = new Font(appFontFamily, 11F, FontStyle.Bold)
        };
        installButton.FlatAppearance.BorderColor = Color.FromArgb(94, 143, 227);
        installButton.FlatAppearance.BorderSize = 1;
        installButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(49, 77, 134);
        installButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 59, 112);
        installButton.MouseEnter += delegate { installButton.ForeColor = Color.White; };
        installButton.MouseLeave += delegate { installButton.ForeColor = Color.FromArgb(20, 34, 61); };
        installButton.MouseDown += delegate { installButton.ForeColor = Color.White; };
        installButton.MouseUp += delegate { if (installButton.ClientRectangle.Contains(installButton.PointToClient(Cursor.Position))) installButton.ForeColor = Color.White; else installButton.ForeColor = Color.FromArgb(20, 34, 61); };
        installButton.Click += InstallClicked;
        Controls.Add(installButton);

        cancelButton = new Button
        {
            Text = "لغو",
            Width = 124,
            Height = 42,
            Location = new Point(378, 378),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(30, 49, 94),
            Font = new Font(appFontFamily, 10F, FontStyle.Bold),
            FlatAppearance = { BorderColor = Color.FromArgb(57, 75, 105), BorderSize = 1 },
            DialogResult = DialogResult.Cancel
        };
        cancelButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(233, 241, 255);
        cancelButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(183, 213, 250);
        Controls.Add(cancelButton);
        AcceptButton = installButton;
        CancelButton = cancelButton;
    }

    private void LanguageChanged(object sender, EventArgs e)
    {
        isEnglish = languageSelector.SelectedIndex == 1;
        RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        Text = isEnglish ? "RDM Setup • Ryuu Download Manager" : "نصب RDM • Ryuu Download Manager";
        subtitleLabel.Text = isEnglish ? "Ryuu Download Manager  •  Install for the current Windows account" : "Ryuu Download Manager  •  نصب برای حساب فعلی ویندوز";
        subtitleLabel.RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        infoLabel.Text = isEnglish
            ? "A download manager with the original RDM anime-inspired design.\r\nInstalls for the current Windows account and does not require administrator access.\r\nUninstalling keeps your queue and downloaded files."
            : "مدیر دانلود ریو با طراحی برگرفته از طرح اصلی.\r\nنصب برای حساب فعلی ویندوز است و دسترسی مدیر نمی‌خواهد.\r\nبا حذف برنامه، صف و فایل‌های دانلودشده حفظ می‌شوند.";
        infoLabel.RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        infoLabel.TextAlign = isEnglish ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        languageLabel.TextAlign = isEnglish ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        languageSelector.RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        installPathLabel.Text = isEnglish ? "Install location:" : "مسیر نصب:";
        installPathLabel.RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        installPathLabel.TextAlign = isEnglish ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        desktopShortcut.Text = isEnglish ? "Create a desktop shortcut" : "ساخت میان‌بر روی دسکتاپ";
        desktopShortcut.RightToLeft = isEnglish ? RightToLeft.No : RightToLeft.Yes;
        desktopShortcut.CheckAlign = isEnglish ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        desktopShortcut.TextAlign = isEnglish ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
        installButton.Text = isEnglish ? "Install" : "نصب";
        cancelButton.Text = isEnglish ? "Cancel" : "لغو";
    }

    private void LoadEmbeddedFonts()
    {
        Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RDM.Vazirmatn.ttf");
        if (stream != null)
        {
            using (stream)
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                byte[] bytes = memory.ToArray();
                GCHandle handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try { embeddedFonts.AddMemoryFont(handle.AddrOfPinnedObject(), bytes.Length); }
                finally { handle.Free(); }
            }
        }
        appFontFamily = embeddedFonts.Families.Length > 0 ? embeddedFonts.Families[0] : new FontFamily("Vazirmatn");
    }

    private static Image LoadEmbeddedImage(string resourceName)
    {
        Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream == null) return null;
        using (stream)
        using (var image = new Bitmap(stream))
            return new Bitmap(image);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (mascotImage != null) mascotImage.Dispose();
            embeddedFonts.Dispose();
        }
        base.Dispose(disposing);
    }

    private void InstallClicked(object sender, EventArgs e)
    {
        if (Process.GetProcessesByName(AppName).Length > 0)
        {
            MessageBox.Show(this, isEnglish ? "Close RDM and run the installer again." : "ابتدا RDM را ببندید و دوباره نصب را اجرا کنید.", isEnglish ? "RDM is running" : "برنامه باز است", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        installButton.Enabled = false;
        try
        {
            InstallPayload();
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", AppName + ".lnk"), Path.Combine(installDirectory, "RDM.exe"));
            if (desktopShortcut.Checked)
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"), Path.Combine(installDirectory, "RDM.exe"));
            WriteUninstallRegistration();
            var messageOptions = isEnglish ? (MessageBoxOptions)0 : MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading;
            var answer = MessageBox.Show(this, isEnglish ? "RDM was installed. Start it now?" : "RDM نصب شد. اکنون اجرا شود؟", isEnglish ? "Installation complete" : "نصب کامل شد", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, messageOptions);
            if (answer == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(Path.Combine(installDirectory, "RDM.exe")) { UseShellExecute = true, WorkingDirectory = installDirectory });
            Close();
        }
        catch (Exception ex)
        {
            installButton.Enabled = true;
            MessageBox.Show(this, (isEnglish ? "Installation failed. Check available disk space and folder permissions.\r\n\r\n" : "نصب کامل نشد. فضای خالی و دسترسی پوشه را بررسی کنید.\r\n\r\n") + ex.Message, isEnglish ? "Installation error" : "خطا در نصب", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void InstallPayload()
    {
        Directory.CreateDirectory(installDirectory);
        using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("RDM.Payload.zip"))
        {
            if (payload == null) throw new InvalidDataException("فایل‌های برنامه در بسته نصب پیدا نشد.");
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                string root = Path.GetFullPath(installDirectory) + Path.DirectorySeparatorChar;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string destination = Path.GetFullPath(Path.Combine(installDirectory, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("مسیر نامعتبر در فایل نصب پیدا شد.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(destination);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    entry.ExtractToFile(destination, true);
                }
            }
        }

        string uninstaller = Path.Combine(installDirectory, "Uninstall.exe");
        string runningInstaller = Assembly.GetExecutingAssembly().Location;
        File.Copy(runningInstaller, uninstaller, true);
    }

    private void CreateShortcut(string shortcutPath, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath));
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new InvalidOperationException("ساخت میان‌بر در ویندوز در دسترس نیست.");
        object shell = Activator.CreateInstance(shellType);
        object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
        Type shortcutType = shortcut.GetType();
        shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
        shortcutType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { installDirectory });
        shortcutType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { target + ",0" });
        shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { AppDisplayName });
        shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        IDisposable disposable = shortcut as IDisposable;
        if (disposable != null) disposable.Dispose();
        IDisposable shellDisposable = shell as IDisposable;
        if (shellDisposable != null) shellDisposable.Dispose();
    }

    private void WriteUninstallRegistration()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\RDM"))
        {
            string uninstaller = Path.Combine(installDirectory, "Uninstall.exe");
            key.SetValue("DisplayName", AppDisplayName);
            key.SetValue("DisplayVersion", "1.5.1");
            key.SetValue("Publisher", "Ryuu");
            key.SetValue("InstallLocation", installDirectory);
            key.SetValue("DisplayIcon", Path.Combine(installDirectory, "RDM.exe"));
            key.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    public static int Uninstall()
    {
        string expected = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName));
        string current = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("حذف برنامه فقط از پوشهٔ نصب حساب کاربری انجام می‌شود.", AppDisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }
        if (Process.GetProcessesByName(AppName).Length > 0)
        {
            MessageBox.Show("ابتدا RDM را ببندید و دوباره حذف را اجرا کنید.", "برنامه باز است", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }
        if (MessageBox.Show("RDM حذف شود؟ صف و فایل‌های دانلودشده شما باقی می‌مانند.", "حذف RDM", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 0;

        string startLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", AppName + ".lnk");
        string desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
        TryDeleteFile(startLink);
        TryDeleteFile(desktopLink);
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall", true))
        {
            if (key != null) key.DeleteSubKeyTree(AppName, false);
        }

        string escaped = expected.Replace("'", "''");
        string command = "Start-Sleep -Seconds 2; Remove-Item -LiteralPath '" + escaped + "' -Recurse -Force";
        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        Process.Start(new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + command + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
        return 0;
    }

    public static int VerifyPayload()
    {
        try
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using (Stream payload = assembly.GetManifestResourceStream("RDM.Payload.zip"))
            {
                if (payload == null) return 3;
                using (ZipArchive archive = new ZipArchive(payload, ZipArchiveMode.Read))
                {
                    var required = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        "RDM.exe", "RDM.runtimeconfig.json", "coreclr.dll", "hostfxr.dll", "PresentationFramework.dll", "راهنما.txt"
                    };
                    byte[] buffer = new byte[65536];
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string normalized = entry.FullName.Replace('\\', '/');
                        if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.Contains("../") || normalized == "..") return 4;
                        required.Remove(normalized);
                        using (Stream stream = entry.Open())
                        {
                            while (stream.Read(buffer, 0, buffer.Length) > 0) { }
                        }
                    }
                    if (required.Count > 0) return 5;
                }
            }
            return 0;
        }
        catch { return 6; }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

internal static class SetupProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && string.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
            return SetupForm.Uninstall();
        if (args.Length > 0 && string.Equals(args[0], "--verify-payload", StringComparison.OrdinalIgnoreCase))
            return SetupForm.VerifyPayload();
        Application.Run(new SetupForm());
        return 0;
    }
}

