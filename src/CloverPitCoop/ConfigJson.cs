using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// JSON for the settings classes. Unity's JsonUtility only writes the top-level string of a plugin's classes (the
    /// nested settings came out empty and were never read back), so the config is written and read here by reflection:
    /// public fields of type string, bool, int, float, enum, Vector3, Color and nested settings classes.
    /// Reading only overwrites the keys that are present, so a missing key keeps its default. The host's settings come
    /// over the network through the same reader, so it has hard limits (size, depth, string length) and never throws
    /// past Overwrite's caller with anything but FormatException.
    /// </summary>
    internal static class ConfigJson
    {
        public const int MaxInput = 256 * 1024;
        private const int MaxDepth = 16;
        private const int MaxString = 4096;

        // ------------------------------------------------------------------ writing

        public static string Write(object o, bool pretty)
        {
            var sb = new StringBuilder();
            WriteObject(sb, o, pretty, 0);
            return sb.ToString();
        }

        private static IEnumerable<FieldInfo> Fields(Type t)
        {
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (!f.IsNotSerialized && !f.IsInitOnly) yield return f;
        }

        private static void Indent(StringBuilder sb, bool pretty, int depth)
        {
            if (!pretty) return;
            sb.Append('\n');
            sb.Append(' ', depth * 4);
        }

        private static void WriteObject(StringBuilder sb, object o, bool pretty, int depth)
        {
            sb.Append('{');
            bool first = true;
            foreach (var f in Fields(o.GetType()))
            {
                object v = f.GetValue(o);
                if (v == null) continue;
                if (!first) sb.Append(',');
                first = false;
                Indent(sb, pretty, depth + 1);
                WriteString(sb, f.Name);
                sb.Append(pretty ? ": " : ":");
                WriteValue(sb, v, pretty, depth + 1);
            }
            if (!first) Indent(sb, pretty, depth);
            sb.Append('}');
        }

        private static string Num(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("R", CultureInfo.InvariantCulture);

        private static void WriteValue(StringBuilder sb, object v, bool pretty, int depth)
        {
            switch (v)
            {
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case float fl: sb.Append(Num(fl)); break;
                case Enum e: WriteString(sb, e.ToString()); break;
                case Vector3 p: sb.Append("{\"x\":").Append(Num(p.x)).Append(",\"y\":").Append(Num(p.y)).Append(",\"z\":").Append(Num(p.z)).Append('}'); break;
                case Color c: sb.Append("{\"r\":").Append(Num(c.r)).Append(",\"g\":").Append(Num(c.g)).Append(",\"b\":").Append(Num(c.b)).Append(",\"a\":").Append(Num(c.a)).Append('}'); break;
                default: WriteObject(sb, v, pretty, depth); break;
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }

        // ------------------------------------------------------------------ reading

        /// <summary>Overwrites the fields of <paramref name="target"/> named in the JSON. Throws FormatException on bad input.</summary>
        public static void Overwrite(string json, object target)
        {
            if (json == null) throw new FormatException("no text");
            if (json.Length > MaxInput) throw new FormatException("too long");
            int pos = 0;
            object root = Parse(json, ref pos, 0);
            Skip(json, ref pos);
            if (pos != json.Length) throw new FormatException("text after the end at " + pos);
            if (!(root is Dictionary<string, object> d)) throw new FormatException("not an object");
            Apply(d, target);
        }

        private static void Apply(Dictionary<string, object> d, object target)
        {
            foreach (var f in Fields(target.GetType()))
            {
                if (!d.TryGetValue(f.Name, out object v) || v == null) continue;
                Type t = f.FieldType;
                try
                {
                    if (t == typeof(string)) { if (v is string s) f.SetValue(target, s); }
                    else if (t == typeof(bool)) { if (v is bool b) f.SetValue(target, b); }
                    else if (t == typeof(int)) { if (v is double n && n >= int.MinValue && n <= int.MaxValue) f.SetValue(target, (int)Math.Round(n)); }
                    else if (t == typeof(float)) { if (v is double n && !double.IsNaN(n) && !double.IsInfinity(n) && Math.Abs(n) < 1e30) f.SetValue(target, (float)n); }
                    else if (t.IsEnum) { if (v is string s && Enum.IsDefined(t, s)) f.SetValue(target, Enum.Parse(t, s)); }
                    else if (t == typeof(Vector3))
                    {
                        if (v is Dictionary<string, object> o)
                        {
                            var p = (Vector3)f.GetValue(target);
                            p.x = F(o, "x", p.x); p.y = F(o, "y", p.y); p.z = F(o, "z", p.z);
                            f.SetValue(target, p);
                        }
                    }
                    else if (t == typeof(Color))
                    {
                        if (v is Dictionary<string, object> o)
                        {
                            var c = (Color)f.GetValue(target);
                            c.r = F(o, "r", c.r); c.g = F(o, "g", c.g); c.b = F(o, "b", c.b); c.a = F(o, "a", c.a);
                            f.SetValue(target, c);
                        }
                    }
                    else if (t.IsClass && v is Dictionary<string, object> o)
                    {
                        object cur = f.GetValue(target) ?? Activator.CreateInstance(t);
                        Apply(o, cur);
                        f.SetValue(target, cur);
                    }
                }
                catch (Exception e) when (!(e is FormatException)) { Plugin.Log.LogWarning($"Config: key '{f.Name}' ignored ({e.Message})."); }
            }
        }

        private static float F(Dictionary<string, object> o, string k, float def)
            => o.TryGetValue(k, out object v) && v is double n && !double.IsNaN(n) && !double.IsInfinity(n) && Math.Abs(n) < 1e30 ? (float)n : def;

        private static void Skip(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '﻿') i++;
                else break;
            }
        }

        private static object Parse(string s, ref int i, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("nested too deep");
            Skip(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end");
            char c = s[i];
            if (c == '{')
            {
                i++;
                var d = new Dictionary<string, object>();
                Skip(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Skip(s, ref i);
                    if (i >= s.Length || s[i] != '"') throw new FormatException("expected a key at " + i);
                    string key = ParseString(s, ref i);
                    Skip(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new FormatException("expected ':' at " + i);
                    i++;
                    d[key] = Parse(s, ref i, depth + 1);
                    Skip(s, ref i);
                    if (i >= s.Length) throw new FormatException("unexpected end");
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException("expected ',' or '}' at " + i);
                }
            }
            if (c == '[')
            {
                i++;
                var l = new List<object>();
                Skip(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Parse(s, ref i, depth + 1));
                    Skip(s, ref i);
                    if (i >= s.Length) throw new FormatException("unexpected end");
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException("expected ',' or ']' at " + i);
                }
            }
            if (c == '"') return ParseString(s, ref i);
            if (Lit(s, ref i, "true")) return true;
            if (Lit(s, ref i, "false")) return false;
            if (Lit(s, ref i, "null")) return null;
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0 && i - start < 64) i++;
            if (i == start || !double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                throw new FormatException("bad value at " + start);
            return num;
        }

        private static bool Lit(string s, ref int i, string lit)
        {
            if (string.CompareOrdinal(s, i, lit, 0, lit.Length) != 0) return false;
            i += lit.Length;
            return true;
        }

        private static string ParseString(string s, ref int i)
        {
            i++; // opening quote
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (sb.Length >= MaxString) throw new FormatException("string too long");
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int u))
                            throw new FormatException("bad \\u escape");
                        sb.Append((char)u); i += 4; break;
                    default: throw new FormatException("bad escape");
                }
            }
            throw new FormatException("unterminated string");
        }
    }
}
