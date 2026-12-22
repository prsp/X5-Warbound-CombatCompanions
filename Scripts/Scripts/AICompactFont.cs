// AICompactFont — Workshop-safe UI label renderer (removes GZipStream/WarboundSafeIO.Compression Korean font unpacker).
// Keeps Core Keeper's native chat font intact so Thai and English chat render crisply without "???".
// Hooks into AILoc.MeasureWidth + multi-line Thai-safe word wrapping for skill descriptions.
using System.Collections.Generic;
using System.Text;
using UnityEngine;

internal static class AICompactFont
{
    private static GUIStyle _style;
    private static GUIStyle _wrapStyle;
    private static Font _dynamicFont;
    private static bool _dynamicFontTried;
    private static readonly List<PugText> _empty = new List<PugText>();

    internal const int Height = 10;
    internal static bool Ready => true;
    internal static IEnumerable<PugText> ChatTexts => _empty;
    internal static bool IsChatFont(PugText text) => false;

    internal static void Ensure() { }
    internal static void RefreshScreenMetrics() { }
    internal static void Shutdown()
    {
        _style = null;
        _wrapStyle = null;
        if (_dynamicFont != null) { Object.Destroy(_dynamicFont); _dynamicFont = null; }
        _dynamicFontTried = false;
    }

    internal static void SetPugFontPrefix(PugText __instance, TextManager.FontFace newFontFace, ref PugFont fontToUse)
    {
        // Keep Core Keeper's native chat font intact (Thai + English safe).
    }

    private static GUIStyle EnsureStyle()
    {
        if (!_dynamicFontTried)
        {
            _dynamicFontTried = true;
            try
            {
                _dynamicFont = Font.CreateDynamicFontFromOSFont(
                    new[]
                    {
                        "Tahoma", "Leelawadee UI",
                        "Microsoft YaHei UI", "Microsoft JhengHei UI",
                        "Yu Gothic UI", "Meiryo", "Malgun Gothic",
                        "Segoe UI", "PingFang SC", "Hiragino Sans", "Thonburi",
                        "Noto Sans Thai", "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR",
                        "Arial"
                    }, 12);
            }
            catch { _dynamicFont = null; }
        }
        int wantSize = AILoc.IsCjkOrThai ? 12 : 11;
        if (_style == null && Event.current != null)
        {
            _style = new GUIStyle(GUI.skin.label)
            {
                font = _dynamicFont,
                fontSize = wantSize,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                richText = false,
                wordWrap = false,
                clipping = TextClipping.Overflow,
                alignment = TextAnchor.MiddleLeft
            };
        }
        else if (_style != null)
        {
            if (_style.font == null && _dynamicFont != null) _style.font = _dynamicFont;
            if (_style.fontSize != wantSize) _style.fontSize = wantSize;
        }
        return _style;
    }

    private static GUIStyle EnsureWrapStyle()
    {
        GUIStyle baseStyle = EnsureStyle();
        if (baseStyle == null) return null;
        if (_wrapStyle == null)
        {
            _wrapStyle = new GUIStyle(baseStyle)
            {
                wordWrap = true,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(0, 0, 1, 0)
            };
        }
        else
        {
            if (_wrapStyle.font != baseStyle.font) _wrapStyle.font = baseStyle.font;
            if (_wrapStyle.fontSize != baseStyle.fontSize) _wrapStyle.fontSize = baseStyle.fontSize;
        }
        return _wrapStyle;
    }

    internal static float TextWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        return AILoc.MeasureWidth(EnsureStyle(), text);
    }

    // Breaks long spaceless Thai and CJK runs cleanly without splitting combining marks,
    // leading vowels (เ แ โ ไ ใ), or leaving closing punctuation orphaned at line start.
    private static string WrapMultiLangSafe(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 24f) return text ?? "";
        if (TextWidth(text) <= maxWidth) return text;

        var sb = new StringBuilder(text.Length + 8);
        int lineStart = 0;
        int lastSpaceInOut = -1;
        int lastSpaceSrc = -1;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                sb.Append(c);
                lineStart = sb.Length;
                lastSpaceInOut = -1;
                lastSpaceSrc = -1;
                continue;
            }
            if (c == ' ')
            {
                lastSpaceInOut = sb.Length;
                lastSpaceSrc = i;
            }
            sb.Append(c);

            // Never wrap before a Thai combining mark or closing CJK/Latin punctuation
            if (i + 1 < text.Length && (AILoc.IsThaiCombining(text[i + 1]) || AILoc.IsNoBreakBeforePunct(text[i + 1])))
                continue;

            string curLine = sb.ToString(lineStart, sb.Length - lineStart);
            if (TextWidth(curLine) > maxWidth && sb.Length - lineStart > 4)
            {
                if (lastSpaceInOut > lineStart && i - lastSpaceSrc <= 22)
                {
                    sb[lastSpaceInOut] = '\n';
                    lineStart = lastSpaceInOut + 1;
                    lastSpaceInOut = -1;
                    lastSpaceSrc = -1;
                }
                else if (i + 1 < text.Length && !AILoc.IsThaiLeadingVowel(c))
                {
                    sb.Append('\n');
                    lineStart = sb.Length;
                    lastSpaceInOut = -1;
                    lastSpaceSrc = -1;
                }
            }
        }
        return sb.ToString();
    }

    internal static void Draw(Rect rect, string text, int scale, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        GUIStyle style = EnsureStyle();
        if (style == null) return;
        Color old = style.normal.textColor;
        style.normal.textColor = color;
        GUI.Label(rect, text, style);
        style.normal.textColor = old;
    }

    internal static void DrawWrapped(Rect rect, string text, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        GUIStyle style = EnsureWrapStyle();
        if (style == null) return;
        string wrapped = WrapMultiLangSafe(text, rect.width - 2f);
        Color old = style.normal.textColor;
        style.normal.textColor = color;
        GUI.Label(rect, wrapped, style);
        style.normal.textColor = old;
    }
}
