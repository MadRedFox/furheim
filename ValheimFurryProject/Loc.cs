using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Jotunn.Managers;
using UnityEngine;

namespace ValheimFurryProject;

// Переводы нужны уже при привязке настроек, до инициализации локализации игры.
internal static class Loc
{
    // Languages we ship with the mod.  "English" is mandatory as fallback
    // for any key that's missing in a translation file.
    private static readonly string[] _shippedLanguages =
    {
        "English",
        "Russian",
        "German",
        "Portuguese_Brazilian",
        "French",
    };

    // Per-language in-memory dictionaries, used by T().  Populated in Init().
    private static readonly Dictionary<string, Dictionary<string, string>> _byLanguage =
        new(StringComparer.OrdinalIgnoreCase);

    // Detected at Init time from PlayerPrefs (same key Valheim uses).
    private static string _currentLanguage = "English";

    private static bool _initialised;

    /// <summary>Language code currently in effect (e.g. "English").  For logging.</summary>
    public static string CurrentLanguage => _currentLanguage;

    // ── Init ──────────────────────────────────────────────────────────────

    public static void Init()
    {
        if (_initialised)
        {
            Plugin.Log.LogWarning("[Loc] Init called twice — ignoring.");
            return;
        }
        _initialised = true;

        // Переводы устанавливаются рядом с DLL.
        var dllPath = Assembly.GetExecutingAssembly().Location;
        var dllDir  = Path.GetDirectoryName(dllPath) ?? "";
        var translationsDir = Path.Combine(dllDir, "Translations");

        if (!Directory.Exists(translationsDir))
        {
            Plugin.Log.LogError(
                $"[Loc] Translations directory not found at '{translationsDir}'. " +
                $"UI strings will fall back to raw token names. Place the Translations folder next to Furheim.dll.");
            return;
        }

        // Jotunn gives each plugin its own CustomLocalization.  We push all
        // shipped languages into it so Valheim's Localization.instance
        // learns about them when it boots.
        var jotunnLoc = LocalizationManager.Instance.GetLocalization();

        int filesLoaded = 0;
        foreach (var lang in _shippedLanguages)
        {
            var path = Path.Combine(translationsDir, lang + ".json");
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning(
                    $"[Loc] Missing translation file: {Path.GetFileName(path)} — " +
                    $"strings for '{lang}' will fall back to English.");
                continue;
            }

            Dictionary<string, string>? dict;
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                dict = ParseFlatJson(text);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError(
                    $"[Loc] Failed to parse '{Path.GetFileName(path)}': {ex.Message}");
                continue;
            }

            _byLanguage[lang] = dict;

            // Feed Jotunn the same dictionary so $tokens resolve in UI layers
            // that go through Valheim's Localization.instance.  Harmless if a
            // language has zero keys (just logs nothing).
            try
            {
                jotunnLoc.AddTranslation(lang, dict);
                filesLoaded++;
                Plugin.Log.LogInfo(
                    $"[Loc] Loaded '{lang}' ({dict.Count} entries) → Jotunn + in-memory.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError(
                    $"[Loc] Jotunn AddTranslation('{lang}') threw: {ex.Message}");
            }
        }

        // Detect current language exactly like Valheim itself does in
        // Localization.SetupLanguage — PlayerPrefs under the "language" key,
        // defaulting to "English".  Available at Awake time; no dependency
        // on Localization.instance.
        _currentLanguage = PlayerPrefs.GetString("language", "English");
        if (string.IsNullOrEmpty(_currentLanguage))
            _currentLanguage = "English";

        Plugin.Log.LogInfo(
            $"[Loc] Init complete — {filesLoaded}/{_shippedLanguages.Length} language file(s) loaded, " +
            $"current language = '{_currentLanguage}'.");
    }

    // ── Lookup API ────────────────────────────────────────────────────────

    /// <summary>
    /// Resolve a translation key to its localised string.
    ///
    /// <para>Lookup order: current language → English → raw key (so the caller
    /// sees the untranslated token and can spot a typo immediately).  Safe to
    /// call at any time, including Plugin.Awake, because we read our own
    /// in-memory dictionaries and never touch <c>Localization.instance</c>.</para>
    /// </summary>
    public static string T(string key)
    {
        if (string.IsNullOrEmpty(key)) return key ?? "";

        if (_byLanguage.TryGetValue(_currentLanguage, out var cur) &&
            cur.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v))
            return v;

        if (_byLanguage.TryGetValue("English", out var en) &&
            en.TryGetValue(key, out var e) && !string.IsNullOrEmpty(e))
            return e;

        return key;
    }

    /// <summary>
    /// Convenience: <see cref="T"/> + <see cref="string.Format(string, object[])"/>.
    /// Returns the untemplated text if formatting fails, so a broken
    /// placeholder can't blow up a Config.Bind call.
    /// </summary>
    public static string F(string key, params object[] args)
    {
        var tmpl = T(key);
        if (args == null || args.Length == 0) return tmpl;
        try { return string.Format(tmpl, args); }
        catch { return tmpl; }
    }

    // ── Tiny flat-JSON parser ─────────────────────────────────────────────
    //
    // Translation files are flat key→value string maps.  Writing a proper
    // JSON dep would drag in Newtonsoft (net4.8 doesn't have System.Text.Json),
    // so we hand-roll a minimal parser: handles quoted strings with the
    // standard backslash escapes (\\, \", \n, \r, \t, \u####), ignores
    // whitespace, and errors cleanly on anything weirder.  Sufficient for
    // our file shape.

    private static Dictionary<string, string> ParseFlatJson(string json)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        int i = 0;

        SkipWs(json, ref i);
        Expect(json, ref i, '{');
        SkipWs(json, ref i);

        // Empty object {} — valid.
        if (i < json.Length && json[i] == '}') return dict;

        while (true)
        {
            SkipWs(json, ref i);
            var key = ReadString(json, ref i);
            SkipWs(json, ref i);
            Expect(json, ref i, ':');
            SkipWs(json, ref i);
            var value = ReadString(json, ref i);
            dict[key] = value;

            SkipWs(json, ref i);
            if (i >= json.Length)
                throw new FormatException("Unexpected end of JSON.");
            if (json[i] == ',') { i++; continue; }
            if (json[i] == '}') { i++; break; }
            throw new FormatException(
                $"Expected ',' or '}}' at position {i}, got '{json[i]}'.");
        }

        return dict;
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static void Expect(string s, ref int i, char c)
    {
        if (i >= s.Length || s[i] != c)
            throw new FormatException(
                $"Expected '{c}' at position {i}, got " +
                $"'{(i < s.Length ? s[i].ToString() : "<EOF>")}'.");
        i++;
    }

    private static string ReadString(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '"')
            throw new FormatException(
                $"Expected string at position {i}, got " +
                $"'{(i < s.Length ? s[i].ToString() : "<EOF>")}'.");
        i++; // skip opening "
        var sb = new StringBuilder();
        while (i < s.Length && s[i] != '"')
        {
            if (s[i] == '\\')
            {
                if (i + 1 >= s.Length)
                    throw new FormatException($"Truncated escape at position {i}.");
                char esc = s[i + 1];
                switch (esc)
                {
                    case '"':  sb.Append('"');  i += 2; break;
                    case '\\': sb.Append('\\'); i += 2; break;
                    case '/':  sb.Append('/');  i += 2; break;
                    case 'b':  sb.Append('\b'); i += 2; break;
                    case 'f':  sb.Append('\f'); i += 2; break;
                    case 'n':  sb.Append('\n'); i += 2; break;
                    case 'r':  sb.Append('\r'); i += 2; break;
                    case 't':  sb.Append('\t'); i += 2; break;
                    case 'u':
                        if (i + 5 >= s.Length)
                            throw new FormatException(
                                $"Truncated \\u escape at position {i}.");
                        var hex = s.Substring(i + 2, 4);
                        if (!ushort.TryParse(hex,
                                System.Globalization.NumberStyles.HexNumber,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out var code))
                            throw new FormatException(
                                $"Bad \\u escape '\\u{hex}' at position {i}.");
                        sb.Append((char)code);
                        i += 6;
                        break;
                    default:
                        throw new FormatException(
                            $"Unknown escape '\\{esc}' at position {i}.");
                }
            }
            else
            {
                sb.Append(s[i]);
                i++;
            }
        }
        if (i >= s.Length)
            throw new FormatException("Unterminated string in JSON.");
        i++; // skip closing "
        return sb.ToString();
    }
}
