using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace SnagCrestSdk.Core
{
    public sealed class Limits
    {
        public int MaxFrames = 10;
        public int MaxFrameBytes = 600 * 1024;
        public int JpegQuality = 70; // percent, set by the studio's plan
    }

    public sealed class Report
    {
        public string Id = Guid.NewGuid().ToString("N"); // idempotency_id
        public string BuildId;
        public Dictionary<string, object> Payload;       // everything except id, consent, frames
        public List<byte[]> Images = new List<byte[]>(); // JPEG
        public List<string> Captions = new List<string>();
    }

    public sealed class SendResult
    {
        public bool Sent, Saved, WithoutScreenshots;
        public string ReportId, Code;
    }

    public sealed class ApiException : Exception
    {
        public readonly string Code;
        public readonly int Status;
        public ApiException(string code, int status) : base(code) { Code = code; Status = status; }
        public bool Retryable =>
            Status == 0 || Status >= 500 || Code == "RATE_LIMITED" || Code == "INGEST_PAUSED" || Code == "DAILY_CAP";
    }

    public sealed class SnagCrestClient
    {
        public const int MaxSaved = 3;
        public static readonly Regex PublicKeyPattern = new Regex("^(?:sc|fc)_pub_[a-f0-9]{32,64}$");

        public Limits Limits { get; private set; } = new Limits();
        public int MinSessionAgeMs = 2300;  // the server holds reports from sessions under 2s old
        public int RetryBaseMs = 1000;
        public TimeSpan SavedMaxAge = TimeSpan.FromDays(7);

        readonly string api, key, dir, outbox;
        readonly HttpClient http;
        string token, tokenBuild;
        Stopwatch tokenAge;
        bool flushing;

        public SnagCrestClient(string apiBase, string publicKey, string dataDir, HttpMessageHandler handler = null)
        {
            if (publicKey == null || !PublicKeyPattern.IsMatch(publicKey))
                throw new ArgumentException("Use the game's public ID (sc_pub_...). Never put a secret in a game.");
            api = apiBase.TrimEnd('/');
            key = publicKey;
            dir = Path.Combine(dataDir, "snagcrest");
            outbox = Path.Combine(dir, "outbox");
            Directory.CreateDirectory(outbox);
            http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(60);
        }

        public string DeviceId
        {
            get
            {
                var file = Path.Combine(dir, "device.txt");
                if (File.Exists(file)) return File.ReadAllText(file).Trim();
                var id = Guid.NewGuid().ToString("N");
                File.WriteAllText(file, id);
                return id;
            }
        }

        // ─── HTTP ───
        async Task<Dictionary<string, object>> Post(string path, Dictionary<string, object> body, string bearer = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, api + path)
            {
                Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json"),
            };
            if (bearer != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            HttpResponseMessage res;
            string text;
            try { res = await http.SendAsync(req); text = await res.Content.ReadAsStringAsync(); }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
            { throw new ApiException("NETWORK", 0); }

            Dictionary<string, object> data = null;
            try { data = Json.Read(text) as Dictionary<string, object>; } catch { /* not JSON */ }
            var status = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode || data == null)
                throw new ApiException(Get(data, "code") ?? "HTTP_" + status, res.IsSuccessStatusCode ? 502 : status);
            return data;
        }

        static string Get(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as string : null;
        static int Num(Dictionary<string, object> d, string k, int fallback) =>
            d != null && d.TryGetValue(k, out var v) && v is double n ? (int)n : fallback;

        // ─── Install ID: challenge -> solve -> enroll ───
        static string Solve(string challenge, int bits)
        {
            if (bits < 1 || bits > 22) throw new ApiException("BAD_CHALLENGE", 400);
            using (var sha = SHA256.Create())
            {
                var clock = Stopwatch.StartNew();
                for (long n = 0; ; n++)
                {
                    var hash = sha.ComputeHash(Encoding.ASCII.GetBytes(challenge + ":" + n));
                    var head = ((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3];
                    if (head >> (32 - bits) == 0) return n.ToString();
                    if ((n & 4095) == 0 && clock.Elapsed.TotalSeconds > 30) throw new ApiException("POW_TIMEOUT", 0);
                }
            }
        }

        string InstallFile => Path.Combine(dir, "install.json");

        // Returns null if enrolment fails: a report is never blocked on it.
        async Task<string> InstallToken()
        {
            try
            {
                if (File.Exists(InstallFile)
                    && Json.Read(File.ReadAllText(InstallFile)) is Dictionary<string, object> saved
                    && Get(saved, "key") == key
                    && saved["until"] is double until && until > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    return Get(saved, "token");

                var c = await Post("/challenge", new Dictionary<string, object> { { "key", key } });
                var challenge = Get(c, "challenge");
                var bits = Num(c, "bits", 0);
                var solution = await Task.Run(() => Solve(challenge, bits));
                var r = await Post("/enroll", new Dictionary<string, object>
                    { { "key", key }, { "challenge", challenge }, { "solution", solution } });
                var install = Get(r, "install_token");
                File.WriteAllText(InstallFile, Json.Write(new Dictionary<string, object>
                {
                    { "key", key }, { "token", install },
                    { "until", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Num(r, "expires_in", 86400) },
                }));
                return install;
            }
            catch (Exception) { return null; }
        }

        // ─── Session ───
        public async Task<Limits> OpenSession(string buildId)
        {
            if (token != null && tokenBuild == buildId && tokenAge.Elapsed.TotalMinutes < 50) return Limits;
            var install = await InstallToken();
            var body = new Dictionary<string, object> { { "key", key }, { "build_id", buildId }, { "device_id", DeviceId } };
            if (install != null) body["install_token"] = install;
            var d = await Post("/session", body);
            if (install != null && d.TryGetValue("install_rejected", out var rejected) && rejected is bool b && b)
            {
                File.Delete(InstallFile); // unknown or expired: get a fresh one, once
                install = await InstallToken();
                if (install != null) body["install_token"] = install; else body.Remove("install_token");
                d = await Post("/session", body);
            }
            token = Get(d, "token");
            tokenBuild = buildId;
            tokenAge = Stopwatch.StartNew();
            var l = d.TryGetValue("limits", out var lv) ? lv as Dictionary<string, object> : null;
            Limits = new Limits
            {
                MaxFrames = Math.Min(Num(l, "max_frames", 10), 150),
                MaxFrameBytes = Num(l, "max_frame_bytes", 600 * 1024),
                JpegQuality = Math.Max(35, Math.Min(90, Num(l, "jpeg_quality", 70))),
            };
            return Limits;
        }

        // ─── Screenshots ───
        // Signed upload. The body matches what the web widget's FormData sends.
        async Task Upload(Report r)
        {
            var files = r.Images.Select(img => (object)new Dictionary<string, object>
                { { "content_type", "image/jpeg" }, { "size", img.Length } }).ToList();
            var d = await Post("/upload-url", new Dictionary<string, object> { { "idempotency_id", r.Id }, { "files", files } }, token);
            var uploads = (List<object>)d["uploads"];
            for (var i = 0; i < uploads.Count; i++)
            {
                var url = Get((Dictionary<string, object>)uploads[i], "url");
                var boundary = "----snagcrest" + Guid.NewGuid().ToString("N");
                var head = Encoding.ASCII.GetBytes(
                    "--" + boundary + "\r\nContent-Disposition: form-data; name=\"cacheControl\"\r\n\r\n3600\r\n" +
                    "--" + boundary + "\r\nContent-Disposition: form-data; name=\"\"; filename=\"blob\"\r\n" +
                    "Content-Type: image/jpeg\r\n\r\n");
                var tail = Encoding.ASCII.GetBytes("\r\n--" + boundary + "--\r\n");
                var content = new ByteArrayContent(head.Concat(r.Images[i]).Concat(tail).ToArray());
                content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
                HttpResponseMessage res;
                try { res = await http.PutAsync(url, content); }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                { throw new ApiException("NETWORK", 0); }
                if (!res.IsSuccessStatusCode) throw new ApiException("UPLOAD_FAILED", (int)res.StatusCode);
            }
        }

        // ─── Report ───
        async Task<SendResult> Deliver(Report r)
        {
            var authRetried = false;
            for (var attempt = 0; ; )
            {
                try
                {
                    await OpenSession(r.BuildId);
                    var wait = MinSessionAgeMs - (int)tokenAge.ElapsedMilliseconds;
                    if (wait > 0) await Task.Delay(wait);

                    var frames = new List<object>();
                    var dropped = false;
                    if (r.Images.Count > 0)
                    {
                        try
                        {
                            await Upload(r);
                            frames = r.Captions.Select(c => (object)new Dictionary<string, object> { { "caption", c } }).ToList();
                        }
                        catch (ApiException e) when (!e.Retryable && e.Code != "INVALID_TOKEN" && e.Code != "ALREADY_SUBMITTED")
                        { dropped = true; }
                        catch (ApiException e) when (e.Code == "ALREADY_SUBMITTED")
                        { return new SendResult { Sent = true }; }
                    }

                    var body = new Dictionary<string, object>(r.Payload)
                    {
                        ["idempotency_id"] = r.Id,
                        ["consent"] = new Dictionary<string, object> { { "accepted", true }, { "version", 1 } },
                        ["client"] = "sdk",
                        ["build_id"] = r.BuildId,
                        ["frames"] = frames,
                    };
                    var d = await Post("/report", body, token);
                    return new SendResult { Sent = true, ReportId = Get(d, "report_id"), WithoutScreenshots = dropped };
                }
                catch (ApiException e) when (e.Code == "INVALID_TOKEN" && !authRetried) { authRetried = true; token = null; }
                catch (ApiException e) when (e.Code == "NETWORK" && attempt < 2)
                { await Task.Delay(RetryBaseMs * (int)Math.Pow(3, attempt++)); }
            }
        }

        // Call only after the player has pressed Send: this records their consent.
        public async Task<SendResult> Send(Report r)
        {
            try { return await Deliver(r); }
            catch (ApiException e)
            {
                if (e.Retryable) { Save(r); return new SendResult { Saved = true, Code = e.Code }; }
                return new SendResult { Code = e.Code };
            }
        }

        // ─── Offline ───
        public int SavedCount => Directory.GetDirectories(outbox).Length;

        void Save(Report r)
        {
            var folder = Path.Combine(outbox, r.Id);
            var tmp = folder + ".tmp";
            Directory.CreateDirectory(tmp);
            for (var i = 0; i < r.Images.Count; i++) File.WriteAllBytes(Path.Combine(tmp, i + ".jpg"), r.Images[i]);
            File.WriteAllText(Path.Combine(tmp, "report.json"), Json.Write(new Dictionary<string, object>
            {
                { "id", r.Id }, { "build", r.BuildId }, { "payload", r.Payload }, { "captions", r.Captions },
                { "images", r.Images.Count }, { "saved", DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
            }));
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.Move(tmp, folder); // a crash mid-save never leaves a half report in the queue
            foreach (var old in Directory.GetDirectories(outbox).Where(p => !p.EndsWith(".tmp"))
                         .OrderByDescending(Directory.GetCreationTimeUtc).Skip(MaxSaved))
                if (old != folder) Directory.Delete(old, true);
        }

        public void DeleteSaved()
        {
            foreach (var f in Directory.GetDirectories(outbox)) Directory.Delete(f, true);
        }

        public async Task<int> SendSaved()
        {
            if (flushing) return 0;
            flushing = true;
            var sent = 0;
            try
            {
                foreach (var folder in Directory.GetDirectories(outbox))
                {
                    Report r;
                    try
                    {
                        var d = (Dictionary<string, object>)Json.Read(File.ReadAllText(Path.Combine(folder, "report.json")));
                        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (double)d["saved"];
                        if (folder.EndsWith(".tmp") || age > SavedMaxAge.TotalSeconds) throw new InvalidDataException();
                        r = new Report
                        {
                            Id = (string)d["id"],
                            BuildId = (string)d["build"],
                            Payload = (Dictionary<string, object>)d["payload"],
                            Captions = ((List<object>)d["captions"]).Cast<string>().ToList(),
                        };
                        for (var i = 0; i < (int)(double)d["images"]; i++)
                            r.Images.Add(File.ReadAllBytes(Path.Combine(folder, i + ".jpg")));
                    }
                    catch (Exception) { Directory.Delete(folder, true); continue; } // damaged or too old

                    try { await Deliver(r); sent++; }
                    catch (ApiException e) { if (e.Retryable) break; } // still offline: keep the rest
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                }
            }
            finally { flushing = false; }
            return sent;
        }
    }
}
