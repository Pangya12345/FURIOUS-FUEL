using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>Game-feel for a button: springy hover and press, an idle bob, and a glint that sweeps across.</summary>
public class JuicyButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
    [Tooltip("Optional streak that slides over the button every few seconds. Parent it under a mask.")]
    public RectTransform glint;
    public float bob = 0f;
    public float phase;

    /// <summary>Base scale set by other UI code, e.g. to enlarge the selected bird card.</summary>
    [HideInInspector] public float baseScale = 1f;

    float scale = 1f, velocity, tilt;
    bool hover, down;
    Vector2 home;
    RectTransform rect;

    void Awake()
    {
        rect = (RectTransform)transform;
        home = rect.anchoredPosition;
    }

    void OnDisable()
    {
        hover = down = false;
        velocity = 0;
        scale = baseScale;
    }

    /// <summary>The idle bob swings around the current place, after code has moved the button.</summary>
    public void Moved() { if (rect) home = rect.anchoredPosition; }

    public void OnPointerEnter(PointerEventData e) => hover = true;
    public void OnPointerExit(PointerEventData e) => hover = down = false;
    public void OnPointerDown(PointerEventData e) => down = true;
    public void OnPointerUp(PointerEventData e) { down = false; velocity += 5f; }

    void Update()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.033f), t = Time.unscaledTime;
        float target = baseScale * (down ? 0.88f : hover ? 1.1f : 1f);
        velocity += (target - scale) * 420f * dt;
        velocity *= Mathf.Exp(-16f * dt);
        scale += velocity * dt;
        tilt = Mathf.Lerp(tilt, hover ? Mathf.Sin(t * 9f) * 2.5f : 0f, 1 - Mathf.Exp(-12f * dt));

        float stretch = Mathf.Clamp(velocity * 0.02f, -0.12f, 0.12f); // squash and stretch
        rect.localScale = new Vector3(scale * (1 - stretch), scale * (1 + stretch), 1);
        rect.localRotation = Quaternion.Euler(0, 0, tilt);
        if (bob > 0) rect.anchoredPosition = home + Vector2.up * (Mathf.Sin(t * 2.2f + phase) * bob);

        if (!glint) return;
        float cycle = Mathf.Repeat(t * 0.55f + phase * 0.13f, 2.2f); // sweeps for part of the cycle, then rests
        float width = rect.rect.width + glint.rect.width * 2;
        glint.anchoredPosition = new Vector2((Mathf.Clamp01(cycle) - 0.5f) * width, 0);
    }
}
