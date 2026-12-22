using System.Diagnostics;

namespace ValheimFurryProject;

/// <summary>
/// Central logging facade for the mod.
///
/// <para>
/// <b>Why this exists:</b> the mod emits a lot of per-tick / per-setup
/// diagnostic chatter (parallel-skeleton setup, bone matching, texture
/// composite hits, Azu preview mirroring, …).  Extremely useful while
/// we're developing — extremely spammy on a regular player's console.
/// </para>
///
/// <para>
/// <b>How it works:</b>
/// <list type="bullet">
///   <item>
///     <see cref="Info(string)"/> and <see cref="Debug(string)"/> are
///     decorated with <c>[Conditional("DEBUG")]</c>.  The attribute tells
///     the C# compiler: when the <c>DEBUG</c> preprocessor symbol is NOT
///     defined at the call-site's compile time, strip the entire call
///     (including argument evaluation — so even expensive string-interp
///     costs nothing in Release builds).
///   </item>
///   <item>
///     <see cref="Warning(string)"/> and <see cref="Error(string)"/> are
///     always compiled in.  If something those fire for happens in a
///     shipped build, the player's BepInEx log will capture it — exactly
///     what we want for bug reports.
///   </item>
/// </list>
/// </para>
///
/// <para>
/// Call-site guidance:
/// <list type="bullet">
///   <item><see cref="Info"/>  — normal diagnostic chatter: "patch ran",
///     "N bones matched", "species = X".  Dev-only.</item>
///   <item><see cref="Debug"/> — extra-verbose diagnostics: per-tick bone
///     dumps, bindpose matrices, cache-miss traces.  Dev-only.</item>
///   <item><see cref="Warning"/> — a recoverable anomaly worth the
///     player's attention (e.g. "boots.bundle missing, armor fix
///     disabled").  Always on.</item>
///   <item><see cref="Error"/> — actual exception/failure.  Always on.</item>
/// </list>
/// </para>
/// </summary>
internal static class VfpLog
{
    /// <summary>
    /// Dev-only informational log.  Stripped from Release builds.
    /// </summary>
    [Conditional("DEBUG")]
    public static void Info(string msg) => Plugin.Log.LogInfo(msg);

    /// <summary>
    /// Dev-only extra-verbose log.  Stripped from Release builds.
    /// </summary>
    [Conditional("DEBUG")]
    public static void Debug(string msg) => Plugin.Log.LogDebug(msg);

    /// <summary>
    /// Recoverable anomaly.  Always compiled in — visible in player logs.
    /// </summary>
    public static void Warning(string msg) => Plugin.Log.LogWarning(msg);

    /// <summary>
    /// Actual failure.  Always compiled in — visible in player logs.
    /// </summary>
    public static void Error(string msg) => Plugin.Log.LogError(msg);
}
