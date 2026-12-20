// AIChatWindow — Workshop-safe no-op stub (removes System.IO & System.Reflection).
// Keeps Core Keeper's native chat rendering and Thai/English font intact.
public static class AIChatWindow
{
    internal static void Patched(bool ok) { }
    internal static void ColorPatched(bool render, bool tags, bool fade) { }
    internal static void RestoreColorTags() { }
    internal static void LateUpdatePostfix(ChatWindow __instance) { }
    internal static void RenderPrefix(PugText __instance, ref string str) { }
    internal static void SetPugFontPrefix(PugText __instance) { }
    internal static void FadePostfix(PugTextEffectMaxFade __instance) { }
}
