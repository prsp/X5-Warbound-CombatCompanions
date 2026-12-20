// AICompactFont — Workshop-safe UI label renderer (removes GZipStream/WarboundSafeIO.Compression Korean font unpacker).
// Keeps Core Keeper's native chat font intact so Thai and English chat render crisply without "???".
using System.Collections.Generic;
using UnityEngine;

internal static class AICompactFont
{
    private static GUIStyle _style;
    private static readonly List<PugText> _empty = new List<PugText>();

    internal const int Height = 10;
    internal static bool Ready => true;
    internal static IEnumerable<PugText> ChatTexts => _empty;
    internal static bool IsChatFont(PugText text) => false;

    internal static void Ensure() { }
    internal static void RefreshScreenMetrics() { }
    internal static void Shutdown() { _style = null; }

    internal static void SetPugFontPrefix(PugText __instance, TextManager.FontFace newFontFace, ref PugFont fontToUse)
    {
        // Keep Core Keeper's native chat font intact (Thai + English safe).
    }

    internal static float TextWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        return text.Length * 5.8f;
    }

    internal static void Draw(Rect rect, string text, int scale, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (_style == null)
        {
            _style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0),
                richText = false,
                alignment = TextAnchor.MiddleLeft
            };
        }
        Color old = _style.normal.textColor;
        _style.normal.textColor = color;
        GUI.Label(rect, text, _style);
        _style.normal.textColor = old;
    }
}
