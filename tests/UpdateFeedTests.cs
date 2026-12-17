using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SoundStream
{
    internal static class UpdateFeedTests
    {
        const string Api = "https://api.github.com/repos/step1ight/SoundStream/releases/latest";
        const string Url = "https://github.com/step1ight/SoundStream/releases/download/v1.20.3/SoundStream-Setup.exe";
        const string Asset = "https://release-assets.githubusercontent.com/github-production-release-asset/42/file?sig=abc";
        const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string FileInfo = "{\"name\":\"SoundStream-Setup.exe\",\"state\":\"uploaded\",\"size\":3," +
            "\"digest\":\"sha256:" + Hash + "\",\"browser_download_url\":\"" + Url + "\"}";
        const string Json = "{\"tag_name\":\"v1.20.3\",\"draft\":false,\"prerelease\":false," +
            "\"published_at\":\"2026-01-01T10:00:00Z\",\"html_url\":\"https://github.com/step1ight/SoundStream/releases/tag/v1.20.3\"," +
            "\"assets\":[{\"name\":\"notes.txt\"}," + FileInfo + "]}";

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        static void Reject<T>(Action test, string message) where T : Exception
        {
            try { test(); }
            catch (T) { return; }
            throw new InvalidOperationException(message);
        }

        // A fake transport is used even for tests that expect a redirect.
        sealed class Replies : HttpMessageHandler
        {
            readonly Func<string, HttpResponseMessage> reply;
            internal int Calls;
            internal Replies(Func<string, HttpResponseMessage> reply) { this.reply = reply; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                Check(request.Method == HttpMethod.Get && request.Headers.UserAgent.Any() &&
                    request.Headers.Authorization == null && !request.Headers.Contains("Cookie"), "Anonymous GET with User-Agent");
                ++Calls;
                return Task.FromResult(reply(request.RequestUri.AbsoluteUri));
            }
        }
        sealed class UnknownLength : MemoryStream
        {
            internal UnknownLength(byte[] data) : base(data) { }
            public override bool CanSeek { get { return false; } }
        }
        sealed class Meter : IProgress<int>
        {
            internal readonly List<int> Reports = new List<int>();
            internal CancellationTokenSource Abort;
            public void Report(int value)
            {
                Check(value >= 0 && value <= 100 && (Reports.Count == 0 || Reports.Last() < value), "Progress must increase");
                Reports.Add(value);
                if (Abort != null) Abort.Cancel();
            }
        }

        static HttpResponseMessage Redirect(string url)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
            return response;
        }
        static HttpResponseMessage Body(string text)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StreamContent(new UnknownLength(Encoding.UTF8.GetBytes(text)))
            };
        }
        static UpdateRelease Parse(string json)
        {
            return UpdateFeed.FetchAsync(new Replies(url => {
                Check(url == Api, "Only the configured release API may be queried");
                return Body(json);
            }), CancellationToken.None).GetAwaiter().GetResult();
        }
        static void Download(Replies replies, UpdateRelease release, Stream dest, Meter meter, CancellationToken cancel)
        {
            UpdateFeed.TransferAsync(replies, release, dest, meter, cancel).GetAwaiter().GetResult();
        }

        internal static void Run()
        {
            var release = Parse(Json);
            Check(release.Version == new Version(1,20,3,0) && release.Tag == "v1.20.3" &&
                release.Sha256 == Hash && release.Size == 3, "Stable release metadata");
            Check(Parse(Json.Replace(Hash, Hash.ToUpperInvariant())).Sha256 == Hash, "Digest normalization");
            Check(Parse(" \n{\"body\":\"Quoted \\\" } { \\\\ notes\"," + Json.Substring(1) + "\r\n").Tag == release.Tag,
                "Braces, escapes and whitespace in release notes");
            foreach (string tag in new[]{"1.20.3","V1.20.3","v01.20.3","v1.2","v1.2.3.4","v1.20.3-beta","v1.20.3+metadata","v1.20.3/..","v1.65536.3"})
                Reject<InvalidDataException>(() => Parse(Json.Replace("v1.20.3", tag)), "Accepted a non-canonical tag " + tag);
            foreach (string bad in new[] {
                "null", "{", "{}", Json+"{}", Json.Replace("\"draft\":false,", ""), Json.Replace("\"prerelease\":false,", ""),
                Json.Replace("\"draft\":false", "\"draft\":0"), Json.Replace("\"prerelease\":false", "\"prerelease\":\"false\""),
                Json.Replace("\"draft\":false", "\"draft\":true"), Json.Replace("\"prerelease\":false", "\"prerelease\":true"),
                Json.Replace("\"2026-01-01T10:00:00Z\"", "null"), Json.Replace("/tag/", "/other/"),
                Json.Replace(FileInfo, FileInfo + "," + FileInfo), Json.Replace("uploaded", "open"),
                Json.Replace("SoundStream-Setup.exe", "soundstream-setup.exe"),
                Json.Replace(Url, Url + "?elsewhere"), Json.Replace(Url, Url.Replace("step1ight", "someone")),
                Json.Replace(Url, Url.Replace("https:", "http:")), Json.Replace(Url, "file:///local"),
                Json.Replace("sha256:", "sha512:"), Json.Replace(Hash, Hash.Substring(1)),
                Json.Replace(Hash, new String('z', 64)), Json.Replace("\"digest\"", "\"missing\""),
                Json.Replace("\"size\":3", "\"size\":0"), Json.Replace("\"size\":3", "\"size\":67108865"),
                Json.Replace("\"size\":3", "\"size\":\"3\""), Json.Replace("\"size\":3", "\"size\":3.0"),
                Json + new String(' ', 1024 * 1024)
            }) Reject<InvalidDataException>(() => Parse(bad), "Invalid release accepted");
            foreach (int status in new[]{403, 404, 429, 500}) {
                var server = new Replies(url => new HttpResponseMessage((HttpStatusCode)status));
                Reject<HttpRequestException>(() => UpdateFeed.FetchAsync(server, CancellationToken.None).GetAwaiter().GetResult(),
                    "HTTP error accepted");
                Check(server.Calls == 1, "No automatic retries");
            }
            var moved = new Replies(url => Redirect(Asset));
            Reject<InvalidDataException>(() => UpdateFeed.FetchAsync(moved, CancellationToken.None).GetAwaiter().GetResult(),
                "Metadata redirects must fail");
            Check(moved.Calls == 1, "Metadata redirect was followed");

            using (var dest = new MemoryStream()) {
                foreach (string bad in new[] { "http://release-assets.githubusercontent.com/file",
                    "https://release-assets.githubusercontent.com.example.org/file", "https://raw.githubusercontent.com/file",
                    "https://user@release-assets.githubusercontent.com/file", "https://release-assets.githubusercontent.com:9999/file",
                    "https://github.com/other/repo", "file:///local", "/relative", Asset + "#fragment" }) {
                    var server = new Replies(url => Redirect(bad));
                    Reject<InvalidDataException>(() => Download(server,release,dest,null,CancellationToken.None),
                        "Unsafe redirect accepted");
                    Check(server.Calls == 1 && dest.Length == 0, "Unsafe URL was requested");
                }
                var loop = new Replies(url => Redirect(Asset));
                Reject<InvalidDataException>(() => Download(loop,release,dest,null,CancellationToken.None), "Redirect loop accepted");
                Check(loop.Calls == 4, "Redirect limit");
                var mismatch = new Replies(url => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4]) });
                Reject<InvalidDataException>(() => Download(mismatch,release,dest,null,CancellationToken.None), "Wrong Content-Length accepted");
                Check(dest.Length == 0, "Bad length reached destination");
                foreach (string bad in new[]{"", "ab", "abcd", "abd"}) {
                    dest.SetLength(0);
                    var failed = new Meter();
                    Reject<InvalidDataException>(() => Download(new Replies(url => Body(bad)), release, dest, failed, CancellationToken.None),
                        "Wrong size or SHA-256 accepted");
                    Check(!failed.Reports.Contains(100) && dest.Length <= release.Size && dest.CanWrite, "Unverified progress or destination");
                }
                using (var cancel = new CancellationTokenSource()) {
                    var meter = new Meter { Abort = cancel };
                    dest.SetLength(0);
                    var server = new Replies(url => Body("abc"));
                    Reject<OperationCanceledException>(() => Download(server,release,dest,meter,cancel.Token), "Midstream cancellation ignored");
                    Check(!meter.Reports.Contains(100) && dest.CanWrite, "Cancellation must leave the destination open");
                    var canceled = new Replies(url => Body("abc"));
                    Reject<OperationCanceledException>(() => Download(canceled,release,dest,null,cancel.Token), "Cancellation ignored");
                    Check(canceled.Calls == 0, "Canceled operation attempted network access");
                }
                dest.SetLength(0);
                var progress = new Meter();
                var github = new Replies(url => {
                    if (url == Url) return Redirect(Asset);
                    Check(url == Asset, "Unexpected download address");
                    return Body("abc");
                });
                Download(github, release, dest, progress, CancellationToken.None);
                Check(github.Calls == 2 && dest.CanWrite && Encoding.UTF8.GetString(dest.ToArray()) == "abc" &&
                    progress.Reports.Last() == 100, "Verified transfer");
            }
            Console.WriteLine("OK  Offline release parsing, redirects, cancellation, size and SHA-256 checks");
        }

        // Explicit opt-in only. Keep the verified installer entirely in memory.
        internal static void Live()
        {
            var release = UpdateFeed.LatestAsync(CancellationToken.None).GetAwaiter().GetResult();
            using (var data = new MemoryStream())
            using (var sha = SHA256.Create()) {
                var progress = new Meter();
                UpdateFeed.DownloadAsync(release, data, progress, CancellationToken.None).GetAwaiter().GetResult();
                data.Position = 0;
                string digest = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                Check(data.Length == release.Size && digest == release.Sha256 && progress.Reports.Last() == 100,
                    "The downloaded installer did not match GitHub metadata");
                string path = Path.GetFullPath(Path.Combine("build", "setup-" + Guid.NewGuid().ToString("N") + ".exe"));
                try {
                    File.WriteAllBytes(path, data.ToArray());
                    using (UpdatePackage.VerifiedImage(path, release)) { }
                } finally { File.Delete(path); }
                Console.WriteLine("OK  GitHub {0}, {1} bytes, SHA-256 {2}", release.Tag, release.Size, digest);
            }
        }
    }
}
