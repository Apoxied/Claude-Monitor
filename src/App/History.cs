using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>One saved change to a Claude file: the whole text before and after, so it can be undone later.</summary>
    sealed class Change
    {
        public string Id, File, Before, After, Summary;
        public DateTime When;
        public int ScoreBefore = -1, ScoreAfter = -1;
    }

    /// <summary>
    /// Every save to Claude's files, kept in data\changes.json (the newest 100). It outlives the program, so a change that
    /// later turns out to make things worse can still be found, read and undone.
    /// </summary>
    static class Changes
    {
        const int Kept = 100;
        static readonly object Gate = new object();
        static string Store { get { return Path.Combine(Paths.Data, "changes.json"); } }

        public static List<Change> All()
        {
            lock (Gate) return Load();
        }

        static List<Change> Load()
        {
            var list = new List<Change>();
            var items = Json.ParseObject(Paths.ReadOrEmpty(Store)).List("changes");
            if (items == null) return list;
            foreach (JObject o in items.OfType<JObject>())
            {
                DateTime when;
                DateTime.TryParse(o.Str("when"), CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
                list.Add(new Change
                {
                    Id = o.Str("id"), File = o.Str("file"), Before = o.Str("before"), After = o.Str("after"), Summary = o.Str("summary"),
                    When = when, ScoreBefore = (int)o.Num("scoreBefore", -1), ScoreAfter = (int)o.Num("scoreAfter", -1),
                });
            }
            return list;
        }

        static void Write(List<Change> list)
        {
            var items = new List<object>();
            foreach (Change c in list.Skip(Math.Max(0, list.Count - Kept)))
            {
                var o = new JObject();
                o["id"] = c.Id; o["when"] = c.When.ToString("s", CultureInfo.InvariantCulture); o["file"] = c.File; o["summary"] = c.Summary;
                o["scoreBefore"] = (long)c.ScoreBefore; o["scoreAfter"] = (long)c.ScoreAfter;
                o["before"] = c.Before; o["after"] = c.After;
                items.Add(o);
            }
            var root = new JObject();
            root["changes"] = items;
            Paths.WriteWhole(Store, Json.Write(root));
        }

        /// <summary>Lists a save. Returns its id, or null when the text did not change.</summary>
        public static string Record(string file, string before, string after, string why)
        {
            if (Same(before, after)) return null;
            var c = new Change { Id = Guid.NewGuid().ToString("N"), File = file, Before = before, After = after, When = DateTime.Now };
            string what = Describe(before, after);
            c.Summary = why == null ? what : why + ". " + what;
            try { lock (Gate) { var list = Load(); list.Add(c); Write(list); } }
            catch (IOException e) { Log.Write("history", "not kept: " + e.Message); }
            return c.Id;
        }

        /// <summary>Adds the efficiency score before and after a change, worked out once the file was saved.</summary>
        public static void Score(string id, int before, int after)
        {
            try
            {
                lock (Gate)
                {
                    var list = Load();
                    Change c = list.FirstOrDefault(x => x.Id == id);
                    if (c == null) return;
                    c.ScoreBefore = before; c.ScoreAfter = after;
                    Write(list);
                }
            }
            catch (IOException e) { Log.Write("history", "score not kept: " + e.Message); }
        }

        /// <summary>True while the file still holds exactly what the change left in it.</summary>
        public static bool StillAsLeft(Change c) { return Same(Paths.ReadOrEmpty(c.File), c.After); }

        /// <summary>Puts the file back as it was before the change. The undoing is itself a change, so it can be undone too.</summary>
        public static void Undo(Change c)
        {
            ClaudeFiles.Save(c.File, c.Before, "Undid the change of " + Clock.Stamp(c.When));
        }

        static bool Same(string a, string b) { return a.Replace("\r\n", "\n").TrimEnd() == b.Replace("\r\n", "\n").TrimEnd(); }

        /// <summary>The change in plain words: settings by name and value for JSON, lines for anything else.</summary>
        public static string Describe(string before, string after)
        {
            string ignored;
            var a = (before.Trim() == "" ? new JObject() : Json.TryParse(before, out ignored)) as JObject;
            var b = Json.TryParse(after, out ignored) as JObject;
            var parts = new List<string>();
            if (a != null && b != null)
            {
                Dictionary<string, string> was = Flat(a), now = Flat(b);
                foreach (var kv in now)
                {
                    string old;
                    if (!was.TryGetValue(kv.Key, out old)) parts.Add("Added " + kv.Key + " = " + Cut(kv.Value, 40));
                    else if (old != kv.Value) parts.Add("Changed " + kv.Key + " from " + Cut(old, 30) + " to " + Cut(kv.Value, 30));
                }
                foreach (string key in was.Keys.Where(k => !now.ContainsKey(k))) parts.Add("Took out " + key);
            }
            else
            {
                HashSet<string> was = Lines(before), now = Lines(after);
                foreach (string line in now.Where(l => !was.Contains(l))) parts.Add("Added \"" + Cut(line, 70) + "\"");
                foreach (string line in was.Where(l => !now.Contains(l))) parts.Add("Took out \"" + Cut(line, 70) + "\"");
            }
            if (parts.Count == 0) return "Spacing only";
            return string.Join("; ", parts.Take(4)) + (parts.Count > 4 ? "; and " + (parts.Count - 4) + " more" : "");
        }

        static Dictionary<string, string> Flat(JObject o)
        {
            var into = new Dictionary<string, string>();
            Flat(o, "", into);
            return into;
        }

        static void Flat(JObject o, string prefix, Dictionary<string, string> into)
        {
            foreach (string key in o.Keys)
            {
                var inner = o[key] as JObject;
                if (inner != null && inner.Count > 0) Flat(inner, prefix + key + ".", into);
                else into[prefix + key] = Json.Write(o[key]).Replace("\n", " ");
            }
        }

        static HashSet<string> Lines(string text)
        {
            return new HashSet<string>(text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        }

        static string Cut(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "..."; }
    }

    /// <summary>The change history: every save, newest first, with what it changed, what it did to the score, and an undo.</summary>
    sealed class HistoryForm : Form
    {
        const int W = 720, H = 520;
        readonly ListBox list;
        readonly Label detail;
        readonly Func<string, bool> unsaved;

        /// <summary>True once a change was undone, so the editor can show the file as it now is.</summary>
        public bool Changed;

        /// <param name="unsavedIn">Tells whether the editor holds unsaved text for a file; such a file is not touched.</param>
        public HistoryForm(Func<string, bool> unsavedIn)
        {
            unsaved = unsavedIn;
            Theme.Window(this, "Change history", W, H);
            ShowInTaskbar = false; MinimizeBox = false;
            Ui.Label(this, "Change history", 28, 20, 400, 34, Theme.Head(21f));
            Ui.Label(this, "Every save to Claude's files, newest first, kept after " + Brand.Name + " closes (the last 100). Pick one to read it; undo it if it made things worse.", 28, 56, W - 56, 40, null, Theme.Muted);
            list = Ui.List(this, 28, 102, W - 56, 280, 48, DrawRow);
            list.SelectedIndexChanged += delegate { Show(); };
            detail = Ui.Label(this, "", 28, 392, W - 56, 64, Theme.Body(12f));
            Ui.Button(this, "Undo this change", W - 28 - 100 - 12 - 170, 466, 170, 34, delegate { UndoChosen(); }, true);
            Ui.Button(this, "Close", W - 28 - 100, 466, 100, 34, delegate { Close(); });
            Fill();
        }

        void Fill()
        {
            List<Change> all = Changes.All();
            all.Reverse();
            Ui.Refill(list, all, c => c.Id);
            if (all.Count == 0) detail.Text = "Nothing saved yet. Each time a Claude file is saved here, the change is listed with what it did to the efficiency score.";
        }

        Change Chosen { get { return list.SelectedItem as Change; } }

        new void Show()
        {
            Change c = Chosen;
            if (c == null) return;
            detail.Text = c.Summary + "\n" + Path.GetFileName(c.File) + ", saved " + Clock.Stamp(c.When) + ".   " + Characters(c) + "." +
                          (c.ScoreBefore >= 0 && c.ScoreAfter >= 0 ? "   Efficiency " + c.ScoreBefore + " before, " + c.ScoreAfter + " after." : "");
        }

        void UndoChosen()
        {
            Change c = Chosen;
            if (c == null) return;
            string name = Path.GetFileName(c.File);
            if (unsaved(c.File)) { Ask.Tell(this, "Save first", name + " has unsaved text in the editor. Save it or undo it, then undo this change."); return; }
            bool clean = Changes.StillAsLeft(c);
            bool go = clean
                ? Ask.Yes(this, "Undo this change?", name + " goes back to how it was before " + Clock.Stamp(c.When) + ". It is saved at once, and the undo is listed here too, so it can be taken back.", "Undo change")
                : Ask.Yes(this, "The file changed since", name + " was saved again after this change. Undoing it puts back the whole file as it was before " + Clock.Stamp(c.When) + ", which also takes out the later changes.", "Put it back");
            if (!go) return;
            try { Changes.Undo(c); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Ask.Tell(this, "Not undone", e.Message); return; }
            Changed = true;
            Fill();
        }

        /// <summary>How much longer or shorter the change left the file, in characters.</summary>
        static string Characters(Change c)
        {
            int delta = c.After.Replace("\r\n", "\n").Length - c.Before.Replace("\r\n", "\n").Length;
            return delta == 0 ? "Same length" : (delta > 0 ? "+" : "") + delta.ToString("N0") + " characters";
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var c = (Change)list.Items[e.Index];
            bool chosen = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Field, Theme.Accent, 0.16f) : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            int pad = Theme.S(Theme.Pad + 4), half = e.Bounds.Height / 2;
            int delta = c.ScoreBefore >= 0 && c.ScoreAfter >= 0 ? c.ScoreAfter - c.ScoreBefore : 0;
            string score = c.ScoreBefore < 0 || c.ScoreAfter < 0 ? "" : delta == 0 ? "score same" : (delta > 0 ? "+" : "") + delta + " efficiency";
            int scoreWidth = Theme.S(120);
            var top = new Rectangle(e.Bounds.X + pad, e.Bounds.Y + Theme.S(4), e.Bounds.Width - 2 * pad - scoreWidth, half - Theme.S(4));
            var bottom = new Rectangle(e.Bounds.X + pad, e.Bounds.Y + half, e.Bounds.Width - 2 * pad, half - Theme.S(4));
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            string head = Clock.Short(c.When) + "    " + Path.GetFileName(c.File);
            TextRenderer.DrawText(e.Graphics, head, Theme.Body(12.5f, FontStyle.Bold), top, Theme.Text, flags);
            int used = TextRenderer.MeasureText(e.Graphics, head, Theme.Body(12.5f, FontStyle.Bold)).Width + Theme.S(14);
            TextRenderer.DrawText(e.Graphics, Characters(c), Theme.Body(12f), new Rectangle(top.X + used, top.Y, Math.Max(0, top.Width - used), top.Height), Theme.Muted, flags);
            TextRenderer.DrawText(e.Graphics, score, Theme.Body(12f, FontStyle.Bold), new Rectangle(top.Right, top.Y, scoreWidth, top.Height),
                delta > 0 ? Theme.Good : delta < 0 ? Theme.Bad : Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, c.Summary, Theme.Body(12f), bottom, Theme.Muted, flags);
        }
    }
}
