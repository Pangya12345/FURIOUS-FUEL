using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

/// <summary>
/// The words on screen in the player's language. The English text is the key, so <c>Loc.T("PLAY")</c> gives "เล่น" in Thai,
/// and anything without a translation stays English. Translations: Resources/Loc/&lt;code&gt;.json; en.json lists every key.
/// Bird names, target names and the words that pop up on a hit are left in English on purpose.
/// </summary>
public static class Loc
{
    public readonly struct Language
    {
        public readonly string code, native;
        public Language(string code, string native) { this.code = code; this.native = native; }
    }

    /// <summary>The same 16 languages as Chibi Smash, in the order of their English names.</summary>
    public static readonly Language[] Languages =
    {
        new Language("zh", "中文"), new Language("en", "English"), new Language("fr", "Français"), new Language("de", "Deutsch"),
        new Language("id", "Bahasa Indonesia"), new Language("it", "Italiano"), new Language("ja", "日本語"), new Language("ko", "한국어"),
        new Language("ms", "Bahasa Melayu"), new Language("pt", "Português"), new Language("ru", "Русский"), new Language("es", "Español"),
        new Language("tl", "Tagalog"), new Language("th", "ไทย"), new Language("tr", "Türkçe"), new Language("vi", "Tiếng Việt"),
    };

    /// <summary>After the language changed; every open screen redraws its words.</summary>
    public static event Action Changed;

    public static string Code { get; private set; } = "en";

    const string SaveKey = "language";
    static Dictionary<string, string> english, table;

    // This project enters play mode without a domain reload.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() { english = table = null; Changed = null; }

    /// <summary>The words in the chosen language, or the English words when there is no translation.</summary>
    public static string T(string text)
    {
        Ready();
        return text != null && (table.TryGetValue(text, out string s) || english.TryGetValue(text, out s)) ? s : text;
    }

    /// <summary>T with {0}, {1}... filled in.</summary>
    public static string F(string text, params object[] args) => string.Format(CultureInfo.InvariantCulture, T(text), args);

    /// <summary>Is this English text one the game translates?</summary>
    public static bool Has(string text) { Ready(); return text != null && english.ContainsKey(text); }

    public static void Set(string code)
    {
        Ready();
        if (code == Code) return;
        Load(code);
        Save(code);
        Changed?.Invoke();
    }

    static void Ready()
    {
        if (table != null) return;
        english = Read("en") ?? new Dictionary<string, string>();
        Load(Stored() ?? FromSystem());
    }

    static void Load(string code)
    {
        if (Array.FindIndex(Languages, l => l.code == code) < 0) code = "en";
        Code = code;
        table = code == "en" ? english : Read(code) ?? english;
    }

    static Dictionary<string, string> Read(string code)
    {
        var file = Resources.Load<TextAsset>("Loc/" + code);
        if (!file) return null;
        try { return Parse(file.text); }
        catch (FormatException e) { Debug.LogWarning($"Loc/{code}.json: {e.Message}"); return null; }
    }

    static string FromSystem()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        string browser = FuriousLangBrowser().ToLowerInvariant(); // "th-TH", "fil", "ms-MY"...
        if (browser.StartsWith("fil")) return "tl";
        if (browser.Length >= 2 && Array.FindIndex(Languages, l => l.code == browser.Substring(0, 2)) >= 0) return browser.Substring(0, 2);
#endif
        switch (Application.systemLanguage)
        {
            case SystemLanguage.Chinese: case SystemLanguage.ChineseSimplified: case SystemLanguage.ChineseTraditional: return "zh";
            case SystemLanguage.French: return "fr";
            case SystemLanguage.German: return "de";
            case SystemLanguage.Indonesian: return "id";
            case SystemLanguage.Italian: return "it";
            case SystemLanguage.Japanese: return "ja";
            case SystemLanguage.Korean: return "ko";
            case SystemLanguage.Portuguese: return "pt";
            case SystemLanguage.Russian: return "ru";
            case SystemLanguage.Spanish: return "es";
            case SystemLanguage.Thai: return "th";
            case SystemLanguage.Turkish: return "tr";
            case SystemLanguage.Vietnamese: return "vi";
            default: return "en";
        }
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    // Kept by the page (localStorage), so its own loading screen speaks the same language. See Plugins/WebGL/FuriousLanguage.jslib.
    [DllImport("__Internal")] static extern string FuriousLangGet();
    [DllImport("__Internal")] static extern void FuriousLangSet(string code);
    [DllImport("__Internal")] static extern string FuriousLangBrowser();

    static string Stored() { string code = FuriousLangGet(); return string.IsNullOrEmpty(code) ? null : code; }
    static void Save(string code) => FuriousLangSet(code);
#else
    static string Stored() { string code = PlayerPrefs.GetString(SaveKey, ""); return code.Length == 0 ? null : code; }
    static void Save(string code) { PlayerPrefs.SetString(SaveKey, code); PlayerPrefs.Save(); }
#endif

    /// <summary>Reads a flat JSON object of strings: { "PLAY": "เล่น", ... }.</summary>
    static Dictionary<string, string> Parse(string json)
    {
        var result = new Dictionary<string, string>();
        int i = 0;
        Skip(json, ref i);
        Expect(json, ref i, '{');
        Skip(json, ref i);
        if (i < json.Length && json[i] == '}') return result;
        while (true)
        {
            Skip(json, ref i);
            string key = ReadString(json, ref i);
            Skip(json, ref i);
            Expect(json, ref i, ':');
            Skip(json, ref i);
            result[key] = ReadString(json, ref i);
            Skip(json, ref i);
            if (i < json.Length && json[i] == ',') { i++; continue; }
            Expect(json, ref i, '}');
            return result;
        }
    }

    static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    static void Expect(string s, ref int i, char c)
    {
        if (i >= s.Length || s[i] != c) throw new FormatException($"expected '{c}' at character {i}");
        i++;
    }

    static string ReadString(string s, ref int i)
    {
        Expect(s, ref i, '"');
        var sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            if (i >= s.Length) break;
            char e = s[i++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u':
                    if (i + 4 > s.Length) throw new FormatException("short \\u escape");
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: sb.Append(e); break; // \" \\ \/
            }
        }
        throw new FormatException("unfinished string");
    }
}
