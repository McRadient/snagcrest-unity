using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SnagCrestSdk.Core
{
    // Small JSON reader/writer so the package has no dependencies.
    public static class Json
    {
        public static string Write(object value) { var b = new StringBuilder(); Write(b, value); return b.ToString(); }

        static void Write(StringBuilder b, object v)
        {
            if (v == null) b.Append("null");
            else if (v is string s) Str(b, s);
            else if (v is bool f) b.Append(f ? "true" : "false");
            else if (v is int || v is long || v is double || v is float)
                b.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
            else if (v is IDictionary d)
            {
                b.Append('{'); var first = true;
                foreach (DictionaryEntry e in d)
                {
                    if (!first) b.Append(','); first = false;
                    Str(b, (string)e.Key); b.Append(':'); Write(b, e.Value);
                }
                b.Append('}');
            }
            else if (v is IEnumerable list)
            {
                b.Append('['); var first = true;
                foreach (var item in list) { if (!first) b.Append(','); first = false; Write(b, item); }
                b.Append(']');
            }
            else Str(b, v.ToString());
        }

        static void Str(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c == '\n') b.Append("\\n");
                else if (c < 32) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            b.Append('"');
        }

        // Objects become Dictionary<string,object>, arrays List<object>, numbers double.
        public static object Read(string text) { var i = 0; return Value(text, ref i, 0); }

        static object Value(string t, ref int i, int depth)
        {
            if (depth > 32) throw new FormatException("JSON too deep");
            Skip(t, ref i);
            var c = t[i];
            if (c == '"') return ReadStr(t, ref i);
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++; Skip(t, ref i);
                while (t[i] != '}')
                {
                    var k = ReadStr(t, ref i); Skip(t, ref i); i++; // ':'
                    d[k] = Value(t, ref i, depth + 1); Skip(t, ref i);
                    if (t[i] == ',') { i++; Skip(t, ref i); }
                }
                i++; return d;
            }
            if (c == '[')
            {
                var l = new List<object>(); i++; Skip(t, ref i);
                while (t[i] != ']')
                {
                    l.Add(Value(t, ref i, depth + 1)); Skip(t, ref i);
                    if (t[i] == ',') { i++; Skip(t, ref i); }
                }
                i++; return l;
            }
            if (string.CompareOrdinal(t, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(t, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(t, i, "null", 0, 4) == 0) { i += 4; return null; }
            var start = i;
            while (i < t.Length && "+-.eE0123456789".IndexOf(t[i]) >= 0) i++;
            return double.Parse(t.Substring(start, i - start), CultureInfo.InvariantCulture);
        }

        static void Skip(string t, ref int i) { while (i < t.Length && char.IsWhiteSpace(t[i])) i++; }

        static string ReadStr(string t, ref int i)
        {
            if (t[i] != '"') throw new FormatException("Expected a string");
            var b = new StringBuilder(); i++;
            while (t[i] != '"')
            {
                var c = t[i++];
                if (c != '\\') { b.Append(c); continue; }
                var e = t[i++];
                if (e == 'n') b.Append('\n');
                else if (e == 't') b.Append('\t');
                else if (e == 'r') b.Append('\r');
                else if (e == 'b') b.Append('\b');
                else if (e == 'f') b.Append('\f');
                else if (e == 'u') { b.Append((char)int.Parse(t.Substring(i, 4), NumberStyles.HexNumber)); i += 4; }
                else b.Append(e);
            }
            i++; return b.ToString();
        }
    }
}
