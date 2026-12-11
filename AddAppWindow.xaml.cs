using System.Windows;
using System.Windows.Input;

namespace DebloatAssistant;

/// <summary>
/// 添加自定义应用的对话框：显示名称可选，包名按规则校验，并和已有清单查重。
/// </summary>
public partial class AddAppWindow : Window
{
    private readonly Func<string, bool> _packageExists;

    public string AppName { get; private set; } = "";
    public string Package { get; private set; } = "";
    public string Note { get; private set; } = "";

    public AddAppWindow(Func<string, bool> packageExists)
    {
        InitializeComponent();
        _packageExists = packageExists;
        // 打开时不自动聚焦任何输入框，让三处占位提示都能看到；按 Tab 再进入第一个框
        Loaded += (_, _) => Focus();
    }

    private void PackageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TryAdd();
            e.Handled = true;
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => TryAdd();

    private void TryAdd()
    {
        var package = PackageBox.Text.Trim();
        if (!Rules.PackageName.IsMatch(package))
        {
            ShowError("包名格式不对，参考 com.example.app（每段以字母开头，不能有空格和横杠）。");
            PackageBox.Focus();
            return;
        }
        if (_packageExists(package))
        {
            ShowError($"包 {package} 已经在列表里了。");
            PackageBox.Focus();
            return;
        }
        var name = NameBox.Text.Trim();
        AppName = name.Length > 0 ? name : package;
        Package = package;
        var note = NoteBox.Text.Trim();
        Note = note.Length > 0 ? note : "手动添加";
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        System.Media.SystemSounds.Beep.Play();
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
