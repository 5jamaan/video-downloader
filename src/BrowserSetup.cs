using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VideoIndirici
{
    internal sealed class BrowserSetup
    {
        internal const string Host = "com.videoindirici.brave";
        internal const string ExtensionOrigin = "chrome-extension://odejacbcicodpmmacnbimpkmlhheofoe/";

        internal sealed class Browser
        {
            public readonly string Name;
            public readonly string RegistryRoot;
            public readonly string ProgId;
            public readonly string Executable;
            public readonly string ExtensionsPage;

            public Browser(string name, string registryRoot, string progId, string executable, string extensionsPage)
            {
                Name = name;
                RegistryRoot = registryRoot;
                ProgId = progId;
                Executable = executable;
                ExtensionsPage = extensionsPage;
            }

            public override string ToString() { return Name; }
        }

        internal static readonly Browser[] Supported = {
            new Browser("Brave", @"Software\BraveSoftware\Brave-Browser", "Brave", @"BraveSoftware\Brave-Browser\Application\brave.exe", "brave://extensions"),
            new Browser("Google Chrome", @"Software\Google\Chrome", "Chrome", @"Google\Chrome\Application\chrome.exe", "chrome://extensions"),
            new Browser("Microsoft Edge", @"Software\Microsoft\Edge", "MSEdge", @"Microsoft\Edge\Application\msedge.exe", "edge://extensions")
        };

        internal static Browser DefaultBrowser()
        {
            string choice;
            using (var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice"))
                choice = key == null ? null : key.GetValue("ProgId") as string;
            return Supported.FirstOrDefault(browser => choice != null &&
                choice.StartsWith(browser.ProgId, StringComparison.OrdinalIgnoreCase));
        }

        internal static string FindBrowser(Browser browser)
        {
            string filename = Path.GetFileName(browser.Executable);
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + filename))
                {
                    string path = key == null ? null : key.GetValue(null) as string;
                    if (File.Exists(path))
                        return path;
                }
            return new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
                .Where(root => !String.IsNullOrEmpty(root)).Select(root => Path.Combine(root, browser.Executable))
                .FirstOrDefault(File.Exists);
        }

        internal static void Connect(Browser browser, string appFolder)
        {
            string bridge = Path.Combine(appFolder, "VideoIndirici.Tarayici.exe");
            if (!File.Exists(bridge))
                throw new FileNotFoundException(Ui.T("The browser bridge was not found. Reinstall Video Downloader."));
            string manifest = Path.Combine(appFolder, Host + ".json");
            string temporary = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string json = new JavaScriptSerializer().Serialize(new {
                    name = Host, description = "Video Downloader", path = bridge,
                    type = "stdio", allowed_origins = new[] { ExtensionOrigin }
                });
                File.WriteAllText(temporary, json, new UTF8Encoding(false));
                if (File.Exists(manifest))
                    File.Replace(temporary, manifest, null);
                else
                    File.Move(temporary, manifest);
                using (var key = Registry.CurrentUser.CreateSubKey(browser.RegistryRoot + @"\NativeMessagingHosts\" + Host))
                    key.SetValue("", manifest);
            }
            finally { File.Delete(temporary); }
        }
    }

    internal sealed partial class MainForm
    {
        private Label browserSetupStatus;

        private void ShowBrowserSetup()
        {
            BrowserSetup.Browser suggested = BrowserSetup.DefaultBrowser();
            var installed = BrowserSetup.Supported.Where(browser => BrowserSetup.FindBrowser(browser) != null).ToArray();
            using (var dialog = new Form {
                Text = Ui.T("Browser connection"), Font = Font, ClientSize = new System.Drawing.Size(560, 260),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = Canvas, Padding = new Padding(12)
            })
            {
                var layout = Grid(1, 30, 34, 49, 48, 34, 34);
                dialog.Controls.Add(layout);
                string heading = suggested != null ? Ui.T("Windows default browser") + " · " + suggested.Name :
                    Ui.T("Choose an installed browser");
                layout.Controls.Add(Caption(heading, Ink, 11, true), 0, 0);
                var browser = SelectField();
                browser.AccessibleName = Ui.T("Browser");
                browser.Items.AddRange(installed);
                browser.SelectedIndex = installed.Contains(suggested) ? Array.IndexOf(installed, suggested) : installed.Length > 0 ? 0 : -1;
                layout.Controls.Add(browser, 0, 1);
                var guidance = Caption(Ui.T("Open the extensions page and load the included extension folder. Use the test in the extension settings to verify the connection."), Muted, 10);
                guidance.AutoEllipsis = false;
                layout.Controls.Add(guidance, 0, 2);
                var message = Caption(installed.Length == 0 ? Ui.T("Install Brave, Chrome, or Edge to connect a browser.") : "", Warning, 10);
                message.AutoEllipsis = false;
                layout.Controls.Add(message, 0, 3);
                var connect = ActionButton(Ui.T("Connect browser and open extensions"), true);
                var openFolder = ActionButton(Ui.T("Open extension folder"));
                connect.Enabled = installed.Length > 0;
                string root = AppDomain.CurrentDomain.BaseDirectory;
                string extension = Path.Combine(root, "browser-extension");
                if (!Directory.Exists(extension))
                    extension = Path.GetFullPath(Path.Combine(root, "..", "brave-eklentisi"));
                openFolder.Enabled = Directory.Exists(extension);
                connect.Click += (sender, e) =>
                {
                    var selected = (BrowserSetup.Browser)browser.SelectedItem;
                    try
                    {
                        BrowserSetup.Connect(selected, root);
                        using (Process.Start(new ProcessStartInfo(BrowserSetup.FindBrowser(selected), selected.ExtensionsPage) { UseShellExecute = false })) { }
                        message.Text = Ui.T("Connection registered. Use the extension settings to test it.");
                    }
                    catch (Exception ex) { message.Text = ex.Message; }
                };
                openFolder.Click += (sender, e) => OpenFolder(extension);
                layout.Controls.Add(connect, 0, 4);
                layout.Controls.Add(openFolder, 0, 5);
                browserSetupStatus = message;
                try { dialog.ShowDialog(this); }
                finally { browserSetupStatus = null; }
            }
        }

        private BrowserReply ReplyToBrowserTest()
        {
            string message = Ui.T("The browser is connected to Video Downloader.");
            if (browserSetupStatus != null && !browserSetupStatus.IsDisposed)
                browserSetupStatus.Text = message;
            SetStatus(message);
            return new BrowserReply { ok = true, status = "connected", message = message };
        }
    }
}
