namespace DebloatAssistant.Core;

/// <summary>
/// 勾选规则：危险项默认锁定；重新上锁时自动取消危险项的勾选。
/// </summary>
public sealed class Selection
{
    private readonly Dictionary<string, DebloatApp> _apps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);

    public event Action<string>? Blocked;

    public bool AllowDanger { get; private set; }

    public IReadOnlyCollection<DebloatApp> All => _apps.Values;

    public IReadOnlyCollection<string> Checked => _checked;

    public int Count => _checked.Count;

    public bool Contains(string package) => _checked.Contains(package);

    public void Add(DebloatApp app) => _apps[app.Package] = app;

    public DebloatApp? Find(string package) =>
        _apps.TryGetValue(package, out var app) ? app : null;

    public bool Set(string package, bool value)
    {
        if (value && !CanCheck(package))
        {
            return false;
        }
        if (value)
        {
            _checked.Add(package);
        }
        else
        {
            _checked.Remove(package);
        }
        return true;
    }

    /// <summary>切换勾选。返回切换后是否处于勾选状态（被拦下时返回 false）。</summary>
    public bool Toggle(string package)
    {
        var wanted = !Contains(package);
        return Set(package, wanted) && wanted;
    }

    private bool CanCheck(string package)
    {
        var app = Find(package);
        if (app is { Kind: AppKind.Danger } && !AllowDanger)
        {
            Blocked?.Invoke(app.Name);
            return false;
        }
        return true;
    }

    public void SetAllowDanger(bool allow)
    {
        AllowDanger = allow;
        if (!allow)
        {
            foreach (var app in _apps.Values.Where(a => a.Kind == AppKind.Danger))
            {
                _checked.Remove(app.Package);
            }
        }
    }

    public void SelectAll()
    {
        foreach (var app in _apps.Values.Where(a => a.Kind != AppKind.Danger || AllowDanger))
        {
            _checked.Add(app.Package);
        }
    }

    public bool Remove(string package)
    {
        _checked.Remove(package);
        return _apps.Remove(package);
    }

    public void SelectNone() => _checked.Clear();

    public void Invert()
    {
        var targets = _apps.Values
            .Where(a => a.Kind != AppKind.Danger || AllowDanger || _checked.Contains(a.Package))
            .Select(a => a.Package)
            .ToList();
        foreach (var package in targets)
        {
            if (!_checked.Remove(package))
            {
                _checked.Add(package);
            }
        }
    }

    /// <summary>按清单顺序返回已勾选的应用。</summary>
    public List<DebloatApp> SelectedApps() =>
        _apps.Values.Where(a => _checked.Contains(a.Package)).ToList();
}
