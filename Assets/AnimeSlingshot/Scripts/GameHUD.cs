using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Power gauge, score, target counter, input badge, speed lines and onomatopoeia pop-ups.</summary>
public class GameHUD : MonoBehaviour
{
    class Pop { public RectTransform rect; public Text text; public Vector3 world; public float age, size, tilt; }

    public static GameHUD Instance { get; private set; }

    public ArcGauge gauge;
    public SpeedLines speedLines;
    public Text powerText, scoreText, targetText, birdText, inputText, hintText, bannerText, tapText, windText;
    public RectTransform popupLayer;
    [Tooltip("Crosshair on the fort, and the ring around it that lights up when the pull is strong enough.")]
    public RectTransform reticle;
    public Graphic reticleRing, reticleCross;
    [Tooltip("Below the crosshair: what to do next once the target is locked.")]
    public Text lockText;

    public int BirdsLeft => GameModes.Instance.slingshot.BirdsLeft;
    public bool StageClear => targets > 0 && down >= targets;

    const float PopLife = 1.15f;
    static readonly Color Ink = new Color(0.16f, 0.05f, 0.14f, 1f);
    static readonly Color[] PopColors = { new Color(1f, 0.85f, 0.15f), new Color(1f, 0.42f, 0.2f), new Color(0.35f, 0.95f, 1f), new Color(1f, 0.45f, 0.75f) };

    readonly List<Pop> pops = new List<Pop>();
    readonly Stack<Pop> spare = new Stack<Pop>();
    [Tooltip("Letters of the pop-up words.")]
    public Font font;
    int score, targets, down, scoreShown = -1;
    string promptFor, promptIn;
    float shownPull, shownScore, lastSmallPop = -9f, bannerAge, bannerLife, sinceLock = 9f;

    void Awake()
    {
        Instance = this;
        bannerText.gameObject.SetActive(false);
        tapText.gameObject.SetActive(false);
        RefreshLabels();
        hintText.horizontalOverflow = HorizontalWrapMode.Wrap; // see FitHint()
        Loc.Changed += OnLanguage;
        if (!Device.Touch) return;
        GetComponent<CanvasScaler>().referenceResolution = new Vector2(1600, 960); // everything an eighth larger on a small screen; any larger and the title buttons ran off the bottom
        hintText.text = Loc.T("TAP the target to lock it. DRAG DOWN for power. LET GO to fire!");
        GameModes.Instance.menuHint.text = Loc.T("Tap a level");
    }

    void OnDestroy() => Loc.Changed -= OnLanguage;

    void OnLanguage()
    {
        RefreshLabels();
        SetWind(wind);
    }

    public void RegisterTarget() { targets++; RefreshLabels(); }
    public void AddScore(int points) => score += points;

    public void TargetDown()
    {
        down++;
        AddScore(1000);
        RefreshLabels();
        if (!StageClear) return;
        int saved = BirdsLeft;
        AddScore(saved * 500);
        ShowBanner(Loc.T("STAGE CLEAR!") + (saved > 0 ? "\n<size=58>" + Loc.F(saved == 1 ? "{0} BIRD SAVED   +{1}" : "{0} BIRDS SAVED   +{1}", saved, saved * 500) + "</size>" : ""), new Color(1f, 0.86f, 0.3f));
        AnimeCameraRig.Instance.SlowMotion(1.1f);
    }

    /// <summary>Big words across the screen; they stay unless a time is given.</summary>
    public void ShowBanner(string message, Color color, float seconds = 999f)
    {
        bannerLife = seconds;
        bannerText.text = message;
        bannerText.color = color;
        bannerAge = 0f;
        bannerText.gameObject.SetActive(true);
    }

    float wind;

    public void SetWind(float wind)
    {
        this.wind = wind;
        windText.gameObject.SetActive(Mathf.Abs(wind) > 0.05f);
        string arrows = new string(wind < 0 ? '<' : '>', Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(wind)), 1, 4));
        windText.text = $"{Loc.T("WIND")}  {arrows}  " + Mathf.Abs(wind).ToString("0.0", CultureInfo.InvariantCulture); // same digits on every computer
    }

    public void OnLaunch(float power)
    {
        speedLines.Burst(Mathf.Lerp(0.4f, 1f, power));
        hintText.gameObject.SetActive(false);
        RefreshLabels();
    }

    public void SetPower(float pull, bool holding, bool webcam)
    {
        shownPull = pull;
        gauge.SetValue(pull, holding);
        powerText.text = Percent[Mathf.Clamp(Mathf.RoundToInt(pull * 100), 0, 100)]; // made once: new text every frame made the browser pause now and then to clear it away
        powerText.color = Color.Lerp(Color.white, new Color(1f, 0.75f, 0.2f), pull);
        inputText.text = Loc.T(webcam ? "HANDS" : Device.Touch ? "TOUCH" : "MOUSE");
        inputText.color = webcam ? new Color(0.45f, 1f, 0.6f) : new Color(1f, 0.9f, 0.6f);
    }

    static readonly string[] Percent = new string[101];
    static GameHUD() { for (int i = 0; i <= 100; i++) Percent[i] = i + "%"; }
    static readonly Color Free = Color.white, Locked = new Color(0.25f, 1f, 0.45f);

    /// <summary>The crosshair snaps shut around the target.</summary>
    public void TargetLocked() => sinceLock = 0f;

    /// <summary>Puts the crosshair on a point of the fort: white while aiming, green once the target is locked, beating when the pull is strong enough to get there.</summary>
    public void SetAim(Vector3 world, bool visible, bool locked, bool reaches, bool webcam)
    {
        Camera cam = Camera.main;
        visible &= cam;
        if (reticle.gameObject.activeSelf != visible) reticle.gameObject.SetActive(visible);
        if (!visible) return;
        sinceLock += Time.unscaledDeltaTime;
        Vector3 at = cam.WorldToScreenPoint(world);
        reticle.position = new Vector3(at.x, at.y, 0);
        float size = locked ? Mathf.Lerp(1f, 0.85f, shownPull) + 0.75f * Mathf.Exp(-14f * sinceLock) * Mathf.Cos(sinceLock * 24f) : 1.25f;
        if (locked && reaches) size *= 1 + 0.05f * Mathf.Sin(Time.unscaledTime * 12f);
        reticle.localScale = Vector3.one * Mathf.Lerp(reticle.localScale.x, size, 1 - Mathf.Exp(-30f * Time.unscaledDeltaTime));
        reticleRing.transform.localRotation = Quaternion.Euler(0, 0, locked ? 45f : Time.unscaledTime * 25f); // stops turning
        Color color = locked ? Color.Lerp(Locked, Color.white, Mathf.Exp(-9f * sinceLock)) : Free;
        reticleRing.color = reticleCross.color = Color.Lerp(reticleRing.color, color, 1 - Mathf.Exp(-25f * Time.unscaledDeltaTime));
        lockText.enabled = locked;
        if (!locked) return;
        lockText.text = Loc.T(!reaches ? "PULL BACK" : webcam ? "OPEN HAND TO FIRE!" : Device.Touch ? "LET GO!" : "CLICK TO FIRE!");
        lockText.color = reaches ? Locked : Color.white;
        lockText.transform.localScale = Vector3.one / Mathf.Max(0.5f, reticle.localScale.x); // keeps its own size
    }

    /// <summary>In-flight reminder of the bird's unused power; null hides it.</summary>
    public void SetPowerPrompt(Bird bird)
    {
        if (tapText.gameObject.activeSelf != bird) tapText.gameObject.SetActive(bird);
        if (!bird) return;
        if (promptFor != bird.powerName || promptIn != Loc.Code) // written again only when it changes
        {
            promptFor = bird.powerName;
            promptIn = Loc.Code;
            tapText.text = Loc.F("FIST / CLICK:  {0}!", Loc.T(bird.powerName));
        }
        tapText.color = Color.Lerp(bird.color, Color.white, 0.4f);
        tapText.transform.localScale = Vector3.one * (1 + 0.06f * Mathf.Sin(Time.unscaledTime * 16f));
    }

    void RefreshLabels()
    {
        targetText.text = $"<size=27>{GameModes.Instance.Current.enemy}</size>  {down}/{targets}"; // the targets' names stay in English
        birdText.text = Loc.F("BIRDS LEFT  {0}", BirdsLeft);
    }

    public void Popup(string message, Vector3 world, float power)
    {
        // Small pops are throttled so a collapse does not fill the screen with text.
        if (power < 0.9f)
        {
            if (Time.unscaledTime - lastSmallPop < 0.35f) return;
            lastSmallPop = Time.unscaledTime;
        }
        else if (power <= 1f)
        {
            // One word at a time when a blast takes out several targets together.
            foreach (Pop p in pops) if (p.size > 0.9f && p.age < 0.45f) return;
        }
        else
        {
            foreach (Pop p in pops) Retire(p);
            pops.Clear();
        }
        while (spare.Count > 0 && !spare.Peek().rect) spare.Pop(); // one removed by something else is skipped
        Pop pop = spare.Count > 0 ? spare.Pop() : NewPop(); // a used one is taken again: making new ones in the middle of a collapse costs time and leaves litter
        pop.rect.gameObject.SetActive(true);
        pop.rect.SetAsLastSibling(); // the newest word on top, as before
        pop.text.text = message;
        pop.text.color = PopColors[Random.Range(0, PopColors.Length)];
        pop.text.enabled = false; // placed first, in LateUpdate
        pop.world = world;
        pop.age = 0f;
        pop.size = Mathf.Lerp(0.5f, 1.05f, power);
        pop.tilt = Random.Range(-14f, 14f);
        pop.rect.localScale = Vector3.zero;
        pops.Add(pop);
    }

    Pop NewPop()
    {
        var go = new GameObject("Pop", typeof(RectTransform));
        go.transform.SetParent(popupLayer, false);
        var text = go.AddComponent<Text>();
        text.font = font;
        text.fontSize = 96;
        text.fontStyle = FontStyle.Italic;
        text.alignment = TextAnchor.MiddleCenter;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.raycastTarget = false;
        AddInk(go, 5f);
        return new Pop { rect = (RectTransform)go.transform, text = text };
    }

    /// <summary>Put away for the next word.</summary>
    void Retire(Pop p)
    {
        p.rect.gameObject.SetActive(false);
        spare.Push(p);
    }

    public static void AddInk(GameObject go, float width)
    {
        var ink = go.AddComponent<Outline>();
        ink.effectColor = Ink;
        ink.effectDistance = new Vector2(width, -width);
        var shadow = go.AddComponent<Shadow>();
        shadow.effectColor = Ink;
        shadow.effectDistance = new Vector2(width * 1.2f, -width * 1.6f);
    }

    float hintLaidOut;
    CameraPanel cameraPanel;

    /// <summary>The hint under the top buttons wraps within the room left of the camera panel, on any screen shape: a long
    /// line used to run under the panel, and a narrow screen such as an iPad's has less room than a wide one.</summary>
    void FitHint()
    {
        float canvasWidth = ((RectTransform)transform).rect.width;
        if (Mathf.Approximately(canvasWidth, hintLaidOut)) return;
        hintLaidOut = canvasWidth;
        if (!cameraPanel) cameraPanel = FindAnyObjectByType<CameraPanel>(FindObjectsInactive.Include);
        float panel = cameraPanel ? ((RectTransform)cameraPanel.transform).rect.width + 40 : 470; // its width, its margin and a gap
        hintText.rectTransform.sizeDelta = new Vector2(Mathf.Max(600, 2 * (canvasWidth / 2 - panel)), hintText.rectTransform.sizeDelta.y);
    }

    void LateUpdate()
    {
        FitHint();
        shownScore = Mathf.Lerp(shownScore, score, 1 - Mathf.Exp(-9f * Time.unscaledDeltaTime));
        if (score - shownScore < 1f) shownScore = score;
        int showing = Mathf.RoundToInt(shownScore);
        if (showing != scoreShown || scoreText.text.Length == 0) { scoreShown = showing; scoreText.text = showing.ToString("N0", CultureInfo.InvariantCulture); } // only while it counts up

        if (bannerText.gameObject.activeSelf)
        {
            bannerAge += Time.unscaledDeltaTime;
            float leave = Mathf.Clamp01((bannerAge - bannerLife) / 0.25f);
            bannerText.transform.localScale = Vector3.one * (Bounce(bannerAge / 0.5f) * (1 + Mathf.Sin(bannerAge * 4f) * 0.02f) * (1 - leave * leave));
            if (leave >= 1) bannerText.gameObject.SetActive(false);
        }

        var cam = Camera.main;
        if (!cam) return;
        for (int i = pops.Count - 1; i >= 0; i--)
        {
            Pop p = pops[i];
            p.age += Time.unscaledDeltaTime;
            if (p.age > PopLife) { Retire(p); pops.RemoveAt(i); continue; }
            Vector3 sp = cam.WorldToScreenPoint(p.world + Vector3.up * (p.age * 1.2f));
            p.text.enabled = sp.z > 0;
            p.rect.position = new Vector3(
                Mathf.Clamp(sp.x, Screen.width * 0.25f, Screen.width * 0.75f),
                Mathf.Clamp(sp.y, Screen.height * 0.2f, Screen.height * 0.82f), 0);
            p.rect.localScale = Vector3.one * (Bounce(p.age / 0.28f) * p.size);
            p.rect.localRotation = Quaternion.Euler(0, 0, p.tilt);
            Color c = p.text.color;
            c.a = Mathf.Clamp01((PopLife - p.age) / 0.3f);
            p.text.color = c;
        }
    }

    /// <summary>Eases 0 to 1 with an overshoot.</summary>
    static float Bounce(float t)
    {
        t = Mathf.Clamp01(t) - 1;
        return 1 + 2.7f * t * t * t + 1.7f * t * t;
    }
}
