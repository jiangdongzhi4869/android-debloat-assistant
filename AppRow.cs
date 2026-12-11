using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace DebloatAssistant;

/// <summary>界面配色。</summary>
public static class Palette
{
    public static readonly Brush Text = Freeze("#1f2329");
    public static readonly Brush Muted = Freeze("#646a73");
    public static readonly Brush Danger = Freeze("#d93025");
    public static readonly Brush Primary = Freeze("#2f6fed");
    public static readonly Brush Ok = Freeze("#188038");
    public static readonly Brush Warn = Freeze("#b06000");
    public static readonly Brush Absent = Freeze("#9aa0a6");
    public static readonly Brush LogTime = Freeze("#9aa0a6");
    public static readonly Brush LogCommand = Freeze("#5551a3");

    public static Brush Freeze(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}

/// <summary>应用列表里的一行。</summary>
public sealed class AppRow : INotifyPropertyChanged
{
    private bool _isChecked;
    private string _stateText = PackageStateText.Of(PackageState.Unknown);
    private Brush _foreground = Palette.Muted;

    public AppRow(DebloatApp app)
    {
        Name = app.Name;
        Package = app.Package;
        Kind = app.Kind;
        Note = app.Note;
        Steps = app.Steps;
        GroupName = Apps.GroupOf(app.Kind);
    }

    public string Name { get; }
    public string Package { get; }
    public AppKind Kind { get; }
    public string Note { get; }
    public IReadOnlyList<string> Steps { get; }
    public string GroupName { get; }

    /// <summary>真正去改勾选状态的函数，由主窗口提供（里面有危险项的锁定规则）。</summary>
    public Func<bool, bool> ApplyCheck { get; set; } = _ => true;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
            {
                return;
            }
            if (!ApplyCheck(value))
            {
                OnPropertyChanged(); // 被拦下了：通知界面把勾还原
                return;
            }
            _isChecked = value;
            OnPropertyChanged();
        }
    }

    public string StateText
    {
        get => _stateText;
        private set
        {
            if (_stateText != value)
            {
                _stateText = value;
                OnPropertyChanged();
            }
        }
    }

    public Brush Foreground
    {
        get => _foreground;
        private set
        {
            if (!ReferenceEquals(_foreground, value))
            {
                _foreground = value;
                OnPropertyChanged();
            }
        }
    }

    public void ApplyState(PackageState state)
    {
        StateText = PackageStateText.Of(state);
        Foreground = Kind == AppKind.Danger
            ? Palette.Danger
            : state switch
            {
                PackageState.Installed => Palette.Text,
                PackageState.Disabled => Palette.Warn,
                PackageState.Removed => Palette.Primary,
                PackageState.Absent => Palette.Absent,
                _ => Palette.Muted,
            };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
