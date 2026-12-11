using Microsoft.Win32;

namespace ProxyDelete;

public static class ContextMenuRegistrar
{
    public const string VerbKeyPath = @"AllFilesystemObjects\shell\ProxyDelete";

    public static void Install(RegistryKey classesRoot, string exePath)
    {
        using var verb = classesRoot.CreateSubKey(VerbKeyPath);
        verb.SetValue("", "代理刪除");
        verb.SetValue("Icon", $"\"{exePath}\",0");
        verb.SetValue("MultiSelectModel", "Player");
        using var cmd = verb.CreateSubKey("command");
        cmd.SetValue("", $"\"{exePath}\" \"%1\"");
    }

    public static void Uninstall(RegistryKey classesRoot)
        => classesRoot.DeleteSubKeyTree(VerbKeyPath, throwOnMissingSubKey: false);
}
