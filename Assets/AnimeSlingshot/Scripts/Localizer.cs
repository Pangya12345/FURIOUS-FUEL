using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Puts the fixed words of the scene (buttons, titles, How To Play...) into the player's language when a level loads
/// and whenever the language changes. Words that scripts write themselves go through <see cref="Loc.T"/> instead;
/// a label a script has since changed is left to that script. Text that grows too long for its button or box shrinks.
/// </summary>
public static class Localizer
{
    class Entry
    {
        public Text text;
        public string key, prefix, shown;
        public int size;
    }

    static readonly List<Entry> entries = new List<Entry>();
    static readonly Dictionary<Text, float> limits = new Dictionary<Text, float>();
    static readonly HashSet<Text> growing = new HashSet<Text>();
    static readonly Regex Numbered = new Regex(@"^(\d+\s+)(.+)$", RegexOptions.Singleline); // "1  EASY" on the level medals

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Hook()
    {
        entries.Clear();
        limits.Clear();
        growing.Clear();
        SceneManager.sceneLoaded -= Scan;
        SceneManager.sceneLoaded += Scan;
    }

    static void Scan(Scene scene, LoadSceneMode mode)
    {
        Loc.Changed -= Apply;
        Loc.Changed += Apply;
        if (mode == LoadSceneMode.Single) entries.Clear();
        entries.RemoveAll(e => !e.text);
        foreach (var root in scene.GetRootGameObjects())
            foreach (var text in root.GetComponentsInChildren<Text>(true)) Register(text);
        Apply();
    }

    /// <summary>Takes care of a label whose English words the game translates; others are left alone.</summary>
    public static void Register(Text text)
    {
        string key = text.text, prefix = "";
        if (!Loc.Has(key))
        {
            Match m = Numbered.Match(key ?? "");
            if (!m.Success || !Loc.Has(m.Groups[2].Value)) return;
            prefix = m.Groups[1].Value;
            key = m.Groups[2].Value;
        }
        entries.Add(new Entry { text = text, key = key, prefix = prefix, shown = text.text, size = text.fontSize });
    }

    /// <summary>The widest this label may get before its letters shrink (for labels outside a button).</summary>
    public static void Limit(Text text, float width) => limits[text] = width;

    /// <summary>This wrapped label gets as tall as its words need (its layout makes room), so it never shrinks.</summary>
    public static void Grow(Text text) => growing.Add(text);

    static void Apply()
    {
        foreach (Entry e in entries)
        {
            if (!e.text || e.text.text != e.shown) continue; // gone, or a script writes this one now
            e.text.text = e.shown = e.prefix + Loc.T(e.key);
            Fit(e.text, e.size);
        }
    }

    /// <summary>Shrinks the letters until the words fit their button, their limit, or their wrapped box.</summary>
    public static void Fit(Text text, int size)
    {
        text.fontSize = size;
        float width = 0, height = 0;
        if (limits.TryGetValue(text, out float limit)) width = limit;
        else if (text.horizontalOverflow == HorizontalWrapMode.Overflow)
        {
            var button = text.GetComponentInParent<Button>(true);
            if (button) width = ((RectTransform)button.transform).rect.width * 0.86f;
        }
        if (text.horizontalOverflow == HorizontalWrapMode.Wrap && !growing.Contains(text)) height = text.rectTransform.rect.height;
        for (int i = 0; i < 24 && text.fontSize > 10; i++)
        {
            bool tooWide = width > 0 && text.preferredWidth > width, tooTall = height > 0 && text.preferredHeight > height;
            if (!tooWide && !tooTall) break;
            text.fontSize = Mathf.FloorToInt(text.fontSize * 0.93f);
        }
    }
}
