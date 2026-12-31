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
    bool adapting = true;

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
        rp.renderScale = Mathf.Clamp(Mathf.Sqrt(1600f * 900f / Mathf.Max(1, Screen.width * Screen.height)), Lowest, 1f); // a strong card climbs from here
        if (phone)
        {
            if (DropShading(rp)) rp.supportsCameraDepthTexture = false;
            LighterShadows(rp);
            rp.renderScale *= 0.85f;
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

        if (measured > Bad)
        {
            if (calm < 0) highest = Mathf.Max(Lowest, rp.renderScale / 1.06f); // the last step up was too much: do not try it again
            calm = 0;
            if (DropShading(rp)) rp.supportsCameraDepthTexture = false; // costs the most and shows the least
            else if (LighterShadows(rp)) { }
            else if (rp.renderScale > 0.8f * highest) rp.renderScale = Mathf.Max(Mathf.Max(Lowest, 0.8f * highest), rp.renderScale * Mathf.Clamp(Mathf.Sqrt(Good / measured), 0.7f, 0.92f));
            else if (rp.msaaSampleCount > 1) rp.msaaSampleCount = 1;
            else if (rp.renderScale > Lowest) rp.renderScale = Mathf.Max(Lowest, rp.renderScale * 0.88f);
        }
        else if (measured < Good && rp.renderScale < highest && ++calm >= 6) // patient on the way up, so it does not flicker between two settings
        {
            calm = -1;
            rp.renderScale = Mathf.Min(highest, rp.renderScale * 1.06f);
        }
        else if (calm < 0) calm = 0;
    }
}
