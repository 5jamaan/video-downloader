using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal sealed class DownloadPreview
    {
        public string Title;
        public long? Bytes;
        public bool Estimated;
        public List<string> Entries;
    }

    internal static partial class Downloader
    {
        public static string SuggestedName(string address, string hint)
        {
            if (!String.IsNullOrWhiteSpace(hint))
                return SafeFileName(hint);
            var uri = new Uri(address);
            string segment = Uri.UnescapeDataString(uri.Segments[uri.Segments.Length - 1].Trim('/'));
            if (IsDirectMedia(uri))
                segment = Path.GetFileNameWithoutExtension(SafeFileName(segment));
            segment = segment.Replace('-', ' ').Replace('_', ' ');
            return segment.Length < 3 || segment == "watch" || segment == "playlist" ? "Video" : SafeFileName(segment);
        }

        public static DownloadPreview Preview(Tools tools, IList<BrowserSource> sources, DownloadOptions options,
            string browserCookies, string hint, CancellationToken cancellation)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(25));
                string cookieCopy = null;
                try
                {
                    foreach (BrowserSource source in sources)
                    {
                        if (deadline.IsCancellationRequested)
                            break;
                        var uri = new Uri(source.url);
                        if (IsDirectMedia(uri) && String.IsNullOrEmpty(browserCookies) && String.IsNullOrEmpty(options.Cookies))
                        {
                            DownloadPreview direct = DirectPreview(source, options, hint, deadline.Token);
                            if (direct != null)
                                return direct;
                        }
                        if (tools == null || tools.Engine == null)
                            continue;
                        if (cookieCopy == null)
                            cookieCopy = CreateCookieCopy(options.Cookies, browserCookies);
                        var args = new List<string> {
                            "--ignore-config", "--encoding", "utf-8", "--no-colors", "--simulate", "--dump-single-json",
                            "--flat-playlist", "--no-cache-dir", "--socket-timeout", "8", "--retries", "0"
                        };
                        AddSourceArguments(args, tools, source, options, cookieCopy);
                        string output = ReadPreview(tools.Engine, args, deadline.Token);
                        if (String.IsNullOrWhiteSpace(output))
                            continue;
                        var json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
                        var data = json.DeserializeObject(output) as IDictionary<string, object>;
                        if (data != null)
                            return ReadMetadata(data, options, hint);
                    }
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                        ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception))
                        throw;
                }
                finally
                {
                    if (cookieCopy != null)
                        DeleteTemporary(cookieCopy);
                }
                return null;
            }
        }

        private static string CreateCookieCopy(string localCookies, string browserCookies)
        {
            if (String.IsNullOrEmpty(browserCookies) && String.IsNullOrEmpty(localCookies))
                return null;
            string path = Path.Combine(Path.GetTempPath(), "VideoIndirici-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                if (String.IsNullOrEmpty(browserCookies))
                    File.Copy(localCookies, path, false);
                else
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
                        writer.Write(browserCookies);
                return path;
            }
            catch
            {
                DeleteTemporary(path);
                throw;
            }
        }

        private static bool IsDirectMedia(Uri uri)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                @"\.(?:mp4|webm|m4v|mov|ogv|avi|mkv|mp3|m4a|wav|ogg)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static DownloadPreview DirectPreview(BrowserSource source, DownloadOptions options, string hint,
            CancellationToken cancellation)
        {
            var request = (HttpWebRequest)WebRequest.Create(source.url);
            request.Method = "HEAD";
            request.Timeout = 5000;
            request.Referer = source.referer;
            try
            {
                using (cancellation.Register(request.Abort))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                        return null;
                    string name = SuggestedName(source.url, hint);
                    return new DownloadPreview {
                        Title = name, Bytes = response.ContentLength > 0 && options.Format != MediaFormat.Mp3 ?
                            (long?)response.ContentLength : null,
                        Estimated = options.Format != MediaFormat.Original
                    };
                }
            }
            catch (WebException) { return null; }
        }

        private static string ReadPreview(string executable, List<string> args, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
                return null;
            using (var process = new Process { StartInfo = StartInfo(executable, args) })
            {
                process.Start();
                using (ProcessTree tree = ProcessTree.Attach(process))
                using (cancellation.Register(() => { if (tree == null || !tree.Terminate()) StopProcess(process); }))
                {
                    process.BeginErrorReadLine();
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    return cancellation.IsCancellationRequested ? null : output;
                }
            }
        }

        private static DownloadPreview ReadMetadata(IDictionary<string, object> data, DownloadOptions options, string hint)
        {
            var result = new DownloadPreview();
            var entries = Field(data, "entries") as IList;
            string title = Text(data, "title");
            if (entries != null)
            {
                result.Title = SafeFileName(title ?? hint ?? Ui.T("Playlist"));
                result.Entries = new List<string>();
                long? total = 0;
                ReadEntries(entries, result, ref total);
                if (options.Format != MediaFormat.Mp3 && result.Entries.Count > 0)
                    result.Bytes = total;
            }
            else
            {
                result.Title = OutputTitle(new ReadyOutput { title = title, extractor_key = Text(data, "extractor_key") }, hint);
                if (options.Format != MediaFormat.Mp3)
                    result.Bytes = ReadSize(data, ref result.Estimated);
            }
            if (options.Format != MediaFormat.Original)
                result.Estimated = true;
            return result;
        }

        private static void ReadEntries(IList entries, DownloadPreview result, ref long? total)
        {
            foreach (object value in entries)
            {
                var entry = value as IDictionary<string, object>;
                if (entry == null)
                {
                    result.Entries.Add(Ui.T("Unavailable video"));
                    total = null;
                    continue;
                }
                var children = Field(entry, "entries") as IList;
                if (children != null)
                {
                    ReadEntries(children, result, ref total);
                    continue;
                }
                result.Entries.Add(Text(entry, "title") ?? Text(entry, "id") ?? Ui.T("Untitled video"));
                total += ReadSize(entry, ref result.Estimated);
            }
        }

        private static long? ReadSize(IDictionary<string, object> data, ref bool estimated)
        {
            var formats = Field(data, "requested_formats") as IList;
            if (formats != null && formats.Count > 0)
            {
                long? total = 0;
                foreach (object value in formats)
                {
                    var format = value as IDictionary<string, object>;
                    total += format == null ? null : ReadSize(format, ref estimated);
                }
                return total;
            }
            long? exact = PositiveNumber(Field(data, "filesize"));
            if (exact.HasValue)
                return exact;
            long? approximate = PositiveNumber(Field(data, "filesize_approx"));
            estimated |= approximate.HasValue;
            return approximate;
        }

        private static long? PositiveNumber(object value)
        {
            decimal number;
            return Decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out number) && number >= 1 && number <= Int64.MaxValue ? (long?)number : null;
        }

        private static object Field(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value : null;
        }

        private static string Text(IDictionary<string, object> data, string key)
        {
            string value = Field(data, key) as string;
            return String.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
