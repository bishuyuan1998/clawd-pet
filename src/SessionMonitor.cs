using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClawdPet
{
    internal sealed class SessionSnapshot
    {
        public string State = "idle"; // idle | thinking | tool | writing | done | error
        public string Title = "";
        public string Tool = "";
        public string Snippet = "";
        public string Suggestion = "";
        public double ElapsedSeconds = 0.0;
        public double IdleSeconds = 0.0;
        public long RequestSeq = 0;
    }

    /// <summary>
    /// Zero-config live session monitor for official Claude Desktop &amp; Claude Code.
    /// Reads ~/.claude/projects/&lt;project&gt;/&lt;session-id&gt;.jsonl and sibling custom-title.json locally
    /// with FileShare.ReadWrite (zero locks, zero Node hooks, zero network requests).
    /// Optionally supports a custom HTTP status endpoint via --status-url or CLAWD_PET_STATUS_URL.
    /// </summary>
    internal sealed class SessionMonitor
    {
        private static readonly Regex XmlBlockRegex = new Regex(
            @"<[a-zA-Z0-9_-]+(?:\s[^>]*)?>[\s\S]*?</[a-zA-Z0-9_-]+>",
            RegexOptions.Compiled);
        private static readonly Regex MultiSpaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

        private readonly string _projectsRoot;
        private readonly string _optionalStatusUrl;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

        private string _lastSessionPath = "";
        private DateTime _lastTurnStartedUtc = DateTime.MinValue;
        private long _syntheticSeq = 0;
        private string _lastTurnFingerprint = "";

        public SessionMonitor(string optionalStatusUrl)
        {
            _optionalStatusUrl = (optionalStatusUrl ?? "").Trim();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _projectsRoot = Path.Combine(home, ".claude", "projects");
        }

        public SessionSnapshot Poll()
        {
            if (!string.IsNullOrEmpty(_optionalStatusUrl))
            {
                var remote = TryPollHttpStatus(_optionalStatusUrl);
                if (remote != null)
                    return remote;
            }
            return PollLocalClaudeProjects();
        }

        private SessionSnapshot TryPollHttpStatus(string url)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = 500;
                req.ReadWriteTimeout = 500;
                req.Proxy = null;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    var d = _json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    if (d == null) return null;
                    var snap = new SessionSnapshot();
                    if (d.ContainsKey("state") && d["state"] != null) snap.State = d["state"].ToString();
                    string title = (d.ContainsKey("title") && d["title"] != null) ? d["title"].ToString() : "";
                    string prompt = (d.ContainsKey("prompt") && d["prompt"] != null) ? d["prompt"].ToString() : "";
                    snap.Title = !string.IsNullOrEmpty(title) ? title : prompt;
                    if (d.ContainsKey("tool") && d["tool"] != null) snap.Tool = d["tool"].ToString();
                    if (d.ContainsKey("snippet") && d["snippet"] != null) snap.Snippet = d["snippet"].ToString();
                    if (d.ContainsKey("suggestion") && d["suggestion"] != null) snap.Suggestion = d["suggestion"].ToString();
                    if (d.ContainsKey("elapsed_s") && d["elapsed_s"] != null)
                        double.TryParse(d["elapsed_s"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out snap.ElapsedSeconds);
                    if (d.ContainsKey("idle_s") && d["idle_s"] != null)
                        double.TryParse(d["idle_s"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out snap.IdleSeconds);
                    if (d.ContainsKey("req_id") && d["req_id"] != null)
                        long.TryParse(d["req_id"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out snap.RequestSeq);
                    return snap;
                }
            }
            catch
            {
                return null;
            }
        }

        private SessionSnapshot PollLocalClaudeProjects()
        {
            var snap = new SessionSnapshot();
            try
            {
                if (!Directory.Exists(_projectsRoot))
                    return snap;

                string bestJsonl = null;
                DateTime bestMtimeUtc = DateTime.MinValue;

                // Scan 1 level deep (projects/<project>/*.jsonl) so subagent jsonls never hijack the main chat
                foreach (string projDir in Directory.GetDirectories(_projectsRoot))
                {
                    string[] files;
                    try { files = Directory.GetFiles(projDir, "*.jsonl", SearchOption.TopDirectoryOnly); }
                    catch { continue; }

                    foreach (string fp in files)
                    {
                        try
                        {
                            DateTime mt = File.GetLastWriteTimeUtc(fp);
                            if (mt > bestMtimeUtc)
                            {
                                bestMtimeUtc = mt;
                                bestJsonl = fp;
                            }
                        }
                        catch { }
                    }
                }

                if (string.IsNullOrEmpty(bestJsonl))
                    return snap;

                double fileAgeS = Math.Max(0.0, (DateTime.UtcNow - bestMtimeUtc).TotalSeconds);
                if (fileAgeS > 3600.0)
                {
                    // Very old session: stay quietly idle
                    snap.IdleSeconds = fileAgeS;
                    return snap;
                }

                // 1. Read official Claude sidebar title if present (<session-dir>/custom-title.json)
                string customTitle = ReadCustomTitle(bestJsonl);

                // 2. Read tail of jsonl safely without locking Claude's writes
                string[] tailLines = ReadTailLines(bestJsonl, 65536);
                string fallbackPrompt = "";
                string lastRole = "";
                string lastBlockType = "";
                string lastToolName = "";
                string lastTextSnippet = "";
                string lastStopReason = "";
                string lastUuid = "";
                DateTime lastEntryUtc = bestMtimeUtc;

                for (int i = tailLines.Length - 1; i >= 0; i--)
                {
                    string ln = tailLines[i].Trim();
                    if (ln.Length < 2 || ln[0] != '{') continue;

                    Dictionary<string, object> obj = null;
                    try { obj = _json.Deserialize<Dictionary<string, object>>(ln); }
                    catch { continue; }
                    if (obj == null) continue;

                    string recType = GetStr(obj, "type");
                    if (recType == "custom-title" && string.IsNullOrEmpty(customTitle))
                    {
                        string ct = GetStr(obj, "customTitle");
                        if (!string.IsNullOrEmpty(ct)) customTitle = ct;
                        continue;
                    }

                    var msg = obj.ContainsKey("message") ? (obj["message"] as Dictionary<string, object>) : null;
                    if (msg == null) continue;

                    string role = GetStr(msg, "role");
                    if (role != "user" && role != "assistant") continue;

                    // Record the very newest user/assistant message for live state
                    if (string.IsNullOrEmpty(lastRole))
                    {
                        lastRole = role;
                        lastUuid = GetStr(obj, "uuid");
                        lastStopReason = GetStr(msg, "stop_reason");
                        DateTime tsUtc;
                        if (TryParseIsoUtc(GetStr(obj, "timestamp"), out tsUtc))
                            lastEntryUtc = tsUtc;

                        ExtractContentInfo(msg, out lastBlockType, out lastToolName, out lastTextSnippet);
                    }

                    // Walk back until we find the latest real human text prompt as fallback title
                    if (role == "user" && string.IsNullOrEmpty(fallbackPrompt))
                    {
                        string p = ExtractCleanUserText(msg);
                        if (!string.IsNullOrEmpty(p))
                            fallbackPrompt = p;
                    }

                    if (!string.IsNullOrEmpty(lastRole) && !string.IsNullOrEmpty(fallbackPrompt))
                        break;
                }

                snap.Title = !string.IsNullOrEmpty(customTitle) ? customTitle : fallbackPrompt;

                double entryAgeS = Math.Max(0.0, (DateTime.UtcNow - lastEntryUtc).TotalSeconds);
                double ageS = Math.Min(fileAgeS, entryAgeS);

                // Track per-turn elapsed timer cleanly
                string fpKey = bestJsonl + "|" + lastUuid;
                if (bestJsonl != _lastSessionPath)
                {
                    _lastSessionPath = bestJsonl;
                    _lastTurnStartedUtc = lastEntryUtc;
                    _lastTurnFingerprint = fpKey;
                }

                if (lastRole == "user")
                {
                    if (ageS < 300.0)
                    {
                        if (_lastTurnFingerprint != fpKey)
                        {
                            _lastTurnFingerprint = fpKey;
                            _lastTurnStartedUtc = lastEntryUtc;
                            _syntheticSeq++;
                        }
                        snap.State = "thinking";
                        snap.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - _lastTurnStartedUtc).TotalSeconds);
                        snap.RequestSeq = _syntheticSeq;
                    }
                    else
                    {
                        snap.State = "idle";
                        snap.IdleSeconds = ageS;
                    }
                }
                else if (lastRole == "assistant")
                {
                    if ((lastBlockType == "tool_use" || lastStopReason == "tool_use") && ageS < 240.0)
                    {
                        snap.State = "tool";
                        snap.Tool = lastToolName;
                        snap.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - _lastTurnStartedUtc).TotalSeconds);
                        snap.RequestSeq = _syntheticSeq;
                    }
                    else if (lastBlockType == "thinking" && string.IsNullOrEmpty(lastStopReason) && ageS < 240.0)
                    {
                        snap.State = "thinking";
                        snap.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - _lastTurnStartedUtc).TotalSeconds);
                        snap.RequestSeq = _syntheticSeq;
                    }
                    else if (string.IsNullOrEmpty(lastStopReason) && ageS < 8.0)
                    {
                        snap.State = "writing";
                        snap.Snippet = lastTextSnippet;
                        snap.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - _lastTurnStartedUtc).TotalSeconds);
                        snap.RequestSeq = _syntheticSeq;
                    }
                    else
                    {
                        snap.State = "done";
                        snap.Snippet = lastTextSnippet;
                        snap.IdleSeconds = ageS;
                        snap.ElapsedSeconds = Math.Max(0.0, (lastEntryUtc - _lastTurnStartedUtc).TotalSeconds);
                        snap.RequestSeq = Math.Max(1, _syntheticSeq);
                    }
                }
            }
            catch { }
            return snap;
        }

        private string ReadCustomTitle(string jsonlPath)
        {
            try
            {
                if (!jsonlPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return "";
                string ctPath = Path.Combine(jsonlPath.Substring(0, jsonlPath.Length - 6), "custom-title.json");
                if (!File.Exists(ctPath)) return "";
                using (var fs = new FileStream(ctPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    var obj = _json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    if (obj != null)
                    {
                        string ct = GetStr(obj, "customTitle");
                        if (!string.IsNullOrEmpty(ct)) return ct.Trim();
                    }
                }
            }
            catch { }
            return "";
        }

        private static string[] ReadTailLines(string path, int maxBytes)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (len <= 0) return new string[0];
                    long start = Math.Max(0, len - maxBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    byte[] buf = new byte[len - start];
                    int read = fs.Read(buf, 0, buf.Length);
                    string text = Encoding.UTF8.GetString(buf, 0, read);
                    if (start > 0)
                    {
                        int nl = text.IndexOf('\n');
                        if (nl >= 0 && nl + 1 < text.Length)
                            text = text.Substring(nl + 1);
                    }
                    return text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                }
            }
            catch
            {
                return new string[0];
            }
        }

        private static void ExtractContentInfo(Dictionary<string, object> msg, out string lastType, out string toolName, out string textSnippet)
        {
            lastType = "";
            toolName = "";
            textSnippet = "";
            if (!msg.ContainsKey("content") || msg["content"] == null) return;

            var s = msg["content"] as string;
            if (s != null)
            {
                lastType = "text";
                textSnippet = s.Trim();
                return;
            }

            var arr = msg["content"] as object[];
            if (arr == null) return;

            var sb = new StringBuilder();
            foreach (object item in arr)
            {
                var blk = item as Dictionary<string, object>;
                if (blk == null) continue;
                string bt = GetStr(blk, "type");
                if (!string.IsNullOrEmpty(bt)) lastType = bt;
                if (bt == "tool_use")
                {
                    string nm = GetStr(blk, "name");
                    if (!string.IsNullOrEmpty(nm)) toolName = nm;
                }
                else if (bt == "text")
                {
                    string t = GetStr(blk, "text");
                    if (!string.IsNullOrEmpty(t)) sb.Append(t);
                }
            }
            textSnippet = sb.ToString().Trim();
        }

        private static string ExtractCleanUserText(Dictionary<string, object> msg)
        {
            if (!msg.ContainsKey("content") || msg["content"] == null) return "";
            var rawTexts = new List<string>();
            var s = msg["content"] as string;
            if (s != null)
            {
                rawTexts.Add(s);
            }
            else
            {
                var arr = msg["content"] as object[];
                if (arr != null)
                {
                    foreach (object item in arr)
                    {
                        var blk = item as Dictionary<string, object>;
                        if (blk != null && GetStr(blk, "type") == "text")
                        {
                            string t = GetStr(blk, "text");
                            if (!string.IsNullOrEmpty(t)) rawTexts.Add(t);
                        }
                    }
                }
            }

            for (int i = rawTexts.Count - 1; i >= 0; i--)
            {
                string cleaned = XmlBlockRegex.Replace(rawTexts[i], " ");
                cleaned = MultiSpaceRegex.Replace(cleaned, " ").Trim();
                if (!string.IsNullOrEmpty(cleaned))
                    return cleaned.Length > 100 ? cleaned.Substring(0, 100) : cleaned;
            }
            return "";
        }

        private static string GetStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        private static bool TryParseIsoUtc(string s, out DateTime dtUtc)
        {
            dtUtc = DateTime.MinValue;
            if (string.IsNullOrEmpty(s)) return false;
            return DateTime.TryParse(
                s,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out dtUtc);
        }
    }
}
