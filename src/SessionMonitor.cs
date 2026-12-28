using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ClawdPet
{
    internal sealed class ClawdTaskItem
    {
        public string SessionKey = "default";
        public bool Active = false;
        public string State = "idle"; // idle | thinking | tool | writing | done | error
        public string Title = "Claude";
        public string Tool = "";
        public string Snippet = "";
        public string Suggestion = "";
        public double ElapsedSeconds = 0.0;
        public double IdleSeconds = 0.0;
        public long RequestSeq = 0;

        // Display fields enriched by ClawdPetWindow
        public string InlineIcon = "";
        public string IconColor = "#30D158";
        public string Subtitle = "";
        public bool UseShimmer = false;
    }

    internal sealed class SessionSnapshot
    {
        public string State = "idle";
        public string Title = "";
        public string Tool = "";
        public string Snippet = "";
        public string Suggestion = "";
        public double ElapsedSeconds = 0.0;
        public double IdleSeconds = 0.0;
        public long RequestSeq = 0;
        public List<ClawdTaskItem> Sessions = new List<ClawdTaskItem>();
    }

    /// <summary>
    /// Zero-config live multi-session monitor for official Claude Desktop &amp; Claude Code.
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

        private sealed class LocalTrack
        {
            public DateTime TurnStartedUtc = DateTime.MinValue;
            public string LastFingerprint = "";
            public long Seq = 0;
        }

        private readonly Dictionary<string, LocalTrack> _tracks = new Dictionary<string, LocalTrack>(StringComparer.OrdinalIgnoreCase);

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

        private static ClawdTaskItem ParseTaskDict(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var item = new ClawdTaskItem();
            if (d.ContainsKey("skey") && d["skey"] != null) item.SessionKey = d["skey"].ToString();
            if (d.ContainsKey("active") && d["active"] != null) bool.TryParse(d["active"].ToString(), out item.Active);
            if (d.ContainsKey("state") && d["state"] != null) item.State = d["state"].ToString();
            string t = (d.ContainsKey("title") && d["title"] != null) ? d["title"].ToString() : "";
            string pr = (d.ContainsKey("prompt") && d["prompt"] != null) ? d["prompt"].ToString() : "";
            item.Title = !string.IsNullOrWhiteSpace(t) ? t.Trim() : (!string.IsNullOrWhiteSpace(pr) ? pr.Trim() : "Claude");
            if (d.ContainsKey("tool") && d["tool"] != null) item.Tool = d["tool"].ToString();
            if (d.ContainsKey("snippet") && d["snippet"] != null) item.Snippet = d["snippet"].ToString();
            if (d.ContainsKey("suggestion") && d["suggestion"] != null) item.Suggestion = d["suggestion"].ToString();
            if (d.ContainsKey("elapsed_s") && d["elapsed_s"] != null)
                double.TryParse(d["elapsed_s"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out item.ElapsedSeconds);
            if (d.ContainsKey("idle_s") && d["idle_s"] != null)
                double.TryParse(d["idle_s"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out item.IdleSeconds);
            if (d.ContainsKey("req_id") && d["req_id"] != null)
                long.TryParse(d["req_id"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out item.RequestSeq);
            if (item.State == "thinking" || item.State == "tool" || item.State == "writing")
                item.Active = true;
            return item;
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

                    if (d.ContainsKey("sessions"))
                    {
                        var arrObj = d["sessions"] as object[];
                        var arrList = d["sessions"] as ArrayList;
                        if (arrObj != null)
                        {
                            for (int i = 0; i < arrObj.Length; i++)
                            {
                                var item = ParseTaskDict(arrObj[i] as Dictionary<string, object>);
                                if (item != null) snap.Sessions.Add(item);
                            }
                        }
                        else if (arrList != null)
                        {
                            for (int i = 0; i < arrList.Count; i++)
                            {
                                var item = ParseTaskDict(arrList[i] as Dictionary<string, object>);
                                if (item != null) snap.Sessions.Add(item);
                            }
                        }
                    }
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

                var candidates = new List<KeyValuePair<DateTime, string>>();

                // Scan 1 level deep (projects/<project>/*.jsonl) so subagent jsonls never hijack main sessions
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
                            if ((DateTime.UtcNow - mt).TotalSeconds <= 7200.0)
                                candidates.Add(new KeyValuePair<DateTime, string>(mt, fp));
                        }
                        catch { }
                    }
                }

                if (candidates.Count == 0)
                    return snap;

                candidates.Sort((a, b) => b.Key.CompareTo(a.Key));
                int scanLimit = Math.Min(8, candidates.Count);

                var items = new List<ClawdTaskItem>();
                for (int c = 0; c < scanLimit; c++)
                {
                    var item = InspectSingleJsonl(candidates[c].Value, candidates[c].Key);
                    if (item != null && item.State != "idle")
                        items.Add(item);
                }

                // Sort matching Codex priority: error (1) > review/done (2) > running (3), newest first
                items.Sort((a, b) =>
                {
                    int pa = PriorityOf(a);
                    int pb = PriorityOf(b);
                    if (pa != pb) return pa.CompareTo(pb);
                    return a.IdleSeconds.CompareTo(b.IdleSeconds);
                });

                snap.Sessions = items;
                if (items.Count > 0)
                {
                    var top = items[0];
                    snap.State = top.State;
                    snap.Title = top.Title;
                    snap.Tool = top.Tool;
                    snap.Snippet = top.Snippet;
                    snap.Suggestion = top.Suggestion;
                    snap.ElapsedSeconds = top.ElapsedSeconds;
                    snap.IdleSeconds = top.IdleSeconds;
                    snap.RequestSeq = top.RequestSeq;
                }
            }
            catch { }
            return snap;
        }

        private static int PriorityOf(ClawdTaskItem x)
        {
            if (x.State == "error") return 1;
            if (!x.Active) return 2;
            return 3;
        }

        private ClawdTaskItem InspectSingleJsonl(string jsonlPath, DateTime mtimeUtc)
        {
            double fileAgeS = Math.Max(0.0, (DateTime.UtcNow - mtimeUtc).TotalSeconds);
            string customTitle = ReadCustomTitle(jsonlPath);
            string[] tailLines = ReadTailLines(jsonlPath, 65536);

            string fallbackPrompt = "";
            string lastRole = "";
            string lastBlockType = "";
            string lastToolName = "";
            string lastTextSnippet = "";
            string lastStopReason = "";
            string lastUuid = "";
            DateTime lastEntryUtc = mtimeUtc;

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
                if (recType == "queue-operation" && string.IsNullOrEmpty(fallbackPrompt))
                {
                    string qc = CleanUserDisplayText(GetStr(obj, "content"));
                    if (!string.IsNullOrEmpty(qc)) fallbackPrompt = qc;
                    continue;
                }

                var msg = obj.ContainsKey("message") ? (obj["message"] as Dictionary<string, object>) : null;
                if (msg == null) continue;

                string role = GetStr(msg, "role");
                if (role != "user" && role != "assistant") continue;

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

                if (role == "user" && string.IsNullOrEmpty(fallbackPrompt))
                {
                    string p = ExtractCleanUserText(msg);
                    if (!string.IsNullOrEmpty(p))
                        fallbackPrompt = p;
                }

                if (!string.IsNullOrEmpty(lastRole) && !string.IsNullOrEmpty(fallbackPrompt))
                    break;
            }

            if (string.IsNullOrEmpty(lastRole))
                return null;

            double entryAgeS = Math.Max(0.0, (DateTime.UtcNow - lastEntryUtc).TotalSeconds);
            double ageS = Math.Min(fileAgeS, entryAgeS);

            string skey = Path.GetFileNameWithoutExtension(jsonlPath);
            LocalTrack tr;
            if (!_tracks.TryGetValue(skey, out tr))
            {
                tr = new LocalTrack { TurnStartedUtc = lastEntryUtc, LastFingerprint = lastUuid, Seq = 1 };
                _tracks[skey] = tr;
            }

            var item = new ClawdTaskItem
            {
                SessionKey = skey,
                Title = !string.IsNullOrEmpty(customTitle) ? customTitle : (!string.IsNullOrEmpty(fallbackPrompt) ? fallbackPrompt : "Claude"),
            };

            if (lastRole == "user")
            {
                if (ageS < 300.0)
                {
                    if (tr.LastFingerprint != lastUuid)
                    {
                        tr.LastFingerprint = lastUuid;
                        tr.TurnStartedUtc = lastEntryUtc;
                        tr.Seq++;
                    }
                    item.Active = true;
                    item.State = "thinking";
                    item.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - tr.TurnStartedUtc).TotalSeconds);
                    item.RequestSeq = tr.Seq;
                }
                else
                {
                    item.State = "idle";
                    item.IdleSeconds = ageS;
                }
            }
            else if (lastRole == "assistant")
            {
                // Mid-turn tool_use stays spinning (*) instead of flashing green checkmark between tool steps
                if ((lastBlockType == "tool_use" || lastStopReason == "tool_use") && ageS < 240.0)
                {
                    item.Active = true;
                    item.State = "tool";
                    item.Tool = string.IsNullOrEmpty(lastToolName) ? "tool" : lastToolName;
                    item.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - tr.TurnStartedUtc).TotalSeconds);
                    item.RequestSeq = tr.Seq;
                }
                else if (lastBlockType == "thinking" && string.IsNullOrEmpty(lastStopReason) && ageS < 240.0)
                {
                    item.Active = true;
                    item.State = "thinking";
                    item.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - tr.TurnStartedUtc).TotalSeconds);
                    item.RequestSeq = tr.Seq;
                }
                else if (string.IsNullOrEmpty(lastStopReason) && ageS < 8.0)
                {
                    item.Active = true;
                    item.State = "writing";
                    item.Snippet = lastTextSnippet;
                    item.ElapsedSeconds = Math.Max(0.0, (DateTime.UtcNow - tr.TurnStartedUtc).TotalSeconds);
                    item.RequestSeq = tr.Seq;
                }
                else
                {
                    if (tr.LastFingerprint != lastUuid && !string.IsNullOrEmpty(lastUuid))
                    {
                        tr.LastFingerprint = lastUuid;
                        tr.Seq++;
                    }
                    item.Active = false;
                    item.State = "done";
                    item.Snippet = lastTextSnippet;
                    item.IdleSeconds = ageS;
                    item.ElapsedSeconds = Math.Max(0.0, (lastEntryUtc - tr.TurnStartedUtc).TotalSeconds);
                    item.RequestSeq = Math.Max(1, tr.Seq);
                }
            }

            return item;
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

        private static string CleanUserDisplayText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string cleaned = XmlBlockRegex.Replace(raw, " ");
            cleaned = MultiSpaceRegex.Replace(cleaned, " ").Trim();
            string low = cleaned.ToLowerInvariant();
            const string queuedPrefix = "the user sent a new message while you were working:";
            if (low.StartsWith(queuedPrefix))
            {
                cleaned = cleaned.Substring(queuedPrefix.Length).Trim();
                foreach (string cut in new[] { "This is how Claude", "Please address", "Consider this", "Respond to" })
                {
                    int ci = cleaned.IndexOf(cut, StringComparison.Ordinal);
                    if (ci > 0) cleaned = cleaned.Substring(0, ci).Trim();
                }
                low = cleaned.ToLowerInvariant();
            }
            if (string.IsNullOrEmpty(cleaned) || low == "tool loaded." || low == "tool loaded")
                return "";
            if (low.StartsWith("this session is being continued from a previous conversation"))
                return "";
            return cleaned.Length > 100 ? cleaned.Substring(0, 100) : cleaned;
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
                string cleaned = CleanUserDisplayText(rawTexts[i]);
                if (!string.IsNullOrEmpty(cleaned))
                    return cleaned;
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
