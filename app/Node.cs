using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace ItsCopy;

public enum NodeKind { Course, Folder, Item }

// Et punkt i træet: rum, mappe eller element (fil/side/link)
public class Node(NodeKind kind, string title, Node? parent) : INotifyPropertyChanged
{
    public static event Action? CheckedChanged;

    public NodeKind Kind { get; } = kind;
    public string Title { get; } = string.IsNullOrWhiteSpace(title) ? Lang.T("node.untitled") : title;
    public Node? Parent { get; } = parent;
    public Element? Element { get; init; }
    public CourseInfo? Course { get; init; }

    /// <summary>Rum/mappe: egen mappe. Element: mappen det ligger i. Relativt til backup-mappen.</summary>
    public string RelDir { get; init; } = "";

    public ObservableCollection<Node> Children { get; } = [];
    public string Key => Element?.Key ?? "";

    public IEnumerable<Node> Descendants() => Children.SelectMany(c => c.Descendants().Prepend(c));
    public IEnumerable<Node> Items() => Kind == NodeKind.Item ? [this] : Descendants().Where(d => d.Kind == NodeKind.Item);

    #region Status

    string? _localRel;
    public string? LocalRel
    {
        get => _localRel;
        set { _localRel = value; Changed(); Changed(nameof(IsDownloaded)); Changed(nameof(Glyph)); RefreshBadge(); }
    }
    public bool IsDownloaded => _localRel is not null;

    bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        set { _isLoading = value; Changed(); RefreshBadge(); }
    }

    string? _error;
    public string? Error
    {
        get => _error;
        set { _error = value; Changed(); Changed(nameof(ToolTip)); RefreshBadge(); }
    }

    public string? ToolTip => Error ?? (Kind == NodeKind.Item ? LocalRel ?? Element?.Url : null);

    public int Total => Kind == NodeKind.Item ? 1 : Children.Sum(c => c.Total);
    public int Downloaded => Kind == NodeKind.Item ? (IsDownloaded ? 1 : 0) : Children.Sum(c => c.Downloaded);

    public string Badge => Error is not null ? Lang.T("node.error")
        : Kind == NodeKind.Item ? (IsDownloaded ? "✓" : "")
        : IsLoading ? Lang.T("node.loading")
        : $"{Downloaded}/{Total}";

    public void RefreshBadge()
    {
        Changed(nameof(Badge));
        Parent?.RefreshBadge();
    }

    #endregion

    #region Ikon (Segoe Fluent Icons)

    public string Extension => Kind == NodeKind.Item ? Names.Extension(LocalRel ?? Title) : "";

    public string Glyph => Kind switch
    {
        NodeKind.Course => "",
        NodeKind.Folder => "",
        _ => Extension switch
        {
            ".pdf" => "",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" => "",
            ".mp4" or ".webm" or ".mov" or ".avi" or ".mkv" => "",
            ".mp3" or ".wav" or ".ogg" or ".m4a" => "",
            ".zip" or ".gz" or ".tgz" or ".tar" or ".7z" or ".rar" => "",
            ".ppt" or ".pptx" => "",
            ".xls" or ".xlsx" or ".csv" => "",
            ".py" or ".sh" or ".ps1" or ".json" or ".yml" or ".yaml" or ".conf" or ".service" or ".js" or ".go" or ".c" or ".md" => "",
            ".pcap" or ".pcapng" => "",
            "" => "",
            _ => "",
        },
    };

    #endregion

    #region Afkrydsning (tri-state: mappe er "delvist" når kun nogle børn er valgt)

    bool? _isChecked = false;
    public bool? IsChecked
    {
        get => _isChecked;
        set => SetChecked(value ?? false, updateChildren: true, updateParent: true);
    }

    public void SetChecked(bool? value, bool updateChildren, bool updateParent)
    {
        if (value == _isChecked) return;
        _isChecked = value;
        if (updateChildren && value.HasValue)
            foreach (var c in Children) c.SetChecked(value, true, false);
        if (updateParent) Parent?.SyncCheckFromChildren();
        Changed(nameof(IsChecked));
        CheckedChanged?.Invoke();
    }

    void SyncCheckFromChildren()
    {
        bool? state = Children.Count == 0 ? false : Children[0].IsChecked;
        if (Children.Any(c => c.IsChecked != state)) state = null;
        SetChecked(state, false, true);
    }

    #endregion

    #region Visning

    bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set { _isExpanded = value; Changed(); } }

    Visibility _visibility = Visibility.Visible;
    public Visibility Visibility { get => _visibility; set { _visibility = value; Changed(); } }

    /// <summary>Viser kun punkter der matcher (eller har efterkommere der matcher).</summary>
    /// <param name="onlyChecked">Søg kun i det der har flueben (mapper med flueben og deres indhold).</param>
    public bool ApplyFilter(string text, bool onlyChecked = false)
    {
        if (onlyChecked && IsChecked == false)
        {
            Visibility = Visibility.Collapsed;
            return false;
        }
        var self = text.Length == 0 || Title.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        var any = false;
        foreach (var c in Children) any |= c.ApplyFilter(self ? "" : text, onlyChecked);
        var visible = self || any;
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if ((text.Length > 0 || onlyChecked) && any) IsExpanded = true;
        return visible;
    }

    #endregion

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
