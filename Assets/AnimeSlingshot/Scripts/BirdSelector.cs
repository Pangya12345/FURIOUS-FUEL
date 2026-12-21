using UnityEngine;
using UnityEngine.UI;

/// <summary>Bird cards (click or keys 1-5) and the Bird Guide panel opened with the "?" button.</summary>
public class BirdSelector : MonoBehaviour
{
    public static BirdSelector Instance { get; private set; }

    public SlingshotController slingshot;
    public Button[] cards;
    public Image[] cardFrames, cardPortraits;
    [Tooltip("How many of each bird are left.")]
    public Text[] cardCounts;
    public Sprite coin, coinSelected;
    public Text nameText, powerText;
    public Button guideButton, closeButton, backdropButton;
    public GameObject guidePanel;

    public bool GuideOpen => guidePanel.activeSelf;

    void Awake()
    {
        Instance = this;
        for (int i = 0; i < cards.Length; i++)
        {
            int index = i;
            cards[i].onClick.AddListener(() => slingshot.SelectBird(index));
        }
        guideButton.onClick.AddListener(ToggleGuide);
        closeButton.onClick.AddListener(ToggleGuide);
        backdropButton.onClick.AddListener(ToggleGuide);
        guidePanel.SetActive(false);
        Loc.Changed += OnLanguage;
    }

    void OnDestroy() => Loc.Changed -= OnLanguage;

    Bird shown;

    void OnLanguage() { if (shown) powerText.text = Loc.T(shown.powerName); }

    public void ToggleGuide() { if (!GameModes.Instance.MenuOpen) guidePanel.SetActive(!guidePanel.activeSelf); }

    public void Show(int selected, Bird bird, int[] stock)
    {
        for (int i = 0; i < cards.Length; i++)
        {
            cardFrames[i].sprite = i == selected ? coinSelected : coin;
            cards[i].GetComponent<JuicyButton>().baseScale = i == selected ? 1.16f : 0.94f;
            bool left = stock[i] > 0;
            cardCounts[i].text = "x" + stock[i];
            cardCounts[i].color = left ? Color.white : new Color(1f, 0.5f, 0.45f);
            cardPortraits[i].color = left ? Color.white : new Color(0.3f, 0.3f, 0.4f, 0.55f);
            cardFrames[i].color = left ? Color.white : new Color(0.6f, 0.6f, 0.7f, 0.8f);
        }
        shown = bird;
        nameText.text = bird.displayName; // bird names stay in English
        nameText.color = Color.Lerp(bird.color, Color.white, 0.35f);
        powerText.text = Loc.T(bird.powerName);
    }
}
