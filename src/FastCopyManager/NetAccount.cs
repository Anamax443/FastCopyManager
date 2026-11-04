using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace FastCopyManager;

/// <summary>Účet, pod kterým program běží, a připojení k síťovým cestám pod jiným účtem.</summary>
internal static partial class NetAccount
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NetResource resource, string? password, string? user, int flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);

    [GeneratedRegex(@"^\\\\([^\\/]+)(?:\\([^\\/]+))?")]
    private static partial Regex Unc();

    private const int AlreadyConnectedAsOther = 1219;

    /// <summary>Server -> uživatel, pod kterým jsme se k němu v tomto běhu programu připojili jinak než vlastním účtem.</summary>
    private static readonly Dictionary<string, string> Connections = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Účet Windows, pod kterým program běží (a zda s právy správce).</summary>
    public static string Current()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        return identity.Name + (admin ? " (admin)" : "");
    }

    /// <summary>Krátký text do lišty: vlastní účet a počet připojení pod jiným účtem.</summary>
    public static string Summary()
    {
        var text = Current();
        return Connections.Count == 0 ? text : text + " +" + Connections.Count;
    }

    /// <summary>Podrobnost pro bublinu: vlastní účet a všechna připojení pod jinými účty.</summary>
    public static string Detail() =>
        Loc.T("Program běží pod účtem: {0}", Current()) +
        string.Concat(Connections.Select(c => Environment.NewLine + c.Key + " -> " + c.Value));

    /// <summary>Kořen, ke kterému se připojuje (\\server\sdílení; u samotného serveru jeho \\server\IPC$), nebo null.</summary>
    public static string? RemoteOf(string path)
    {
        var m = Unc().Match(path.Trim());
        if (!m.Success) return null;
        return @"\\" + m.Groups[1].Value + @"\" + (m.Groups[2].Success ? m.Groups[2].Value : "IPC$");
    }

    /// <summary>Spustí další kopii programu pod jiným účtem; panely se nastaví na dané cesty. Vrací chybu, nebo null.</summary>
    public static string? RestartAs(string user, string password, string left, string right)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return Loc.T("Nelze zjistit cestu k programu.");
            var psi = new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                LoadUserProfile = true,
                WorkingDirectory = Environment.SystemDirectory,   // složka programu nemusí být pro jiný účet přístupná
                UserName = user,
            };
            var slash = user.IndexOf('\\');
            if (slash > 0) { psi.Domain = user[..slash]; psi.UserName = user[(slash + 1)..]; }
            var secure = new System.Security.SecureString();
            foreach (var c in password) secure.AppendChar(c);
            psi.Password = secure;
            psi.ArgumentList.Add("--left");
            psi.ArgumentList.Add(left);
            psi.ArgumentList.Add("--right");
            psi.ArgumentList.Add(right);
            System.Diagnostics.Process.Start(psi);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Připojí síťovou cestu pod zadaným účtem. Vrací chybu, nebo null. Obsah panelů se nemění.</summary>
    public static string? Connect(string path, string user, string password)
    {
        var remote = RemoteOf(path);
        if (remote is null) return Loc.T("Zadej síťovou cestu \\\\server nebo \\\\server\\sdílení.");
        var server = Unc().Match(path.Trim()).Groups[1].Value;

        var resource = new NetResource { Type = 1, RemoteName = remote };   // 1 = diskový prostředek, bez písmene disku
        var code = WNetAddConnection2(ref resource, password, user, 0);
        if (code == AlreadyConnectedAsOther)
        {
            // Windows dovolí k serveru jen jednu sadu přihlašovacích údajů: nejdřív zrušíme dosavadní spojení s ním
            WNetCancelConnection2(remote, 0, true);
            WNetCancelConnection2(@"\\" + server + @"\IPC$", 0, true);
            code = WNetAddConnection2(ref resource, password, user, 0);
        }
        if (code != 0) return new Win32Exception(code).Message + (code == AlreadyConnectedAsOther ? " " + Loc.T("(k serveru je už připojeno pod jiným účtem; zavři otevřené soubory na něm)") : "");

        Connections[server] = user;
        return null;
    }
}
