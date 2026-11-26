using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FastCopyManager;

internal enum ConflictAnswer { Overwrite, OverwriteAll, Skip, SkipAll, OnlyNewer, Cancel }

/// <summary>Dotaz, co s existujícím souborem v cíli: přepsat, přeskočit, vše, jen novější, zrušit.</summary>
internal sealed class ConflictDialog : NcWindow
{
    private readonly List<(Border Box, TextBlock Text, ConflictAnswer Answer, char Hot)> _buttons = new();
    private int _selected;

    public ConflictAnswer Answer { get; private set; } = ConflictAnswer.Cancel;

    private ConflictDialog(Window owner, Conflict c) : base(owner, Loc.T("Soubor už existuje"), 640)
    {
        var name = System.IO.Path.GetFileName(c.Dst);
        Body.Children.Add(new TextBlock { Text = name, Foreground = Nc.Yellow, Background = Nc.Blue, Margin = new Thickness(0, 4, 0, 6), Padding = new Thickness(6, 0, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        var relation = c.SrcTime > c.DstTime ? Loc.T("zdroj je novější") : c.SrcTime < c.DstTime ? Loc.T("zdroj je starší") : Loc.T("stejný čas");
        Body.Children.Add(Nc.Label(Loc.T("Zdroj: {0}   {1:dd.MM.yyyy HH:mm:ss}   {2}", Size(c.SrcSize), c.SrcTime, relation)));
        Body.Children.Add(Nc.Label(Loc.T("Cíl:   {0}   {1:dd.MM.yyyy HH:mm:ss}", Size(c.DstSize), c.DstTime)));
        Body.Children.Add(new TextBlock { Text = c.Dst, Foreground = Brushes.Black, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 8) });

        var en = Loc.English;
        var top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        Add(top, en ? "Overwrite" : "Přepsat", en ? 'O' : 'P', ConflictAnswer.Overwrite);
        Add(top, en ? "Overwrite all" : "Přepsat vše", en ? 'A' : 'V', ConflictAnswer.OverwriteAll);
        Add(top, en ? "Only newer" : "Jen novější", 'N', ConflictAnswer.OnlyNewer);
        Add(bottom, en ? "Skip" : "Přeskočit", 'S', ConflictAnswer.Skip);
        Add(bottom, en ? "Skip all" : "Přeskočit vše", en ? 'L' : 'K', ConflictAnswer.SkipAll);
        Add(bottom, en ? "Cancel" : "Zrušit", en ? 'C' : 'Z', ConflictAnswer.Cancel);
        Body.Children.Add(top);
        Body.Children.Add(bottom);
        Body.Children.Add(new TextBlock { Text = Loc.T("šipky + Enter, nebo žluté písmeno; Esc = zrušit"), Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });

        // bezpečná výchozí volba: přeskočit (nic se nepřepíše omylem)
        _selected = _buttons.FindIndex(b => b.Answer == ConflictAnswer.Skip);
        Paint();

        AddButtons(() => Choose(_buttons[_selected].Answer));
        Body.Children.RemoveAt(Body.Children.Count - 1);   // řádek [ OK ] [ Zrušit ] z AddButtons nechceme, jen reakci na Enter

        PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left or Key.Up: Move(-1); e.Handled = true; return;
                case Key.Right or Key.Down or Key.Tab: Move(1); e.Handled = true; return;
            }
            var hit = _buttons.FindIndex(b => e.Key.ToString().Length == 1 && char.ToUpperInvariant(b.Hot) == e.Key.ToString()[0]);
            if (hit >= 0) { e.Handled = true; Choose(_buttons[hit].Answer); }
        };
    }

    private static string Size(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.0} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.0} kB" : $"{bytes} B";

    private void Add(Panel row, string label, char hot, ConflictAnswer answer)
    {
        var text = new TextBlock();
        var p = label.IndexOf(hot, StringComparison.OrdinalIgnoreCase);
        text.Inlines.Add("[ " + (p < 0 ? label : label[..p]));
        if (p >= 0)
        {
            text.Inlines.Add(new System.Windows.Documents.Run(label[p].ToString()) { Foreground = Nc.Yellow });
            text.Inlines.Add(label[(p + 1)..]);
        }
        text.Inlines.Add(" ]");
        var box = new Border { Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 4, 0), Cursor = Cursors.Hand, Child = text };
        var index = _buttons.Count;
        box.MouseEnter += (_, _) => { _selected = index; Paint(); };
        box.MouseLeftButtonUp += (_, _) => Choose(answer);
        _buttons.Add((box, text, answer, hot));
        row.Children.Add(box);
    }

    private void Move(int delta)
    {
        _selected = (_selected + delta + _buttons.Count) % _buttons.Count;
        Paint();
    }

    private void Paint()
    {
        for (var i = 0; i < _buttons.Count; i++)
        {
            var on = i == _selected;
            _buttons[i].Box.Background = on ? Brushes.Black : Brushes.Transparent;
            _buttons[i].Text.Foreground = on ? Brushes.White : Brushes.Black;
        }
    }

    private void Choose(ConflictAnswer answer)
    {
        Answer = answer;
        DialogResult = answer != ConflictAnswer.Cancel;
    }

    /// <summary>Zobrazí dotaz; zrušení (Esc) vrací Cancel.</summary>
    public static ConflictAnswer Ask(Window owner, Conflict c)
    {
        var dialog = new ConflictDialog(owner, c);
        dialog.ShowDialog();
        return dialog.Answer;
    }
}
