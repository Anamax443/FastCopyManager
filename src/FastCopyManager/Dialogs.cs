using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FastCopyManager;

public enum PackFormat { Zip, SevenZip, Rar, TarGz, Tar }

/// <summary>Co si uživatel v dialogu Zabalit vybral. Name už obsahuje příponu podle formátu.</summary>
public sealed record PackRequest(string Name, PackFormat Format, CompressionLevel Level, string? Password);

/// <summary>Společné barvy a prvky dialogů ve stylu Norton Commanderu (azurový dvojitý rámeček, tyrkysové tělo, tlačítka [ OK ]).</summary>
internal static class Nc
{
    public static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0xAA));
    public static readonly Brush Cyan = new SolidColorBrush(Color.FromRgb(0x55, 0xFF, 0xFF));
    public static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(0x00, 0xAA, 0xAA));
    public static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0x55));

    public static TextBlock Label(string text) =>
        new() { Text = text, Foreground = Brushes.Black, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) };

    public static TextBox Field(string text = "") => new()
    {
        Text = text, Background = Blue, Foreground = Brushes.White, CaretBrush = Brushes.White,
        SelectionBrush = Yellow, SelectionTextBrush = Brushes.Black, BorderBrush = Cyan, BorderThickness = new Thickness(1),
        Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(0, 0, 0, 4),
    };

    public static PasswordBox Password() => new()
    {
        Background = Blue, Foreground = Brushes.White, CaretBrush = Brushes.White,
        SelectionBrush = Yellow, SelectionTextBrush = Brushes.Black, BorderBrush = Cyan, BorderThickness = new Thickness(1),
        Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(0, 0, 0, 4),
    };
}

/// <summary>Výběr jedné z možností (náhrada rozbalovacího seznamu): šipky vlevo a vpravo, mezerník nebo klik přepínají.</summary>
internal sealed class NcChoice : Border
{
    private readonly string[] _items;
    private readonly TextBlock _text = new();
    private int _index;

    public event Action? SelectionChanged;

    public NcChoice(string[] items)
    {
        _items = items;
        Focusable = true;
        BorderBrush = Nc.Cyan;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(4, 1, 4, 1);
        Margin = new Thickness(0, 0, 0, 4);
        Child = _text;
        Cursor = Cursors.Hand;
        FocusVisualStyle = null;
        GotKeyboardFocus += (_, _) => Paint();
        LostKeyboardFocus += (_, _) => Paint();
        MouseLeftButtonDown += (_, _) => { Focus(); Step(1); };
        Paint();
    }

    public int SelectedIndex
    {
        get => _index;
        set { _index = Math.Clamp(value, 0, _items.Length - 1); Paint(); }
    }

    private void Step(int delta)
    {
        _index = (_index + delta + _items.Length) % _items.Length;
        Paint();
        SelectionChanged?.Invoke();
    }

    private void Paint()
    {
        _text.Text = "<  " + _items[_index] + "  >";
        Background = IsKeyboardFocused ? Nc.Yellow : Nc.Blue;
        _text.Foreground = IsKeyboardFocused ? Brushes.Black : Brushes.White;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Up) { Step(-1); e.Handled = true; }
        else if (e.Key is Key.Right or Key.Down or Key.Space) { Step(1); e.Handled = true; }
        else base.OnKeyDown(e);
    }
}

/// <summary>Základ dialogů s polem nebo volbou: okno bez rámečku Windows, Enter potvrdí, Esc zruší.</summary>
internal abstract class NcWindow : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(18, 8, 18, 12) };
    private Action? _ok;

    protected NcWindow(Window owner, string title, double width)
    {
        Owner = owner;
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = width;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);

        var bar = new TextBlock { Text = " " + title + " ", Foreground = Nc.Blue, Background = Nc.Cyan, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        var stack = new StackPanel();
        stack.Children.Add(bar);
        stack.Children.Add(Body);
        Content = new Border
        {
            Background = Nc.Teal, BorderBrush = Nc.Cyan, BorderThickness = new Thickness(3),
            Child = new Border { BorderBrush = Nc.Cyan, BorderThickness = new Thickness(1), Margin = new Thickness(2), Child = stack },
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
            else if (e.Key == Key.Enter) { e.Handled = true; _ok?.Invoke(); }
        };
    }

    /// <summary>Přidá řádek tlačítek [ OK ] [ Zrušit ]; ok se zavolá při Enteru nebo kliknutí.</summary>
    protected void AddButtons(Action ok)
    {
        _ok = ok;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        Border Button(string label, Action act)
        {
            var b = new Border { Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand, Child = new TextBlock { Text = "[ " + label + " ]", Foreground = Brushes.White } };
            b.MouseLeftButtonUp += (_, _) => act();
            b.MouseEnter += (_, _) => { b.Background = Nc.Yellow; ((TextBlock)b.Child).Foreground = Brushes.Black; };
            b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; ((TextBlock)b.Child).Foreground = Brushes.White; };
            return b;
        }
        row.Children.Add(Button("OK", ok));
        row.Children.Add(Button(Loc.T("Zrušit"), () => DialogResult = false));
        Body.Children.Add(row);
    }
}

/// <summary>Dialog Zabalit (Alt+F5): název, formát, komprese a volitelné heslo.</summary>
internal sealed class PackDialog : NcWindow
{
    private readonly TextBox _name = Nc.Field();
    private readonly NcChoice _format;
    private readonly NcChoice _level;
    private readonly PasswordBox _password = Nc.Password();
    private readonly PasswordBox _repeat = Nc.Password();
    private PackRequest? _result;

    public PackDialog(Window owner, string baseName) : base(owner, Loc.T("Zabalit"), 560)
    {
        _name.Text = baseName;
        _format = new NcChoice(new[]
        {
            "ZIP",
            ExternalTools.Find7z() is null ? "7z  (" + Loc.T("nenalezen 7-Zip") + ")" : "7z",
            ExternalTools.FindRar() is null ? "RAR  (" + Loc.T("nenalezen WinRAR") + ")" : "RAR",
            "TAR.GZ",
            "TAR",
        });
        _level = new NcChoice(new[] { Loc.T("Bez komprese"), Loc.T("Rychlá"), Loc.T("Normální"), Loc.T("Nejlepší") }) { SelectedIndex = 1 };
        _format.SelectionChanged += () =>
        {
            var canEncrypt = (PackFormat)_format.SelectedIndex is PackFormat.Zip or PackFormat.SevenZip or PackFormat.Rar;
            _password.IsEnabled = _repeat.IsEnabled = canEncrypt;
            _password.Opacity = _repeat.Opacity = canEncrypt ? 1 : 0.5;
            if (!canEncrypt) { _password.Clear(); _repeat.Clear(); }
        };

        Body.Children.Add(Nc.Label(Loc.T("Název archivu:")));
        Body.Children.Add(_name);
        Body.Children.Add(Nc.Label(Loc.T("Formát (šipky vlevo a vpravo):")));
        Body.Children.Add(_format);
        Body.Children.Add(Nc.Label(Loc.T("Komprese:")));
        Body.Children.Add(_level);
        Body.Children.Add(Nc.Label(Loc.T("Heslo (nepovinné; ZIP, 7z a RAR, AES-256):")));
        Body.Children.Add(_password);
        Body.Children.Add(Nc.Label(Loc.T("Heslo znovu:")));
        Body.Children.Add(_repeat);
        AddButtons(Confirm);

        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private void Confirm()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Msg.Show(this, Loc.T("Neplatný název archivu."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var format = (PackFormat)_format.SelectedIndex;
        if (format == PackFormat.SevenZip && ExternalTools.Find7z() is null)
        {
            Msg.Show(this, Loc.T("Nenalezen 7-Zip (7z.exe). Nainstaluj 7-Zip nebo dej 7z.exe a 7z.dll do složky Tools vedle aplikace."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (format == PackFormat.Rar && ExternalTools.FindRar() is null)
        {
            Msg.Show(this, Loc.T("RAR umí vytvářet jen WinRAR (Rar.exe, placený se zkušební dobou). Nainstaluj WinRAR nebo dej Rar.exe do složky Tools vedle aplikace."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var canEncrypt = format is PackFormat.Zip or PackFormat.SevenZip or PackFormat.Rar;
        var password = canEncrypt && _password.Password.Length > 0 ? _password.Password : null;
        if (password is not null && password != _repeat.Password)
        {
            Msg.Show(this, Loc.T("Hesla se neshodují."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var extension = format switch { PackFormat.Zip => ".zip", PackFormat.SevenZip => ".7z", PackFormat.Rar => ".rar", PackFormat.TarGz => ".tar.gz", _ => ".tar" };
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;

        var level = _level.SelectedIndex switch
        {
            0 => CompressionLevel.NoCompression,
            2 => CompressionLevel.Optimal,
            3 => CompressionLevel.SmallestSize,
            _ => CompressionLevel.Fastest,
        };
        _result = new PackRequest(name, format, level, password);
        DialogResult = true;
    }

    public PackRequest? Ask() => ShowDialog() == true ? _result : null;
}

/// <summary>Dotaz na heslo k zaheslovanému archivu.</summary>
internal sealed class PasswordDialog : NcWindow
{
    private readonly PasswordBox _box = Nc.Password();

    private PasswordDialog(Window owner, string label) : base(owner, Loc.T("Heslo"), 480)
    {
        Body.Children.Add(Nc.Label(label));
        Body.Children.Add(_box);
        AddButtons(() => DialogResult = true);
        Loaded += (_, _) => _box.Focus();
    }

    /// <summary>Vrací zadané heslo, nebo null při zrušení.</summary>
    public static string? Ask(Window owner, string label)
    {
        var dialog = new PasswordDialog(owner, label);
        return dialog.ShowDialog() == true && dialog._box.Password.Length > 0 ? dialog._box.Password : null;
    }
}

/// <summary>Připojení k síťové cestě pod jiným účtem (Ctrl+K). Panely se tím nemění.</summary>
internal sealed class ConnectDialog : NcWindow
{
    private readonly TextBox _path;
    private readonly TextBox _user = Nc.Field();
    private readonly PasswordBox _password = Nc.Password();
    private readonly TextBlock _error = new() { Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private bool _working;

    /// <summary>Po úspěšném připojení: cesta, kterou uživatel zadal.</summary>
    public string? ConnectedPath { get; private set; }

    public ConnectDialog(Window owner, string initialPath) : base(owner, Loc.T("Připojit jako jiný účet"), 560)
    {
        _path = Nc.Field(initialPath);
        Body.Children.Add(Nc.Label(Loc.T("Program běží pod účtem: {0}", NetAccount.Current())));
        Body.Children.Add(Nc.Label(Loc.T("Síťová cesta (\\\\server nebo \\\\server\\sdílení, třeba \\\\pc\\C$):")));
        Body.Children.Add(_path);
        Body.Children.Add(Nc.Label(Loc.T("Uživatel (DOMENA\\jméno):")));
        Body.Children.Add(_user);
        Body.Children.Add(Nc.Label(Loc.T("Heslo:")));
        Body.Children.Add(_password);
        Body.Children.Add(_error);
        AddButtons(Confirm);
        Loaded += (_, _) => { if (_path.Text.Length > 0) _user.Focus(); else _path.Focus(); };
    }

    private async void Confirm()
    {
        if (_working) return;
        var path = _path.Text.Trim();
        var user = _user.Text.Trim();
        _error.Foreground = Brushes.Red;
        if (NetAccount.RemoteOf(path) is null)
        {
            _error.Text = Loc.T("Síťová cesta musí začínat \\\\ (například \\\\server nebo \\\\server\\sdílení).");
            return;
        }
        if (user.Length == 0)
        {
            _error.Text = Loc.T("Vyplň uživatele (DOMENA\\jméno).");
            return;
        }
        _working = true;
        _error.Foreground = Brushes.Black;
        _error.Text = Loc.T("Připojuji...");
        var password = _password.Password;
        string? error;
        try { error = await Task.Run(() => NetAccount.Connect(path, user, password)); }
        catch (Exception ex) { error = ex.Message; }
        _working = false;
        if (error is not null)
        {
            _error.Foreground = Brushes.Red;
            _error.Text = error;
            return;
        }
        ConnectedPath = path;
        DialogResult = true;
    }
}

/// <summary>Restart celého manažera pod jiným účtem (Ctrl+Shift+K); panely zůstanou na stejných cestách.</summary>
internal sealed class SwitchUserDialog : NcWindow
{
    private readonly TextBox _user = Nc.Field();
    private readonly PasswordBox _password = Nc.Password();
    private readonly TextBlock _error = new() { Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

    public string User => _user.Text.Trim();
    public string Password => _password.Password;

    public SwitchUserDialog(Window owner) : base(owner, Loc.T("Změnit účet manažera"), 560)
    {
        Body.Children.Add(Nc.Label(Loc.T("Program běží pod účtem: {0}", NetAccount.Current())));
        Body.Children.Add(Nc.Label(Loc.T("Manažer se spustí znovu pod zadaným účtem a tento se zavře. Panely zůstanou na stejných cestách.")));
        Body.Children.Add(Nc.Label(Loc.T("Uživatel (DOMENA\\jméno):")));
        Body.Children.Add(_user);
        Body.Children.Add(Nc.Label(Loc.T("Heslo:")));
        Body.Children.Add(_password);
        Body.Children.Add(_error);
        AddButtons(Confirm);
        Loaded += (_, _) => _user.Focus();
    }

    private void Confirm()
    {
        if (User.Length == 0) { _error.Text = Loc.T("Vyplň uživatele (DOMENA\\jméno)."); return; }
        DialogResult = true;
    }
}

/// <summary>Jednořádkový dotaz na text (nová složka a podobně).</summary>
internal sealed class PromptDialog : NcWindow
{
    private readonly TextBox _box;

    private PromptDialog(Window owner, string title, string label, string initial) : base(owner, title, 420)
    {
        _box = Nc.Field(initial);
        Body.Children.Add(Nc.Label(label));
        Body.Children.Add(_box);
        AddButtons(() => DialogResult = true);
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    /// <summary>Vrací zadaný text, nebo null při zrušení.</summary>
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var dialog = new PromptDialog(owner, title, label, initial);
        return dialog.ShowDialog() == true ? dialog._box.Text : null;
    }
}
