using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ClaudeMonitor
{
    /// <summary>One setting or rule the editor knows about. Loaded from catalog.json, which is the only place they are described.</summary>
    sealed class Entry
    {
        public string Cat, Key, Name, Type, Default, Value, Text, Detect;
        public string[] Choices;
        public JObject Score;

        public bool IsRule { get { return Key == null; } }
        public string Id { get { return Key ?? "rule:" + Name; } }
        public override string ToString() { return Name; }
    }

    sealed class Category
    {
        public string Id, Name, About;
        public override string ToString() { return Name; }
    }

    static class Catalog
    {
        public static readonly List<Category> Categories = new List<Category>();
        public static readonly List<Entry> Entries = new List<Entry>();

        static Catalog()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("catalog.json"))
            using (var reader = new StreamReader(stream))
            {
                var root = (JObject)Json.Parse(reader.ReadToEnd());
                foreach (JObject c in root.List("categories"))
                    Categories.Add(new Category { Id = c.Str("id"), Name = c.Str("name"), About = c.Str("about") });
                foreach (JObject e in root.List("entries"))
                    Entries.Add(new Entry
                    {
                        Cat = e.Str("cat"), Key = e["key"] as string, Name = e.Str("name"), Type = e.Str("type", "text"), Default = e.Str("default"),
                        Value = e.Str("value"), Text = e.Str("text"), Detect = e["detect"] as string, Score = e.Obj("score"),
                        Choices = (e.List("choices") ?? new List<object>()).Select(o => (string)o).ToArray(),
                    });
            }
        }

        /// <summary>Entries whose name, key, text or value holds every word typed.</summary>
        public static List<Entry> Search(string words, string categoryId)
        {
            string[] parts = words.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return Entries.Where(e => (categoryId == null || e.Cat == categoryId) &&
                parts.All(p => (e.Name + " " + e.Key + " " + e.Text + " " + e.Value).ToLowerInvariant().Contains(p))).ToList();
        }

        /// <summary>The value an entry would write, in the form its file needs: variables are always text, other keys keep their type.</summary>
        public static object TypedValue(Entry e, string text)
        {
            if (e.Key.StartsWith("env.")) return text;
            long whole;
            switch (e.Type)
            {
                case "bool": return text.Trim().ToLowerInvariant() == "true";
                case "number": return long.TryParse(text.Trim(), out whole) ? (object)whole : text;
                case "json": return Json.Parse(text);
                default: return text;
            }
        }
    }

    /// <summary>One line of the efficiency breakdown.</summary>
    sealed class Factor
    {
        public Entry Entry;             // null for the two factors that are measured, not looked up
        public string Label, Detail;
        public double Points, Available;    // earned now, and still to be had
        public bool Stall, TradeOff;        // counts toward stall protection; saves tokens at a cost in quality
    }

    sealed class EfficiencyResult
    {
        public int Score, TokenScore, StallScore;
        public List<Factor> Factors = new List<Factor>();
        public int RuleTokens, McpServers;
    }

    /// <summary>
    /// The efficiency estimate. Claude's defaults with no memory rules score 50. Each known setting or rule that
    /// saves tokens or prevents a stall adds points; each that costs takes points away. The sum is squeezed into
    /// 0 to 100 so that the first changes count the most. It is a model of the settings, not a measurement.
    /// </summary>
    static class Efficiency
    {
        /// <summary>What Claude would read right now. Either text can be replaced by an editor buffer to score unsaved changes.</summary>
        public sealed class Sources
        {
            public JObject Settings;
            public string Rules;
            public int McpServers;

            public static Sources FromDisk()
            {
                var s = new Sources { Settings = Json.ParseObject(Paths.ReadOrEmpty(ClaudeFiles.UserSettings)), Rules = Paths.ReadOrEmpty(ClaudeFiles.UserRules) };
                foreach (string config in ClaudeFiles.DesktopConfigs())
                {
                    JObject servers = Json.ParseObject(Paths.ReadOrEmpty(config)).Obj("mcpServers");
                    if (servers != null) s.McpServers += servers.Count;
                }
                JObject account = Json.ParseObject(Paths.ReadOrEmpty(Paths.AccountFile)).Obj("mcpServers");
                if (account != null) s.McpServers += account.Count;
                return s;
            }
        }

        /// <summary>The score of the saved files, as last worked out by any page; -1 until one has.</summary>
        public static volatile int LastSaved = -1;

        /// <summary>Scores the files as they are saved on disk, and keeps the score for pages that open later.</summary>
        public static EfficiencyResult Saved()
        {
            EfficiencyResult r = Evaluate(Sources.FromDisk());
            LastSaved = r.Score;
            return r;
        }

        public static EfficiencyResult Evaluate(Sources s)
        {
            var r = new EfficiencyResult { McpServers = s.McpServers, RuleTokens = s.Rules.Length / 4 };
            foreach (Entry e in Catalog.Entries)
            {
                if (e.Score == null) continue;
                string state;
                bool counted;
                double points = Points(e, s, out state, out counted);
                JObject map = e.Score.Obj("map");
                double best = map == null ? e.Score.Num("points") : Math.Max(0, map.Keys.Max(k => map.Num(k)));
                r.Factors.Add(new Factor
                {
                    Entry = e, Label = e.Name, Detail = state, Points = points, Available = counted ? Math.Max(0, best - points) : 0,
                    Stall = e.Score.Str("axis") == "stall", TradeOff = e.Score.Bool("tradeOff"),
                });
            }

            // Every word of the rules file is sent at the start of each session. About 1,500 tokens is free; beyond that it costs.
            double ruleCost = -Math.Min(8, Math.Max(0, (r.RuleTokens - 1500) / 1000.0));
            r.Factors.Add(new Factor { Label = "Size of your rules file", Points = ruleCost,
                Detail = "about " + r.RuleTokens.ToString("N0") + " tokens, sent at the start of every session" });
            // Each MCP server's tool list travels with every request.
            r.Factors.Add(new Factor { Label = "Connected MCP servers", Points = -Math.Min(5, s.McpServers),
                Detail = s.McpServers == 0 ? "none found" : s.McpServers + " found; each one's tool list is sent with every request" });

            double tokens = r.Factors.Where(f => !f.Stall).Sum(f => f.Points), stall = r.Factors.Where(f => f.Stall).Sum(f => f.Points);
            r.Score = Squeeze(tokens + stall, 45);
            r.TokenScore = Squeeze(tokens, 38);
            r.StallScore = Squeeze(stall, 14);
            return r;
        }

        static int Squeeze(double sum, double half) { return (int)Math.Round(50 + 50 * Math.Tanh(sum / half)); }

        /// <summary>Points an entry earns. <paramref name="counted"/> is false when another setting decides the matter instead.</summary>
        static double Points(Entry e, Sources s, out string state, out bool counted)
        {
            JObject score = e.Score;
            double points = score.Num("points");
            counted = true;
            if (score.Str("kind") == "rule")
            {
                bool present = Regex.IsMatch(s.Rules, e.Detect, RegexOptions.IgnoreCase);
                state = present ? "in your rules" : "not in your rules";
                return present ? points : 0;
            }

            object raw = s.Settings.Path(e.Key);
            string unless = score["unless"] as string;
            if (unless != null && s.Settings.Path(unless) != null)
            {
                state = "decided by " + unless.Split('.').Last();
                counted = false;
                return 0;
            }
            if (raw == null)
            {
                state = "not set (Claude's default: " + e.Default + ")";
                return 0;
            }
            string value = raw is bool ? ((bool)raw ? "true" : "false") : Convert.ToString(raw, CultureInfo.InvariantCulture);
            state = "set to " + value;

            if (score.Str("kind") == "map")
            {
                JObject map = score.Obj("map");
                return map.Has(value) ? map.Num(value) : 0;
            }

            // "lower": at or under the good value earns the points, at or over the bad value loses them, Claude's default earns nothing.
            double v, good = score.Num("good"), bad = score.Num("bad"), neutral;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
            if (!double.TryParse(e.Default, NumberStyles.Float, CultureInfo.InvariantCulture, out neutral)) neutral = score.Num("base", (good + bad) / 2);
            if (v <= good) return points;
            if (v >= bad) return bad > neutral ? -points : 0;
            return v <= neutral ? points * (neutral - v) / (neutral - good) : -points * (v - neutral) / (bad - neutral);
        }
    }
}
