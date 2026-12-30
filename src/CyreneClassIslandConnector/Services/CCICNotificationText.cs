using System.Text;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// 昔连提醒正文的排版判断。
/// 普通文本模板是单行 + 省略号（TextTrimming=CharacterEllipsis），主界面那一行放不下就会被截断；
/// 正文太长时改用 ClassIsland 的滚动文本模板，让全文滚过一遍。
/// </summary>
public static class CCICNotificationText
{
    /// <summary>超过这个长度（按全角字数估算）就改用滚动文本。</summary>
    public const double RollingThreshold = 26;

    /// <summary>滚动文本滚一遍即止：总时长由 contentDuration 决定，不再额外重复。</summary>
    public const int RollingRepeatCount = 1;

    /// <summary>
    /// 按全角字估算正文宽度：全角（汉字、假名、谚文、全角标点）记 1，半角记 0.5，换行等控制字符不计。
    /// </summary>
    public static double DisplayUnits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var units = 0d;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            units += IsWide(rune.Value) ? 1 : 0.5;
        }

        return units;
    }

    /// <summary>正文超长、普通文本会被截断时改用滚动文本。</summary>
    public static bool ShouldRoll(string? text) => DisplayUnits(text) > RollingThreshold;

    // 宽字符（East Asian Wide / Fullwidth）的常见码点范围，参照 wcwidth 的简化实现。
    private static bool IsWide(int cp) =>
        cp >= 0x1100 && (
            cp <= 0x115F ||
            cp == 0x2329 || cp == 0x232A ||
            (cp >= 0x2E80 && cp <= 0xA4CF && cp != 0x303F) ||
            (cp >= 0xAC00 && cp <= 0xD7A3) ||
            (cp >= 0xF900 && cp <= 0xFAFF) ||
            (cp >= 0xFE30 && cp <= 0xFE4F) ||
            (cp >= 0xFF00 && cp <= 0xFF60) ||
            (cp >= 0xFFE0 && cp <= 0xFFE6));
}
