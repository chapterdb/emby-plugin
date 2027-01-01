using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ChapterDB.Emby.Core.Json
{
    /// <summary>
    /// A small, strict JSON reader and writer. The plugin carries its own so that the exact bytes
    /// it sends and the way it reads answers do not depend on which serializer a given Emby
    /// Server version ships. Values are read as: Dictionary&lt;string, object&gt;, List&lt;object&gt;,
    /// string, long (integers), double, bool or null.
    /// </summary>
    public static class JsonText
    {
        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new FormatException("No JSON text");
            }

            var p = new Parser(text);
            p.SkipWs();
            var value = p.ReadValue(0);
            p.SkipWs();
            if (!p.AtEnd)
            {
                throw new FormatException("Unexpected text after JSON value");
            }

            return value;
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>Serializes dictionaries, lists, strings, numbers, booleans and null.</summary>
        public static string Write(object value, bool indent = false)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, indent, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, bool indent, int depth)
        {
            switch (value)
            {
                case null: sb.Append("null"); return;
                case string s: sb.Append(Quote(s)); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d))
                    {
                        throw new ArgumentException("JSON cannot represent NaN or infinity");
                    }

                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    return;
                case IDictionary<string, object> map:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in map)
                    {
                        if (!first)
                        {
                            sb.Append(',');
                        }

                        first = false;
                        NewLine(sb, indent, depth + 1);
                        sb.Append(Quote(kv.Key)).Append(indent ? ": " : ":");
                        WriteValue(sb, kv.Value, indent, depth + 1);
                    }

                    if (!first)
                    {
                        NewLine(sb, indent, depth);
                    }

                    sb.Append('}');
                    return;
                case System.Collections.IEnumerable list:
                    sb.Append('[');
                    bool firstItem = true;
                    foreach (var item in list)
                    {
                        if (!firstItem)
                        {
                            sb.Append(',');
                        }

                        firstItem = false;
                        NewLine(sb, indent, depth + 1);
                        WriteValue(sb, item, indent, depth + 1);
                    }

                    if (!firstItem)
                    {
                        NewLine(sb, indent, depth);
                    }

                    sb.Append(']');
                    return;
                default:
                    throw new ArgumentException("Unsupported JSON value type " + value.GetType().Name);
            }
        }

        private static void NewLine(StringBuilder sb, bool indent, int depth)
        {
            if (indent)
            {
                sb.Append('\n').Append(' ', depth * 2);
            }
        }

        private sealed class Parser
        {
            private const int MaxDepth = 64;
            private readonly string _s;
            private int _i;

            public Parser(string s)
            {
                _s = s;
            }

            public bool AtEnd => _i >= _s.Length;

            public void SkipWs()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\n' || _s[_i] == '\r'))
                {
                    _i++;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw new FormatException("JSON nested too deeply");
                }

                if (AtEnd)
                {
                    throw new FormatException("Unexpected end of JSON");
                }

                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumber();
                        }

                        throw new FormatException("Unexpected character in JSON at " + _i);
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
                {
                    throw new FormatException("Invalid JSON literal at " + _i);
                }

                _i += word.Length;
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++;
                SkipWs();
                if (!AtEnd && _s[_i] == '}')
                {
                    _i++;
                    return map;
                }

                while (true)
                {
                    SkipWs();
                    if (AtEnd || _s[_i] != '"')
                    {
                        throw new FormatException("Expected property name at " + _i);
                    }

                    string key = ReadString();
                    SkipWs();
                    if (AtEnd || _s[_i] != ':')
                    {
                        throw new FormatException("Expected ':' at " + _i);
                    }

                    _i++;
                    SkipWs();
                    map[key] = ReadValue(depth + 1);
                    SkipWs();
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated object");
                    }

                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }

                    if (_s[_i] == '}')
                    {
                        _i++;
                        return map;
                    }

                    throw new FormatException("Expected ',' or '}' at " + _i);
                }
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                _i++;
                SkipWs();
                if (!AtEnd && _s[_i] == ']')
                {
                    _i++;
                    return list;
                }

                while (true)
                {
                    SkipWs();
                    list.Add(ReadValue(depth + 1));
                    SkipWs();
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated array");
                    }

                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }

                    if (_s[_i] == ']')
                    {
                        _i++;
                        return list;
                    }

                    throw new FormatException("Expected ',' or ']' at " + _i);
                }
            }

            private string ReadString()
            {
                _i++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated string");
                    }

                    char c = _s[_i++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c < 0x20)
                    {
                        throw new FormatException("Control character in string");
                    }

                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }

                    if (AtEnd)
                    {
                        throw new FormatException("Unterminated escape");
                    }

                    char e = _s[_i++];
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
                            if (_i + 4 > _s.Length)
                            {
                                throw new FormatException("Bad unicode escape");
                            }

                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw new FormatException("Bad escape");
                    }
                }
            }

            private object ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-')
                {
                    _i++;
                }

                while (!AtEnd && "0123456789.eE+-".IndexOf(_s[_i]) >= 0)
                {
                    _i++;
                }

                string token = _s.Substring(start, _i - start);
                if (token.IndexOfAny(new[] { '.', 'e', 'E' }) < 0
                    && long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
                {
                    return whole; // integers stay exact (Emby ticks exceed double precision)
                }

                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    throw new FormatException("Bad number at " + start);
                }

                return d;
            }
        }
    }

    /// <summary>Typed reads from a parsed JSON object that tolerate missing or mistyped fields.</summary>
    public static class JsonGet
    {
        public static IDictionary<string, object> Obj(object o, string key)
            => (o as IDictionary<string, object>) != null && ((IDictionary<string, object>)o).TryGetValue(key, out var v) ? v as IDictionary<string, object> : null;

        public static List<object> Arr(object o, string key)
            => (o as IDictionary<string, object>) != null && ((IDictionary<string, object>)o).TryGetValue(key, out var v) ? v as List<object> : null;

        public static string Str(object o, string key)
            => (o as IDictionary<string, object>) != null && ((IDictionary<string, object>)o).TryGetValue(key, out var v) ? v as string : null;

        public static long? Long(object o, string key)
        {
            if (o is IDictionary<string, object> m && m.TryGetValue(key, out var v))
            {
                if (v is long l)
                {
                    return l;
                }

                if (v is double d && !double.IsNaN(d) && d >= long.MinValue && d <= long.MaxValue)
                {
                    return (long)Math.Round(d);
                }
            }

            return null;
        }

        public static double? Double(object o, string key)
        {
            if (o is IDictionary<string, object> m && m.TryGetValue(key, out var v))
            {
                if (v is double d)
                {
                    return d;
                }

                if (v is long l)
                {
                    return l;
                }
            }

            return null;
        }

        public static bool? Bool(object o, string key)
            => o is IDictionary<string, object> m && m.TryGetValue(key, out var v) && v is bool b ? b : (bool?)null;
    }
}
