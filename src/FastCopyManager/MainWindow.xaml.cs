using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Media = System.Windows.Media;

namespace FastCopyManager;

public partial class MainWindow : Window
{
    private FilePanel _active;

    public MainWindow()
    {
        InitializeComponent();
        _active = LeftPanel;
        LoadSettings();
        Closing += (_, e) =>
        {
            if (_busy && Msg.Show(Loc.T("Probíhá kopírování. Opravdu ukončit?"), "FastCopyManager", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            SaveSettings();
        };
        LeftPanel.GotKeyboardFocus += (_, _) => { _active = LeftPanel; UpdatePrompt(); SetZone(Zone.Panels); };
        RightPanel.GotKeyboardFocus += (_, _) => { _active = RightPanel; UpdatePrompt(); SetZone(Zone.Panels); };
        LeftPanel.PathChanged += (_, _) => UpdatePrompt();
        RightPanel.PathChanged += (_, _) => UpdatePrompt();
        LeftPanel.StatusMessage += message => StatusText.Text = message;
        RightPanel.StatusMessage += message => StatusText.Text = message;
        LeftPanel.SelectionChangedOut += (_, _) => UpdatePreview();
        RightPanel.SelectionChangedOut += (_, _) => UpdatePreview();
        LeftPanel.ContextRequested += (item, point) => ShowContextMenu(LeftPanel, item, point);
        RightPanel.ContextRequested += (item, point) => ShowContextMenu(RightPanel, item, point);
        LeftPanel.NavigateOut += d => OnPanelNavigateOut(LeftPanel, d);
        RightPanel.NavigateOut += d => OnPanelNavigateOut(RightPanel, d);
        CommandBox.GotKeyboardFocus += (_, _) => SetZone(Zone.CommandLine);
        PreviewMouseDown += Window_PreviewMouseDown;
        PreviewTextInput += Window_PreviewTextInput;
        PreviewKeyUp += Window_PreviewKeyUp;
        Activated += (_, _) => SetFKeyLabels(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
        Deactivated += (_, _) =>
        {
            _altAlone = false;
            if (MenuPopup.IsOpen) CloseMenu(false);
        };
        Activated += (_, _) =>
        {
            if (!_refreshOnActivate || _busy) return;
            _refreshOnActivate = false;
            LeftPanel.Refresh();
            RightPanel.Refresh();
        };
        _showJobErrors = text => Msg.Show(this, text, Loc.T("Chyby při zpracování"), MessageBoxButton.OK, MessageBoxImage.Warning);
        BuildFKeyBar();
        BuildMenus();
        // Lišta a horní menu musí umět převzít klávesový fokus, jinak by šipky zůstaly "uvízlé" v příkazovém řádku.
        FKeyBar.Focusable = true;
        FKeyBar.FocusVisualStyle = null;
        MenuBar.Focusable = true;
        MenuBar.FocusVisualStyle = null;
        UpdatePrompt();
        UpdateAccount();
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
        ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
        clock.Start();
        Loaded += (_, _) => LeftPanel.FocusList();
    }

    private void UpdateAccount()
    {
        AccountText.Text = NetAccount.Summary();
        AccountText.ToolTip = NetAccount.Detail() + Environment.NewLine + Loc.T("Kliknutím nebo Ctrl+K se připojíš pod jiným účtem.");
    }

    /// <summary>Ctrl+Shift+K: spustí manažer znovu pod jiným účtem se stejnými cestami v panelech a tento zavře.</summary>
    private void ShowSwitchUser()
    {
        var dialog = new SwitchUserDialog(this);
        if (dialog.ShowDialog() == true)
        {
            var error = NetAccount.RestartAs(dialog.User, dialog.Password, LeftPanel.CurrentPath, RightPanel.CurrentPath);
            if (error is null) { Close(); return; }
            Msg.Show(this, error, Loc.T("Změnit účet manažera"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _active.FocusList();
    }

    private void Account_Click(object sender, MouseButtonEventArgs e) => ShowConnect();

    /// <summary>Ctrl+K: připojení k síťové cestě pod jiným účtem; obsah panelů se nemění.</summary>
    private void ShowConnect()
    {
        var current = _active.CurrentPath;
        var dialog = new ConnectDialog(this, current.StartsWith(@"\\") ? current : "");
        if (dialog.ShowDialog() == true && dialog.ConnectedPath is { } path)
        {
            UpdateAccount();
            StatusText.Text = Loc.T("Připojeno: {0}", path);
        }
        _active.FocusList();
    }

    // ---- horní menu (F9 nebo klik) ----

    private sealed record MenuEntry(string Label, string Hot, Action Act, Func<bool>? Marked = null, bool IsSeparator = false)
    {
        public static MenuEntry Separator => new("", "", () => { }, null, true);
    }
    private sealed record MenuDef(string Title, MenuEntry[] Items);

    private MenuDef[] _menus = Array.Empty<MenuDef>();
    private readonly List<TextBlock> _menuHeaders = new();
    private int _menuIndex, _menuItem;

    private void BuildMenus()
    {
        var help = new MenuEntry("Help", "F1", () => Help_Click(this, new RoutedEventArgs()));
        var view = new MenuEntry("View", "F3", () => View_Click(this, new RoutedEventArgs()));
        var edit = new MenuEntry("Edit", "F4", () => Edit_Click(this, new RoutedEventArgs()));
        var copy = new MenuEntry("Copy", "F5", () => Copy_Click(this, new RoutedEventArgs()));
        var move = new MenuEntry("Rename or move", "F6", () => Move_Click(this, new RoutedEventArgs()));
        var unpack = new MenuEntry("Unpack archive", "Alt-F9", () => Unpack_Click(this, new RoutedEventArgs()));
        var pack = new MenuEntry("Pack to ZIP", "Alt-F5", () => Pack_Click(this, new RoutedEventArgs()));
        var join = new MenuEntry("Join parts", "Alt-F6", () => Join_Click(this, new RoutedEventArgs()));
        var mkdir = new MenuEntry("Make directory", "F7", () => MkDir_Click(this, new RoutedEventArgs()));
        var del = new MenuEntry("Delete", "F8", () => Delete_Click(this, new RoutedEventArgs()));
        var quit = new MenuEntry("Quit", "F10", Close);
        var driveL = new MenuEntry("Drive...", "Alt-F1", () => ChangeDrive(LeftPanel));
        var driveR = new MenuEntry("Drive...", "Alt-F2", () => ChangeDrive(RightPanel));
        var refresh = new MenuEntry("Re-read", "Ctrl-R", () => { LeftPanel.Refresh(); RightPanel.Refresh(); });
        var swap = new MenuEntry("Swap panels", "Ctrl-U", SwapPanels);

        _leftMenu = () => PanelMenu(LeftPanel, driveL, refresh, "Ctrl-F1");
        _rightMenu = () => PanelMenu(RightPanel, driveR, refresh, "Ctrl-F2");
        _menus = new[]
        {
            new MenuDef("Left", _leftMenu()),
            new MenuDef("Files", new[] { help, view, edit, copy, move, mkdir, del, MenuEntry.Separator, unpack, pack, join, MenuEntry.Separator, quit }),
            new MenuDef("Disk", new[]
            {
                new MenuEntry("Left drive...", "Alt-F1", () => ChangeDrive(LeftPanel)),
                new MenuEntry("Right drive...", "Alt-F2", () => ChangeDrive(RightPanel)),
            }),
            new MenuDef("Commands", new[]
            {
                new MenuEntry("Find file", "Alt-F7", ShowFind), new MenuEntry("Run as administrator", "Ctrl-Shift-Enter", RunSelectedAsAdmin), new MenuEntry("Tree", "Alt-F10", ShowTree), new MenuEntry("Connect as other account", "Ctrl-K", ShowConnect), new MenuEntry("Switch account (restart)", "Ctrl-Shift-K", ShowSwitchUser), swap, refresh, MenuEntry.Separator,
                new MenuEntry("Hidden files", "Ctrl-H", ToggleHidden, () => HiddenFiles.Show),
                new MenuEntry("Language CS/EN", "Ctrl-L", ToggleLanguage),
                new MenuEntry("Start queue", "Ctrl-Enter", StartQueue),
                new MenuEntry("Clear queue", "Shift-Esc", ClearQueue),
            }),
            new MenuDef("Right", _rightMenu()),
        };

        for (var i = 0; i < _menus.Length; i++)
        {
            var idx = i;
            var title = _menus[i].Title;
            var tb = new TextBlock { Foreground = System.Windows.Media.Brushes.Black, Margin = new Thickness(0, 0, 20, 0), Padding = new Thickness(6, 0, 6, 0) };
            tb.Inlines.Add(new System.Windows.Documents.Run(title[..1]) { Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0x55)) });
            tb.Inlines.Add(title[1..]);
            tb.MouseLeftButtonDown += (_, e) =>
            {
                if (MenuPopup.IsOpen && _menuIndex == idx) CloseMenu(false);
                else OpenMenu(idx);
                e.Handled = true;
            };
            _menuHeaders.Add(tb);
            MenuBar.Children.Add(tb);
        }
    }

    private static MenuEntry[] SortEntries(FilePanel panel) => new[]
    {
        new MenuEntry("Name", "Ctrl-F3", () => panel.SetSort(SortMode.Name), () => panel.Sort == SortMode.Name),
        new MenuEntry("Extension", "Ctrl-F4", () => panel.SetSort(SortMode.Extension), () => panel.Sort == SortMode.Extension),
        new MenuEntry("Time", "Ctrl-F5", () => panel.SetSort(SortMode.Time), () => panel.Sort == SortMode.Time),
        new MenuEntry("Size", "Ctrl-F6", () => panel.SetSort(SortMode.Size), () => panel.Sort == SortMode.Size),
        new MenuEntry("Unsorted", "Ctrl-F7", () => panel.SetSort(SortMode.Unsorted), () => panel.Sort == SortMode.Unsorted),
    };

    private Func<MenuEntry[]> _leftMenu = () => Array.Empty<MenuEntry>();
    private Func<MenuEntry[]> _rightMenu = () => Array.Empty<MenuEntry>();

    /// <summary>Lokální a mapované síťové disky jako položky menu (seznam se čte při každém otevření, flashky přibývají a mizí).</summary>
    private MenuEntry[] DriveEntries(FilePanel panel)
    {
        var list = new List<MenuEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            var letter = d.Name.Substring(0, 2);
            string label;
            try
            {
                // IsReady na odpojeném síťovém disku může čekat, proto se u sítě nezjišťuje
                if (d.DriveType != DriveType.Network && !d.IsReady) continue;
                label = d.DriveType == DriveType.Network ? Loc.T("síťový disk") : d.VolumeLabel;
            }
            catch (IOException) { continue; }
            var name = letter + "  " + label;
            var path = d.Name;
            list.Add(new MenuEntry(name, "", () => _ = GoToDrive(panel, path)));
        }
        return list.ToArray();
    }

    private async Task GoToDrive(FilePanel panel, string path)
    {
        var error = await panel.GoToAsync(path);
        if (error is not null) StatusText.Text = error;
        panel.FocusList();
    }

    private MenuEntry[] PanelMenu(FilePanel panel, MenuEntry drive, MenuEntry refresh, string key) =>
        new[]
        {
            new MenuEntry("Brief", key, () => panel.SetBrief(true), () => panel.Brief),
            new MenuEntry("Full", key, () => panel.SetBrief(false), () => !panel.Brief),
            new MenuEntry("Quick view", "Ctrl-Q", () => ToggleQuickView(panel), () => panel.QuickView),
            MenuEntry.Separator,
        }
        .Concat(SortEntries(panel))
        .Append(MenuEntry.Separator)
        .Append(refresh)
        .Append(drive)
        .Append(MenuEntry.Separator)
        .Concat(DriveEntries(panel))
        .ToArray();

    private void OpenMenu(int index)
    {
        _menuIndex = (index + _menus.Length) % _menus.Length;
        _menuItem = 0;
        _menuBarIndex = _menuIndex;
        HighlightMenuBar(_menuIndex);
        if (_menus[_menuIndex].Title == "Left") _menus[_menuIndex] = new MenuDef("Left", _leftMenu());
        else if (_menus[_menuIndex].Title == "Right") _menus[_menuIndex] = new MenuDef("Right", _rightMenu());
        RenderMenu();
        MenuPopup.PlacementTarget = _menuHeaders[_menuIndex];
        MenuPopup.IsOpen = true;
    }

    private static readonly Media.Brush MenuYellow = new Media.SolidColorBrush(Media.Color.FromRgb(0xFF, 0xFF, 0x55));

    /// <summary>Pro každou položku najde první dosud nepoužité písmeno názvu jako zkratku (žlutě).</summary>
    private static int[] HotPositions(MenuEntry[] items)
    {
        var used = new HashSet<char>();
        var positions = new int[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            positions[i] = -1;
            if (items[i].IsSeparator) continue;
            for (var c = 0; c < items[i].Label.Length; c++)
            {
                var ch = char.ToUpperInvariant(items[i].Label[c]);
                if (!char.IsLetter(ch) || !used.Add(ch)) continue;
                positions[i] = c;
                break;
            }
        }
        return positions;
    }

    private void RenderMenu()
    {
        var stack = new StackPanel { MinWidth = 300 };
        var items = _menus[_menuIndex].Items;
        var hot = HotPositions(items);
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (item.IsSeparator)
            {
                stack.Children.Add(new Border { Height = 1, Background = Media.Brushes.Black, Margin = new Thickness(4, 4, 4, 4) });
                continue;
            }

            var idx = i;
            var selected = i == _menuItem;
            var row = new DockPanel { Background = selected ? Media.Brushes.Black : FkTeal };
            var fg = selected ? Media.Brushes.White : Media.Brushes.Black;

            var marker = new TextBlock { Text = item.Marked?.Invoke() == true ? "» " : "  ", Foreground = fg };
            DockPanel.SetDock(marker, Dock.Left);
            var shortcut = new TextBlock { Text = item.Hot + " ", Foreground = fg };
            DockPanel.SetDock(shortcut, Dock.Right);
            var label = new TextBlock { Foreground = fg };
            var p = hot[i];
            if (p < 0)
            {
                label.Inlines.Add(item.Label);
            }
            else
            {
                label.Inlines.Add(item.Label[..p]);
                label.Inlines.Add(new System.Windows.Documents.Run(item.Label[p].ToString()) { Foreground = MenuYellow });
                label.Inlines.Add(item.Label[(p + 1)..]);
            }

            row.Children.Add(marker);
            row.Children.Add(shortcut);
            row.Children.Add(label);
            row.MouseLeftButtonUp += (_, _) => ExecuteMenu(idx);
            stack.Children.Add(row);
        }
        MenuPopup.Child = new Border
        {
            Background = FkTeal, BorderBrush = Media.Brushes.Black, BorderThickness = new Thickness(2), Child = stack,
        };
    }

    private void ExecuteMenu(int item)
    {
        var act = _menus[_menuIndex].Items[item].Act;
        MenuPopup.IsOpen = false;
        Dispatcher.BeginInvoke(act);
    }

    private void CloseMenu(bool keepMenuBar)
    {
        _keepMenuBar = keepMenuBar;
        MenuPopup.IsOpen = false;
    }

    private void MenuPopup_Closed(object? sender, EventArgs e)
    {
        var keep = _keepMenuBar;
        _keepMenuBar = false;
        if (keep)
        {
            MenuBar.Focus();
            SetZone(Zone.MenuBar);
        }
        else
        {
            SetZone(Zone.Panels);
            _active.FocusList();
        }
    }

    private static int NextMenuItem(MenuEntry[] items, int from, int direction)
    {
        var i = from;
        do { i = (i + direction + items.Length) % items.Length; } while (items[i].IsSeparator);
        return i;
    }

    private bool HandleMenuKey(Key key)
    {
        var items = _menus[_menuIndex].Items;
        var first = Array.FindIndex(items, i => !i.IsSeparator);
        switch (key)
        {
            case Key.Up:
                if (_menuItem == first) CloseMenu(true);
                else { _menuItem = NextMenuItem(items, _menuItem, -1); RenderMenu(); }
                break;
            case Key.Down: _menuItem = NextMenuItem(items, _menuItem, 1); RenderMenu(); break;
            case Key.Left: OpenMenu(_menuIndex - 1); break;
            case Key.Right: OpenMenu(_menuIndex + 1); break;
            case Key.Enter: ExecuteMenu(_menuItem); break;
            case Key.Escape or Key.F9: CloseMenu(false); break;
            case >= Key.A and <= Key.Z:
                var hot = HotPositions(items);
                var letter = (char)('A' + (key - Key.A));
                for (var i = 0; i < items.Length; i++)
                {
                    if (hot[i] < 0 || char.ToUpperInvariant(items[i].Label[hot[i]]) != letter) continue;
                    ExecuteMenu(i);
                    break;
                }
                break;
        }
        return true;   // při otevřeném menu ostatní klávesy nepouštíme dál
    }

    // ---- zóny: panely, horní menu, příkazový řádek, dolní lišta (šipky mezi nimi) ----

    private enum Zone { Panels, MenuBar, CommandLine, FKeys }

    private static readonly System.Windows.Media.Brush FkTeal =
        new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xAA, 0xAA));

    private Zone _zone = Zone.Panels;
    private int _menuBarIndex;
    private int _fkIndex = 4;   // F5 Copy
    private readonly List<(TextBlock Label, Action? Act)> _fkeys = new();
    private bool _refreshOnActivate;
    private bool _keepMenuBar;

    private void SetZone(Zone zone)
    {
        _zone = zone;
        HighlightMenuBar(zone == Zone.MenuBar ? _menuBarIndex : (MenuPopup.IsOpen ? _menuIndex : -1));
        HighlightFKeys(zone == Zone.FKeys ? _fkIndex : -1);
    }

    private void HighlightMenuBar(int index)
    {
        for (var i = 0; i < _menuHeaders.Count; i++)
        {
            var on = i == index;
            _menuHeaders[i].Background = on ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.Transparent;
            _menuHeaders[i].Foreground = on ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black;
        }
    }

    private void HighlightFKeys(int index)
    {
        for (var i = 0; i < _fkeys.Count; i++)
            _fkeys[i].Label.Background = i == index ? System.Windows.Media.Brushes.White : FkTeal;
    }

    private void FocusPanels()
    {
        SetZone(Zone.Panels);
        _active.FocusList();
    }

    private void OnPanelNavigateOut(FilePanel panel, NavDirection direction)
    {
        switch (direction)
        {
            case NavDirection.Left when panel == RightPanel:
                if (LeftPanel.QuickView) LeftPanel.SetQuickView(false);
                LeftPanel.FocusList();
                break;
            case NavDirection.Right when panel == LeftPanel:
                if (RightPanel.QuickView) RightPanel.SetQuickView(false);
                RightPanel.FocusList();
                break;
            case NavDirection.Up:
                _menuBarIndex = panel == LeftPanel ? 0 : _menus.Length - 1;
                MenuBar.Focus();
                SetZone(Zone.MenuBar);
                break;
            case NavDirection.Down: CommandBox.Focus(); break;
        }
    }

    /// <summary>Klávesy mimo panely (šipky, Enter, Esc). Vrací true, když je zpracovala.</summary>
    private bool HandleZoneKey(KeyEventArgs e)
    {
        // Podržená šipka nahoru/dolů nemá přeskakovat mezi zónami (příkazový řádek, lišta, menu).
        if (_zone != Zone.Panels && e.IsRepeat && e.Key is Key.Up or Key.Down) return true;
        switch (_zone)
        {
            case Zone.MenuBar:
                switch (e.Key)
                {
                    case Key.Left: MoveMenuBar(-1); return true;
                    case Key.Right: MoveMenuBar(1); return true;
                    case Key.Enter: OpenMenu(_menuBarIndex); return true;
                    case Key.Down or Key.Up or Key.Escape: FocusPanels(); return true;
                }
                return false;

            case Zone.CommandLine:
                switch (e.Key)
                {
                    case Key.Up: FocusPanels(); return true;
                    case Key.Escape: CommandBox.Clear(); FocusPanels(); return true;
                    case Key.Down: FKeyBar.Focus(); SetZone(Zone.FKeys); return true;
                    case Key.Enter: RunCommand(); return true;
                }
                return false;

            case Zone.FKeys:
                switch (e.Key)
                {
                    case Key.Left: MoveFKey(-1); return true;
                    case Key.Right: MoveFKey(1); return true;
                    case Key.Up: CommandBox.Focus(); SetZone(Zone.CommandLine); return true;
                    case Key.Escape: FocusPanels(); return true;
                    case Key.Enter:
                        var act = _fkeys[_fkIndex].Act;
                        FocusPanels();
                        if (act is not null) Dispatcher.BeginInvoke(act);
                        return true;
                }
                return false;
        }
        return false;
    }

    // ---- samotné klepnutí na Alt = horní menu (jako ve Windows); Alt+jiná klávesa funguje jako dřív ----

    private bool _altAlone;

    private void AltPressed(bool repeat)
    {
        SetFKeyLabels(true);
        if (!repeat) _altAlone = true;
    }

    /// <summary>Vrací true, když šlo o samotné klepnutí na Alt a okno ho zpracovalo.</summary>
    private bool AltReleased()
    {
        SetFKeyLabels(false);
        if (!_altAlone) return false;
        _altAlone = false;
        if (MenuPopup.IsOpen) CloseMenu(false);
        else if (_zone == Zone.MenuBar) FocusPanels();
        else EnterMenuBar();
        return true;
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        // Handled zabrání systému, aby po puštění Alt aktivoval systémové menu okna.
        if (e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt && AltReleased()) e.Handled = true;
    }

    /// <summary>Alt+šipka nahoru: do horní lišty menu odkudkoli (panel, příkazový řádek, dolní lišta).</summary>
    private void EnterMenuBar()
    {
        if (MenuPopup.IsOpen) return;
        if (_zone != Zone.MenuBar) _menuBarIndex = _active == LeftPanel ? 0 : _menus.Length - 1;
        MenuBar.Focus();
        SetZone(Zone.MenuBar);
    }

    private void MoveMenuBar(int delta)
    {
        _menuBarIndex = (_menuBarIndex + delta + _menus.Length) % _menus.Length;
        HighlightMenuBar(_menuBarIndex);
    }

    private void MoveFKey(int delta)
    {
        var enabled = Enumerable.Range(0, _fkeys.Count).Where(i => _fkeys[i].Act is not null).ToList();
        var pos = enabled.IndexOf(_fkIndex);
        _fkIndex = enabled[(pos + delta + enabled.Count) % enabled.Count];
        HighlightFKeys(_fkIndex);
    }

    /// <summary>
    /// Příkazy, které Norton Commander zpracuje sám v aktivním panelu: cd, chdir (včetně "cd.." a "cd \"),
    /// cd s cestou i přepnutí disku zadáním písmene s dvojtečkou (D:). Vrací true, když šlo o takový příkaz.
    /// </summary>
    private bool TryBuiltinCommand(string text)
    {
        var backslash = ((char)92).ToString();
        string argument;
        var drive = System.Text.RegularExpressions.Regex.Match(text, @"^([A-Za-z]):$");
        var cd = System.Text.RegularExpressions.Regex.Match(text, @"^(?:cd|chdir)(?=[\s.\\/]|$)(?:\s+/d\b)?\s*(.*)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (drive.Success) argument = drive.Groups[1].Value + ":" + backslash;
        else if (cd.Success) argument = cd.Groups[1].Value.Trim().Trim((char)34);
        else return false;

        var panel = _active;
        if (argument.Length == 0)
        {
            StatusText.Text = panel.CurrentPath;   // "cd" bez argumentu vypíše aktuální cestu
            return true;
        }

        _ = GoToAndReport(panel, argument);
        return true;
    }

    private async Task GoToAndReport(FilePanel panel, string argument)
    {
        var error = await panel.GoToAsync(argument);
        if (error is not null) StatusText.Text = error;
    }

    /// <summary>Příkazový řádek: spustí příkaz v cmd.exe v aktuální složce a nechá okno otevřené (pause).</summary>
    private void RunCommand()
    {
        var text = CommandBox.Text.Trim();
        if (text.Length == 0) { FocusPanels(); return; }
        if (TryBuiltinCommand(text))
        {
            CommandBox.Clear();
            FocusPanels();
            return;
        }
        try
        {
            var quote = ((char)34).ToString();
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                Arguments = "/c " + quote + text + " & pause" + quote,
                WorkingDirectory = Directory.Exists(_active.CurrentPath) ? _active.CurrentPath : Environment.CurrentDirectory,
                UseShellExecute = true,
            };
            System.Diagnostics.Process.Start(psi);
            CommandBox.Clear();
            _refreshOnActivate = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Chyba: ") + ex.Message;
        }
        FocusPanels();
    }

    /// <summary>Psaní v panelu se přesměruje do příkazového řádku, jako v Norton Commanderu.</summary>
    private void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (MenuPopup.IsOpen || _zone != Zone.Panels || e.Text.Length != 1 || LeftPanel.IsEditingPath || RightPanel.IsEditingPath) return;
        var c = e.Text[0];
        if (!(char.IsLetterOrDigit(c) || c == (char)92 || "._-:~/$%&()+=,;@!#".IndexOf(c) >= 0)) return;
        CommandBox.Focus();
        CommandBox.AppendText(e.Text);
        CommandBox.CaretIndex = CommandBox.Text.Length;
        e.Handled = true;
    }

    /// <summary>Klik mimo rozbalené menu ho zavře (popup se zavírá ručně, aby nemizel hned po otevření).</summary>
    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!MenuPopup.IsOpen) return;
        if (e.OriginalSource is DependencyObject src &&
            (IsInside(src, MenuPopup.Child) || _menuHeaders.Any(h => IsInside(src, h))))
            return;
        CloseMenu(false);
    }

    private static bool IsInside(DependencyObject node, DependencyObject? root)
    {
        for (DependencyObject? d = node; d is not null;
             d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == root) return true;
        return false;
    }

    /// <summary>Quick view: cílový panel ukazuje náhled souboru vybraného v druhém panelu.</summary>
    private void ToggleQuickView(FilePanel target)
    {
        var source = target == LeftPanel ? RightPanel : LeftPanel;
        if (target.QuickView)
        {
            target.SetQuickView(false);
            return;
        }
        source.SetQuickView(false);
        target.SetQuickView(true);
        _active = source;
        UpdatePreview();
        source.FocusList();
    }

    private void UpdatePreview()
    {
        var viewer = LeftPanel.QuickView ? LeftPanel : RightPanel.QuickView ? RightPanel : null;
        if (viewer is null) return;
        var source = viewer == LeftPanel ? RightPanel : LeftPanel;
        viewer.ShowPreview(source.ListControl.SelectedItem as FileItem, source.InArchive);
    }

    private void SwapPanels()
    {
        var left = LeftPanel.CurrentPath;
        var right = RightPanel.CurrentPath;
        LeftPanel.Navigate(right);
        RightPanel.Navigate(left);
    }

    // ---- nastavení: poslední složky, cesty na flashce se ukládají relativně k disku s aplikací ----

    private sealed record Settings(string? Left, string? Right, bool Verify, bool LeftBrief = false, bool RightBrief = false, string? Lang = null, string? LeftSort = null, string? RightSort = null, bool ShowHidden = false);

    private static readonly string SettingsPath = Path.Combine(AppPaths.SettingsDirectory, "settings.json");
    private static readonly string LegacySettingsPath = Path.Combine(AppPaths.ExeDirectory, "settings.json");
    private static readonly string AppRoot = Path.GetPathRoot(AppPaths.ExeDirectory) ?? "";
    private const string AppDrive = "<app>:";

    private static string ToPortable(string path) =>
        AppRoot.Length > 0 && path.StartsWith(AppRoot, StringComparison.OrdinalIgnoreCase)
            ? AppDrive + path[AppRoot.Length..]
            : path;

    private static string FromPortable(string path) =>
        path.StartsWith(AppDrive, StringComparison.Ordinal) ? AppRoot + path[AppDrive.Length..] : path;

    private void LoadSettings()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Settings? st = null;
        try
        {
            // starší verze ukládaly settings.json přímo vedle exe
            var file = File.Exists(SettingsPath) ? SettingsPath : LegacySettingsPath;
            st = System.Text.Json.JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
        }
        catch { /* první spuštění nebo poškozený soubor */ }

        Loc.Init(st?.Lang);
        ApplyLanguage();

        string Pick(string? saved) =>
            !string.IsNullOrEmpty(saved) && Directory.Exists(FromPortable(saved)) ? FromPortable(saved) : home;

        HiddenFiles.Show = st?.ShowHidden ?? false;
        LeftPanel.SortSpec = st?.LeftSort ?? "";
        RightPanel.SortSpec = st?.RightSort ?? "";
        // po změně účtu se program spustí znovu a dostane cesty obou panelů z původní instance
        string? ArgValue(string name)
        {
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        string Start(string? fromArgs, string? saved) => !string.IsNullOrEmpty(fromArgs) && Directory.Exists(fromArgs) ? fromArgs : Pick(saved);
        LeftPanel.Navigate(Start(ArgValue("--left"), st?.Left));
        RightPanel.Navigate(Start(ArgValue("--right"), st?.Right));
        if (st is not null)
        {
            VerifyBox.IsChecked = st.Verify;
            if (st.LeftBrief) LeftPanel.SetBrief(true);
            if (st.RightBrief) RightPanel.SetBrief(true);
        }
    }

    private void SaveSettings()
    {
        try
        {
            var st = new Settings(ToPortable(LeftPanel.CurrentPath), ToPortable(RightPanel.CurrentPath), VerifyBox.IsChecked == true, LeftPanel.Brief, RightPanel.Brief, Loc.Code, LeftPanel.SortSpec, RightPanel.SortSpec, HiddenFiles.Show);
            Directory.CreateDirectory(AppPaths.SettingsDirectory);
            File.WriteAllText(SettingsPath, System.Text.Json.JsonSerializer.Serialize(st));
        }
        catch { /* flashka jen pro čtení, nic se neukládá */ }
    }

    private void ApplyLanguage()
    {
        VerifyBox.Content = Loc.T("Ověřit hashem");
        StatusText.Text = Loc.T("Připraveno");
    }

    private void ToggleLanguage()
    {
        Loc.Toggle();
        ApplyLanguage();
        StatusText.Text = Loc.T("Jazyk: čeština");
    }

    /// <summary>Ctrl+H: zobrazí nebo skryje skryté soubory v obou panelech.</summary>
    private void ToggleHidden()
    {
        HiddenFiles.Show = !HiddenFiles.Show;
        LeftPanel.Refresh();
        RightPanel.Refresh();
        _active.FocusList();
        StatusText.Text = Loc.T(HiddenFiles.Show ? "Skryté soubory: zobrazeny (Ctrl+H skryje)" : "Skryté soubory: skryty (Ctrl+H zobrazí)");
    }

    private void UpdatePrompt() => PromptText.Text = _active.CurrentPath.TrimEnd('\\') + "\\>";

    /// <summary>Spodní lišta F-kláves jako v Norton Commanderu: číslo bíle na černé, popisek černě na azurové.</summary>
    private void BuildFKeyBar()
    {
        var keys = new (string Num, string Label, Action? Act)[]
        {
            ("1", "Help", () => Help_Click(this, new RoutedEventArgs())),
            ("2", "", null),
            ("3", "View", () => View_Click(this, new RoutedEventArgs())),
            ("4", "Edit", () => Edit_Click(this, new RoutedEventArgs())),
            ("5", "Copy", () => Copy_Click(this, new RoutedEventArgs())),
            ("6", "RenMov", () => Move_Click(this, new RoutedEventArgs())),
            ("7", "Mkdir", () => MkDir_Click(this, new RoutedEventArgs())),
            ("8", "Delete", () => Delete_Click(this, new RoutedEventArgs())),
            ("9", "PullDn", () => OpenMenu(0)),
            ("10", "Quit", Close),
        };
        foreach (var (num, label, act) in keys)
        {
            var cell = new DockPanel();
            cell.Children.Add(new TextBlock { Text = num, Foreground = System.Windows.Media.Brushes.LightGray, Background = System.Windows.Media.Brushes.Black });
            var lbl = new TextBlock { Text = label, Foreground = System.Windows.Media.Brushes.Black, Background = FkTeal };
            cell.Children.Add(lbl);
            var fkIdx = _fkeys.Count;
            _fkeys.Add((lbl, act));
            cell.MouseLeftButtonUp += (_, _) => _fkeys[fkIdx].Act?.Invoke();
            FKeyBar.Children.Add(cell);
        }
        _fkNormal = keys.Select(k => (k.Label, k.Act)).ToArray();
    }

    private (string Label, Action? Act)[] _fkNormal = Array.Empty<(string, Action?)>();

    /// <summary>Při podržení Alt ukáže lišta příkazy na Alt, jako v Norton Commanderu.</summary>
    private (string Label, Action? Act)[] FkAlt() => new (string, Action?)[]
    {
        ("Left", () => ChangeDrive(LeftPanel)),
        ("Right", () => ChangeDrive(RightPanel)),
        ("", null), ("", null),
        ("Pack", () => Pack_Click(this, new RoutedEventArgs())),
        ("Join", () => Join_Click(this, new RoutedEventArgs())),
        ("Find", ShowFind), ("", null),
        ("Unpack", () => Unpack_Click(this, new RoutedEventArgs())),
        ("Tree", ShowTree),
    };

    private void SetFKeyLabels(bool alt)
    {
        if (_fkNormal.Length != _fkeys.Count) return;
        var set = alt ? FkAlt() : _fkNormal;
        for (var i = 0; i < _fkeys.Count; i++)
        {
            _fkeys[i].Label.Text = set[i].Label;
            _fkeys[i] = (_fkeys[i].Label, set[i].Act);
        }
    }

    private void Help_Click(object sender, RoutedEventArgs e)
    {
        new HelpWindow(this).ShowDialog();
        _active.FocusList();
    }

    /// <summary>Pravé tlačítko na položce panelu.</summary>
    private void ShowContextMenu(FilePanel panel, FileItem item, Point screenPoint)
    {
        if (item.IsParent) return;
        var canRun = !item.IsDir && !panel.InArchive;
        PopupMenu.Show(this, screenPoint, new[]
        {
            new PopupItem(Loc.T("Otevřít"), "Enter", Loc.English ? 'O' : 'O', panel.OpenSelected),
            new PopupItem(Loc.T("Spustit jako správce"), "Ctrl-Shift-Enter", Loc.English ? 'A' : 'S', RunSelectedAsAdmin, canRun),
            new PopupItem(Loc.T("Otevřít umístění v Průzkumníku"), "", Loc.English ? 'X' : 'U', () => ShowInExplorer(panel, item), !panel.InArchive),
            PopupItem.Separator,
            new PopupItem(Loc.T("Kopírovat"), "F5", Loc.English ? 'C' : 'K', () => Copy_Click(this, new RoutedEventArgs())),
            new PopupItem(Loc.T("Přesunout"), "F6", Loc.English ? 'M' : 'P', () => Move_Click(this, new RoutedEventArgs())),
            new PopupItem(Loc.T("Smazat"), "F8", Loc.English ? 'D' : 'M', () => Delete_Click(this, new RoutedEventArgs())),
        });
        panel.FocusList();
    }

    /// <summary>Otevře Průzkumník Windows se označenou položkou (u složky se označí ve svém rodiči).</summary>
    private void ShowInExplorer(FilePanel panel, FileItem item)
    {
        var error = Launcher.ShowInExplorer(item.FullPath);
        StatusText.Text = error is null ? Loc.T("Otevřeno v Průzkumníku: {0}", item.Name) : Loc.T("Chyba: ") + error;
    }

    /// <summary>Ctrl+Shift+Enter: spustí vybraný soubor jako správce (UAC).</summary>
    private void RunSelectedAsAdmin()
    {
        if (_active.InArchive) { StatusText.Text = Loc.T("V archivu nelze spustit jako správce."); return; }
        var file = _active.Selected.FirstOrDefault(i => !i.IsDir);
        if (file is null) { StatusText.Text = Loc.T("Vyber soubor ke spuštění jako správce."); return; }
        var error = Launcher.RunAsAdmin(file.FullPath);
        StatusText.Text = error is null ? Loc.T("Spuštěno jako správce: {0}", file.Name) : Loc.T("Chyba: ") + error;
    }

    /// <summary>Alt+F7: hledání souborů, vybraný nález se otevře v aktivním panelu.</summary>
    private void ShowFind()
    {
        var panel = _active;
        var folder = panel.InArchive ? Path.GetDirectoryName(panel.ArchiveFile) ?? panel.CurrentPath : panel.CurrentPath;
        var hit = FindDialog.Ask(this, folder);
        if (hit is not null) panel.Navigate(hit.Dir, select: hit.FullPath);
        panel.FocusList();
    }

    /// <summary>Alt+F10: strom složek, vybraná složka se otevře v aktivním panelu.</summary>
    private void ShowTree()
    {
        var panel = _active;
        var start = panel.InArchive ? Path.GetDirectoryName(panel.ArchiveFile) ?? panel.CurrentPath : panel.CurrentPath;
        var path = TreeDialog.Ask(this, start);
        if (path is not null) _ = GoToDrive(panel, path);
        else panel.FocusList();
    }

    private void ChangeDrive(FilePanel panel)
    {
        var drives = string.Join(", ", DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.Name.TrimEnd((char)92)));
        var input = Prompt(Loc.T("Disk"), Loc.T("Písmeno disku ({0}) nebo síťová cesta:", drives));
        if (string.IsNullOrWhiteSpace(input)) return;
        input = input.Trim();
        var isPath = input.Length > 2 || input.Contains((char)92) || input.Contains('/');
        _ = GoToAndReport(panel, isPath ? input : char.ToUpperInvariant(input[0]) + ":");
    }

    private FilePanel Other => _active == LeftPanel ? RightPanel : LeftPanel;

    private CancellationTokenSource? _cts;
    private CopyStats? _stats;
    private bool _busy;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (LeftPanel.IsEditingPath || RightPanel.IsEditingPath) return;   // píše se cesta, klávesy patří poli
        if (e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt) AltPressed(e.IsRepeat);
        else _altAlone = false;
        if (MenuPopup.IsOpen)
        {
            HandleMenuKey(e.Key);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && HandleZoneKey(e))
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.F3 or Key.F4 or Key.F5 or Key.F6 or Key.F7)
        {
            _active.SetSort(e.Key switch
            {
                Key.F3 => SortMode.Name,
                Key.F4 => SortMode.Extension,
                Key.F5 => SortMode.Time,
                Key.F6 => SortMode.Size,
                _ => SortMode.Unsorted,
            });
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.F1 or Key.F2)
        {
            var panel = e.Key == Key.F1 ? LeftPanel : RightPanel;
            panel.SetBrief(!panel.Brief);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Enter)
        {
            RunSelectedAsAdmin();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.K)
        {
            ShowSwitchUser();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K)
        {
            ShowConnect();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.H)
        {
            ToggleHidden();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.U or Key.R or Key.L or Key.Q or Key.G or Key.Enter)
        {
            if (e.Key == Key.Enter) StartQueue();
            else if (e.Key == Key.G) _active.BeginPathEdit();
            else if (e.Key == Key.Q) ToggleQuickView(Other);
            else if (e.Key == Key.L) ToggleLanguage();
            else if (e.Key == Key.U) SwapPanels();
            else { LeftPanel.Refresh(); RightPanel.Refresh(); }
            e.Handled = true;
            return;
        }
        if (_busy && (e.Key == Key.Escape || (_zone != Zone.CommandLine && e.Key is Key.P or Key.Pause)))
        {
            if (e.Key == Key.Escape)
            {
                if (Keyboard.Modifiers == ModifierKeys.Shift) ClearQueue();
                _cts?.Cancel();
            }
            else
            {
                _stats?.TogglePause();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.Up)
        {
            EnterMenuBar();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.F9)
        {
            Unpack_Click(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.F6)
        {
            Join_Click(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.F5)
        {
            Pack_Click(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.F7)
        {
            ShowFind();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.F10)
        {
            ShowTree();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey is Key.F1 or Key.F2)
        {
            ChangeDrive(e.SystemKey == Key.F1 ? LeftPanel : RightPanel);
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Tab: Switch_Click(this, e); break;
            case Key.F1: Help_Click(this, e); break;
            case Key.F3: View_Click(this, e); break;
            case Key.F4: Edit_Click(this, e); break;
            case Key.F5: Copy_Click(this, e); break;
            case Key.F6: Move_Click(this, e); break;
            case Key.F7: MkDir_Click(this, e); break;
            case Key.F8 or Key.Delete: Delete_Click(this, e); break;
            case Key.F9: OpenMenu(0); break;
            case Key.F10: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (Other.QuickView) Other.SetQuickView(false);
        Other.FocusList();
    }
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private async void Copy_Click(object sender, RoutedEventArgs e) => await Transfer(move: false);
    private async void Move_Click(object sender, RoutedEventArgs e) => await Transfer(move: true);

    private async Task Transfer(bool move)
    {
        var items = _active.Selected;
        if (items.Count == 0) return;
        if (Other.InArchive)
        {
            StatusText.Text = Loc.T("Do archivu nelze kopírovat. ZIP vytvoříš přes Alt+F5.");
            return;
        }
        if (_active.InArchive && move)
        {
            StatusText.Text = Loc.T("Z archivu lze jen kopírovat (rozbalit).");
            return;
        }
        var dest = Other.CurrentPath;
        if (!_active.InArchive && dest.Equals(_active.CurrentPath, StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = Loc.T("Zdroj a cíl jsou stejná složka.");
            return;
        }

        var source = _active;
        var plan = source.InArchive ? source.BuildExtractPlan(items) : null;
        var overwrite = false;
        if (plan is not null && FileOps.ExtractConflicts(plan, dest))
        {
            var r = Msg.Show(Loc.T("Některé položky v cíli už existují. Přepsat?") + Environment.NewLine + Loc.T("Ano = přepsat, Ne = přeskočit."),
                Loc.T("Konflikt"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            overwrite = r == MessageBoxResult.Yes;
        }

        var split = false;
        if (plan is null && FileOps.NeedsSplit(items, dest))
        {
            var msg = Loc.T("Některé soubory jsou větší než 4 GB a cíl je FAT32.") + Environment.NewLine +
                      Loc.T("Rozdělit je na části po 2 GB (.001, .002 ...)? Spojit je půjde přes Files > Join parts.");
            if (Msg.Show(msg, "FAT32", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            split = true;
        }

        // soubory: u každého existujícího cíle se rozhoduje zvlášť (přepsat / přeskočit / vše / jen novější)
        var skipped = new List<string>();
        var opt = plan is null
            ? new CopyOptions(true, VerifyBox.IsChecked == true, split, MakeConflictResolver(skipped))
            : new CopyOptions(overwrite, false, split);
        if (plan is not null)
        {
            var archive = source.ArchiveFile!;
            string? password = null;
            if (FileOps.IsEncrypted(archive))
            {
                password = AskPassword(Path.GetFileName(archive));
                if (password is null) return;
            }
            Enqueue(Loc.T("Rozbaluji"), false, (st, ct) => Task.Run(() => FileOps.Extract(archive, plan, dest, opt, st, ct, password), ct), items.Count, source, Describe(items, dest));
        }
        else
        {
            Enqueue(move ? Loc.T("Přesouvám") : Loc.T("Kopíruji"), opt.Verify, async (st, ct) =>
            {
                await Task.Run(() => FileOps.CopyAsync(items, dest, opt, st, ct), ct);
                if (move)
                {
                    // co se přeskočilo, se nesmí smazat ze zdroje (složku, ve které něco zůstalo, také ne)
                    var safe = items.Where(i => !skipped.Any(s => s.Equals(i.FullPath, StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith(i.FullPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
                    await Task.Run(() => FileOps.Delete(safe, recycle: false));
                }
            }, items.Count, source, Describe(items, dest));
        }
    }

    /// <summary>
    /// Rozhodování o existujících souborech v cíli. Běží na pracovním vlákně, dialog se ukazuje na UI vlákně;
    /// volba "vše" / "jen novější" platí pro zbytek operace. Přeskočené zdroje se zapisují do skipped.
    /// </summary>
    private Func<Conflict, bool> MakeConflictResolver(List<string> skipped)
    {
        ConflictAnswer? sticky = null;
        return c =>
        {
            var answer = sticky ?? Dispatcher.Invoke(() => ConflictDialog.Ask(this, c));
            if (answer == ConflictAnswer.Cancel) throw new OperationCanceledException();
            if (answer is ConflictAnswer.OverwriteAll or ConflictAnswer.SkipAll or ConflictAnswer.OnlyNewer) sticky = answer;
            var overwrite = answer switch
            {
                ConflictAnswer.Overwrite or ConflictAnswer.OverwriteAll => true,
                ConflictAnswer.OnlyNewer => c.SrcTime > c.DstTime,
                _ => false,
            };
            if (!overwrite) lock (skipped) skipped.Add(c.Src);
            return overwrite;
        };
    }

    /// <summary>Rozbalí vybrané archivy do druhého panelu, každý do složky podle názvu archivu.</summary>
    private string? AskPassword(string archiveName) =>
        PasswordDialog.Ask(this, Loc.T("Zadej heslo k archivu:") + " " + archiveName);

    private async void Unpack_Click(object sender, RoutedEventArgs e)
    {
        if (_active.InArchive)
        {
            await Transfer(move: false);   // uvnitř archivu = rozbalit vybrané položky
            return;
        }
        if (Other.InArchive)
        {
            StatusText.Text = Loc.T("Rozbalovat lze jen do běžné složky.");
            return;
        }
        var archives = _active.Selected.Where(i => !i.IsDir && FileOps.IsArchiveName(i.Name)).ToList();
        if (archives.Count == 0)
        {
            StatusText.Text = Loc.T("Vyber archiv (.zip, .rar, .7z, .tar).");
            return;
        }

        var dest = Other.CurrentPath;
        var plans = new List<(string Archive, string Target, List<FileOps.ExtractEntry> Plan, string? Password)>();
        try
        {
            foreach (var a in archives)
            {
                string? pwd = null;
                if (FileOps.IsEncrypted(a.FullPath))
                {
                    pwd = AskPassword(a.Name);
                    if (pwd is null) return;
                }
                plans.Add((a.FullPath, Path.Combine(dest, Path.GetFileNameWithoutExtension(a.Name)), FileOps.PlanAll(a.FullPath, pwd), pwd));
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Chyba: ") + ex.Message;
            return;
        }

        var overwrite = false;
        if (plans.Any(p => FileOps.ExtractConflicts(p.Plan, p.Target)))
        {
            var r = Msg.Show(Loc.T("Některé položky v cíli už existují. Přepsat?") + Environment.NewLine + Loc.T("Ano = přepsat, Ne = přeskočit."),
                Loc.T("Konflikt"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            overwrite = r == MessageBoxResult.Yes;
        }

        var opt = new CopyOptions(overwrite, false);
        var source = _active;
        Enqueue(Loc.T("Rozbaluji"), false, (st, ct) => Task.Run(() =>
        {
            foreach (var p in plans)
            {
                Directory.CreateDirectory(p.Target);
                FileOps.Extract(p.Archive, p.Plan, p.Target, opt, st, ct, p.Password);
            }
        }, ct), archives.Count, source, Describe(archives, dest));
    }

    private void Pack_Click(object sender, RoutedEventArgs e)
    {
        var items = _active.Selected;
        if (items.Count == 0) return;
        if (_active.InArchive || Other.InArchive)
        {
            StatusText.Text = Loc.T("Balit lze jen mezi běžnými složkami.");
            return;
        }
        var folder = Path.GetFileName(_active.CurrentPath.TrimEnd((char)92));
        var baseName = items.Count == 1 ? Path.GetFileNameWithoutExtension(items[0].Name) : (folder.Length > 0 ? folder : "archiv");
        var request = new PackDialog(this, baseName).Ask();
        if (request is null) return;

        var path = Path.Combine(Other.CurrentPath, request.Name);
        if (File.Exists(path) &&
            Msg.Show(Loc.T("{0} už existuje. Přepsat?", request.Name), Loc.T("Potvrzení"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var source = _active;
        Enqueue(Loc.T("Balím"), false, (st, ct) => Task.Run(() => FileOps.Pack(items, path, request.Format, request.Level, request.Password, st, ct), ct), items.Count, source, Describe(items, path));
    }

    private void View_Click(object sender, RoutedEventArgs e) => OpenViewer(edit: false);
    private void Edit_Click(object sender, RoutedEventArgs e) => OpenViewer(edit: true);

    private void OpenViewer(bool edit)
    {
        if (_active.InArchive) { StatusText.Text = Loc.T("Soubory z archivu nejdřív rozbal (F5)."); return; }
        if (_active.ListControl.SelectedItem is not FileItem { IsDir: false, IsParent: false } item) return;
        try
        {
            new ViewerWindow(item.FullPath, edit, this).ShowDialog();
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Chyba: ") + ex.Message;
        }
        _active.Refresh();
        _active.FocusList();
    }

    private async void Join_Click(object sender, RoutedEventArgs e)
    {
        if (_active.InArchive || Other.InArchive)
        {
            StatusText.Text = Loc.T("Spojovat lze jen mezi běžnými složkami.");
            return;
        }
        var sel = _active.Selected;
        if (sel.Count != 1 || FileOps.SplitBaseName(sel[0].Name) is not { } baseName)
        {
            StatusText.Text = Loc.T("Vyber jednu část rozděleného souboru (.001, .002 ...).");
            return;
        }
        var destFile = Path.Combine(Other.CurrentPath, Path.GetFileName(baseName));
        if (File.Exists(destFile) &&
            Msg.Show(Loc.T("{0} už existuje. Přepsat?", Path.GetFileName(destFile)), Loc.T("Potvrzení"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var first = sel[0].FullPath;
        Enqueue(Loc.T("Spojuji"), false, (st, ct) => Task.Run(() => FileOps.Join(first, destFile, st, ct), ct), 1, _active, Path.GetFileName(first) + " -> " + destFile);
    }

    // ---- fronta úloh: další F5/F6/Alt+F5/Alt+F9 při běžící operaci se zařadí a poběží postupně ----

    private sealed record QueuedJob(string Verb, string Detail, bool Verify, Func<CopyStats, CancellationToken, Task> Work, int Count, FilePanel FocusBack)
    {
        public string Key => Verb + "|" + Detail;
    }

    private readonly Queue<QueuedJob> _queue = new();
    private readonly HashSet<string> _jobKeys = new();   // čekající a běžící úlohy, proti dvojímu zařazení téhož
    private readonly List<string> _jobErrors = new();
    private QueuedJob? _currentJob;
    private bool _queueRunning;
    private bool _held;   // úlohy zařazené přes Shift čekají na ruční spuštění (Ctrl+Enter)

    /// <summary>Zobrazí chyby úloh (výchozí je okno se zprávou; v testech se nahrazuje).</summary>
    private Action<string> _showJobErrors = null!;

    private static string Describe(IReadOnlyList<FileItem> items, string target) =>
        $"{items[0].Name}{(items.Count > 1 ? $" (+{items.Count - 1})" : "")} -> {target}";

    private void Enqueue(string verb, bool verify, Func<CopyStats, CancellationToken, Task> work, int count, FilePanel focusBack, string detail = "")
    {
        var job = new QueuedJob(verb, detail, verify, work, count, focusBack);
        if (detail.Length > 0 && !_jobKeys.Add(job.Key))
        {
            StatusText.Text = Loc.T("Už je ve frontě: {0}", detail);
            return;
        }
        _queue.Enqueue(job);
        focusBack.CollapseSelection();   // výběr je zařazený, dá se hned vybírat další
        UpdateQueueView();

        // Shift+F5 / Shift+F6: jen zařadit a počkat; Ctrl+Enter nebo další běžné F5 frontu spustí.
        if (Keyboard.Modifiers == ModifierKeys.Shift && !_queueRunning)
        {
            _held = true;
            UpdateQueueView();
            StatusText.Text = Loc.T("Zařazeno do fronty ({0}). Spustíš ji Ctrl+Enter.", _queue.Count);
            return;
        }
        StartQueue();
    }

    /// <summary>Spustí frontu (Ctrl+Enter, položka Start queue, nebo běžné F5 po zařazení přes Shift).</summary>
    private void StartQueue()
    {
        _held = false;
        UpdateQueueView();
        if (!_queueRunning && _queue.Count > 0) _ = ProcessQueue();
    }

    private async Task ProcessQueue()
    {
        _queueRunning = true;
        try
        {
            while (_queue.Count > 0)
            {
                var job = _queue.Dequeue();
                _currentJob = job;
                UpdateQueueView();
                try
                {
                    await RunOperation(job.Verb, job.Verify, job.Work, job.Count, job.FocusBack);
                }
                finally
                {
                    _jobKeys.Remove(job.Key);
                    _currentJob = null;
                    UpdateQueueView();
                }
            }

            // Chyba úlohy by jinak zmizela pod zprávou o další úloze, proto se po doběhnutí fronty ukážou všechny najednou.
            if (_jobErrors.Count > 0)
            {
                var text = string.Join(Environment.NewLine, _jobErrors);
                _jobErrors.Clear();
                _showJobErrors(text);
            }
        }
        finally
        {
            _queueRunning = false;
        }
    }

    private void ClearQueue()
    {
        _queue.Clear();
        _jobKeys.Clear();
        _held = false;
        if (_currentJob is { Detail.Length: > 0 }) _jobKeys.Add(_currentJob.Key);
        UpdateQueueView();
        StatusText.Text = Loc.T("Fronta vyprázdněna.");
    }

    /// <summary>Pruh nad stavovým řádkem: co běží a co čeká (viditelný, jen když něco čeká).</summary>
    private void UpdateQueueView()
    {
        if (_queue.Count == 0)
        {
            QueueText.Visibility = Visibility.Collapsed;
            QueueText.Text = "";
            return;
        }

        var lines = new List<string>();
        if (_held) lines.Add(Loc.T("Fronta čeká na spuštění (Ctrl+Enter)"));
        if (_currentJob is not null) lines.Add("> " + _currentJob.Verb + ": " + _currentJob.Detail);
        var number = 1;
        foreach (var job in _queue.Take(4)) lines.Add($"{number++,2}. {job.Verb}: {job.Detail}");
        if (_queue.Count > 4) lines.Add($"    ... +{_queue.Count - 4}");
        QueueText.Text = string.Join(Environment.NewLine, lines);
        QueueText.Visibility = Visibility.Visible;
    }

    /// <summary>Společný průběh: stav, rychlost, zbývající čas, Esc, závěrečné shrnutí.</summary>
    private async Task RunOperation(string verb, bool verify, Func<CopyStats, CancellationToken, Task> work, int count, FilePanel focusBack)
    {
        var stats = new CopyStats();
        _stats = stats;
        _cts = new CancellationTokenSource();
        _busy = true;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        long lastDone = 0;
        double lastSec = 0, speed = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            var done = stats.Done;
            var sec = clock.Elapsed.TotalSeconds;
            var inst = (done - lastDone) / Math.Max(sec - lastSec, 0.001);
            speed = speed == 0 ? inst : speed * 0.7 + inst * 0.3;
            lastDone = done; lastSec = sec;
            var total = Math.Max(stats.Total, 1);
            var left = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : TimeSpan.Zero;
            ProgTitle.Text = (stats.Paused ? Loc.T("[PAUZA] ") : "") + verb;
            ProgDetail.Text = _currentJob?.Detail ?? "";
            ProgFile.Text = Path.GetFileName(stats.Current);
            ProgFill.Width = Math.Max(0, ProgFill.Parent is FrameworkElement pb ? (pb.ActualWidth - 2) * Math.Min(1.0, (double)done / total) : 0);
            ProgStats.Text = $"{100.0 * done / total:0}%   {speed / 1048576:0} MB/s   " + Loc.T("zbývá") + $" {left:mm\\:ss}" + (_queue.Count > 0 ? "   [" + Loc.T("ve frontě") + ": " + _queue.Count + "]" : "");
            StatusText.Text = (stats.Paused ? Loc.T("[PAUZA] ") : "") + $"{verb}: {Path.GetFileName(stats.Current)}  {100.0 * done / total:0}%  {speed / 1048576:0} MB/s  " + Loc.T("zbývá") + $" {left:mm\\:ss}  " + Loc.T("(P = pauza, Esc = zrušit)") + (_queue.Count > 0 ? "  [" + Loc.T("ve frontě") + ": " + _queue.Count + "]" : "");
        };
        timer.Start();
        ProgKeys.Text = Loc.T("(P = pauza, Esc = zrušit)");
        ProgFill.Width = 0;
        ProgressBox.Visibility = Visibility.Visible;

        try
        {
            await work(stats, _cts.Token);
            var mb = stats.Done / (verify ? 2.0 : 1.0) / 1048576;
            StatusText.Text = Loc.T("Hotovo: {0} položek, {1:0.#} MB za {2:0.0} s ({3:0} MB/s)", count, mb, clock.Elapsed.TotalSeconds, mb / Math.Max(clock.Elapsed.TotalSeconds, 0.001)) + (verify ? Loc.T(", ověřeno") : "") + ".";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = Loc.T("Zrušeno.");
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.T("Chyba: ") + ex.Message;
            _jobErrors.Add(verb + ": " + ex.Message);
        }
        finally
        {
            timer.Stop();
            ProgressBox.Visibility = Visibility.Collapsed;
            _busy = false;
            _cts = null;
            LeftPanel.Refresh();
            RightPanel.Refresh();
            if (_zone == Zone.Panels && !MenuPopup.IsOpen) focusBack.FocusList();
        }
    }

    private void MkDir_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { StatusText.Text = Loc.T("Při probíhající operaci nelze mazat ani vytvářet složky."); return; }
        if (_active.InArchive) { StatusText.Text = Loc.T("V archivu nelze měnit."); return; }
        var name = Prompt(Loc.T("Nová složka"), Loc.T("Název složky:"));
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            Directory.CreateDirectory(Path.Combine(_active.CurrentPath, name.Trim()));
            _active.Refresh();
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Chyba: ") + ex.Message; }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { StatusText.Text = Loc.T("Při probíhající operaci nelze mazat ani vytvářet složky."); return; }
        if (_active.InArchive) { StatusText.Text = Loc.T("V archivu nelze měnit."); return; }
        var items = _active.Selected;
        if (items.Count == 0) return;
        var recycle = FileOps.HasRecycleBin(_active.CurrentPath);
        var what = items.Count == 1 ? items[0].Name : Loc.T("{0} položek", items.Count);
        var where = recycle ? Loc.T("do koše") : Loc.T("NATRVALO (tento disk nemá koš)");
        if (Msg.Show(Loc.T("Smazat {0} {1}?", what, where), Loc.T("Potvrzení"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            FileOps.Delete(items, recycle);
            StatusText.Text = Loc.T("Smazáno.");
        }
        catch (Exception ex) { StatusText.Text = Loc.T("Chyba: ") + ex.Message; }
        _active.Refresh();
    }

    private string? Prompt(string title, string label, string initial = "") => PromptDialog.Ask(this, title, label, initial);
}
