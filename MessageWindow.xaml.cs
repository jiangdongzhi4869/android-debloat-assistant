using System.Windows;
using System.Windows.Input;

namespace DebloatAssistant;

public enum MessageKind
{
    Info,
    Question,
    Warn,
    Danger,
}

/// <summary>和程序风格一致的消息框，替代系统 MessageBox。</summary>
public partial class MessageWindow : Window
{
    public bool Result { get; private set; }

    private MessageWindow() => InitializeComponent();

    public static bool Confirm(Window owner, string title, string message, string okText, MessageKind kind) =>
        Show(owner, title, message, okText, "取消", kind, false);

    public static void Info(Window owner, string title, string message) =>
        Show(owner, title, message, "知道了", "", MessageKind.Info, true);

    public static void Error(Window owner, string title, string message) =>
        Show(owner, title, message, "知道了", "", MessageKind.Danger, true);

    public static void Warn(Window owner, string title, string message) =>
        Show(owner, title, message, "知道了", "", MessageKind.Warn, true);

    private static bool Show(Window owner, string title, string message, string okText, string cancelText,
        MessageKind kind, bool infoOnly)
    {
        var window = new MessageWindow { Owner = owner, Title = title };
        window.MessageText.Text = message;
        window.OkButton.Content = okText;
        window.CancelButton.Content = cancelText;
        window.CancelButton.Visibility = infoOnly ? Visibility.Collapsed : Visibility.Visible;
        window.OkButton.Style = (Style)window.Resources[kind == MessageKind.Danger ? "DangerButton" : "PrimaryButton"];
        window.IconBadge.Background = kind switch
        {
            MessageKind.Danger => Palette.Danger,
            MessageKind.Warn => Palette.Warn,
            _ => Palette.Primary,
        };
        window.IconText.Text = kind switch
        {
            MessageKind.Danger => "!",
            MessageKind.Warn => "!",
            MessageKind.Question => "?",
            _ => "i",
        };
        window.ShowDialog();
        return window.Result;
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        Result = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Result = false;
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Result = false;
            Close();
            e.Handled = true;
        }
    }
}
