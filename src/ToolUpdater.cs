using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal sealed class ToolUpdateEntry
    {
        public readonly string Name;
        public readonly string Before;
        public readonly string After;
        public readonly bool Failed;

        public ToolUpdateEntry(string name, string before, string after, bool failed)
        {
            Name = name;
            Before = before;
            After = after;
            Failed = failed;
        }

        public bool Updated { get { return After != null && Before != After; } }

        public string Status
        {
            get
            {
                if (Failed) return Ui.T("Check incomplete");
                if (Updated) return Before == null ? Ui.T("Installed") : Ui.T("Updated");
                return After == null ? Ui.T("Version could not be verified") : Ui.T("Up to date");
            }
        }
    }

    internal sealed class ToolUpdater
    {
        private const string Gyan = "https://www.gyan.dev/ffmpeg/builds/";
        private const string NodeDist = "https://nodejs.org/dist/";
        private static readonly Regex VersionPattern = new Regex(@"\b(?:v|n)?(\d+(?:\.\d+){1,3})\b");
        private readonly string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");
        private readonly CancellationToken cancellation;
        private readonly string architecture = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
            Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "").ToUpperInvariant();

        private sealed class Release
        {
            public string tag_name { get; set; }
            public Asset[] assets { get; set; }
        }

        private sealed class Asset
        {
            public string name { get; set; }
            public string digest { get; set; }
            public string browser_download_url { get; set; }
        }

        private sealed class NodeRelease
        {
            public string version { get; set; }
            public string[] files { get; set; }
        }

        public ToolUpdater(CancellationToken cancellation)
        {
            this.cancellation = cancellation;
        }

        public List<ToolUpdateEntry> Check(IProgress<string> progress)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var report = new List<ToolUpdateEntry>();
            CheckTool("yt-dlp", () => Tools.Find("yt-dlp.exe"), "--version", UpdateYtDlp, progress, report);
            CheckTool("FFmpeg", Tools.FindFFmpeg, "-version", UpdateFFmpeg, progress, report, true);
            if (Tools.Find("deno.exe") != null)
                CheckTool("Deno", () => Tools.Find("deno.exe"), "--version", UpdateDeno, progress, report);
            if (Tools.Find("node.exe") != null)
                CheckTool("Node.js", () => Tools.Find("node.exe"), "--version", UpdateNode, progress, report);
            return report;
        }

        private void CheckTool(string name, Func<string> locate, string argument, Func<Version, bool> check,
            IProgress<string> progress, List<ToolUpdateEntry> report, bool withProbe = false)
        {
            cancellation.ThrowIfCancellationRequested();
            progress.Report(name + Ui.T(" update check in progress…"));
            string before = null, after = null, probeBefore = null, probeAfter = null;
            bool failed = false;
            try
            {
                string path = locate();
                before = after = ReadVersion(path, argument);
                if (withProbe)
                    probeBefore = probeAfter = ReadVersion(ProbePath(path), argument);
                if (check(ParseVersion(before)))
                {
                    path = locate();
                    after = ReadVersion(path, argument);
                    if (withProbe)
                        probeAfter = ReadVersion(ProbePath(path), argument);
                }
            }
            catch (Exception ex)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!(ex is WebException || ex is IOException || ex is UnauthorizedAccessException ||
                    ex is ArgumentException || ex is InvalidOperationException || ex is InvalidDataException ||
                    ex is System.ComponentModel.Win32Exception))
                    throw;
                failed = true;
                Trace.WriteLine(name + " update: " + ex.Message);
            }
            report.Add(new ToolUpdateEntry(name, before, after, failed));
            if (withProbe)
                report.Add(new ToolUpdateEntry("ffprobe", probeBefore, probeAfter, failed));
        }

        private static string ProbePath(string ffmpeg)
        {
            return ffmpeg == null ? null : Path.Combine(Path.GetDirectoryName(ffmpeg), "ffprobe.exe");
        }

        private bool UpdateYtDlp(Version current)
        {
            string asset = architecture == "ARM64" ? "yt-dlp_arm64.exe" :
                architecture == "X86" ? "yt-dlp_x86.exe" : "yt-dlp.exe";
            return UpdateGitHub("yt-dlp/yt-dlp", asset, "yt-dlp.exe", current, false);
        }

        private bool UpdateDeno(Version current)
        {
            if (architecture == "X86")
                return false;
            string platform = architecture == "ARM64" ? "aarch64" : "x86_64";
            return UpdateGitHub("denoland/deno", "deno-" + platform + "-pc-windows-msvc.zip",
                "deno.exe", current, true);
        }

        private bool UpdateGitHub(string repository, string assetName, string executable, Version current, bool archive)
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            Release release = json.Deserialize<Release>(DownloadText("https://api.github.com/repos/" + repository + "/releases/latest"));
            Version available = release == null ? null : ParseVersion(release.tag_name);
            if (available == null)
                throw new InvalidDataException(Ui.T("Could not verify the release version."));
            if (current != null && current.CompareTo(available) >= 0)
                return false;
            Asset asset = (release.assets ?? new Asset[0]).FirstOrDefault(item => item.name == assetName);
            if (asset == null || !Regex.IsMatch(asset.digest ?? "", @"^sha256:[a-f0-9]{64}$", RegexOptions.IgnoreCase) ||
                asset.browser_download_url != "https://github.com/" + repository + "/releases/download/" + release.tag_name + "/" + assetName)
                throw new InvalidDataException(Ui.T("The release asset or its SHA-256 digest was not found."));
            Install(asset.browser_download_url, asset.digest.Substring(7), executable, archive);
            return true;
        }

        private bool UpdateFFmpeg(Version current)
        {
            if (architecture == "X86")
                return false;
            Version available = ParseVersion(DownloadText(Gyan + "release-version"));
            if (available == null)
                throw new InvalidDataException(Ui.T("The FFmpeg release version could not be determined."));
            string currentPath = Tools.FindFFmpeg();
            if (current != null && current.CompareTo(available) >= 0 &&
                File.Exists(ProbePath(currentPath)))
                return false;
            string archive = "ffmpeg-" + available + "-essentials_build.zip";
            string publisherUrl = Gyan + "packages/" + archive;
            string mirrorUrl = "https://github.com/GyanD/codexffmpeg/releases/download/" + available + "/" + archive;
            string managed = Path.Combine(folder, "ffmpeg-versions");
            string destination = Path.Combine(managed, available.ToString());
            if (Directory.Exists(destination))
                throw new IOException(Ui.T("The FFmpeg version directory is incomplete."));
            WithStage((stage, payload) =>
            {
                string hash = ReadChecksum(DownloadText(publisherUrl + ".sha256"));
                try
                {
                    DownloadVerified(mirrorUrl, hash, payload);
                }
                catch (Exception ex)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!(ex is WebException || ex is IOException))
                        throw;
                    DownloadVerified(publisherUrl, hash, payload);
                }
                Directory.CreateDirectory(managed);
                string binaries = Path.Combine(stage, "bin");
                Directory.CreateDirectory(binaries);
                Extract(payload, "ffmpeg.exe", Path.Combine(binaries, "ffmpeg.exe"));
                Extract(payload, "ffprobe.exe", Path.Combine(binaries, "ffprobe.exe"));
                cancellation.ThrowIfCancellationRequested();
                Directory.Move(binaries, destination);
            });
            return true;
        }

        private bool UpdateNode(Version current)
        {
            if (current == null)
                return false;
            string platform = architecture == "ARM64" ? "arm64" : architecture == "X86" ? "x86" : "x64";
            string target = "win-" + platform + "-zip";
            var json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            var releases = json.Deserialize<NodeRelease[]>(DownloadText(NodeDist + "index.json"));
            if (releases == null)
                throw new InvalidDataException(Ui.T("Could not read the Node.js release list."));
            var release = releases
                .FirstOrDefault(item => ParseVersion(item.version) != null &&
                    ParseVersion(item.version).Major == current.Major && (item.files ?? new string[0]).Contains(target));
            if (release == null || ParseVersion(release.version).CompareTo(current) <= 0 ||
                !Regex.IsMatch(release.version, @"^v\d+\.\d+\.\d+$"))
                return false;
            string archive = "node-" + release.version + "-win-" + platform + ".zip";
            string url = NodeDist + release.version + "/";
            string checksum = DownloadText(url + "SHASUMS256.txt").Split('\n').SingleOrDefault(
                line => line.TrimEnd().EndsWith("  " + archive, StringComparison.Ordinal));
            Install(url + archive, ReadChecksum(checksum), "node.exe", true);
            return true;
        }

        private void Install(string url, string hash, string executable, bool archive)
        {
            WithStage((stage, payload) =>
            {
                DownloadVerified(url, hash, payload);
                string incoming = payload;
                if (archive)
                {
                    incoming = Path.Combine(stage, executable);
                    Extract(payload, executable, incoming);
                }
                cancellation.ThrowIfCancellationRequested();
                string destination = Path.Combine(folder, executable);
                if (File.Exists(destination))
                    File.Replace(incoming, destination, null);
                else
                    File.Move(incoming, destination);
            });
        }

        private void WithStage(Action<string, string> action)
        {
            string stage = Path.Combine(folder, ".update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try { action(stage, Path.Combine(stage, "payload")); }
            finally
            {
                try { Directory.Delete(stage, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Extract(string archive, string name, string destination)
        {
            using (var file = File.OpenRead(archive))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                ZipArchiveEntry entry = zip.Entries.SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    throw new InvalidDataException(name + Ui.T(" was not found in the archive."));
                using (Stream content = entry.Open())
                using (Stream output = File.Create(destination))
                    content.CopyTo(output);
            }
        }

        private void DownloadVerified(string url, string expected, string path)
        {
            Fetch(url, TimeSpan.FromMinutes(6), input =>
            {
                using (var file = File.Create(path))
                    input.CopyTo(file);
                return true;
            });
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                if (!String.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Ui.T("SHA-256 verification failed for the downloaded tool."));
        }

        private string DownloadText(string url)
        {
            return Fetch(url, TimeSpan.FromSeconds(10), input =>
            {
                using (var reader = new StreamReader(input))
                    return reader.ReadToEnd();
            });
        }

        private T Fetch<T>(string url, TimeSpan limit, Func<Stream, T> read)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "VideoIndirici-Windows";
            request.Timeout = (int)limit.TotalMilliseconds;
            request.ReadWriteTimeout = (int)Math.Min(limit.TotalMilliseconds, TimeSpan.FromMinutes(1).TotalMilliseconds);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(limit);
                using (WebResponse response = request.GetResponse())
                using (Stream input = response.GetResponseStream())
                    return read(input);
            }
        }

        private static string ReadChecksum(string text)
        {
            Match match = Regex.Match(text ?? "", @"^\s*([a-fA-F0-9]{64})\b");
            if (!match.Success)
                throw new InvalidDataException(Ui.T("The SHA-256 record was not found."));
            return match.Groups[1].Value;
        }

        internal static Version ParseVersion(string line)
        {
            Match match = VersionPattern.Match(line ?? "");
            Version version;
            return match.Success && Version.TryParse(match.Groups[1].Value, out version) ? version : null;
        }

        private static string ReadVersion(string path, string argument)
        {
            if (path == null || !File.Exists(path))
                return null;
            using (var process = Process.Start(Downloader.StartInfo(path, new[] { argument })))
            {
                process.BeginErrorReadLine();
                if (!process.WaitForExit(10000))
                {
                    Downloader.StopProcess(process);
                    return null;
                }
                if (process.ExitCode != 0)
                    return null;
                Match match = VersionPattern.Match(process.StandardOutput.ReadLine() ?? "");
                return match.Success ? match.Groups[1].Value : null;
            }
        }
    }
}
