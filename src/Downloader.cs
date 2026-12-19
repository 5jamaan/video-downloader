using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace VideoIndirici
{
    internal enum MediaFormat { Original, Mp4, Mp3 }

    internal sealed class DownloadOptions
    {
        public string Folder;
        public string Cookies;
        public MediaFormat Format;
        public int MaxHeight;
        public bool Playlist;
        public string FileName;
    }

    internal sealed class DownloadUpdate
    {
        public int? Percent;
        public string Line;
        public string Status;
        public string Speed;
        public string Eta;
    }

    internal sealed class DownloadResult
    {
        public int ExitCode;
        public bool Cancelled;
        public bool AuthenticationRequired;
        public bool BrowserMayHelp;
        public bool UsedArchive;
        public readonly List<string> Files = new List<string>();
    }

    internal sealed class Tools
    {
        public readonly string Engine = Find("yt-dlp.exe");
        public readonly string FFmpeg = FindFFmpeg();
        public readonly string Deno = Find("deno.exe");
        public readonly string Node = Find("node.exe");
        public readonly string EngineVersion;

        public Tools()
        {
            if (Engine == null)
                return;
            using (var process = Process.Start(Downloader.StartInfo(Engine, new[] { "--ignore-config", "--version" })))
            {
                if (!process.WaitForExit(12000))
                {
                    Downloader.StopProcess(process);
                    throw new IOException(Ui.T("yt-dlp did not respond."));
                }
                if (process.ExitCode != 0)
                    throw new IOException(Ui.T("Could not start yt-dlp."));
                EngineVersion = process.StandardOutput.ReadToEnd().Trim();
            }
        }

        public bool HasFFmpeg
        {
            get { return FFmpeg != null && File.Exists(Path.Combine(Path.GetDirectoryName(FFmpeg), "ffprobe.exe")); }
        }

        public bool SupportsJavaScript
        {
            get
            {
                DateTime date;
                string version = EngineVersion ?? "";
                return version.Length >= 10 &&
                    DateTime.TryParseExact(version.Substring(0, 10), "yyyy.MM.dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out date) && date >= new DateTime(2025, 11, 12);
            }
        }

        internal static string FindFFmpeg()
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ffmpeg-versions");
            try
            {
                if (Directory.Exists(directory))
                {
                    string selected = Directory.EnumerateDirectories(directory)
                        .Select(path => new { Path = path, Version = ToolUpdater.ParseVersion(Path.GetFileName(path)) })
                        .Where(item => item.Version != null && File.Exists(Path.Combine(item.Path, "ffmpeg.exe")) &&
                            File.Exists(Path.Combine(item.Path, "ffprobe.exe")))
                        .OrderByDescending(item => item.Version).Select(item => item.Path).FirstOrDefault();
                    if (selected != null)
                        return Path.Combine(selected, "ffmpeg.exe");
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Find("ffmpeg.exe");
        }

        internal static string Find(string executable)
        {
            string app = AppDomain.CurrentDomain.BaseDirectory;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new List<string> {
                Path.Combine(app, "tools"),
                app,
                Path.Combine(local, "Microsoft", "WinGet", "Links")
            };
            candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            foreach (string entry in candidates)
            {
                string directory = entry.Trim().Trim('"');
                if (directory.Length < 3 || directory[1] != ':' && !directory.StartsWith(@"\\", StringComparison.Ordinal))
                    continue;
                string path = Path.Combine(directory, executable);
                if (File.Exists(path))
                    return path;
            }
            return null;
        }
    }

    internal static partial class Downloader
    {
        private const string ProgressPrefix = "VIDEOINDIRICI_PROGRESS:";
        private const string FilePrefix = "VIDEOINDIRICI_FILE:";

        private sealed class ReadyOutput
        {
            public string filepath { get; set; }
            public string title { get; set; }
            public string extractor_key { get; set; }
            public string playlist_id { get; set; }
            public int? playlist_index { get; set; }
            public string id { get; set; }
        }

        public static string WorkKey(string address, DownloadOptions options)
        {
            string key = String.Join("\n", address, options.Format.ToString(),
                options.MaxHeight.ToString(CultureInfo.InvariantCulture), options.Playlist.ToString());
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 10).Replace("-", "");
        }

        public static DownloadResult Run(Tools tools, IList<BrowserSource> sources, DownloadOptions options,
            string workFolder, string browserCookies, string suggestedTitle, CancellationToken cancellation,
            IProgress<DownloadUpdate> progress)
        {
            try
            {
                DownloadResult result = null;
                foreach (BrowserSource source in sources)
                {
                    if (result != null)
                    {
                        progress.Report(new DownloadUpdate {
                            Status = Ui.T("Trying another source"),
                            Line = Ui.T("Trying another video source · ") + new Uri(source.url).Host
                        });
                    }
                    result = RunSource(tools, source, options, workFolder, browserCookies, suggestedTitle, cancellation, progress);
                    if (result.Cancelled || result.Files.Count > 0 || result.AuthenticationRequired ||
                        result.UsedArchive && result.ExitCode == 0)
                        return result;
                }
                return result ?? new DownloadResult { ExitCode = 1 };
            }
            finally
            {
                // Keep unfinished downloads available for a retry.
                try { Directory.Delete(workFolder, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static DownloadResult RunSource(Tools tools, BrowserSource source, DownloadOptions options,
            string workFolder, string browserCookies, string suggestedTitle,
            CancellationToken cancellation, IProgress<DownloadUpdate> progress)
        {
            string url = source.url;
            if (tools.Engine == null)
                throw new InvalidOperationException(Ui.T("yt-dlp was not found."));
            if (!BrowserProtocol.IsWebUrl(url))
                throw new ArgumentException(Ui.T("Enter an HTTP or HTTPS link."));
            if (options.Format != MediaFormat.Original && !tools.HasFFmpeg)
                throw new InvalidOperationException(Ui.T("This format requires FFmpeg and ffprobe."));

            var result = new DownloadResult();
            if (cancellation.IsCancellationRequested)
            {
                result.Cancelled = true;
                return result;
            }
            Directory.CreateDirectory(workFolder);
            string cookieCopy = null;
            string archive = Path.Combine(workFolder, "tamamlananlar.txt");
            string engineArchive = Path.Combine(workFolder, "motor-listesi.tmp");
            var readyFiles = new Dictionary<string, ReadyOutput>(StringComparer.OrdinalIgnoreCase);
            try
            {
                result.UsedArchive = File.Exists(archive);
                if (result.UsedArchive)
                    File.Copy(archive, engineArchive, true);
                else
                    File.Delete(engineArchive);
                cookieCopy = CreateCookieCopy(options.Cookies, browserCookies);

                var args = Arguments(tools, source, options, workFolder, cookieCopy);
                args.InsertRange(args.Count - 2, new[] { "--download-archive", engineArchive });
                var json = new JavaScriptSerializer();
                using (var process = new Process { StartInfo = StartInfo(tools.Engine, args) })
                {
                    process.OutputDataReceived += (sender, e) =>
                    {
                        if (e.Data == null || e.Data.Length == 0)
                            return;
                        if (e.Data.StartsWith(FilePrefix, StringComparison.Ordinal))
                        {
                            try
                            {
                                ReadyOutput output = json.Deserialize<ReadyOutput>(e.Data.Substring(FilePrefix.Length));
                                string file = output == null ? null : VerifiedFile(output.filepath, workFolder);
                                if (file != null)
                                    readyFiles[file] = output;
                            }
                            catch (ArgumentException)
                            {
                                progress.Report(new DownloadUpdate { Line = e.Data });
                            }
                            return;
                        }
                        if (e.Data.StartsWith(ProgressPrefix, StringComparison.Ordinal))
                        {
                            double percent;
                            string[] fields = e.Data.Substring(ProgressPrefix.Length).Split('|');
                            string value = fields[0].Trim().TrimEnd('%');
                            var update = new DownloadUpdate {
                                Status = Ui.T("Downloading"),
                                Speed = fields.Length > 1 ? DisplayProgress(fields[1]) : null,
                                Eta = fields.Length > 2 ? DisplayProgress(fields[2]) : null
                            };
                            if (Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out percent))
                                update.Percent = (int)Math.Max(0, Math.Min(100, percent));
                            progress.Report(update);
                            return;
                        }
                        string status = e.Data.StartsWith("[Merger]", StringComparison.Ordinal) ||
                            e.Data.StartsWith("[ExtractAudio]", StringComparison.Ordinal) ||
                            e.Data.StartsWith("[VideoRemuxer]", StringComparison.Ordinal) ? Ui.T("Preparing file") : null;
                        progress.Report(new DownloadUpdate { Line = e.Data, Status = status });
                    };
                    process.ErrorDataReceived += (sender, e) =>
                    {
                        if (!String.IsNullOrEmpty(e.Data))
                        {
                            if (BrowserProtocol.IsYouTube(url) &&
                                (e.Data.IndexOf("not a bot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 e.Data.IndexOf("Sign in to confirm your age", StringComparison.OrdinalIgnoreCase) >= 0))
                                result.AuthenticationRequired = true;
                            if (Regex.IsMatch(e.Data,
                                @"unsupported url|no video (?:could be )?found|no video formats found|no downloadable (?:video|formats)|unable to extract",
                                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                                !Regex.IsMatch(e.Data, @"\bDRM\b|encrypted|paid|subscription|private|sign.in",
                                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                                result.BrowserMayHelp = true;
                            progress.Report(new DownloadUpdate { Line = e.Data });
                        }
                    };
                    process.Start();
                    using (ProcessTree tree = ProcessTree.Attach(process))
                    {
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        using (cancellation.Register(() =>
                            {
                                if (tree == null || !tree.Terminate())
                                    StopProcess(process);
                            }))
                            process.WaitForExit();
                    }
                    result.ExitCode = process.ExitCode;
                    result.Cancelled = cancellation.IsCancellationRequested;
                }
                foreach (var file in readyFiles)
                {
                    try
                    {
                        string title = OutputTitle(file.Value, readyFiles.Count == 1 && !options.Playlist ? suggestedTitle : null);
                        if (!String.IsNullOrWhiteSpace(options.FileName))
                        {
                            string index = file.Value.playlist_index.HasValue ?
                                file.Value.playlist_index.Value.ToString(CultureInfo.InvariantCulture) + " - " : "";
                            title = String.IsNullOrEmpty(file.Value.playlist_id) && !file.Value.playlist_index.HasValue && readyFiles.Count == 1 ?
                                SafeFileName(options.FileName) :
                                SafeFileName(options.FileName + " - " + index + title);
                        }
                        string saved = Publish(file.Key, options.Folder, title);
                        result.Files.Add(saved);
                        progress.Report(new DownloadUpdate { Line = Ui.T("Saved · ") + saved });
                        if ((options.Playlist || !String.IsNullOrEmpty(file.Value.playlist_id)) &&
                            !String.IsNullOrEmpty(file.Value.extractor_key) && !String.IsNullOrEmpty(file.Value.id) &&
                            !file.Value.id.Contains("\n") && !file.Value.id.Contains("\r"))
                            File.AppendAllText(archive, file.Value.extractor_key.ToLowerInvariant() + " " + file.Value.id + "\n");
                    }
                    catch (IOException ex)
                    {
                        result.ExitCode = 1;
                        progress.Report(new DownloadUpdate { Line = Ui.T("Could not move file to destination · ") + ex.Message });
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        result.ExitCode = 1;
                        progress.Report(new DownloadUpdate { Line = Ui.T("Could not move file to destination · ") + ex.Message });
                    }
                }
                if (!result.Cancelled && result.ExitCode == 0)
                    DeleteTemporary(archive);
                return result;
            }
            finally
            {
                DeleteTemporary(engineArchive);
                if (cookieCopy != null)
                    DeleteTemporary(cookieCopy);
            }
        }

        private static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string OutputTitle(ReadyOutput output, string suggestion)
        {
            string videoTitle = output.title;
            bool generic = String.IsNullOrEmpty(output.extractor_key) ||
                output.extractor_key.Equals("Generic", StringComparison.OrdinalIgnoreCase);
            if (generic && String.IsNullOrEmpty(output.playlist_id) && !String.IsNullOrWhiteSpace(suggestion))
                videoTitle = suggestion;
            if (String.IsNullOrWhiteSpace(videoTitle) || generic && Regex.IsMatch(videoTitle,
                @"^(?:[a-f0-9]{12,}|[0-9]+|(?=[A-Za-z0-9_-]{8,}$)(?=.*[a-zA-Z])(?=.*[0-9])\S+|video|master|index|stream|download)$",
                RegexOptions.IgnoreCase))
                videoTitle = "Video";
            return SafeFileName(videoTitle);
        }

        internal static string SafeFileName(string videoTitle)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var text = new StringBuilder(videoTitle.Length);
            foreach (char character in videoTitle)
                text.Append(Array.IndexOf(invalid, character) >= 0 ? ' ' : character);
            string title = Regex.Replace(text.ToString(), @"\s+", " ").Trim(' ', '.');
            if (title.Length > 120)
                title = title.Substring(0, Char.IsHighSurrogate(title[119]) ? 119 : 120).TrimEnd(' ', '.');
            if (Regex.IsMatch(title, @"^(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase))
                title = "Video - " + title;
            return String.IsNullOrEmpty(title) ? "Video" : title;
        }

        private static string Publish(string file, string folder, string name)
        {
            string extension = Path.GetExtension(file);
            if (name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                name = SafeFileName(name.Substring(0, name.Length - extension.Length));
            string destination = Path.Combine(folder, name + extension);
            for (int suffix = 2; ; suffix++)
            {
                try
                {
                    File.Move(file, destination);
                    return destination;
                }
                catch (IOException)
                {
                    if (!File.Exists(destination) && !Directory.Exists(destination))
                        throw;
                    destination = Path.Combine(folder, name + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")" + extension);
                }
            }
        }

        private static string DisplayProgress(string field)
        {
            string value = field.Trim();
            return Char.IsDigit(value.FirstOrDefault()) ? value : null;
        }

        private static string VerifiedFile(string path, string folder)
        {
            if (String.IsNullOrWhiteSpace(path))
                return null;
            string full = Path.GetFullPath(path);
            string parent = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
        }

        private static List<string> Arguments(Tools tools, BrowserSource source, DownloadOptions options, string workFolder, string cookies)
        {
            string output = "%(title).125B [%(id).40B]";
            // Separate variants so yt-dlp never converts an existing file from another job.
            if (options.Format != MediaFormat.Original)
                output += options.Format == MediaFormat.Mp3 ? " - MP3" : " - MP4";
            if (options.MaxHeight > 0 && options.Format != MediaFormat.Mp3)
                output += " - " + options.MaxHeight.ToString(CultureInfo.InvariantCulture) + "p";
            var args = new List<string> {
                "--ignore-config", "--encoding", "utf-8", "--no-colors",
                "--newline", "--progress", "--progress-delta", "0.25",
                "--progress-template", "download:" + ProgressPrefix + "%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                "--print", "after_move:" + FilePrefix + "%(.{filepath,title,extractor_key,playlist_id,id,playlist_index})j",
                "--no-simulate", "--windows-filenames", "--continue", "--no-overwrites", "--no-post-overwrites",
                "--socket-timeout", "20", "--abort-on-unavailable-fragments",
                "--paths", workFolder,
                "--output", output + ".%(ext)s"
            };
            AddSourceArguments(args, tools, source, options, cookies);
            return args;
        }

        private static void AddSourceArguments(List<string> args, Tools tools, BrowserSource source, DownloadOptions options, string cookies)
        {
            if (tools.SupportsJavaScript)
                args.Add("--no-plugin-dirs");
            args.Add(options.Playlist ? "--yes-playlist" : "--no-playlist");
            if (cookies != null)
                args.AddRange(new[] { "--cookies", cookies });
            if (source.referer != null)
                args.AddRange(new[] { "--referer", source.referer });
            if (tools.HasFFmpeg)
                args.AddRange(new[] { "--ffmpeg-location", tools.FFmpeg });
            if (tools.SupportsJavaScript && tools.Deno != null)
                args.AddRange(new[] { "--js-runtimes", "deno:" + tools.Deno });
            if (tools.SupportsJavaScript && tools.Node != null)
                args.AddRange(new[] { "--js-runtimes", "node:" + tools.Node });

            string limit = options.MaxHeight > 0
                ? "[height<=?" + options.MaxHeight.ToString(CultureInfo.InvariantCulture) + "]" : "";
            switch (options.Format)
            {
                case MediaFormat.Mp3:
                    args.AddRange(new[] { "-f", "bestaudio/best", "--extract-audio", "--audio-format", "mp3", "--audio-quality", "0" });
                    break;
                case MediaFormat.Mp4:
                    args.AddRange(new[] {
                        "-f", "bv*[ext=mp4]" + limit + "+ba[ext=m4a]/b[ext=mp4]" + limit +
                            "/bv*" + limit + "+ba/b" + limit + "/bv[ext=mp4]" + limit + "/bv" + limit,
                        "--merge-output-format", "mp4", "--remux-video", "mp4"
                    });
                    break;
                default:
                    args.AddRange(new[] { "-f", (tools.HasFFmpeg ? "bv*" + limit + "+ba/" : "") + "b" + limit + "/bv" + limit });
                    break;
            }
            args.Add("--");
            args.Add(source.url);
        }

        public static ProcessStartInfo StartInfo(string executable, IEnumerable<string> arguments)
        {
            var quoted = new List<string>();
            foreach (string argument in arguments)
                quoted.Add(Quote(argument));
            return new ProcessStartInfo {
                FileName = executable, Arguments = String.Join(" ", quoted),
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
        }

        internal static string Quote(string argument)
        {
            // Windows counts backslashes before a quote, including the closing quote.
            var result = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }
                result.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes);
                result.Append(character);
                backslashes = 0;
            }
            return result.Append('\\', backslashes * 2).Append('"').ToString();
        }

        internal static void StopProcess(Process process)
        {
            try
            {
                if (process.HasExited)
                    return;
                string taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                using (var killer = Process.Start(StartInfo(taskkill, new[] {
                    "/PID", process.Id.ToString(CultureInfo.InvariantCulture), "/T", "/F"
                })))
                {
                    killer.WaitForExit(3000);
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
        }
    }

    internal sealed class ProcessTree : IDisposable
    {
        private readonly SafeFileHandle handle;

        private ProcessTree(SafeFileHandle handle)
        {
            this.handle = handle;
        }

        public static ProcessTree Attach(Process process)
        {
            SafeFileHandle job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid)
            {
                job.Dispose();
                return null;
            }
            var limits = new ExtendedLimitInformation {
                Basic = new BasicLimitInformation { Flags = 0x2000 }  // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            };
            if (SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(ExtendedLimitInformation))) &&
                AssignProcessToJobObject(job, process.Handle))
                return new ProcessTree(job);
            job.Dispose();
            return null;
        }

        public bool Terminate()
        {
            return TerminateJobObject(handle, 1);
        }

        public void Dispose()
        {
            handle.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimitInformation
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimitInformation
        {
            public BasicLimitInformation Basic;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int type,
            ref ExtendedLimitInformation info, uint length);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    }
}
