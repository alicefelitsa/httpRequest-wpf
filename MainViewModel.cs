using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace HttpRequestWpf;

/// <summary>
/// 主窗口视图模型：承载请求表单、响应展示、历史记录与文件上传的全部状态与逻辑
/// </summary>
public class MainViewModel : INotifyPropertyChanged
{
    // 默认 Chrome User-Agent
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    // 全局共享的 HTTP 客户端（复用以避免连接与资源的反复创建），超时 30 秒
    private static readonly HttpClient _httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    // 超大文本保护阈值：超过此长度的 Body 不做 JSON 自动格式化（避免解析大文本时
    // 内存成倍暴涨）；响应体超过此长度只显示前面部分
    private const int MaxJsonFormatLength = 1024 * 1024;
    private const int MaxDisplayResponseLength = 1024 * 1024;

    // 用于取消请求的 Token
    private CancellationTokenSource? _cancellationTokenSource;

    // 删除操作中，防止历史选中变化回填表单
    private bool _isDeleting;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    #region 请求表单属性

    // 请求方式下拉选项（导入 cURL 时若出现新方式会自动追加）
    public System.Collections.ObjectModel.ObservableCollection<string> Methods { get; } = new()
    {
        "GET", "POST", "PUT", "DELETE", "PATCH"
    };

    private string _selectedMethod = "GET";
    // 当前选择的请求方式
    public string SelectedMethod
    {
        get => _selectedMethod;
        set => SetProperty(ref _selectedMethod, value);
    }

    private string _url = "";
    // 请求地址
    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value);
    }

    private string _headersText = "";
    // 请求头文本（每行一个 Key: Value）
    public string HeadersText
    {
        get => _headersText;
        set => SetProperty(ref _headersText, value);
    }

    private string _bodyText = "";
    // 请求体文本
    public string BodyText
    {
        get => _bodyText;
        set => SetProperty(ref _bodyText, value);
    }

    #endregion

    #region 响应与状态属性

    private string _responseStatus = "";
    // 响应状态（状态码/耗时/响应头）
    public string ResponseStatus
    {
        get => _responseStatus;
        set => SetProperty(ref _responseStatus, value);
    }

    private string _responseBody = "";
    // 响应体内容
    public string ResponseBody
    {
        get => _responseBody;
        set => SetProperty(ref _responseBody, value);
    }

    private string _statusLabel = "就绪";
    // 底部状态栏文字
    public string StatusLabel
    {
        get => _statusLabel;
        set => SetProperty(ref _statusLabel, value);
    }

    private bool _isSending;
    // 是否正在发送请求
    public bool IsSending
    {
        get => _isSending;
        set
        {
            if (SetProperty(ref _isSending, value))
            {
                OnPropertyChanged(nameof(SendButtonText));
                OnPropertyChanged(nameof(IsNotSending));
            }
        }
    }

    // 发送按钮文字（请求中显示“请求中...”）
    public string SendButtonText => IsSending ? "请求中..." : "发 送";

    // 是否未在发送请求（用于发送按钮可用性绑定）
    public bool IsNotSending => !IsSending;

    #endregion

    #region 历史记录

    // 历史记录行集合（绑定到表格）
    public ObservableCollectionEx HistoryRows { get; } = new();

    // 历史记录表格当前选中行
    private HistoryRow? _selectedHistoryRow;
    public HistoryRow? SelectedHistoryRow
    {
        get => _selectedHistoryRow;
        set
        {
            if (SetProperty(ref _selectedHistoryRow, value) && !_isDeleting && value != null)
                FillFormFromHistory(value.Item);
        }
    }

    /// <summary>
    /// 选中历史记录时回填到表单
    /// </summary>
    private void FillFormFromHistory(RequestHistoryItem item)
    {
        Url = item.Url;
        SelectedMethod = Methods.Contains(item.Method) ? item.Method : "GET";
        HeadersText = item.Headers;
        BodyText = item.Body;
    }

    /// <summary>
    /// 刷新请求历史表格
    /// </summary>
    public void RefreshHistoryList()
    {
        var previous = SelectedHistoryRow?.Item;
        _isDeleting = true;
        try
        {
            HistoryRows.Clear();
            foreach (var item in AppSettings.History)
                HistoryRows.Add(new HistoryRow(item));

            // 尽量保持原选中项
            if (previous != null)
                SelectedHistoryRow = HistoryRows.FirstOrDefault(r => ReferenceEquals(r.Item, previous));
        }
        finally
        {
            _isDeleting = false;
        }
    }

    /// <summary>
    /// 删除指定行的历史记录
    /// </summary>
    public void DeleteHistoryRow(HistoryRow? row)
    {
        if (row == null) return;
        var index = AppSettings.History.IndexOf(row.Item);
        if (index < 0) return;

        _isDeleting = true;
        try
        {
            AppSettings.History.RemoveAt(index);
            AppSettings.Save();
            RefreshHistoryList();

            // 删除后保持光标位置：选中同一索引或最后一行
            if (HistoryRows.Count > 0)
                SelectedHistoryRow = HistoryRows[Math.Min(index, HistoryRows.Count - 1)];
        }
        finally
        {
            _isDeleting = false;
        }

        StatusLabel = "已删除该条历史记录";
    }

    #endregion

    #region 文件上传

    // 文件上传列表（绑定到表格）
    public System.Collections.ObjectModel.ObservableCollection<FileUploadRow> UploadFiles { get; } = new();

    /// <summary>
    /// 添加文件到上传列表（由视图调用 OpenFileDialog 后传入路径）
    /// </summary>
    public void AddFiles(IEnumerable<string> filePaths)
    {
        var count = 0;
        foreach (var file in filePaths)
        {
            if (UploadFiles.Any(f => f.FilePath == file)) continue;
            UploadFiles.Add(new FileUploadRow { Key = "", FilePath = file });
            count++;
        }

        StatusLabel = $"已添加 {count} 个文件";
    }

    /// <summary>
    /// 清空文件列表
    /// </summary>
    public void ClearFiles()
    {
        if (UploadFiles.Count == 0)
        {
            StatusLabel = "文件列表为空";
            return;
        }

        UploadFiles.Clear();
        StatusLabel = "已清空文件列表";
    }

    /// <summary>
    /// 删除指定文件行
    /// </summary>
    public void RemoveFile(FileUploadRow? row)
    {
        if (row == null) return;
        if (UploadFiles.Remove(row))
            StatusLabel = "已删除该文件";
    }

    #endregion

    #region 命令

    private ICommand? _sendCommand;
    // 发送请求命令（async void 模式，内部自行捕获异常）
    public ICommand SendCommand => _sendCommand ??= new RelayCommand(_ => _ = SafeSendRequestAsync());

    private ICommand? _clearFilesCommand;
    // 清空文件列表命令
    public ICommand ClearFilesCommand => _clearFilesCommand ??= new RelayCommand(_ => ClearFiles());

    private ICommand? _deleteHistoryCommand;
    // 删除历史记录命令（参数为行数据）
    public ICommand DeleteHistoryCommand =>
        _deleteHistoryCommand ??= new RelayCommand(p => DeleteHistoryRow(p as HistoryRow));

    private ICommand? _removeFileCommand;
    // 删除文件命令（参数为行数据）
    public ICommand RemoveFileCommand =>
        _removeFileCommand ??= new RelayCommand(p => RemoveFile(p as FileUploadRow));

    #endregion

    /// <summary>
    /// 构造函数：加载设置与历史记录
    /// </summary>
    public MainViewModel()
    {
        AppSettings.Load();
        if (!string.IsNullOrEmpty(AppSettings.LastUrl)) Url = AppSettings.LastUrl;
        if (!string.IsNullOrEmpty(AppSettings.LastHeaders)) HeadersText = AppSettings.LastHeaders;
        if (!string.IsNullOrEmpty(AppSettings.LastBody)) BodyText = AppSettings.LastBody;
        if (!string.IsNullOrEmpty(AppSettings.LastMethod) && Methods.Contains(AppSettings.LastMethod))
            SelectedMethod = AppSettings.LastMethod;

        RefreshHistoryList();
    }

    /// <summary>
    /// 安全包装：捕获 SendRequestAsync 中未预期的异常，防止 async void 吞掉异常
    /// </summary>
    private async Task SafeSendRequestAsync()
    {
        try
        {
            await SendRequestAsync();
        }
        catch (Exception ex)
        {
            ResponseStatus = $"未预期错误：{ex.GetType().Name}\r\n{ex.Message}";
            ResponseBody = "";
            StatusLabel = "发生错误";
            IsSending = false;
        }
    }

    /// <summary>
    /// 校验输入并发送 HTTP 请求，展示响应结果
    /// </summary>
    private async Task SendRequestAsync()
    {
        if (IsSending) return;

        // 校验 URL
        var url = Url.Trim();
        if (string.IsNullOrEmpty(url))
        {
            MessageBox.Show("请输入请求地址", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            MessageBox.Show("请求地址格式不正确，请输入完整的 URL（包含 http:// 或 https://）",
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // 禁用按钮，显示加载状态
        IsSending = true;
        StatusLabel = "正在发送请求...";
        ResponseStatus = "";
        ResponseBody = "";

        // 创建取消令牌
        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            var method = SelectedMethod;
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);

            // 设置默认 User-Agent（如果用户没有在 Headers 中自定义）
            if (!request.Headers.Contains("User-Agent")) request.Headers.UserAgent.ParseAdd(DefaultUserAgent);

            // 只有在 URL 不为空时才保存（避免清除后又被覆盖）
            if (!string.IsNullOrEmpty(url))
            {
                AppSettings.LastUrl = url;
                AppSettings.LastHeaders = HeadersText;
                // 超大 Body 截断后再保存，避免配置文件与内存膨胀
                AppSettings.LastBody = AppSettings.LimitPersistLength(BodyText);
                AppSettings.LastMethod = method;
                AppSettings.Save();
            }

            // 设置 Headers
            var headersText = HeadersText.Trim();
            if (!string.IsNullOrEmpty(headersText))
                foreach (var line in headersText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmedLine = line.Trim();
                    if (string.IsNullOrEmpty(trimmedLine)) continue;

                    var colonIndex = trimmedLine.IndexOf(':');
                    if (colonIndex <= 0) continue;

                    var key = trimmedLine[..colonIndex].Trim();
                    var value = trimmedLine[(colonIndex + 1)..].Trim();

                    // 部分 Header 属于 Content 级别，需要特殊处理
                    if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                        continue; // Content-Type 在设置 Content 时处理
                    request.Headers.TryAddWithoutValidation(key, value);
                }

            // 设置 Body（仅非 GET 请求）
            var bodyText = BodyText;
            var hasFiles = UploadFiles.Count > 0;

            if (!method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                if (hasFiles)
                {
                    // 有文件时，使用 multipart/form-data
                    var multipartContent = new MultipartFormDataContent();
                    // 跟踪打开的文件流，请求完成后统一释放
                    var openedStreams = new List<FileStream>();

                    // 如果有 Body 内容，也作为表单字段添加
                    if (!string.IsNullOrEmpty(bodyText))
                        multipartContent.Add(new StringContent(bodyText, Encoding.UTF8), "body");

                    // 添加文件，使用表格中用户输入的 KEY 作为字段名
                    foreach (var item in UploadFiles)
                    {
                        var fileStream = File.OpenRead(item.FilePath);
                        openedStreams.Add(fileStream);
                        var fileContent = new StreamContent(fileStream);
                        var fileName = Path.GetFileName(item.FilePath);
                        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
                        var key = string.IsNullOrEmpty(item.Key) ? "file" : item.Key;
                        multipartContent.Add(fileContent, key, fileName);
                    }

                    request.Content = multipartContent;

                    // 发送请求并计时
                    var sw = Stopwatch.StartNew();
                    using var response = await _httpClient.SendAsync(request, _cancellationTokenSource.Token);
                    sw.Stop();

                    // 读取响应
                    var responseBody = await response.Content.ReadAsStringAsync();

                    // 构建状态信息
                    var statusBuilder = new StringBuilder();
                    statusBuilder.AppendLine($"状态码：{(int)response.StatusCode} {response.ReasonPhrase}");
                    statusBuilder.AppendLine($"耗时：{sw.ElapsedMilliseconds} ms");
                    statusBuilder.AppendLine();
                    statusBuilder.AppendLine("--- 响应头 ---");
                    foreach (var header in response.Headers)
                        statusBuilder.AppendLine($"  {header.Key}: {string.Join(", ", header.Value)}");
                    foreach (var header in response.Content.Headers)
                        statusBuilder.AppendLine($"  {header.Key}: {string.Join(", ", header.Value)}");

                    // 尝试格式化 JSON；超大响应体截断显示，避免占用过多内存
                    var displayBody = TryFormatJson(responseBody);
                    if (displayBody.Length > MaxDisplayResponseLength)
                        displayBody = displayBody[..MaxDisplayResponseLength] +
                                      "\r\n\r\n[响应内容过大，仅显示前 1 MB]";

                    ResponseStatus = statusBuilder.ToString();
                    ResponseBody = displayBody;
                    StatusLabel =
                        $"完成 | {(int)response.StatusCode} {response.ReasonPhrase} | {sw.ElapsedMilliseconds}ms | 响应大小：{responseBody.Length} 字符";

                    // 保存请求历史
                    AppSettings.AddHistory(method, url, HeadersText, bodyText);
                    RefreshHistoryList();

                    // 释放所有打开的文件流
                    foreach (var s in openedStreams)
                        s.Dispose();
                }
                else if (!string.IsNullOrEmpty(bodyText))
                {
                    // 没有文件时，使用普通 body
                    // 从 Headers 中获取 Content-Type
                    string? contentType = null;
                    if (!string.IsNullOrEmpty(headersText))
                        foreach (var line in headersText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        {
                            var trimmedLine = line.Trim();
                            var colonIndex = trimmedLine.IndexOf(':');
                            if (colonIndex <= 0) continue;
                            var key = trimmedLine[..colonIndex].Trim();
                            if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                            {
                                contentType = trimmedLine[(colonIndex + 1)..].Trim();
                                break;
                            }
                        }

                    var stringContent = new StringContent(bodyText, Encoding.UTF8);
                    if (!string.IsNullOrEmpty(contentType))
                        stringContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                    request.Content = stringContent;
                }
            }

            // 无文件上传时，发送请求并计时
            if (!hasFiles)
            {
                var sw = Stopwatch.StartNew();
                using var response = await _httpClient.SendAsync(request, _cancellationTokenSource.Token);
                sw.Stop();

                var responseBody = await response.Content.ReadAsStringAsync();

                var statusBuilder = new StringBuilder();
                statusBuilder.AppendLine($"状态码：{(int)response.StatusCode} {response.ReasonPhrase}");
                statusBuilder.AppendLine($"耗时：{sw.ElapsedMilliseconds} ms");
                statusBuilder.AppendLine();
                statusBuilder.AppendLine("--- 响应头 ---");
                foreach (var header in response.Headers)
                    statusBuilder.AppendLine($"  {header.Key}: {string.Join(", ", header.Value)}");
                foreach (var header in response.Content.Headers)
                    statusBuilder.AppendLine($"  {header.Key}: {string.Join(", ", header.Value)}");

                var displayBody = TryFormatJson(responseBody);
                if (displayBody.Length > MaxDisplayResponseLength)
                    displayBody = displayBody[..MaxDisplayResponseLength] +
                                  "\r\n\r\n[响应内容过大，仅显示前 1 MB]";

                ResponseStatus = statusBuilder.ToString();
                ResponseBody = displayBody;
                StatusLabel =
                    $"完成 | {(int)response.StatusCode} {response.ReasonPhrase} | {sw.ElapsedMilliseconds}ms | 响应大小：{responseBody.Length} 字符";

                AppSettings.AddHistory(method, url, HeadersText, bodyText);
                RefreshHistoryList();
            }
        }
        catch (TaskCanceledException)
        {
            ResponseStatus = "请求超时（30秒）";
            ResponseBody = "";
            StatusLabel = "请求超时";
        }
        catch (HttpRequestException ex)
        {
            // 提取错误代码和简要信息
            var errorCode = "未知错误";
            var errorMessage = ex.Message;

            // 尝试从消息中提取错误代码
            if (ex.InnerException is SocketException socketEx)
            {
                errorCode = $"{socketEx.ErrorCode}";
                errorMessage = socketEx.Message;
            }
            else if (ex.StatusCode.HasValue)
            {
                errorCode = $"HTTP {ex.StatusCode.Value}";
            }

            ResponseStatus = $"错误代码：{errorCode}\r\n错误信息：{errorMessage}";
            ResponseBody = "";
            StatusLabel = "请求失败";
        }
        catch (Exception ex)
        {
            ResponseStatus = $"错误类型：{ex.GetType().Name}\r\n错误信息：{ex.Message}";
            ResponseBody = "";
            StatusLabel = "发生错误";
        }
        finally
        {
            IsSending = false;

            // 清理取消令牌
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    /// <summary>
    /// 解析 cURL 命令并回填到请求表单（类似 Postman 的 Import）
    /// </summary>
    public void ImportCurl(string curlText)
    {
        var result = CurlParser.TryParse(curlText, out var error);
        if (result == null)
        {
            MessageBox.Show(error, "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 回填请求方式（下拉框没有的方式自动追加，如 HEAD/OPTIONS）
        if (!Methods.Contains(result.Method)) Methods.Add(result.Method);
        SelectedMethod = result.Method;
        Url = result.Url;
        HeadersText = string.Join(Environment.NewLine, result.Headers.Select(h => $"{h.Key}: {h.Value}"));
        BodyText = TryFormatJson(result.Body);

        // 回填文件上传列表（-F key=@路径）
        UploadFiles.Clear();
        foreach (var file in result.Files)
            UploadFiles.Add(new FileUploadRow { Key = file.Key, FilePath = file.FilePath });

        StatusLabel = result.Files.Count > 0
            ? $"已从 cURL 命令导入（含 {result.Files.Count} 个上传文件）"
            : "已从 cURL 命令导入";
    }

    /// <summary>
    /// 请求体输入框失去焦点时自动格式化 JSON
    /// </summary>
    public void FormatBodyJson()
    {
        var bodyText = BodyText.Trim();
        if (string.IsNullOrEmpty(bodyText))
            return;
        // 超大 Body 跳过自动格式化，避免解析大文本时内存暴涨
        if (bodyText.Length > MaxJsonFormatLength)
            return;

        // 尝试格式化 JSON
        var formattedJson = TryFormatJson(bodyText);

        // 如果格式化成功且与原文本不同，则更新
        if (formattedJson != bodyText)
        {
            BodyText = formattedJson;
            StatusLabel = "已自动格式化 JSON";
        }
    }

    /// <summary>
    /// 尝试将字符串格式化为美化的 JSON，如果不是 JSON 则原样返回
    /// </summary>
    public static string TryFormatJson(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        // 超大文本不做 JSON 解析：解析/缩进重写会产生多份拷贝，
        // 对几百 MB 的文本会造成 GB 级内存开销
        if (input.Length > MaxJsonFormatLength) return input;

        var trimmed = input.TrimStart();
        // 简单判断是否可能是 JSON
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
            return input;

        try
        {
            using var doc = JsonDocument.Parse(input);
            using var stream = new MemoryStream();
            using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            doc.WriteTo(writer);
            writer.Flush();
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch
        {
            return input;
        }
    }
}

/// <summary>
/// 历史记录表格的一行（包装持久化数据项，支持属性变更通知）
/// </summary>
public class HistoryRow : INotifyPropertyChanged
{
    public HistoryRow(RequestHistoryItem item) => Item = item;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // 底层持久化数据项
    public RequestHistoryItem Item { get; }

    // 请求方式
    public string Method => Item.Method;
    // 请求地址
    public string Url => Item.Url;
    // 格式化后的时间文本
    public string TimeText => Item.Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>
/// 文件上传列表的一行（支持 KEY 与路径编辑）
/// </summary>
public class FileUploadRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private string _key = "";
    // 表单字段名（KEY），为空时使用默认的 "file"
    public string Key
    {
        get => _key;
        set
        {
            _key = value?.Trim() ?? "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Key)));
        }
    }

    private string _filePath = "";
    // 文件的本地完整路径（修改后自动刷新文件大小）
    public string FilePath
    {
        get => _filePath;
        set
        {
            _filePath = value?.Trim() ?? "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FilePath)));
            UpdateSize();
        }
    }

    private string _sizeText = "";
    // 文件大小的显示文本
    public string SizeText
    {
        get => _sizeText;
        private set
        {
            _sizeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }

    public FileUploadRow() { }

    /// <summary>
    /// 根据文件路径刷新文件大小显示
    /// </summary>
    private void UpdateSize()
    {
        try
        {
            var fileInfo = new FileInfo(_filePath);
            SizeText = FormatFileSize(fileInfo.Length);
        }
        catch
        {
            SizeText = "-";
        }
    }

    /// <summary>
    /// 格式化文件大小
    /// </summary>
    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}

/// <summary>
/// 简单的命令实现
/// </summary>
public class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

/// <summary>
/// 历史记录行集合（便于在视图模型中引用）
/// </summary>
public class ObservableCollectionEx : System.Collections.ObjectModel.ObservableCollection<HistoryRow>
{
}
