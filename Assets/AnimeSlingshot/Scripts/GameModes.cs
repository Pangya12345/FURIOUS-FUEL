using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Four levels: picks the active fort, shot rules, and runs the mode menu.</summary>
[DefaultExecutionOrder(-100)] // the chosen stage must be active before other scripts start
public class GameModes : MonoBehaviour
{
    [Serializable]
    public class Mode
    {
        public string label;
        [Tooltip("Where it takes place, shown when the level opens.")]
        public string place;
        [Tooltip("Name on the target counter. Change it freely.")]
        public string enemy = "TARGETS";
        public Color color = Color.white;
        public GameObject stage;
        [Tooltip("Divided by a bird's strength, this gives how many of it the player gets.")]
        public float firepower = 4f;
        [Tooltip("Strongest sideways wind, in m/s^2. Rolled again for every bird.")]
        public float maxWind;

        [Header("Scenery")]
        public Material sky;
        public Material ground, grass, spireRock;
        public Color lightColor = Color.white, fogColor = Color.white, tint = Color.white;
        public Vector2 fogRange = new Vector2(45, 330);
        [Tooltip("Direction toward the light that shades the scene, and toward the sun or moon in the sky.")]
        public Vector3 lightFrom = Vector3.up, skySun = Vector3.forward;
        public float lightIntensity = 1.2f;
        [ColorUsage(false, true)] public Color ambientSky = Color.white, ambientGround = Color.white;
        [Tooltip("Haze colour toward the sun; alpha is strength.")]
        [ColorUsage(true, true)] public Color sunHaze = Color.white;
        [Tooltip("Valley mist: density, base height, falloff height.")]
        public Vector3 mist;
        [Tooltip("Objects shown only in modes that list them.")]
        public GameObject[] extras;
    }

    public static GameModes Instance { get; private set; }

    public Mode[] modes;
    public Light sun;
    public MeshRenderer terrain;
    public GrassField grassField;
    public MeshRenderer[] spires;
    [Tooltip("Level select.")]
    public GameObject menu;
    public GameObject title, help;
    public Button playButton, helpButton, helpClose, quitButton, backButton, homeButton;
    public Button[] modeButtons;
    public Button openButton;
    [Tooltip("In-game HUD, faded out while the menu is open.")]
    public CanvasGroup[] hud;
    public Text openLabel, menuHint;
    public Button restartButton, newBirdButton;
    public SlingshotController slingshot;

    static int current;
    static bool opening; // the next load starts with the fly-past
    static bool chosen; // the title only opens by itself once per session

    public Mode Current => modes[current];
    public bool TitleOpen => title.activeSelf;
    public bool MenuOpen => menu.activeSelf || title.activeSelf;
    /// <summary>The level stands still behind a menu that was opened during play.</summary>
    public bool Paused => chosen && (MenuOpen || BirdSelector.Instance && BirdSelector.Instance.GuideOpen);

    // Needed because this project enters play mode without a domain reload.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() { current = 0; chosen = opening = false; }

    void Awake()
    {
        Instance = this;
#if UNITY_WEBGL && !UNITY_EDITOR
        Application.targetFrameRate = -1; // the browser sets the pace
        quitButton.gameObject.SetActive(false);
#else
        Application.targetFrameRate = 60; // leaves processor time for the webcam tracker
#if !UNITY_EDITOR
        // In step with the screen, about 60 times a second: a free-running 60 drifts against it and shows as little jerks.
        QualitySettings.vSyncCount = Mathf.Clamp(Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value / 60f), 1, 4);
#endif
#endif
        for (int i = 0; i < modes.Length; i++)
        {
            int index = i;
            modeButtons[i].onClick.AddListener(() => Play(index));
        }
        ShowStage(current);
        SceneryMerger.Merge(terrain.transform.root.gameObject);
        foreach (var e in Current.extras) SceneryMerger.Merge(e);
        restartButton.onClick.AddListener(Restart);
        newBirdButton.onClick.AddListener(slingshot.NewBird);
        openButton.onClick.AddListener(ToggleMenu);
        openLabel.text = Loc.T(Current.label);
        playButton.onClick.AddListener(ShowLevels);
        backButton.onClick.AddListener(Back);
        homeButton.onClick.AddListener(ToTitle);
        ShowHome(chosen);
        helpButton.onClick.AddListener(() => help.SetActive(true));
        helpClose.onClick.AddListener(() => help.SetActive(false));
        quitButton.onClick.AddListener(Quit);
        help.SetActive(false);
        menu.SetActive(false);
        title.SetActive(!chosen);
        foreach (var screen in new[] { title, menu, help }) PanelIntro.Add(screen); // before the language screen is copied from help, so it eases in too
        LanguageMenu.Create(this);
        Loc.Changed += OnLanguage;
    }

    void OnDestroy() => Loc.Changed -= OnLanguage;

    void OnLanguage() => openLabel.text = Loc.T(Current.label);

    /// <summary>"Main menu" only makes sense during a level; without it the back button sits in the middle.</summary>
    void ShowHome(bool show)
    {
        homeButton.gameObject.SetActive(show);
        var back = (RectTransform)backButton.transform;
        back.anchoredPosition = new Vector2(show ? -170 : 0, back.anchoredPosition.y);
    }

    public void ShowLevels()
    {
        if (LanguageMenu.Instance.Open) { LanguageMenu.Instance.Hide(); return; }
        if (help.activeSelf) { help.SetActive(false); return; }
        title.SetActive(false);
        menu.SetActive(true);
    }

    /// <summary>Esc or the back button: one step out, or the level menu during play.</summary>
    public void Back()
    {
        if (LanguageMenu.Instance.Open) LanguageMenu.Instance.Hide();
        else if (help.activeSelf) help.SetActive(false);
        else if (TitleOpen) return;
        else if (menu.activeSelf && !chosen) { menu.SetActive(false); title.SetActive(true); }
        else ToggleMenu();
    }

    /// <summary>From the level menu back to the title screen, giving up the running level.</summary>
    public void ToTitle()
    {
        if (IrisWipe.Busy) return;
        chosen = false;
        Restart();
    }

    static void Quit()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.ExitPlaymode();
#else
        Application.Quit();
#endif
    }

    void Start() { if (chosen && opening) OpenLevel(); }

    void OpenLevel()
    {
        opening = false;
        AnimeCameraRig.Instance.Intro();
        GameHUD.Instance.ShowBanner(Loc.F("LEVEL {0}", current + 1) + $"\n<size=74>{Loc.T(Current.place)}</size>", Color.Lerp(Current.color, Color.white, 0.45f), 2.6f);
    }

    void Update()
    {
        if (Paused) Time.timeScale = 0f;
        else if (Time.timeScale == 0f) Time.timeScale = 1f;
        foreach (var g in hud)
        {
            g.alpha = Mathf.MoveTowards(g.alpha, MenuOpen ? 0 : 1, Time.unscaledDeltaTime * 5);
            g.blocksRaycasts = !MenuOpen && !slingshot.AboutToFire; // a button under the pulled-back mouse must not catch the shot
        }
    }

    /// <summary>Switches fort, props, sky and light. Also used by the scene builder to photograph each mode.</summary>
    public void ShowStage(int index)
    {
        Mode m = modes[index];
        foreach (var other in modes)
        {
            other.stage.SetActive(other == m);
            foreach (var e in other.extras) e.SetActive(false);
        }
        foreach (var e in m.extras) e.SetActive(true);
        RenderSettings.skybox = m.sky;
        RenderSettings.fogColor = m.fogColor;
        RenderSettings.fogStartDistance = m.fogRange.x;
        RenderSettings.fogEndDistance = m.fogRange.y;
        sun.color = m.lightColor;
        sun.intensity = m.lightIntensity;
        sun.transform.rotation = Quaternion.LookRotation(-m.lightFrom);
        Shader.SetGlobalColor("_AmbientSky", m.ambientSky);
        Shader.SetGlobalColor("_AmbientGround", m.ambientGround);
        Shader.SetGlobalColor("_SunHaze", m.sunHaze);
        Shader.SetGlobalVector("_HazeSun", m.skySun.normalized);
        Shader.SetGlobalVector("_Mist", m.mist);
        terrain.sharedMaterial = m.ground;
        foreach (var rock in spires) rock.sharedMaterial = m.spireRock;
        grassField.SetMaterial(m.grass);
        Shader.SetGlobalColor("_StageTint", m.tint);
    }

    public void ToggleMenu() { if (chosen) menu.SetActive(!menu.activeSelf); }

    public void Play(int index)
    {
        index = Mathf.Clamp(index, 0, modes.Length - 1);
        bool reload = index != current || chosen;
        if (IrisWipe.Busy) return;
        current = index;
        chosen = opening = true;
        if (reload) { Restart(); return; }
        IrisWipe.Play(() =>
        {
            menu.SetActive(false);
            ShowHome(true);
            OpenLevel();
        });
    }

    /// <summary>After a win: the next harder mode, or the menu after the last one.</summary>
    public void Advance()
    {
        if (IrisWipe.Busy) return;
        if (current < modes.Length - 1) { current++; opening = true; }
        else chosen = false;
        Restart();
    }

    public void Restart()
    {
        IrisWipe.Play(() =>
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }, () => MeshStore.Ready(current));
    }
}
