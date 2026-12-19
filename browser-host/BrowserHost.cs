using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VideoIndirici
{
    internal static class BrowserHost
    {
        private static bool launchedByFirefox;

        private static void Main(string[] args)
        {
            launchedByFirefox = Array.IndexOf(args, BrowserProtocol.FirefoxExtensionId) >= 0;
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
            if (launchedByFirefox)
                StartFromFirefox(app, directory);
            else
                using (Process.Start(new ProcessStartInfo {
                    FileName = app, Arguments = "--browser-start", WorkingDirectory = directory, UseShellExecute = false
                })) { }
            return BrowserProtocol.Send(request, 7000) ??
                BrowserReply.Error(Ui.T("Video Downloader did not open. Open the app and try again."));
        }

        private static void StartFromFirefox(string app, string directory)
        {
            // Firefox ends its native host's job when the message connection closes.
            const uint createBreakawayFromJob = 0x01000000;
            var arguments = new StringBuilder("\"" + app + "\" --browser-start");
            var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
            ProcessInformation process;
            if (!CreateProcess(app, arguments, IntPtr.Zero, IntPtr.Zero, false, createBreakawayFromJob,
                IntPtr.Zero, directory, ref startup, out process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public short ShowWindow, ReservedSize;
            public IntPtr ReservedData, StdInput, StdOutput, StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string app, StringBuilder arguments, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
            ref StartupInfo startup, out ProcessInformation process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
