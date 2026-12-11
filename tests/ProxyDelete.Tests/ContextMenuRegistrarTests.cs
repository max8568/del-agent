using Microsoft.Win32;

namespace ProxyDelete.Tests;

public sealed class ContextMenuRegistrarTests : IDisposable
{
    private readonly string _rootPath = @"Software\ProxyDeleteTests\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey root;

    public ContextMenuRegistrarTests() => root = Registry.CurrentUser.CreateSubKey(_rootPath);

    public void Dispose()
    {
        root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
    }

    [Fact]
    public void Install_WritesVerb()
    {
        ContextMenuRegistrar.Install(root, @"C:\x y\ProxyDelete.exe");
        using var verb = root.OpenSubKey(ContextMenuRegistrar.VerbKeyPath)!;
        Assert.Equal("代理刪除", verb.GetValue(""));
        Assert.Equal("\"C:\\x y\\ProxyDelete.exe\",0", verb.GetValue("Icon"));
        Assert.Equal("Player", verb.GetValue("MultiSelectModel"));
        using var cmd = verb.OpenSubKey("command")!;
        Assert.Equal("\"C:\\x y\\ProxyDelete.exe\" \"%1\"", cmd.GetValue(""));
    }

    [Fact]
    public void Uninstall_RemovesVerb_AndIsSafeTwice()
    {
        ContextMenuRegistrar.Install(root, @"C:\p.exe");
        ContextMenuRegistrar.Uninstall(root);
        ContextMenuRegistrar.Uninstall(root);
        Assert.Null(root.OpenSubKey(ContextMenuRegistrar.VerbKeyPath));
    }
}
