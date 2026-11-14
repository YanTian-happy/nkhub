// .NET 8 兼容层：JavaScriptSerializer 是 .NET Framework 独有的，.NET 8 里没有。
// 这里用 System.Text.Json 复刻它被 NkHub 依赖的语义：
//   1) 序列化/反序列化 public 字段（IncludeFields）——数据模型全是 public 字段
//   2) 反序列化后的动态值必须得到 string/long/double/bool/List<object>/Dictionary<string,object>，
//      而不是 JsonElement，否则 Convert.ToInt32(v)、as string 这类调用会静默失败或抛异常
//   3) 目标类型里带 object 时（List<object>、Dictionary<string,object>、
//      List<Dictionary<string,object>>…）要按目标类型逐层还原，不能直接强转
//   4) DateTime 用 "/Date(毫秒)/" 格式（JavaScriptSerializer 的老格式），
//      老的 data\*.json 和前端都按这个格式解析
// 本文件只在 .NET 8 构建（NET8_0_OR_GREATER）里参与编译；
// csc/.NET Framework 构建继续用原来的 JavaScriptSerializer，行为零变化。
#if NET8_0_OR_GREATER
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NkHub
{
    /// <summary>
    /// JavaScriptSerializer 的最小替身：成员名和原来一致，调用方不用改。
    /// </summary>
    public sealed class JsonSerializerCompat
    {
        internal static readonly JsonSerializerOptions Options = CreateOptions();

        static JsonSerializerOptions CreateOptions()
        {
            var o = new JsonSerializerOptions
            {
                // NkHub 的模型是 public 字段，不是属性
                IncludeFields = true,
                PropertyNameCaseInsensitive = true,
                // 旧数据里数字偶尔写成字符串（前端传参），读数时容忍
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
                // JavaScriptSerializer 不转义中文、< > & 和 /，保持输出字节形态接近
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = false,
            };
            o.Converters.Add(new JsDateTimeConverter());
            return o;
        }

        /// <summary>兼容旧调用（JavaScriptSerializer.MaxJsonLength），实际不生效。</summary>
        public int MaxJsonLength { get; set; }

        public string Serialize(object o)
        {
            return JsonSerializer.Serialize(o, Options);
        }

        public T Deserialize<T>(string s)
        {
            if (string.IsNullOrEmpty(s)) return default(T);
            // 目标类型里含 object / 泛型实参含 object：走 JavaScriptSerializer 的老语义（CLR 基础类型），
            // 否则 Convert.ToInt32 会拿到 JsonElement 而抛异常，List<Dictionary<string,object>> 也强转不了
            if (NeedsUnbox(typeof(T)))
                return (T)Coerce(UnboxText(s), typeof(T), 0);
            return JsonSerializer.Deserialize<T>(s, Options);
        }

        public T ConvertToType<T>(object o)
        {
            if (o == null) return default(T);
            if (o is JsonElement) o = Unbox((JsonElement)o);
            if (o is T) return (T)o;
            if (NeedsUnbox(typeof(T))) return (T)Coerce(o, typeof(T), 0);
            return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(o, Options), Options);
        }

        // ==================== 动态值 ⇄ 目标类型 ====================

        static object UnboxText(string s)
        {
            using (var doc = JsonDocument.Parse(s))
                return Unbox(doc.RootElement);
        }

        /// <summary>JsonElement → 与 JavaScriptSerializer.DeserializeObject 等价的 CLR 对象树。</summary>
        internal static object Unbox(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    var d = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var p in e.EnumerateObject()) d[p.Name] = Unbox(p.Value);
                    return d;
                case JsonValueKind.Array:
                    var list = new List<object>();
                    foreach (var it in e.EnumerateArray()) list.Add(Unbox(it));
                    return list;
                case JsonValueKind.String:
                    return e.GetString();
                case JsonValueKind.Number:
                    long l;
                    if (e.TryGetInt64(out l)) return l;
                    return e.GetDouble();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>
        /// 目标类型是否需要「按目标类型还原」：类型本身是 object，或泛型实参里有 object
        /// （List&lt;object&gt;、Dictionary&lt;string,object&gt;、List&lt;Dictionary&lt;string,object&gt;&gt;…），
        /// 或模型的字段里有 object。结果按类型缓存，热路径上只是一次查表。
        /// </summary>
        internal static bool NeedsUnbox(Type t)
        {
            bool v;
            if (Cache.TryGetValue(t, out v)) return v;
            v = ComputeNeedsUnbox(t, 0);
            Cache[t] = v;
            return v;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> Cache =
            new System.Collections.Concurrent.ConcurrentDictionary<Type, bool>();

        static bool ComputeNeedsUnbox(Type t, int depth)
        {
            if (t == null || depth > 6) return false;
            if (t == typeof(object)) return true;
            if (t.IsArray) return ComputeNeedsUnbox(t.GetElementType(), depth + 1);
            if (t.IsGenericType)
            {
                foreach (var a in t.GetGenericArguments())
                    if (ComputeNeedsUnbox(a, depth + 1)) return true;
                return false;
            }
            if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) ||
                t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) ||
                t == typeof(Guid) || t.IsValueType) return false;
            // 普通模型类：只有字段/属性里真的出现 object 才走还原路径，其余仍交给 System.Text.Json
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (ComputeNeedsUnbox(f.FieldType, depth + 1)) return true;
            return false;
        }

        /// <summary>
        /// 把 JavaScriptSerializer 风格的对象树（CLR 基础类型 + List&lt;object&gt; + Dictionary&lt;string,object&gt;）
        /// 逐层还原成目标类型。<c>null</c> 表示转换不了。
        /// </summary>
        internal static object Coerce(object v, Type t, int depth)
        {
            if (t == null || depth > 8) return v;
            if (v == null) return t.IsValueType ? Activator.CreateInstance(t) : null;
            if (v is JsonElement) v = Unbox((JsonElement)v);
            if (t == typeof(object)) return v;
            if (t.IsInstanceOfType(v)) return v;

            // 基础类型 / 数值
            if (t == typeof(string)) return v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture);
            if (t == typeof(bool)) return ToBool(v);
            if (t.IsEnum)
            {
                if (v is string) { try { return Enum.Parse(t, (string)v, true); } catch { return Activator.CreateInstance(t); } }
                return Enum.ToObject(t, Convert.ToInt64(v, CultureInfo.InvariantCulture));
            }
            if (t == typeof(int)) return Convert.ToInt32(v, CultureInfo.InvariantCulture);
            if (t == typeof(long)) return Convert.ToInt64(v, CultureInfo.InvariantCulture);
            if (t == typeof(double)) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (t == typeof(float)) return Convert.ToSingle(v, CultureInfo.InvariantCulture);
            if (t == typeof(decimal)) return Convert.ToDecimal(v, CultureInfo.InvariantCulture);
            if (t == typeof(DateTime))
            {
                DateTime dt;
                if (v is DateTime) return v;
                return JsDateTimeConverter.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out dt) ? dt : default(DateTime);
            }

            // 数组
            if (t.IsArray)
            {
                var et = t.GetElementType();
                var src = v as IEnumerable;
                if (src == null) return null;
                var items = new List<object>();
                foreach (var it in src) items.Add(Coerce(it, et, depth + 1));
                var arr = Array.CreateInstance(et, items.Count);
                for (int i = 0; i < items.Count; i++) arr.SetValue(items[i], i);
                return arr;
            }

            if (t.IsGenericType)
            {
                var def = t.GetGenericTypeDefinition();
                var gen = t.GetGenericArguments();

                // List<T> / IList<T> / ICollection<T> / IEnumerable<T> / IReadOnlyList<T> / HashSet<T>
                if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) ||
                    def == typeof(IEnumerable<>) || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>) ||
                    def == typeof(HashSet<>))
                {
                    var src = v as IEnumerable;
                    if (src == null) return null;
                    var listType = def == typeof(HashSet<>) ? typeof(HashSet<>) : typeof(List<>);
                    var list = (IList)Activator.CreateInstance(listType.MakeGenericType(gen[0]));
                    foreach (var it in src) list.Add(Coerce(it, gen[0], depth + 1));
                    return list;
                }

                // Dictionary<K,V>
                if (def == typeof(Dictionary<,>) || def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                {
                    var src = v as IDictionary;
                    if (src == null) return null;
                    var dict = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(gen[0], gen[1]));
                    foreach (DictionaryEntry e in src)
                        dict[Coerce(e.Key, gen[0], depth + 1)] = Coerce(e.Value, gen[1], depth + 1);
                    return dict;
                }
            }

            // 兜底：交给 System.Text.Json（模型类走这条）
            try
            {
                return JsonSerializer.Deserialize(JsonSerializer.Serialize(v, Options), t, Options);
            }
            catch
            {
                return null;
            }
        }

        static object ToBool(object v)
        {
            if (v is bool) return v;
            if (v is string)
            {
                bool b;
                if (bool.TryParse((string)v, out b)) return b;
                return ((string)v) == "1";
            }
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0; } catch { return false; }
        }
    }

    /// <summary>
    /// DateTime ⇄ "/Date(毫秒)/"，与 JavaScriptSerializer 的线上格式一致。
    /// 读的时候也接受 ISO 8601（手写的配置文件可能是这种）。
    /// </summary>
    internal sealed class JsDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            DateTime dt;
            return TryParse(reader.GetString(), out dt) ? dt : default(DateTime);
        }

        internal static bool TryParse(string s, out DateTime dt)
        {
            if (string.IsNullOrEmpty(s)) { dt = default(DateTime); return false; }
            s = s.Replace("\\/", "/");
            int i = s.IndexOf("/Date(", StringComparison.Ordinal);
            if (i >= 0)
            {
                int j = s.IndexOf(')', i);
                if (j > i)
                {
                    string inner = s.Substring(i + 6, j - i - 6);
                    int sign = inner.IndexOfAny(new[] { '+', '-' }, 1);
                    long ms;
                    if (long.TryParse(sign > 0 ? inner.Substring(0, sign) : inner,
                                      NumberStyles.Integer, CultureInfo.InvariantCulture, out ms))
                    {
                        dt = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
                        return true;
                    }
                }
            }
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt)) return true;
            dt = default(DateTime);
            return false;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            long ms = new DateTimeOffset(value.ToUniversalTime()).ToUnixTimeMilliseconds();
            writer.WriteStringValue("/Date(" + ms.ToString(CultureInfo.InvariantCulture) + ")/");
        }
    }
}
#endif
