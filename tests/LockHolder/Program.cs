// Test helper: holds a file or folder so ProxyDelete has something to find.
//   hold <path> [--deny-terminate] open file with FileShare.None; with the flag, forbid
//                                  TerminateProcess for everyone and exit when stdin closes
//   cwd <dir>                      set working directory to dir
//   window <path> [--ignore-close] hold file and show a window
// Prints READY when set up, then waits until killed (or its window closes).
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        switch (args)
        {
            case ["hold", var path, ..]:
            {
                using var s = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                if (args.Contains("--deny-terminate"))
                {
                    DenyTerminate();
                    Ready();
                    Console.In.ReadToEnd();   // the test closes stdin to let us go
                    return 0;
                }
                Ready();
                Thread.Sleep(Timeout.Infinite);
                return 0;
            }
            case ["cwd", var dir]:
                Directory.SetCurrentDirectory(dir);
                Ready();
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case ["window", var path, ..]:
            {
                bool ignoreClose = args.Contains("--ignore-close");
                using var s = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var form = new Form { Text = "LockHolder", Width = 300, Height = 100 };
                form.FormClosing += (_, e) => { if (ignoreClose) e.Cancel = true; };
                form.Shown += (_, _) => Ready();
                Application.Run(form);
                return 0;
            }
            default:
                Console.Error.WriteLine("usage: hold <path> | cwd <dir> | window <path> [--ignore-close]");
                return 2;
        }
    }

    // Everyone may only SYNCHRONIZE and query limited information: no PROCESS_TERMINATE.
    static void DenyTerminate()
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("D:(A;;0x101000;;;WD)", 1, out var sd, IntPtr.Zero)
            || !GetSecurityDescriptorDacl(sd, out _, out var dacl, out _)
            || SetSecurityInfo(GetCurrentProcess(), 6 /* SE_KERNEL_OBJECT */, 4 /* DACL_SECURITY_INFORMATION */,
                   IntPtr.Zero, IntPtr.Zero, dacl, IntPtr.Zero) != 0)
            throw new InvalidOperationException("could not restrict own process DACL");
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int revision, out IntPtr sd, IntPtr size);
    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetSecurityDescriptorDacl(IntPtr sd, out bool present, out IntPtr dacl, out bool defaulted);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    static extern int SetSecurityInfo(IntPtr handle, int type, int info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    static void Ready()
    {
        Console.Out.WriteLine("READY");
        Console.Out.Flush();
    }
}
