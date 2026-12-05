using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CadPilot.Core.Models
{
    /// <summary>
    /// 零外部依赖 JSON 解析与序列化工具，避免在 AutoCAD 共享 AppDomain 中引发第三方库版本冲突。
    /// </summary>
    public static class SimpleJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            int index = 0;
            // 处理 BOM 头
            if (json.Length > 0 && json[0] == '\uFEFF')
                index = 1;
            return ParseValue(json, ref index);
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            object val = Parse(json);
            return val as Dictionary<string, object> ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public static string Stringify(object value, bool indent = false)
        {
            StringBuilder sb = new StringBuilder(1024);
            WriteValue(sb, value, indent, 0);
            return sb.ToString();
        }

        private static void SkipWhitespace(string s, ref int idx)
        {
            while (idx < s.Length)
            {
                char c = s[idx];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    idx++;
                }
                else if (c == '/' && idx + 1 < s.Length && s[idx + 1] == '/')
                {
                    idx += 2;
                    while (idx < s.Length && s[idx] != '\n') idx++;
                }
                else
                {
                    break;
                }
            }
        }

        private static object ParseValue(string s, ref int idx)
        {
            SkipWhitespace(s, ref idx);
            if (idx >= s.Length) return null;

            char c = s[idx];
            if (c == '{') return ParseDict(s, ref idx);
            if (c == '[') return ParseList(s, ref idx);
            if (c == '"') return ParseString(s, ref idx);
            if (c == 't' || c == 'T')
            {
                if (idx + 4 <= s.Length && string.Compare(s, idx, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    idx += 4;
                    return true;
                }
            }
            if (c == 'f' || c == 'F')
            {
                if (idx + 5 <= s.Length && string.Compare(s, idx, "false", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    idx += 5;
                    return false;
                }
            }
            if (c == 'n' || c == 'N')
            {
                if (idx + 4 <= s.Length && string.Compare(s, idx, "null", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    idx += 4;
                    return null;
                }
            }
            return ParseNumber(s, ref idx);
        }

        private static Dictionary<string, object> ParseDict(string s, ref int idx)
        {
            Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            idx++; // '{'
            while (idx < s.Length)
            {
                SkipWhitespace(s, ref idx);
                if (idx < s.Length && s[idx] == '}')
                {
                    idx++;
                    return dict;
                }
                if (idx < s.Length && s[idx] == ',')
                {
                    idx++;
                    continue;
                }

                string key = ParseString(s, ref idx);
                SkipWhitespace(s, ref idx);
                if (idx < s.Length && s[idx] == ':') idx++;
                object val = ParseValue(s, ref idx);
                if (key != null)
                {
                    dict[key] = val;
                }
            }
            return dict;
        }

        private static List<object> ParseList(string s, ref int idx)
        {
            List<object> list = new List<object>();
            idx++; // '['
            while (idx < s.Length)
            {
                SkipWhitespace(s, ref idx);
                if (idx < s.Length && s[idx] == ']')
                {
                    idx++;
                    return list;
                }
                if (idx < s.Length && s[idx] == ',')
                {
                    idx++;
                    continue;
                }
                list.Add(ParseValue(s, ref idx));
            }
            return list;
        }

        private static string ParseString(string s, ref int idx)
        {
            SkipWhitespace(s, ref idx);
            if (idx >= s.Length || s[idx] != '"')
                return string.Empty;

            idx++; // '"'
            StringBuilder sb = new StringBuilder();
            while (idx < s.Length)
            {
                char c = s[idx++];
                if (c == '"')
                    return sb.ToString();
                if (c == '\\' && idx < s.Length)
                {
                    char esc = s[idx++];
                    switch (esc)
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
                            if (idx + 4 <= s.Length)
                            {
                                string hex = s.Substring(idx, 4);
                                int code;
                                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                    idx += 4;
                                }
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static object ParseNumber(string s, ref int idx)
        {
            int start = idx;
            while (idx < s.Length)
            {
                char c = s[idx];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                    idx++;
                else
                    break;
            }
            string token = s.Substring(start, idx - start);
            double d;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            return 0.0;
        }

        private static void WriteValue(StringBuilder sb, object val, bool indent, int depth)
        {
            if (val == null)
            {
                sb.Append("null");
                return;
            }
            string str = val as string;
            if (str != null)
            {
                WriteEscapedString(sb, str);
                return;
            }
            if (val is bool)
            {
                sb.Append(((bool)val) ? "true" : "false");
                return;
            }
            if (val is int || val is long || val is short || val is byte)
            {
                sb.Append(Convert.ToInt64(val, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (val is double || val is float || val is decimal)
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                    sb.Append("0");
                else
                    sb.Append(d.ToString("G15", CultureInfo.InvariantCulture));
                return;
            }

            IDictionary dict = val as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    if (indent)
                    {
                        sb.AppendLine();
                        sb.Append(' ', (depth + 1) * 2);
                    }
                    WriteEscapedString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(indent ? ": " : ":");
                    WriteValue(sb, entry.Value, indent, depth + 1);
                    first = false;
                }
                if (!first && indent)
                {
                    sb.AppendLine();
                    sb.Append(' ', depth * 2);
                }
                sb.Append('}');
                return;
            }

            IEnumerable list = val as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) sb.Append(',');
                    if (indent)
                    {
                        sb.AppendLine();
                        sb.Append(' ', (depth + 1) * 2);
                    }
                    WriteValue(sb, item, indent, depth + 1);
                    first = false;
                }
                if (!first && indent)
                {
                    sb.AppendLine();
                    sb.Append(' ', depth * 2);
                }
                sb.Append(']');
                return;
            }

            WriteEscapedString(sb, val.ToString());
        }

        private static void WriteEscapedString(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 32)
                                sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>
    /// JSON 字典类型安全读取辅助扩展。
    /// </summary>
    public static class JsonAccessor
    {
        public static string Str(Dictionary<string, object> d, string key, string defVal = "")
        {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static double Num(Dictionary<string, object> d, string key, double defVal = 0.0)
        {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            if (v is double) return (double)v;
            if (v is int) return (int)v;
            double parsed;
            if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return defVal;
        }

        public static int Int(Dictionary<string, object> d, string key, int defVal = 0)
        {
            return (int)Math.Round(Num(d, key, defVal));
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool defVal = false)
        {
            if (d == null) return defVal;
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return defVal;
            if (v is bool) return (bool)v;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") return true;
            if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") return false;
            return defVal;
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (!d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            if (d == null) return new List<object>();
            object v;
            if (!d.TryGetValue(key, out v)) return new List<object>();
            return v as List<object> ?? new List<object>();
        }

        public static List<Dictionary<string, object>> ObjArr(Dictionary<string, object> d, string key)
        {
            List<Dictionary<string, object>> res = new List<Dictionary<string, object>>();
            List<object> raw = Arr(d, key);
            for (int i = 0; i < raw.Count; i++)
            {
                Dictionary<string, object> item = raw[i] as Dictionary<string, object>;
                if (item != null) res.Add(item);
            }
            return res;
        }

        public static Pt2 Pt(Dictionary<string, object> d, string key, double defX = 0.0, double defY = 0.0)
        {
            if (d == null) return new Pt2(defX, defY);
            object v;
            if (!d.TryGetValue(key, out v) || v == null)
                return new Pt2(defX, defY);

            List<object> arr = v as List<object>;
            if (arr != null && arr.Count >= 2)
            {
                return new Pt2(ToDouble(arr[0], defX), ToDouble(arr[1], defY));
            }
            Dictionary<string, object> obj = v as Dictionary<string, object>;
            if (obj != null)
            {
                return new Pt2(Num(obj, "x", defX), Num(obj, "y", defY));
            }
            return new Pt2(defX, defY);
        }

        public static List<Pt2> Pts(Dictionary<string, object> d, string key)
        {
            List<Pt2> pts = new List<Pt2>();
            List<object> raw = Arr(d, key);
            for (int i = 0; i < raw.Count; i++)
            {
                List<object> pair = raw[i] as List<object>;
                if (pair != null && pair.Count >= 2)
                {
                    pts.Add(new Pt2(ToDouble(pair[0], 0), ToDouble(pair[1], 0)));
                    continue;
                }
                Dictionary<string, object> pObj = raw[i] as Dictionary<string, object>;
                if (pObj != null)
                {
                    pts.Add(new Pt2(Num(pObj, "x", 0), Num(pObj, "y", 0)));
                }
            }
            return pts;
        }

        public static double ToDouble(object v, double defVal = 0.0)
        {
            if (v == null) return defVal;
            if (v is double) return (double)v;
            if (v is int) return (int)v;
            double d;
            if (double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            return defVal;
        }
    }
}
