using System;
using System.Diagnostics;
using System.IO;

namespace VideoIndirici
{
    internal static class BrowserHost
    {
        private static void Main()
        {
            BrowserReply reply;
            Stream input = Console.OpenStandardInput();
            Stream output = Console.OpenStandardOutput();
            try
            {
                BrowserRequest request = BrowserProtocol.Read<BrowserRequest>(input);
                if (request != null && request.assist == "poll")
                {
                    do
                    {
                        BrowserProtocol.Write(output, BrowserProtocol.Send(request, 180) ??
                            BrowserReply.Error(Ui.T("Video Downloader is closed.")));
                        request = BrowserProtocol.Read<BrowserRequest>(input);
                    }
                    while (request != null && request.assist == "poll");
                    return;
                }
                if (request != null && request.abyssRelay)
                {
                    Uri asset;
                    if (!request.activate && Uri.TryCreate(request.url, UriKind.Absolute, out asset) &&
                        AbyssRelay.IsSupported(asset, request.displayUrl))
                    {
                        AbyssRelay.Run(asset, request, input, output);
                        return;
                    }
                    BrowserProtocol.Write(output, BrowserReply.Error(Ui.T("No Abyss video or HLS URL was found.")));
                    return;
                }
                if (request != null && request.activate)
                    reply = SendToApplication(new BrowserRequest { activate = true });
                else if (request != null && request.testConnection)
                    reply = SendToApplication(new BrowserRequest { testConnection = true });
                else if (request != null && request.assist != null)
                    reply = BrowserProtocol.Send(request, 600) ?? BrowserReply.Error(Ui.T("Video Downloader is closed."));
                else if (request == null ||
                    (request.items == null ? !BrowserProtocol.IsWebUrl(request.url) ||
                        request.sessionCookies != null && !BrowserProtocol.IsYouTube(request.url) :
                        request.sessionCookies != null || request.items.Length == 0 || request.items.Length > BrowserProtocol.MaxBatchItems))
                    reply = BrowserReply.Error(Ui.T("Enter a valid video or page URL."));
                else
                    reply = SendToApplication(request);
            }
            catch (Exception)
            {
                reply = new BrowserReply { status = "transport", message = Ui.T("Could not connect to Video Downloader. Check the queue.") };
            }
            BrowserProtocol.Write(output, reply);
        }

        internal static BrowserReply SendToApplication(BrowserRequest request)
        {
            BrowserReply existing = BrowserProtocol.Send(request, 600);
            if (existing != null)
                return existing;

            string directory = AppDomain.CurrentDomain.BaseDirectory;
            string app = Path.Combine(directory, "VideoIndirici.exe");
            if (!File.Exists(app))
                return BrowserReply.Error(Ui.T("VideoIndirici.exe was not found. Run browser setup again."));
            using (Process.Start(new ProcessStartInfo {
                FileName = app, Arguments = "--browser-start", WorkingDirectory = directory, UseShellExecute = false
            })) { }
            return BrowserProtocol.Send(request, 7000) ??
                BrowserReply.Error(Ui.T("Video Downloader did not open. Open the app and try again."));
        }
    }
}
