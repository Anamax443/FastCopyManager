using System.IO;
using FastCopyManager;

var failed = 0;
void Check(string why, bool ok)
{
    Console.WriteLine((ok ? "OK    " : "CHYBA ") + why);
    if (!ok) failed++;
}

// ---- skryté soubory ----
HiddenFiles.Show = false;
Check("běžný soubor je vidět", HiddenFiles.IsVisible(FileAttributes.Archive));
Check("zámek Wordu ~$ (Hidden, Archive) není vidět: pletl se s dokumentem", !HiddenFiles.IsVisible(FileAttributes.Hidden | FileAttributes.Archive));
Check("$RECYCLE.BIN (Hidden, System, Directory) není vidět", !HiddenFiles.IsVisible(FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory));
Check("samotný atribut System nestačí ke skrytí", HiddenFiles.IsVisible(FileAttributes.System));
HiddenFiles.Show = true;
Check("po Ctrl+H je skrytý soubor vidět", HiddenFiles.IsVisible(FileAttributes.Hidden));
HiddenFiles.Show = false;

Check("strom: skrytý předek cesty se musí ukázat", HiddenFiles.IsOnPath(@"C:\Users\a\AppData", @"C:\Users\a\AppData\Local"));
Check("strom: samotná cílová složka se musí ukázat", HiddenFiles.IsOnPath(@"C:\Users\a\AppData\", @"c:\users\a\appdata"));
Check("strom: jen podobný začátek názvu není předek", !HiddenFiles.IsOnPath(@"C:\Users\a\App", @"C:\Users\a\AppData"));

// ---- existující soubory v cíli (nad dočasnou složkou) ----
var root = Directory.CreateTempSubdirectory("fcmcheck").FullName;
try
{
    var src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
    var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
    foreach (var name in new[] { "starsi.txt", "novejsi.txt", "chybi.txt" }) File.WriteAllText(Path.Combine(src, name), "zdroj");
    foreach (var name in new[] { "starsi.txt", "novejsi.txt" }) File.WriteAllText(Path.Combine(dst, name), "cil");
    File.SetLastWriteTime(Path.Combine(dst, "starsi.txt"), DateTime.Now.AddDays(-1));
    File.SetLastWriteTime(Path.Combine(dst, "novejsi.txt"), DateTime.Now.AddDays(1));

    var items = new[] { "starsi.txt", "novejsi.txt", "chybi.txt" }
        .Select(n => new FileItem { Name = n, FullPath = Path.Combine(src, n) }).ToList();
    var asked = new List<string>();
    var options = new CopyOptions(true, false, false, c => { asked.Add(Path.GetFileName(c.Dst)); return c.SrcTime > c.DstTime; });
    await FileOps.CopyAsync(items, dst, options, new CopyStats(), CancellationToken.None);

    Check("dotaz jen na existující soubory", asked.Order().SequenceEqual(new[] { "novejsi.txt", "starsi.txt" }));
    Check("jen novější: starší cíl se přepíše", File.ReadAllText(Path.Combine(dst, "starsi.txt")) == "zdroj");
    Check("jen novější: novější cíl zůstane", File.ReadAllText(Path.Combine(dst, "novejsi.txt")) == "cil");
    Check("chybějící soubor se zkopíruje", File.ReadAllText(Path.Combine(dst, "chybi.txt")) == "zdroj");
}
finally { Directory.Delete(root, recursive: true); }

Console.WriteLine(failed == 0 ? "Vše prošlo." : $"Neprošlo: {failed}");
return failed == 0 ? 0 : 1;
