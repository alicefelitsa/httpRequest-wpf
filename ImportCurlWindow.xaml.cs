using System.Windows;

namespace HttpRequestWpf;

/// <summary>
/// cURL 导入窗口：粘贴原始 cURL 命令，确认后由主窗口解析并回填表单
/// </summary>
public partial class ImportCurlWindow : Window
{
    // 用户确认导入的 cURL 文本
    public string CurlText { get; private set; } = "";

    public ImportCurlWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 导入按钮：校验非空后关闭对话框并返回粘贴内容
    /// </summary>
    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(txtCurl.Text))
        {
            MessageBox.Show(this, "请先粘贴 cURL 命令", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CurlText = txtCurl.Text;
        DialogResult = true;
    }
}
