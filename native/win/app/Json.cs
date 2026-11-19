// Küçük JSON yardımcıları. Ayrıştırma için .NET Framework'ün yerleşik JavaScriptSerializer'ı kullanılır.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace Gecit
{
    internal static class Json
    {
        public static Dictionary<string, object> Parse(string text)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024, RecursionLimit = 16 };
            return serializer.DeserializeObject(text) as Dictionary<string, object>;
        }

        /// <summary>JSON.stringify ile bayt bayt aynı dizgi kaçışı (el sıkışma özeti için şart).</summary>
        public static string Str(string value)
        {
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        public static string Array(params string[] values)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Str(values[i]));
            }
            return sb.Append(']').ToString();
        }

        public static string Num(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Nesne yazıcı: Obj("t", "info", "w", 1920) → {"t":"info","w":1920}. Değer string, sayı, bool ya da hazır JSON (Raw) olabilir.</summary>
        public static string Obj(params object[] pairs)
        {
            var sb = new StringBuilder("{");
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Str((string)pairs[i])).Append(':').Append(Value(pairs[i + 1]));
            }
            return sb.Append('}').ToString();
        }

        public sealed class Raw
        {
            public readonly string Text;
            public Raw(string text) { Text = text; }
        }

        private static string Value(object value)
        {
            if (value == null) return "null";
            if (value is Raw raw) return raw.Text;
            if (value is string s) return Str(s);
            if (value is bool b) return b ? "true" : "false";
            if (value is int || value is long) return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return Num(Convert.ToDouble(value, CultureInfo.InvariantCulture));
        }

        // ---- Güvenli alan okuyucular: ağdan gelen her alan türüyle birlikte doğrulanır
        public static string GetString(Dictionary<string, object> obj, string key)
        {
            object value;
            return obj != null && obj.TryGetValue(key, out value) ? value as string : null;
        }

        public static bool TryGetNumber(Dictionary<string, object> obj, string key, out double result)
        {
            result = 0;
            object value;
            if (obj == null || !obj.TryGetValue(key, out value) || value == null) return false;
            if (value is int || value is long || value is double || value is decimal || value is float)
            {
                result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return !double.IsNaN(result) && !double.IsInfinity(result);
            }
            return false;
        }

        public static Dictionary<string, object> GetObject(Dictionary<string, object> obj, string key)
        {
            object value;
            return obj != null && obj.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        /// <summary>Denetim karakterlerini atar ve uzunluğu sınırlar.</summary>
        public static string Clean(string value, int max = 64)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(Math.Min(value.Length, max));
            foreach (char c in value)
            {
                if (c < 0x20 || c == 0x7f) continue;
                if (sb.Length >= max) break;
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
