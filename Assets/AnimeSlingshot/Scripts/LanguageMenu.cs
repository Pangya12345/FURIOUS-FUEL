using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The LANGUAGE button (on the title screen under How To Play, and in the corner of the level menu) and the list of
/// 16 languages it opens. Made at start from copies of the existing buttons and the How To Play board, so it needs no
/// change to the built scene.
/// </summary>
public class LanguageMenu : MonoBehaviour
{
    public static LanguageMenu Instance { get; private set; }

    GameModes modes;
    GameObject panel;
    Text titleLabel, menuLabel, heading;
    Button[] choices;
    Sprite plain, picked;
    readonly System.Collections.Generic.List<(Text head, Text body)> helpRows = new System.Collections.Generic.List<(Text, Text)>();
    string helpLaidOut;
    int helpSize;

    public bool Open => panel && panel.activeSelf;

    public static void Create(GameModes modes) => modes.gameObject.AddComponent<LanguageMenu>().Build(modes);

    void Build(GameModes gm)
    {
        Instance = this;
        modes = gm;
        // The headings of How To Play sit in a column left of their text.
        Transform helpBoard = gm.help.transform.Find("Board");
        foreach (Transform row in helpBoard)
        {
            Transform body = helpBoard.Find(row.name + " Text");
            if (!body) continue;
            Localizer.Limit(row.GetComponent<Text>(), 190);
            Localizer.Grow(body.GetComponent<Text>());
            helpRows.Add((row.GetComponent<Text>(), body.GetComponent<Text>()));
            helpSize = body.GetComponent<Text>().fontSize;
        }

        plain = gm.helpButton.GetComponent<Image>().sprite;
        picked = gm.playButton.GetComponent<Image>().sprite;

        // Title screen: where Quit was, which moves one row down (it is hidden in browsers).
        Button onTitle = Copy(gm.helpButton, gm.title.transform, "Language", out titleLabel);
        var quit = (RectTransform)gm.quitButton.transform;
        ((RectTransform)onTitle.transform).anchoredPosition = quit.anchoredPosition;
        quit.anchoredPosition += new Vector2(0, -114);
        if (Device.Touch) // the larger buttons of a phone or tablet: the column moves up a little so the last one fits
            foreach (Button b in new[] { gm.playButton, gm.helpButton, onTitle }) ((RectTransform)b.transform).anchoredPosition += new Vector2(0, 24);

        // Level menu: top left corner. In browsers the page's PLAY opens this menu straight away.
        Button onMenu = Copy(gm.backButton, gm.menu.transform, "Language", out menuLabel);
        var corner = (RectTransform)onMenu.transform;
        corner.anchorMin = corner.anchorMax = new Vector2(0, 1);
        corner.sizeDelta = new Vector2(300, 90);
        corner.anchoredPosition = new Vector2(40 + 150, -30 - 45);

        BuildPanel(gm);
        foreach (var moved in new[] { onTitle, onMenu, gm.quitButton, gm.playButton, gm.helpButton }) moved.GetComponent<JuicyButton>().Moved();
        onTitle.onClick.AddListener(Show);
        onMenu.onClick.AddListener(Show);
        Refresh();
        Loc.Changed += Refresh;
    }

    void OnDestroy() => Loc.Changed -= Refresh;

    void BuildPanel(GameModes gm)
    {
        panel = Instantiate(gm.help, gm.help.transform.parent);
        panel.name = "Language Screen";
        panel.SetActive(false);
        var board = (RectTransform)panel.transform.Find("Board");
        foreach (Transform child in board)
            if (child.name != "Title" && child.name != "Close") Destroy(child.gameObject);
        board.sizeDelta = new Vector2(1240, 640);
        heading = board.Find("Title").GetComponent<Text>();
        board.Find("Close").GetComponent<Button>().onClick.AddListener(Hide);

        choices = new Button[Loc.Languages.Length];
        for (int i = 0; i < choices.Length; i++)
        {
            Loc.Language language = Loc.Languages[i];
            choices[i] = Copy(gm.helpButton, board, "Language " + language.code, out Text label);
            var rt = (RectTransform)choices[i].transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1);
            rt.sizeDelta = new Vector2(268, 92);
            rt.anchoredPosition = new Vector2((i % 4 - 1.5f) * 288, -196 - i / 4 * 112);
            var juice = choices[i].GetComponent<JuicyButton>();
            juice.bob = 0;
            juice.Moved();
            label.text = language.native;
            Localizer.Fit(label, 32);
            choices[i].onClick.AddListener(() => { Loc.Set(language.code); Hide(); });
        }
    }

    static Button Copy(Button original, Transform parent, string name, out Text label)
    {
        Button copy = Instantiate(original, parent); // listeners added in code are not copied
        copy.name = name;
        copy.gameObject.SetActive(true);
        label = copy.GetComponentInChildren<Text>(true);
        return copy;
    }

    void Refresh()
    {
        string word = Loc.T("LANGUAGE");
        titleLabel.text = menuLabel.text = heading.text = word;
        Localizer.Fit(titleLabel, 38);
        Localizer.Fit(menuLabel, 34);
        for (int i = 0; i < choices.Length; i++)
        {
            bool on = Loc.Languages[i].code == Loc.Code;
            choices[i].GetComponent<Image>().sprite = plain;
            foreach (var img in choices[i].GetComponentsInChildren<Image>(true))
                if (img.sprite == plain || img.sprite == picked) img.sprite = on ? picked : plain;
            choices[i].GetComponent<JuicyButton>().baseScale = on ? 1.06f : 1f;
        }
    }

    void LateUpdate()
    {
        if (!modes.help.activeSelf || helpLaidOut == helpRows[0].body.text) return;
        helpLaidOut = helpRows[0].body.text;
        // How To Play: each row as tall as its words, longer in some languages; letters shrink only if the board is full.
        for (int size = helpSize; size >= 16; size--)
        {
            float y = -134;
            foreach (var (head, body) in helpRows)
            {
                body.fontSize = size;
                float height = Mathf.Max(body.preferredHeight, head.preferredHeight) + 18;
                head.rectTransform.anchoredPosition = new Vector2(head.rectTransform.anchoredPosition.x, y);
                body.rectTransform.anchoredPosition = new Vector2(body.rectTransform.anchoredPosition.x, y - 2);
                body.rectTransform.sizeDelta = new Vector2(body.rectTransform.sizeDelta.x, height);
                y -= height;
            }
            if (y > -870) break;
        }
    }

    public void Show() => panel.SetActive(true);
    public void Hide() => panel.SetActive(false);
}
