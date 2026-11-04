using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FastCopyManager;

/// <summary>
/// Hlášky ve stylu Norton Commanderu (náhrada MessageBox): barevný rámeček, DOSové písmo,
/// tlačítka ovládaná šipkami, Enter, Esc a písmeny Y/A (ano), N (ne).
/// Podpis odpovídá MessageBox.Show, takže jde o přímou záměnu.
/// </summary>
public static class Msg
{
    public static MessageBoxResult Show(string text, string caption = "FastCopyManager", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None) =>
        Show(null, text, caption, buttons, image);

    public static MessageBoxResult Show(Window? owner, string text, string caption = "FastCopyManager", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        owner ??= Application.Current?.MainWindow;
        if (owner is null || !owner.IsLoaded) return MessageBox.Show(text, caption, buttons, image);
        var dialog = new MessageDialog(owner, text, caption, buttons, image);
        dialog.ShowDialog();
        return dialog.Result;
    }
}

internal sealed class MessageDialog : Window
{
    private static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0x55));
    private static readonly Brush Cyan = new SolidColorBrush(Color.FromRgb(0x55, 0xFF, 0xFF));
    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0xAA));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xAA, 0x00, 0x00));
    private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(0x00, 0xAA, 0xAA));

    private readonly List<(Border Box, MessageBoxResult Result, char Hot)> _buttons = new();
    private int _focus;
    private readonly MessageBoxResult _cancelResult;
    public MessageBoxResult Result { get; private set; }

    public MessageDialog(Window owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 620;
        MinWidth = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);

        // chyby a varování červeně, ostatní tyrkysově (jako v Nortonu)
        var warn = image is MessageBoxImage.Warning or MessageBoxImage.Error;
        var back = warn ? Red : Teal;
        var title = warn ? Yellow : Blue;

        var panel = new StackPanel { Margin = new Thickness(18, 10, 18, 12) };
        panel.Children.Add(new TextBlock { Text = " " + caption + " ", Foreground = title, Background = warn ? Red : Teal, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(new TextBlock { Text = text, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        void Add(string label, MessageBoxResult result, char hot)
        {
            var box = new Border { Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 6, 0), Child = new TextBlock { Text = "[ " + label + " ]" }, Cursor = Cursors.Hand };
            var index = _buttons.Count;
            box.MouseLeftButtonUp += (_, _) => Finish(result);
            box.MouseEnter += (_, _) => { _focus = index; Paint(); };
            _buttons.Add((box, result, hot));
            row.Children.Add(box);
        }
        var yes = Loc.English ? "Yes" : "Ano";
        var no = Loc.English ? "No" : "Ne";
        switch (buttons)
        {
            case MessageBoxButton.OK:
                Add("OK", MessageBoxResult.OK, 'O'); _cancelResult = MessageBoxResult.OK; break;
            case MessageBoxButton.OKCancel:
                Add("OK", MessageBoxResult.OK, 'O'); Add(Loc.T("Zrušit"), MessageBoxResult.Cancel, 'C'); _cancelResult = MessageBoxResult.Cancel; break;
            case MessageBoxButton.YesNo:
                Add(yes, MessageBoxResult.Yes, yes[0]); Add(no, MessageBoxResult.No, 'N'); _cancelResult = MessageBoxResult.No; break;
            default:
                Add(yes, MessageBoxResult.Yes, yes[0]); Add(no, MessageBoxResult.No, 'N'); Add(Loc.T("Zrušit"), MessageBoxResult.Cancel, 'C'); _cancelResult = MessageBoxResult.Cancel; break;
        }
        panel.Children.Add(row);
        Result = _cancelResult;

        Content = new Border
        {
            Background = back,
            BorderBrush = Cyan,
            BorderThickness = new Thickness(3),
            Child = new Border { BorderBrush = Cyan, BorderThickness = new Thickness(1), Margin = new Thickness(2), Child = panel },
        };
        Paint();
        PreviewKeyDown += OnKey;
    }

    private void Paint()
    {
        for (var i = 0; i < _buttons.Count; i++)
        {
            var on = i == _focus;
            _buttons[i].Box.Background = on ? Yellow : Brushes.Transparent;
            ((TextBlock)_buttons[i].Box.Child).Foreground = on ? Brushes.Black : Brushes.White;
        }
    }

    private void Finish(MessageBoxResult result)
    {
        Result = result;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left or Key.Up: _focus = (_focus + _buttons.Count - 1) % _buttons.Count; Paint(); break;
            case Key.Right or Key.Down or Key.Tab: _focus = (_focus + 1) % _buttons.Count; Paint(); break;
            case Key.Enter or Key.Space: Finish(_buttons[_focus].Result); break;
            case Key.Escape: Finish(_cancelResult); break;
            default:
                var c = e.Key.ToString();
                if (c.Length == 1)
                {
                    var hit = _buttons.FindIndex(b => char.ToUpperInvariant(b.Hot) == c[0]);
                    if (hit < 0 && c == "Y") hit = _buttons.FindIndex(b => b.Result == MessageBoxResult.Yes);
                    if (hit >= 0) { Finish(_buttons[hit].Result); break; }
                    return;
                }
                return;
        }
        e.Handled = true;
    }
}
