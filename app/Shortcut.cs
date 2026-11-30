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
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Kan ikke finde programfilen.");
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell findes ikke.");
        var shell = Activator.CreateInstance(type)!;
        var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [DesktopPath])!;
        var lt = link.GetType();
        void Set(string name, object value) => lt.InvokeMember(name, BindingFlags.SetProperty, null, link, [value]);
        Set("TargetPath", exe);
        Set("WorkingDirectory", Path.GetDirectoryName(exe)!);
        Set("IconLocation", exe + ",0");
        Set("Description", "Se og hent dine filer fra itslearning");
        lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    public static void Delete()
    {
        if (Exists) File.Delete(DesktopPath);
    }
}
