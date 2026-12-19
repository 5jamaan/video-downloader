using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VideoIndirici
{
    internal static class Smoke
    {
        [STAThread]
        private static void Main()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preferences.json");
            Assert(DownloadPreferences.Load(path).Language == null && Ui.T("Settings") == "Settings", "English default");
            new DownloadPreferences { Language = "tr", BrowserTabs = 3 }.Save(path);
            Assert(DownloadPreferences.Load(path).Language == "tr", "language persists");
            Ui.Language = "tr";
            Assert(Ui.T("Settings") == "Ayarlar", "Turkish catalog");
            Assert(Ui.InLanguage("Tamamlandı · 3 dosya", "en") == "Completed · 3 files", "stored statuses migrate");
            using (var stream = new MemoryStream())
            {
                BrowserProtocol.Write(stream, new BrowserReply { ok = true, message = Ui.T("The browser is connected to Video Downloader.") });
                stream.Position = 0;
                var reply = BrowserProtocol.Read<BrowserReply>(stream);
                Assert(reply.ok && reply.messageEn == "The browser is connected to Video Downloader." &&
                    reply.messageTr == "Tarayıcı Video İndirici’ye bağlı.", "browser replies in both languages");
            }
            Assert(BrowserSetup.Supported.Length == 4 && BrowserSetup.Supported.Select(item => item.RegistryRoot).Distinct().Count() == 4 &&
                BrowserSetup.Supported.First().Name == "Google Chrome",
                "distinct native messaging registrations");
            var firefox = BrowserSetup.Supported.Single(item => item.IsFirefox);
            var serializer = new JavaScriptSerializer();
            var firefoxHost = serializer.DeserializeObject(BrowserSetup.NativeManifest(firefox, "bridge.exe"))
                as System.Collections.Generic.Dictionary<string, object>;
            var chromiumHost = serializer.DeserializeObject(BrowserSetup.NativeManifest(BrowserSetup.Supported[0], "bridge.exe"))
                as System.Collections.Generic.Dictionary<string, object>;
            Assert(firefox.RegistryRoot == @"Software\Mozilla" && firefoxHost.ContainsKey("allowed_extensions") &&
                !firefoxHost.ContainsKey("allowed_origins") && (string)((object[])firefoxHost["allowed_extensions"])[0] == BrowserProtocol.FirefoxExtensionId &&
                chromiumHost.ContainsKey("allowed_origins") && !chromiumHost.ContainsKey("allowed_extensions"), "native messaging allowlists");
            Assert(!MainForm.RedactDiagnostics("GET https://private.test/video?token=hidden").Contains("hidden"), "diagnostic URL redaction");
            Application.EnableVisualStyles();
            using (var app = new MainForm(path))
                app.VerifyQueue();
            Console.WriteLine("PASS desktop English/Turkish, bilingual IPC, browser registrations, queue order and browser limits");
        }

        internal static void Assert(bool success, string reason)
        {
            if (!success)
                throw new InvalidOperationException(reason);
        }
    }

    internal sealed partial class MainForm
    {
        internal void VerifyQueue()
        {
            string client = Guid.NewGuid().ToString("N");
            for (int i = 0; i < 5; i++)
            {
                string address = "https://fixture.invalid/video/" + i;
                AttachJob(new Job {
                    Address = address, Identity = address, Title = i.ToString(), State = State.BrowserPending, AssistClient = client,
                    AssistAllowed = true, Options = new DownloadOptions { Folder = AppDomain.CurrentDomain.BaseDirectory },
                    Sources = new[] { new BrowserSource { url = address } }
                }, "Tarayıcı sırası bekleniyor");
            }
            MoveQueueJob(jobs[4], 0, 0);
            Smoke.Assert(QueueStorage.Load(queuePath).Jobs.First().Title == "4", "priority persists");
            BrowserReply first = PollAssistance(client);
            Smoke.Assert(first.tasks.Length == 3 && first.tasks[0].url.EndsWith("/4"), "configured slots follow queue order");
            ReleaseAssist(jobs[0]);
            jobs[0].State = State.Complete;
            Smoke.Assert(PollAssistance(client).tasks.Any(task => task.url.EndsWith("/2")), "next waiting item receives released slot");
        }
    }
}
