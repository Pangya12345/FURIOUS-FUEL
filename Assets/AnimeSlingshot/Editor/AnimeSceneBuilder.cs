using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using Object = UnityEngine.Object;

/// <summary>
/// Builds every generated asset and the playable scene from code.
/// Re-running overwrites the generated meshes, materials, prefabs and the AnimeSlingshot scene.
/// </summary>
public static partial class AnimeSceneBuilder
{
    const string Root = "Assets/AnimeSlingshot";
    public const string ScenePath = Root + "/AnimeSlingshot.unity";
    const float FortZ = AnimeLandscape.FortZ;

    static readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();
    static Shader toon, fx;
    static PhysicsMaterial grip;
    static float toughness = 1f; // scales how hard blocks are to break in the stage being built
    static float density = 1f;   // scales how heavy its stone is

    // Materials
    static Material iron, ground, grass, honey, darkWood, plank, stone, crystal, roof, gold, log, logLight, bark, slingWood, cloth, leather;
    static Material orange, black, white, mouth, tongue, sweat, smoke, mountainNear, mountainFar, foothill, splinter, crystalChip, stoneChip;
    static Material[] leaves;
    static Material groundSnow, grassSnow, pine, snow, rock, cragStone, lanternGlow, skyDay, skyNight, skyMountain, fxPool, fxSnow, fxShaft;
    static Light sunLight;
    static MeshRenderer terrainRenderer;
    static GrassField grassField;
    static List<MeshRenderer> spireRoots;
    static GameObject sunShafts, meadow, nightProps, alpineProps, petalsFx, firefliesFx, snowFx;
    const float MesaHeight = 3.2f;
    static Material fxGlow, fxStar, fxRing, fxPetal, fxTrail, fxWing, fxBand, fxWind;

    /// <summary>A recompile during play wipes the running game's state, so leave play mode cleanly instead.</summary>
    [InitializeOnLoadMethod]
    static void StopPlayOnRecompile() => AssemblyReloadEvents.beforeAssemblyReload += () => { if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode(); };

    [MenuItem("Tools/Anime Slingshot/Rebuild Scene")]
    public static void Build()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("Exit play mode before rebuilding."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        foreach (string d in new[] { "Meshes", "Materials", "Prefabs", "Portraits", "Animations" })
            if (!AssetDatabase.IsValidFolder(Root + "/" + d)) AssetDatabase.CreateFolder(Root, d);
        meshes.Clear();

        ShaderUtil.allowAsyncCompilation = false; // portraits and photos must not catch half-compiled shaders
        MakeMaterials();
        StartPalette();
        grip = Save(new PhysicsMaterial("Grip") { staticFriction = 0.9f, dynamicFriction = 0.75f, bounciness = 0f }, Root + "/Materials/Grip.physicMaterial");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        ConfigurePipeline();
        BuildLightingAndSky();
        BuildLandscape();
        BuildNightProps();
        BuildAlpineProps();
        BuildBeach();
        GameObject[] stages = BuildStages();
        ContactShading(false);
        sunLight.shadows = LightShadows.None;
        Bird[] birds = Birds().Select(BuildBirdPrefab).ToArray();
        sunLight.shadows = LightShadows.Soft;
        ContactShading(true);
        BuildCamera();
        BuildPost();
        var hud = BuildHud();
        BuildVfx();
        BuildAirParticles();
        SlingshotController sling = BuildSlingshot(birds);
        BuildBirdUi(hud, birds).slingshot = sling;
        BuildWildlife(sling);
        SavePalette(); // before the levels are photographed
        BuildModes(hud, stages, sling, birds);

        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) }
            .Concat(EditorBuildSettings.scenes.Where(s => s.path != ScenePath)).ToArray();
        PlayerSettings.productName = "FURIOUS FUEL";
        PlayerSettings.runInBackground = true;
        AssetDatabase.SaveAssets();
        ShaderUtil.allowAsyncCompilation = true;
        Debug.Log($"Anime Slingshot scene built: {ScenePath}");
    }

    // ------------------------------------------------------------------ assets

    /// <summary>Overwrites in place so GUIDs, and references from user-made scenes, survive a rebuild.</summary>
    static T Save<T>(T asset, string path) where T : Object
    {
        if (asset is Mesh fresh) MeshPacker.Pack(fresh);
        var old = AssetDatabase.LoadAssetAtPath<T>(path);
        if (!old) { AssetDatabase.CreateAsset(asset, path); return asset; }
        if (old is Mesh stale) stale.Clear(false); // otherwise the old bone weights survive the copy
        asset.name = old.name;
        EditorUtility.CopySerialized(asset, old);
        EditorUtility.SetDirty(old);
        Object.DestroyImmediate(asset);
        return old;
    }

    static Mesh M(string key, Func<MeshKit> make)
    {
        if (!meshes.TryGetValue(key, out Mesh m)) meshes[key] = m = Save(make().ToMesh(key), $"{Root}/Meshes/{key}.asset");
        return m;
    }

    static Color Hex(string h) { ColorUtility.TryParseHtmlString("#" + h, out Color c); return c; }

    static readonly string[] Inked = { "Bird", "Tung", "Boneca", "Eye", "Beak", "Mouth", "Tongue", "Sweat", "Patapim", "Tralalero", "Tnt" };

    static Material Toon(string name, Color color, float outline = 2f, Action<Material> tweak = null)
    {
        var m = new Material(toon) { name = name };
        m.SetColor("_BaseColor", color);
        // Ink only on the cast, and thin; the scenery is shaped by light instead.
        outline = Inked.Any(name.StartsWith) ? outline * 0.5f : 0;
        m.SetFloat("_OutlineWidth", outline);
        if (outline <= 0) m.SetShaderPassEnabled("SRPDefaultUnlit", false);
        tweak?.Invoke(m);
        return Save(m, $"{Root}/Materials/{name}.mat");
    }

    static Action<Material> Pattern(int id, string a, string b = null, float scale = 1f, Action<Material> more = null) => m =>
    {
        m.SetFloat("_Pattern", id);
        m.SetColor("_PatternColor", Hex(a));
        if (b != null) m.SetColor("_PatternColor2", Hex(b));
        m.SetFloat("_PatternScale", scale);
        more?.Invoke(m);
    };

    static Material Fx(string name, int shape, Color hdr, bool additive, float tiling = 1, float scroll = 0, float aspect = 1)
    {
        var m = new Material(fx) { name = name };
        m.SetFloat("_Shape", shape);
        m.SetColor("_Color", hdr);
        m.SetFloat("_Dst", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
        m.SetFloat("_Tiling", tiling);
        m.SetFloat("_Scroll", scroll);
        m.SetFloat("_DotAspect", aspect);
        return Save(m, $"{Root}/Materials/{name}.mat");
    }

    static void Shade(Material m, string shadow, string deep)
    {
        m.SetColor("_ShadowColor", Hex(shadow));
        m.SetColor("_DeepShadowColor", Hex(deep));
    }

    static void MakeMaterials()
    {
        toon = Shader.Find("AnimeSlingshot/Toon");
        fx = Shader.Find("AnimeSlingshot/FX");
        if (!toon || !fx) throw new InvalidOperationException("Anime Slingshot shaders failed to import.");

        Action<Material> flatGround = m => { Shade(m, "8494A8", "6C7C98"); m.SetFloat("_RimStrength", 0.15f); m.SetFloat("_Threshold", 0.55f); };
        ground = Toon("Ground", Hex("7C9A3E"), 0, Pattern(3, "B98A5C", "A3A24A", 1, flatGround));
        grass = Toon("Grass", Hex("93A845"), 0, m =>
        {
            flatGround(m);
            m.SetFloat("_Wind", 0.1f);
            m.SetFloat("_Cull", 0);
        });
        groundSnow = Toon("GroundSnow", Hex("F2F3F8"), 0, Pattern(3, "A79CA4", "DCE2F0", 1, m => { flatGround(m); Shade(m, "8C9CC8", "7484B4"); }));
        grassSnow = Toon("GrassSnow", Hex("C9BFB0"), 0, m => { flatGround(m); m.SetFloat("_Wind", 0.14f); m.SetFloat("_Cull", 0); });
        pine = Toon("Pine", Hex("3F6650"), 2.2f, Pattern(7, "28483F", "68835A", 1, m => { Shade(m, "8090A8", "64748F"); m.SetFloat("_Cull", 0); m.SetFloat("_Wind", 0.05f); }));
        snow = Toon("Snow", Hex("EEF0F6"), 1.8f, m => { Shade(m, "94A6D0", "7C8EC0"); m.SetFloat("_Cull", 0); });
        rock = Toon("MesaRock", Hex("8F8078"), 2.4f, Pattern(2, "4E444A", "F4F5FA", 0.8f, m => { Shade(m, "8C86A0", "6E6888"); m.SetFloat("_SnowBias", 0.22f); }));
        cragStone = Mountain("Crags", "7E726E", "ECEEF6", 0.95f, 0.5f, 1.3f);
        lanternGlow = Toon("PathLantern", Hex("FFC56B"), 2, m => m.SetColor("_EmissionColor", new Color(2.8f, 1.35f, 0.35f)));
        honey = Toon("HoneyWood", Hex("C9975A"), 2, Pattern(1, "7E5230"));
        plank = Toon("PlankWood", Hex("B4824E"), 2, Pattern(1, "6C452A"));
        darkWood = Toon("DarkWood", Hex("7C5140"), 2, Pattern(1, "452A22"));
        stone = Toon("MossyStone", Hex("AAA69E"), 2, Pattern(2, "5C5856", "7C8A44"));
        crystal = Toon("Crystal", new Color(0.30f, 0.92f, 1f, 0.24f), 0, Pattern(6, "E8FFFF", null, 1, m =>
        {
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetColor("_EmissionColor", new Color(0.08f, 0.5f, 0.62f));
            m.SetFloat("_RimStrength", 1.6f);
            m.SetFloat("_RimSize", 0.5f);
            m.renderQueue = (int)RenderQueue.Transparent;
        }));
        roof = Toon("RoofTiles", Hex("3E6C86"), 2.4f, Pattern(5, "223E56", null, 1, m => { m.SetFloat("_SpecStrength", 0.5f); m.SetFloat("_SpecSize", 0.6f); }));
        iron = Toon("IronPlate", Hex("59616E"), 2, Pattern(2, "3A3F49", "8A5A3C", 0.9f, m => { m.SetFloat("_SpecStrength", 0.9f); m.SetFloat("_SpecSize", 0.35f); }));
        gold = Toon("Gold", Hex("FFC93C"), 2, m => { m.SetFloat("_SpecStrength", 1); m.SetFloat("_SpecSize", 0.4f); });
        log = Toon("TungWood", Hex("CF9A62"), 2.4f, Pattern(1, "85532F", null, 2.2f, m => Shade(m, "A5808C", "8C6C80")));
        logLight = Toon("TungCut", Hex("F2CF96"), 1.5f, Pattern(1, "B9814A", null, 2f));
        bark = Toon("Bark", Hex("8A5B45"), 2, Pattern(1, "5A3433"));
        slingWood = Toon("SlingWood", Hex("B8733F"), 2.4f, Pattern(1, "6E3A22", null, 1.8f, m => m.SetFloat("_RimStrength", 0.9f)));
        cloth = Toon("ClothWrap", Hex("F5E9D2"), 2, Pattern(4, "D8433B", null, 1.6f));
        leather = Toon("Leather", Hex("7E3B2A"), 2);

        orange = Toon("BeakOrange", Hex("F28A1C"), 2);
        black = Toon("Ink", Hex("1B1220"), 0, m => m.SetFloat("_RimStrength", 0));
        white = Toon("EyeWhite", Hex("FFFFFF"), 1.8f, m => { Shade(m, "D9DDF2", "C5CBEA"); m.SetFloat("_RimStrength", 0); m.SetColor("_EmissionColor", new Color(0.12f, 0.12f, 0.12f)); });
        mouth = Toon("MouthRed", Hex("7A1B2B"), 1.5f, m => m.SetFloat("_RimStrength", 0));
        tongue = Toon("Tongue", Hex("FF7B86"), 1);
        sweat = Toon("Sweat", Hex("7FE3FF"), 1.4f, m => m.SetColor("_EmissionColor", new Color(0.1f, 0.3f, 0.4f)));

        MakeLevelMaterials();
        leaves = new[]
        {
            Leaf("LeavesEmerald", "71913F", "48703C", "A9B04C"), Leaf("LeavesTeal", "527F4C", "3A6248", "86A052"),
            Leaf("LeavesLime", "D08A3A", "B0602E", "ECB452"), Leaf("LeavesSakura", "F2A3BC", "D97C9E", "FFD0DC"),
        };
        smoke = Fx("SmokePuff", 8, new Color(1f, 0.95f, 0.9f), false);
        Material Debris(string name, Color color)
        {
            var m = new Material(Shader.Find("AnimeSlingshot/Debris")) { name = name };
            m.SetColor("_BaseColor", color);
            return Save(m, $"{Root}/Materials/{name}.mat");
        }
        splinter = Debris("Splinter", Hex("D9A260"));
        crystalChip = Debris("CrystalChip", new Color(0.55f, 1.25f, 1.45f));
        stoneChip = Debris("StoneChip", Hex("AAA69E"));
        mountainNear = Mountain("MountainNear", "6F7468", "E8EAF2", 0.55f, 0.75f, 0.6f);
        mountainFar = Mountain("MountainFar", "7C7F88", "F2F4FA", 0.9f, 0.6f, 0.4f);
        foothill = Mountain("Foothills", "5C6844", "86904E", 0.5f, 0.2f, 1.6f);

        fxGlow = Fx("FxGlow", 0, new Color(3, 3, 3), true);
        fxStar = Fx("FxStar", 1, new Color(2.2f, 2.2f, 2.2f), false);
        fxRing = Fx("FxRing", 2, new Color(2, 2, 2), true);
        fxPetal = Fx("FxPetal", 4, new Color(1.1f, 1.1f, 1.1f), false);
        fxTrail = Fx("FxTrail", 5, new Color(3.2f, 3.2f, 3.2f), true);
        fxWing = Fx("FxWingTrail", 6, new Color(1.6f, 1.6f, 1.6f), true);
        fxBand = Fx("FxBand", 6, new Color(1.9f, 1.9f, 1.9f), false);
        fxPool = Fx("FxLanternPool", 0, new Color(1.1f, 0.5f, 0.15f, 0.55f), true);
        fxSnow = Fx("FxSnow", 0, new Color(1.4f, 1.45f, 1.5f), false);
        fxShaft = Fx("FxSunShaft", 7, new Color(1f, 0.8f, 0.5f, 0.09f), true);
        fxWind = Fx("FxWind", 0, new Color(1.3f, 1.3f, 1.3f), true);
    }

    /// <param name="snow">How much of the gentle slopes the cover colour takes.</param>
    /// <param name="line">Height in hundreds of metres above which cover gets more likely.</param>
    static Material Mountain(string name, string rockColor, string cover, float snow, float line, float scale) => Toon(name, Hex(rockColor), 0, m =>
    {
        Shade(m, "8A90A8", "6A7090");
        m.SetFloat("_Pattern", 8);
        m.SetColor("_PatternColor", new Color(0, 0, 0, line));
        Color c = Hex(cover);
        c.a = snow;
        m.SetColor("_PatternColor2", c);
        m.SetFloat("_PatternScale", scale);
        m.SetFloat("_RimStrength", 0);
    });

    static Material Leaf(string name, string baseColor, string dark, string light) => Toon(name, Hex(baseColor), 2.2f, Pattern(7, dark, light, 1, m =>
    {
        Shade(m, "8C92A8", "6C7494");
        m.SetFloat("_Cull", 0);
        m.SetFloat("_Wind", 0.12f);
        m.SetFloat("_Softness", 0.03f);
    }));

    // ------------------------------------------------------------------ scene helpers

    static GameObject Empty(string name, Transform parent = null, Vector3 pos = default)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        return go;
    }

    static GameObject Part(string name, Transform parent, Mesh mesh, Material mat, Vector3 pos = default, Vector3 euler = default, Vector3? scale = null)
    {
        var go = Empty(name, parent, pos);
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale ?? Vector3.one;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        return go;
    }

    static Mesh Ball() => M("Ball", () => MeshKit.Sphere());

    static Mesh BoxMesh(Vector3 s, float bevel = 0.045f) =>
        M(FormattableString.Invariant($"Box_{s.x:0.00}x{s.y:0.00}x{s.z:0.00}"), () => MeshKit.Box(s, bevel));

    static GameObject Block(Transform parent, Material mat, Destructible.Kind kind, Vector3 size, float x, float bottom, float z)
    {
        var go = Part(kind.ToString(), parent, BoxMesh(size), mat, new Vector3(x, bottom + size.y * 0.5f, z));
        go.AddComponent<BoxCollider>().size = size;
        float volume = size.x * size.y * size.z;
        switch (kind)
        {
            case Destructible.Kind.Wood: Body(go, Mathf.Max(1.6f, volume * 1.5f), kind, 42f, 50); break;
            case Destructible.Kind.Glass: Body(go, 1f, kind, 6f, 100); break;
            default: Body(go, Mathf.Max(1.5f, volume * 5f) * density, kind, 0f, 0); break;
        }
        return go;
    }

    static void Body(GameObject go, float mass, Destructible.Kind kind, float breakImpulse, int score)
    {
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = mass;
        rb.solverIterations = 30;
        rb.solverVelocityIterations = 8;
        rb.maxDepenetrationVelocity = 2f;
        rb.sleepThreshold = 0.02f;
        go.GetComponents<Collider>().ToList().ForEach(c => c.sharedMaterial = grip);
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        var d = go.AddComponent<Destructible>();
        d.kind = kind;
        d.breakImpulse = breakImpulse * toughness;
        d.score = score;
    }

    // ------------------------------------------------------------------ world

    static void ConfigurePipeline()
    {
        // Applies to the project's active (PC) pipeline asset.
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset rp))
            throw new InvalidOperationException("This scene needs the Universal Render Pipeline.");
        rp.shadowDistance = 85f;
        rp.msaaSampleCount = 4;
        var so = new SerializedObject(rp);
        so.FindProperty("m_MainLightShadowmapResolution").intValue = 4096;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(rp);
        foreach (var data in rp.rendererDataList)
        {
            if (!data) continue;
            foreach (var f in data.rendererFeatures)
            {
                if (!f || f.GetType().Name != "ScreenSpaceAmbientOcclusion") continue;
                // Composited after opaques, so the custom shader needs no extra keywords.
                var ao = new SerializedObject(f);
                SerializedProperty P(string n) => ao.FindProperty("m_Settings." + n);
                P("AfterOpaque").boolValue = true;
                P("Source").intValue = 0; // depth only
                P("Intensity").floatValue = 1.1f;
                P("Radius").floatValue = 0.45f;
                P("Falloff").floatValue = 70f;
                ao.ApplyModifiedPropertiesWithoutUndo();
                f.SetActive(true);
                EditorUtility.SetDirty(f);
            }
            EditorUtility.SetDirty(data);
        }
    }

    static readonly Vector4 SunDay = new Vector4(-0.31f, 0.25f, 0.92f, 0), SunNight = new Vector4(-0.25f, 0.28f, 0.93f, 0), SunMountain = new Vector4(-0.27f, 0.2f, 0.94f, 0);

    /// <summary>Contact shading is tuned for the scene scale and looks dirty on close-up portraits.</summary>
    static void ContactShading(bool on)
    {
        foreach (var data in ((UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline).rendererDataList)
            foreach (var f in data.rendererFeatures)
                if (f && f.GetType().Name == "ScreenSpaceAmbientOcclusion") f.SetActive(on);
    }

    static void BuildLightingAndSky()
    {
        var sun = Empty("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = Hex("FFEEC2");
        sun.intensity = 1.25f;
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = 1f;
        sun.transform.rotation = Quaternion.LookRotation(new Vector3(0.72f, -0.78f, 0.42f));

        Material Sky(string name, string zenith, string mid, string low, string horizon, Action<Material> tweak = null)
        {
            var m = new Material(Shader.Find("AnimeSlingshot/Sky")) { name = name };
            m.SetColor("_Zenith", Hex(zenith));
            m.SetColor("_Mid", Hex(mid));
            m.SetColor("_Low", Hex(low));
            m.SetColor("_Horizon", Hex(horizon));
            tweak?.Invoke(m);
            return Save(m, $"{Root}/Materials/{name}.mat");
        }
        skyDay = Sky("AnimeSky", "2F6AA8", "6FA8CE", "F0D2A8", "FFD9A0", m =>
        {
            m.SetVector("_SunDir", SunDay);
            m.SetColor("_SunColor", new Color(4.5f, 3.1f, 1.7f));
            m.SetColor("_CloudColor", new Color(1.5f, 1.32f, 1.1f));
            m.SetColor("_CloudDark", Hex("8F9DB8"));
            m.SetFloat("_Cover", 0.58f);
        });
        skyNight = Sky("AnimeSkyNight", "060A22", "101F4C", "28447E", "48639C", m =>
        {
            m.SetFloat("_Stars", 1);
            m.SetFloat("_Disc", 0.9992f);
            m.SetColor("_Aurora", new Color(0.1f, 0.9f, 0.6f, 0.5f));
            m.SetVector("_SunDir", SunNight);
            m.SetColor("_SunColor", new Color(1.5f, 1.7f, 2.1f));
            m.SetColor("_CloudColor", new Color(0.42f, 0.5f, 0.74f));
            m.SetColor("_CloudDark", Hex("18244E"));
            m.SetFloat("_Cover", 0.4f);
        });
        skyMountain = Sky("AnimeSkyMountain", "2E4C8E", "7E94CC", "F3B4A6", "FFD3A4", m =>
        {
            m.SetVector("_SunDir", SunMountain);
            m.SetColor("_SunColor", new Color(5f, 2.7f, 1.2f));
            m.SetColor("_CloudColor", new Color(1.75f, 1.12f, 0.9f));
            m.SetColor("_CloudDark", Hex("7C7DB0"));
            m.SetFloat("_Cover", 0.64f);
        });
        sunLight = sun;
        RenderSettings.skybox = skyDay;
        RenderSettings.sun = sun;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Hex("A8C4E8");
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = Hex("BFE6F2");
        RenderSettings.fogStartDistance = 45f;
        RenderSettings.fogEndDistance = 330f;

        // Neutral light until a mode is shown; portraits are taken before that.
        foreach (string g in new[] { "_StageTint", "_AmbientSky", "_AmbientGround" }) Shader.SetGlobalColor(g, Color.white);
        foreach (string g in new[] { "_SunHaze", "_HazeSun", "_Mist" }) Shader.SetGlobalVector(g, Vector4.zero);
    }

    static void NoShadow(GameObject go)
    {
        var r = go.GetComponent<MeshRenderer>();
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    static MeshKit MountainRing(float radius, float depth, float low, float high, float seed, float valley = 1)
    {
        const int Columns = 520, Rows = 30;
        var k = new MeshKit();
        float Ridge(float x, float y)
        {
            float sum = 0, amp = 0.55f;
            for (int o = 0; o < 5; o++)
            {
                float q = 1 - Mathf.Abs(Mathf.PerlinNoise(x + seed + o * 17, y + 3.3f + o * 9) * 2 - 1);
                sum += Mathf.Pow(Mathf.Max(0, q), 1.4f) * amp; // the noise sometimes goes a hair beyond 0 to 1
                amp *= 0.5f;
                x *= 2.1f; y *= 2.1f;
            }
            return sum;
        }
        Vector3 P(float a, float w)
        {
            float summit = Ridge(a * 3.4f, 0);
            float h = Mathf.Lerp(low, high, summit * 1.05f) * Mathf.Lerp(valley, 1, Mathf.SmoothStep(0, 1, Mathf.Abs(a + 0.08f) / 0.75f)) * Mathf.Pow(Mathf.Max(0, w), 1.1f) * (0.72f + 0.45f * Ridge(a * radius * 0.03f, w * 2.2f));
            float r = radius + depth * w + (Ridge(a * radius * 0.022f + 5, w * 1.4f) - 0.5f) * depth * 0.5f;
            return new Vector3(Mathf.Sin(a) * r, h - 25f, Mathf.Cos(a) * r);
        }
        for (int j = 0; j <= Rows; j++)
            for (int i = 0; i <= Columns; i++)
            {
                float a = Mathf.Lerp(-2.4f, 2.4f, i / (float)Columns), w = j / (float)Rows;
                Vector3 da = P(a + 0.003f, w) - P(a - 0.003f, w), dw = P(a, w + 0.015f) - P(a, Mathf.Max(0, w - 0.015f));
                Vector3 n = Vector3.Cross(da, dw);
                if (Vector3.Dot(n, P(a, w)) > 0) n = -n;
                k.Vert(P(a, w), n, Vector2.zero);
            }
        for (int j = 0; j < Rows; j++)
            for (int i = 0; i < Columns; i++)
            {
                int a = j * (Columns + 1) + i;
                k.Quad(a, a + 1, a + Columns + 2, a + Columns + 1);
            }
        return k;
    }

    static void BuildLandscape()
    {
        inland = Empty("Landscape");
        var land = inland.transform;
        var terrain = Part("Hills", land, M("Hills", () => MeshKit.Surface(new Rect(-120, -40, 240, 220), 150, 138, AnimeLandscape.Height, AnimeLandscape.Dirt)), ground);
        terrain.AddComponent<MeshCollider>().sharedMesh = terrain.GetComponent<MeshFilter>().sharedMesh;
        NoShadow(Part("Mountains Near", land, M("MountainsNear", () => MountainRing(300, 80, 45, 120, 3, 0.42f)), mountainNear));
        NoShadow(Part("Foothills", land, M("Foothills", () => MountainRing(185, 60, 30, 72, 41, 0.3f)), foothill));
        NoShadow(Part("Mountains Far", land, M("MountainsFar", () => MountainRing(470, 110, 80, 190, 21, 0.5f)), mountainFar));
        terrainRenderer = terrain.GetComponent<MeshRenderer>();
        meadow = Empty("Meadow Trees", land);

        var field = Empty("Grass Field", land);
        field.SetActive(false);
        grassField = field.AddComponent<GrassField>();
        grassField.material = grass;
        field.SetActive(true);

        for (int i = 0; i < 3; i++)
        {
            int s = i;
            // From near to far: fewer but larger leaves, so a distant forest is as full and much quicker to draw.
            foreach (var (name, count, leaf) in new[] { ("Crown", 260, 0.18f), ("CrownMid", 140, 0.245f), ("CrownFar", 44, 0.42f) })
                M(name + i, () => new MeshKit()
                    .Add(MeshKit.Leaves(5 + s, 11, new Vector3(1.6f, 0.75f, 1.5f), 0.7f, 1f, count, leaf), Vector3.zero)
                    .Add(MeshKit.Leaves(15 + s, 6, new Vector3(0.9f, 0.5f, 0.85f), 0.6f, 0.85f, count * 9 / 10, leaf), new Vector3(0.2f - s * 0.2f, 1.2f, 0)));
        }
        M("Trunk", () => new MeshKit()
            .Add(MeshKit.Tube(new[] { new Vector3(0, -0.4f, 0), new Vector3(0.05f, 0.8f, 0), new Vector3(-0.1f, 1.9f, 0.05f), new Vector3(0.05f, 3.1f, 0) }, new[] { 0.42f, 0.25f, 0.2f, 0.16f }), Vector3.zero)
            .Add(MeshKit.Tube(new[] { new Vector3(-0.05f, 1.7f, 0), new Vector3(0.5f, 2.3f, -0.1f), new Vector3(0.9f, 3f, -0.1f) }, new[] { 0.14f, 0.11f, 0.08f }), Vector3.zero));
        M("Bush", () => MeshKit.Leaves(44, 6, new Vector3(0.65f, 0.22f, 0.5f), 0.32f, 0.5f, 120, 0.11f));
        M("Rock", () => MeshKit.Crag(51, 15, new Vector3(0.95f, 0.6f, 0.8f)));
        M("Rock2", () => MeshKit.Crag(58, 12, new Vector3(0.8f, 0.8f, 0.95f)));
        for (int i = 0; i < 3; i++) { int s = i; M("Spire" + i, () => MeshKit.Crag(70 + s * 3, 22, new Vector3(2.4f, 7.5f, 2.2f), 0.075f, 64)); }

        var rng = new System.Random(23);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        // Hand-placed frame around the view, then a scattered forest on the hills.
        Tree(meadow.transform, -8.6f, 9f, 1.15f, 3, 0); Tree(meadow.transform, 10.5f, 13f, 1.25f, 0, 1); Tree(meadow.transform, -12f, 19f, 1.3f, 2, 2);
        Tree(meadow.transform, 12.5f, 25f, 1.2f, 3, 0); Tree(meadow.transform, -11f, 35f, 1.35f, 1, 1); Tree(meadow.transform, 11.5f, 39f, 1.5f, 0, 2); Tree(meadow.transform, -6.5f, 43f, 1.6f, 3, 0);
        var spots = new List<Vector2>();
        for (int tries = 0; tries < 900 && spots.Count < 75; tries++)
        {
            var p = new Vector2(R(-75, 75), R(0, 115));
            if (Mathf.Abs(p.x) < 16 && p.y < FortZ + 16) continue;
            if (spots.Any(q => (q - p).sqrMagnitude < 28)) continue;
            spots.Add(p);
            Tree(meadow.transform, p.x, p.y, R(1.1f, 2f), rng.Next(10) < 2 ? 3 : rng.Next(3), rng.Next(3));
        }
        for (int i = 0; i < 46; i++)
        {
            float x = R(5.5f, 24f) * (rng.Next(2) * 2 - 1), z = R(0, 50);
            if (AnimeLandscape.Dirt(x, z) > 0.1f) continue;
            bool isRock = i % 3 == 0;
            Part(isRock ? "Rock" : "Bush", meadow.transform, meshes[isRock ? (i % 2 == 0 ? "Rock" : "Rock2") : "Bush"], isRock ? stone : leaves[rng.Next(4)],
                new Vector3(x, AnimeLandscape.Height(x, z) + 0.15f, z), new Vector3(0, R(0, 360), 0), Vector3.one * R(0.7f, 1.5f));
        }

        // Weathered stone spires framing the valley.
        var spires = new[] { new Vector4(-27, 44, 1.1f, 0), new Vector4(-33, 49, 1.7f, 1), new Vector4(-38, 41, 0.9f, 2), new Vector4(30, 52, 1.9f, 2), new Vector4(36, 47, 1.3f, 0), new Vector4(25, 58, 1f, 1), new Vector4(-21, 66, 1.2f, 2), new Vector4(48, 70, 2.3f, 1), new Vector4(-55, 74, 2.4f, 0) };
        spireRoots = new List<MeshRenderer>();
        foreach (Vector4 p in spires)
            spireRoots.Add(Part("Spire", land, meshes["Spire" + (int)p.w], stone, new Vector3(p.x, AnimeLandscape.Height(p.x, p.y) + 3.2f * p.z, p.y), new Vector3(p.x % 7, p.x * 41, p.y % 6 - 3), Vector3.one * p.z).GetComponent<MeshRenderer>());

        // Rope fence along both sides of the path.
        foreach (int side in new[] { -1, 1 })
            for (int i = 0; i < 6; i++)
            {
                float z = 5.5f + i * 2.6f;
                Part("Fence Post", land, M("Post", () => MeshKit.Cylinder(0.1f, 0.085f, 0.95f, 10)), darkWood, new Vector3(side * 5f, -0.05f, z), new Vector3(0, i * 40, side * 2));
                if (i == 5) continue;
                for (int rail = 0; rail < 2; rail++)
                    Part("Fence Rail", land, BoxMesh(new Vector3(0.07f, 0.11f, 2.75f), 0.02f), plank, new Vector3(side * 5f, 0.4f + rail * 0.34f, z + 1.3f), new Vector3(0, 0, 0));
            }
    }

    /// <summary>Lanterns with pools of light along the path (night mode).</summary>
    static void BuildNightProps()
    {
        nightProps = Empty("Night Lanterns");
        Mesh pool = M("GlowQuad", () =>
        {
            var k = new MeshKit();
            for (int i = 0; i < 4; i++) k.Vert(new Vector3(i % 2 - 0.5f, 0, i / 2 - 0.5f), Vector3.up, new Vector2(i % 2, i / 2));
            k.Quad(0, 1, 3, 2);
            return k;
        });
        sunShafts = Empty("Sun Shafts");
        for (int i = 0; i < 7; i++)
        {
            float shade = i / 7f; // vertex red only desynchronises the shimmer
            Mesh shaft = M("SunShaft" + i, () =>
            {
                var k = new MeshKit();
                for (int q = 0; q < 4; q++) k.Vert(new Vector3(q % 2 - 0.5f, q / 2, 0), Vector3.back, new Vector2(q % 2, q / 2), new Color(0.9f + shade * 0.1f, 1, 1, 1));
                k.Quad(0, 1, 3, 2);
                return k;
            });
            NoShadow(Part("Shaft", sunShafts.transform, shaft, fxShaft, new Vector3(-13f + i * 4.6f, -1f, 15f + i * 37 % 22), new Vector3(0, 0, 32), new Vector3(1.6f + i * 13 % 5 * 0.5f, 30, 1)));
        }
        foreach (int side in new[] { -1, 1 })
            for (int i = 0; i < 6; i++)
            {
                var t = Empty("Lantern", nightProps.transform, new Vector3(side * (i < 5 ? 4.2f : 9.6f), 0, i < 5 ? 3f + i * 5f : 29f)).transform;
                Part("Post", t, M("LanternPost", () => MeshKit.Cylinder(0.16f, 0.11f, 1f, 10)), stone);
                Part("Tray", t, BoxMesh(new Vector3(0.5f, 0.1f, 0.5f), 0.03f), stone, new Vector3(0, 1.04f, 0));
                Part("Glow", t, BoxMesh(new Vector3(0.32f, 0.36f, 0.32f), 0.05f), lanternGlow, new Vector3(0, 1.27f, 0));
                Part("Roof", t, M("LanternRoof", () => MeshKit.Pagoda(new Vector2(0.38f, 0.38f), new Vector2(0.04f, 0.04f), 0.34f, 0.08f)), stone, new Vector3(0, 1.4f, 0));
                NoShadow(Part("Light Pool", t, pool, fxPool, new Vector3(0, 0.07f, 0), default, Vector3.one * 6.5f));
            }
    }

    /// <summary>Mesa under the fort, snowy pines, boulders and close crags (mountain mode).</summary>
    static void BuildAlpineProps()
    {
        alpineProps = Empty("Alpine Scenery");
        Transform land = alpineProps.transform;
        var mesa = Part("Mesa", land, M("Mesa", () =>
        {
            const int Segments = 64;
            var k = new MeshKit();
            var profile = new[] { new Vector2(14.4f, -0.5f), new Vector2(13.2f, 0.7f), new Vector2(12.9f, 1.5f), new Vector2(12.1f, 2.1f), new Vector2(11.9f, MesaHeight - 0.15f), new Vector2(11.5f, MesaHeight), new Vector2(11.5f, MesaHeight), new Vector2(0, MesaHeight) };
            for (int j = 0; j < profile.Length; j++)
                for (int i = 0; i <= Segments; i++)
                {
                    float a = i / (float)Segments * Mathf.PI * 2;
                    float wobble = profile[j].x > 1 ? (Mathf.PerlinNoise(Mathf.Cos(a) * 3 + 9, Mathf.Sin(a) * 3 + 4 + j * 0.25f) - 0.5f) * 2.2f : 0;
                    var radial = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                    bool top = j >= 6;
                    k.Vert(radial * (profile[j].x + wobble) + Vector3.up * profile[j].y, top ? Vector3.up : radial + Vector3.up * (j == 1 || j == 3 ? 0.9f : 0.15f),
                        top ? new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * profile[j].x : new Vector2(a * 12, profile[j].y));
                }
            for (int j = 0; j < profile.Length - 1; j++)
                for (int i = 0; i < Segments; i++)
                {
                    int q = j * (Segments + 1) + i;
                    k.Quad(q, q + 1, q + Segments + 2, q + Segments + 1);
                }
            return k;
        }), rock, new Vector3(0, 0, FortZ));
        mesa.AddComponent<MeshCollider>().sharedMesh = mesa.GetComponent<MeshFilter>().sharedMesh;

        NoShadow(Part("Crags", land, M("Crags", () => MountainRing(140, 45, 30, 84, 57, 0.16f)), cragStone));

        M("PineTiers", () => MeshKit.Conifer(3, false));
        M("PineSnow", () => MeshKit.Conifer(3, true));
        M("PineTiersFar", () => MeshKit.Conifer(3, false, 60, 4, 1.6f));
        M("PineSnowFar", () => MeshKit.Conifer(3, true, 60, 4, 1.6f));
        M("PineTrunk", () => MeshKit.Cylinder(0.2f, 0.05f, 4.4f, 10));

        var rng = new System.Random(77);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        var spots = new List<Vector2> { new Vector2(-8f, 8f), new Vector2(9.5f, 11f), new Vector2(-11.5f, 15f), new Vector2(13f, 18f), new Vector2(-17f, 26f), new Vector2(17f, 30f) };
        for (int tries = 0; tries < 900 && spots.Count < 80; tries++)
        {
            var p = new Vector2(R(-75, 75), R(0, 110));
            if (Mathf.Abs(p.x) < 17 && p.y < FortZ + 18 || spots.Any(q => (q - p).sqrMagnitude < 22)) continue;
            spots.Add(p);
        }
        foreach (var p in spots)
        {
            var t = Empty("Pine", land, new Vector3(p.x, AnimeLandscape.Height(p.x, p.y) - 0.2f, p.y)).transform;
            t.localScale = Vector3.one * R(1.1f, 2.1f);
            t.localRotation = Quaternion.Euler(0, R(0, 360), 0);
            Part("Trunk", t, meshes["PineTrunk"], bark);
            string far = p.y > 38 ? "Far" : "";
            Part("Tiers", t, meshes["PineTiers" + far], pine);
            Part("Snow", t, meshes["PineSnow" + far], snow);
        }
        for (int i = 0; i < 26; i++)
        {
            float x = R(6f, 24f) * (rng.Next(2) * 2 - 1), z = R(0, 18);
            Part("Boulder", land, meshes[i % 2 == 0 ? "Rock" : "Rock2"], i % 3 == 0 ? snow : rock, new Vector3(x, AnimeLandscape.Height(x, z) + 0.1f, z), new Vector3(0, R(0, 360), 0), Vector3.one * R(0.7f, 2f));
        }
    }

    static void Tree(Transform parent, float x, float z, float size, int leaf, int shape)
    {
        var t = Empty("Tree", parent, new Vector3(x, AnimeLandscape.Height(x, z), z)).transform;
        t.localScale = Vector3.one * size;
        t.localRotation = Quaternion.Euler(0, x * 57 + z * 31, 0);
        Part("Trunk", t, meshes["Trunk"], bark);
        Part("Crown", t, meshes[(z < 21 ? "Crown" : z < 50 ? "CrownMid" : "CrownFar") + shape], leaves[leaf], new Vector3(0, 3.7f, 0));
    }

    // ------------------------------------------------------------------ fort and targets

    static GameObject[] BuildStages()
    {
        GameObject tung = BuildTungPrefab(), boneca = BuildBonecaPrefab(), patapim = BuildPatapimPrefab(), tralalero = BuildTralaleroPrefab();
        Tnt tnt = BuildTntPrefab(), tntBox = BuildTntBoxPrefab();
        GameObject enemy = tung;
        float nerve = 14f;
        Transform Stage(string name, float tough, float heavy, float targetNerve)
        {
            toughness = tough;
            density = heavy;
            nerve = targetNerve;
            return Empty(name, null, new Vector3(0, 0, FortZ)).transform;
        }
        void Target(Transform stage, float x, float y, float z, float patrol = 0)
        {
            var t = (GameObject)PrefabUtility.InstantiatePrefab(enemy, stage);
            t.transform.localPosition = new Vector3(x, y, z);
            t.GetComponent<Enemy>().patrolRange = patrol;
            t.GetComponent<Enemy>().knockoutImpulse = nerve;
        }

        // Where they stand is drawn at random, in view of the player, each time the level opens.
        void Bombs(Transform stage, int count, float[] floors = null, Vector2 inside = default)
        {
            var hidden = stage.gameObject.AddComponent<HiddenTnt>();
            hidden.prefab = tnt;
            hidden.count = count;
            hidden.box = tntBox;
            if (floors != null) { hidden.floors = floors; hidden.inside = inside; }
        }

        // Each level adds heavier stone, more cover and tougher targets to the one before, and each has its own shape.
        // Every target stands where at least about half of it can be seen from the slingshot.

        // Easy: the pagoda with an open doorway, so the one on the ground floor can be seen through it.
        Transform easy = Stage("Stage Easy - Cherry Blossoms", 1.8f, 2.4f, 21f);
        BuildTower(easy);
        foreach (int side in new[] { -1, 1 }) BuildWall(easy, 3, 2, -4f, side * 3.3f);
        Shield(easy, 0, 3.42f, -2.05f, 2.2f, 0.9f);
        Shield(easy, 0, 6.72f, -1.08f, 2f, 0.6f, 0.28f);
        var crate = Vector3.one * 1.1f;
        Block(easy, plank, Destructible.Kind.Wood, crate, -6.2f, 0, -1.6f);
        Block(easy, honey, Destructible.Kind.Wood, crate, -7.35f, 0, -1.5f);
        Block(easy, honey, Destructible.Kind.Wood, crate, 6f, 0, -1.2f);
        Rocks(easy, (-7.2f, -5.2f, 1.4f), (7.3f, -5f, 1.5f));
        Target(easy, 0, 0, -1.3f);
        Target(easy, 0, 3.42f, -0.5f);
        Target(easy, 0, 6.72f, 0);
        Target(easy, -6.2f, 1.1f, -1.4f);
        Shield(easy, -6.2f, 1.1f, -2.02f, 1f, 0.8f, 0.2f);
        Target(easy, 6f, 1.1f, -1f);
        Shield(easy, 6f, 1.1f, -1.62f, 1f, 0.8f, 0.2f);
        Bombs(easy, 1);

        // Normal: two roofed turrets joined by a plank bridge, one on the bridge and one hiding under it.
        enemy = boneca;
        Transform normal = Stage("Stage Normal - Night", 2f, 2.8f, 23f);
        float deck = 0;
        foreach (int side in new[] { -1, 1 })
        {
            deck = BuildTurret(normal, side * 4.2f, 3, true);
            Target(normal, side * 4.2f, deck, -0.45f);
            Shield(normal, side * 4.2f, deck, -1.5f, 1.5f, 0.9f);
        }
        Block(normal, darkWood, Destructible.Kind.Wood, new Vector3(7f, 0.25f, 0.95f), 0, deck, -0.6f);
        Target(normal, 0, deck + 0.25f, -0.6f);
        Target(normal, 0, 0, -0.6f);
        foreach (int side in new[] { -1, 1 }) Block(normal, side < 0 ? plank : honey, Destructible.Kind.Wood, crate, side * 0.56f, 0, -2.4f);
        float pillar = BuildTurret(normal, 8.4f, 5, false);
        Target(normal, 8.4f, pillar, -0.45f);
        Shield(normal, 8.4f, pillar, -1.5f, 1.4f, 0.8f);
        Block(normal, plank, Destructible.Kind.Wood, crate, -8.2f, 0, -1f);
        Block(normal, honey, Destructible.Kind.Wood, crate, -8.2f, 1.1f, -1f);
        Block(normal, honey, Destructible.Kind.Wood, crate, -9.35f, 0, -0.8f);
        Rocks(normal, (-6.6f, -4.4f, 1.8f), (6.4f, -4.7f, 1.7f));
        Target(normal, -3.2f, 0, -6.5f, 1.9f);
        Bombs(normal, 1, new[] { 0f, deck + 0.25f }, new Vector2(3.4f, 1.9f));

        // Hard: a stepped stone fortress on the mesa, targets on each ledge and a shrine on top.
        enemy = patapim;
        Transform hard = Stage("Stage Hard - Snow Mountain", 2.4f, 3.8f, 27f);
        hard.localPosition += Vector3.up * MesaHeight;
        float step = Steps(hard);
        float shrine = Pavilion(hard, 0, step * 2, 0.2f);
        Target(hard, 0, shrine, 0.1f);
        foreach (int side in new[] { -1, 1 })
        {
            Target(hard, side * 4.1f, step, -1.1f);
            Target(hard, side * 1.9f, step * 2, -0.6f);
        }
        Shield(hard, -4.1f, step, -2.1f, 1.4f, 0.9f, 0.3f, iron);
        Shield(hard, 1.9f, step * 2, -1.15f, 1.3f, 0.8f, 0.28f, iron);
        Rocks(hard, (-7.6f, -4.2f, 2.1f), (7.5f, -4.4f, 2f));
        Target(hard, -3.2f, 0, -6.5f, 2.2f);
        Target(hard, 3.2f, 0, -7.6f, 2.2f);
        Bombs(hard, 1, new[] { 0f, step, step * 2 }, new Vector2(4.6f, 1.8f));

        // The beach fort is the same carpentry in driftwood, coral stone and palm thatch, armoured with iron.
        var inlandSet = (honey, plank, darkWood, stone, roof);
        (honey, plank, darkWood, stone, roof) = (bamboo, driftwood, wetWood, coralStone, thatch);
        enemy = tralalero;
        Transform beach = Stage("Stage Expert - Tropical Beach", 3f, 5f, 34f);
        BuildTower(beach);
        BuildWall(beach, 6, 4, -3.9f);
        Shield(beach, 0, 3.42f, -2.05f, 3.2f, 1f, 0.35f, iron);
        foreach (int side in new[] { -1, 1 }) Shield(beach, side * 2.75f, 3.42f, -2.05f, 1.5f, 0.3f); // low enough to see TNT behind it
        Shield(beach, 0, 6.72f, -1.08f, 2.1f, 0.8f, 0.28f, iron);
        Rocks(beach, (-6.2f, -7.4f, 2f), (6.2f, -7.6f, 1.9f), (-1.4f, -10.6f, 1.2f));
        Target(beach, 0, 3.42f, -0.5f);
        Target(beach, 0, 6.72f, 0.1f);
        foreach (int side in new[] { -1, 1 })
        {
            float top = BuildTurret(beach, side * 7.3f, 5, true);
            Target(beach, side * 7.3f, top, -0.45f);
            Shield(beach, side * 7.3f, top, -1.5f, 1.4f, 1f, 0.3f, iron);
            Target(beach, side * 9.9f, 0, -1.6f);
            Bunker(beach, side * 9.9f, -1.6f);
            for (int i = 0; i < 2; i++) Block(beach, i == 0 ? driftwood : bamboo, Destructible.Kind.Wood, crate, side * 4.6f, i * 1.1f, -5.6f);
            Target(beach, side * 4.6f, 2.2f, -5.6f);
        }
        Target(beach, -3f, 0, -8f, 1.4f);
        Target(beach, 3f, 0, -9.2f, 1.4f);
        Bombs(beach, 1);
        (honey, plank, darkWood, stone, roof) = inlandSet;


        normal.gameObject.SetActive(false); // GameModes activates the chosen stage
        hard.gameObject.SetActive(false);
        beach.gameObject.SetActive(false);
        return new[] { easy.gameObject, normal.gameObject, hard.gameObject, beach.gameObject };
    }

    /// <summary>Brick-bond stone wall in front of the tower.</summary>
    static void BuildWall(Transform stage, int blocks, int rows, float z, float x = 0)
    {
        var size = new Vector3(1.3f, 0.8f, 0.75f);
        for (int row = 0; row < rows; row++)
            for (int i = 0; i < blocks - row; i++)
                Block(stage, stone, Destructible.Kind.Stone, size, x + (i - (blocks - row - 1) * 0.5f) * 1.32f, row * 0.8f, z);
    }

    /// <summary>Two stone terraces, the upper one set back so a target can stand on the ledge in front of it. Returns the height of one terrace.</summary>
    static float Steps(Transform stage)
    {
        const float H = 0.8f;
        for (int row = 0; row < 2; row++)
        {
            foreach (float x in new[] { -3.75f, -1.25f, 1.25f, 3.75f })
                foreach (float z in new[] { -1.5f, 0.5f })
                    Block(stage, stone, Destructible.Kind.Stone, new Vector3(2.48f, H, 1.98f), x, row * H, z);
            foreach (float x in new[] { -2f, 0f, 2f })
                foreach (float z in new[] { -0.6f, 0.8f })
                    Block(stage, stone, Destructible.Kind.Stone, new Vector3(1.98f, H, 1.38f), x, 2 * H + row * H, z);
        }
        return 2 * H;
    }

    /// <summary>A plank floor with four posts and a small roof, standing on whatever is below. Returns the height a target stands at.</summary>
    static float Pavilion(Transform stage, float x, float y, float z)
    {
        Block(stage, plank, Destructible.Kind.Wood, new Vector3(2.4f, 0.22f, 2.2f), x, y, z);
        float top = y + 0.22f;
        foreach (int sx in new[] { -1, 1 })
            foreach (int sz in new[] { -1, 1 })
                Block(stage, darkWood, Destructible.Kind.Wood, new Vector3(0.26f, 2.4f, 0.26f), x + sx * 0.95f, top, z + sz * 0.85f);
        Roof(stage, "Roof Turret", new Vector2(1.7f, 1.6f), new Vector2(0.14f, 0.14f), 1.2f, 0.4f, top + 2.4f, 2.5f, true, x, z);
        return top;
    }

    /// <summary>A slab standing upright in front of a target. It has to be knocked over or shot past.</summary>
    static void Shield(Transform stage, float x, float y, float z, float width, float height, float thick = 0.4f, Material mat = null)
    {
        var rb = Block(stage, mat ? mat : stone, Destructible.Kind.Stone, new Vector3(width, height, thick), x, y, z).GetComponent<Rigidbody>();
        rb.mass = Mathf.Min(rb.mass, 10f); // the light wooden floors below creep and fold under anything heavier
    }

    /// <summary>Boulders that never move: (x, z, size). Keep them about one size clear of any block: an overlap shoves the fort apart.</summary>
    static void Rocks(Transform stage, params (float x, float z, float size)[] at)
    {
        int i = 0;
        foreach (var (x, z, size) in at)
        {
            bool first = i++ % 2 == 0;
            Mesh mesh = meshes[first ? "Rock" : "Rock2"];
            Mesh coarse = first ? M("RockHull", () => MeshKit.Crag(51, 15, new Vector3(0.95f, 0.6f, 0.8f), 0.02f, 9)) : M("Rock2Hull", () => MeshKit.Crag(58, 12, new Vector3(0.8f, 0.8f, 0.95f), 0.02f, 9));
            Vector3 half = mesh.bounds.extents;
            var scale = new Vector3(1.15f, 1f, 0.9f) * (size * 0.5f / half.y);
            var go = Part("Boulder", stage, mesh, stone, new Vector3(x, size * 0.42f - mesh.bounds.center.y * scale.y, z), new Vector3(0, x * 47 + z * 31, 0), scale);
            var hull = go.AddComponent<MeshCollider>();
            hull.sharedMesh = coarse; // the collision shape allows few corners
            hull.convex = true;
            hull.sharedMaterial = grip;
            go.AddComponent<Rigidbody>().isKinematic = true;
        }
    }

    /// <summary>A stone hut on the ground: walls on three sides, a slot to look out of, and a slab on top.</summary>
    static void Bunker(Transform stage, float x, float z)
    {
        foreach (int s in new[] { -1, 1 }) Block(stage, stone, Destructible.Kind.Stone, new Vector3(0.5f, 2.3f, 1.8f), x + s * 1.15f, 0, z);
        Block(stage, stone, Destructible.Kind.Stone, new Vector3(1.75f, 0.9f, 0.5f), x, 0, z - 1.2f); // low enough to show the one inside
        Block(stage, iron, Destructible.Kind.Stone, new Vector3(3.1f, 0.35f, 2.3f), x, 2.3f, z);
    }

    /// <summary>Stone pillar with an optional roofed cabin. Returns the height a target stands at.</summary>
    static float BuildTurret(Transform stage, float x, int blocks, bool roofed)
    {
        const float Z = -0.6f;
        for (int i = 0; i < blocks; i++) Block(stage, stone, Destructible.Kind.Stone, new Vector3(1.5f, 0.8f, 2.1f), x, i * 0.8f, Z); // deep enough to carry a shield on its front edge
        float top = blocks * 0.8f;
        Block(stage, plank, Destructible.Kind.Wood, new Vector3(2.4f, 0.22f, 2.2f), x, top, Z);
        top += 0.22f;
        if (!roofed) return top;
        foreach (int sx in new[] { -1, 1 })
            foreach (int sz in new[] { -1, 1 })
                Block(stage, darkWood, Destructible.Kind.Wood, new Vector3(0.26f, 2.4f, 0.26f), x + sx * 0.95f, top, Z + sz * 0.85f);
        Roof(stage, "Roof Turret", new Vector2(1.7f, 1.6f), new Vector2(0.14f, 0.14f), 1.2f, 0.4f, top + 2.4f, 2.5f, true, x, Z);
        return top;
    }

    /// <summary>The three-storey central watchtower, shared by every stage.</summary>
    static void BuildTower(Transform fort)
    {
        const Destructible.Kind Wood = Destructible.Kind.Wood, Glass = Destructible.Kind.Glass, Stone = Destructible.Kind.Stone;
        float[] columns = { -3.4f, -1.3f, 1.3f, 3.4f };

        // Ground floor: stone footings, posts, sills with crystal windows.
        foreach (float x in columns)
        {
            foreach (float z in new[] { -1.9f, 1.9f })
            {
                Block(fort, stone, Stone, new Vector3(0.9f, 0.6f, 0.9f), x, 0, z);
                Block(fort, stone, Stone, new Vector3(0.8f, 0.6f, 0.8f), x, 0.6f, z);
                Block(fort, honey, Wood, new Vector3(0.42f, 1.7f, 0.42f), x, 1.2f, z);
            }
            Block(fort, darkWood, Wood, new Vector3(0.4f, 0.3f, 4.9f), x, 2.9f, 0);
        }
        foreach (int side in new[] { -1, 1 })
            foreach (float z in new[] { -1.9f, 1.9f })
            {
                Block(fort, stone, Stone, new Vector3(1.14f, 0.6f, 0.7f), side * 2.35f, 0, z);
                Block(fort, crystal, Glass, new Vector3(1.1f, 1.3f, 0.32f), side * 2.35f, 0.6f, z);
            }

        // Second floor.
        for (int i = -2; i <= 2; i++) Block(fort, i % 2 == 0 ? plank : honey, Wood, new Vector3(8.2f, 0.22f, 0.95f), 0, 3.2f, i * 0.98f);
        const float F2 = 3.42f;
        foreach (int sx in new[] { -1, 1 })
        {
            foreach (int sz in new[] { -1, 1 }) Block(fort, honey, Wood, new Vector3(0.36f, 2.2f, 0.36f), sx * 2.4f, F2, sz * 1.4f);
            Block(fort, crystal, Glass, new Vector3(1.2f, 1.2f, 0.3f), sx * 1.45f, F2, -1.4f);
            Block(fort, plank, Wood, new Vector3(1.9f, 1.2f, 0.3f), sx * 1.1f, F2, 1.4f);
            Block(fort, darkWood, Wood, new Vector3(0.3f, 0.7f, 0.3f), sx * 3.7f, F2, -2.05f);
        }
        Roof(fort, "Roof Lower", new Vector2(3.6f, 2.5f), new Vector2(1.75f, 1.3f), 1.1f, 0.55f, 5.62f, 5f, false);

        // Lookout.
        const float F3 = 6.72f;
        foreach (int sx in new[] { -1, 1 })
            foreach (int sz in new[] { -1, 1 })
                Block(fort, honey, Wood, new Vector3(0.3f, 2.3f, 0.3f), sx * 1.25f, F3, sz * 0.9f);
        foreach (int sx in new[] { -1, 1 }) Block(fort, crystal, Glass, new Vector3(0.28f, 0.8f, 1.1f), sx * 1.25f, F3, 0);
        Roof(fort, "Roof Upper", new Vector2(2.3f, 1.85f), new Vector2(0.14f, 0.14f), 1.6f, 0.45f, F3 + 2.3f, 3f, true);
    }

    static void Roof(Transform parent, string name, Vector2 baseHalf, Vector2 topHalf, float height, float lift, float y, float mass, bool finial, float x = 0, float z = 0)
    {
        var go = Part(name, parent, M(name.Replace(" ", ""), () => MeshKit.Pagoda(baseHalf, topHalf, height, lift)), roof, new Vector3(x, y, z));
        // Three stacked boxes keep flat, stable contacts; a convex hull would not.
        for (int i = 0; i < 3; i++)
        {
            Vector2 half = Vector2.Lerp(baseHalf * 0.82f, topHalf, i * 0.5f);
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(half.x * 2, height / 3, half.y * 2);
            box.center = new Vector3(0, height * (i + 0.5f) / 3, 0);
        }
        Body(go, mass, Destructible.Kind.Wood, 120f, 300);
        if (finial)
            Part("Finial", go.transform, M("Finial", () => MeshKit.Lathe(14, new Vector2(0, 0), new Vector2(0.2f, 0), new Vector2(0.16f, 0.14f), new Vector2(0.07f, 0.2f),
                new Vector2(0.17f, 0.36f), new Vector2(0.17f, 0.46f), new Vector2(0.05f, 0.66f), new Vector2(0, 0.95f))), gold, new Vector3(0, height - 0.02f, 0));
    }

    // ------------------------------------------------------------------ bird and slingshot

    class BirdSpec
    {
        public BirdPower power;
        public string name, powerName, description, body, dark, belly, beak;
        public string accent; // colour of its trail, effects and name; the body colour unless set
        public float strength = 1f, mass = 4f, size = 1f, autoPower;
        public float crest, wing = 1f, tail, eye = 1f, beakSize = 1f, browTilt = 15f, bellyGlow;
        public bool lightBrow; // brows in the accent colour, for a dark face
        public bool swift; // scythe wings instead of round feathers
        public Func<Vector3, Vector3> shape; // bends the standard round body into this character's silhouette
        public Action<Transform, Bird> outfit; // parts that show the power, readable from behind
    }

    static float Bump(float x, float width) => Mathf.Exp(-x * x / (width * width));

    static BirdSpec[] Birds() => new[]
    {
        new BirdSpec { power = BirdPower.None, name = "Robin", powerName = "NO POWER", body = "E0342F", dark = "97151F", belly = "FFE8CF", beak = "FFB52E", crest = 1f, tail = 1f, strength = 1f, outfit = Scarf,
            // A little heavier at the bottom.
            shape = p => { float k = 1.03f - 0.09f * p.y / 0.41f; return new Vector3(p.x * k, p.y, p.z * k); },
            description = "The classic. No power at all, just a straight, honest hit, so you get the most of these. Aim for legs and loose blocks." },
        new BirdSpec { power = BirdPower.Wind, name = "Gale", powerName = "WHIRLWIND", body = "8FE4F2", dark = "2C8DB8", belly = "FFFFFF", beak = "FF9A4A", eye = 0.9f, beakSize = 0.85f, swift = true, wing = 0.88f, strength = 1.8f, outfit = Gusts,
            // A drop, drawn out toward the tail.
            shape = p => { float t = p.z / 0.42f, k = 0.94f + 0.08f * t - 0.04f * t * t; return new Vector3(p.x * k, p.y * k, p.z * 1.16f); },
            description = "The wind bird. Calls up a whirlwind that lifts blocks and targets and drops them. Starts by itself on the first hit." },
        new BirdSpec { power = BirdPower.Bomb, name = "Fuse", powerName = "EXPLOSION", body = "2E2E38", dark = "17171D", belly = "454552", beak = "FFB52E", accent = "FF7A2A", lightBrow = true, wing = 0.75f, tail = 0.7f, strength = 1.8f, outfit = BombShell,
            shape = p => p * 1.06f,
            description = "A living bomb with a burning fuse. Blows up in a ball of fire that throws everything nearby. Goes off on impact if you do not set it off first." },
        new BirdSpec { power = BirdPower.Triple, name = "Trio", powerName = "TRIPLE SPLIT", body = "FFD23F", dark = "EE8E26", belly = "FFF8DC", beak = "F2622E", crest = 0.8f, wing = 0.8f, tail = 0.8f, eye = 0.9f, beakSize = 0.8f, browTilt = 14f, strength = 1.35f, mass = 4f, autoPower = 0.55f, outfit = Riders,
            // An egg with the small end up.
            shape = p => { float k = 0.9f - 0.13f * p.y / 0.41f; return new Vector3(p.x * k, p.y * 0.98f, p.z * k); },
            description = "Three birds in one shot. They split up soon after launch and hit three places at once. Trigger it sooner for a wider spread." },
        new BirdSpec { power = BirdPower.Rock, name = "Rocky", powerName = "ROCK SMASH", body = "8D929C", dark = "565A66", belly = "C9CBD0", beak = "E9A33C", accent = "E2B27C", wing = 0.75f, eye = 0.85f, beakSize = 1.35f, browTilt = 10f, strength = 1.55f, mass = 4.6f, size = 1.2f, autoPower = 0.55f, outfit = Boulder, shape = RockShape,
            description = "Big, strong and made of stone. Grows into a heavy boulder in flight and pushes straight through wood and stone." },
    };

    /// <summary>A squared-off, lumpy boulder.</summary>
    static Vector3 RockShape(Vector3 p)
    {
        var q = new Vector3(p.x / 0.43f, p.y / 0.41f, p.z / 0.42f);
        const float N = 3.4f;
        float box = Mathf.Pow(Mathf.Pow(Mathf.Abs(q.x), N) + Mathf.Pow(Mathf.Abs(q.y), N) + Mathf.Pow(Mathf.Abs(q.z), N), 1 / N);
        if (box < 1e-4f) return Vector3.zero;
        Vector3 d = q.normalized;
        float lump = Mathf.PerlinNoise(d.x * 2.3f + 7, d.y * 2.3f + d.z * 1.7f + 11) - 0.5f;
        return Vector3.Scale(q * (q.magnitude / box * (1 + lump * 0.16f * Mathf.Clamp01(0.6f - d.z))), new Vector3(0.47f, 0.43f, 0.42f)); // smooth around the face
    }

    static Vector2[] Pts(params float[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new Vector2(xy[i * 2], xy[i * 2 + 1])).ToArray();

    /// <summary>ROBIN: a yellow scarf with two loose ends.</summary>
    static void Scarf(Transform t, Bird bird)
    {
        Material cloth = Toon("BirdScarf", Hex("FFC83A"), 2.2f, m => Shade(m, "F0A868", "D88858"));
        var ring = new Vector3[25];
        for (int i = 0; i < ring.Length; i++)
        {
            float a = i / 24f * Mathf.PI * 2, c = -Mathf.Cos(a);
            ring[i] = new Vector3(Mathf.Sin(a) * 0.405f, -0.17f + 0.03f * Mathf.Sin(a * 3), c * (c > 0 ? 0.43f : 0.4f));
        }
        Part("Scarf", t, M("BirdScarfRing", () => MeshKit.Tube(ring, Enumerable.Range(0, ring.Length).Select(i => 0.052f + 0.012f * Mathf.Cos(i / 24f * Mathf.PI * 10)).ToArray(), 10, 3)), cloth);
        Part("Knot", t, Ball(), cloth, new Vector3(0, -0.16f, -0.45f), default, Vector3.one * 0.085f);
        foreach (int s in new[] { -1, 1 })
            Part("Scarf End", t, M("BirdScarfEnd" + (s < 0 ? "L" : "R"), () => MeshKit.Tube(new[] { Vector3.zero, new Vector3(s * 0.12f, 0.01f, -0.12f), new Vector3(s * 0.26f, -0.12f, -0.2f) }, new[] { 0.035f, 0.06f, 0.045f }, 8)), cloth, new Vector3(0, -0.16f, -0.46f));
    }

    /// <summary>GALE: a curled crest and a tail of three curling gusts.</summary>
    static void Gusts(Transform t, Bird bird)
    {
        Material gust = Toon("BirdGust", Hex("F4FDFF"), 2.2f, m => { Shade(m, "A8D0E8", "8CB8DC"); m.SetColor("_EmissionColor", new Color(0.1f, 0.2f, 0.24f)); }), deep = Toon("BirdGustDeep", Hex("3FA9D2"), 2.2f, m => Shade(m, "A0B0D0", "8898C0"));
        Mesh curl = M("BirdGustCurl", () =>
        {
            var path = new Vector3[12];
            var width = new float[12];
            path[0] = Vector3.zero;
            width[0] = 0.05f;
            for (int i = 1; i < 12; i++)
            {
                float f = (i - 1) / 10f, a = Mathf.PI - f * Mathf.PI * 2.7f, r = Mathf.Lerp(0.15f, 0.035f, f);
                path[i] = new Vector3(0.15f + Mathf.Cos(a) * r, 0.3f + Mathf.Sin(a) * r, 0);
                width[i] = Mathf.Lerp(0.055f, 0.018f, f);
            }
            return MeshKit.Tube(path, width, 10);
        });
        Part("Crest", t, curl, gust, new Vector3(0, 0.33f, 0.04f), new Vector3(-12, 0, 8), Vector3.one * 0.95f);
        Part("Crest Small", t, curl, deep, new Vector3(0, 0.34f, -0.08f), new Vector3(-30, 180, 10), Vector3.one * 0.7f);
        for (int i = -1; i <= 1; i++)
            Part("Gust", t, curl, i == 0 ? gust : deep, new Vector3(i * 0.06f, -0.02f, -0.42f), new Vector3(-35, i < 0 ? 180 : 0, -Mathf.Abs(i) * 62), Vector3.one * 1.1f);
    }

    /// <summary>FUSE: cast-iron cap, rope fuse with a burning end, and a glowing vent on the back.</summary>
    static void BombShell(Transform t, Bird bird)
    {
        Material steel = Toon("BirdBombSteel", Hex("8A92A6"), 2.2f, m => { m.SetFloat("_SpecStrength", 1); m.SetFloat("_SpecSize", 0.35f); });
        Material rope = Toon("BirdBombRope", Hex("E2BE86"), 2f, m => Shade(m, "C09878", "A88070"));
        Material ember = Toon("BirdBombEmber", Hex("FFB03A"), 0, m => m.SetColor("_EmissionColor", new Color(3.2f, 1.3f, 0.2f)));
        Transform cap = Empty("Cap", t, new Vector3(0, 0.39f, -0.04f)).transform;
        cap.localRotation = Quaternion.Euler(-10, 0, 0);
        Part("Collar", cap, M("BirdBombCap", () => MeshKit.Cylinder(0.17f, 0.15f, 0.11f, 20)), steel);
        Part("Rope", cap, M("BirdBombRope", () => MeshKit.Tube(new[] { new Vector3(0, 0.08f, 0), new Vector3(0.01f, 0.22f, 0), new Vector3(0.09f, 0.33f, -0.03f), new Vector3(0.2f, 0.33f, -0.06f) }, new[] { 0.036f, 0.034f, 0.032f, 0.03f }, 10)), rope);
        bird.fuse = Empty("Burning End", cap, new Vector3(0.225f, 0.325f, -0.065f)).transform;
        Part("Ember", bird.fuse, Ball(), ember, default, default, Vector3.one * 0.055f);
        Part("Vent Ring", t, Ball(), steel, new Vector3(0, 0.06f, -0.41f), default, new Vector3(0.17f, 0.17f, 0.06f));
        Part("Vent", t, Ball(), ember, new Vector3(0, 0.06f, -0.45f), default, new Vector3(0.1f, 0.1f, 0.04f));
        for (int i = 0; i < 6; i++)
            Part("Rivet", t, Ball(), steel, new Vector3(0, 0.06f, -0.44f) + Quaternion.Euler(0, 0, i * 60) * new Vector3(0, 0.215f, 0.045f), default, Vector3.one * 0.026f);
    }

    /// <summary>TRIO: two little ones riding on the back until the split.</summary>
    static void Riders(Transform t, Bird bird)
    {
        Material main = Toon("BirdTrioChick", Hex("FFE27A"), 2.2f, m => Shade(m, "E0A888", "C89080"));
        Mesh tuft = M("BirdTuft", () => MeshKit.Lathe(10, new Vector2(0, 0), new Vector2(0.035f, 0.02f), new Vector2(0.04f, 0.07f), new Vector2(0, 0.17f)));
        bird.cargo = new[] { -1, 1 }.Select(s =>
        {
            Transform c = Empty("Chick", t, new Vector3(s * 0.31f, 0.22f, -0.15f)).transform;
            c.localRotation = Quaternion.Euler(0, s * 18, -s * 10);
            Part("Body", c, Ball(), main, default, default, new Vector3(0.18f, 0.175f, 0.18f));
            Part("Beak", c, M("ChickBeak", () => MeshKit.Lathe(10, new Vector2(0.045f, 0), new Vector2(0.03f, 0.05f), new Vector2(0, 0.09f))), orange, new Vector3(0, -0.015f, 0.16f), new Vector3(95, 0, 0));
            foreach (int e in new[] { -1, 1 })
            {
                Part("Eye", c, Ball(), black, new Vector3(e * 0.075f, 0.035f, 0.155f), default, new Vector3(0.026f, 0.034f, 0.016f));
                Part("Glint", c, Ball(), white, new Vector3(e * 0.075f - 0.008f, 0.048f, 0.17f), default, Vector3.one * 0.009f);
                Part("Wing", c, Ball(), orange, new Vector3(e * 0.17f, -0.01f, -0.02f), new Vector3(0, 0, e * 25), new Vector3(0.04f, 0.085f, 0.075f));
            }
            for (int i = -1; i <= 1; i++) Part("Tuft", c, tuft, main, new Vector3(i * 0.02f, 0.15f, 0), new Vector3(-12, 0, -i * 32), Vector3.one * (i == 0 ? 1.1f : 0.85f));
            return c.gameObject;
        }).ToArray();
    }

    /// <summary>ROCKY: chipped stones on the shoulders and down the back, moss, stout feet, and cracks that glow from inside.</summary>
    static void Boulder(Transform t, Bird bird)
    {
        Material slab = Toon("BirdRockSlab", Hex("6A6E79"), 2.4f, m => Shade(m, "8C86B4", "7468A0")), moss = Toon("BirdRockMoss", Hex("7DA83E"), 2f, m => Shade(m, "8C9CC8", "7482BC"));
        Material lava = Toon("BirdRockGlow", Hex("FFA03A"), 0, m => m.SetColor("_EmissionColor", new Color(2.2f, 0.9f, 0.15f)));
        Mesh Chip(int seed) => M("BirdRockChip" + seed, () => MeshKit.Crag(seed, 11, new Vector3(0.16f, 0.15f, 0.16f), 0.03f, 18));
        Vector3 On(float yaw, float pitch, float lift) // a point on the body, seen from its middle
        {
            Vector3 d = Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward;
            return RockShape(Vector3.Scale(d, new Vector3(0.43f, 0.41f, 0.42f))) * lift;
        }
        foreach (int s in new[] { -1, 1 })
        {
            Part("Shoulder", t, Chip(1), slab, On(s * 100, 42, 1.02f), new Vector3(20, s * 30, s * -18), Vector3.one * 1.15f);
            Part("Back Stone", t, Chip(2), slab, On(s * 145, 22, 1f), new Vector3(40, s * 50, 10), Vector3.one * 0.85f);
            Part("Foot", t, BoxMesh(new Vector3(0.22f, 0.12f, 0.3f), 0.04f), slab, new Vector3(s * 0.2f, -0.45f, 0.06f));
        }
        Part("Crown", t, Chip(3), slab, On(180, 72, 1.04f), new Vector3(10, 25, 5), Vector3.one * 1.2f);
        Part("Crown Small", t, Chip(1), slab, On(60, 78, 1.02f), new Vector3(0, 70, 0), Vector3.one * 0.7f);
        foreach (var (yaw, pitch, size) in new[] { (150f, 60f, 0.13f), (-165f, 48f, 0.1f), (-80f, 66f, 0.11f) })
        {
            Vector3 at = On(yaw, pitch, 1f);
            Part("Moss", t, Ball(), moss, at, Quaternion.FromToRotation(Vector3.up, at).eulerAngles, new Vector3(size, 0.035f, size * 0.85f));
        }
        (float, float)[][] cracks =
        {
            new[] { (172f, 30f), (186f, 14f), (174f, 2f), (190f, -14f), (180f, -30f) },
            new[] { (186f, 14f), (203f, 10f), (214f, -4f) },
            new[] { (174f, 2f), (158f, -6f), (150f, -22f) },
        };
        for (int i = 0; i < cracks.Length; i++)
        {
            var line = cracks[i];
            Part("Crack", t, M("BirdRockCrack" + i, () => MeshKit.Tube(line.Select(c => On(c.Item1, c.Item2, 1.005f)).ToArray(), line.Select((_, j) => j == line.Length - 1 ? 0.006f : 0.02f).ToArray(), 6, 3)), lava);
        }
    }

    static Bird BuildBirdPrefab(BirdSpec spec)
    {
        var root = new GameObject("Bird " + spec.name);
        root.AddComponent<SphereCollider>().radius = Bird.Radius;
        var rb = root.AddComponent<Rigidbody>();
        rb.mass = spec.mass;
        rb.angularDamping = 1.2f;
        var bird = root.AddComponent<Bird>();
        bird.displayName = spec.name.ToUpperInvariant();
        bird.powerName = spec.powerName;
        bird.description = spec.description;
        bird.power = spec.power;
        bird.color = Hex(spec.accent ?? spec.body);
        bird.strength = spec.strength;
        bird.baseSize = spec.size;
        bird.autoPower = spec.autoPower;
        Transform visual = Empty("Visual", root.transform).transform, t = Empty("Model", visual).transform;
        bird.visual = visual;
        bird.cargo = new GameObject[0];

        Material main = Toon("Bird" + spec.name, Hex(spec.body), 2.6f, m => { Shade(m, "C9B2C6", "A892B4"); m.SetFloat("_RimStrength", 0.8f); m.SetFloat("_SpecStrength", 0.25f); m.SetFloat("_SpecSize", 0.35f); });
        Material dark = Toon("Bird" + spec.name + "Dark", Hex(spec.dark), 2.2f, m => Shade(m, "C9B2C6", "A892B4"));
        Material belly = Toon("Bird" + spec.name + "Belly", Hex(spec.belly), 2, m => { Shade(m, "D0B8C4", "B8A0B8"); m.SetColor("_EmissionColor", Hex(spec.belly) * spec.bellyGlow); });
        Material beakTop = Toon("Bird" + spec.name + "Beak", Hex(spec.beak), 2, m => { m.SetFloat("_SpecStrength", 0.7f); m.SetFloat("_SpecSize", 0.3f); });

        Material iris = Toon("Bird" + spec.name + "Iris", Color.Lerp(Hex(spec.dark), bird.color, 0.45f), 0, m => { m.SetFloat("_RimStrength", 0); m.SetColor("_EmissionColor", bird.color * 0.25f); });
        Material brow = spec.lightBrow ? Toon("Bird" + spec.name + "Brow", bird.color, 1.5f) : black;

        // Body, belly and every attached part go through the same bend, so the face always sits on the surface.
        Func<Vector3, Vector3> bend = spec.shape;
        Part("Body", t, M("Body" + spec.name, () => new MeshKit().Add(MeshKit.Sphere(1, 48, 40), Vector3.zero, null, new Vector3(0.43f, 0.41f, 0.42f)).Warp(bend)), main);
        Part("Belly", t, M("Belly" + spec.name, () => new MeshKit().Add(MeshKit.Sphere(1, 48, 40), new Vector3(0, -0.085f, 0.07f), null, new Vector3(0.36f, 0.335f, 0.365f)).Warp(bend)), belly);
        Mesh feather = M("Feather", () => MeshKit.Lathe(14, new Vector2(0, 0), new Vector2(0.05f, 0.02f), new Vector2(0.1f, 0.16f), new Vector2(0.1f, 0.27f), new Vector2(0.055f, 0.4f), new Vector2(0, 0.48f)));
        for (int i = -1; i <= 1; i++)
        {
            if (spec.crest > 0) Part("Crest", t, feather, i == 0 ? main : dark, new Vector3(i * 0.06f, 0.34f, -0.02f), new Vector3(-34 - Mathf.Abs(i) * 16, i * 18, -i * 24), new Vector3(0.85f, (i == 0 ? 0.95f : 0.72f) * spec.crest, 0.5f));
            // Fanned upward so the tail reads clearly from the player's back view.
            if (spec.tail > 0) Part("Tail", t, feather, i == 0 ? dark : main, bend(new Vector3(i * 0.08f, -0.1f, -0.36f)), new Vector3(-30, 0, -i * 34), new Vector3(1.1f, (i == 0 ? 1.15f : 0.95f) * spec.tail, 0.45f));
        }
        spec.outfit(t, bird);
        bird.wings = new Transform[2];
        foreach (int s in new[] { -1, 1 })
        {
            var pivot = Empty("Wing", t, bend(new Vector3(s * 0.38f, 0.04f, 0))).transform;
            pivot.localScale = Vector3.one * spec.wing;
            bird.wings[(s + 1) / 2] = pivot;
            if (spec.swift)
            {
                Mesh scythe = M("Scythe" + (s < 0 ? "L" : "R"), () => MeshKit.Blade(
                    Pts(0, 0.14f, s * 0.2f, 0.15f, s * 0.4f, 0.04f, s * 0.56f, -0.18f, s * 0.64f, -0.52f),
                    Pts(0, -0.16f, s * 0.15f, -0.14f, s * 0.31f, -0.2f, s * 0.47f, -0.33f, s * 0.64f, -0.52f), 0.04f));
                Part("Feathers", pivot, scythe, dark, default, (Quaternion.Euler(0, 0, s * 24) * Quaternion.Euler(78, 0, 0)).eulerAngles);
                Part("Tip", pivot, scythe, main, new Vector3(0, 0.035f, 0.03f), (Quaternion.Euler(0, 0, s * 24) * Quaternion.Euler(78, 0, 0)).eulerAngles, new Vector3(0.72f, 0.72f, 1));
            }
            else
            {
                Part("Feathers", pivot, feather, dark, default, new Vector3(-62, 0, -s * 58), new Vector3(1.35f, 0.95f, 0.5f));
                Part("Tip", pivot, feather, main, new Vector3(0, 0.04f, 0.04f), new Vector3(-50, 0, -s * 66), new Vector3(1.05f, 0.7f, 0.5f));
            }

            var face = Empty("Face", t, bend(new Vector3(s * 0.135f, 0.1f, 0.335f))).transform;
            face.localScale = Vector3.one * spec.eye;
            Vector3 eye = new Vector3(s * 0.135f, 0.1f, 0.335f);
            Part("Eye", face, Ball(), white, default, new Vector3(0, s * 16, 0), new Vector3(0.12f, 0.135f, 0.085f));
            Part("Iris", face, Ball(), iris, new Vector3(s * 0.118f, 0.092f, 0.403f) - eye, new Vector3(0, s * 14, 0), new Vector3(0.076f, 0.096f, 0.026f));
            Part("Pupil", face, Ball(), black, new Vector3(s * 0.116f, 0.094f, 0.416f) - eye, new Vector3(0, s * 14, 0), new Vector3(0.046f, 0.066f, 0.022f));
            Part("Glint", face, Ball(), white, new Vector3(s * 0.116f - 0.024f, 0.134f, 0.436f) - eye, default, Vector3.one * 0.025f);
            Part("Glint", face, Ball(), white, new Vector3(s * 0.116f + 0.024f, 0.055f, 0.436f) - eye, default, Vector3.one * 0.012f);
            Part("Brow", face, BoxMesh(new Vector3(0.19f, 0.045f, 0.05f), 0.015f), brow, new Vector3(s * 0.145f, 0.262f, 0.345f) - eye, new Vector3(0, s * 22, s * spec.browTilt));
            Part("Blush", t, Ball(), tongue, bend(new Vector3(s * 0.26f, -0.03f, 0.325f)), new Vector3(0, s * 38, 0), new Vector3(0.05f, 0.03f, 0.015f) * spec.eye);
        }
        Mesh beak = M("Beak", () => MeshKit.Lathe(16, new Vector2(0, 0), new Vector2(0.12f, 0), new Vector2(0.12f, 0), new Vector2(0.085f, 0.12f), new Vector2(0, 0.27f)));
        Part("Beak Upper", t, beak, beakTop, bend(new Vector3(0, -0.01f, 0.37f)), new Vector3(98, 0, 0), new Vector3(1, 1, 0.75f) * spec.beakSize);
        Part("Beak Lower", t, beak, orange, bend(new Vector3(0, -0.01f - 0.065f * spec.beakSize, 0.36f)), new Vector3(108, 0, 0), new Vector3(0.75f, 0.7f, 0.5f) * spec.beakSize);

        bird.portrait = RenderPortrait(root, spec.name);
        Join("Bird" + spec.name + "Joined", t, bird.cargo.Where(c => c).Select(c => c.transform).Concat(bird.wings).Append(bird.fuse).ToArray());

        TrailRenderer Trail(string name, Vector3 pos, Material mat, float width, float time, Color head, Color tail)
        {
            var tr = Empty(name, root.transform, pos).AddComponent<TrailRenderer>();
            tr.sharedMaterial = mat;
            tr.time = time;
            tr.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(0.3f, 0.75f), new Keyframe(1, 0));
            tr.widthMultiplier = width;
            tr.minVertexDistance = 0.15f;
            tr.numCapVertices = 4;
            tr.shadowCastingMode = ShadowCastingMode.Off;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(head, 0), new GradientColorKey(tail, 0.6f) }, new[] { new GradientAlphaKey(0.75f, 0), new GradientAlphaKey(0, 1) });
            tr.colorGradient = g;
            tr.emitting = false;
            return tr;
        }
        Color body = bird.color, glow = Color.Lerp(body, new Color(1f, 0.6f, 0.2f), 0.4f);
        bird.trails = new[]
        {
            Trail("Energy Trail", new Vector3(0, 0, -0.2f), fxTrail, 0.75f, 0.6f, glow, body),
            Trail("Wind Trail L", new Vector3(-0.5f, 0.1f, -0.1f), fxWing, 0.07f, 0.45f, Color.white, Color.Lerp(body, Color.white, 0.5f)),
            Trail("Wind Trail R", new Vector3(0.5f, 0.1f, -0.1f), fxWing, 0.07f, 0.45f, Color.white, Color.Lerp(body, Color.white, 0.5f)),
        };

        var prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{Root}/Prefabs/Bird{spec.name}.prefab");
        Object.DestroyImmediate(root);
        return prefab.GetComponent<Bird>();
    }

    /// <summary>Photographs the model on a transparent background for the HUD cards.</summary>
    static Sprite RenderPortrait(GameObject bird, string name)
    {
        var at = new Vector3(0, 600, 0);
        bird.transform.position = at;
        var cam = Empty("Portrait Camera").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.clear;
        cam.fieldOfView = 33;
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 10;
        cam.transform.position = at + new Vector3(-1.1f, 0.5f, 2.6f);
        cam.transform.LookAt(at + new Vector3(0, 0.13f, 0));
        Quaternion sunWas = sunLight.transform.rotation;
        sunLight.transform.rotation = Quaternion.LookRotation(new Vector3(0.75f, -0.8f, -1f));
        var rt = new RenderTexture(512, 512, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 8 };
        cam.targetTexture = rt;
        cam.Render(); // warms up lighting and shaders; the very first frame can come out empty
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(512, 512, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
        RenderTexture.active = null;
        string path = $"{Root}/Portraits/{name}.png";
        File.WriteAllBytes(path, tex.EncodeToPNG());
        cam.targetTexture = null;
        Object.DestroyImmediate(cam.gameObject);
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(tex);
        bird.transform.position = Vector3.zero;
        sunLight.transform.rotation = sunWas;

        AssetDatabase.ImportAsset(path);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (importer.textureType != TextureImporterType.Sprite || importer.spriteImportMode != SpriteImportMode.Single)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = true;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    static LineRenderer Line(string name, Transform parent, Material mat, int points, float width)
    {
        var l = Empty(name, parent).AddComponent<LineRenderer>();
        l.sharedMaterial = mat;
        l.useWorldSpace = true;
        l.positionCount = points;
        l.widthMultiplier = width;
        l.numCornerVertices = 4;
        l.numCapVertices = 4;
        l.shadowCastingMode = ShadowCastingMode.Off;
        return l;
    }

    static SlingshotController BuildSlingshot(Bird[] birds)
    {
        var root = Empty("Slingshot").transform;
        var pivot = Empty("Aim Pivot", root).transform; // at ground level: the fork leans and turns from its base
        Part("Trunk", pivot, M("SlingTrunk", () => MeshKit.Tube(new[] { new Vector3(0, -0.35f, 0), new Vector3(0.03f, 0.35f, 0), new Vector3(0, 1.15f, 0) }, new[] { 0.27f, 0.21f, 0.2f }, 16)), slingWood);
        Part("Grip Tape", pivot, M("SlingGrip", () => MeshKit.Cylinder(0.238f, 0.228f, 0.5f, 20, 0.03f)), cloth, new Vector3(0.015f, 0.42f, 0));
        var c = root.gameObject.AddComponent<SlingshotController>();
        c.aimPivot = pivot;
        foreach (int s in new[] { -1, 1 })
        {
            Part("Fork", pivot, M("SlingFork" + (s < 0 ? "L" : "R"), () => MeshKit.Tube(
                new[] { new Vector3(0, 0.95f, 0), new Vector3(s * 0.42f, 1.36f, 0), new Vector3(s * 0.74f, 1.85f, 0), new Vector3(s * 0.8f, 2.5f, 0) }, new[] { 0.19f, 0.17f, 0.145f, 0.12f }, 14)), slingWood);
            Part("Fork Tape", pivot, M("SlingWrap", () => MeshKit.Cylinder(0.16f, 0.155f, 0.24f, 16, 0.03f)), cloth, new Vector3(s * 0.785f, 2.16f, 0), new Vector3(0, 0, -s * 5));
            var tip = Empty(s < 0 ? "Left Tip" : "Right Tip", pivot, new Vector3(s * 0.79f, 2.28f, 0)).transform;
            if (s < 0) c.leftTip = tip; else c.rightTip = tip;
        }
        var pouch = Empty("Pouch", root, new Vector3(0, 2.28f, -0.36f)).transform;
        Part("Leather", pouch, BoxMesh(new Vector3(0.4f, 0.17f, 0.05f), 0.022f), leather, new Vector3(0, -0.16f, 0.02f));
        c.pouch = pouch;
        c.leftBand = Line("Left Band", root, fxBand, 3, 0.17f);
        c.rightBand = Line("Right Band", root, fxBand, 3, 0.17f);
        for (int s = -1; s <= 1; s += 2)
        {
            var band = s < 0 ? c.leftBand : c.rightBand;
            band.SetPositions(new[] { new Vector3(s * 0.79f, 2.28f, 0), new Vector3(s * 0.36f, 2.28f, 0), new Vector3(0, 2.28f, -0.36f) });
            band.startColor = band.endColor = new Color(0.95f, 0.16f, 0.12f);
        }
        c.birdPrefabs = birds;

        // Launch pad dressing.
        Part("Pad Stone", root, meshes["Rock"], stone, new Vector3(0.42f, 0.1f, 0.2f), new Vector3(0, 40, 0), Vector3.one * 0.42f);
        Part("Pad Stone", root, meshes["Rock"], stone, new Vector3(-0.45f, 0.08f, 0.1f), new Vector3(0, 160, 0), Vector3.one * 0.35f);
        return c;
    }

    // ------------------------------------------------------------------ camera, post, VFX, HUD

    static void BuildCamera()
    {
        var go = Empty("Main Camera");
        go.tag = "MainCamera";
        var cam = go.AddComponent<Camera>();
        cam.farClipPlane = 1400;
        cam.nearClipPlane = 0.1f;
        cam.allowHDR = true;
        go.AddComponent<AudioListener>();
        var data = cam.GetUniversalAdditionalCameraData();
        data.renderPostProcessing = true;
        data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        data.antialiasingQuality = AntialiasingQuality.High;
        var rig = go.AddComponent<AnimeCameraRig>();
        cam.fieldOfView = rig.baseFov;
        go.transform.position = rig.aimPosition;
        go.transform.LookAt(rig.aimLookAt);
    }

    static void BuildPost()
    {
        string path = Root + "/AnimePost.asset";
        AssetDatabase.DeleteAsset(path);
        var p = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(p, path);
        T Fx<T>() where T : VolumeComponent
        {
            var c = p.Add<T>(true);
            c.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(c, p);
            return c;
        }
        var bloom = Fx<Bloom>();
        bloom.threshold.value = 1.1f;
        bloom.intensity.value = 0.6f;
        bloom.highQualityFiltering.value = true;
        bloom.scatter.value = 0.7f;
        bloom.tint.value = Hex("FFF0DA");
        Fx<Tonemapping>().mode.value = TonemappingMode.Neutral;
        var grade = Fx<ColorAdjustments>();
        grade.postExposure.value = 0.1f;
        grade.contrast.value = 14f;
        grade.saturation.value = 13f;
        var balance = Fx<WhiteBalance>();
        balance.temperature.value = 5f;
        var smh = Fx<ShadowsMidtonesHighlights>();
        smh.shadows.value = new Vector4(0.95f, 0.97f, 1.1f, 0);
        smh.highlights.value = new Vector4(1.05f, 1.01f, 0.95f, 0);
        var vignette = Fx<Vignette>();
        vignette.color.value = Hex("2A2350");
        vignette.intensity.value = 0.24f;
        vignette.smoothness.value = 0.5f;
        EditorUtility.SetDirty(p);

        var v = Empty("Anime Post Volume").AddComponent<Volume>();
        v.isGlobal = true;
        v.priority = 10;
        v.sharedProfile = p;
    }

    static void BuildVfx()
    {
        var v = Empty("Anime VFX").AddComponent<AnimeVFX>();
        v.glowMaterial = fxGlow;
        v.starMaterial = fxStar;
        v.ringMaterial = fxRing;
        v.petalMaterial = fxPetal;
        v.smokeMaterial = smoke;
        v.woodMaterial = splinter;
        v.crystalMaterial = crystalChip;
        v.stoneMaterial = stoneChip;
        v.fireMaterial = Fx("FxFire", 9, Color.white, false);
        v.scorchMaterial = Fx("FxScorch", 10, Color.white, false);
        v.waveMaterial = Fx("FxBlastWave", 2, new Color(2.4f, 2f, 1.5f), true);
        v.groundQuad = meshes["GlowQuad"];
        v.splinterMesh = M("Splinter", () => MeshKit.Box(new Vector3(0.6f, 0.09f, 0.13f), 0.03f));
        v.shardMesh = M("Shard", () => MeshKit.Lathe(5, new Vector2(0, -0.5f), new Vector2(0.3f, 0), new Vector2(0.3f, 0), new Vector2(0, 0.6f)));
    }

    static void BuildAirParticles()
    {
        ParticleSystem Air(string name, Material mat, float rate, float life, Vector2 size, Vector3 from, Vector3 to, Color a, Color b)
        {
            var go = Empty(name, null, new Vector3(-6, 6, 12));
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.startLifetime = life;
            main.startSpeed = 0;
            main.startSize = new ParticleSystem.MinMaxCurve(size.x, size.y);
            main.startColor = new ParticleSystem.MinMaxGradient(a, b);
            main.startRotation = new ParticleSystem.MinMaxCurve(0, 6.28f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 400;
            main.prewarm = true;
            var em = ps.emission;
            em.rateOverTime = rate;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(34, 9, 36);
            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(from.x, to.x);
            vel.y = new ParticleSystem.MinMaxCurve(from.y, to.y);
            vel.z = new ParticleSystem.MinMaxCurve(from.z, to.z);
            var fade = ps.colorOverLifetime;
            fade.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.12f), new GradientAlphaKey(1, 0.85f), new GradientAlphaKey(0, 1) });
            fade.color = g;
            ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = mat;
            return ps;
        }

        var petals = Air("Sakura Petals", fxPetal, 13, 10, new Vector2(0.09f, 0.19f), new Vector3(0.7f, -0.75f, -0.5f), new Vector3(2f, -0.3f, 0.2f), Hex("FFB7D2"), Hex("FFE3EE"));
        petalsFx = petals.gameObject;
        var noise = petals.noise;
        noise.enabled = true;
        petals.GetComponent<ParticleSystemRenderer>().maxParticleSize = 0.02f; // no giant petals near the lens
        noise.strength = 0.7f;
        noise.frequency = 0.35f;
        var spin = petals.rotationOverLifetime;
        spin.enabled = true;
        spin.z = new ParticleSystem.MinMaxCurve(-2.5f, 2.5f);

        var fireflies = Air("Fireflies", fxGlow, 9, 6, new Vector2(0.08f, 0.16f), new Vector3(-0.3f, -0.1f, -0.3f), new Vector3(0.3f, 0.25f, 0.3f), Hex("D8FF7A"), Hex("FFE07A"));
        firefliesFx = fireflies.gameObject;
        firefliesFx.transform.position = new Vector3(0, 1.6f, 14);
        var flyShape = fireflies.shape;
        flyShape.scale = new Vector3(26, 2.6f, 30);
        var flyNoise = fireflies.noise;
        flyNoise.enabled = true;
        flyNoise.strength = 0.9f;
        flyNoise.frequency = 0.5f;
        fireflies.GetComponent<ParticleSystemRenderer>().maxParticleSize = 0.02f;

        var snowfall = Air("Snowfall", fxSnow, 38, 8, new Vector2(0.06f, 0.15f), new Vector3(0.4f, -1.7f, -0.6f), new Vector3(1.8f, -0.9f, 0.2f), Color.white, new Color(0.85f, 0.94f, 1f));
        snowFx = snowfall.gameObject;
        snowFx.transform.position = new Vector3(-4, 8, 12);
        snowfall.GetComponent<ParticleSystemRenderer>().maxParticleSize = 0.015f;

        var spray = Air("Sea Sparkle", fxGlow, 16, 5, new Vector2(0.03f, 0.08f), new Vector3(-0.9f, -0.05f, -0.4f), new Vector3(-0.2f, 0.3f, 0.2f), new Color(1f, 0.97f, 0.85f, 0.7f), new Color(0.8f, 1f, 1f, 0.5f));
        spray.GetComponent<ParticleSystemRenderer>().maxParticleSize = 0.01f;
        sprayFx = spray.gameObject;

        var wind = Air("Wind Streaks", fxWind, 1.6f, 1.6f, new Vector2(0.03f, 0.05f), new Vector3(9, -0.1f, 0.4f), new Vector3(13, 0.25f, 1.2f), new Color(1, 1, 1, 0.25f), new Color(0.8f, 1, 1, 0.4f));
        var r = wind.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Stretch;
        r.velocityScale = 0.28f;
        r.lengthScale = 1;
    }

    static RectTransform Ui(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(anchor.x, anchor.y);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return rt;
    }

    static RectTransform Fill(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = Vector2.one * 0.5f;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        return rt;
    }

    static Font displayFont => AssetDatabase.LoadAssetAtPath<Font>(Root + "/Fonts/LilitaOne-Regular.ttf");
    static Font textFont => AssetDatabase.LoadAssetAtPath<Font>(Root + "/Fonts/Nunito-ExtraBold.ttf");

    static Text Label(string name, Transform parent, string text, int size, Color color, TextAnchor align, Vector2 anchor, Vector2 pos, float ink = 3)
    {
        var t = Ui(name, parent, anchor, pos, new Vector2(900, size * 1.5f)).gameObject.AddComponent<Text>();
        t.font = size >= 28 ? displayFont : textFont; // shipped with the game, so it looks the same on every computer and in browsers
        t.text = text;
        t.fontSize = size;
        t.fontStyle = FontStyle.Normal;
        t.color = color;
        t.alignment = align;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        GameHUD.AddInk(t.gameObject, ink);
        return t;
    }

    static GameHUD BuildHud()
    {
        var go = new GameObject("Anime HUD", typeof(Canvas), typeof(CanvasScaler));
        go.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand; // nothing overlaps on narrow windows
        var hud = go.AddComponent<GameHUD>();
        hud.font = displayFont;
        Transform t = go.transform;

        hud.speedLines = Fill(Ui("Speed Lines", t, Vector2.zero, default, default)).gameObject.AddComponent<SpeedLines>();
        hud.speedLines.raycastTarget = false;

        hud.gauge = Ui("Bow Tension Gauge", t, new Vector2(1, 0), new Vector2(-95, 240), new Vector2(10, 10)).gameObject.AddComponent<ArcGauge>();
        hud.gauge.raycastTarget = false;
        hud.powerText = Label("Power", t, "0%", 54, Color.white, TextAnchor.LowerRight, new Vector2(1, 0), new Vector2(-95, 28));

        var gold = new Color(1f, 0.86f, 0.3f);
        Label("Score Caption", t, "SCORE", 30, new Color(0.75f, 0.97f, 1f), TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(48, -30), 2.5f);
        hud.scoreText = Label("Score", t, "0", 68, gold, TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(46, -62), 4);
        hud.targetText = Label("Targets", t, "", 46, Color.white, TextAnchor.UpperRight, new Vector2(1, 1), new Vector2(-48, -336)); // under the camera picture
        hud.birdText = Label("Shots", t, "", 32, new Color(1f, 0.8f, 0.75f), TextAnchor.UpperRight, new Vector2(1, 1), new Vector2(-48, -398), 2.5f);
        hud.windText = Label("Wind", t, "", 30, new Color(0.7f, 1f, 0.95f), TextAnchor.UpperRight, new Vector2(1, 1), new Vector2(-48, -446), 2.5f);
        hud.inputText = Label("Input", t, "MOUSE", 28, Color.white, TextAnchor.LowerLeft, Vector2.zero, new Vector2(48, 34), 2.5f);
        hud.hintText = Label("Hint", t, "OPEN HAND aims. FIST locks the target. PULL THE FIST BACK for power. OPEN THE HAND to fire!\nMOUSE: move to aim, click to lock, pull down, click to fire",
            28, Color.white, TextAnchor.UpperCenter, new Vector2(0.5f, 1), new Vector2(0, -104), 2.5f);
        hud.tapText = Label("Power Prompt", t, "", 44, Color.white, TextAnchor.LowerCenter, new Vector2(0.5f, 0), new Vector2(220, 130), 3.5f);
        hud.reticle = Ui("Reticle", t, Vector2.one * 0.5f, Vector2.zero, Vector2.one * 120);
        hud.reticle.pivot = Vector2.one * 0.5f;
        hud.lockText = Label("Next Step", hud.reticle, "", 30, Color.white, TextAnchor.UpperCenter, new Vector2(0.5f, 0), new Vector2(0, -52), 2.5f);
        hud.lockText.enabled = false;
        Graphic Mark(bool ring)
        {
            var img = Fill(Ui(ring ? "Ring" : "Cross", hud.reticle, Vector2.zero, default, default)).gameObject.AddComponent<Image>();
            img.sprite = UiArt.Reticle(ring);
            img.raycastTarget = false;
            return img;
        }
        hud.reticleRing = Mark(true);
        hud.reticleCross = Mark(false);
        hud.popupLayer = Fill(Ui("Popups", t, Vector2.zero, default, default));
        hud.bannerText = Label("Banner", t, "STAGE CLEAR!", 150, gold, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0, 210), 7);
        return hud;
    }

    // ------------------------------------------------------------------ bird cards and guide

    static readonly Color Navy = new Color(0.13f, 0.1f, 0.25f, 0.8f);

    static Image Panel(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, Color color)
    {
        var img = Ui(name, parent, anchor, pos, size).gameObject.AddComponent<Image>();
        img.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
        img.type = Image.Type.Sliced;
        img.pixelsPerUnitMultiplier = 0.35f;
        img.color = color;
        return img;
    }

    /// <summary>Glossy lacquer button with spring animation and a sweeping glint.</summary>
    static Button Gloss(string name, Transform parent, Sprite sprite, Vector2 anchor, Vector2 pos, Vector2 size, float bob = 0)
    {
        var img = Ui(name, parent, anchor, pos, size).gameObject.AddComponent<Image>();
        img.sprite = sprite;
        img.type = sprite.border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
        var button = img.gameObject.AddComponent<Button>();
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        // Scale and tilt around the middle.
        RectTransform rt = img.rectTransform;
        rt.anchoredPosition += Vector2.Scale(Vector2.one * 0.5f - rt.pivot, size);
        rt.pivot = Vector2.one * 0.5f;

        RectTransform inset = Fill(Ui("Gloss Mask", rt, Vector2.zero, default, default));
        inset.offsetMin = Vector2.one * (size.y * 0.06f);
        inset.offsetMax = -inset.offsetMin;
        var mask = inset.gameObject;
        var maskImage = mask.AddComponent<Image>();
        maskImage.sprite = sprite;
        maskImage.type = img.type;
        maskImage.raycastTarget = false;
        mask.AddComponent<Mask>().showMaskGraphic = false;
        var glint = Ui("Glint", mask.transform, Vector2.one * 0.5f, Vector2.zero, new Vector2(size.y * 0.5f, size.y)).gameObject.AddComponent<Image>();
        glint.sprite = UiArt.Glint();
        glint.raycastTarget = false;

        var juice = img.gameObject.AddComponent<JuicyButton>();
        juice.glint = glint.rectTransform;
        juice.bob = bob;
        juice.phase = pos.x * 0.013f + pos.y * 0.007f;
        return button;
    }

    static void Icon(Button button, string icon, float size)
    {
        var img = Ui("Icon", button.transform, Vector2.one * 0.5f, new Vector2(0, 3), Vector2.one * size).gameObject.AddComponent<Image>();
        img.sprite = UiArt.Icon(icon);
        img.raycastTarget = false;
    }

    static Image Portrait(Transform parent, Bird bird, Vector2 anchor, Vector2 pos, float size)
    {
        var img = Ui("Portrait", parent, anchor, pos, Vector2.one * size).gameObject.AddComponent<Image>();
        img.sprite = bird.portrait;
        img.raycastTarget = false;
        return img;
    }

    static BirdSelector BuildBirdUi(GameHUD hud, Bird[] birds)
    {
        var input = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        input.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
        hud.gameObject.AddComponent<GraphicRaycaster>();

        Transform t = hud.transform;
        var sel = hud.gameObject.AddComponent<BirdSelector>();
        sel.cards = new Button[birds.Length];
        sel.cardFrames = new Image[birds.Length];
        sel.cardPortraits = new Image[birds.Length];
        sel.cardCounts = new Text[birds.Length];
        sel.coin = UiArt.Round("Indigo", Hex("7C86D8"), Hex("2C2A6E"));
        sel.coinSelected = UiArt.Round("Gold", Hex("FFE98A"), Hex("F08A24"));
        Sprite coral = UiArt.Round("Coral", Hex("FF7A6B"), Hex("C8264F")), teal = UiArt.Round("Teal", Hex("4FE0D0"), Hex("117E96"));
        var bar = Ui("Bird Bar", t, Vector2.zero, new Vector2(40, 78), new Vector2(820, 190));
        for (int i = 0; i < birds.Length; i++)
        {
            sel.cards[i] = Gloss("Card " + birds[i].name, bar, sel.coin, Vector2.zero, new Vector2(i * 118, 0), new Vector2(118, 118));
            sel.cardFrames[i] = sel.cards[i].GetComponent<Image>();
            Transform card = sel.cards[i].transform;
            sel.cardPortraits[i] = Portrait(card, birds[i], Vector2.one * 0.5f, new Vector2(0, 4), 94);
            sel.cardCounts[i] = Label("Count", card, "", 32, Color.white, TextAnchor.LowerRight, new Vector2(1, 0), new Vector2(-6, -4), 2.5f);
            var badge = Ui("Badge", card, Vector2.one * 0.5f, new Vector2(-42, 40), Vector2.one * 42).gameObject.AddComponent<Image>();
            badge.sprite = coral;
            badge.raycastTarget = false;
            Centered(Label("Key", badge.transform, (i + 1).ToString(), 22, Color.white, TextAnchor.MiddleCenter, Vector2.one * 0.5f, Vector2.zero, 1.5f));
        }
        sel.nameText = Label("Bird Name", bar, "", 36, Color.white, TextAnchor.LowerLeft, Vector2.zero, new Vector2(6, 136), 2.5f);
        sel.powerText = Label("Bird Power", bar, "", 28, new Color(1f, 0.9f, 0.5f), TextAnchor.LowerLeft, Vector2.zero, new Vector2(190, 138), 2.5f);
        sel.guideButton = Gloss("Guide Button", bar, teal, Vector2.zero, new Vector2(birds.Length * 118 + 10, 13), new Vector2(92, 92), 3);
        Centered(Label("?", sel.guideButton.transform, "?", 52, Color.white, TextAnchor.MiddleCenter, Vector2.one * 0.5f, Vector2.zero, 3));

        // Guide: a dimmed backdrop (click to close) with one row per bird.
        var backdrop = Fill(Ui("Bird Guide", t, Vector2.zero, default, default)).gameObject.AddComponent<Image>();
        backdrop.color = new Color(0.05f, 0.04f, 0.15f, 0.6f);
        sel.guidePanel = backdrop.gameObject;
        sel.backdropButton = backdrop.gameObject.AddComponent<Button>();
        sel.backdropButton.transition = Selectable.Transition.None;
        var board = Panel("Board", backdrop.transform, Vector2.one * 0.5f, Vector2.zero, new Vector2(1340, 1000), Color.white);
        board.sprite = UiArt.Frame("Indigo", Hex("4A3C8C"), Hex("231A52"));
        board.pixelsPerUnitMultiplier = 1;
        var top = new Vector2(0.5f, 1);
        Label("Title", board.transform, "BIRD GUIDE", 60, new Color(1f, 0.86f, 0.3f), TextAnchor.UpperCenter, top, new Vector2(0, -34), 4);
        Label("Sub", board.transform, "Trigger a power in mid-air: grab again, click, or press SPACE.  The stronger the bird, the fewer you get.", 26, new Color(0.75f, 0.97f, 1f), TextAnchor.UpperCenter, top, new Vector2(0, -112), 2);
        sel.closeButton = Gloss("Close", board.transform, coral, Vector2.one, new Vector2(14, 10), new Vector2(96, 96));
        Icon(sel.closeButton, "Close", 60);
        for (int i = 0; i < birds.Length; i++)
        {
            Bird b = birds[i];
            Color tint = Color.Lerp(b.color, Color.white, 0.35f);
            var row = Panel("Row " + b.name, board.transform, top, new Vector2(0, -166 - i * 160), new Vector2(1230, 148), new Color(1, 1, 1, 0.09f)).transform;
            var left = new Vector2(0, 1);
            var coin = Ui("Coin", row, left, new Vector2(10, -12), new Vector2(122, 122)).gameObject.AddComponent<Image>();
            coin.sprite = sel.coin;
            coin.raycastTarget = false;
            Portrait(row, b, left, new Vector2(20, -22), 102);
            Label("Name", row, $"{i + 1}. {b.displayName}", 36, tint, TextAnchor.UpperLeft, left, new Vector2(150, -12), 2.5f);
            Label("Power", row, b.powerName, 30, new Color(1f, 0.86f, 0.3f), TextAnchor.UpperLeft, left, new Vector2(400, -17), 2.5f);
            var d = Label("Description", row, b.description, 25, Color.white, TextAnchor.UpperLeft, left, new Vector2(150, -64), 1.5f);
            d.horizontalOverflow = HorizontalWrapMode.Wrap;
            d.fontStyle = FontStyle.Normal;
            d.rectTransform.sizeDelta = new Vector2(1070, 74);
        }
        sel.guidePanel.SetActive(false);
        return sel;
    }

    /// <summary>Text button on a lacquer pill.</summary>
    static Button PillButton(string name, Transform parent, string text, int font, Sprite sprite, Vector2 anchor, Vector2 pos, Vector2 size, float bob = 0)
    {
        Button b = Gloss(name, parent, sprite, anchor, pos, size, bob);
        foreach (var img in b.GetComponentsInChildren<Image>(true)) if (img.type == Image.Type.Sliced) img.pixelsPerUnitMultiplier = Mathf.Max(1, 125 / size.y);
        Centered(Label("Text", b.transform, text, font, Color.white, TextAnchor.MiddleCenter, Vector2.one * 0.5f, Vector2.zero, Mathf.Max(1.5f, font * 0.06f))).offsetMin = new Vector2(0, size.y * 0.09f);
        return b;
    }

    /// <summary>Top right on every screen: the player on camera with the tracking drawn on top.</summary>
    static void BuildCameraPanel(Transform t)
    {
        var board = Panel("Camera Panel", t, Vector2.one, new Vector2(-20, -16), new Vector2(432, 306), Color.white);
        board.sprite = UiArt.Frame("Indigo", Hex("4A3C8C"), Hex("231A52"));
        board.pixelsPerUnitMultiplier = 2;
        var panel = board.gameObject.AddComponent<CameraPanel>();
        var top = new Vector2(0.5f, 1);
        var back = Ui("Screen", board.transform, top, new Vector2(0, -20), new Vector2(392, 221)).gameObject.AddComponent<Image>();
        back.color = new Color(0.07f, 0.05f, 0.15f);
        back.raycastTarget = false;
        back.gameObject.AddComponent<RectMask2D>();
        panel.picture = Fill(Ui("Picture", back.transform, Vector2.zero, default, default)).gameObject.AddComponent<RawImage>();
        panel.picture.raycastTarget = false;
        panel.shape = panel.picture.gameObject.AddComponent<AspectRatioFitter>();
        panel.shape.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        panel.message = Label("Message", back.transform, "", 30, Color.white, TextAnchor.MiddleCenter, Vector2.one * 0.5f, Vector2.zero, 2.5f);
        Centered(panel.message);
        panel.hint = Label("Hint", back.transform, "", 23, Color.white, TextAnchor.LowerCenter, new Vector2(0.5f, 0), new Vector2(0, 6), 2.5f); // what to do next
        panel.light = Ui("Light", board.transform, Vector2.zero, new Vector2(24, 30), Vector2.one * 18).gameObject.AddComponent<Image>();
        panel.light.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        panel.light.raycastTarget = false;
        panel.caption = Label("Caption", board.transform, "CAMERA", 19, Color.white, TextAnchor.LowerLeft, Vector2.zero, new Vector2(48, 25), 1.5f);
        Sprite violet = UiArt.Pill("Violet", Hex("A98BFF"), Hex("5A34C0")), teal = UiArt.Pill("Teal", Hex("4FE0D0"), Hex("117E96")), coral = UiArt.Pill("Coral", Hex("FF7A6B"), Hex("C8264F"));
        var corner = new Vector2(1, 0);
        panel.actionButton = PillButton("Camera On Off", board.transform, "OFF", 18, coral, corner, new Vector2(-18, 15), new Vector2(76, 48));
        panel.switchButton = PillButton("Switch Camera", board.transform, "SWITCH", 15, violet, corner, new Vector2(-95, 15), new Vector2(82, 48));
        panel.centerButton = PillButton("Center Aim", board.transform, "CENTER", 15, teal, corner, new Vector2(-178, 15), new Vector2(82, 48));
        panel.actionLabel = panel.actionButton.GetComponentInChildren<Text>();
    }

    static void BuildTitle(GameModes gm, Transform t, Bird[] birds)
    {
        var shade = Fill(Ui("Title Screen", t, Vector2.zero, default, default)).gameObject.AddComponent<Image>();
        shade.color = new Color(0.06f, 0.03f, 0.12f, 0.12f);
        gm.title = shade.gameObject;
        Transform s = shade.transform;
        Vector2 left = new Vector2(0, 1);
        Text Logo(string word, float x, float y, int size, Color high, Color low)
        {
            var label = Label("Logo " + word, s, word, size, Color.white, TextAnchor.UpperLeft, left, new Vector2(x, y), 9);
            label.fontStyle = FontStyle.Italic;
            var paint = label.gameObject.AddComponent<TextGradient>();
            paint.top = high;
            paint.bottom = low;
            while (UnityEditorInternal.ComponentUtility.MoveComponentUp(paint)) { } // colours the letters before ink is added around them
            label.rectTransform.localRotation = Quaternion.Euler(0, 0, 3.5f);
            return label;
        }
        Logo("FURIOUS", 92, -96, 176, new Color(1f, 0.93f, 0.4f), new Color(1f, 0.42f, 0.12f));
        Logo("FUEL", 150, -276, 236, new Color(1f, 0.62f, 0.25f), new Color(0.92f, 0.12f, 0.24f));
        Portrait(s, birds[0], left, new Vector2(775, -318), 220).transform.localRotation = Quaternion.Euler(0, 0, -8);
        gm.playButton = PillButton("Play", s, "PLAY", 66, UiArt.Pill("Gold", Hex("FFE98A"), Hex("F08A24")), left, new Vector2(130, -580), new Vector2(430, 138), 4);
        gm.helpButton = PillButton("How To Play", s, "HOW TO PLAY", 38, UiArt.Pill("Teal", Hex("4FE0D0"), Hex("117E96")), left, new Vector2(150, -732), new Vector2(390, 100), 3);
        gm.quitButton = PillButton("Quit", s, "QUIT", 38, UiArt.Pill("Coral", Hex("FF7A6B"), Hex("C8264F")), left, new Vector2(150, -846), new Vector2(390, 100), 3);

        var dim = Fill(Ui("How To Play Screen", t, Vector2.zero, default, default)).gameObject.AddComponent<Image>();
        dim.color = new Color(0.05f, 0.04f, 0.15f, 0.6f);
        gm.help = dim.gameObject;
        var board = Panel("Board", dim.transform, Vector2.one * 0.5f, Vector2.zero, new Vector2(1240, 900), Color.white);
        board.sprite = UiArt.Frame("Indigo", Hex("4A3C8C"), Hex("231A52"));
        board.pixelsPerUnitMultiplier = 1;
        var gold = new Color(1f, 0.86f, 0.3f);
        Label("Title", board.transform, "HOW TO PLAY", 60, gold, TextAnchor.UpperCenter, new Vector2(0.5f, 1), new Vector2(0, -36), 4);
        var rows = new[]
        {
            ("GOAL", "Knock out every target before you run out of birds. Hit the TNT in the building, or make the TNT box fall: it explodes on the ground."),
            ("CAMERA", "Move your open hand to aim. Make a fist: the target turns green and is locked. Keep the fist and pull it back, away from the screen: the further, the harder the shot. Open your hand to fire. The line in the picture turns green when you are ready."),
            ("MOUSE", "Move to aim and click to lock the target. Pull the mouse down for power and click again to fire. The right button unlocks. On a touch screen: tap the target, drag down, let go."),
            ("POWER", "The further back you pull, the harder the shot. Past the gold mark the bird reaches the target."),
            ("SPECIAL", "Make a fist, click or press SPACE while the bird flies. Strong birds are few, so save them."),
            ("KEYS", "1-5 pick a bird    R next bird    T restart    M levels    TAB bird guide    C center the aim    ESC back"),
        };
        float y = -134;
        foreach (var (head, body) in rows)
        {
            Label(head, board.transform, head, 32, gold, TextAnchor.UpperLeft, left, new Vector2(62, y), 2.5f);
            var line = Label(head + " Text", board.transform, body, 27, Color.white, TextAnchor.UpperLeft, left, new Vector2(262, y - 2), 1.5f);
            line.fontStyle = FontStyle.Normal;
            line.horizontalOverflow = HorizontalWrapMode.Wrap;
            float height = head == "CAMERA" || head == "MOUSE" ? 142 : head == "SPECIAL" || head == "POWER" ? 76 : 106;
            line.rectTransform.sizeDelta = new Vector2(910, height);
            y -= height;
        }
        gm.helpClose = Gloss("Close", board.transform, UiArt.Round("Coral", Hex("FF7A6B"), Hex("C8264F")), Vector2.one, new Vector2(14, 10), new Vector2(96, 96));
        Icon(gm.helpClose, "Close", 60);
    }

    static void BuildModes(GameHUD hud, GameObject[] stages, SlingshotController sling, Bird[] birds)
    {
        var info = new[]
        {
            ("EASY", "CHERRY BLOSSOMS", "TUNG TUNG TUNG SAHUR", "FF8FB8"),
            ("NORMAL", "NIGHT", "BONECA AMBALABU", "7C8CFF"),
            ("HARD", "SNOW MOUNTAIN", "BRR BRR PATAPIM", "4CC3F0"),
            ("EXPERT", "TROPICAL BEACH", "TRALALERO TRALALA", "FF9A3C"),
        };
        float[] firepower = { 1.4f, 1.9f, 2.6f, 2.6f }; // no wind: a locked target is where the bird goes

        Transform t = hud.transform;
        var gm = new GameObject("Game Modes").AddComponent<GameModes>();
        gm.sun = sunLight;
        gm.terrain = terrainRenderer;
        gm.grassField = grassField;
        gm.spires = spireRoots.ToArray();
        foreach (var hidden in new[] { nightProps, alpineProps, beachProps, firefliesFx, snowFx, sprayFx, nightLife, snowLife, seaLife }) hidden.SetActive(false);
        gm.modes = new GameModes.Mode[info.Length];
        gm.modeButtons = new Button[info.Length];
        var top = new Vector2(0.5f, 1);

        gm.slingshot = sling;
        gm.openButton = Gloss("Mode Button", t, UiArt.Pill("Violet", Hex("A98BFF"), Hex("5A34C0")), top, new Vector2(0, -14), new Vector2(250, 84), 2);
        gm.openLabel = Label("Mode", gm.openButton.transform, "EASY", 34, Color.white, TextAnchor.MiddleCenter, Vector2.one * 0.5f, Vector2.zero, 2.5f);
        Centered(gm.openLabel).offsetMin = new Vector2(0, 8);
        gm.restartButton = Gloss("Restart Button", t, UiArt.Round("Coral", Hex("FF7A6B"), Hex("C8264F")), top, new Vector2(-182, -10), new Vector2(92, 92));
        Icon(gm.restartButton, "Restart", 62);
        gm.newBirdButton = Gloss("New Bird Button", t, UiArt.Round("Teal", Hex("4FE0D0"), Hex("117E96")), top, new Vector2(182, -10), new Vector2(92, 92));
        Icon(gm.newBirdButton, "Next", 60);

        var menu = Fill(Ui("Mode Menu", t, Vector2.zero, default, default)).gameObject.AddComponent<Image>();
        menu.color = new Color(0.06f, 0.03f, 0.12f, 0.42f);
        gm.menu = menu.gameObject;
        Label("Title", menu.transform, "CHOOSE A LEVEL", 84, new Color(1f, 0.86f, 0.3f), TextAnchor.UpperCenter, top, new Vector2(0, -90), 6);
        gm.menuHint = Label("Sub", menu.transform, "Click, or press 1 / 2 / 3 / 4", 36, new Color(0.75f, 0.97f, 1f), TextAnchor.UpperCenter, top, new Vector2(0, -206), 3);
        var bottom = new Vector2(0.5f, 0);
        gm.backButton = PillButton("Back", menu.transform, "BACK", 38, UiArt.Pill("Violet", Hex("A98BFF"), Hex("5A34C0")), bottom, new Vector2(-170, 50), new Vector2(310, 100));
        gm.homeButton = PillButton("Main Menu", menu.transform, "MAIN MENU", 38, UiArt.Pill("Coral", Hex("FF7A6B"), Hex("C8264F")), bottom, new Vector2(170, 50), new Vector2(310, 100));
        gm.hud = t.Cast<Transform>().Where(c => c != menu.transform && c.name != "Bird Guide" && c.name != "Speed Lines").Select(c => c.gameObject.AddComponent<CanvasGroup>()).ToArray();
        BuildTitle(gm, t, birds);
        BuildCameraPanel(t);
        t.Find("Bird Guide").SetAsLastSibling();
        gm.help.transform.SetAsLastSibling();
        gm.title.SetActive(false);
        gm.help.SetActive(false);
        var photos = new Image[info.Length];
        for (int i = 0; i < info.Length; i++)
        {
            Color c = Hex(info[i].Item4);
            gm.modes[i] = new GameModes.Mode { label = info[i].Item1, place = info[i].Item2, enemy = info[i].Item3, color = c, stage = stages[i], firepower = firepower[i] };
            GameModes.Mode mode = gm.modes[i];
            mode.sky = new[] { skyDay, skyNight, skyMountain, skyBeach }[i];
            mode.ground = i == 2 ? groundSnow : ground;
            mode.grass = i == 2 ? grassSnow : grass;
            mode.lightColor = Hex(new[] { "FFD39A", "A9C0FF", "FFD2AC", "FFE7BE" }[i]);
            mode.lightIntensity = new[] { 1.75f, 1.15f, 1.8f, 1.8f }[i];
            mode.lightFrom = new[] { new Vector3(-0.78f, 0.5f, 0.2f), new Vector3(-0.6f, 0.62f, 0.2f), new Vector3(-0.78f, 0.42f, 0.16f), new Vector3(-0.7f, 0.66f, -0.1f) }[i];
            mode.skySun = new Vector3[] { SunDay, SunNight, SunMountain, SunBeach }[i];
            mode.ambientSky = new[] { new Color(0.98f, 1.06f, 1.25f), new Color(0.95f, 1.08f, 1.4f), new Color(0.94f, 1.06f, 1.4f), new Color(0.98f, 1.12f, 1.3f) }[i];
            mode.ambientGround = new[] { new Color(1.05f, 0.88f, 0.7f), new Color(0.7f, 0.75f, 0.95f), new Color(0.9f, 0.86f, 1f), new Color(1.2f, 1.05f, 0.84f) }[i];
            mode.fogColor = Hex(new[] { "C2D6E6", "22376C", "B4AACB", "A9D3E4" }[i]);
            mode.sunHaze = new[] { new Color(1.5f, 1.08f, 0.66f, 0.95f), new Color(0.34f, 0.46f, 0.8f, 0.8f), new Color(1.5f, 0.98f, 0.74f, 0.8f), new Color(1.35f, 1.2f, 0.95f, 0.75f) }[i];
            mode.mist = new[] { new Vector3(0.85f, -2f, 13f), new Vector3(0.75f, -2f, 11f), new Vector3(0.9f, -2f, 15f), new Vector3(0.12f, -1f, 9f) }[i];
            mode.fogRange = new[] { new Vector2(20, 760), new Vector2(20, 620), new Vector2(20, 700), new Vector2(20, 1300) }[i];
            mode.tint = new[] { Color.white, new Color(0.34f, 0.42f, 0.66f), Color.white, Color.white }[i];
            mode.spireRock = i == 2 ? rock : stone;
            mode.extras = new[] { new[] { inland, meadow, petalsFx, sunShafts, dayLife }, new[] { inland, meadow, nightProps, firefliesFx, nightLife }, new[] { inland, alpineProps, snowFx, snowLife }, new[] { beachProps, sprayFx, seaLife } }[i];
            gm.modeButtons[i] = Gloss("Mode " + info[i].Item1, menu.transform, UiArt.Medal(info[i].Item1, c), Vector2.one * 0.5f, new Vector2((i - 1.5f) * 452, -50), new Vector2(390, 390), 7);
            Transform medal = gm.modeButtons[i].transform;
            var middle = Vector2.one * 0.5f;
            photos[i] = Ui("Photo", medal, middle, new Vector2(0, 5), new Vector2(278, 278)).gameObject.AddComponent<Image>();
            photos[i].raycastTarget = false;
            photos[i].transform.SetSiblingIndex(0); // under the sweeping glint
            for (int star = 0; star < info.Length; star++) // difficulty
            {
                float off = star - (info.Length - 1) * 0.5f;
                var img = Ui("Star", medal, middle, new Vector2(off * 66, 176 - off * off * 11), Vector2.one * (78 - Mathf.Abs(off) * 6)).gameObject.AddComponent<Image>();
                img.sprite = UiArt.Star(star <= i);
                img.raycastTarget = false;
                img.transform.localRotation = Quaternion.Euler(0, 0, -off * 11);
            }
            var ribbon = Ui("Ribbon", medal, middle, new Vector2(0, -138), new Vector2(436, 118)).gameObject.AddComponent<Image>();
            ribbon.sprite = UiArt.Ribbon(info[i].Item1, c);
            ribbon.raycastTarget = false;
            Label("Name", ribbon.transform, $"{i + 1}  {info[i].Item1}", 48, Color.white, TextAnchor.MiddleCenter, middle, new Vector2(0, 12), 3.5f);
            Label("Stage", medal, info[i].Item2, 34, Color.Lerp(c, Color.white, 0.55f), TextAnchor.MiddleCenter, middle, new Vector2(0, -222), 2.5f);
        }

        for (int i = 0; i < info.Length; i++)
        {
            gm.ShowStage(i);
            photos[i].sprite = PhotographStage("Mode" + i, i == 3 ? new Vector3(3.5f, 4.6f, 9f) : new Vector3(-5f, 5.2f, 8f));
        }
        gm.ShowStage(0);
    }

    /// <summary>Real in-engine picture of the active stage for its menu card.</summary>
    static Sprite PhotographStage(string name, Vector3 from)
    {
        var cam = Empty("Photo Camera", null, from).AddComponent<Camera>();
        cam.transform.LookAt(new Vector3(0.5f, 5f, FortZ));
        cam.fieldOfView = 40;
        cam.farClipPlane = 1400;
        cam.allowHDR = true;
        cam.GetUniversalAdditionalCameraData().renderPostProcessing = true;
        var rt = new RenderTexture(700, 700, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        var tex = new Texture2D(700, 700, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 700, 700), 0, 0);
        RenderTexture.active = null;
        cam.targetTexture = null;
        Object.DestroyImmediate(cam.gameObject);
        Object.DestroyImmediate(rt);
        Sprite sprite = UiArt.SavePhoto("Photo" + name, tex, 350);
        Object.DestroyImmediate(tex);
        return sprite;
    }

    static RectTransform Centered(Text t) => Fill(t.rectTransform);
}
