using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace SoundStream
{
    internal sealed class UpdateRelease
    {
        internal readonly Version Version;
        internal readonly string Tag, Sha256;
        internal readonly long Size;

        internal UpdateRelease(Version version, string sha256, long size)
        {
            Version = version;
            Tag = "v" + version.ToString(3);
            Sha256 = sha256;
            Size = size;
        }
    }

    internal static class UpdateFeed
    {
        const string Latest = "https://api.github.com/repos/step1ight/SoundStream/releases/latest";
        const string Releases = "https://github.com/step1ight/SoundStream/releases/";
        const string Installer = "SoundStream-Setup.exe";
        const int MaxMetadata = 1024 * 1024, MaxInstaller = 64 * 1024 * 1024;

        [DataContract]
        sealed class ReleaseInfo
        {
            [DataMember(Name="tag_name")] public string Tag { get; set; }
            [DataMember(Name="html_url")] public string Page { get; set; }
            // Keep the JSON primitive types until validation. A bool member
            // would also accept 0 and "false", and a long would accept "3".
            [DataMember(Name="draft")] public object Draft { get; set; }
            [DataMember(Name="prerelease")] public object Prerelease { get; set; }
            [DataMember(Name="published_at")] public string Published { get; set; }
            [DataMember(Name="assets")] public Asset[] Assets { get; set; }
        }

        [DataContract]
        sealed class Asset
        {
            [DataMember(Name="name")] public string Name { get; set; }
            [DataMember(Name="state")] public string State { get; set; }
            [DataMember(Name="browser_download_url")] public string Url { get; set; }
            [DataMember(Name="size")] public object Size { get; set; }
            [DataMember(Name="digest")] public string Digest { get; set; }
        }

        static InvalidDataException InvalidRelease()
        {
            return new InvalidDataException(Ui.T("Не удалось проверить данные выпуска на GitHub.",
                "Could not verify the release information on GitHub."));
        }

        static InvalidDataException InvalidInstaller()
        {
            return new InvalidDataException(Ui.T("Размер или SHA-256 установщика не совпадает с данными выпуска.",
                "The installer size or SHA-256 does not match the release."));
        }

        static string DownloadUrl(string tag) { return Releases + "download/" + tag + "/" + Installer; }

        // The Framework JSON reader merges adjacent root objects. Reject a
        // second document without interpreting braces in release notes.
        static void CheckEnvelope(MemoryStream data)
        {
            byte[] bytes = data.GetBuffer();
            int depth = 0;
            bool quoted = false, closed = false;
            for (int i = 0; i < data.Length; i++) {
                char c = (char)bytes[i];
                if (quoted) {
                    if (c == '\\') i++;
                    else if (c == '"') quoted = false;
                } else if (c != ' ' && c != '\t' && c != '\n' && c != '\r') {
                    if (closed || (depth == 0 && c != '{')) throw InvalidRelease();
                    if (c == '"') quoted = true;
                    else if (c == '{') depth++;
                    else if (c == '}' && --depth == 0) closed = true;
                }
            }
            if (!closed) throw InvalidRelease();
        }

        static UpdateRelease Parse(MemoryStream data)
        {
            CheckEnvelope(data);
            ReleaseInfo info;
            try {
                var serializer = new DataContractJsonSerializer(typeof(ReleaseInfo),
                    new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 4096 });
                var quotas = new XmlDictionaryReaderQuotas {
                    MaxDepth = 32, MaxStringContentLength = MaxMetadata, MaxArrayLength = 4096
                };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(data, quotas))
                    info = (ReleaseInfo)serializer.ReadObject(reader);
            }
            catch (SerializationException) { throw InvalidRelease(); }
            catch (XmlException) { throw InvalidRelease(); }
            catch (FormatException) { throw InvalidRelease(); }
            catch (OverflowException) { throw InvalidRelease(); }

            Version version;
            DateTimeOffset date;
            if (info == null || !Object.Equals(info.Draft, false) || !Object.Equals(info.Prerelease, false) || info.Assets == null ||
                !DateTimeOffset.TryParseExact(info.Published, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date) ||
                String.IsNullOrEmpty(info.Tag) || info.Tag.Length > 18 ||
                !Version.TryParse(info.Tag.Substring(1), out version) ||
                version.Build < 0 || version.Revision != -1 || "v" + version.ToString(3) != info.Tag ||
                version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 ||
                info.Page != Releases + "tag/" + info.Tag)
                throw InvalidRelease();

            var matches = info.Assets.Where(a => a != null && a.Name == Installer).ToArray();
            if (matches.Length != 1) throw InvalidRelease();
            var file = matches[0];
            int size = file.Size is int ? (int)file.Size : 0;
            if (file.State != "uploaded" || file.Url != DownloadUrl(info.Tag) ||
                size <= 0 || size > MaxInstaller || file.Digest == null ||
                file.Digest.Length != 71 || !file.Digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !file.Digest.Skip(7).All(Uri.IsHexDigit))
                throw InvalidRelease();

            return new UpdateRelease(new Version(version.Major, version.Minor, version.Build, 0),
                file.Digest.Substring(7).ToLowerInvariant(), size);
        }

        static HttpMessageHandler Handler()
        {
            return new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                SslProtocols = SslProtocols.Tls12
            };
        }

        internal static Task<UpdateRelease> LatestAsync(CancellationToken cancel)
        {
            return FetchAsync(Handler(), cancel);
        }

        internal static async Task<UpdateRelease> FetchAsync(HttpMessageHandler handler, CancellationToken cancel)
        {
            using (var data = new MemoryStream()) {
                await TransferAsync(handler, null, data, null, cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                data.Position = 0;
                return Parse(data);
            }
        }

        internal static Task DownloadAsync(UpdateRelease release, Stream destination,
            IProgress<int> progress, CancellationToken cancel)
        {
            if (release == null) throw new ArgumentNullException("release");
            if (destination == null) throw new ArgumentNullException("destination");
            return TransferAsync(Handler(), release, destination, progress, cancel);
        }

        static bool TrustedAsset(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
                !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "") return false;
            string host = uri.Host;
            return (host == "release-assets.githubusercontent.com" || host == "objects.githubusercontent.com" ||
                    host == "github-releases.githubusercontent.com") &&
                uri.OriginalString.StartsWith("https://" + host + "/", StringComparison.OrdinalIgnoreCase);
        }

        // The API endpoint never redirects. Only the canonical installer URL
        // can lead to a signed GitHub asset URL. Do not log those query strings.
        internal static async Task TransferAsync(HttpMessageHandler handler, UpdateRelease release,
            Stream destination, IProgress<int> progress, CancellationToken cancel)
        {
            bool metadata = release == null;
            using (var client = new HttpClient(handler))
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                if (!metadata && (release.Size <= 0 || release.Size > MaxInstaller)) throw InvalidInstaller();
                client.Timeout = Timeout.InfiniteTimeSpan;
                timeout.CancelAfter(TimeSpan.FromSeconds(metadata ? 15 : 120));
                var token = timeout.Token;
                var url = new Uri(metadata ? Latest : DownloadUrl(release.Tag));
                try {
                    for (int redirects = 0; ; ++redirects) {
                        token.ThrowIfCancellationRequested();
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url)) {
                            request.Headers.UserAgent.ParseAdd("SoundStream-Update/1.0");
                            if (metadata) {
                                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
                            }
                            using (var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                                token).ConfigureAwait(false)) {
                                int status = (int)reply.StatusCode;
                                if (status == 403 || status == 429)
                                    throw new HttpRequestException(Ui.T("GitHub ограничил доступ. Попробуй позже.",
                                        "GitHub limited access. Try again later."));
                                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                                    if (metadata || redirects >= 3 || !TrustedAsset(reply.Headers.Location))
                                        throw InvalidRelease();
                                    url = reply.Headers.Location;
                                    continue;
                                }
                                if (reply.StatusCode != HttpStatusCode.OK || reply.Content == null)
                                    throw new HttpRequestException(Ui.T("Ошибка GitHub. Код HTTP ", "GitHub error. HTTP status ") + status);
                                // Framework stream reads may ignore their cancellation
                                // token. Closing the response also interrupts stalled reads.
                                using (token.Register(reply.Dispose))
                                    await CopyAsync(reply.Content, release, destination, progress, token).ConfigureAwait(false);
                                return;
                            }
                        }
                    }
                }
                catch (Exception error) {
                    cancel.ThrowIfCancellationRequested();
                    if (timeout.IsCancellationRequested)
                        throw new TimeoutException(Ui.T("GitHub не ответил вовремя.", "GitHub timed out."), error);
                    throw;
                }
            }
        }

        static async Task CopyAsync(HttpContent content, UpdateRelease release, Stream destination,
            IProgress<int> progress, CancellationToken cancel)
        {
            long limit = release == null ? MaxMetadata : release.Size;
            long? length = content.Headers.ContentLength;
            if (length.HasValue && (length.Value > limit || (release != null && length.Value != limit)))
                throw release == null ? InvalidRelease() : InvalidInstaller();

            using (var input = await content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var hash = release == null ? null : SHA256.Create()) {
                byte[] block = new byte[32768];
                long total = 0;
                int last = 0;
                for (;;) {
                    cancel.ThrowIfCancellationRequested();
                    int count = await input.ReadAsync(block, 0, block.Length, cancel).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > limit) throw release == null ? InvalidRelease() : InvalidInstaller();
                    if (hash != null) hash.TransformBlock(block, 0, count, block, 0);
                    await destination.WriteAsync(block, 0, count, cancel).ConfigureAwait(false);
                    int current = (int)Math.Min(99L, total * 100 / limit);
                    if (progress != null && current > last) { progress.Report(current); last = current; }
                }
                cancel.ThrowIfCancellationRequested();
                if (hash == null) return;
                hash.TransformFinalBlock(block, 0, 0);
                if (total != limit || !String.Equals(BitConverter.ToString(hash.Hash).Replace("-", ""),
                    release.Sha256, StringComparison.OrdinalIgnoreCase)) throw InvalidInstaller();
                if (progress != null) progress.Report(100);
            }
        }
    }
}
