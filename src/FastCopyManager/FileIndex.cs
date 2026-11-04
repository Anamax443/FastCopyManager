using System.IO;
using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace FastCopyManager;

/// <summary>Jeden nalezený soubor nebo složka.</summary>
public sealed record FoundItem(string Name, string Dir, bool IsDir, long Size, DateTime Modified)
{
    public string FullPath => Path.Combine(Dir, Name);
    public string Display => (IsDir ? "[" + Name + "]" : Name) + "   " + Dir;
}

/// <summary>
/// Dotaz na názvy: slova oddělená mezerou, všechna musí sedět. Slovo je buď část názvu (faktura),
/// přípona (.pdf, .tar.gz), nebo maska s * a ? (inv*2024.xml, *.log).
/// </summary>
public sealed class NameQuery
{
    private delegate bool NameTest(ReadOnlySpan<char> name);
    private readonly List<NameTest> _tests = new();

    public NameQuery(string text)
    {
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                var regex = new Regex("^" + Regex.Escape(token).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
                _tests.Add(name => regex.IsMatch(name));
            }
            else if (token.Length > 1 && token[0] == '.')
                _tests.Add(name => name.EndsWith(token, StringComparison.OrdinalIgnoreCase));
            else
                _tests.Add(name => name.Contains(token, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool IsEmpty => _tests.Count == 0;

    public bool Match(ReadOnlySpan<char> name)
    {
        foreach (var test in _tests)
            if (!test(name)) return false;
        return true;
    }
}

/// <summary>
/// Index názvů souborů lokálních disků, který se staví na pozadí hned po spuštění. Hledání v něm je okamžité,
/// disky mimo index (flashka, síť) se prohledávají za běhu (LiveSearch). Index žije jen v paměti.
/// </summary>
public static class FileIndex
{
    /// <summary>Položka indexu: název je v NamePool (offset a délka), aby index na milionech souborů nezabral stovky MB.</summary>
    private struct Entry
    {
        public int Off;
        public int Dir;
        public int LenAndDir;   // délka názvu << 1, nejnižší bit = je to složka
    }

    private const int PageBits = 20, PageSize = 1 << PageBits;

    /// <summary>Pole, do kterého jedno vlákno přidává a jiná vlákna čtou bez zámku (čtenář vezme nejdřív Count, potom Items).</summary>
    private sealed class Growing<T>
    {
        public T[] Items = new T[1024];
        public int Count;

        public void Add(T value)
        {
            if (Count == Items.Length)
            {
                var bigger = new T[Items.Length + Items.Length / 2];
                Array.Copy(Items, bigger, Count);
                Volatile.Write(ref Items, bigger);
            }
            Items[Count] = value;
            Volatile.Write(ref Count, Count + 1);
        }
    }

    private sealed class RootIndex
    {
        public required string Root { get; init; }
        public Growing<char[]> Pages = new();
        private int _pos = PageSize;
        public Growing<Entry> Entries = new();
        public Growing<string> Dirs = new();
        public volatile bool Done;
        public volatile string? Error;

        /// <summary>Uloží název do stránek znaků (jedno zapisující vlákno) a vrátí jeho offset.</summary>
        public int AddName(ReadOnlySpan<char> name)
        {
            if (_pos + name.Length > PageSize)
            {
                Pages.Add(new char[PageSize]);
                _pos = 0;
            }
            var page = Pages.Count - 1;
            name.CopyTo(Pages.Items[page].AsSpan(_pos));
            var off = (page << PageBits) | _pos;
            _pos += name.Length;
            return off;
        }
    }

    private static readonly object Gate = new();
    private static List<RootIndex> _roots = new();
    private static int _generation;
    private static DateTime _startedAt;

    public static bool Started => _roots.Count > 0;
    public static bool Building => _roots.Any(r => !r.Done);
    public static long Count => _roots.Sum(r => (long)Volatile.Read(ref r.Entries.Count));
    public static TimeSpan Age => DateTime.UtcNow - _startedAt;

    /// <summary>Lokální pevné disky, které se indexují.</summary>
    public static IEnumerable<string> LocalRoots() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && Ready(d)).Select(d => d.Name);

    private static bool Ready(DriveInfo d)
    {
        try { return d.IsReady; }
        catch (IOException) { return false; }
    }

    public static bool IsIndexed(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is not null && _roots.Any(r => r.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Spustí (nebo znovu spustí) stavbu indexu; každý disk má vlastní vlákno s nízkou prioritou.</summary>
    public static void Start()
    {
        int generation;
        List<RootIndex> roots;
        lock (Gate)
        {
            generation = ++_generation;
            roots = LocalRoots().Select(r => new RootIndex { Root = r }).ToList();
            _roots = roots;
            _startedAt = DateTime.UtcNow;
        }
        foreach (var root in roots)
        {
            var thread = new Thread(() => Build(root, generation)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "index " + root.Root };
            thread.Start();
        }
    }

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,   // odkazy a junctiony by mohly tvořit smyčky
        ReturnSpecialDirectories = false,
    };

    private static void Build(RootIndex index, int generation)
    {
        try
        {
            string lastDir = "";
            var lastId = -1;
            var entries = new FileSystemEnumerable<Entry>(index.Root, (ref FileSystemEntry e) =>
            {
                if (lastId < 0 || !e.Directory.SequenceEqual(lastDir.AsSpan()))
                {
                    lastDir = e.Directory.ToString();
                    index.Dirs.Add(lastDir);
                    lastId = index.Dirs.Count - 1;
                }
                return new Entry { Off = index.AddName(e.FileName), Dir = lastId, LenAndDir = (e.FileName.Length << 1) | (e.IsDirectory ? 1 : 0) };
            }, Walk);

            foreach (var entry in entries)
            {
                if (generation != _generation) return;   // mezitím se začalo znovu
                index.Entries.Add(entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            index.Error = ex.Message;
        }
        finally
        {
            index.Done = true;
            // po dostavění uvolnit zbytky po zvětšování polí, jinak proces drží stovky MB navíc
            if (generation == _generation && _roots.All(r => r.Done))
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
        }
    }

    /// <summary>Stav pro řádek pod výsledky: počet položek a jestli stavba ještě běží.</summary>
    public static string StatusText()
    {
        var roots = _roots;
        if (roots.Count == 0) return Loc.T("Index: žádný lokální disk");
        var text = Loc.T("Index: {0:N0} položek", Count);
        return Building ? text + " (" + Loc.T("probíhá stavba") + ")" : text + " (" + Loc.T("hotovo") + ")";
    }

    /// <summary>Hledá v indexu. scopePrefix omezí výsledky na složku a její podsložky, null = všechny indexované disky.</summary>
    public static List<FoundItem> Search(NameQuery query, string? scopePrefix, int max, CancellationToken ct)
    {
        var found = new List<FoundItem>();
        if (query.IsEmpty) return found;
        var prefix = scopePrefix?.TrimEnd((char)92);
        foreach (var root in _roots)
        {
            if (prefix is not null && !prefix.StartsWith(root.Root.TrimEnd((char)92), StringComparison.OrdinalIgnoreCase)) continue;
            var count = Volatile.Read(ref root.Entries.Count);
            var items = Volatile.Read(ref root.Entries.Items);
            var dirs = Volatile.Read(ref root.Dirs.Items);
            var pages = Volatile.Read(ref root.Pages.Items);
            var inScope = new sbyte[dirs.Length];   // 0 = nezjištěno, 1 = ano, -1 = ne
            for (var i = 0; i < count; i++)
            {
                if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
                ref var entry = ref items[i];
                var name = pages[entry.Off >> PageBits].AsSpan(entry.Off & (PageSize - 1), entry.LenAndDir >> 1);
                if (!query.Match(name)) continue;
                if (prefix is not null)
                {
                    if (inScope[entry.Dir] == 0)
                    {
                        var dir = dirs[entry.Dir];
                        inScope[entry.Dir] = (sbyte)(dir.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                                                     dir.StartsWith(prefix + (char)92, StringComparison.OrdinalIgnoreCase) ? 1 : -1);
                    }
                    if (inScope[entry.Dir] < 0) continue;
                }
                found.Add(new FoundItem(name.ToString(), dirs[entry.Dir], (entry.LenAndDir & 1) != 0, 0, default));
                if (found.Count >= max) return found;
            }
        }
        return found;
    }

    /// <summary>Hledání za běhu pro místa mimo index (flashka, síť). Výsledky se předávají po dávkách.</summary>
    public static void LiveSearch(string path, NameQuery query, Action<List<FoundItem>> onBatch, int max, CancellationToken ct)
    {
        var enumerable = new FileSystemEnumerable<FoundItem>(path, (ref FileSystemEntry e) =>
            new FoundItem(e.FileName.ToString(), e.Directory.ToString(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.LocalDateTime), Walk)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => query.Match(e.FileName),
        };
        var batch = new List<FoundItem>();
        var total = 0;
        try
        {
            foreach (var item in enumerable)
            {
                ct.ThrowIfCancellationRequested();
                batch.Add(item);
                total++;
                if (batch.Count >= 50) { onBatch(batch); batch = new List<FoundItem>(); }
                if (total >= max) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (batch.Count > 0) onBatch(batch);
    }
}
