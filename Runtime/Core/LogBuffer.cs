using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace SnagCrestSdk.Core
{
    public sealed class LogBuffer
    {
        const int Max = 60;
        readonly Queue<Dictionary<string, object>> lines = new Queue<Dictionary<string, object>>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<string> hide = new List<string>();
        Dictionary<string, object> error;
        double errorAt;

        // Removes the home folder and account name, which often show up in file paths.
        public LogBuffer(string homeDir = null, string userName = null)
        {
            if (!string.IsNullOrEmpty(homeDir) && homeDir.Length > 3) { hide.Add(homeDir); hide.Add(homeDir.Replace('\\', '/')); }
            if (!string.IsNullOrEmpty(userName) && userName.Length > 2) hide.Add(userName);
        }

        public string Clean(string s, int max)
        {
            s = s ?? "";
            if (s.Contains("sc_sec_")) s = System.Text.RegularExpressions.Regex.Replace(s, "sc_sec_[A-Za-z0-9]+", "sc_sec_[removed]");
            foreach (var h in hide)
                for (var i = s.IndexOf(h, StringComparison.OrdinalIgnoreCase); i >= 0;
                     i = s.IndexOf(h, i + 1, StringComparison.OrdinalIgnoreCase))
                    s = s.Substring(0, i) + "~" + s.Substring(i + h.Length);
            return s.Length > max ? s.Substring(0, max) : s;
        }

        public void Add(string level, string message)
        {
            lock (lines)
            {
                lines.Enqueue(new Dictionary<string, object>
                    { { "t", (long)clock.Elapsed.TotalMilliseconds }, { "level", level }, { "msg", Clean(message, 300) } });
                while (lines.Count > Max) lines.Dequeue();
            }
        }

        public void Error(string type, string message, string stack)
        {
            lock (lines)
            {
                error = new Dictionary<string, object>
                    { { "type", type }, { "message", Clean(message, 1000) }, { "stack", Clean(stack, 4000) } };
                errorAt = clock.Elapsed.TotalSeconds;
            }
            Add("error", message);
        }

        public List<Dictionary<string, object>> Lines() { lock (lines) return lines.ToList(); }

        // The last error, if it happened in the past five minutes.
        public Dictionary<string, object> RecentError()
        {
            lock (lines) return error != null && clock.Elapsed.TotalSeconds - errorAt < 300 ? error : null;
        }
    }
}
