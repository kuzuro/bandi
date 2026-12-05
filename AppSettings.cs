using System.Text.Json;

namespace Bandi;

/// <summary>
/// 사용자 설정 저장 및 로드 관리
/// </summary>
internal sealed class AppSettings
{
    private static readonly string SettingsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "bandi");

    private static readonly string SettingsFile = Path.Combine(SettingsDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>강조 효과 사용 여부</summary>
    public bool HighlightEnabled { get; set; } = true;

    /// <summary>클릭 파동 효과 사용 여부</summary>
    public bool ClickEffectEnabled { get; set; } = true;

    /// <summary>전역 단축키 사용 여부</summary>
    public bool HotkeysEnabled { get; set; } = true;

    /// <summary>화면 캡처에서 강조 효과 제외 여부</summary>
    public bool ExcludeFromCapture { get; set; } = true;

    /// <summary>강조 원 반지름(픽셀)</summary>
    public int HighlightRadius { get; set; } = 36;

    /// <summary>강조 투명도(10~220)</summary>
    public int HighlightAlpha { get; set; } = 110;

    /// <summary>강조 색상(기본: 노란색)</summary>
    public int HighlightColorArgb { get; set; } = Color.FromArgb(255, 255, 215, 40).ToArgb();

    /// <summary>좌클릭 파동 색상(기본: 주황색)</summary>
    public int LeftClickColorArgb { get; set; } = Color.FromArgb(255, 255, 110, 40).ToArgb();

    /// <summary>우클릭 파동 색상(기본: 파란색)</summary>
    public int RightClickColorArgb { get; set; } = Color.FromArgb(255, 65, 120, 245).ToArgb();

    /// <summary>휠 클릭 파동 색상(기본: 초록색)</summary>
    public int MiddleClickColorArgb { get; set; } = Color.FromArgb(255, 55, 185, 100).ToArgb();

    /// <summary>bandi 실행 중 적용할 시스템 커서 크기(32~256, 기본 32)</summary>
    public int CursorBaseSize { get; set; } = CursorSizeManager.DefaultSize;

    /// <summary>bandi 실행 중 적용할 커서 채우기 색상(기본: 흰색 = 변경 안 함)</summary>
    public int CursorColorArgb { get; set; } = Color.White.ToArgb();

    /// <summary>
    /// bandi가 커서 크기를 바꾸기 전 사용자의 원래 커서 크기.
    /// 종료 시 이 값으로 복원하며, 비정상 종료 후 재실행 시에도 원래 값을 잃지 않도록 파일에 보관한다.
    /// </summary>
    public int? OriginalCursorSize { get; set; }

    /// <summary>
    /// 설치 안내를 다시 묻지 않을 실행 파일 경로 목록. 위치별로 기억하므로 새 버전을 다른 폴더에서 실행하면 다시 묻는다.
    /// (이전 버전의 전역 값 SkipInstallPrompt는 더 이상 읽지 않으므로, 업데이트 후 한 번 다시 묻는다)
    /// </summary>
    public List<string> SkipInstallPromptPaths { get; set; } = [];

    public bool IsInstallPromptSkipped(string exePath)
        => SkipInstallPromptPaths.Exists(p => string.Equals(p, exePath, StringComparison.OrdinalIgnoreCase));

    public void SkipInstallPromptFor(string exePath)
    {
        if (!IsInstallPromptSkipped(exePath))
        {
            SkipInstallPromptPaths.Add(exePath);
        }
    }

    /// <summary>트레이 종료 안내 확인 여부</summary>
    public bool ExitGuideShown { get; set; } = false;

    public Color GetHighlightColor() => Color.FromArgb(HighlightColorArgb);
    public Color GetLeftClickColor() => Color.FromArgb(LeftClickColorArgb);
    public Color GetRightClickColor() => Color.FromArgb(RightClickColorArgb);
    public Color GetMiddleClickColor() => Color.FromArgb(MiddleClickColorArgb);
    public Color GetCursorColor() => Color.FromArgb(CursorColorArgb);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                string json = File.ReadAllText(SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
            // 설정 파일 손상 시 기본값으로 복구
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            string json = JsonSerializer.Serialize(this, JsonOptions);

            // 임시 파일에 쓴 뒤 교체: 저장 도중 종료되어도 기존 설정 파일(원래 커서 크기 포함)이 깨지지 않음
            string tempFile = SettingsFile + ".tmp";
            File.WriteAllText(tempFile, json);
            File.Move(tempFile, SettingsFile, overwrite: true);
        }
        catch
        {
            // 설정 저장 실패 시 앱 동작은 유지
        }
    }
}
