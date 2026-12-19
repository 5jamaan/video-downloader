using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace VideoIndirici
{
    internal sealed class BrowserRequest
    {
        public string url { get; set; }
        public string referer { get; set; }
        public string displayUrl { get; set; }
        public string title { get; set; }
        public string requestId { get; set; }
        public BrowserVideo[] items { get; set; }
        public BrowserSource[] alternatives { get; set; }
        public BrowserCookie[] sessionCookies { get; set; }
        public bool abyssRelay { get; set; }
        public bool activate { get; set; }
        public bool testConnection { get; set; }
        public string assist { get; set; }
        public string assistClient { get; set; }
        public string assistId { get; set; }
        public string assistIssue { get; set; }
    }

    internal sealed class BrowserVideo
    {
        public string url { get; set; }
        public string title { get; set; }
        public bool uncertain { get; set; }
    }

    internal sealed class BrowserSource
    {
        public string url { get; set; }
        public string referer { get; set; }
    }

    internal sealed class BrowserCookie
    {
        public string domain { get; set; }
        public string path { get; set; }
        public string name { get; set; }
        public string value { get; set; }
        public bool secure { get; set; }
        public bool hostOnly { get; set; }
        public bool httpOnly { get; set; }
        public long expires { get; set; }
    }

    internal sealed class BrowserReply
    {
        public bool ok { get; set; }
        public string message { get; set; }
        public string messageEn { get { return Ui.InLanguage(message, "en"); } }
        public string messageTr { get { return Ui.InLanguage(message, "tr"); } }
        public string status { get; set; }
        public BrowserAssistTask[] tasks { get; set; }

        public static BrowserReply Error(string message)
        {
            return new BrowserReply { status = "error", message = message };
        }
    }

    internal sealed class BrowserAssistTask
    {
        public string id { get; set; }
        public string url { get; set; }
        public int focus { get; set; }
        public bool serving { get; set; }
    }

    internal static class BrowserProtocol
    {
        internal const int MaxBatchItems = 100;
        internal const string FirefoxExtensionId = "video-downloader@5jamaan.github.io";
        private const int MaxFrameBytes = 256 * 1024;
        public static readonly string Name = PipeName();

        public static bool IsWebUrl(string text)
        {
            Uri url;
            return Uri.TryCreate(text, UriKind.Absolute, out url) && url.IsWellFormedOriginalString() &&
                (url.Scheme == "http" || url.Scheme == "https") && !String.IsNullOrEmpty(url.Host) && url.UserInfo.Length == 0;
        }

        public static bool IsYouTube(string text)
        {
            Uri url;
            return Uri.TryCreate(text, UriKind.Absolute, out url) && url.Scheme == "https" &&
                (IsYouTubeDomain(url.Host) || url.Host == "youtu.be");
        }

        public static bool IsAbyssPlayer(string text)
        {
            Uri url;
            return Uri.TryCreate(text, UriKind.Absolute, out url) && url.Scheme == "https" &&
                (url.Host == "abyssplayer.com" || url.Host.EndsWith(".abyssplayer.com", StringComparison.OrdinalIgnoreCase));
        }

        public static string VideoIdentity(string address, bool playlist)
        {
            var url = new Uri(address);
            string path = url.AbsolutePath.Trim('/');
            string[] segments = path.Split('/');
            if (IsYouTubeDomain(url.Host) || url.Host == "youtu.be" || url.Host == "youtube-nocookie.com" || url.Host == "www.youtube-nocookie.com")
            {
                string list = QueryParameter(url, "list");
                if ((playlist || path == "playlist") && list != null)
                    return "youtube-list:" + list;
                string id = url.Host == "youtu.be" ? segments[0] : QueryParameter(url, "v");
                if (id == null && segments.Length == 2 && (segments[0] == "shorts" || segments[0] == "embed" || segments[0] == "live"))
                    id = segments[1];
                if (id != null && Regex.IsMatch(id, @"^[A-Za-z0-9_-]{11}$"))
                    return "youtube:" + id;
            }
            if (IsAbyssPlayer(address) && Regex.IsMatch(path, @"^[A-Za-z0-9_-]+$"))
                return "abyss:" + path;
            if ((url.Host == "vimeo.com" || url.Host == "www.vimeo.com" || url.Host == "player.vimeo.com") &&
                ((segments.Length == 1 && Regex.IsMatch(segments[0], @"^[0-9]+$")) ||
                 (segments.Length == 2 && segments[0] == "video" && Regex.IsMatch(segments[1], @"^[0-9]+$"))))
                return "vimeo:" + segments[segments.Length - 1];
            return url.AbsoluteUri;
        }

        private static string QueryParameter(Uri uri, string name)
        {
            foreach (string part in uri.Query.TrimStart('?').Split('&'))
            {
                int equals = part.IndexOf('=');
                if (equals > 0 && part.Substring(0, equals) == name)
                    return Uri.UnescapeDataString(part.Substring(equals + 1));
            }
            return null;
        }

        public static List<BrowserSource> GetSources(BrowserRequest request)
        {
            var result = new List<BrowserSource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sources = new List<BrowserSource> { new BrowserSource { url = request.url, referer = request.referer } };
            if (request.alternatives != null && request.sessionCookies == null)
                sources.AddRange(request.alternatives);

            foreach (BrowserSource source in sources)
            {
                if (source == null || !IsWebUrl(source.url))
                    continue;
                var url = new Uri(source.url);
                if (url.UserInfo.Length != 0 || !seen.Add(url.AbsoluteUri))
                    continue;
                Uri referringPage;
                string referer = null;
                if (IsWebUrl(source.referer) && Uri.TryCreate(source.referer, UriKind.Absolute, out referringPage) &&
                    referringPage.UserInfo.Length == 0 && !(referringPage.Scheme == "https" && url.Scheme == "http"))
                {
                    string origin = referringPage.GetLeftPart(UriPartial.Authority);
                    referer = url.GetLeftPart(UriPartial.Authority) == origin ? origin + referringPage.AbsolutePath : origin + "/";
                }
                result.Add(new BrowserSource { url = url.AbsoluteUri, referer = referer });
                if (result.Count == 5)
                    break;
            }
            return result;
        }

        public static string YouTubeCookieFile(BrowserRequest request)
        {
            if (!IsYouTube(request.url) || request.sessionCookies == null)
                return null;
            var text = new StringBuilder("# Netscape HTTP Cookie File\r\n");
            int count = 0;
            foreach (BrowserCookie cookie in request.sessionCookies)
            {
                if (cookie == null || String.IsNullOrEmpty(cookie.domain) || String.IsNullOrEmpty(cookie.path) ||
                    !cookie.path.StartsWith("/", StringComparison.Ordinal) || String.IsNullOrEmpty(cookie.name) ||
                    !IsYouTubeDomain(cookie.domain.TrimStart('.')) || cookie.expires < 0 ||
                    IsInvalidCookieField(cookie.domain) || IsInvalidCookieField(cookie.path) ||
                    IsInvalidCookieField(cookie.name) || IsInvalidCookieField(cookie.value))
                    continue;
                string domain = cookie.domain.TrimStart('.');
                if (!cookie.hostOnly)
                    domain = "." + domain;
                if (cookie.httpOnly)
                    text.Append("#HttpOnly_");
                text.Append(domain).Append('\t').Append(cookie.hostOnly ? "FALSE" : "TRUE").Append('\t');
                text.Append(cookie.path).Append('\t').Append(cookie.secure ? "TRUE" : "FALSE").Append('\t');
                text.Append(cookie.expires == 0 ? "" : cookie.expires.ToString(CultureInfo.InvariantCulture)).Append('\t');
                text.Append(cookie.name).Append('\t').Append(cookie.value).Append("\r\n");
                count++;
            }
            return count == 0 ? null : text.ToString();
        }

        private static bool IsYouTubeDomain(string domain)
        {
            return domain.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                domain.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInvalidCookieField(string value)
        {
            return value == null || value.IndexOfAny(new[] { '\t', '\r', '\n', '\0' }) >= 0;
        }

        public static T Read<T>(Stream stream, int maxFrameBytes = MaxFrameBytes)
        {
            byte[] header = ReadBytes(stream, 4);
            int size = BitConverter.ToInt32(header, 0);
            if (size < 1 || size > maxFrameBytes)
                throw new InvalidDataException(Ui.T("Invalid browser message."));
            return new JavaScriptSerializer { RecursionLimit = 8, MaxJsonLength = maxFrameBytes }.Deserialize<T>(
                new UTF8Encoding(false, true).GetString(ReadBytes(stream, size)));
        }

        public static void Write<T>(Stream stream, T message)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(message));
            if (bytes.Length > MaxFrameBytes)
                throw new InvalidDataException(Ui.T("The browser message is too long."));
            byte[] size = BitConverter.GetBytes(bytes.Length);
            stream.Write(size, 0, size.Length);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        public static BrowserReply Send(BrowserRequest request, int connectTimeout)
        {
            using (var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                try { pipe.Connect(connectTimeout); }
                catch (TimeoutException) { return null; }
                Write(pipe, request);
                var response = System.Threading.Tasks.Task.Run(() => Read<BrowserReply>(pipe));
                if (!response.Wait(10000))
                    return BrowserReply.Error(Ui.T("The app timed out. Check the download queue."));
                return response.Result ?? BrowserReply.Error(Ui.T("The app did not respond."));
            }
        }

        private static byte[] ReadBytes(Stream stream, int size)
        {
            var data = new byte[size];
            int offset = 0;
            while (offset < size)
            {
                int received = stream.Read(data, offset, size - offset);
                if (received == 0)
                    throw new EndOfStreamException();
                offset += received;
            }
            return data;
        }

        private static string PipeName()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var process = Process.GetCurrentProcess())
            using (var sha = SHA256.Create())
            {
                string path = AppDomain.CurrentDomain.BaseDirectory.ToUpperInvariant();
                string scope = identity.User.Value + "|" + process.SessionId + "|" + path;
                string hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(scope)), 0, 16);
                return "VideoIndirici-" + hash.Replace("-", "");
            }
        }
    }
}
