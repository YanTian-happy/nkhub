// .NET 8 兼容层：JavaScriptSerializer 是 .NET Framework 独有的，.NET 8 里没有。
// 这里用 System.Text.Json 复刻它被 NkHub 依赖的三个语义：
//   1) 序列化/反序列化 public 字段（IncludeFields）——数据模型全是 public 字段
//   2) 反序列化 Dictionary<string,object> 必须得到 string/long/double/bool/
//      List<object>/Dictionary<string,object>，而不是 JsonElement，
//      否则 Convert.ToInt32(v)、as string 这类调用会静默失败或抛异常
//   3) DateTime 用 "/Date(毫秒)/" 格式（JavaScriptSerializer 的老格式），
//      老的 data\*.json 和前端都按这个格式解析
// 本文件只在 .NET 8 构建（NET8_0_OR_GREATER）里参与编译；
// csc/.NET Framework 构建继续用原来的 JavaScriptSerializer，行为零变化。
#if NET8_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Globalization;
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
            // 动态字典：走老语义（CLR 基础类型），否则 Convert.ToInt32 会拿到 JsonElement 而抛异常
            if (typeof(T) == typeof(object) || typeof(T) == typeof(Dictionary<string, object>))
            {
                using (var doc = JsonDocument.Parse(s))
                    return (T)Unbox(doc.RootElement);
            }
            return JsonSerializer.Deserialize<T>(s, Options);
        }

        public T ConvertToType<T>(object o)
        {
            if (o == null) return default(T);
            if (o is T) return (T)o;
            if (o is JsonElement) return (T)Unbox((JsonElement)o);
            return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(o, Options), Options);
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
    }

    /// <summary>
    /// DateTime ⇄ "/Date(毫秒)/"，与 JavaScriptSerializer 的线上格式一致。
    /// 读的时候也接受 ISO 8601（手写的配置文件可能是这种）。
    /// </summary>
    internal sealed class JsDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string s = reader.GetString();
            if (string.IsNullOrEmpty(s)) return default(DateTime);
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
                        return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
                }
            }
            DateTime dt;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt)) return dt;
            return default(DateTime);
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            long ms = new DateTimeOffset(value.ToUniversalTime()).ToUnixTimeMilliseconds();
            writer.WriteStringValue("/Date(" + ms.ToString(CultureInfo.InvariantCulture) + ")/");
        }
    }
}
#endif
