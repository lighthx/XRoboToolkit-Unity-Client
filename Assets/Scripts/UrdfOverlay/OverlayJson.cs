using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace XRoboToolkit.UrdfOverlay
{
    /// <summary>
    /// Minimal strict JSON reader used for CALIB_BUNDLE parsing. Produces
    /// Dictionary&lt;string, object&gt;, List&lt;object&gt;, string, double, bool or null.
    /// Self-contained so calibration parsing behaves identically in Editor and IL2CPP.
    /// </summary>
    public static class OverlayJson
    {
        public static object Parse(string json)
        {
            if (json == null)
            {
                throw new FormatException("JSON text is null");
            }
            Reader reader = new Reader(json);
            object value = reader.ReadValue();
            reader.SkipWhitespace();
            if (!reader.AtEnd)
            {
                throw new FormatException($"Unexpected trailing characters at {reader.Position}");
            }
            return value;
        }

        public static string Escape(string s)
        {
            if (s == null)
            {
                return "null";
            }
            StringBuilder sb = new StringBuilder(s.Length + 2);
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
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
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

        // ----------------------------------------------------------------- typed accessors

        public static Dictionary<string, object> AsObject(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static List<object> GetArray(Dictionary<string, object> obj, string key)
        {
            return obj != null && obj.TryGetValue(key, out object v) ? v as List<object> : null;
        }

        public static string GetString(Dictionary<string, object> obj, string key, string fallback = "")
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v != null)
            {
                return v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            return fallback;
        }

        public static double GetDouble(Dictionary<string, object> obj, string key, double fallback = 0.0)
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v is double d)
            {
                return d;
            }
            return fallback;
        }

        public static long GetLong(Dictionary<string, object> obj, string key, long fallback = 0)
        {
            if (obj != null && obj.TryGetValue(key, out object v))
            {
                if (v is double d && !double.IsNaN(d) && !double.IsInfinity(d))
                {
                    return (long)Math.Round(d);
                }
                if (v is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                {
                    return parsed;
                }
            }
            return fallback;
        }

        public static bool GetBool(Dictionary<string, object> obj, string key, bool fallback = false)
        {
            if (obj != null && obj.TryGetValue(key, out object v) && v is bool b)
            {
                return b;
            }
            return fallback;
        }

        public static double[] GetDoubleArray(Dictionary<string, object> obj, string key)
        {
            List<object> list = GetArray(obj, key);
            if (list == null)
            {
                return null;
            }
            double[] result = new double[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is double d))
                {
                    throw new FormatException($"'{key}[{i}]' is not a number");
                }
                result[i] = d;
            }
            return result;
        }

        public static List<string> GetStringList(Dictionary<string, object> obj, string key)
        {
            List<object> list = GetArray(obj, key);
            List<string> result = new List<string>();
            if (list == null)
            {
                return result;
            }
            for (int i = 0; i < list.Count; i++)
            {
                result.Add(list[i] as string ?? string.Empty);
            }
            return result;
        }

        // ----------------------------------------------------------------- reader

        private sealed class Reader
        {
            private readonly string _s;
            private int _i;
            private int _depth;

            public Reader(string s)
            {
                _s = s;
            }

            public int Position => _i;
            public bool AtEnd => _i >= _s.Length;

            public void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\uFEFF')
                    {
                        _i++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public object ReadValue()
            {
                SkipWhitespace();
                if (_i >= _s.Length)
                {
                    throw new FormatException("Unexpected end of JSON");
                }
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumber();
                        }
                        throw new FormatException($"Unexpected character '{c}' at {_i}");
                }
            }

            private void Expect(string literal)
            {
                if (string.CompareOrdinal(_s, _i, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException($"Expected '{literal}' at {_i}");
                }
                _i += literal.Length;
            }

            private Dictionary<string, object> ReadObject()
            {
                if (++_depth > 64)
                {
                    throw new FormatException("JSON nesting too deep");
                }
                Dictionary<string, object> obj = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++; // {
                SkipWhitespace();
                if (_i < _s.Length && _s[_i] == '}')
                {
                    _i++;
                    _depth--;
                    return obj;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (_i >= _s.Length || _s[_i] != '"')
                    {
                        throw new FormatException($"Expected object key at {_i}");
                    }
                    string key = ReadString();
                    SkipWhitespace();
                    if (_i >= _s.Length || _s[_i] != ':')
                    {
                        throw new FormatException($"Expected ':' at {_i}");
                    }
                    _i++;
                    obj[key] = ReadValue();
                    SkipWhitespace();
                    if (_i >= _s.Length)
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
                        _depth--;
                        return obj;
                    }
                    throw new FormatException($"Expected ',' or '}}' at {_i}");
                }
            }

            private List<object> ReadArray()
            {
                if (++_depth > 64)
                {
                    throw new FormatException("JSON nesting too deep");
                }
                List<object> list = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (_i < _s.Length && _s[_i] == ']')
                {
                    _i++;
                    _depth--;
                    return list;
                }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    if (_i >= _s.Length)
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
                        _depth--;
                        return list;
                    }
                    throw new FormatException($"Expected ',' or ']' at {_i}");
                }
            }

            private string ReadString()
            {
                _i++; // opening quote
                StringBuilder sb = new StringBuilder();
                while (_i < _s.Length)
                {
                    char c = _s[_i++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (_i >= _s.Length)
                    {
                        break;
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
                                throw new FormatException("Truncated unicode escape");
                            }
                            sb.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16));
                            _i += 4;
                            break;
                        default:
                            throw new FormatException($"Invalid escape '\\{e}' at {_i}");
                    }
                }
                throw new FormatException("Unterminated string");
            }

            private double ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-')
                {
                    _i++;
                }
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                    {
                        _i++;
                    }
                    else
                    {
                        break;
                    }
                }
                string token = _s.Substring(start, _i - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    throw new FormatException($"Invalid number '{token}' at {start}");
                }
                return value;
            }
        }
    }
}
