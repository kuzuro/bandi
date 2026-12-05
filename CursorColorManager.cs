using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Bandi;

/// <summary>
/// 시스템 커서의 밝은 채우기 부분을 지정한 색으로 바꾼다.
/// SetSystemCursor로 교체한 커서는 레지스트리에 기록되지 않으므로, 커서를 다시 불러오거나(SPI_SETCURSORS)
/// 다시 로그온하면 원래 커서로 돌아간다. 따라서 bandi가 비정상 종료되어도 영구히 남지 않는다.
/// </summary>
internal static class CursorColorManager
{
    private const string CursorsRegistryPath = @"Control Panel\Cursors";

    /// <summary>흰색은 "색상 변경 안 함"(Windows 기본 커서)을 뜻한다.</summary>
    public static readonly Color NoTint = Color.White;

    private static readonly object Gate = new();
    private static bool _applied;
    private static bool _shutdown;

    /// <summary>
    /// 색을 바꿀 커서 (레지스트리 값 이름, OCR_* 식별자).
    /// 대기(Wait)·백그라운드 작업(AppStarting)은 기본 구성표가 애니메이션(.ani)이라
    /// 첫 프레임만 칠하면 애니메이션이 멈추므로 제외한다.
    /// </summary>
    private static readonly (string RegistryName, uint Id)[] TargetCursors =
    [
        ("Arrow", 32512),
        ("IBeam", 32513),
        ("Crosshair", 32515),
        ("UpArrow", 32516),
        ("SizeNWSE", 32642),
        ("SizeNESW", 32643),
        ("SizeWE", 32644),
        ("SizeNS", 32645),
        ("SizeAll", 32646),
        ("No", 32648),
        ("Hand", 32649),
        ("Help", 32651)
    ];

    public static bool IsTint(Color color) => color.ToArgb() != NoTint.ToArgb();

    /// <summary>
    /// 커서 색을 적용한다. 흰색이면 원래 커서로 되돌리기만 한다.
    /// 커서 크기를 바꾸면 Windows가 커서를 다시 불러와 색이 풀리므로, 크기 변경 후에도 다시 호출해야 한다.
    /// 백그라운드 스레드에서 호출해도 된다.
    /// </summary>
    /// <param name="cursorBaseSize">설정의 시스템 커서 크기(100% 배율 기준 px)</param>
    public static void Apply(Color fill, int cursorBaseSize)
    {
        lock (Gate)
        {
            // 종료 정리 이후 백그라운드 작업이 늦게 실행되어 색이 남는 것을 방지
            if (_shutdown) return;

            // 이미 칠한 커서를 원본으로 착각해 다시 칠하지 않도록 항상 원래 커서로 되돌린 뒤 시작
            ReloadSystemCursors();
            if (!IsTint(fill)) return;

            int size = GetPixelSize(cursorBaseSize);
            foreach ((string name, uint id) in TargetCursors)
            {
                IntPtr tinted = CreateTintedCursor(name, id, size, fill);
                if (tinted == IntPtr.Zero) continue;

                // 성공 시 시스템이 핸들을 소유하므로 해제하지 않는다
                if (NativeMethods.SetSystemCursor(tinted, id))
                {
                    _applied = true;
                }
                else
                {
                    NativeMethods.DestroyCursor(tinted);
                }
            }
        }
    }

    /// <summary>
    /// 종료 시 호출. bandi가 바꾼 커서를 원래대로 되돌리고, 이후 늦게 도착한 Apply 호출은 무시한다.
    /// </summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            _shutdown = true;
            if (_applied)
            {
                ReloadSystemCursors();
            }
        }
    }

    private static void ReloadSystemCursors()
    {
        // 레지스트리에 기록된 사용자 커서 구성표를 다시 불러온다. 설정 파일은 건드리지 않으므로 알림 전파 불필요
        NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETCURSORS, 0, IntPtr.Zero, 0);
        _applied = false;
    }

    /// <summary>
    /// 화면 배율을 반영한 실제 커서 픽셀 크기. Windows는 커서 크기 설정에 화면 배율을 곱해 표시한다.
    /// </summary>
    private static int GetPixelSize(int cursorBaseSize)
    {
        int baseSize = Math.Clamp(cursorBaseSize, CursorSizeManager.MinSize, CursorSizeManager.MaxSize);
        uint dpi = NativeMethods.GetDpiForSystem();
        return dpi > 0 ? (int)Math.Round(baseSize * dpi / 96.0) : baseSize;
    }

    /// <summary>
    /// 현재 사용자 구성표의 커서를 불러와 밝은 부분을 지정 색으로 칠한 새 커서를 만든다. 실패하면 IntPtr.Zero.
    /// </summary>
    private static IntPtr CreateTintedCursor(string registryName, uint id, int size, Color fill)
    {
        IntPtr source = LoadSourceCursor(registryName, id, size);
        if (source == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            if (!NativeMethods.GetIconInfo(source, out NativeMethods.ICONINFO info)) return IntPtr.Zero;

            try
            {
                int width;
                int height;
                int[]? pixels;

                if (info.hbmColor != IntPtr.Zero)
                {
                    if (NativeMethods.GetObject(info.hbmColor, Marshal.SizeOf<NativeMethods.BITMAP>(), out NativeMethods.BITMAP bm) == 0)
                    {
                        return IntPtr.Zero;
                    }

                    width = bm.bmWidth;
                    height = bm.bmHeight;
                    pixels = ReadPixels(info.hbmColor, width, height);
                    if (pixels is null) return IntPtr.Zero;

                    // 알파 채널이 없는 옛 형식 커서는 마스크에서 투명 영역을 가져온다
                    if (!Array.Exists(pixels, p => (p >>> 24) != 0))
                    {
                        int[]? mask = ReadPixels(info.hbmMask, width, height);
                        if (mask is null) return IntPtr.Zero;

                        for (int i = 0; i < pixels.Length; i++)
                        {
                            bool transparent = (mask[i] & 0x00FFFFFF) != 0;
                            pixels[i] = transparent ? 0 : (pixels[i] & 0x00FFFFFF) | unchecked((int)0xFF000000);
                        }
                    }
                }
                else
                {
                    // 흑백 커서(Windows 기본 텍스트 I빔, 십자선 등): 마스크 위쪽 절반이 AND, 아래쪽 절반이 XOR
                    if (NativeMethods.GetObject(info.hbmMask, Marshal.SizeOf<NativeMethods.BITMAP>(), out NativeMethods.BITMAP bm) == 0)
                    {
                        return IntPtr.Zero;
                    }

                    width = bm.bmWidth;
                    height = bm.bmHeight / 2;
                    int[]? andXor = ReadPixels(info.hbmMask, width, height * 2);
                    if (andXor is null) return IntPtr.Zero;

                    pixels = ConvertMonochrome(andXor, width, height);
                }

                Tint(pixels, fill);

                IntPtr newColor = CreateBitmap32(pixels, width, height);
                if (newColor == IntPtr.Zero) return IntPtr.Zero;
                IntPtr newMask = CreateMaskFromAlpha(pixels, width, height);
                if (newMask == IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(newColor);
                    return IntPtr.Zero;
                }

                try
                {
                    var newInfo = new NativeMethods.ICONINFO
                    {
                        fIcon = false,
                        xHotspot = info.xHotspot,
                        yHotspot = info.yHotspot,
                        hbmMask = newMask,
                        hbmColor = newColor
                    };
                    // CreateIconIndirect는 비트맵을 복사하므로 만든 비트맵은 바로 해제해도 된다
                    return NativeMethods.CreateIconIndirect(ref newInfo);
                }
                finally
                {
                    NativeMethods.DeleteObject(newColor);
                    NativeMethods.DeleteObject(newMask);
                }
            }
            finally
            {
                NativeMethods.DeleteObject(info.hbmMask);
                if (info.hbmColor != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(info.hbmColor);
                }
            }
        }
        finally
        {
            NativeMethods.DestroyCursor(source);
        }
    }

    /// <summary>
    /// 사용자 구성표(레지스트리)의 커서 파일을 지정 크기로 불러온다. 값이 비어 있으면 Windows 기본 커서를 쓴다.
    /// </summary>
    private static IntPtr LoadSourceCursor(string registryName, uint id, int size)
    {
        string? path = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(CursorsRegistryPath, writable: false);
            path = key?.GetValue(registryName) as string;
        }
        catch
        {
            // 조회 실패 시 Windows 기본 커서 사용
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            path = Environment.ExpandEnvironmentVariables(path);

            // 애니메이션 커서는 첫 프레임만 칠하면 애니메이션이 멈추므로 원래대로 둔다
            if (path.EndsWith(".ani", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;

            if (File.Exists(path))
            {
                IntPtr fromFile = NativeMethods.LoadImage(
                    IntPtr.Zero, path, NativeMethods.IMAGE_CURSOR, size, size, NativeMethods.LR_LOADFROMFILE);
                if (fromFile != IntPtr.Zero) return fromFile;
            }
        }

        // 레지스트리 값이 빈 커서(기본 구성표의 텍스트 I빔, 십자선 등)는 Windows 내장 커서.
        // 내장 커서는 공유 모드로만 불러올 수 있으므로 공유 핸들을 원하는 크기로 복사해 쓴다 (공유 핸들은 해제 금지)
        IntPtr shared = NativeMethods.LoadImage(
            IntPtr.Zero, new IntPtr(id), NativeMethods.IMAGE_CURSOR, 0, 0, NativeMethods.LR_SHARED);
        if (shared == IntPtr.Zero) return IntPtr.Zero;

        IntPtr copy = NativeMethods.CopyImage(shared, NativeMethods.IMAGE_CURSOR, size, size, NativeMethods.LR_COPYFROMRESOURCE);
        return copy != IntPtr.Zero
            ? copy
            : NativeMethods.CopyImage(shared, NativeMethods.IMAGE_CURSOR, size, size, 0);
    }

    /// <summary>
    /// 흑백 커서를 32bpp 알파 이미지로 바꾼다. 화면 색을 반전하던 부분은 칠할 채우기(흰색)로 바꾸고,
    /// 밝은 색으로 칠해도 흰 배경에서 보이도록 바깥에 1px 검은 테두리를 두른다.
    /// </summary>
    private static int[] ConvertMonochrome(int[] andXor, int width, int height)
    {
        const int Opaque = unchecked((int)0xFF000000);
        const int White = unchecked((int)0xFFFFFFFF);

        var pixels = new int[width * height];
        var fillArea = new bool[width * height];
        int xorOffset = width * height;

        for (int i = 0; i < pixels.Length; i++)
        {
            bool and = (andXor[i] & 0x00FFFFFF) != 0;
            bool xor = (andXor[xorOffset + i] & 0x00FFFFFF) != 0;

            if (!and)
            {
                // AND 0: 검은색(XOR 0) 또는 흰색(XOR 1) 불투명
                pixels[i] = xor ? White : Opaque;
                fillArea[i] = xor;
            }
            else if (xor)
            {
                // AND 1 + XOR 1: 화면 반전 → 채우기로 칠함
                pixels[i] = White;
                fillArea[i] = true;
            }
            // AND 1 + XOR 0: 투명 (0 그대로)
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (pixels[i] != 0) continue;

                bool nearFill = false;
                for (int dy = -1; dy <= 1 && !nearFill; dy++)
                {
                    for (int dx = -1; dx <= 1 && !nearFill; dx++)
                    {
                        int nx = x + dx;
                        int ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                        nearFill = fillArea[ny * width + nx];
                    }
                }

                if (nearFill)
                {
                    pixels[i] = unchecked((int)0xC8000000); // 반투명 검은 테두리
                }
            }
        }

        return pixels;
    }

    /// <summary>
    /// 밝기에 비례해 지정 색을 곱한다. 흰 채우기는 지정 색, 검은 테두리는 검은색 그대로,
    /// 그 사이 부드러운 경계는 어두운 지정 색이 된다. 알파는 유지한다.
    /// </summary>
    private static void Tint(int[] pixels, Color fill)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            int p = pixels[i];
            int a = (p >>> 24) & 0xFF;
            if (a == 0) continue;

            int r = (p >> 16) & 0xFF;
            int g = (p >> 8) & 0xFF;
            int b = p & 0xFF;

            // 원래 색이 있는 부분(사용 불가 커서의 빨간 고리 등)은 의미가 있으므로 그대로 둔다
            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 48) continue;

            int lum = (r * 299 + g * 587 + b * 114) / 1000;

            int nr = fill.R * lum / 255;
            int ng = fill.G * lum / 255;
            int nb = fill.B * lum / 255;
            pixels[i] = (a << 24) | (nr << 16) | (ng << 8) | nb;
        }
    }

    private static NativeMethods.BITMAPINFO CreateBitmapInfo(int width, int height) => new()
    {
        bmiHeader = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // 위에서 아래 순서
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        }
    };

    /// <summary>
    /// 비트맵을 32bpp BGRA 픽셀 배열로 읽는다.
    /// </summary>
    private static int[]? ReadPixels(IntPtr hBitmap, int width, int height)
    {
        var pixels = new int[width * height];
        NativeMethods.BITMAPINFO bi = CreateBitmapInfo(width, height);

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            int lines = NativeMethods.GetDIBits(
                screenDc, hBitmap, 0, (uint)height, pixels, ref bi, NativeMethods.DIB_RGB_COLORS);
            return lines == height ? pixels : null;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// 알파 0인 곳만 투명(1)으로 표시한 흑백 AND 마스크. 알파를 지원하지 않는 경로(원격 데스크톱 등)용.
    /// </summary>
    private static IntPtr CreateMaskFromAlpha(int[] pixels, int width, int height)
    {
        int stride = (width + 15) / 16 * 2; // 흑백 비트맵 행은 WORD 단위 정렬
        var bits = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if ((pixels[y * width + x] >>> 24) == 0)
                {
                    bits[y * stride + x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        return NativeMethods.CreateBitmap(width, height, 1, 1, bits);
    }

    private static IntPtr CreateBitmap32(int[] pixels, int width, int height)
    {
        NativeMethods.BITMAPINFO bi = CreateBitmapInfo(width, height);
        IntPtr hBitmap = NativeMethods.CreateDIBSection(
            IntPtr.Zero, ref bi, NativeMethods.DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero) return IntPtr.Zero;
        if (bits == IntPtr.Zero)
        {
            NativeMethods.DeleteObject(hBitmap);
            return IntPtr.Zero;
        }

        Marshal.Copy(pixels, 0, bits, pixels.Length);
        return hBitmap;
    }
}
