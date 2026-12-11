using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ClaudeMonitor
{
    /// <summary>A copy of the user's Claude files that they called their defaults, kept under data\defaults.</summary>
    static class Defaults
    {
        static string Folder { get { return Path.Combine(Paths.Data, "defaults"); } }
        static string Index { get { return Paths.In("defaults", "index.json"); } }

        public static bool Exist { get { return File.Exists(Path.Combine(Folder, "index.json")); } }

        /// <summary>Copies every Claude file that exists. Returns how many were kept.</summary>
        public static int Keep()
        {
            var index = new JObject();
            int n = 0;
            foreach (ClaudeFile f in ClaudeFiles.All().Where(f => File.Exists(f.Path)))
            {
                string name = (n++).ToString("00") + "-" + Path.GetFileName(f.Path);
                File.Copy(f.Path, Paths.In("defaults", name), true);
                index[name] = f.Path;
            }
            Paths.WriteWhole(Index, Json.Write(index));
            Log.Write("defaults", "kept " + n + " files");
            return n;
        }

        /// <summary>Puts every kept file back where it came from. Each file replaced is backed up first.</summary>
        public static int Restore()
        {
            JObject index = Json.ParseObject(Paths.ReadOrEmpty(Index));
            int n = 0;
            foreach (string name in index.Keys)
            {
                string copy = Path.Combine(Folder, name);
                if (!File.Exists(copy)) continue;
                ClaudeFiles.Save(index.Str(name), File.ReadAllText(copy), "Restored your defaults");
                n++;
            }
            return n;
        }
    }

    /// <summary>The editor for Claude's files: the text on the left, the catalog of known settings and rules on the right.</summary>
    sealed class SettingsPage : Page
    {
        const string RulesHeading = "## Efficiency rules";
        const int DotZone = 30;         // the strip at the left of a catalog row where a click adds or takes out the entry

        readonly ComboBox files, groups, choices;
        readonly TextBox editor, search, value;
        readonly ListBox list;
        readonly Label note, about, valueLabel, state, scoreText;
        readonly Btn undoButton;
        readonly Meter meter;
        readonly Timer debounce = new Timer { Interval = 350 };
        readonly ToolTip hint = new ToolTip();

        ClaudeFile file;
        string onDisk = "";             // the file as it was opened or last saved, with Windows line ends
        JObject parsed;                 // the editor's text as JSON, or null when the file is not JSON or does not parse
        string parseError;
        bool loading, picking;

        /// <summary>Text typed into a Claude file and not saved yet. An automatic update waits while there is any.</summary>
        public static volatile bool Unsaved;
        bool dirty { get { return Unsaved; } set { Unsaved = value; } }
        int savedScore = -1;
        int pass;                       // counts the scorings, so a slow one that ends after a newer one is dropped
        string scoreFor;                // the change just saved, waiting for its score after the save
        int scoreBefore = -1;

        // What each entry would do to the score if its dot were clicked now, and what each group still has to give.
        Dictionary<Entry, int> effects = new Dictionary<Entry, int>();

        /// <summary>A line of the groups box: the group, and the points its missing entries would add together.</summary>
        sealed class Group
        {
            public Category Cat;        // null for "All groups"
            public int Gain;
            public override string ToString() { return (Cat == null ? "All groups" : Cat.Name) + (Gain > 0 ? "   (+" + Gain + " available)" : ""); }
        }

        // One step of undo is one added or removed entry, or one burst of typing; Ctrl+Z and Ctrl+Y walk them.
        struct Snapshot { public string Text; public int Caret; }
        readonly List<Snapshot> undo = new List<Snapshot>(), redo = new List<Snapshot>();
        string shown = "";
        int shownCaret;
        DateTime lastTyped;
        bool typing, applying;

        public SettingsPage(MainForm main) : base(main, "Scripts", "Claude's own files. Click a dot on the right to add a setting or rule; click it again to take it out.")
        {
            files = Ui.Combo(this, Left0, Top0, 250, new string[0], 0);
            files.SelectedIndexChanged += delegate { if (!loading) Open((ClaudeFile)files.SelectedItem); };
            Ui.Button(this, "Open other...", Left0 + 260, Top0 - 1, 100, 30, delegate { OpenOther(); });
            Ui.Button(this, "My defaults", Left0 + 370, Top0 - 1, 100, 30, delegate(object s, EventArgs e) { DefaultsMenu((Control)s); });
            Ui.Button(this, "History", Left0 + 480, Top0 - 1, 80, 30, delegate { ShowHistory(); });
            undoButton = Ui.Button(this, "Undo", Left0 + 570, Top0 - 1, 78, 30, delegate { Walk(undo, redo); });
            Ui.Button(this, "Save", Left0 + Wide - 96, Top0 - 1, 96, 30, delegate { Save(); }, true);
            hint.SetToolTip(undoButton, "Takes back the last change, one at a time (Ctrl+Z). Ctrl+Y puts it back.");
            note = Ui.Label(this, "", Left0, Top0 + 34, Wide, 20, Theme.Body(12f), Theme.Muted);


            editor = Ui.Field(this, Left0, Top0 + 62, 440, 416, true);
            editor.Font = Theme.Mono(13f); editor.ScrollBars = ScrollBars.Both; editor.WordWrap = false; editor.AcceptsTab = true; editor.AcceptsReturn = true; editor.MaxLength = 0; editor.HideSelection = false;
            editor.TextChanged += delegate { if (!loading && !applying) Typed(); };
            editor.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.S) { Save(); e.SuppressKeyPress = true; }
                if (e.Control && e.KeyCode == Keys.A) { editor.SelectAll(); e.SuppressKeyPress = true; }
                if (e.Control && e.KeyCode == Keys.Z) { Walk(undo, redo); e.SuppressKeyPress = true; }
                if (e.Control && e.KeyCode == Keys.Y) { Walk(redo, undo); e.SuppressKeyPress = true; }
            };

            int cx = Left0 + 454, cw = Wide - 454;
            search = Ui.Field(this, cx, Top0 + 62, cw, 26);
            SetCue(search, "Search settings and rules");
            search.TextChanged += delegate { FillList(); };
            groups = Ui.Combo(this, cx, Top0 + 94, cw, new string[0], 0);
            groups.SelectedIndexChanged += delegate
            {
                var chosen = groups.SelectedItem as Group;
                hint.SetToolTip(groups, chosen == null || chosen.Cat == null ? "Every group of settings and rules that fits this file. The number is what adding everything it lacks would add to the score." : chosen.Cat.About);
                if (!loading) FillList();
            };
            list = Ui.List(this, cx, Top0 + 128, cw, 152, 26, DrawEntry);
            list.SelectedIndexChanged += delegate { Pick(); };
            list.MouseDown += delegate(object s, MouseEventArgs e)
            {
                int i = list.IndexFromPoint(e.Location);
                if (e.Button == MouseButtons.Left && i >= 0 && e.X < Theme.S(DotZone)) Toggle((Entry)list.Items[i]);
            };
            list.MouseMove += delegate(object s, MouseEventArgs e) { list.Cursor = e.X < Theme.S(DotZone) && list.IndexFromPoint(e.Location) >= 0 ? Cursors.Hand : Cursors.Default; };
            list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Space && list.SelectedItem != null) { Toggle((Entry)list.SelectedItem); e.SuppressKeyPress = true; } };
            hint.SetToolTip(list, "Click a dot (or press Space) to add the entry to the file, or to take it out.");

            valueLabel = Ui.Label(this, "Value", cx, Top0 + 291, 46, 24, null, Theme.Muted);
            value = Ui.Field(this, cx + 48, Top0 + 288, cw - 48, 26);
            value.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { TakeValue(); e.SuppressKeyPress = true; } };
            value.Leave += delegate { TakeValue(); };
            choices = Ui.Combo(this, cx + 48, Top0 + 288, cw - 48, new string[0], 0);
            choices.SelectedIndexChanged += delegate { TakeValue(); };
            hint.SetToolTip(value, "For a setting the file already has, Enter puts the new value in. For one it lacks, the dot adds it with this value.");
            about = Ui.Label(this, "", cx, Top0 + 324, cw, 154, Theme.Body(12f));

            Ui.Label(this, "Efficiency", Left0, Top0 + 490, 76, 22, Theme.Body(13f, FontStyle.Bold));
            meter = new Meter { Bounds = new Rectangle(Theme.S(Left0 + 84), Theme.S(Top0 + 495), Theme.S(380), Theme.S(14)), Baseline = -1 };
            Controls.Add(meter);
            scoreText = Ui.Label(this, "", Left0 + 476, Top0 + 490, Wide - 476, 22, Theme.Body(13f, FontStyle.Bold));
            state = Ui.Label(this, "", Left0, Top0 + 516, Wide, 22, Theme.Body(12f), Theme.Muted);

            debounce.Tick += delegate { debounce.Stop(); Rescore(); };
            Disposed += delegate { debounce.Dispose(); hint.Dispose(); };
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, string lParam);

        /// <summary>Grey prompt text in an empty field (EM_SETCUEBANNER).</summary>
        static void SetCue(TextBox box, string text) { box.HandleCreated += delegate { SendMessage(box.Handle, 0x1501, (IntPtr)1, text); }; }

        public override void Reload()
        {
            if (file != null) return;
            loading = true;
            files.Items.Clear();
            foreach (ClaudeFile f in ClaudeFiles.All()) files.Items.Add(f);
            files.SelectedIndex = 0;
            loading = false;
            Open((ClaudeFile)files.SelectedItem);
        }

        /// <summary>Asks before unsaved text is left behind.</summary>
        public bool MayLeave()
        {
            return !dirty || Ask.Yes(FindForm(), "Leave without saving?", "Your changes to " + Path.GetFileName(file.Path) + " have not been saved.", "Leave", "Stay");
        }

        static string Windows(string text) { return text.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

        void Open(ClaudeFile f)
        {
            file = f;
            loading = true;
            editor.WordWrap = !f.IsJson;
            onDisk = Windows(Paths.ReadOrEmpty(f.Path));
            editor.Text = onDisk;
            editor.Select(0, 0);
            shown = onDisk; shownCaret = 0; typing = false;
            undo.Clear(); redo.Clear();
            dirty = false;
            note.Text = f.Note;

            // Settings are offered for settings.json, rules for Markdown files, nothing for the other JSON files.
            groups.Items.Clear();
            groups.Items.Add(new Group());
            foreach (Category c in Catalog.Categories.Where(c => Applies(c.Id))) groups.Items.Add(new Group { Cat = c });
            effects = new Dictionary<Entry, int>();
            groups.SelectedIndex = 0;
            loading = false;
            savedScore = -1;
            // The file was just read from disk, so the saved score is its score. Another page has usually worked it out
            // already; if not, it is worked out here, since reading two small files is quicker than a frame of an empty bar.
            meter.Value = Efficiency.LastSaved >= 0 ? Efficiency.LastSaved : Efficiency.Saved().Score;
            UndoState();
            Rescore();
            FillList();
        }

        bool Applies(string categoryId)
        {
            bool rules = categoryId.StartsWith("rules-");
            if (!file.IsJson) return rules;
            return !rules && Path.GetFileName(file.Path).StartsWith("settings", StringComparison.OrdinalIgnoreCase);
        }

        static bool SamePath(string a, string b) { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }

        void OpenOther()
        {
            if (!MayLeave()) return;
            using (var pick = new OpenFileDialog { Title = "Open a Claude file", Filter = "Claude files (*.json;*.md)|*.json;*.md|All files|*.*", InitialDirectory = Paths.ClaudeDir })
            {
                if (pick.ShowDialog(FindForm()) != DialogResult.OK) return;
                var other = new ClaudeFile { Label = Path.GetFileName(pick.FileName), Path = pick.FileName, Note = "A file you opened yourself. Project settings (.claude\\settings.json) take the same keys as your own settings." };
                loading = true;
                files.Items.Add(other);
                files.SelectedItem = other;
                loading = false;
                Open(other);
            }
        }

        void DefaultsMenu(Control anchor)
        {
            var menu = new ContextMenuStrip { Font = Theme.Body(), BackColor = Theme.Field, ForeColor = Theme.Text, ShowImageMargin = false };
            menu.Items.Add("Keep the files as they are now as my defaults", null, delegate
            {
                if (dirty) { Ask.Tell(FindForm(), "Save first", "Save or undo your changes, then keep the files as your defaults."); return; }
                Ask.Tell(FindForm(), "Kept", Defaults.Keep() + " of Claude's files were copied. You can put them back at any time with \"Restore my defaults\".");
            });
            var restore = menu.Items.Add("Restore my defaults", null, delegate
            {
                if (!Ask.Yes(FindForm(), "Restore your defaults?", "Every file you kept is put back over the current one. The current files are backed up first, in the data folder.", "Restore")) return;
                Ask.Tell(FindForm(), "Restored", Defaults.Restore() + " files were put back.");
                Open(file);
            });
            restore.Enabled = Defaults.Exist;
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        void ShowHistory()
        {
            using (var window = new HistoryForm(path => dirty && SamePath(path, file.Path)))
            {
                window.ShowDialog(FindForm());
                if (window.Changed && !dirty) Open(file);
            }
        }

        // ---- undo, one change at a time ----

        /// <summary>Typing: the text before a burst of keys is kept once, so one Ctrl+Z takes back the whole burst.</summary>
        void Typed()
        {
            DateTime now = DateTime.Now;
            if (!typing || (now - lastTyped).TotalSeconds > 1.5) Keep(undo, shown, shownCaret);
            redo.Clear();
            typing = true; lastTyped = now;
            Track();
        }

        static void Keep(List<Snapshot> stack, string text, int caret)
        {
            stack.Add(new Snapshot { Text = text, Caret = caret });
            if (stack.Count > 200) stack.RemoveAt(0);
        }

        /// <summary>A change made by the page (an entry added or taken out): one step of undo, the cursor placed where it says.</summary>
        void Change(string text, int caret)
        {
            Keep(undo, editor.Text, editor.SelectionStart);
            redo.Clear();
            Put(text, caret);
        }

        /// <summary>Takes one step back (or forward again) and keeps the step it left on the other stack.</summary>
        void Walk(List<Snapshot> from, List<Snapshot> to)
        {
            if (from.Count == 0) return;
            Snapshot s = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            Keep(to, editor.Text, editor.SelectionStart);
            Put(s.Text, s.Caret);
        }

        void Put(string text, int caret)
        {
            typing = false;
            applying = true;
            editor.Text = text;
            applying = false;
            editor.Select(Math.Min(caret, editor.TextLength), 0);
            editor.ScrollToCaret();
            editor.Focus();
            Track();
        }

        void Track()
        {
            shown = editor.Text; shownCaret = editor.SelectionStart;
            dirty = shown != onDisk;
            UndoState();
            debounce.Stop(); debounce.Start();
        }

        void UndoState() { undoButton.Enabled = undo.Count > 0; undoButton.Invalidate(); }

        // ---- catalog ----

        void FillList()
        {
            if (file == null) return;
            var group = groups.SelectedItem as Group;
            var found = Catalog.Search(search.Text, group == null || group.Cat == null ? null : group.Cat.Id).Where(e => Applies(e.Cat)).ToList();
            object kept = list.SelectedItem;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Entry e in found) list.Items.Add(e);
            list.EndUpdate();
            if (found.Count == 0)
            {
                about.Text = groups.Items.Count <= 1 ? "The catalog covers settings.json and CLAUDE.md. This file can still be edited by hand." : "Nothing matches. Try fewer words.";
                about.Top = valueLabel.Top - Theme.S(3);
                valueLabel.Visible = value.Parent.Visible = choices.Visible = false;
                return;
            }
            list.SelectedIndex = Math.Max(0, kept == null ? 0 : found.IndexOf((Entry)kept));
        }

        /// <summary>The value an entry has in the editor's text right now, or null when it is not there.</summary>
        string Current(Entry e)
        {
            if (e.IsRule) return Regex.IsMatch(editor.Text, e.Detect, RegexOptions.IgnoreCase) ? "" : null;
            object v = parsed == null ? null : parsed.Path(e.Key);
            if (v == null) return null;
            return v is JObject || v is List<object> ? Json.Write(v).Replace("\n", " ") : v is bool ? ((bool)v ? "true" : "false") : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        void Pick()
        {
            var e = list.SelectedItem as Entry;
            if (e == null) return;
            string current = Current(e);
            int effect;
            effects.TryGetValue(e, out effect);
            string points = effect == 0 ? "" : (current == null ? " Adding it: " : " Taking it out: ") + (effect > 0 ? "+" : "") + effect + ".";
            string where = (current == null ? "Not in this file." : e.IsRule ? "In this file." : "In this file: " + Shorten(current, 24) + ".") + points;
            about.Text = e.IsRule ? e.Text + "\n\n" + where + "\nThe line:\n" + e.Value : e.Text + "\n\nDefault: " + e.Default + "\n" + where;
            // A rule has no value, so its text moves up into the value row's place.
            about.Top = Theme.S(e.IsRule ? Top0 + 288 : Top0 + 324);
            about.Height = Theme.S(e.IsRule ? 190 : 154);
            bool pickFromList = !e.IsRule && (e.Type == "choice" || e.Type == "bool");
            picking = true;
            valueLabel.Visible = !e.IsRule;
            value.Parent.Visible = !e.IsRule && !pickFromList;     // the box sits in a frame, which is what shows
            choices.Visible = pickFromList;
            if (pickFromList)
            {
                choices.Items.Clear();
                choices.Items.AddRange(e.Type == "bool" ? new object[] { "true", "false" } : e.Choices);
                choices.SelectedItem = current ?? e.Value;
                if (choices.SelectedIndex < 0) choices.SelectedIndex = 0;
            }
            else value.Text = current ?? e.Value;
            picking = false;
        }

        static string Shorten(string s, int n) { return s.Length <= n ? s : s.Substring(0, n) + "..."; }

        /// <summary>The dot: adds what is missing, takes out what is there.</summary>
        void Toggle(Entry e)
        {
            list.SelectedItem = e;
            if (Current(e) == null) Add(e); else Remove(e);
            list.Invalidate();
        }

        /// <summary>A new value typed or picked for a setting the file already has goes straight in.</summary>
        void TakeValue()
        {
            var e = list.SelectedItem as Entry;
            if (picking || e == null || e.IsRule) return;
            string current = Current(e), typed = choices.Visible ? (string)choices.SelectedItem : value.Text;
            if (current != null && typed != null && typed != current) Add(e);
        }

        void Add(Entry e)
        {
            if (e.IsRule)
            {
                // The rule goes at the end of the efficiency rules, under the one added before it, and the cursor after it.
                string text = editor.Text.TrimEnd(), line = e.Value;
                int at = text.IndexOf(RulesHeading, StringComparison.OrdinalIgnoreCase), end;
                if (at < 0)
                {
                    text += (text.Length > 0 ? "\r\n\r\n" : "") + RulesHeading;
                    end = text.Length;
                }
                else
                {
                    int lineEnd = text.IndexOf('\n', at);
                    int next = lineEnd < 0 ? -1 : text.IndexOf("\n#", lineEnd, StringComparison.Ordinal);
                    end = (next < 0 ? text : text.Substring(0, next)).TrimEnd().Length;
                }
                text = text.Insert(end, "\r\n" + line);
                int caret = end + 2 + line.Length;
                if (!text.EndsWith("\n")) text += "\r\n";
                Change(text, caret);
            }
            else
            {
                if (parsed == null && editor.Text.Trim() != "") { Ask.Tell(FindForm(), "Fix the file first", "The text is not valid JSON, so a setting cannot be placed in it.\n" + parseError); return; }
                JObject root = parsed ?? new JObject();
                string typed = choices.Visible ? (string)choices.SelectedItem : value.Text;
                try { root.SetPath(e.Key, Catalog.TypedValue(e, typed)); }
                catch (FormatException bad) { Ask.Tell(FindForm(), "That value is not valid JSON", bad.Message); return; }
                string text = Json.Write(root).Replace("\n", "\r\n") + "\r\n";
                parsed = root;
                Change(text, AfterLine(text, "\"" + e.Key.Split('.').Last() + "\""));
            }
        }

        void Remove(Entry e)
        {
            if (e.IsRule)
            {
                // Only the catalog's own line is taken out. A rule in the person's own words may share its line with
                // other rules, so it is shown instead of deleted.
                string text = editor.Text;
                int at = -1;
                foreach (Match m in Regex.Matches(text, "^[ \\t]*" + Regex.Escape(e.Value.Trim()) + "[ \\t]*(\\r?\\n|$)", RegexOptions.Multiline)) { at = m.Index; text = text.Remove(m.Index, m.Length); break; }
                if (at >= 0) { Change(text, at); return; }
                Match own = Regex.Match(editor.Text, e.Detect, RegexOptions.IgnoreCase);
                editor.Select(own.Index, own.Length);
                editor.ScrollToCaret();
                editor.Focus();
                Ask.Tell(FindForm(), "Written in your own words", "This rule is in the file in your own wording, which may share a line with other rules, so it is not taken out by itself. The words it matches are selected; change them by hand.");
            }
            else
            {
                if (parsed == null) { Ask.Tell(FindForm(), "Fix the file first", "The text is not valid JSON, so a setting cannot be taken out of it.\n" + parseError); return; }
                int line = editor.GetLineFromCharIndex(Math.Max(0, editor.Text.IndexOf("\"" + e.Key.Split('.').Last() + "\"", StringComparison.Ordinal)));
                parsed.RemovePath(e.Key);
                string text = Json.Write(parsed).Replace("\n", "\r\n") + "\r\n";
                Change(text, LineStart(text, line));
            }
        }

        /// <summary>Where the line after the first line holding the given text starts, so the cursor sits below what was written.</summary>
        static int AfterLine(string text, string holding)
        {
            int at = text.IndexOf(holding, StringComparison.Ordinal);
            int end = at < 0 ? -1 : text.IndexOf('\n', at);
            return end < 0 ? text.Length : end + 1;
        }

        static int LineStart(string text, int line)
        {
            int at = 0;
            for (int i = 0; i < line && at >= 0; i++) { int next = text.IndexOf('\n', at); at = next < 0 ? -1 : next + 1; }
            return at < 0 ? text.Length : at;
        }

        void Save()
        {
            if (file == null) return;
            if (file.IsJson && parsed == null && editor.Text.Trim() != "" &&
                !Ask.Yes(FindForm(), "Save text that is not valid JSON?", "Claude will ignore or reject this file until it is fixed.\n" + parseError, "Save anyway")) return;
            int before = savedScore;
            string id;
            try { id = ClaudeFiles.Save(file.Path, editor.Text); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Ask.Tell(FindForm(), "Not saved", e.Message); return; }
            onDisk = editor.Text;
            dirty = false;
            scoreFor = id; scoreBefore = before;
            savedScore = -1;
            Rescore();
        }

        // ---- efficiency while typing ----

        void Rescore()
        {
            if (file == null) return;
            string text = editor.Text;
            parsed = null; parseError = null;
            if (file.IsJson && text.Trim() != "") parsed = Json.TryParse(text, out parseError) as JObject;
            bool isSettings = SamePath(file.Path, ClaudeFiles.UserSettings), isRules = SamePath(file.Path, ClaudeFiles.UserRules);
            JObject buffer = parsed;
            int saved = savedScore, wasBefore = scoreBefore;
            string change = scoreFor;
            scoreFor = null;
            bool changed = dirty;
            List<Entry> offered = isSettings || isRules ? Catalog.Entries.Where(e => Applies(e.Cat) && e.Score != null).ToList() : new List<Entry>();
            List<Group> shown = groups.Items.Cast<Group>().ToList();
            int mine = ++pass;
            Efficiency.Sources sources = null;
            // The score first, so the bar never waits; then what each entry and group would add, which takes longer.
            Work(() =>
            {
                sources = Efficiency.Sources.FromDisk();
                int before = saved >= 0 ? saved : Efficiency.Saved().Score;
                if (change != null) Changes.Score(change, wasBefore, before);
                if (isSettings && buffer != null) sources.Settings = buffer;
                if (isRules) sources.Rules = text;
                return new[] { before, Efficiency.Evaluate(sources).Score };
            }, scores =>
            {
                if (mine != pass) return;
                if (offered.Count > 0)
                    Work(() => Tuple.Create(Effects(sources, offered, scores[1]), Gains(sources, offered, shown, scores[1])), found =>
                    {
                        if (mine != pass) return;
                        effects = found.Item1;
                        ShowGains(found.Item2);
                        list.Invalidate();
                        if (list.SelectedItem != null && !value.Focused && !choices.DroppedDown) Pick();
                    });
                savedScore = scores[0];
                int now = scores[1], delta = now - savedScore;
                meter.Value = now;
                scoreText.Text = now + (delta > 0 ? "   +" + delta + " better than saved" : delta < 0 ? "   " + delta + " worse than saved" : changed ? "   same as saved" : "");
                scoreText.ForeColor = delta > 0 ? Theme.Good : delta < 0 ? Theme.Bad : Theme.Text;
                state.Text = (file.IsJson ? (text.Trim() == "" ? "Empty file." : parsed != null ? "Valid JSON." : "Not valid JSON: " + parseError) : "Markdown, about " + (text.Length / 4).ToString("N0") + " tokens.") +
                             (changed ? "   Not saved yet (Ctrl+S)." : "   Saved.") + (isSettings || isRules ? "" : "   This file does not change the score.");
                state.ForeColor = file.IsJson && parsed == null && text.Trim() != "" ? Theme.Bad : Theme.Muted;
                list.Invalidate();
                if (list.SelectedItem != null && !value.Focused && !choices.DroppedDown) Pick();
            });
        }

        /// <summary>
        /// The score each entry's dot would give: adding what is missing, taking out what is there. A rule in the person's own
        /// words has none, since the dot does not take it out.
        /// </summary>
        internal static Dictionary<Entry, int> Effects(Efficiency.Sources now, List<Entry> offered, int score)
        {
            var effects = new Dictionary<Entry, int>();
            foreach (Entry e in offered)
            {
                Efficiency.Sources changed = Toggled(now, e);
                if (changed != null) effects[e] = Efficiency.Evaluate(changed).Score - score;
            }
            return effects;
        }

        /// <summary>For each group, the score with every entry it lacks that would help added at once, less the score now.</summary>
        static Dictionary<Group, int> Gains(Efficiency.Sources now, List<Entry> offered, List<Group> shown, int score)
        {
            var gains = new Dictionary<Group, int>();
            foreach (Group g in shown)
            {
                Efficiency.Sources all = Copy(now);
                foreach (Entry e in offered.Where(e => (g.Cat == null || e.Cat == g.Cat.Id) && !Has(now, e)))
                {
                    Efficiency.Sources one = Toggled(all, e);
                    if (one != null && Efficiency.Evaluate(one).Score >= Efficiency.Evaluate(all).Score) all = one;
                }
                gains[g] = Efficiency.Evaluate(all).Score - score;
            }
            return gains;
        }

        static bool Has(Efficiency.Sources s, Entry e)
        {
            return e.IsRule ? Regex.IsMatch(s.Rules, e.Detect, RegexOptions.IgnoreCase) : s.Settings != null && s.Settings.Path(e.Key) != null;
        }

        static Efficiency.Sources Copy(Efficiency.Sources s)
        {
            return new Efficiency.Sources { Rules = s.Rules, McpServers = s.McpServers, Settings = s.Settings == null ? null : Json.ParseObject(Json.Write(s.Settings)) };
        }

        /// <summary>The sources with one entry's dot clicked, or null when the dot would not change them.</summary>
        static Efficiency.Sources Toggled(Efficiency.Sources s, Entry e)
        {
            Efficiency.Sources t = Copy(s);
            if (e.IsRule)
            {
                if (!Has(s, e)) { t.Rules = s.Rules.TrimEnd() + "\n" + e.Value + "\n"; return t; }
                string without = Regex.Replace(s.Rules, "^[ \\t]*" + Regex.Escape(e.Value.Trim()) + "[ \\t]*(\\r?\\n|$)", "", RegexOptions.Multiline);
                if (without == s.Rules) return null;
                t.Rules = without;
                return t;
            }
            if (t.Settings == null) t.Settings = new JObject();
            if (Has(s, e)) t.Settings.RemovePath(e.Key);
            else
            {
                try { t.Settings.SetPath(e.Key, Catalog.TypedValue(e, e.Value)); }
                catch (FormatException) { return null; }
            }
            return t;
        }

        void ShowGains(Dictionary<Group, int> gains)
        {
            bool before = loading;
            loading = true;
            int chosen = groups.SelectedIndex;
            for (int i = 0; i < groups.Items.Count; i++)
            {
                var g = (Group)groups.Items[i];
                int gain;
                if (gains.TryGetValue(g, out gain) && gain != g.Gain) { g.Gain = gain; groups.Items[i] = g; }
            }
            if (groups.SelectedIndex != chosen) groups.SelectedIndex = chosen;
            loading = before;
            groups.Invalidate();
        }

        void DrawEntry(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var entry = (Entry)list.Items[e.Index];
            bool chosen = (e.State & DrawItemState.Selected) != 0, present = Current(entry) != null;
            using (var b = new SolidBrush(chosen ? Theme.Mix(Theme.Field, Theme.Accent, 0.16f) : Theme.Field)) e.Graphics.FillRectangle(b, e.Bounds);
            Theme.Smooth(e.Graphics);
            float d = Theme.S(10f);
            var dot = new RectangleF(e.Bounds.X + Theme.S(9), e.Bounds.Y + (e.Bounds.Height - d) / 2, d, d);
            if (present) using (var b = new SolidBrush(Theme.Good)) e.Graphics.FillEllipse(b, dot);
            else using (var p = new Pen(Theme.Muted, Theme.S(1.4f))) e.Graphics.DrawEllipse(p, dot);
            int effect, room = Theme.S(44);
            effects.TryGetValue(entry, out effect);
            if (effect != 0)
                TextRenderer.DrawText(e.Graphics, (effect > 0 ? "+" : "") + effect, Theme.Body(12f, FontStyle.Bold), new Rectangle(e.Bounds.Right - room - Theme.S(Theme.Pad), e.Bounds.Y, room, e.Bounds.Height),
                    effect > 0 ? Theme.Good : Theme.Bad, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, entry.Name, Theme.Body(12.5f), new Rectangle(e.Bounds.X + Theme.S(DotZone), e.Bounds.Y, e.Bounds.Width - Theme.S(DotZone + Theme.Pad) - room, e.Bounds.Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        // ---- a suggestion from the Efficiency page ----

        /// <summary>Opens the file an entry belongs to, with the entry chosen in the list and its text shown.</summary>
        public void Choose(Entry entry)
        {
            string target = entry.IsRule ? ClaudeFiles.UserRules : ClaudeFiles.UserSettings;
            ClaudeFile want = files.Items.Cast<ClaudeFile>().First(f => SamePath(f.Path, target));
            if (file != want) { loading = true; files.SelectedItem = want; loading = false; Open(want); }
            loading = true; search.Text = ""; groups.SelectedIndex = 0; loading = false;
            FillList();
            list.SelectedItem = entry;
        }
    }
}
