using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class Product { public const string Version = "2.3.3"; }

// No answer within the time limit. Delivered: Lightroom took the request, so the work may still go on or be done.
internal sealed class NoReplyException : TimeoutException {
    public readonly bool Delivered;
    public NoReplyException(string message, bool delivered) : base(message) { Delivered = delivered; }
}
// Lightroom, or another lr command, is still busy with an earlier request. This request was not sent.
internal sealed class HostBusyException : IOException { public HostBusyException(string message) : base(message) {} }

// Holds off idle sleep, including Modern Standby after the screen turns off; the display may still turn off.
// Windows ties the request to the thread that made it: create and dispose on the thread that runs the operation.
internal sealed class KeepAwake : IDisposable {
    const uint Continuous = 0x80000000, SystemRequired = 0x00000001;
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
    readonly uint previous;
    public KeepAwake() { previous = SetThreadExecutionState(Continuous | SystemRequired); }
    public void Dispose() { SetThreadExecutionState(Continuous | previous); }
}

// On battery, Windows drops the KeepAwake request 5 minutes after the sleep timeout and freezes the command until someone wakes the computer.
// Says so once, as a note on stderr. Short commands are over before the first look; unplugging later is noticed too.
internal static class BatteryNote {
    const int FirstMs = 10000, EveryMs = 60000;
    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte AcLine, Flag, Percent, Saver; public int Left, Full; }
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out PowerStatus status);
    static readonly object Gate = new object();
    static Timer timer;
    static bool OnBattery() { PowerStatus s; return GetSystemPowerStatus(out s) && s.AcLine == 0; }
    public static void Start() { timer = new Timer(Look, null, FirstMs, EveryMs); }
    static void Look(object state) {
        lock (Gate) {
            if (timer == null || !OnBattery()) return;
            Stop();
            Cli.Note("正在用电池：无人操作时，系统会在睡眠超时再过 5 分钟后睡眠，任务随之冻结，唤醒后才继续。长任务请接上电源。");
        }
    }
    // Also called before an error is written, which must stay the last line on stderr.
    public static void Stop() { lock (Gate) { if (timer != null) timer.Dispose(); timer = null; } }
}

// Small JSON codec. Replaces JavaScriptSerializer, whose first use cost ~65 ms per command.
// Parse gives Map for objects, List<object> for arrays, int/long for integers,
// decimal (double if out of range) for other numbers, like JavaScriptSerializer did.
internal static class Json {
    public static string Encode(object obj) { var sb = new StringBuilder(256); Write(sb, obj); return sb.ToString(); }
    public static Map Parse(string text) {
        var r = new Reader(text);
        var value = r.Document();
        var map = value as Map;
        if (map == null) throw new FormatException("Expected a JSON object");
        return map;
    }
    public static object Get(Map data, string key) {
        object value;
        return data != null && data.TryGetValue(key, out value) ? value : null;
    }

    static void Write(StringBuilder sb, object v) {
        if (v == null) { sb.Append("null"); return; }
        var s = v as string;
        if (s != null) { Quote(sb, s); return; }
        if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
        if (v is char) { Quote(sb, v.ToString()); return; }
        if (v is double || v is float) {
            double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            sb.Append(Double.IsNaN(d) || Double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        if (v is Enum) { sb.Append(Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)); return; }
        var f = v as IFormattable;
        if (f != null && v.GetType().IsPrimitive || v is decimal) { sb.Append(f.ToString(null, CultureInfo.InvariantCulture)); return; }
        var dict = v as IDictionary;
        if (dict != null) {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry e in dict) {
                if (!first) sb.Append(',');
                first = false;
                Quote(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                sb.Append(':');
                Write(sb, e.Value);
            }
            sb.Append('}');
            return;
        }
        var list = v as IEnumerable;
        if (list != null) {
            sb.Append('[');
            bool first = true;
            foreach (var item in list) {
                if (!first) sb.Append(',');
                first = false;
                Write(sb, item);
            }
            sb.Append(']');
            return;
        }
        // Anonymous types and other plain objects: public properties in declaration order.
        sb.Append('{');
        bool firstProp = true;
        foreach (var p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
            if (p.GetIndexParameters().Length > 0) continue;
            if (!firstProp) sb.Append(',');
            firstProp = false;
            Quote(sb, p.Name);
            sb.Append(':');
            Write(sb, p.GetValue(v, null));
        }
        sb.Append('}');
    }

    static void Quote(StringBuilder sb, string s) {
        sb.Append('"');
        int start = 0;
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (c >= 0x20 && c != '"' && c != '\\') continue;
            sb.Append(s, start, i - start);
            switch (c) {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default: sb.Append("\\u").Append(((int)c).ToString("x4")); break;
            }
            start = i + 1;
        }
        sb.Append(s, start, s.Length - start);
        sb.Append('"');
    }

    sealed class Reader {
        readonly string s;
        int pos;
        public Reader(string text) { s = text ?? ""; }
        Exception Fail(string what) { return new FormatException("Invalid JSON at " + pos + ": " + what); }
        void Ws() { while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\n' || s[pos] == '\r' || s[pos] == '\uFEFF')) pos++; }
        public object Document() {
            Ws();
            var v = Value();
            Ws();
            if (pos != s.Length) throw Fail("trailing text");
            return v;
        }
        object Value() {
            if (pos >= s.Length) throw Fail("unexpected end");
            char c = s[pos];
            if (c == '{') return Obj();
            if (c == '[') return Arr();
            if (c == '"') return Str();
            if (Word("true")) return true;
            if (Word("false")) return false;
            if (Word("null")) return null;
            return Num();
        }
        bool Word(string w) {
            if (String.CompareOrdinal(s, pos, w, 0, w.Length) != 0) return false;
            pos += w.Length;
            return true;
        }
        Map Obj() {
            var m = new Map();
            pos++;
            Ws();
            if (pos < s.Length && s[pos] == '}') { pos++; return m; }
            while (true) {
                Ws();
                if (pos >= s.Length || s[pos] != '"') throw Fail("expected key");
                var key = Str();
                Ws();
                if (pos >= s.Length || s[pos] != ':') throw Fail("expected ':'");
                pos++;
                Ws();
                m[key] = Value();
                Ws();
                if (pos >= s.Length) throw Fail("unclosed object");
                if (s[pos] == ',') { pos++; continue; }
                if (s[pos] == '}') { pos++; return m; }
                throw Fail("expected ',' or '}'");
            }
        }
        List<object> Arr() {
            var a = new List<object>();
            pos++;
            Ws();
            if (pos < s.Length && s[pos] == ']') { pos++; return a; }
            while (true) {
                Ws();
                a.Add(Value());
                Ws();
                if (pos >= s.Length) throw Fail("unclosed array");
                if (s[pos] == ',') { pos++; continue; }
                if (s[pos] == ']') { pos++; return a; }
                throw Fail("expected ',' or ']'");
            }
        }
        string Str() {
            pos++;
            int start = pos;
            // Fast path: no escapes (e.g. multi-megabyte base64 previews).
            while (pos < s.Length && s[pos] != '"' && s[pos] != '\\') pos++;
            if (pos >= s.Length) throw Fail("unclosed string");
            if (s[pos] == '"') { pos++; return s.Substring(start, pos - 1 - start); }
            var sb = new StringBuilder(s, start, pos - start, pos - start + 16);
            while (true) {
                if (pos >= s.Length) throw Fail("unclosed string");
                char c = s[pos++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (pos >= s.Length) throw Fail("bad escape");
                char e = s[pos++];
                switch (e) {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code;
                        if (pos + 4 > s.Length || !Int32.TryParse(s.Substring(pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code))
                            throw Fail("bad \\u escape");
                        sb.Append((char)code);
                        pos += 4;
                        break;
                    default: throw Fail("bad escape");
                }
            }
        }
        object Num() {
            int start = pos;
            bool integer = true, exponent = false;
            while (pos < s.Length) {
                char c = s[pos];
                if (c >= '0' && c <= '9' || c == '-' || c == '+') { pos++; continue; }
                if (c == '.' || c == 'e' || c == 'E') { integer = false; exponent |= c != '.'; pos++; continue; }
                break;
            }
            if (pos == start) throw Fail("unexpected character");
            var t = s.Substring(start, pos - start);
            if (integer) {
                int i; long l;
                if (Int32.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out i)) return i;
                if (Int64.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) return l;
            }
            // Like JavaScriptSerializer: plain fractions are decimal, exponent forms are double.
            decimal m;
            if (!exponent && Decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out m)) return m;
            double d;
            if (Double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            throw Fail("bad number");
        }
    }
}
