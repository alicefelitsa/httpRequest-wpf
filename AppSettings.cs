using System.IO;
using System.Text.Json;

namespace HttpRequestWpf;

/// <summary>
/// 应用程序全局设置与请求历史记录管理（持久化到本地 settings.json）
/// </summary>
public static class AppSettings
{
    // 配置文件保存路径（用户 ApplicationData 目录下的 HttpDebugTool\settings.json）
    private static readonly string _settingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HttpDebugTool", "settings.json");

    // 上次使用的请求地址
    public static string LastUrl { get; set; } = "";
    // 上次使用的请求头
    public static string LastHeaders { get; set; } = "";
    // 上次使用的请求体
    public static string LastBody { get; set; } = "";
    // 上次使用的请求方式
    public static string LastMethod { get; set; } = "GET";

    // 请求历史（最多保存 50 条）
    public static List<RequestHistoryItem> History { get; set; } = new();
    // 历史记录最大保存条数
    private const int MaxHistoryCount = 50;

    // 持久化到 settings.json 的 Body 长度上限（字符数）。
    // 超大 Body（如几百 MB 文本）若完整保存，会导致配置文件膨胀、
    // 每次发送序列化开销巨大、下次启动加载时内存暴涨，因此截断保存
    private const int MaxPersistBodyLength = 256 * 1024;

    // 配置文件自身的合理大小上限（字节）。
    // 正常情况：50 条历史 × 256KB Body + 头/地址 + 缩进格式，远小于 20MB。
    // 旧版本曾把超大 Body 完整写入，产生过 GB 级配置文件，
    // 启动时若整体读入内存会造成内存暴涨，因此超限文件直接弃用
    // （下次保存时会自动重建为干净的小文件）
    private const long MaxSettingsFileSize = 20L * 1024 * 1024;

    /// <summary>
    /// 将超长文本截断到持久化上限，用于历史记录与上次输入内容的保存
    /// </summary>
    public static string LimitPersistLength(string value)
    {
        return value.Length <= MaxPersistBodyLength ? value : value[..MaxPersistBodyLength];
    }

    /// <summary>
    /// 从本地配置文件加载设置与历史记录
    /// </summary>
    public static void Load()
    {
        try
        {
            if (File.Exists(_settingsFile))
            {
                // 超限的配置文件（旧版本被超大 Body 撑大）直接删除弃用，
                // 避免 File.ReadAllText 把 GB 级文件整体读入内存；
                // 下次保存时会自动重建为干净的小文件
                if (new FileInfo(_settingsFile).Length > MaxSettingsFileSize)
                {
                    File.Delete(_settingsFile);
                    return;
                }

                var json = File.ReadAllText(_settingsFile);
                var settings = JsonSerializer.Deserialize<AppSettingsData>(json);
                if (settings != null)
                {
                    LastUrl = settings.LastUrl ?? "";
                    LastHeaders = settings.LastHeaders ?? "";
                    LastBody = LimitPersistLength(settings.LastBody ?? "");
                    LastMethod = settings.LastMethod ?? "GET";
                    History = settings.History ?? new List<RequestHistoryItem>();
                    // 旧版本可能已保存过超大 Body，加载时统一截断，
                    // 下次保存后配置文件即恢复正常大小
                    foreach (var item in History)
                        item.Body = LimitPersistLength(item.Body);
                }
            }
        }
        catch
        {
            // 忽略加载错误
        }
    }

    /// <summary>
    /// 将当前设置与历史记录保存到本地配置文件
    /// </summary>
    public static void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var data = new AppSettingsData
            {
                LastUrl = LastUrl,
                LastHeaders = LastHeaders,
                LastBody = LastBody,
                LastMethod = LastMethod,
                History = History
            };
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(_settingsFile, json);
        }
        catch
        {
            // 忽略保存错误
        }
    }

    /// <summary>
    /// 添加一条请求历史记录
    /// </summary>
    public static void AddHistory(string method, string url, string headers, string body)
    {
        // 移除相同 URL+Method 的旧记录
        History.RemoveAll(h => h.Method == method && h.Url == url);

        // 插入到最前面（超大 Body 截断保存，避免配置文件与内存膨胀）
        History.Insert(0, new RequestHistoryItem
        {
            Method = method,
            Url = url,
            Headers = headers,
            Body = LimitPersistLength(body),
            Timestamp = DateTime.Now
        });

        // 超出上限则移除最旧的
        while (History.Count > MaxHistoryCount)
        {
            History.RemoveAt(History.Count - 1);
        }

        Save();
    }
}

/// <summary>
/// 单条请求历史记录
/// </summary>
public class RequestHistoryItem
{
    // 请求方式（GET/POST 等）
    public string Method { get; set; } = "GET";
    // 请求地址
    public string Url { get; set; } = "";
    // 请求头
    public string Headers { get; set; } = "";
    // 请求体
    public string Body { get; set; } = "";
    // 请求发生的时间
    public DateTime Timestamp { get; set; }
}

/// <summary>
/// 配置文件的序列化/反序列化数据模型
/// </summary>
public class AppSettingsData
{
    // 上次使用的请求地址
    public string LastUrl { get; set; } = "";
    // 上次使用的请求头
    public string LastHeaders { get; set; } = "";
    // 上次使用的请求体
    public string LastBody { get; set; } = "";
    // 上次使用的请求方式
    public string LastMethod { get; set; } = "GET";
    // 请求历史记录列表
    public List<RequestHistoryItem> History { get; set; } = new();
}
