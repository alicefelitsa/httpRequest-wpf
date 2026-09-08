using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace HttpRequestWpf;

/// <summary>
/// 主窗口：HTTP 调试工具界面
/// </summary>
public partial class MainWindow : Window
{
    // 主视图模型
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        Loaded += (_, _) => ApplyInitialSize();
        StateChanged += (_, _) => UpdateMaximizeIcon();
    }

    /// <summary>
    /// 根据屏幕工作区动态设置窗口大小（与原 WinForms 版本的计算方式一致：
    /// 高 DPI 下宽高按比例自动递增，宽度上限 50%、高度上限 85%），
    /// 并重新居中到屏幕（Loaded 时修改宽高后 CenterScreen 不会自动生效）
    /// </summary>
    private void ApplyInitialSize()
    {
        var workArea = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var dpiScale = dpi.DpiScaleX;

        var widthRatio = Math.Min(0.50, 0.35 * (1 + (dpiScale - 1) * 0.35));
        var heightRatio = Math.Min(0.85, 0.7 * (1 + (dpiScale - 1) * 0.2));
        Width = workArea.Width * widthRatio;
        Height = workArea.Height * heightRatio;

        MinWidth = workArea.Width * Math.Min(0.42, 0.3 * (1 + (dpiScale - 1) * 0.35));
        MinHeight = workArea.Height * Math.Min(0.4, 0.3 * (1 + (dpiScale - 1) * 0.2));

        // 调整尺寸后重新居中到屏幕工作区
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;
    }

    /// <summary>
    /// 标题栏按钮：最小化
    /// </summary>
    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>
    /// 标题栏按钮：最大化 / 还原
    /// </summary>
    private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// 标题栏按钮：关闭
    /// </summary>
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// 根据窗口状态切换最大化/还原图标
    /// </summary>
    private void UpdateMaximizeIcon()
    {
        var maximized = WindowState == WindowState.Maximized;
        pathMaxIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        pathRestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 地址栏按下回车时直接发送请求
    /// </summary>
    private void TxtUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.SendCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 请求体输入框失去焦点时自动格式化 JSON
    /// </summary>
    private void TxtBody_LostFocus(object sender, RoutedEventArgs e)
    {
        _viewModel.FormatBodyJson();
    }

    /// <summary>
    /// 导入按钮：打开 cURL 粘贴窗口，确认后解析并回填表单
    /// </summary>
    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportCurlWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;

        _viewModel.ImportCurl(dialog.CurlText);
    }

    /// <summary>
    /// 添加文件到上传列表
    /// </summary>
    private void BtnAddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要上传的文件",
            Multiselect = true,
            Filter = "所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        _viewModel.AddFiles(dialog.FileNames);
    }

    /// <summary>
    /// 历史记录表格按下 Delete 键时删除当前选中行
    /// </summary>
    private void DgvHistory_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            _viewModel.DeleteHistoryRow(_viewModel.SelectedHistoryRow);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 表格单元格单击直接进入编辑模式（无需双击），只读单元格不受影响
    /// </summary>
    private void DataGridCell_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGridCell cell || cell.IsReadOnly || cell.IsEditing) return;
        // 模板列（如操作列的按钮）不需要编辑
        if (cell.Column is DataGridTemplateColumn) return;

        var dataGrid = ItemsControl.ItemsControlFromItemContainer(cell) as DataGrid;
        if (dataGrid == null) return;

        if (!cell.IsFocused)
            cell.Focus();

        // 确保所在行处于选中状态
        if (cell.DataContext is object rowItem && !dataGrid.SelectedItems.Contains(rowItem))
            dataGrid.SelectedItem = rowItem;

        // 必须先设为当前单元格，否则 BeginEdit 会失败（导致需要点两次）
        dataGrid.CurrentCell = new DataGridCellInfo(cell);
        if (!dataGrid.BeginEdit()) return;

        // 拦截同一次鼠标事件的后续路由，避免编辑框再次全选内容
        e.Handled = true;
    }

    /// <summary>
    /// 表格进入单元格编辑前：取消编辑框默认的"聚焦全选"，直接把光标放到文本末尾
    /// </summary>
    private void DataGrid_PreparingCellForEdit(object sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is not TextBox textBox) return;
    
        // 使用局部函数 + 弱引用模式，避免每次编辑都累积 GotFocus 处理器
        void OnGotFocus(object? s, RoutedEventArgs args)
        {
            PlaceCaretAtEnd();
            // 触发一次后立即移除，防止重复注册
            textBox.GotFocus -= OnGotFocus;
        }
    
        textBox.GotFocus += OnGotFocus;
    
        // 兼容编辑框已聚焦的情况：异步再检查一次，若仍处于全选状态则修正
        textBox.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (textBox.SelectionLength > 0)
                PlaceCaretAtEnd();
        }), System.Windows.Threading.DispatcherPriority.Background);
    
        void PlaceCaretAtEnd()
        {
            var end = textBox.Text?.Length ?? 0;
            textBox.Select(end, 0);
            textBox.CaretIndex = end;
        }
    }

    /// <summary>
    /// 响应体双击事件 - 智能选词（排除引号）
    /// </summary>
    private void TxtResponseBody_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var textBox = (System.Windows.Controls.TextBox)sender;
        var text = textBox.Text;
        if (string.IsNullOrEmpty(text)) return;

        // 获取当前鼠标位置对应的字符索引
        var charIndex = textBox.GetCharacterIndexFromPoint(e.GetPosition(textBox), true);
        if (charIndex < 0 || charIndex >= text.Length) return;

        var start = charIndex;
        var end = charIndex;

        // 向左查找单词起始位置
        while (start > 0 && !IsWordBoundary(text[start - 1])) start--;

        // 向右查找单词结束位置
        while (end < text.Length && !IsWordBoundary(text[end])) end++;

        // 如果选中内容以引号开头或结尾，调整选择范围
        if (start < end)
        {
            // 如果以引号开头，跳过开头的引号
            if (text[start] == '"' || text[start] == '\'') start++;

            // 如果以引号结尾，跳过结尾的引号
            if (end > start && (text[end - 1] == '"' || text[end - 1] == '\'')) end--;
        }

        // 设置选择范围
        if (start < end)
        {
            textBox.Select(start, end - start);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 判断是否为单词边界（空格、标点符号等）
    /// </summary>
    private static bool IsWordBoundary(char c)
    {
        return char.IsWhiteSpace(c) ||
               c == '"' || c == '\'' ||
               c == ',' || c == ':' || c == '{' || c == '}' ||
               c == '[' || c == ']' || c == '(' || c == ')';
    }
}
