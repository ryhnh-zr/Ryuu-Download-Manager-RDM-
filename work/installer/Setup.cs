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

[assembly: System.Reflection.AssemblyFileVersion("1.5.4.0")]

internal sealed class SetupButton : Button
{
    internal bool Primary;
    private bool hover;
    private bool pressed;
    protected override bool ShowFocusCues { get { return false; } }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent.BackColor);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int d = Math.Max(12, Height / 2);
        var bounds = new Rectangle(1, 1, Width - 3, Height - 3);
        using (var shape = new System.Drawing.Drawing2D.GraphicsPath())
        {
            shape.AddArc(bounds.Left, bounds.Top, d,d,180,90);
            shape.AddArc(bounds.Right-d, bounds.Top,d,d,270,90);
            shape.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
            shape.AddArc(bounds.Left,bounds.Bottom-d,d,d,90,90); shape.CloseFigure();
            Color fill = Primary ? (hover || pressed ? Color.FromArgb(38,59,112) : Color.FromArgb(49,77,134))
                                 : (hover || pressed ? Color.FromArgb(233,241,255) : Color.White);
            using (var brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, shape);
            using (var pen = new Pen(Focused ? Color.FromArgb(94,143,227) : Color.FromArgb(212,220,236), Focused ? 2 : 1)) e.Graphics.DrawPath(pen, shape);
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Primary ? Color.White : Color.FromArgb(30,49,94),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}

internal sealed class SetupCheckBox : CheckBox
{
    protected override bool ShowFocusCues { get { return false; } }
}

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
    private static readonly string[][] Languages = {
        "فارسی|زبان|نصب|لغو|نصب برای حساب فعلی ویندوز انجام می‌شود. دسترسی مدیر لازم نیست. صف و فایل‌های دانلودشده پس از حذف برنامه حفظ می‌شوند.|مسیر نصب|ساخت میان‌بر روی دسکتاپ|ابتدا RDM را ببندید و دوباره نصب را اجرا کنید.|نصب کامل شد. برنامه اجرا شود؟|نصب انجام نشد. فضای آزاد و دسترسی پوشه را بررسی کنید.".Split('|'),
        "English|Language|Install|Cancel|Installs for the current Windows account without administrator rights. Uninstalling preserves the queue and downloaded files.|Install location|Create a desktop shortcut|Close RDM and run setup again.|Installation complete. Start RDM now?|Installation failed. Check free space and folder permissions.".Split('|'),
        "العربية|اللغة|تثبيت|إلغاء|يتم التثبيت لحساب Windows الحالي دون صلاحيات المسؤول. تبقى قائمة الانتظار والملفات عند إزالة التطبيق.|مسار التثبيت|إنشاء اختصار على سطح المكتب|أغلق RDM وأعد تشغيل المثبت.|اكتمل التثبيت. هل تريد تشغيل RDM؟|فشل التثبيت. تحقق من المساحة وأذونات المجلد.".Split('|'),
        "Español|Idioma|Instalar|Cancelar|Se instala para el usuario actual sin permisos de administrador. Al desinstalar se conservan la cola y los archivos descargados.|Carpeta de instalación|Crear un acceso directo en el escritorio|Cierra RDM y vuelve a ejecutar el instalador.|Instalación completada. ¿Abrir RDM?|Error de instalación. Comprueba el espacio y los permisos.".Split('|'),
        "Français|Langue|Installer|Annuler|Installation pour le compte Windows actuel sans droits administrateur. La désinstallation conserve la file et les fichiers téléchargés.|Dossier d’installation|Créer un raccourci sur le bureau|Fermez RDM et relancez le programme d’installation.|Installation terminée. Ouvrir RDM maintenant ?|Échec de l’installation. Vérifiez l’espace libre et les autorisations.".Split('|'),
        "简体中文|语言|安装|取消|仅为当前 Windows 用户安装，无需管理员权限。卸载后将保留下载队列和文件。|安装位置|创建桌面快捷方式|请关闭 RDM，然后重新运行安装程序。|安装完成。现在启动 RDM 吗？|安装失败。请检查可用空间和文件夹权限。".Split('|'),
        "日本語|言語|インストール|キャンセル|管理者権限を使わずに現在のユーザー用にインストールします。アンインストールしてもキューとファイルは保持されます。|インストール先|デスクトップにショートカットを作成|RDM を閉じてからインストーラーを再実行してください。|インストールが完了しました。RDM を起動しますか？|インストールに失敗しました。空き容量と権限を確認してください。".Split('|'),
        "한국어|언어|설치|취소|관리자 권한 없이 현재 Windows 계정에 설치합니다. 제거해도 대기열과 다운로드한 파일은 유지됩니다.|설치 위치|바탕 화면 바로 가기 만들기|RDM을 닫고 설치 프로그램을 다시 실행하세요.|설치가 완료되었습니다. RDM을 실행할까요?|설치에 실패했습니다. 여유 공간과 폴더 권한을 확인하세요.".Split('|'),
    };
    private string[] Words { get { return Languages[languageSelector.SelectedIndex]; } }
    private bool Rtl { get { return languageSelector.SelectedIndex == 0 || languageSelector.SelectedIndex == 2; } }

    public SetupForm()
    {
        Text = "نصب RDM • Ryuu Download Manager";
        ClientSize = new Size(684, 448);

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
        subtitleLabel = new Label { Text = "Ryuu Download Manager  •  نصب برای حساب فعلی ویندوز", AutoSize = false, Size = new Size(550, 32), Location = new Point(101, 50), ForeColor = Color.FromArgb(234, 242, 255), BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft, RightToLeft = RightToLeft.Yes };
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
        foreach (var words in Languages) languageSelector.Items.Add(words[0]);
        languageSelector.DrawMode = DrawMode.OwnerDrawFixed;
        languageSelector.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var brush = new SolidBrush(selected ? Color.FromArgb(49,77,134) : Color.White)) e.Graphics.FillRectangle(brush,e.Bounds);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | (Rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, languageSelector.Items[e.Index].ToString(), e.Font, Rectangle.Inflate(e.Bounds,-4,0), selected ? Color.White : ForeColor, flags);
        };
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

        desktopShortcut = new SetupCheckBox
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

        installButton = new SetupButton
        {
            Primary = true, Text = "نصب",
            Width = 142,
            Height = 42,
            Location = new Point(516, 378),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(49, 77, 134), ForeColor = Color.White,
            Font = new Font(appFontFamily, 11F, FontStyle.Bold)
        };
        installButton.FlatAppearance.BorderColor = Color.FromArgb(94, 143, 227);
        installButton.FlatAppearance.BorderSize = 1;
        installButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(38, 59, 112);
        installButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 59, 112);
        installButton.Click += InstallClicked;
        Controls.Add(installButton);

        cancelButton = new SetupButton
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
        LanguageChanged(this, EventArgs.Empty);
    }

    private MessageBoxOptions ReadingOptions { get { return Rtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : (MessageBoxOptions)0; } }

    private void LanguageChanged(object sender, EventArgs e)
    {
        // WinForms mirrors leading alignment when RightToLeft is Yes.
        var alignment = ContentAlignment.MiddleLeft;
        RightToLeft = Rtl ? RightToLeft.Yes : RightToLeft.No;
        Text = "RDM · " + Words[2];
        subtitleLabel.Text = "Your free download manager";
        subtitleLabel.RightToLeft = RightToLeft.No;
        languageSelector.RightToLeft = RightToLeft;
        languageSelector.Left = Rtl ? infoLabel.Right - languageLabel.Width - languageSelector.Width - 8 : infoLabel.Left + languageLabel.Width + 8;
        languageLabel.Left = Rtl ? infoLabel.Right - languageLabel.Width : infoLabel.Left;
        languageLabel.Text = Words[1];
        infoLabel.Text = Words[4];
        installPathLabel.Text = Words[5];
        desktopShortcut.Text = Words[6];
        infoLabel.RightToLeft = installPathLabel.RightToLeft = desktopShortcut.RightToLeft = RightToLeft;
        infoLabel.TextAlign = installPathLabel.TextAlign = languageLabel.TextAlign = alignment;
        desktopShortcut.CheckAlign = ContentAlignment.MiddleLeft;
        desktopShortcut.TextAlign = ContentAlignment.MiddleLeft;
        installButton.Text = Words[2];
        cancelButton.Text = Words[3];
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
            MessageBox.Show(this, Words[7], Text, MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, ReadingOptions);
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
            var messageOptions = !Rtl ? (MessageBoxOptions)0 : MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading;
            var answer = MessageBox.Show(this, Words[8], Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, messageOptions);
            if (answer == DialogResult.Yes)
                Process.Start(new ProcessStartInfo(Path.Combine(installDirectory, "RDM.exe")) { UseShellExecute = true, WorkingDirectory = installDirectory });
            Close();
        }
        catch (Exception ex)
        {
            installButton.Enabled = true;
            MessageBox.Show(this, Words[9] + Environment.NewLine + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1, ReadingOptions);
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
            key.SetValue("DisplayVersion", "1.5.4");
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

