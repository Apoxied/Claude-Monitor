using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ClaudeMonitor
{
    /// <summary>A JSON object that keeps its keys in the order they were written, so a saved file diffs cleanly.</summary>
    sealed class JObject
    {
        public readonly List<string> Keys = new List<string>();
        readonly Dictionary<string, object> map = new Dictionary<string, object>();

        public object this[string key]
        {
            get { object v; return map.TryGetValue(key, out v) ? v : null; }
            set { if (!map.ContainsKey(key)) Keys.Add(key); map[key] = value; }
        }

        public bool Has(string key) { return map.ContainsKey(key); }
        public int Count { get { return Keys.Count; } }

        public string Str(string key, string fallback = "") { return this[key] as string ?? fallback; }
        public JObject Obj(string key) { return this[key] as JObject; }
        public List<object> List(string key) { return this[key] as List<object>; }
        public bool Bool(string key, bool fallback = false) { object v = this[key]; return v is bool ? (bool)v : fallback; }

        public double Num(string key, double fallback = 0)
        {
            object v = this[key];
            if (v is long) return (long)v;
            if (v is double) return (double)v;
            double d;
            return v is string && double.TryParse((string)v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        /// <summary>Reads a dotted path such as "env.API_TIMEOUT_MS". A key that itself holds a dot is not supported.</summary>
        public object Path(string path)
        {
            object at = this;
            foreach (string part in path.Split('.'))
            {
                var o = at as JObject;
                if (o == null || !o.Has(part)) return null;
                at = o[part];
            }
            return at;
        }

        /// <summary>Writes a dotted path, creating the objects on the way.</summary>
        public void SetPath(string path, object value)
        {
            string[] parts = path.Split('.');
            JObject at = this;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var next = at[parts[i]] as JObject;
                if (next == null) at[parts[i]] = next = new JObject();
                at = next;
            }
            at[parts[parts.Length - 1]] = value;
        }

        public void Remove(string key) { if (map.Remove(key)) Keys.Remove(key); }

        /// <summary>Takes out a dotted path, and any object on the way that it leaves empty.</summary>
        public void RemovePath(string path)
        {
            int dot = path.IndexOf('.');
            if (dot < 0) { Remove(path); return; }
            var inner = this[path.Substring(0, dot)] as JObject;
            if (inner == null) return;
            inner.RemovePath(path.Substring(dot + 1));
            if (inner.Count == 0) Remove(path.Substring(0, dot));
        }
    }

    /// <summary>A small strict JSON reader and a pretty writer. Values are JObject, List&lt;object&gt;, string, long, double, bool or null.</summary>
    static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            if (text.Length > 0 && text[0] == '﻿') i = 1;
            object v = Value(text, ref i);
            Space(text, ref i);
            if (i != text.Length) throw Bad(text, i, "text after the end of the document");
            return v;
        }

        /// <summary>Parses, or returns null when the text is not valid JSON. The reason goes to <paramref name="error"/>.</summary>
        public static object TryParse(string text, out string error)
        {
            try { error = null; return Parse(text); }
            catch (FormatException e) { error = e.Message; return null; }
        }

        public static JObject ParseObject(string text)
        {
            string error;
            return TryParse(text ?? "", out error) as JObject ?? new JObject();
        }

        static FormatException Bad(string s, int i, string what)
        {
            int line = 1, col = 1;
            for (int k = 0; k < i && k < s.Length; k++) { if (s[k] == '\n') { line++; col = 1; } else col++; }
            return new FormatException("Line " + line + ", column " + col + ": " + what);
        }

        static void Space(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++; }

        static object Value(string s, ref int i)
        {
            Space(s, ref i);
            if (i >= s.Length) throw Bad(s, i, "the document ends too early");
            char c = s[i];
            if (c == '{')
            {
                var o = new JObject();
                i++; Space(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return o; }
                while (true)
                {
                    Space(s, ref i);
                    if (i >= s.Length || s[i] != '"') throw Bad(s, i, "a key in quotes is expected");
                    string key = Text(s, ref i);
                    Space(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw Bad(s, i, "':' is expected after the key \"" + key + "\"");
                    i++;
                    o[key] = Value(s, ref i);
                    Space(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return o; }
                    throw Bad(s, i, "',' or '}' is expected");
                }
            }
            if (c == '[')
            {
                var a = new List<object>();
                i++; Space(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i));
                    Space(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return a; }
                    throw Bad(s, i, "',' or ']' is expected");
                }
            }
            if (c == '"') return Text(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;

            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            string raw = s.Substring(start, i - start);
            long whole; double real;
            if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out whole)) return whole;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out real)) return real;
            throw Bad(s, start, "a value is expected");
        }

        static bool Word(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        static string Text(string s, ref int i)
        {
            var b = new StringBuilder();
            int open = i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw Bad(s, i, "a \\u escape needs four hex digits");
                        b.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: b.Append(e); break;
                }
            }
            throw Bad(s, open, "a string is never closed");
        }

        public static string Write(object value)
        {
            var b = new StringBuilder();
            Write(b, value, 0);
            return b.ToString();
        }

        static void Write(StringBuilder b, object v, int depth)
        {
            var o = v as JObject;
            var a = v as List<object>;
            if (o != null)
            {
                if (o.Count == 0) { b.Append("{}"); return; }
                b.Append("{\n");
                for (int k = 0; k < o.Keys.Count; k++)
                {
                    b.Append(' ', (depth + 1) * 2);
                    Quote(b, o.Keys[k]);
                    b.Append(": ");
                    Write(b, o[o.Keys[k]], depth + 1);
                    b.Append(k < o.Keys.Count - 1 ? ",\n" : "\n");
                }
                b.Append(' ', depth * 2).Append('}');
            }
            else if (a != null)
            {
                if (a.Count == 0) { b.Append("[]"); return; }
                b.Append("[\n");
                for (int k = 0; k < a.Count; k++)
                {
                    b.Append(' ', (depth + 1) * 2);
                    Write(b, a[k], depth + 1);
                    b.Append(k < a.Count - 1 ? ",\n" : "\n");
                }
                b.Append(' ', depth * 2).Append(']');
            }
            else if (v is string) Quote(b, (string)v);
            else if (v is bool) b.Append((bool)v ? "true" : "false");
            else if (v == null) b.Append("null");
            else b.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void Quote(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }
    }
}
