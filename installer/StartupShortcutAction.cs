using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using WorkBookmark.App;

// Binary-table executable. It reads only the current user's Startup folder and never changes the preference.
internal static class StartupShortcutAction
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3 || (args[0] != "guard" && args[0] != "enable" && args[0] != "disable") ||
            !Path.IsPathRooted(args[1]) || !String.Equals(Path.GetFileName(args[1]), "WorkBookmark.exe", StringComparison.OrdinalIgnoreCase) ||
            !Int32.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uiLevel)) return 1;
        try
        {
            string path = StartupShortcut.PathForUser;
            if (args[0] == "guard")
            {
                // The older cached MSI deletes by filename. Keep its uninstall from starting if ownership is uncertain.
                if (StartupShortcut.Inspect(path, args[1]) == StartupShortcut.LinkState.Foreign)
                    throw new IOException("다른 바로가기와 이름이 겹칩니다.");
            }
            else
            {
                // A foreign link prevents this install from using the name, but does not prevent install/removal.
                StartupShortcut.Configure(path, args[1], args[0] == "enable");
            }
            return 0;
        }
        catch
        {
            if (args[0] == "guard" && uiLevel >= 4)
                MessageBoxW(IntPtr.Zero, "이전 설치 관리자가 시작프로그램의 WorkBookmark.lnk를 삭제할 수 있어 업데이트를 중단했습니다. shell:startup에서 같은 이름의 바로가기를 다른 이름으로 바꾼 뒤 다시 시도해 주세요.", "업무 책갈피 업데이트", 0x10);
            return 1;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
