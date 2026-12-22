using UnityEngine;
using UnityEngine.UI;

/// <summary>Top-right window: the player on camera with the live tracking, and plain-language help when something is missing.</summary>
public class CameraPanel : MonoBehaviour
{
    public RawImage picture;
    public AspectRatioFitter shape;
    public Text message, caption, hint;
    public Image light;
    public Button actionButton, centerButton, switchButton;
    public Text actionLabel;

    Button screenButton;
    TrackerLink.CameraState described = (TrackerLink.CameraState)(-1);
    string describedIn;
    Color color;

    static readonly Color Good = new Color(0.45f, 1f, 0.6f), Waiting = new Color(1f, 0.85f, 0.35f), Bad = new Color(1f, 0.5f, 0.45f);
    static readonly Color Right = new Color(0.3f, 1f, 0.5f), Wrong = new Color(1f, 0.55f, 0.5f); // like the line in the picture

    void Awake()
    {
        actionButton.onClick.AddListener(Act);
        centerButton.onClick.AddListener(() => TrackerLink.Instance.Center());
        switchButton.onClick.AddListener(() => TrackerLink.Instance.NextCamera());
        // The dark window is one big ON button while the camera is off: easier to hit, above all with a thumb.
        var window = picture.transform.parent.GetComponent<Image>();
        window.raycastTarget = true;
        screenButton = window.gameObject.AddComponent<Button>();
        screenButton.transition = Selectable.Transition.None;
        screenButton.onClick.AddListener(Act);
        message.horizontalOverflow = HorizontalWrapMode.Wrap; // long words in some languages go onto another line
        message.rectTransform.offsetMin = new Vector2(10, 4);
        message.rectTransform.offsetMax = new Vector2(-10, -4);
        Localizer.Limit(hint, 380);
    }

    void Act()
    {
        var link = TrackerLink.Instance;
        if (link.State == TrackerLink.CameraState.NotInstalled) link.Install();
        else link.SetEnabled(!link.Enabled);
    }

    void LateUpdate()
    {
        var link = TrackerLink.Instance;
        if (!link) return;
        Texture2D view = link.View;
        picture.enabled = view;
        if (view)
        {
            picture.texture = view;
            shape.aspectRatio = (float)view.width / view.height;
        }

        if (link.State != described || Loc.Code != describedIn) // worked out again only when something changed, not in every frame
        {
            described = link.State;
            describedIn = Loc.Code;
            (string text, Color c) = Describe(link);
            color = c;
            if (message.text != text) { message.text = text; Localizer.Fit(message, 30); } // longer in some languages: shrinks to fit the window
        }
        message.color = color == Good ? Color.white : color;
        light.color = color * (color == Waiting ? 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * 6f) : 1f);
        bool tracking = link.State == TrackerLink.CameraState.Tracking;
        caption.text = Loc.T(tracking ? "TRACKING" : "CAMERA");
        string hintText = tracking ? Loc.T(link.Hint) : ""; // the tracker speaks English
        if (hint.text != hintText) { hint.text = hintText; Localizer.Fit(hint, 23); }
        hint.color = !link.Locked ? Color.white : link.Ready ? Right : Wrong;
        string action = Loc.T(link.State == TrackerLink.CameraState.NotInstalled ? "SET UP" : link.Enabled ? "OFF" : "ON");
        if (actionLabel.text != action) { actionLabel.text = action; Localizer.Fit(actionLabel, 18); }
        bool live = link.Enabled && link.State >= TrackerLink.CameraState.NoHands || link.State == TrackerLink.CameraState.Dark;
        centerButton.gameObject.SetActive(live);
        screenButton.interactable = !link.Enabled;
        switchButton.gameObject.SetActive(live || link.State == TrackerLink.CameraState.NoCamera);
    }

    /// <summary>A big line, and a small one under it, both in the player's language.</summary>
    static string Two(string big, string small) => Loc.T(big) + "\n<size=22>" + small + "</size>";

    static (string, Color) Describe(TrackerLink link)
    {
        bool web = Application.platform == RuntimePlatform.WebGLPlayer, phone = Application.isMobilePlatform;
        switch (link.State)
        {
            case TrackerLink.CameraState.Tracking: return ("", Good);
            case TrackerLink.CameraState.NoHands: return ("", Waiting); // the picture speaks for itself
            case TrackerLink.CameraState.Starting: return (Loc.T("STARTING THE CAMERA..."), Waiting);
            case TrackerLink.CameraState.Installing: return (Two("SETTING UP...", Loc.T("this takes a few minutes, once")), Waiting);
            case TrackerLink.CameraState.NotInstalled: return (Two("HAND CONTROL", Loc.F("press {0} once (needs internet), or use the mouse", Loc.T("SET UP"))), Waiting);
            case TrackerLink.CameraState.NoCamera: return (web
                ? Two("NO CAMERA", Loc.T("allow it next to the web address, or use the mouse")) : Two("NO CAMERA FOUND", Loc.T("plug one in - the mouse works too")), Bad);
            case TrackerLink.CameraState.Dark: return (Two("THE PICTURE IS BLACK", Loc.T("open the lens cover or switch camera")), Bad);
            case TrackerLink.CameraState.NoModel: return (Two("TRACKING FILES MISSING", Loc.T("connect to the internet once - the mouse works")), Bad);
            case TrackerLink.CameraState.Failed: return (Two("CAMERA UNAVAILABLE", Loc.T("the mouse works - see tracker/tracker.log")), Bad);
            default: return (web
                ? Two("PLAY WITH YOUR HANDS", (phone ? Loc.T("tap here to use your camera") : Loc.F("press {0} to use your camera", Loc.T("ON"))) + "\n"
                    + Loc.T(phone ? "the picture stays on your phone" : "the picture stays on your computer"))
                : Two("CAMERA OFF", Loc.T("playing with the mouse")), new Color(0.8f, 0.85f, 1f));
        }
    }
}
