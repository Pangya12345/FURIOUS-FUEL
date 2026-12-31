using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>Keeps the game smooth on weak graphics: draws at a lower resolution, then without the costly extras, until the frame rate holds.</summary>
public class AutoQuality : MonoBehaviour
{
#if UNITY_WEBGL
    const float Good = 1f / 56f, Bad = 1f / 50f, Lowest = 0.5f; // browsers show 60 pictures a second, and anything uneven is easy to see
#else
    const float Good = 1f / 50f, Bad = 1f / 38f, Lowest = 0.55f;
#endif

    float highest = 1f;
    float least = Lowest;   // the fewest pixels allowed: a phone's small screen shows every missing one
    float floor;            // fewer pixels than this made the game no faster
    bool keepEdges;         // switching off the smooth edges made the game no faster
    bool adapting = true;

    // The last step down, to be undone if the next measurement is no faster: then something else holds the frame rate back,
    // such as an iPhone saving battery at 30 pictures a second, and fewer pixels would only make the game blurred.
    bool checking;
    float checkedFrom, scaleBefore;
    int edgesBefore;

    float measured, seconds;
    int frames, calm;

#if !UNITY_EDITOR // in the Editor this would change the project's own settings
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot() => DontDestroyOnLoad(new GameObject("Auto Quality", typeof(AutoQuality)));
#endif

#if UNITY_WEBGL && !UNITY_EDITOR
    /// <summary>A browser draws more slowly than the desktop game, so it starts with lighter shadows and edges and a sensible number of pixels.</summary>
    void Start()
    {
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset rp)) return;
        bool phone = Device.Touch;
        rp.supportsCameraOpaqueTexture = false; // nothing here looks through the picture, so the copy was wasted
        rp.msaaSampleCount = 2;
        rp.mainLightShadowmapResolution = 2048;
        rp.shadowCascadeCount = 1;
        rp.shadowDistance = 50f;
        LighterGlow();
        SceneManager.sceneLoaded += (_, _) => LighterGlow();
        if (phone) least = Mathf.Clamp(410f / Mathf.Max(1, Mathf.Min(Screen.width, Screen.height)), 0.45f, 1f); // never fewer than 410 rows of pixels: a phone's small screen shows every missing one
        rp.renderScale = Mathf.Clamp(Mathf.Sqrt(1600f * 900f / Mathf.Max(1, Screen.width * Screen.height)), least, 1f); // a strong card climbs from here
        if (phone)
        {
            if (DropShading(rp)) rp.supportsCameraDepthTexture = false;
            LighterShadows(rp);
            rp.renderScale = Mathf.Max(least, rp.renderScale * 0.85f);
        }
        Try(rp);
    }

    /// <summary>For measuring: "?q=scale:0.7,cascades:1,ink:0" at the end of the web address fixes these settings.</summary>
    void Try(UniversalRenderPipelineAsset rp)
    {
        string url = Application.absoluteURL;
        int at = url.IndexOf("?q=");
        if (at < 0) return;
        adapting = false;
        foreach (string part in url.Substring(at + 3).Split(','))
        {
            string[] pair = part.Split(':');
            if (pair.Length != 2 || !float.TryParse(pair[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) continue;
            switch (pair[0])
            {
                case "scale": rp.renderScale = Mathf.Clamp(v, 0.3f, 1f); break;
                case "msaa": rp.msaaSampleCount = (int)v; break;
                case "cascades": rp.shadowCascadeCount = Mathf.Clamp((int)v, 1, 4); break;
                case "shadows": rp.mainLightShadowmapResolution = (int)v; break;
                case "distance": rp.shadowDistance = v; break;
                case "ssao": if (v == 0 && DropShading(rp)) rp.supportsCameraDepthTexture = false; break;
                case "hdr": rp.supportsHDR = v != 0; break;
                case "ink": if (v == 0) withoutInk = true; break;
                case "post": if (v == 0) withoutPost = true; break;
                case "grass": if (v == 0) withoutGrass = true; break;
            }
        }
    }

    bool withoutInk, withoutPost, withoutGrass;

    void LateUpdate()
    {
        if (adapting || Time.frameCount % 30 != 0) return;
        if (withoutInk) foreach (Renderer r in FindObjectsByType<Renderer>()) foreach (Material m in r.sharedMaterials) if (m) m.SetShaderPassEnabled("SRPDefaultUnlit", false);
        if (withoutPost && Camera.main) Camera.main.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        if (withoutGrass && GameModes.Instance) GameModes.Instance.grassField.gameObject.SetActive(false);
    }
#endif

    /// <summary>The same glow from fewer and smaller pictures.</summary>
    static void LighterGlow()
    {
        foreach (Volume volume in FindObjectsByType<Volume>())
        {
            if (!volume.sharedProfile || !volume.sharedProfile.TryGet(out Bloom bloom)) continue;
            bloom.highQualityFiltering.Override(false);
            bloom.downscale.Override(BloomDownscaleMode.Quarter);
            bloom.maxIterations.Override(4);
        }
    }

    /// <summary>A smaller shadow picture for what is close. False if it was like that already.</summary>
    static bool LighterShadows(UniversalRenderPipelineAsset rp)
    {
        if (rp.shadowCascadeCount == 1 && rp.mainLightShadowmapResolution <= 1024) return false;
        rp.shadowCascadeCount = 1;
        rp.mainLightShadowmapResolution = 1024;
        rp.shadowDistance = 42f;
        return true;
    }

    /// <summary>Switches off the soft contact shading. False if it was off already.</summary>
    static bool DropShading(UniversalRenderPipelineAsset rp)
    {
        bool dropped = false;
        foreach (ScriptableRendererData data in rp.rendererDataList)
            foreach (ScriptableRendererFeature feature in data.rendererFeatures)
                if (feature && feature.isActive && feature.name == "ScreenSpaceAmbientOcclusion") { feature.SetActive(false); dropped = true; }
        return dropped;
    }

    void Update()
    {
        if (!adapting) return;
        float dt = Time.unscaledDeltaTime;
        if (Time.timeSinceLevelLoad < 1.5f || dt > 0.5f) { measured = seconds = frames = 0; return; } // loading, or the window was hidden
        seconds += dt;
        frames++;
        if (seconds < 1.5f) return;
        measured = seconds / frames;
        seconds = frames = 0;
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset rp)) return;

        if (checking)
        {
            checking = false;
            if (measured > checkedFrom * 0.95f) // no faster: put it back, and do not try that again
            {
                if (rp.renderScale < scaleBefore) floor = scaleBefore;
                if (rp.msaaSampleCount < edgesBefore) keepEdges = true;
                rp.renderScale = scaleBefore;
                rp.msaaSampleCount = edgesBefore;
                calm = 0;
                return;
            }
        }

        float lowest = Mathf.Max(least, floor);
        if (measured > Bad)
        {
            if (calm < 0) highest = Mathf.Max(lowest, rp.renderScale / 1.06f); // the last step up was too much: do not try it again
            calm = 0;
            if (DropShading(rp)) rp.supportsCameraDepthTexture = false; // costs the most and shows the least
            else if (LighterShadows(rp)) { }
            else if (rp.renderScale > Mathf.Max(lowest, 0.8f * highest) + 0.001f) StepDown(rp, Mathf.Max(lowest, 0.8f * highest, rp.renderScale * Mathf.Clamp(Mathf.Sqrt(Good / measured), 0.7f, 0.92f)), rp.msaaSampleCount);
            else if (rp.msaaSampleCount > 1 && !keepEdges) StepDown(rp, rp.renderScale, 1);
            else if (rp.renderScale > lowest + 0.001f) StepDown(rp, Mathf.Max(lowest, rp.renderScale * 0.88f), rp.msaaSampleCount);
        }
        else if (measured < Good && rp.renderScale < highest && ++calm >= 6) // patient on the way up, so it does not flicker between two settings
        {
            calm = -1;
            rp.renderScale = Mathf.Min(highest, rp.renderScale * 1.06f);
        }
        else if (calm < 0) calm = 0;
    }

    void StepDown(UniversalRenderPipelineAsset rp, float scale, int edges)
    {
        checking = true;
        checkedFrom = measured;
        scaleBefore = rp.renderScale;
        edgesBefore = rp.msaaSampleCount;
        rp.renderScale = scale;
        rp.msaaSampleCount = edges;
    }
}
