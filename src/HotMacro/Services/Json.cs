using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HotMacro.Services
{
    /// <summary>
    /// 설정 파일용 작은 JSON 읽기·쓰기. 외부 패키지 없이 exe 하나로 두려고 직접 둔다.
    /// 객체는 Dictionary&lt;string, object&gt;, 배열은 List&lt;object&gt;, 숫자는 double로 읽는다.
    /// </summary>
    internal static class Json
    {
        public static object Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var p = new Parser(text);
            p.SkipWhitespace();
            var v = p.ReadValue(0);
            p.SkipWhitespace();
            if (!p.AtEnd) throw p.Error("값 뒤에 글자가 더 있습니다");
            return v;
        }

        public static string Write(object value)
        {
            var sb = new StringBuilder(4096);
            WriteValue(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                    else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case IDictionary<string, object> obj:
                    if (obj.Count == 0) { sb.Append("{}"); break; }
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in obj)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, depth + 1);
                        WriteString(sb, kv.Key);
                        sb.Append(": ");
                        WriteValue(sb, kv.Value, depth + 1);
                    }
                    NewLine(sb, depth);
                    sb.Append('}');
                    break;
                case IList list:
                    if (list.Count == 0) { sb.Append("[]"); break; }
                    sb.Append('[');
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        NewLine(sb, depth + 1);
                        WriteValue(sb, list[i], depth + 1);
                    }
                    NewLine(sb, depth);
                    sb.Append(']');
                    break;
                default:
                    throw new ArgumentException("JSON으로 쓸 수 없는 값: " + v.GetType().Name);
            }
        }

        private static void NewLine(StringBuilder sb, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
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
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private const int MaxDepth = 64;
            private readonly string _s;
            private int _i;

            public Parser(string s) { _s = s; }

            public bool AtEnd => _i >= _s.Length;

            public FormatException Error(string msg) => new FormatException($"{msg} (위치 {_i})");

            public void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    char c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == (char)0xFEFF) _i++;
                    else break;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth) throw Error("너무 깊게 겹쳐 있습니다");
                if (AtEnd) throw Error("값이 없습니다");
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
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw Error($"알 수 없는 글자 '{c}'");
                }
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++; // {
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}') { _i++; return d; }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"') throw Error("이름이 와야 합니다");
                    string key = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':') throw Error("':'가 와야 합니다");
                    _i++;
                    SkipWhitespace();
                    d[key] = ReadValue(depth + 1);
                    SkipWhitespace();
                    if (AtEnd) throw Error("'}'가 없습니다");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; return d; }
                    throw Error("',' 또는 '}'가 와야 합니다");
                }
            }

            private List<object> ReadArray(int depth)
            {
                var list = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']') { _i++; return list; }
                while (true)
                {
                    SkipWhitespace();
                    list.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd) throw Error("']'가 없습니다");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; return list; }
                    throw Error("',' 또는 ']'가 와야 합니다");
                }
            }

            private string ReadString()
            {
                _i++; // "
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("문자열이 닫히지 않았습니다");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (AtEnd) throw Error("잘린 이스케이프");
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
                            if (_i + 4 > _s.Length) throw Error("잘린 \\u");
                            if (!int.TryParse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                throw Error("잘못된 \\u");
                            sb.Append((char)code);
                            _i += 4;
                            break;
                        default: throw Error($"알 수 없는 이스케이프 '\\{e}'");
                    }
                }
            }

            private double ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                while (!AtEnd && "0123456789.eE+-".IndexOf(_s[_i]) >= 0) _i++;
                var token = _s.Substring(start, _i - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    throw Error($"잘못된 숫자 '{token}'");
                return d;
            }

            private void Expect(string word)
            {
                if (_i + word.Length > _s.Length || string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
                    throw Error($"'{word}'가 와야 합니다");
                _i += word.Length;
            }
        }
    }

    /// <summary>읽은 JSON 객체에서 값을 기본값·범위와 함께 꺼낸다. 없거나 모양이 다르면 기본값.</summary>
    internal sealed class JsonObj
    {
        private readonly Dictionary<string, object> _d;

        public JsonObj(object o)
        {
            _d = o as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public bool Has(string key) => _d.ContainsKey(key);

        public string Str(string key, string def)
            => _d.TryGetValue(key, out var v) && v is string s ? s : def;

        public double Dbl(string key, double def)
            => _d.TryGetValue(key, out var v) && v is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? d : def;

        public int Int(string key, int def, int min = int.MinValue, int max = int.MaxValue)
        {
            if (!_d.TryGetValue(key, out var v) || !(v is double d) || double.IsNaN(d)) return def;
            if (d < min) return min;
            if (d > max) return max;
            return (int)Math.Round(d);
        }

        public int? NullableInt(string key, int min, int max)
        {
            if (!_d.TryGetValue(key, out var v) || !(v is double d) || double.IsNaN(d)) return null;
            if (d < min) return min;
            if (d > max) return max;
            return (int)Math.Round(d);
        }

        public bool Bool(string key, bool def)
            => _d.TryGetValue(key, out var v) && v is bool b ? b : def;

        public T Enum<T>(string key, T def) where T : struct
        {
            var s = Str(key, null);
            if (s != null && System.Enum.TryParse<T>(s, true, out var r) && System.Enum.IsDefined(typeof(T), r)) return r;
            return def;
        }

        public List<object> Arr(string key)
            => _d.TryGetValue(key, out var v) && v is List<object> l ? l : new List<object>();

        public JsonObj Obj(string key)
            => new JsonObj(_d.TryGetValue(key, out var v) ? v : null);
    }
}
