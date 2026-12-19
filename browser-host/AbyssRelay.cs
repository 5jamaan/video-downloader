using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace VideoIndirici
{
    internal sealed class AbyssRelay
    {
        private sealed class BrowserMedia
        {
            public int status { get; set; }
            public string contentType { get; set; }
            public string contentRange { get; set; }
            public string data { get; set; }
        }

        private static readonly Regex AttributeUri = new Regex("URI=\"([^\"\r\n]+)\"", RegexOptions.CultureInvariant);
        private static readonly Regex ByteRange = new Regex(@"^bytes=([0-9]+)-([0-9]*)$", RegexOptions.CultureInvariant);
        private static readonly Regex ContentRange = new Regex(@"^bytes ([0-9]+)-([0-9]+)/([0-9]+|\*)$", RegexOptions.CultureInvariant);
        private static readonly Regex MediaType = new Regex(@"^[a-zA-Z0-9/.+_-]+$", RegexOptions.CultureInvariant);
        private readonly Uri first;
        private readonly Stream input;
        private readonly Stream output;
        private readonly string token = Guid.NewGuid().ToString("N");
        private readonly string slug;
        private string address;
        private long mediaLength;

        private AbyssRelay(Uri first, string slug, Stream input, Stream output)
        {
            this.first = first;
            this.slug = slug;
            this.input = input;
            this.output = output;
        }

        public static void Run(Uri first, BrowserRequest request, Stream input, Stream output)
        {
            string playerPage = BrowserProtocol.IsAbyssPlayer(request.displayUrl) ? request.displayUrl : first.AbsoluteUri;
            string slug = new Uri(playerPage).Segments[new Uri(playerPage).Segments.Length - 1].Trim('/');
            if (!Regex.IsMatch(slug, @"^[A-Za-z0-9_-]{1,60}$"))
                slug = Guid.NewGuid().ToString("N").Substring(0, 12);
            var relay = new AbyssRelay(first, slug, input, output);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Start(4);
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                relay.address = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/" + relay.token + "/";
                BrowserReply queued = BrowserHost.SendToApplication(new BrowserRequest {
                    url = relay.Rewrite(first), displayUrl = playerPage, abyssRelay = true,
                    requestId = request.requestId, title = request.title,
                    assist = request.assist, assistClient = request.assistClient, assistId = request.assistId
                });
                BrowserProtocol.Write(output, queued);
                if (!queued.ok)
                    return;
                // Inactive relays release the browser and the loopback socket.
                var idle = Stopwatch.StartNew();
                while (idle.Elapsed < TimeSpan.FromMinutes(3))
                {
                    if (!listener.Pending())
                    {
                        Thread.Sleep(50);
                        continue;
                    }
                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        client.ReceiveTimeout = 4000;
                        client.SendTimeout = 5000;
                        try { relay.Serve(client.GetStream()); }
                        catch (IOException) { }
                        catch (FormatException) { }
                    }
                    idle.Restart();
                }
            }
            finally { listener.Stop(); }
        }

        public static bool IsSupported(Uri asset, string player)
        {
            if (asset.Scheme != "https" || asset.UserInfo.Length != 0 || !asset.IsDefaultPort)
                return false;
            if (asset.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                return BrowserProtocol.IsAbyssPlayer(asset.AbsoluteUri);
            return asset.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && BrowserProtocol.IsAbyssPlayer(player) &&
                (BrowserProtocol.IsAbyssPlayer(asset.AbsoluteUri) || asset.Host == "storage.googleapis.com");
        }

        private void Serve(Stream stream)
        {
            var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            string line = reader.ReadLine();
            if (line == null)
                return;
            string[] request = line.Split(' ');
            if (request.Length != 3 || request[0] != "GET" && request[0] != "HEAD" ||
                request[1].Length > 12000 || !request[1].StartsWith("/" + token + "/", StringComparison.Ordinal))
            {
                Reply(stream, 404, null, null, new byte[0], false);
                return;
            }

            string range = null;
            for (int i = 0; i < 32; i++)
            {
                line = reader.ReadLine();
                if (String.IsNullOrEmpty(line))
                    break;
                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                {
                    string value = line.Substring("Range:".Length).Trim();
                    if (value.Length <= 80 && ByteRange.IsMatch(value))
                        range = value;
                }
            }
            if (request[1] == "/" + token + "/_queue")
            {
                Reply(stream, 204, null, null, new byte[0], false);
                return;
            }
            string encoded = request[1].Split('/')[2].Replace('-', '+').Replace('_', '/');
            encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
            Uri upstream;
            if (!Uri.TryCreate(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)), UriKind.Absolute, out upstream) ||
                !IsPlaybackOrigin(upstream) || IsDirect && upstream != first)
            {
                Reply(stream, 404, null, null, new byte[0], false);
                return;
            }

            if (IsDirect)
            {
                ServeMp4(stream, range, request[0] == "HEAD");
                return;
            }

            BrowserMedia media = Fetch(upstream, range);
            if (media == null || media.status != 200 && media.status != 206)
            {
                Reply(stream, 502, null, null, new byte[0], false);
                return;
            }
            byte[] data = Convert.FromBase64String(media.data ?? "");
            string type = media.contentType;
            if (data.Length > 7 && Encoding.ASCII.GetString(data, 0, 7) == "#EXTM3U")
            {
                string hls = Encoding.UTF8.GetString(data);
                if (Regex.IsMatch(hls, @"#EXT-X-(?:SESSION-)?KEY:[^\r\n]*(?:SAMPLE-AES|KEYFORMAT=""(?!identity""))", RegexOptions.IgnoreCase))
                {
                    Reply(stream, 502, null, null, new byte[0], false);
                    return;
                }
                data = Encoding.UTF8.GetBytes(RewriteManifest(upstream, hls));
                type = "application/vnd.apple.mpegurl";
            }
            Reply(stream, media.status, type, media.contentRange, data, request[0] == "HEAD");
        }

        private bool IsDirect
        {
            get { return first.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase); }
        }

        private BrowserMedia Fetch(Uri uri, string range)
        {
            BrowserProtocol.Write(output, new { fetch = uri.AbsoluteUri, range });
            return BrowserProtocol.Read<BrowserMedia>(input, 6 * 1024 * 1024);
        }

        private void ServeMp4(Stream stream, string range, bool head)
        {
            if (mediaLength == 0)
            {
                BrowserMedia firstBytes = Fetch(first, "bytes=0-63");
                Match probe = ContentRange.Match(firstBytes == null ? "" : firstBytes.contentRange ?? "");
                if (firstBytes == null || firstBytes.status != 206 || !probe.Success || probe.Groups[1].Value != "0" ||
                    !ReadNumber(probe.Groups[3].Value, out mediaLength) || mediaLength < 1)
                {
                    mediaLength = 0;
                    Reply(stream, 502, null, null, new byte[0], false);
                    return;
                }
            }
            long start = 0;
            long end = mediaLength - 1;
            if (range != null)
            {
                Match parts = ByteRange.Match(range);
                long requestedEnd = end;
                if (!parts.Success || !ReadNumber(parts.Groups[1].Value, out start) || start > end ||
                    parts.Groups[2].Length > 0 && !ReadNumber(parts.Groups[2].Value, out requestedEnd) || requestedEnd < start)
                {
                    Reply(stream, 416, null, null, new byte[0], false);
                    return;
                }
                end = Math.Min(end, requestedEnd);
            }

            WriteHeaders(stream, range == null ? 200 : 206, "video/mp4",
                range == null ? null : "bytes " + Interval(start, end) + "/" + mediaLength.ToString(CultureInfo.InvariantCulture),
                end - start + 1, true);
            if (head)
                return;

            const int fetchSize = 512 * 1024;
            for (long offset = start; offset <= end;)
            {
                long last = offset + Math.Min(fetchSize - 1, end - offset);
                BrowserMedia chunk = Fetch(first, "bytes=" + Interval(offset, last));
                string expected = "bytes " + Interval(offset, last) + "/" + mediaLength.ToString(CultureInfo.InvariantCulture);
                if (chunk == null || chunk.status != 206 || chunk.contentRange != expected)
                    throw new IOException("Abyss returned the wrong media range.");
                byte[] bytes = Convert.FromBase64String(chunk.data ?? "");
                if (bytes.Length != last - offset + 1)
                    throw new IOException("Abyss returned an incomplete media range.");
                stream.Write(bytes, 0, bytes.Length);
                offset = last + 1;
            }
        }

        private static bool ReadNumber(string value, out long number)
        {
            return Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }

        private static string Interval(long start, long end)
        {
            return start.ToString(CultureInfo.InvariantCulture) + "-" + end.ToString(CultureInfo.InvariantCulture);
        }

        private string RewriteManifest(Uri manifest, string text)
        {
            var result = new StringBuilder();
            foreach (string original in text.Split('\n'))
            {
                string line = original.Trim();
                if (line.StartsWith("#", StringComparison.Ordinal))
                    line = AttributeUri.Replace(line, match => "URI=\"" + ManifestUrl(manifest, match.Groups[1].Value) + "\"");
                else if (line.Length > 0)
                    line = ManifestUrl(manifest, line);
                result.Append(line).Append('\n');
            }
            return result.ToString();
        }

        private string ManifestUrl(Uri manifest, string value)
        {
            Uri uri;
            return Uri.TryCreate(manifest, value, out uri) && IsPlaybackOrigin(uri) ? Rewrite(uri) : address + "unavailable";
        }

        private bool IsPlaybackOrigin(Uri uri)
        {
            return uri.Scheme == first.Scheme && uri.Host == first.Host && uri.Port == first.Port && uri.UserInfo.Length == 0;
        }

        private string Rewrite(Uri uri)
        {
            string id = Convert.ToBase64String(Encoding.UTF8.GetBytes(uri.AbsoluteUri)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string extension = Path.GetExtension(uri.AbsolutePath);
            if (!Regex.IsMatch(extension, @"^\.[a-z0-9]{1,6}$", RegexOptions.IgnoreCase))
                extension = ".bin";
            return address + id + "/" + slug + extension;
        }

        private static void Reply(Stream stream, int status, string type, string range, byte[] bytes, bool head)
        {
            WriteHeaders(stream, status, type, range, bytes.Length, false);
            if (!head)
                stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteHeaders(Stream stream, int status, string type, string range, long length, bool allowRanges)
        {
            string header = "HTTP/1.1 " + status.ToString(CultureInfo.InvariantCulture) + " Relay\r\n" +
                "Content-Length: " + length.ToString(CultureInfo.InvariantCulture) + "\r\nConnection: close\r\n";
            if (type != null && MediaType.IsMatch(type))
                header += "Content-Type: " + type + "\r\n";
            if (status == 206 && range != null && ContentRange.IsMatch(range))
                header += "Content-Range: " + range + "\r\n";
            if (allowRanges)
                header += "Accept-Ranges: bytes\r\n";
            byte[] data = Encoding.ASCII.GetBytes(header + "\r\n");
            stream.Write(data, 0, data.Length);
        }
    }
}
