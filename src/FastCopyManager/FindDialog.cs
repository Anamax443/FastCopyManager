using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FastCopyManager;

/// <summary>
/// Hledání souborů (Alt+F7) podle názvu, masky nebo přípony. Lokální disky se hledají v indexu na pozadí
/// (výsledky se mění při psaní), flashka a síť se prohledávají za běhu.
/// </summary>
internal sealed class FindDialog : Window
{
    private const int MaxResults = 3000;

    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0xAA));
    private static readonly Brush Cyan = new SolidColorBrush(Color.FromRgb(0x55, 0xFF, 0xFF));
    private static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0x55));

    private readonly string _folder;
    private readonly TextBox _query = new();
    private readonly TextBox _places = new();
    private readonly CheckBox _everywhere = new();
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new();
    private readonly ObservableCollection<FoundItem> _results = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _cts;
    private FoundItem? _picked;

    private FindDialog(Window owner, string folder)
    {
        _folder = folder;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = Math.Min(900, Math.Max(560, owner.ActualWidth - 80));
        Height = Math.Min(560, Math.Max(320, owner.ActualHeight - 60));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);

        var title = new TextBlock { Text = " " + Loc.T("Najít soubor") + " ", Foreground = Blue, Background = Cyan, HorizontalAlignment = HorizontalAlignment.Center };

        var label = new TextBlock { Text = Loc.T("Název, maska nebo přípona (faktura  *.log  .pdf):"), Foreground = Yellow, Margin = new Thickness(4, 6, 4, 2) };
        _query.Background = Cyan;
        _query.Foreground = Blue;
        _query.CaretBrush = Blue;
        _query.BorderThickness = new Thickness(0);
        _query.Padding = new Thickness(4, 1, 4, 1);
        _query.Margin = new Thickness(4, 0, 4, 4);

        _everywhere.Content = Loc.T("Všechny lokální disky (jinak jen: {0})", folder);
        _everywhere.Foreground = Cyan;
        _everywhere.Margin = new Thickness(4, 0, 4, 4);
        _everywhere.Focusable = false;

        _status.Foreground = Cyan;
        _status.Margin = new Thickness(4, 2, 4, 0);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;

        _list.ItemsSource = _results;
        _list.ItemContainerStyle = NcStyle.ListItem();
        _list.Background = Blue;
        _list.BorderThickness = new Thickness(0);
        _list.Focusable = false;
        _list.ItemTemplate = new DataTemplate { VisualTree = Bind(new FrameworkElementFactory(typeof(TextBlock))) };
        _list.MouseDoubleClick += (_, _) => Accept();

        var placesLabel = new TextBlock { Text = Loc.T("Síťové cesty, oddělené středníkem (\\\\server; \\\\nas\\sdileni) - prázdné = jen výše:"), Foreground = Yellow, Margin = new Thickness(4, 2, 4, 2) };
        _places.Background = Cyan;
        _places.Foreground = Blue;
        _places.CaretBrush = Blue;
        _places.BorderThickness = new Thickness(0);
        _places.Padding = new Thickness(4, 1, 4, 1);
        _places.Margin = new Thickness(4, 0, 4, 4);

        var top = new StackPanel();
        top.Children.Add(label);
        top.Children.Add(_query);
        top.Children.Add(placesLabel);
        top.Children.Add(_places);
        top.Children.Add(_everywhere);
        var dock = new DockPanel { Margin = new Thickness(2) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        dock.Children.Add(title);
        dock.Children.Add(top);
        dock.Children.Add(_status);
        dock.Children.Add(_list);
        Content = new Border { Background = Blue, BorderBrush = Cyan, BorderThickness = new Thickness(3), Child = dock };

        _debounce.Tick += (_, _) => { _debounce.Stop(); Search(); };
        _tick.Tick += (_, _) =>
        {
            // dokud se index staví, výsledky se průběžně doplňují
            if (FileIndex.Building && UsesIndex) Search();
            else if (_cts is null) ShowIdleStatus();
        };
        _query.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _places.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _everywhere.Click += (_, _) => Search();
        PreviewKeyDown += OnKey;
        Loaded += (_, _) =>
        {
            if (!FileIndex.Started) FileIndex.Start();   // index se staví až při prvním hledání, ať program po startu nezabírá paměť navíc
            _query.Focus();
            _tick.Start();
            ShowIdleStatus();
        };
        Closed += (_, _) => { _tick.Stop(); _debounce.Stop(); _cts?.Cancel(); };
    }

    private static FrameworkElementFactory Bind(FrameworkElementFactory f)
    {
        f.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FoundItem.Display)));
        return f;
    }

    /// <summary>Vrací vybranou položku, nebo null při zrušení.</summary>
    public static FoundItem? Ask(Window owner, string folder)
    {
        var dialog = new FindDialog(owner, folder);
        dialog.ShowDialog();
        return dialog._picked;
    }

    private bool UsesIndex => Places().Count == 0 && (_everywhere.IsChecked == true || FileIndex.IsIndexed(_folder));

    private List<string> Places() =>
        _places.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"')).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Zadané cesty; kořen serveru (\\server) se rozbalí na jeho diskové sdílené složky.</summary>
    private static List<string> ExpandPlaces(List<string> places, Action<string> warn)
    {
        var roots = new List<string>();
        foreach (var p in places)
        {
            if (!NetShares.IsServerRoot(p)) { roots.Add(p); continue; }
            try { roots.AddRange(NetShares.List(p).Select(s => p.TrimEnd('\\') + "\\" + s)); }
            catch (Exception ex) { warn(ex.Message); }
        }
        return roots;
    }

    private void ShowIdleStatus() =>
        _status.Text = FileIndex.StatusText() + "   " + Loc.T("Enter: přejít, F5: znovu načíst index, Esc: zavřít");

    private void Accept()
    {
        _picked = _list.SelectedItem as FoundItem ?? _results.FirstOrDefault();
        if (_picked is not null) Close();
    }

    private void Search()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var query = new NameQuery(_query.Text);
        if (query.IsEmpty) { _results.Clear(); _cts = null; ShowIdleStatus(); return; }

        var scope = _everywhere.IsChecked == true ? null : _folder;
        if (UsesIndex)
        {
            Task.Run(() => FileIndex.Search(query, scope, MaxResults, cts.Token), cts.Token).ContinueWith(t =>
            {
                if (cts.IsCancellationRequested || t.IsCanceled || t.IsFaulted) return;
                Dispatcher.InvokeAsync(() => ShowResults(t.Result));
            });
        }
        else
        {
            // mimo index: prohledává se za běhu, výsledky přibývají po dávkách
            _results.Clear();
            var places = Places();
            var where = places.Count > 0 ? string.Join("; ", places) : _folder;
            _status.Text = Loc.T("Hledám ve složce {0} (mimo index)...", where);
            Task.Run(() =>
            {
                var roots = places.Count > 0
                    ? ExpandPlaces(places, msg => Dispatcher.InvokeAsync(() => { if (!cts.IsCancellationRequested) _status.Text = Loc.T("Chyba: ") + msg; }))
                    : new List<string> { _folder };
                var found = 0;
                foreach (var root in roots)
                {
                    if (found >= MaxResults) break;
                    try
                    {
                        FileIndex.LiveSearch(root, query, batch =>
                        {
                            found += batch.Count;
                            Dispatcher.InvokeAsync(() =>
                            {
                                if (cts.IsCancellationRequested) return;
                                foreach (var item in batch) _results.Add(item);
                                if (_list.SelectedIndex < 0 && _results.Count > 0) _list.SelectedIndex = 0;
                                _status.Text = Loc.T("Hledám ve složce {0} (mimo index)... nalezeno {1}", root, _results.Count);
                            });
                        }, MaxResults - found, cts.Token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Dispatcher.InvokeAsync(() => { if (!cts.IsCancellationRequested) _status.Text = Loc.T("Chyba: ") + ex.Message; }); }
                }
            }, cts.Token).ContinueWith(t =>
            {
                if (cts.IsCancellationRequested) return;
                Dispatcher.InvokeAsync(() => { if (!cts.IsCancellationRequested) { _cts = null; _status.Text = Loc.T("Nalezeno: {0}", _results.Count) + (_results.Count >= MaxResults ? "+" : ""); } });
            });
        }
    }

    private void ShowResults(List<FoundItem> found)
    {
        var keep = (_list.SelectedItem as FoundItem)?.FullPath;
        _results.Clear();
        foreach (var item in found.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)) _results.Add(item);
        _list.SelectedItem = _results.FirstOrDefault(r => r.FullPath == keep) ?? _results.FirstOrDefault();
        _cts = null;
        _status.Text = Loc.T("Nalezeno: {0}", _results.Count) + (_results.Count >= MaxResults ? "+" : "") + "   " + FileIndex.StatusText();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; Close(); break;
            case Key.Enter: e.Handled = true; Accept(); break;
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.PageDown: Move(15); e.Handled = true; break;
            case Key.PageUp: Move(-15); e.Handled = true; break;
            case Key.F5: FileIndex.Start(); Search(); e.Handled = true; break;
        }
    }

    private void Move(int delta)
    {
        if (_results.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + delta, 0, _results.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }
}
