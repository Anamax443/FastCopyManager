using System.IO;

namespace FastCopyManager;

/// <summary>
/// Skryté soubory a složky: ve výchozím stavu se v panelech a stromu neukazují (stejně jako v Průzkumníku),
/// Ctrl+H je zobrazí. Jde jen o zobrazení; kopírování a mazání složky bere vše, co v ní je.
/// </summary>
public static class HiddenFiles
{
    public static volatile bool Show;

    public static bool IsVisible(FileAttributes attributes) => Show || (attributes & FileAttributes.Hidden) == 0;

    /// <summary>Je folder na cestě k path (nebo přímo path)? Strom musí ukázat i skrytou složku, ve které uživatel je.</summary>
    public static bool IsOnPath(string folder, string path) =>
        (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}
