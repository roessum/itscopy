using System.Reflection;

namespace ItsCopy;

// Genvej (.lnk) på skrivebordet via Windows' egen WScript.Shell
static class Shortcut
{
    public static string DesktopPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "itscopy.lnk");

    public static bool Exists => File.Exists(DesktopPath);

    public static void Create()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(Lang.T("common.no_exe"));
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell findes ikke.");
        var shell = Activator.CreateInstance(type)!;
        var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [DesktopPath])!;
        var lt = link.GetType();
        void Set(string name, object value) => lt.InvokeMember(name, BindingFlags.SetProperty, null, link, [value]);
        Set("TargetPath", exe);
        Set("WorkingDirectory", Path.GetDirectoryName(exe)!);
        Set("IconLocation", exe + ",0");
        Set("Description", Lang.T("login.se_og_hent_dine_filer_fra_itsl"));
        lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        RefreshIcons();
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    // Får Stifinder til at vise det nye ikon med det samme i stedet for et gammelt fra ikon-cachen
    static void RefreshIcons()
    {
        try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    public static void Delete()
    {
        if (Exists) File.Delete(DesktopPath);
    }
}
