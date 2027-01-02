using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using SnagCrestSdk.Core;
using UnityEngine;

namespace SnagCrestSdk
{
    [DisallowMultipleComponent]
    public sealed partial class SnagCrest : MonoBehaviour
    {
        public const string Version = "0.2.0";

        [Header("From your SnagCrest dashboard")]
        [Tooltip("The public ID (sc_pub_...). Never put a secret here.")]
        public string publicId = "";
        [Tooltip("Register this exact value in the dashboard. Empty = Application.version.")]
        public string buildId = "";
        public string apiBase = "https://stepflow-backend.onrender.com/ingest/v1";

        [Header("Behaviour")]
        public KeyCode hotkey = KeyCode.F8;
        public bool pauseWhileOpen = true;
        public bool captureLogs = true;
        [Tooltip("Test reports are deleted after a day.")]
        public bool testReports;

        public static SnagCrest Instance { get; private set; }
        public event Action Opened, Closed;
        /// <summary>A report from the window reached SnagCrest: its ID, and whether it is Attested.</summary>
        public event Action<string, bool> Sent;
        /// <summary>
        /// Optional, for Attested reports: (installId, buildId) => a ticket from YOUR server. Called on the
        /// main thread once per report, when the player presses Send. After 5 seconds, or on any failure,
        /// the report is sent without one. installId can be null. Never put a report key in the game.
        /// </summary>
        public Func<string, string, Task<string>> TicketProvider { get; set; }
        /// <summary>True while the report window is up. Ignore game input then.</summary>
        public bool IsWindowOpen => state != State.Hidden && state != State.Recording;

        enum State { Hidden, Opening, Choice, Form, Recording, Review, Sending, Done }
        sealed class Step { public Texture2D Image; public string Caption; }

        State state = State.Hidden;
        SnagCrestClient client;
        LogBuffer logs;
        readonly List<Step> steps = new List<Step>();
        Texture2D shot;
        RenderTexture screen;
        List<Rect> masks = new List<Rect>(); // private areas of the frame held in `screen`
        Vector2? click;
        float lastClick, nextRetry;
        int maxSteps = 10;

        // What the player is shown is exactly what gets sent.
        List<Dictionary<string, object>> sentLines;
        Dictionary<string, object> sentError, sentEnv;

        string Build => string.IsNullOrWhiteSpace(buildId) ? Application.version : buildId.Trim();

        void Awake()
        {
            if (Instance != null) { Destroy(this); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            logs = new LogBuffer(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);
            Application.logMessageReceivedThreaded += OnLog;
        }

        void Start()
        {
            try { client = new SnagCrestClient(apiBase, publicId.Trim(), Application.persistentDataPath); }
            catch (ArgumentException e) { Debug.LogError("[SnagCrest] " + e.Message); enabled = false; return; }
            client.Warn = text => Debug.LogWarning("[SnagCrest] " + text);
            SendSavedReports();
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Application.logMessageReceivedThreaded -= OnLog;
            Hide();
            Instance = null;
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (!captureLogs) return;
            if (type == LogType.Log) logs.Add("log", message);
            else if (type == LogType.Warning) logs.Add("warn", message);
            else logs.Error(type.ToString(), message, stack);
        }

        async void SendSavedReports()
        {
            nextRetry = Time.realtimeSinceStartup + 300;
            try { await client.SendSaved(); }
            catch (Exception e) { Debug.LogWarning("[SnagCrest] Saved reports not sent: " + e.Message); }
        }

        void Update()
        {
            if (client != null && state == State.Hidden && Time.realtimeSinceStartup > nextRetry) SendSavedReports();
        }

        public void Open()
        {
            if (client == null || state != State.Hidden) return;
            state = State.Opening;
            StartCoroutine(OpenAfterFrame());
        }

        public void Close()
        {
            if (state != State.Sending) Hide();
        }

        IEnumerator OpenAfterFrame()
        {
            // Taken before the window is drawn, so it shows the game.
            yield return new WaitForEndOfFrame();
            GrabScreen();
            shot = Snapshot();
            logs.Add("info", "Player opened the report form");
            ResetForm();
            state = State.Choice;
            ShowWindow();
            Opened?.Invoke();
        }

        // ─── Show the steps ───
        void StartSteps()
        {
            ClearSteps();
            click = null;
            state = State.Recording;
            ReleaseGame();
            StartCoroutine(Record());
        }

        IEnumerator Record()
        {
            var endOfFrame = new WaitForEndOfFrame();
            var haveFrame = false;
            while (state == State.Recording)
            {
                yield return endOfFrame;
                if (state != State.Recording) break;
                // `screen` still holds the previous frame: what the player saw when they clicked.
                if (click.HasValue && haveFrame)
                {
                    steps.Add(new Step { Image = Snapshot(), Caption = Caption(click.Value) });
                    click = null;
                    if (steps.Count >= maxSteps) { FinishSteps(); break; }
                }
                GrabScreen();
                haveFrame = true;
            }
        }

        void FinishSteps()
        {
            Freeze();
            includeShot = false; // only the steps the player keeps are sent
            state = State.Review;
            ShowWindow();
        }

        // ─── Screenshots ───
        void GrabScreen()
        {
            if (screen == null || screen.width != Screen.width || screen.height != Screen.height)
            {
                if (screen != null) Destroy(screen);
                screen = new RenderTexture(Screen.width, Screen.height, 0);
            }
            ScreenCapture.CaptureScreenshotIntoRenderTexture(screen);
            masks = PrivateAreas();
        }

        Texture2D Snapshot()
        {
            var w = Mathf.Min(1280, screen.width);
            var h = Mathf.Max(1, screen.height * w / screen.width);
            var previous = RenderTexture.active;
            var small = RenderTexture.GetTemporary(w, h, 0);
            if (SystemInfo.graphicsUVStartsAtTop) Graphics.Blit(screen, small, new Vector2(1, -1), new Vector2(0, 1));
            else Graphics.Blit(screen, small);
            RenderTexture.active = small;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            var scale = (float)w / screen.width;
            foreach (var m in masks)
            {
                int x0 = Mathf.Clamp(Mathf.FloorToInt(m.xMin * scale) - 2, 0, w), x1 = Mathf.Clamp(Mathf.CeilToInt(m.xMax * scale) + 2, 0, w);
                int y0 = Mathf.Clamp(Mathf.FloorToInt(m.yMin * scale) - 2, 0, h), y1 = Mathf.Clamp(Mathf.CeilToInt(m.yMax * scale) + 2, 0, h);
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++) tex.SetPixel(x, y, Color.black);
            }
            tex.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(small);
            return tex;
        }

        static byte[] Encode(Texture2D tex, Limits limits)
        {
            var quality = limits.JpegQuality;
            var bytes = tex.EncodeToJPG(quality);
            while (bytes.Length > limits.MaxFrameBytes && quality > 15) bytes = tex.EncodeToJPG(quality -= 10);
            return bytes;
        }

        // ─── Report ───
        void Freeze()
        {
            sentLines = logs.Lines();
            sentError = logs.RecentError();
            sentEnv = new Dictionary<string, object>
            {
                { "engine", "Unity " + Application.unityVersion }, { "platform", Application.platform.ToString() },
                { "os", SystemInfo.operatingSystem }, { "device", SystemInfo.deviceModel },
                { "cpu", SystemInfo.processorType }, { "gpu", SystemInfo.graphicsDeviceName },
                { "ram_mb", SystemInfo.systemMemorySize.ToString() }, { "screen", Screen.width + "x" + Screen.height },
                { "language", Application.systemLanguage.ToString() },
                { "scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name },
            };
        }

        async void Send()
        {
            state = State.Sending;
            SendResult result = null;
            try
            {
                var limits = client.Limits;
                try { limits = await client.OpenSession(Build); maxSteps = Mathf.Min(limits.MaxFrames, 10); }
                catch (ApiException) { /* offline: Send saves the report */ }

                var payload = new Dictionary<string, object>
                {
                    { "player_note", Note() }, { "breadcrumbs", sentLines }, { "environment", sentEnv },
                    { "sdk", new Dictionary<string, object> { { "name", "snagcrest-unity" }, { "version", Version } } },
                };
                if (sentError != null) payload["error"] = sentError;
                if (testReports) payload["test"] = true;

                var report = new Report { BuildId = Build, Payload = payload };
                if (steps.Count > 0)
                    foreach (var s in steps)
                    {
                        if (report.Images.Count >= limits.MaxFrames) break;
                        report.Images.Add(Encode(s.Image, limits));
                        report.Captions.Add(s.Caption);
                    }
                else if (includeShot && shot != null)
                {
                    report.Images.Add(Encode(shot, limits));
                    report.Captions.Add("Screenshot");
                }

                client.TicketProvider = TicketProvider;
                result = await client.Send(report);
                message = result.Sent ? (result.WithoutScreenshots ? "Sent, but the screenshots could not be uploaded." : "Report sent. Thank you!")
                    : result.Saved ? "Couldn't send now. The report is saved on this computer and will be sent later."
                    : result.Code == "DEVICE_LIMIT" || result.Code == "PLAYER_LIMIT" ? "You've reached today's report limit."
                    : result.Code == "PLAYER_BLOCKED" ? "This player account can't send reports for this game."
                    : "The report could not be sent (" + result.Code + ").";
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SnagCrest] " + e);
                message = "The report could not be sent.";
            }
            state = State.Done;
            if (result != null && result.Sent) Sent?.Invoke(result.ReportId, result.Attested);
        }

        void ClearSteps()
        {
            foreach (var s in steps) Destroy(s.Image);
            steps.Clear();
        }
    }
}
