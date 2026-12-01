// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace UABlackoutPreWarning.Core
{
    /// <summary>
    /// A small JSON reader and writer (no extra libraries). Objects become
    /// Dictionary&lt;string, object&gt; (key order kept), arrays List&lt;object&gt;, numbers long or double,
    /// plus string, bool and null. Accepts every escape, including \uXXXX surrogate pairs and \/.
    /// </summary>
    public static class Json
    {
        private const int MaxDepth = 64;

        /// <summary>Parses <paramref name="text"/>; throws <see cref="FormatException"/> on invalid JSON.</summary>
        public static object Parse(string text)
        {
            if (text == null) throw new FormatException("No JSON text.");
            int pos = 0;
            // A UTF-8 byte order mark decoded as text.
            if (text.Length > 0 && text[0] == '﻿') pos = 1;
            var value = ReadValue(text, ref pos, 0);
            SkipSpace(text, ref pos);
            if (pos != text.Length) throw Error("Unexpected text after the value", pos);
            return value;
        }

        /// <summary>Like <see cref="Parse"/>, but returns false instead of throwing.</summary>
        public static bool TryParse(string text, out object value)
        {
            try
            {
                value = Parse(text);
                return true;
            }
            catch (FormatException)
            {
                value = null;
                return false;
            }
        }

        // ---- typed access ----------------------------------------------------------

        public static Dictionary<string, object> AsObject(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> AsArray(object value)
        {
            return value as List<object>;
        }

        /// <summary>The member <paramref name="name"/> of an object, or null.</summary>
        public static object Get(Dictionary<string, object> obj, string name)
        {
            object v;
            if (obj != null && name != null && obj.TryGetValue(name, out v)) return v;
            return null;
        }

        /// <summary>A string member; a number is given in invariant form; anything else is null.</summary>
        public static string GetString(Dictionary<string, object> obj, string name)
        {
            var v = Get(obj, name);
            if (v is string) return (string)v;
            if (v is long) return ((long)v).ToString(CultureInfo.InvariantCulture);
            if (v is double) return ((double)v).ToString("R", CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>A whole-number member (also a numeric string), or null.</summary>
        public static long? GetLong(Dictionary<string, object> obj, string name)
        {
            return ToLong(Get(obj, name));
        }

        public static long? ToLong(object v)
        {
            if (v is long) return (long)v;
            if (v is double)
            {
                var d = (double)v;
                if (d == Math.Floor(d) && d >= long.MinValue && d <= long.MaxValue) return (long)d;
                return null;
            }
            long parsed;
            if (v is string && long.TryParse((string)v, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return null;
        }

        public static bool? GetBool(Dictionary<string, object> obj, string name)
        {
            var v = Get(obj, name);
            if (v is bool) return (bool)v;
            return null;
        }

        // ---- writing ---------------------------------------------------------------

        /// <summary>Compact JSON text for dictionaries, lists, strings, numbers, booleans and null.</summary>
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, int depth)
        {
            if (depth > MaxDepth) throw new ArgumentException("JSON nesting is too deep.");
            if (value == null)
            {
                sb.Append("null");
            }
            else if (value is string)
            {
                WriteString(sb, (string)value);
            }
            else if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
            }
            else if (value is int || value is long || value is short || value is byte)
            {
                sb.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
            }
            else if (value is double || value is float || value is decimal)
            {
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (value is IDictionary<string, object>)
            {
                sb.Append('{');
                bool first = true;
                foreach (var pair in (IDictionary<string, object>)value)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, pair.Key);
                    sb.Append(':');
                    WriteValue(sb, pair.Value, depth + 1);
                }
                sb.Append('}');
            }
            else if (value is IEnumerable)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in (IEnumerable)value)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
            }
            else
            {
                throw new ArgumentException("Cannot write " + value.GetType().Name + " as JSON.");
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (ch < 0x20 || ch == (char)0x2028 || ch == (char)0x2029)
                        {
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        // ---- reading ---------------------------------------------------------------

        private static object ReadValue(string s, ref int pos, int depth)
        {
            if (depth > MaxDepth) throw Error("Nesting is too deep", pos);
            SkipSpace(s, ref pos);
            if (pos >= s.Length) throw Error("Unexpected end", pos);
            char c = s[pos];
            switch (c)
            {
                case '{': return ReadObject(s, ref pos, depth);
                case '[': return ReadArray(s, ref pos, depth);
                case '"': return ReadString(s, ref pos);
                case 't': Expect(s, ref pos, "true"); return true;
                case 'f': Expect(s, ref pos, "false"); return false;
                case 'n': Expect(s, ref pos, "null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber(s, ref pos);
                    throw Error("Unexpected character", pos);
            }
        }

        private static Dictionary<string, object> ReadObject(string s, ref int pos, int depth)
        {
            var obj = new Dictionary<string, object>(StringComparer.Ordinal);
            pos++; // {
            SkipSpace(s, ref pos);
            if (pos < s.Length && s[pos] == '}')
            {
                pos++;
                return obj;
            }
            while (true)
            {
                SkipSpace(s, ref pos);
                if (pos >= s.Length || s[pos] != '"') throw Error("Expected a member name", pos);
                var name = ReadString(s, ref pos);
                SkipSpace(s, ref pos);
                if (pos >= s.Length || s[pos] != ':') throw Error("Expected ':'", pos);
                pos++;
                obj[name] = ReadValue(s, ref pos, depth + 1);    // a repeated name keeps the last value
                SkipSpace(s, ref pos);
                if (pos >= s.Length) throw Error("Unexpected end in an object", pos);
                if (s[pos] == ',')
                {
                    pos++;
                    continue;
                }
                if (s[pos] == '}')
                {
                    pos++;
                    return obj;
                }
                throw Error("Expected ',' or '}'", pos);
            }
        }

        private static List<object> ReadArray(string s, ref int pos, int depth)
        {
            var list = new List<object>();
            pos++; // [
            SkipSpace(s, ref pos);
            if (pos < s.Length && s[pos] == ']')
            {
                pos++;
                return list;
            }
            while (true)
            {
                list.Add(ReadValue(s, ref pos, depth + 1));
                SkipSpace(s, ref pos);
                if (pos >= s.Length) throw Error("Unexpected end in an array", pos);
                if (s[pos] == ',')
                {
                    pos++;
                    continue;
                }
                if (s[pos] == ']')
                {
                    pos++;
                    return list;
                }
                throw Error("Expected ',' or ']'", pos);
            }
        }

        private static string ReadString(string s, ref int pos)
        {
            pos++; // opening quote
            var sb = new StringBuilder();
            while (pos < s.Length)
            {
                char c = s[pos++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    if (c < 0x20) throw Error("Control character in a string", pos - 1);
                    sb.Append(c);
                    continue;
                }
                if (pos >= s.Length) break;
                char e = s[pos++];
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
                        if (pos + 4 > s.Length) throw Error("Short \\u escape", pos);
                        int code;
                        if (!int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            throw Error("Invalid \\u escape", pos);
                        }
                        pos += 4;
                        sb.Append((char)code);     // surrogate halves combine in the string as they come
                        break;
                    default:
                        throw Error("Invalid escape", pos - 1);
                }
            }
            throw Error("Unterminated string", pos);
        }

        private static object ReadNumber(string s, ref int pos)
        {
            int start = pos;
            bool fraction = false;
            if (s[pos] == '-') pos++;
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c >= '0' && c <= '9')
                {
                    pos++;
                }
                else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                {
                    fraction = true;
                    pos++;
                }
                else
                {
                    break;
                }
            }
            var text = s.Substring(start, pos - start);
            long whole;
            if (!fraction && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out whole)) return whole;
            double d;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            throw Error("Invalid number", start);
        }

        private static void Expect(string s, ref int pos, string word)
        {
            if (string.CompareOrdinal(s, pos, word, 0, word.Length) != 0) throw Error("Unexpected word", pos);
            pos += word.Length;
        }

        private static void SkipSpace(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r') pos++;
                else break;
            }
        }

        private static FormatException Error(string what, int pos)
        {
            return new FormatException(what + " at " + pos.ToString(CultureInfo.InvariantCulture) + ".");
        }
    }
}
