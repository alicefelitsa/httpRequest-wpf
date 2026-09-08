using System.Text;

namespace HttpRequestWpf;

/// <summary>
/// cURL 命令中的文件表单项（-F / --form key=@路径）
/// </summary>
public class CurlFormFile
{
    // 表单字段名（KEY）
    public string Key { get; set; } = "";

    // 本地文件路径
    public string FilePath { get; set; } = "";
}

/// <summary>
/// cURL 命令解析结果
/// </summary>
public class CurlParseResult
{
    // 请求方式（GET/POST/...）
    public string Method { get; set; } = "GET";

    // 请求地址
    public string Url { get; set; } = "";

    // 请求头（保持出现顺序）
    public List<KeyValuePair<string, string>> Headers { get; } = new();

    // 请求体文本
    public string Body { get; set; } = "";

    // 文件上传项（-F key=@路径）
    public List<CurlFormFile> Files { get; } = new();
}

/// <summary>
/// cURL 命令解析器：识别常用参数并映射到请求表单（类似 Postman 的 Import）
/// </summary>
public static class CurlParser
{
    // 带值的短选项字符（值可紧跟在选项后，如 -XPOST；捆绑解析到此为止）
    private const string ShortValueOptions = "XHdFubAemoxUwQTc";

    /// <summary>
    /// 解析 cURL 命令文本，失败时返回 null 并给出错误说明
    /// </summary>
    public static CurlParseResult? TryParse(string command, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(command))
        {
            error = "请先粘贴 cURL 命令";
            return null;
        }

        var tokens = Tokenize(command);
        if (tokens.Count == 0)
        {
            error = "请先粘贴 cURL 命令";
            return null;
        }

        var result = new CurlParseResult();
        var dataParts = new List<string>();
        var formFields = new List<string>();
        string? explicitMethod = null;
        string? jsonBody = null;
        bool useGet = false;
        bool headOnly = false;
        bool ensureJsonContentType = false;

        var idx = 0;
        // 跳过命令名（curl / curl.exe）
        if (tokens[0].Equals("curl", StringComparison.OrdinalIgnoreCase) ||
            tokens[0].EndsWith("curl.exe", StringComparison.OrdinalIgnoreCase))
            idx = 1;

        while (idx < tokens.Count)
        {
            var token = tokens[idx];
            idx++;

            // "--" 之后全部为位置参数
            if (token == "--")
            {
                while (idx < tokens.Count)
                {
                    if (result.Url.Length == 0) result.Url = tokens[idx];
                    idx++;
                }
                break;
            }

            // 长选项（支持 --name=value 内联值形式）
            if (token.StartsWith("--"))
            {
                string name;
                string? inlineValue = null;
                var eq = token.IndexOf('=');
                if (eq >= 0)
                {
                    name = token[..eq];
                    inlineValue = token[(eq + 1)..];
                }
                else
                {
                    name = token;
                }

                string NextValue()
                {
                    if (inlineValue != null) return inlineValue;
                    return idx < tokens.Count ? tokens[idx++] : "";
                }

                switch (name.ToLowerInvariant())
                {
                    case "--request": explicitMethod = NextValue(); break;
                    case "--url":
                        if (result.Url.Length == 0) result.Url = NextValue();
                        break;
                    case "--header": AddHeader(result, NextValue()); break;
                    case "--data":
                    case "--data-raw":
                    case "--data-binary":
                    case "--data-ascii":
                        dataParts.Add(NextValue());
                        break;
                    case "--data-urlencode":
                        dataParts.Add(UrlEncodeData(NextValue()));
                        break;
                    case "--json":
                        jsonBody = NextValue();
                        ensureJsonContentType = true;
                        break;
                    case "--form": AddForm(result, NextValue(), formFields); break;
                    case "--user": AddBasicAuth(result, NextValue()); break;
                    case "--user-agent": AddHeader(result, "User-Agent: " + NextValue()); break;
                    case "--referer": AddHeader(result, "Referer: " + NextValue()); break;
                    case "--cookie": AddHeader(result, "Cookie: " + NextValue()); break;
                    case "--get": useGet = true; break;
                    case "--head": headOnly = true; break;
                    // 以下选项带值但与请求内容无关，仅消费掉参数值
                    case "--max-time":
                    case "--connect-timeout":
                    case "--retry":
                    case "--retry-delay":
                    case "--output":
                    case "--cookie-jar":
                    case "--cert":
                    case "--key":
                    case "--cacert":
                    case "--capath":
                    case "--ciphers":
                    case "--proxy":
                    case "--proxy-user":
                    case "--upload-file":
                    case "--write-out":
                    case "--resolve":
                    case "--socks5":
                    case "--socks5-hostname":
                    case "--unix-socket":
                    case "--interface":
                    case "--aws-sigv4":
                    case "--oauth2-bearer":
                    case "--doh-url":
                        NextValue();
                        break;
                    default:
                        // 未知长选项（如 --compressed --insecure 等开关）直接忽略
                        break;
                }
                continue;
            }

            // 短选项（可捆绑如 -sS，带值时值可紧跟如 -XPOST）
            if (token.StartsWith("-") && token.Length > 1)
            {
                for (var i = 1; i < token.Length; i++)
                {
                    var c = token[i];

                    string ShortValue()
                    {
                        var attached = token[(i + 1)..];
                        if (attached.Length > 0) return attached;
                        return idx < tokens.Count ? tokens[idx++] : "";
                    }

                    switch (c)
                    {
                        case 'X': explicitMethod = ShortValue(); break;
                        case 'H': AddHeader(result, ShortValue()); break;
                        case 'd': dataParts.Add(ShortValue()); break;
                        case 'F': AddForm(result, ShortValue(), formFields); break;
                        case 'u': AddBasicAuth(result, ShortValue()); break;
                        case 'A': AddHeader(result, "User-Agent: " + ShortValue()); break;
                        case 'e': AddHeader(result, "Referer: " + ShortValue()); break;
                        case 'b': AddHeader(result, "Cookie: " + ShortValue()); break;
                        case 'G': useGet = true; break;
                        case 'I': headOnly = true; break;
                        case 'm':
                        case 'o':
                        case 'x':
                        case 'U':
                        case 'w':
                        case 'Q':
                        case 'T':
                        case 'c':
                            ShortValue();
                            break;
                        default:
                            // 其余短选项（-s -k -L -v 等开关）直接忽略
                            break;
                    }

                    // 带值短选项消费后结束本 token 的捆绑解析
                    if (ShortValueOptions.IndexOf(c) >= 0) break;
                }
                continue;
            }

            // 位置参数：第一个作为请求地址
            if (result.Url.Length == 0) result.Url = token;
        }

        // 组装请求体：--json、-d 系列、-F 文本字段按 & 连接
        var bodyParts = new List<string>();
        if (jsonBody != null) bodyParts.Add(jsonBody);
        bodyParts.AddRange(dataParts);
        bodyParts.AddRange(formFields);
        var body = string.Join("&", bodyParts);

        // -G/--get：数据拼接到地址查询串，不作为请求体
        if (useGet && body.Length > 0)
        {
            result.Url += (result.Url.Contains('?') ? "&" : "?") + body;
            body = "";
        }

        // --json 自动补充 Content-Type（用户已显式指定时不覆盖）
        if (ensureJsonContentType &&
            !result.Headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            result.Headers.Add(new KeyValuePair<string, string>("Content-Type", "application/json"));

        // 请求方式：显式 -X 优先，其次 -I/--head，再次有数据时默认 POST
        result.Method = !string.IsNullOrEmpty(explicitMethod)
            ? explicitMethod!.ToUpperInvariant()
            : headOnly
                ? "HEAD"
                : body.Length > 0 || result.Files.Count > 0 ? "POST" : "GET";

        // 校验地址
        if (string.IsNullOrWhiteSpace(result.Url))
        {
            error = "未能在粘贴的内容中识别出请求地址";
            return null;
        }
        if (!Uri.TryCreate(result.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "识别到的请求地址不是有效的 http/https 地址";
            return null;
        }

        result.Body = body;
        return result;
    }

    /// <summary>
    /// 词法切分：处理换行续行符（\ ^ `）、单/双引号与反斜杠转义
    /// </summary>
    private static List<string> Tokenize(string input)
    {
        // 续行符（反斜杠/cmd 的 ^/PowerShell 的反引号 + 换行）替换为空格
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if ((c == '\\' || c == '^' || c == '`') && i + 1 < input.Length &&
                (input[i + 1] == '\n' || input[i + 1] == '\r'))
            {
                i++;
                if (i < input.Length && input[i] == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                sb.Append(' ');
                continue;
            }
            sb.Append(c);
        }
        var text = sb.ToString();

        var tokens = new List<string>();
        var cur = new StringBuilder();
        var inToken = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(cur.ToString());
                    cur.Clear();
                    inToken = false;
                }
                continue;
            }
            inToken = true;

            // 引号包裹片段
            if (c is '\'' or '"')
            {
                var quote = c;
                i++;
                while (i < text.Length)
                {
                    var ch = text[i];
                    // 双引号内支持反斜杠转义
                    if (quote == '"' && ch == '\\' && i + 1 < text.Length)
                    {
                        cur.Append(text[i + 1] switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            'r' => '\r',
                            var other => other
                        });
                        i += 2;
                        continue;
                    }
                    if (ch == quote)
                    {
                        // 停留在闭引号上，由外层循环的 i++ 跳过，避免吞掉引号后的字符
                        break;
                    }
                    cur.Append(ch);
                    i++;
                }
                continue;
            }

            // 无引号时的反斜杠转义（如空格、引号）
            if (c == '\\' && i + 1 < text.Length)
            {
                cur.Append(text[i + 1]);
                i++;
                continue;
            }

            cur.Append(c);
        }
        if (inToken) tokens.Add(cur.ToString());

        return tokens;
    }

    /// <summary>
    /// 添加请求头（Key: Value 形式，格式不正确时忽略）
    /// </summary>
    private static void AddHeader(CurlParseResult result, string raw)
    {
        var colon = raw.IndexOf(':');
        if (colon <= 0) return;
        var key = raw[..colon].Trim();
        if (key.Length == 0) return;
        var value = raw[(colon + 1)..].Trim();
        result.Headers.Add(new KeyValuePair<string, string>(key, value));
    }

    /// <summary>
    /// 添加 -F/--form 表单项：@路径 视为文件上传，其余视为文本字段
    /// </summary>
    private static void AddForm(CurlParseResult result, string raw, List<string> formFields)
    {
        var eq = raw.IndexOf('=');
        if (eq <= 0)
        {
            formFields.Add(raw);
            return;
        }
        var key = raw[..eq];
        var value = raw[(eq + 1)..];
        // 去掉 curl 的附加选项（如 ;type=text/plain）
        var semi = value.IndexOf(';');
        if (semi >= 0) value = value[..semi];

        if (value.StartsWith("@"))
            result.Files.Add(new CurlFormFile { Key = key, FilePath = value[1..] });
        else
            formFields.Add(key + "=" + value);
    }

    /// <summary>
    /// -u/--user 映射为 Basic 认证请求头
    /// </summary>
    private static void AddBasicAuth(CurlParseResult result, string raw)
    {
        if (raw.Length == 0) return;
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
        result.Headers.Add(new KeyValuePair<string, string>("Authorization", "Basic " + token));
    }

    /// <summary>
    /// --data-urlencode：等号后的部分做 URL 编码
    /// </summary>
    private static string UrlEncodeData(string raw)
    {
        var eq = raw.IndexOf('=');
        if (eq > 0) return raw[..(eq + 1)] + Uri.EscapeDataString(raw[(eq + 1)..]);
        return Uri.EscapeDataString(raw);
    }
}
