using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FastCopyManager;

/// <summary>Položka kontextového menu; Label null = oddělovač.</summary>
internal sealed record PopupItem(string? Label, string Shortcut, char Hot, Action? Act, bool Enabled = true)
{
    public static PopupItem Separator => new(null, "", ' ', null);
}

/// <summary>Kontextové menu (pravé tlačítko) ve stylu menu Norton Commanderu: tyrkysové, černý rámeček, žlutá písmena zkratek.</summary>
internal sealed class PopupMenu : Window
{
    private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(0x00, 0xAA, 0xAA));
    private static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0x55));

    private readonly List<(DockPanel Row, TextBlock[] Texts, PopupItem Item)> _rows = new();
    private int _selected = -1;
    private Action? _chosen;
    private bool _closing;

    private PopupMenu(Window owner, IEnumerable<PopupItem> items)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);

        var stack = new StackPanel { MinWidth = 280 };
        foreach (var item in items)
        {
            if (item.Label is null)
            {
                stack.Children.Add(new Border { Height = 1, Background = Brushes.Black, Margin = new Thickness(4) });
                continue;
            }
            var row = new DockPanel();
            var shortcut = new TextBlock { Text = item.Shortcut + " ", Margin = new Thickness(24, 0, 0, 0) };
            DockPanel.SetDock(shortcut, Dock.Right);
            var label = new TextBlock();
            var p = item.Label.IndexOf(item.Hot, StringComparison.OrdinalIgnoreCase);
            if (p < 0) label.Inlines.Add("  " + item.Label);
            else
            {
                label.Inlines.Add("  " + item.Label[..p]);
                label.Inlines.Add(new System.Windows.Documents.Run(item.Label[p].ToString()) { Foreground = item.Enabled ? Yellow : Brushes.Gray });
                label.Inlines.Add(item.Label[(p + 1)..]);
            }
            row.Children.Add(shortcut);
            row.Children.Add(label);
            var index = _rows.Count;
            row.MouseEnter += (_, _) => Select(index);
            row.MouseLeftButtonUp += (_, _) => Choose(index);
            _rows.Add((row, new[] { shortcut, label }, item));
            stack.Children.Add(row);
        }
        Content = new Border { Background = Teal, BorderBrush = Brushes.Black, BorderThickness = new Thickness(2), Child = stack };
        Select(_rows.FindIndex(r => r.Item.Enabled));

        PreviewKeyDown += OnKey;
        // okno bez rámečku se po otevření nemusí samo dostat do popředí s fokusem klávesnice, pak by Esc a šipky nešly
        ContentRendered += (_, _) => { Activate(); Focus(); Keyboard.Focus(this); };
        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) => { if (!_closing) Close(); };   // zavírané okno se deaktivuje samo, druhé Close by vyvolalo výjimku
    }

    private void Select(int index)
    {
        _selected = index;
        for (var i = 0; i < _rows.Count; i++)
        {
            var on = i == index;
            _rows[i].Row.Background = on ? Brushes.Black : Brushes.Transparent;
            foreach (var t in _rows[i].Texts)
                t.Foreground = !_rows[i].Item.Enabled ? Brushes.Gray : on ? Brushes.White : Brushes.Black;
        }
    }

    private void Choose(int index)
    {
        if (index < 0 || !_rows[index].Item.Enabled) return;
        _chosen = _rows[index].Item.Act;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: Choose(_selected); break;
            case Key.Up: Move(-1); break;
            case Key.Down: Move(1); break;
            default:
                var hit = _rows.FindIndex(r => r.Item.Enabled && e.Key.ToString().Length == 1 && char.ToUpperInvariant(r.Item.Hot) == e.Key.ToString()[0]);
                if (hit < 0) return;
                Choose(hit);
                break;
        }
        e.Handled = true;
    }

    private void Move(int delta)
    {
        for (var step = 1; step <= _rows.Count; step++)
        {
            var i = ((_selected + delta * step) % _rows.Count + _rows.Count) % _rows.Count;
            if (_rows[i].Item.Enabled) { Select(i); return; }
        }
    }

    /// <summary>Otevře menu u bodu na obrazovce (ve fyzických pixelech) a po zavření provede zvolenou akci.</summary>
    public static void Show(Window owner, Point screenPoint, IEnumerable<PopupItem> items)
    {
        var menu = new PopupMenu(owner, items);
        var dip = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice.Transform(screenPoint) ?? screenPoint;
        menu.Left = dip.X;
        menu.Top = dip.Y;
        menu.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            if (menu.Left + menu.ActualWidth > area.Right) menu.Left = Math.Max(area.Left, area.Right - menu.ActualWidth);
            if (menu.Top + menu.ActualHeight > area.Bottom) menu.Top = Math.Max(area.Top, area.Bottom - menu.ActualHeight);
        };
        menu.ShowDialog();
        if (menu._chosen is { } act) owner.Dispatcher.BeginInvoke(act);
    }
}

/// <summary>Spouštění souborů se zvýšenými právy.</summary>
internal static class Launcher
{
    /// <summary>Otevře Průzkumník s označeným souborem nebo složkou. Vrací chybu, nebo null.</summary>
    public static string? ShowInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\""));   // Arguments, ne ArgumentList: ten by uvozovky escapoval a Průzkumník by cestu nenašel
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Spustí soubor jako správce (Windows zobrazí UAC). Vrací chybu, nebo null; zrušení v UAC není chyba.</summary>
    public static string? RunAsAdmin(string path)
    {
        try
        {
            var psi = Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("powershell.exe", "-NoExit -File \"" + path + "\"")   // .ps1 se jinak jen otevře v editoru; zásady podpisu se dodržují
                : new ProcessStartInfo(path);
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.WorkingDirectory = Path.GetDirectoryName(path) ?? "";
            Process.Start(psi);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; }   // uživatel zrušil výzvu UAC
        catch (Exception ex) { return ex.Message; }
    }
}
