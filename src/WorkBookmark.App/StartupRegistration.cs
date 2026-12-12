using System.Diagnostics;
using Microsoft.Win32;

namespace WorkBookmark.App;

/// <summary>User-owned startup shortcut. Changes run in a short-lived STA helper.</summary>
public static class StartupRegistration
{
    private static readonly object HelperGate = new();
    private static Process? _activeHelper;
    private static bool _stopping;
    // Deliberately outside the MSI-owned Installer key: a user's choice survives upgrades and uninstall.
    internal const string PreferenceKey = @"Software\WorkBookmark\Preferences";
    public static string ShortcutPath => StartupShortcut.PathForUser;
    public static bool IsEnabled => File.Exists(ShortcutPath) && Environment.ProcessPath is string executable &&
        StartupShortcut.Inspect(ShortcutPath, executable) == StartupShortcut.LinkState.Owned;
    public static void SetEnabled(bool enabled)
    {
        string executable = Environment.ProcessPath ?? throw new IOException("실행파일 위치를 확인하지 못했습니다.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("--startup-worker");
        Process process;
        lock (HelperGate)
        {
            if (_stopping) throw new IOException("앱을 종료하는 중입니다.");
            process = Process.Start(start) ?? throw new IOException("시작프로그램 작업을 시작하지 못했습니다.");
            _activeHelper = process;
        }
        try
        {
            process.StandardInput.Write(enabled ? "1" : "0"); process.StandardInput.Close();
            if (!process.WaitForExit(5000)) throw new IOException("시작프로그램 변경 결과를 확인하지 못했습니다.");
            if (process.ExitCode != 0 || process.StandardOutput.ReadToEnd() != "OK") throw new IOException("시작프로그램을 변경하지 못했습니다. 기존 바로가기를 확인해 주세요.");
        }
        finally
        {
            lock (HelperGate)
            {
                if (ReferenceEquals(_activeHelper, process)) _activeHelper = null;
                try { if (!process.HasExited) process.Kill(entireProcessTree: false); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                process.Dispose();
            }
        }
    }
    public static void StopWorker()
    {
        lock (HelperGate)
        {
            _stopping = true;
            try { if (_activeHelper is { HasExited: false }) _activeHelper.Kill(entireProcessTree: false); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
    // Entered before the app mutex, on Program.Main's STA thread. Only a single 0/1 byte is accepted.
    public static int RunWorker()
    {
        try
        {
            int command = Console.In.Read();
            if (command is not ('0' or '1') || Console.In.Read() != -1) return 2;
            SetEnabledInWorker(command == '1');
            Console.Out.Write("OK"); return 0;
        }
        catch { return 1; }
    }
    private static void SetEnabledInWorker(bool enabled)
    {
        string executable = Environment.ProcessPath ?? throw new IOException("실행파일 위치를 확인하지 못했습니다.");
        if (executable.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(executable)) throw new IOException("로컬 폴더에 배포한 앱만 등록할 수 있습니다.");
        if (!StartupShortcut.Configure(ShortcutPath, executable, enabled) && enabled)
            throw new IOException("같은 이름의 다른 시작프로그램 바로가기가 있습니다.");
        SavePreference(enabled);
    }
    private static void SavePreference(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PreferenceKey, writable: true);
        key.SetValue("StartWithWindows", enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
