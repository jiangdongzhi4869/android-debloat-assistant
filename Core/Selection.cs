namespace DebloatAssistant.Core;

/// <summary>
/// 勾选规则：维护清单与已勾选集合。
/// </summary>
public sealed class Selection
{
    private readonly Dictionary<string, DebloatApp> _apps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);

    public IReadOnlyCollection<DebloatApp> All => _apps.Values;

    public IReadOnlyCollection<string> Checked => _checked;

    public int Count => _checked.Count;

    public bool Contains(string package) => _checked.Contains(package);

    public void Add(DebloatApp app) => _apps[app.Package] = app;

    public DebloatApp? Find(string package) =>
        _apps.TryGetValue(package, out var app) ? app : null;

    public bool Set(string package, bool value)
    {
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

    /// <summary>切换勾选。返回切换后是否处于勾选状态。</summary>
    public bool Toggle(string package)
    {
        var wanted = !Contains(package);
        Set(package, wanted);
        return wanted;
    }

    public bool Remove(string package)
    {
        _checked.Remove(package);
        return _apps.Remove(package);
    }

    public void SelectAll()
    {
        foreach (var app in _apps.Values)
        {
            _checked.Add(app.Package);
        }
    }

    public void SelectNone() => _checked.Clear();

    public void Invert()
    {
        foreach (var app in _apps.Values)
        {
            if (!_checked.Remove(app.Package))
            {
                _checked.Add(app.Package);
            }
        }
    }

    /// <summary>按清单顺序返回已勾选的应用。</summary>
    public List<DebloatApp> SelectedApps() =>
        _apps.Values.Where(a => _checked.Contains(a.Package)).ToList();
}
