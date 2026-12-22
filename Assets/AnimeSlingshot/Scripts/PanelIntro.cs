using UnityEngine;

/// <summary>A screen that eases in instead of popping up: it fades in, and its board (if it has one) grows from slightly smaller.
/// The dark layer behind it only fades, as it covers the whole screen. Runs on real time, so it also works while the game is paused.</summary>
[DisallowMultipleComponent]
public class PanelIntro : MonoBehaviour
{
    [Tooltip("Seconds the screen takes to appear.")]
    [Range(0.05f, 0.6f)] public float seconds = 0.2f;
    [Tooltip("Size it grows from, as a share of its full size.")]
    [Range(0.8f, 1f)] public float startScale = 0.94f;

    CanvasGroup group;
    Transform board;
    Vector3 size = Vector3.one;
    float age = -1f;

    /// <summary>Adds the effect to a screen; a copy made of it later appears the same way.</summary>
    public static void Add(GameObject screen)
    {
        if (screen && !screen.GetComponent<PanelIntro>()) screen.AddComponent<PanelIntro>();
    }

    void Awake()
    {
        group = GetComponent<CanvasGroup>();
        if (!group) group = gameObject.AddComponent<CanvasGroup>();
        board = transform.Find("Board");
        if (board) size = board.localScale;
    }

    void OnEnable()
    {
        age = 0f;
        if (group) group.alpha = 0f; // invisible from the first picture on, not only after the first update
    }

    void OnDisable() // left whole, so it never stays half visible
    {
        if (group) group.alpha = 1f;
        if (board) board.localScale = size;
    }

    void LateUpdate()
    {
        if (age < 0f) return;
        age += Time.unscaledDeltaTime;
        float t = Mathf.Clamp01(age / seconds), ease = 1f - (1f - t) * (1f - t) * (1f - t); // cubic ease-out
        group.alpha = ease;
        if (board) board.localScale = size * Mathf.LerpUnclamped(startScale, 1f, ease);
        if (t >= 1f) age = -1f;
    }
}
