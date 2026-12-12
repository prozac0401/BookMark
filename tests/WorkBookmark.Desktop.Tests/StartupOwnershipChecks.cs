using System.Reflection;
using System.Text;
using WorkBookmark.App;

namespace WorkBookmark.Desktop.Tests;

internal static class StartupOwnershipChecks
{
    private static readonly Type Shortcut = typeof(StartupRegistration).Assembly.GetType("WorkBookmark.App.StartupShortcut", true)!;
    private const BindingFlags StaticInternal = BindingFlags.Static | BindingFlags.NonPublic;
    internal static byte[] CreateShortcut(string target) =>
        (byte[])Shortcut.GetMethod("CreateShortcut", StaticInternal)!.Invoke(null, [target])!;

    internal static void Run(Action<bool, string> assert)
    {
        var directory = Directory.CreateTempSubdirectory("WorkBookmark-Startup-");
        try
        {
            string path = Path.Combine(directory.FullName, "WorkBookmark.lnk");
            string target = Path.Combine(directory.FullName, "WorkBookmark.exe");
            string other = Path.Combine(directory.FullName, "다른 설치", "WorkBookmark.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllBytes(target, [0]); File.WriteAllBytes(other, [0]);
            bool Configure(bool enable) => (bool)Shortcut.GetMethod("Configure", StaticInternal)!.Invoke(null, [path, target, enable])!;
            assert(Configure(false) && !File.Exists(path), "opting out with no shortcut leaves startup empty");
            assert(Configure(true) && File.Exists(path), "enabled install creates the shortcut");
            byte[] owned = File.ReadAllBytes(path);
            assert(Configure(true) && owned.SequenceEqual(File.ReadAllBytes(path)), "repair preserves an existing owned shortcut");
            assert(Configure(false) && !File.Exists(path), "removal deletes an owned shortcut");
            void Preserves(byte[] fixture, string description)
            {
                File.WriteAllBytes(path, fixture);
                assert(!Configure(true) && fixture.SequenceEqual(File.ReadAllBytes(path)), "install preserves " + description);
                assert(!Configure(false) && fixture.SequenceEqual(File.ReadAllBytes(path)), "uninstall preserves " + description);
            }
            Preserves(CreateShortcut(other), "a marked shortcut pointing at a different install");
            Preserves(Encoding.Unicode.GetBytes("padding padding WorkBookmark per-user startup shortcut v1"), "foreign bytes containing the marker");
            // Same executable and same name, but not the application's description.
            byte[] personal = (byte[])owned.Clone();
            var marker = Encoding.Unicode.GetBytes("WorkBookmark per-user startup shortcut v1");
            int offset = personal.AsSpan().IndexOf(marker);
            personal[offset] = (byte)'X';
            Preserves(personal, "a user-created shortcut targeting this executable");
            File.Delete(path);
            assert(Configure(true), "application can re-enable a shortcut after opt-out");
            File.Delete(target);
            assert(Configure(false) && !File.Exists(path), "owned cleanup works after the executable is uninstalled");
        }
        finally { directory.Delete(recursive: true); }
    }
}
