using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FastCopyManager;

/// <summary>Uzel stromu složek. Podsložky se načtou až při prvním rozbalení.</summary>
internal sealed class TreeNode : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public int Depth { get; init; }
    public bool Loaded { get; set; }
    public List<TreeNode> Children { get; } = new();

    private bool _expanded;
    public bool Expanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); }
    }

    public string Text => new string(' ', Depth * 2) + (Expanded ? "[-] " : "[+] ") + Name;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Strom složek (Alt+F10) ve stylu Norton Commanderu. Vrací vybranou cestu, nebo null při zrušení.</summary>
internal sealed class TreeDialog : Window
{
    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0xAA));
    private static readonly Brush Cyan = new SolidColorBrush(Color.FromRgb(0x55, 0xFF, 0xFF));
    private static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));

    private readonly ObservableCollection<TreeNode> _flat = new();
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new();
    private string? _result;
    private readonly string _startPath;

    private TreeDialog(Window owner, string startPath)
    {
        _startPath = startPath;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 560;
        Height = Math.Min(520, Math.Max(300, owner.ActualHeight - 80));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);

        var title = new TextBlock { Text = " " + Loc.T("Strom složek") + " ", Foreground = Blue, Background = Cyan, HorizontalAlignment = HorizontalAlignment.Center };
        _status.Foreground = Cyan;
        _status.Margin = new Thickness(4, 2, 4, 0);
        _status.Text = Loc.T("Šipky: pohyb, vpravo/vlevo: rozbalit/sbalit, Enter: přejít, Esc: zavřít");
        _status.TextTrimming = TextTrimming.CharacterEllipsis;

        _list.ItemsSource = _flat;
        _list.ItemContainerStyle = NcStyle.ListItem();
        _list.Background = Blue;
        _list.BorderThickness = new Thickness(0);
        _list.ItemTemplate = new DataTemplate
        {
            VisualTree = Bind(new FrameworkElementFactory(typeof(TextBlock)))
        };
        _list.MouseDoubleClick += (_, _) => Accept();

        var dock = new DockPanel { Margin = new Thickness(2) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        dock.Children.Add(title);
        dock.Children.Add(_status);
        dock.Children.Add(_list);
        Content = new Border { Background = Blue, BorderBrush = Cyan, BorderThickness = new Thickness(3), Child = dock };

        PreviewKeyDown += OnKey;
        Loaded += async (_, _) => { await RevealAsync(startPath); _list.Focus(); };
    }

    private static FrameworkElementFactory Bind(FrameworkElementFactory f)
    {
        f.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TreeNode.Text)));
        return f;
    }

    public static string? Ask(Window owner, string startPath)
    {
        var dialog = new TreeDialog(owner, startPath);
        dialog.ShowDialog();
        return dialog._result;
    }

    private void Accept()
    {
        if (_list.SelectedItem is TreeNode node) _result = node.FullPath;
        Close();
    }

    private static string Label(DriveInfo d)
    {
        try
        {
            if (d.DriveType == DriveType.Network) return d.Name.TrimEnd((char)92);
            return d.IsReady ? d.Name.TrimEnd((char)92) + " " + d.VolumeLabel : "";
        }
        catch (IOException) { return ""; }
    }

    private void LoadRoots()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            var label = Label(d);
            if (label.Length == 0) continue;
            _flat.Add(new TreeNode { Name = label, FullPath = d.Name, Depth = 0 });
        }
    }

    /// <summary>Načte (jednou) podsložky uzlu, s časovým limitem, aby nedostupná síť nezablokovala okno.</summary>
    private async Task<bool> LoadChildrenAsync(TreeNode node)
    {
        if (node.Loaded) return true;
        _status.Text = Loc.T("Načítám...");
        var task = Task.Run(() =>
        {
            try
            {
                return new DirectoryInfo(node.FullPath).EnumerateDirectories()
                    .Where(d => HiddenFiles.IsVisible(d.Attributes) || HiddenFiles.IsOnPath(d.FullName, _startPath))
                    .Select(d => d.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return new List<string>(); }
        });
        if (await Task.WhenAny(task, Task.Delay(8000)) != task)
        {
            _status.Text = Loc.T("Cesta nedostupná (vypršel čas): {0}", node.FullPath);
            return false;
        }
        foreach (var name in await task)
            node.Children.Add(new TreeNode { Name = name, FullPath = Path.Combine(node.FullPath, name), Depth = node.Depth + 1 });
        node.Loaded = true;
        _status.Text = Loc.T("Šipky: pohyb, vpravo/vlevo: rozbalit/sbalit, Enter: přejít, Esc: zavřít");
        return true;
    }

    private async Task ExpandAsync(TreeNode node)
    {
        if (node.Expanded || !await LoadChildrenAsync(node)) return;
        var at = _flat.IndexOf(node) + 1;
        foreach (var child in node.Children) _flat.Insert(at++, child);
        node.Expanded = true;
    }

    private void Collapse(TreeNode node)
    {
        if (!node.Expanded) return;
        var at = _flat.IndexOf(node) + 1;
        while (at < _flat.Count && _flat[at].Depth > node.Depth)
        {
            _flat[at].Expanded = false;
            _flat.RemoveAt(at);
        }
        node.Expanded = false;
    }

    /// <summary>Rozbalí strom až na zadanou cestu a vybere ji.</summary>
    private async Task RevealAsync(string path)
    {
        LoadRoots();
        var root = Path.GetPathRoot(path) ?? "";
        var current = _flat.FirstOrDefault(n => n.FullPath.TrimEnd((char)92).Equals(root.TrimEnd((char)92), StringComparison.OrdinalIgnoreCase));
        if (current is null && root.Length > 0)
        {
            current = new TreeNode { Name = root.TrimEnd((char)92), FullPath = root, Depth = 0 };
            _flat.Insert(0, current);
        }
        if (current is not null)
        {
            var rest = path.Length > root.Length ? path[root.Length..] : "";
            foreach (var part in rest.Split((char)92, StringSplitOptions.RemoveEmptyEntries))
            {
                await ExpandAsync(current);
                var next = current.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (next is null) break;
                current = next;
            }
            _list.SelectedItem = current;
            _list.ScrollIntoView(current);
        }
        else if (_flat.Count > 0) _list.SelectedIndex = 0;
    }

    private async void OnKey(object sender, KeyEventArgs e)
    {
        if (_list.SelectedItem is not TreeNode node) { if (e.Key == Key.Escape) Close(); return; }
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; Close(); return;
            case Key.Enter: e.Handled = true; Accept(); return;
            case Key.Right or Key.Add or Key.OemPlus:
                e.Handled = true;
                if (node.Expanded) { if (_list.SelectedIndex + 1 < _flat.Count) _list.SelectedIndex++; }
                else await ExpandAsync(node);
                break;
            case Key.Left or Key.Subtract or Key.OemMinus:
                e.Handled = true;
                if (node.Expanded) Collapse(node);
                else
                {
                    var i = _flat.IndexOf(node) - 1;
                    while (i >= 0 && _flat[i].Depth >= node.Depth) i--;
                    if (i >= 0) _list.SelectedIndex = i;
                }
                break;
            default: return;
        }
        if (_list.SelectedItem is not null) _list.ScrollIntoView(_list.SelectedItem);
    }
}

/// <summary>Společný vzhled položek seznamu v dialozích: světlý text na modrém, vybraná položka azurová.</summary>
internal static class NcStyle
{
    public static Style ListItem()
    {
        var cyan = new SolidColorBrush(Color.FromRgb(0x55, 0xFF, 0xFF));
        var text = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8));
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, text));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 0, 2, 0)));
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = border };
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, cyan, "Bd"));
        selected.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
        template.Triggers.Add(selected);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, template));
        return itemStyle;
    }
}
