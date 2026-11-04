using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace FastCopyManager;

/// <summary>Výpis sdílených složek serveru (\server) přes NetShareEnum, aby šlo zadat jen jméno serveru.</summary>
public static partial class NetShares
{
    [GeneratedRegex(@"^\\\\[^\\/]+\\?$")]
    private static partial Regex ServerRoot();

    public static bool IsServerRoot(string path) => ServerRoot().IsMatch(path);

    /// <summary>\server\sdileni -> \server, jinak null.</summary>
    public static string? ServerOfShareRoot(string path)
    {
        var m = Regex.Match(path.TrimEnd('\\'), @"^(\\\\[^\\/]+)\\[^\\/]+$");
        return m.Success ? m.Groups[1].Value : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo1
    {
        public string Name;
        public uint Type;
        public string Remark;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, int level, out IntPtr buffer, int maxLength, out int entries, out int total, ref int resume);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    /// <summary>Diskové sdílené složky serveru bez skrytých (název končí $).</summary>
    public static List<string> List(string server)
    {
        var resume = 0;
        var code = NetShareEnum(server.TrimEnd('\\'), 1, out var buffer, -1, out var count, out _, ref resume);
        if (code != 0) throw new IOException(new Win32Exception(code).Message + ": " + server);
        try
        {
            var result = new List<string>();
            var size = Marshal.SizeOf<ShareInfo1>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<ShareInfo1>(buffer + i * size);
                if ((info.Type & 0xFF) == 0 && !info.Name.EndsWith('$')) result.Add(info.Name);
            }
            return result;
        }
        finally { NetApiBufferFree(buffer); }
    }
}
