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
        internal const string Host = "com.videoindirici.desktop";
        private const string LegacyHost = "com.videoindirici.brave";
        internal const string ExtensionOrigin = "chrome-extension://odejacbcicodpmmacnbimpkmlhheofoe/";

        internal sealed class Browser
        {
            public readonly string Name;
            public readonly string RegistryRoot;
            public readonly string ProgId;
            public readonly string Executable;
            public readonly string ExtensionsPage;
            public readonly bool IsFirefox;

            public Browser(string name, string registryRoot, string progId, string executable, string extensionsPage, bool isFirefox = false)
            {
                Name = name;
                RegistryRoot = registryRoot;
                ProgId = progId;
                Executable = executable;
                ExtensionsPage = extensionsPage;
                IsFirefox = isFirefox;
            }

            public override string ToString() { return Name; }
        }

        internal static readonly Browser[] Supported = {
            new Browser("Google Chrome", @"Software\Google\Chrome", "Chrome", @"Google\Chrome\Application\chrome.exe", "chrome://extensions"),
            new Browser("Mozilla Firefox", @"Software\Mozilla", "Firefox", @"Mozilla Firefox\firefox.exe", "about:debugging#/runtime/this-firefox", true),
            new Browser("Microsoft Edge", @"Software\Microsoft\Edge", "MSEdge", @"Microsoft\Edge\Application\msedge.exe", "edge://extensions"),
            new Browser("Brave", @"Software\BraveSoftware\Brave-Browser", "Brave", @"BraveSoftware\Brave-Browser\Application\brave.exe", "brave://extensions")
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
            string manifestFolder = browser.IsFirefox ? Path.Combine(appFolder, "firefox-native") : appFolder;
            Directory.CreateDirectory(manifestFolder);
            string manifest = Path.Combine(manifestFolder, Host + ".json");
            string temporary = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, NativeManifest(browser, bridge), new UTF8Encoding(false));
                if (File.Exists(manifest))
                    File.Replace(temporary, manifest, null);
                else
                    File.Move(temporary, manifest);
                using (var key = Registry.CurrentUser.CreateSubKey(browser.RegistryRoot + @"\NativeMessagingHosts\" + Host))
                    key.SetValue("", manifest);
            }
            finally { File.Delete(temporary); }
        }

        internal static string NativeManifest(Browser browser, string bridge)
        {
            var manifest = new System.Collections.Generic.Dictionary<string, object> {
                { "name", Host }, { "description", "Video Downloader" }, { "path", bridge }, { "type", "stdio" }
            };
            if (browser.IsFirefox)
                manifest.Add("allowed_extensions", new[] { BrowserProtocol.FirefoxExtensionId });
            else
                manifest.Add("allowed_origins", new[] { ExtensionOrigin });
            return new JavaScriptSerializer().Serialize(manifest);
        }

        internal static void UpgradeLegacyConnections(string appFolder)
        {
            string legacyManifest = Path.Combine(appFolder, LegacyHost + ".json");
            if (!File.Exists(legacyManifest))
                return;
            foreach (var browser in Supported.Where(item => !item.IsFirefox))
            {
                string root = browser.RegistryRoot + @"\NativeMessagingHosts\";
                try
                {
                    using (var current = Registry.CurrentUser.OpenSubKey(root + Host))
                    using (var old = Registry.CurrentUser.OpenSubKey(root + LegacyHost))
                    {
                        if ((current == null || String.IsNullOrEmpty(current.GetValue(null) as string)) &&
                            old != null && String.Equals(old.GetValue(null) as string,
                            legacyManifest, StringComparison.OrdinalIgnoreCase))
                            Connect(browser, appFolder);
                    }
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException))
                        throw;
                    Trace.WriteLine("Browser registration: " + ex.Message);
                }
            }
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
                var guidance = Caption("", Muted, 10);
                guidance.AutoEllipsis = false;
                layout.Controls.Add(guidance, 0, 2);
                var message = Caption(installed.Length == 0 ? Ui.T("Install Chrome, Firefox, Edge, or Brave to connect a browser.") : "", Warning, 10);
                message.AutoEllipsis = false;
                layout.Controls.Add(message, 0, 3);
                var connect = ActionButton(Ui.T("Connect browser and open extensions"), true);
                var openFolder = ActionButton(Ui.T("Open extension folder"));
                connect.Enabled = installed.Length > 0;
                string root = AppDomain.CurrentDomain.BaseDirectory;
                string extension = Path.Combine(root, "browser-extension");
                if (!Directory.Exists(extension))
                    extension = Path.GetFullPath(Path.Combine(root, "..", "browser-extension"));
                openFolder.Enabled = Directory.Exists(extension);
                Action showInstructions = () => {
                    var selected = browser.SelectedItem as BrowserSetup.Browser;
                    guidance.Text = selected != null && selected.IsFirefox
                        ? Ui.T("In Firefox, select Load Temporary Add-on and open manifest.json. Then test the connection in the extension settings.")
                        : Ui.T("Open the extensions page and load the included extension folder. Use the test in the extension settings to verify the connection.");
                };
                browser.SelectedIndexChanged += (sender, e) => showInstructions();
                showInstructions();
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
