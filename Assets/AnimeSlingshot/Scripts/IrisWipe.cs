using System;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Cartoon scene change: a circle closes over the picture, the level loads behind it, and the circle opens again.</summary>
public class IrisWipe : MaskableGraphic
{
    const float CloseTime = 0.34f, HoldTime = 0.08f, OpenTime = 0.6f;
    const int Segments = 72;

    static IrisWipe instance;

    Action then;
    Func<bool> ready;
    Text waiting;
    float clock = -1f, open = 1f;
    bool closing;

    public static bool Busy => instance && instance.closing;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => instance = null;

    /// <summary>Closes the circle, waits until everything is ready, runs the action, and opens again. A second call while closing is ignored.</summary>
    public static void Play(Action action, Func<bool> ready = null)
    {
        if (Busy) return;
        if (!instance)
        {
            var go = new GameObject("Iris Wipe", typeof(Canvas));
            DontDestroyOnLoad(go);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var picture = new GameObject("Circle", typeof(RectTransform), typeof(CanvasRenderer));
            picture.transform.SetParent(go.transform, false);
            instance = picture.AddComponent<IrisWipe>();
            instance.color = new Color(0.09f, 0.04f, 0.17f);
            instance.raycastTarget = false;
            RectTransform rt = instance.rectTransform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }
        instance.then = action;
        instance.ready = ready;
        instance.closing = true;
        instance.clock = 0f;
        instance.enabled = true;
    }

    void Update()
    {
        if (clock < 0) return;
        clock += Mathf.Min(Time.unscaledDeltaTime, 0.05f); // a slow load must not swallow the opening
        if (closing)
        {
            float t = Mathf.Clamp01(clock / CloseTime);
            open = 1 - t * t * (3 - 2 * t);
            if (clock >= CloseTime + HoldTime)
            {
                bool wait = ready != null && !ready();
                ShowWaiting(wait && clock > CloseTime + 0.5f);
                if (wait) { SetVerticesDirty(); return; }
                closing = false;
                clock = 0f;
                Action action = then;
                then = null;
                action?.Invoke();
            }
        }
        else
        {
            float t = Mathf.Clamp01(clock / OpenTime);
            open = t * t;
            if (t >= 1) { clock = -1f; open = 1f; enabled = false; }
        }
        SetVerticesDirty();
    }

    void ShowWaiting(bool on)
    {
        if (on && !waiting)
        {
            var rt = new GameObject("Waiting", typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(transform, false);
            waiting = rt.gameObject.AddComponent<Text>();
            waiting.font = GameModes.Instance.openLabel.font;
            waiting.fontSize = Mathf.Max(18, Screen.height / 22);
            waiting.alignment = TextAnchor.MiddleCenter;
            waiting.horizontalOverflow = HorizontalWrapMode.Overflow;
            waiting.verticalOverflow = VerticalWrapMode.Overflow;
            waiting.raycastTarget = false;
        }
        if (waiting) waiting.enabled = on;
        if (on && waiting) waiting.text = Loc.T("GETTING THE LEVEL...");
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        if (open >= 1f) return;
        Rect r = rectTransform.rect;
        float far = r.size.magnitude * 0.5f + 2f, near = far * open;
        Color gold = new Color(1f, 0.78f, 0.25f);
        float rim = near + Mathf.Min(near, r.height * 0.012f);
        for (int i = 0; i <= Segments; i++)
        {
            float a = i * Mathf.PI * 2 / Segments;
            var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            Vector2 c = r.center;
            vh.AddVert(c + dir * near, gold, Vector2.zero);
            vh.AddVert(c + dir * rim, gold, Vector2.zero);
            vh.AddVert(c + dir * rim, color, Vector2.zero);
            vh.AddVert(c + dir * far * 1.05f, color, Vector2.zero);
            if (i == 0) continue;
            int s = i * 4 - 4;
            vh.AddTriangle(s, s + 1, s + 5); vh.AddTriangle(s, s + 5, s + 4);
            vh.AddTriangle(s + 2, s + 3, s + 7); vh.AddTriangle(s + 2, s + 7, s + 6);
        }
    }
}
