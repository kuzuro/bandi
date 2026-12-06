using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Bandi;

/// <summary>
/// 바탕화면 바로가기(bandi.lnk) 생성·삭제
/// </summary>
internal static class ShortcutManager
{
    /// <summary>바로가기 속성의 '관리자 권한으로 실행' 플래그</summary>
    private const uint SLDF_RUNAS_USER = 0x00002000;

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "bandi.lnk");

    public static bool DesktopShortcutExists() => File.Exists(DesktopShortcutPath);

    /// <summary>
    /// 바탕화면에 바로가기를 만든다. 이미 있으면 대상 경로를 새로 덮어쓴다.
    /// bandi는 관리자 권한이 필요하므로 바로가기에 '관리자 권한으로 실행'을 켜 둔다.
    /// </summary>
    public static bool CreateDesktopShortcut(string exePath, out string? errorMessage)
    {
        errorMessage = null;
        object? link = null;
        try
        {
            link = new ShellLink();
            var shellLink = (IShellLinkW)link;
            shellLink.SetPath(exePath);
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
            shellLink.SetIconLocation(exePath, 0);
            shellLink.SetDescription("bandi - 마우스 커서 강조 도구");

            var dataList = (IShellLinkDataList)link;
            dataList.GetFlags(out uint flags);
            dataList.SetFlags(flags | SLDF_RUNAS_USER);

            ((IPersistFile)link).Save(DesktopShortcutPath, true);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
        }
    }

    public static bool DeleteDesktopShortcut(out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            File.Delete(DesktopShortcutPath);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr pDataBlock);
        void CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);
        void RemoveDataBlock(uint dwSig);
        void GetFlags(out uint pdwFlags);
        void SetFlags(uint dwFlags);
    }
}
