using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>All one-shot effects. Particle systems are built once in Awake and reused through Emit.</summary>
public class AnimeVFX : MonoBehaviour
{
    public static AnimeVFX Instance { get; private set; }

    public Material glowMaterial, starMaterial, ringMaterial, petalMaterial;
    public Material smokeMaterial, woodMaterial, crystalMaterial, stoneMaterial;
    public Material fireMaterial, scorchMaterial, waveMaterial;
    public Mesh splinterMesh, shardMesh, groundQuad;

    ParticleSystem stars, rings, sparks, feathers, smoke, splinters, shards, rocks, fire, soot, embers;
    float blastGlow, blastReach;
    Vector3 blastAt;
    static readonly int BlastAt = Shader.PropertyToID("_BlastAt"), BlastColor = Shader.PropertyToID("_BlastColor");

    void Awake()
    {
        Instance = this;
        stars = Billboard("Stars", starMaterial, Over(0.35f, 1f, 0.9f));
        rings = Billboard("Rings", ringMaterial, AnimationCurve.EaseInOut(0, 0.15f, 1, 1f));
        sparks = Billboard("Sparks", glowMaterial, Over(1f, 0.9f, 0f), 0.9f);
        var stretch = sparks.GetComponent<ParticleSystemRenderer>();
        stretch.renderMode = ParticleSystemRenderMode.Stretch;
        stretch.velocityScale = 0.05f;
        stretch.lengthScale = 1.5f;
        feathers = Billboard("Feathers", petalMaterial, Over(1f, 1f, 0.2f), 0.25f, 2.5f);
        smoke = Billboard("Smoke", smokeMaterial, AnimationCurve.EaseInOut(0, 0.45f, 1, 1.5f), -0.06f, 2.2f);
        splinters = MeshSystem("Splinters", woodMaterial, splinterMesh, Over(1f, 1f, 0f), 1f, 0.2f);
        shards = MeshSystem("Shards", crystalMaterial, shardMesh, Over(1f, 1f, 0f), 1f, 0.2f);
        fire = Billboard("Fire", fireMaterial, Over(0.45f, 1f, 1.25f), -0.12f, 3f);
        var burn = fire.colorOverLifetime; // alpha drives the burn-out, so it falls steadily
        var ramp = new Gradient();
        ramp.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
        burn.color = ramp;
        soot = Billboard("Soot", smokeMaterial, AnimationCurve.EaseInOut(0, 0.5f, 1, 1.7f), -0.1f, 1.1f);
        embers = Billboard("Embers", glowMaterial, Over(1f, 0.8f, 0f), 0.55f, 0.6f);
        var flicker = embers.noise;
        flicker.enabled = true;
        flicker.strength = 2.2f;
        flicker.frequency = 0.7f;
        Shader.SetGlobalColor(BlastColor, Color.black);
        rocks = MeshSystem("Rocks", stoneMaterial, shardMesh, Over(1f, 1f, 0f), 1.2f, 0.1f);
    }

    static AnimationCurve Over(float start, float middle, float end) =>
        new AnimationCurve(new Keyframe(0, start), new Keyframe(0.25f, middle), new Keyframe(0.6f, middle), new Keyframe(1, end));

    ParticleSystem Create(string label, Material material, AnimationCurve size, float gravity, float drag)
    {
        var go = new GameObject(label);
        go.SetActive(false); // configure before it can play
        go.transform.SetParent(transform, false);
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.playOnAwake = false;
        main.loop = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 400;
        main.gravityModifier = gravity;
        var emission = ps.emission;
        emission.enabled = false;
        var shape = ps.shape;
        shape.enabled = false;
        var overLife = ps.sizeOverLifetime;
        overLife.enabled = true;
        overLife.size = new ParticleSystem.MinMaxCurve(1f, size);
        if (drag > 0)
        {
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.limit = 100f;
            limit.drag = drag;
            limit.multiplyDragByParticleSize = false;
            limit.multiplyDragByParticleVelocity = false;
        }
        ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = material;
        go.SetActive(true);
        return ps;
    }

    ParticleSystem Billboard(string label, Material m, AnimationCurve size, float gravity = 0f, float drag = 0f)
    {
        var ps = Create(label, m, size, gravity, drag);
        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                  new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 0.55f), new GradientAlphaKey(0, 1) });
        fade.color = g;
        ps.GetComponent<ParticleSystemRenderer>().maxParticleSize = 3f;
        return ps;
    }

    ParticleSystem MeshSystem(string label, Material m, Mesh mesh, AnimationCurve size, float gravity, float drag)
    {
        var ps = Create(label, m, size, gravity, drag);
        var main = ps.main;
        main.startRotation3D = true;
        var r = ps.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Mesh;
        r.mesh = mesh;
        r.enableGPUInstancing = false; // the debris shader has no procedural-instancing variant
        r.alignment = ParticleSystemRenderSpace.World;
        r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal,
        });
        return ps;
    }

    static void Emit(ParticleSystem ps, Vector3 pos, Vector3 vel, float size, float life, Color color, float spin = 0f)
    {
        var p = new ParticleSystem.EmitParams
        {
            position = pos,
            velocity = vel,
            startSize = size,
            startLifetime = life,
            startColor = color,
        };
        if (ps.main.startRotation3D)
        {
            p.rotation3D = Random.insideUnitSphere * 180f;
            p.angularVelocity3D = Random.insideUnitSphere * spin;
        }
        else
        {
            p.rotation = Random.Range(0, 360f);
            p.angularVelocity = Random.Range(-spin, spin);
        }
        ps.Emit(p, 1);
    }

    /// <summary>Star flash, shockwave, smoke and sparks; heavy hits add splinters, shake and hitstop.</summary>
    public void Impact(Vector3 pos, Vector3 normal, float scale, bool heavy)
    {
        Vector3 toCam = (Camera.main.transform.position - pos).normalized;
        Emit(stars, pos + toCam * 0.8f, Vector3.zero, 3.4f * scale, 0.22f, new Color(1f, 0.82f, 0.3f));
        Emit(rings, pos + toCam * 0.6f, Vector3.zero, 5f * scale, 0.38f, new Color(1f, 0.95f, 0.8f, 0.8f));
        int n = heavy ? 12 : 4;
        for (int i = 0; i < n; i++)
        {
            Vector3 dir = (normal + Random.onUnitSphere * 1.2f).normalized;
            Emit(smoke, pos + dir * 0.3f, dir * Random.Range(2f, 6f) * scale, Random.Range(0.6f, 1.5f) * scale, Random.Range(0.6f, 1.2f), Color.white, 60f);
        }
        for (int i = 0; i < n * 2; i++)
        {
            Vector3 dir = (normal + Random.onUnitSphere).normalized;
            Emit(sparks, pos, dir * Random.Range(5f, 15f) * scale, Random.Range(0.12f, 0.3f), Random.Range(0.35f, 0.8f), new Color(1f, Random.Range(0.5f, 0.9f), 0.25f));
        }
        if (!heavy) { AnimeCameraRig.Instance.Shake(0.1f * scale); return; }
        Splinters(pos, Vector3.one * 0.2f, 8);
        AnimeCameraRig.Instance.Shake(0.5f * scale);
        AnimeCameraRig.Instance.Hitstop();
    }

    void Splinters(Vector3 pos, Vector3 extents, int count)
    {
        for (int i = 0; i < count; i++)
            Emit(splinters, pos + Vector3.Scale(Random.insideUnitSphere, extents), Random.onUnitSphere * Random.Range(2f, 7f) + Vector3.up * 3f,
                Random.Range(0.4f, 1f), Random.Range(0.8f, 1.6f), Color.white, 600f);
    }

    public void Shatter(Vector3 pos, Vector3 extents, Destructible.Kind kind)
    {
        Poof(pos, 0.5f);
        if (kind == Destructible.Kind.Wood) { Splinters(pos, extents, 14); return; }

        bool glass = kind == Destructible.Kind.Glass;
        for (int i = 0; i < 16; i++)
            Emit(glass ? shards : rocks, pos + Vector3.Scale(Random.insideUnitSphere, extents),
                Random.onUnitSphere * Random.Range(2f, 6f) + new Vector3(0, 2f, 2f),
                Random.Range(0.15f, 0.45f), Random.Range(0.7f, 1.5f), Color.white, 500f);
        for (int i = 0; glass && i < 8; i++)
            Emit(sparks, pos, Random.onUnitSphere * Random.Range(2f, 8f), 0.16f, 0.6f, new Color(0.4f, 1f, 1f));
    }

    public void Poof(Vector3 pos, float scale)
    {
        for (int i = 0; i < 7; i++)
            Emit(smoke, pos + Random.insideUnitSphere * 0.4f * scale, Random.onUnitSphere * 2f * scale + Vector3.up,
                Random.Range(0.7f, 1.4f) * scale, Random.Range(0.5f, 0.9f), Color.white, 60f);
    }

    public void Feathers(Vector3 pos, int count, Color color)
    {
        for (int i = 0; i < count; i++)
            Emit(feathers, pos, Random.onUnitSphere * Random.Range(2f, 6f) + Vector3.up * 1.5f, Random.Range(0.2f, 0.42f), Random.Range(1f, 2.2f),
                Random.value > 0.3f ? color : new Color(1f, 0.9f, 0.7f), 260f);
    }

    static readonly Color Gust = new Color(0.82f, 0.97f, 1f), Dust = new Color(0.78f, 0.7f, 0.6f);

    /// <summary>Flash when a bird triggers its power, followed by that bird's own signature.</summary>
    public void PowerBurst(BirdPower power, Vector3 pos, Vector3 dir, Color color)
    {
        Color bright = Color.Lerp(color, Color.white, 0.3f);
        if (power != BirdPower.Triple) // three small flashes instead of a big one
        {
            Emit(stars, pos, Vector3.zero, 3f, 0.25f, bright);
            for (int i = 0; i < 2; i++) Emit(rings, pos, Vector3.zero, 3.5f + i * 2f, 0.35f + i * 0.12f, bright);
        }
        for (int i = 0; i < 20; i++) Emit(sparks, pos, Random.onUnitSphere * Random.Range(4f, 12f), 0.22f, Random.Range(0.3f, 0.6f), bright);
        Vector3 side = Vector3.Cross(Vector3.up, dir).normalized;
        switch (power)
        {
            case BirdPower.Wind:
                for (int i = 0; i < 4; i++) Emit(rings, pos + dir * (i * 1.3f), dir * 7f, 2.2f + i * 1.1f, 0.45f, Gust);
                for (int i = 0; i < 16; i++)
                {
                    float a = i / 16f * Mathf.PI * 2;
                    Vector3 around = side * Mathf.Cos(a) + Vector3.up * Mathf.Sin(a);
                    Emit(smoke, pos + around, around * 5f + dir * 6f, Random.Range(0.5f, 1.1f), 0.6f, Gust, 90f);
                }
                break;
            case BirdPower.Triple:
                foreach (int s in new[] { -1, 0, 1 })
                {
                    Emit(stars, pos + side * (s * 1.2f), dir * 14f, 1.1f, 0.25f, color * 0.7f);
                    Emit(rings, pos + side * (s * 1.2f), side * (s * 5f) + dir * 14f, 1.7f, 0.4f, new Color(color.r, color.g, color.b, 0.45f));
                }
                Feathers(pos, 24, color);
                break;
            case BirdPower.Rock:
                for (int i = 0; i < 20; i++) Emit(rocks, pos, Random.onUnitSphere * Random.Range(4f, 9f) + dir * 8f, Random.Range(0.18f, 0.5f), Random.Range(0.6f, 1.1f), Color.white, 600f);
                for (int i = 0; i < 14; i++) Emit(smoke, pos, Random.onUnitSphere * 5f + dir * 5f, Random.Range(0.9f, 1.8f), Random.Range(0.5f, 0.9f), Dust, 60f);
                AnimeCameraRig.Instance.Shake(0.5f);
                break;
        }
    }

    /// <summary>What a flying bird leaves behind. Called every physics step until it hits something.</summary>
    public void Flight(BirdPower power, Vector3 pos, Vector3 velocity, float size, Color color)
    {
        Vector3 dir = velocity.normalized, drift = velocity * 0.12f, side = Vector3.Cross(Vector3.up, dir).normalized;
        switch (power)
        {
            case BirdPower.None:
                if (Random.value < 0.35f) Emit(feathers, pos - dir * 0.4f, drift + Random.insideUnitSphere * 1.5f, Random.Range(0.16f, 0.3f), 0.9f, color, 260f);
                break;
            case BirdPower.Wind: // two streams coiling around the path
                foreach (int s in new[] { 0, 1 })
                {
                    float a = Time.time * 22f + s * Mathf.PI;
                    Vector3 around = side * Mathf.Cos(a) + Vector3.Cross(dir, side) * Mathf.Sin(a);
                    Emit(smoke, pos + around * 0.75f, drift + around * 1.2f, 0.5f, 0.5f, Gust, 90f);
                    Emit(sparks, pos + around * 0.75f, drift * 2f, 0.12f, 0.35f, new Color(0.6f, 1f, 1f));
                }
                break;
            case BirdPower.Bomb:
                float grey = Random.Range(0.18f, 0.32f);
                Emit(soot, pos - dir * 0.5f, drift + Random.insideUnitSphere * 0.6f, Random.Range(0.45f, 0.8f), Random.Range(0.5f, 0.9f), new Color(grey, grey, grey, 0.7f), 60f);
                break;
            case BirdPower.Triple:
                Emit(sparks, pos + Random.insideUnitSphere * 0.3f, drift + Random.insideUnitSphere, 0.2f, 0.5f, new Color(1f, 0.85f, 0.25f));
                if (Random.value < 0.25f) Emit(stars, pos - dir * 0.5f, drift, 0.55f, 0.35f, new Color(1f, 0.9f, 0.4f));
                break;
            case BirdPower.Rock:
                Emit(smoke, pos - dir * (0.4f * size), drift + Random.insideUnitSphere, Random.Range(0.5f, 0.9f) * size, Random.Range(0.4f, 0.8f), Dust, 60f);
                if (Random.value < 0.4f) Emit(rocks, pos + Random.insideUnitSphere * (0.4f * size), drift * 2f, Random.Range(0.1f, 0.2f), 0.8f, Color.white, 500f);
                break;
        }
    }

    public void FuseSpark(Vector3 pos) =>
        Emit(sparks, pos, Random.onUnitSphere * Random.Range(0.8f, 2.6f) + Vector3.up, Random.Range(0.07f, 0.13f), Random.Range(0.15f, 0.35f), new Color(1f, Random.Range(0.55f, 0.9f), 0.25f));

    /// <summary>Added to the normal impact: the bird's own way of hitting.</summary>
    public void Hit(BirdPower power, Vector3 pos, Vector3 normal, Color color)
    {
        if (power == BirdPower.Bomb) return; // the fireball says it all
        Feathers(pos, power == BirdPower.None ? 16 : 8, color);
        if (power == BirdPower.Triple)
            for (int i = 0; i < 10; i++) Emit(sparks, pos, (normal + Random.onUnitSphere).normalized * Random.Range(5f, 11f), 0.22f, 0.5f, new Color(1f, 0.85f, 0.25f));
        if (power != BirdPower.Rock) return;
        for (int i = 0; i < 18; i++) Emit(rocks, pos, (normal + Random.onUnitSphere).normalized * Random.Range(4f, 12f), Random.Range(0.2f, 0.6f), Random.Range(0.8f, 1.5f), Color.white, 600f);
        for (int i = 0; i < 18; i++)
        {
            float a = i / 18f * Mathf.PI * 2;
            Vector3 outward = Quaternion.FromToRotation(Vector3.up, normal) * new Vector3(Mathf.Cos(a), 0.15f, Mathf.Sin(a));
            Emit(smoke, pos + outward * 0.5f, outward * Random.Range(6f, 9f), Random.Range(0.9f, 1.6f), Random.Range(0.6f, 1f), Dust, 60f);
        }
        AnimeCameraRig.Instance.Shake(0.9f);
    }

    /// <summary>The bomb bird and TNT: white flash, boiling fireball, ground shockwave, smoke column, embers and a scorch mark.</summary>
    public void Detonation(Vector3 pos, float scale) => StartCoroutine(Detonate(pos, scale));

    static Color Seed() => new Color(1, 1, Random.value, 1);

    IEnumerator Detonate(Vector3 pos, float scale)
    {
        blastAt = pos + Vector3.up;
        blastReach = 26f * scale;
        blastGlow = 1f;
        Emit(sparks, pos, Vector3.zero, 11f * scale, 0.08f, new Color(1f, 0.9f, 0.7f, 0.7f));
        Emit(stars, pos, Vector3.zero, 13f * scale, 0.16f, new Color(1f, 0.9f, 0.55f));
        Emit(rings, pos, Vector3.zero, 17f * scale, 0.42f, new Color(1f, 0.82f, 0.5f, 0.8f));
        for (int i = 0; i < 30; i++)
        {
            Vector3 dir = Random.onUnitSphere;
            dir.y = Mathf.Abs(dir.y) * 1.1f;
            Emit(fire, pos + dir * 0.5f, dir * Random.Range(5f, 15f) * scale, Random.Range(2.4f, 4.6f) * scale, Random.Range(0.5f, 1.05f), Seed(), 40f);
        }
        for (int i = 0; i < 60; i++)
        {
            Vector3 dir = (Random.onUnitSphere + Vector3.up * 0.7f).normalized;
            Emit(embers, pos, dir * Random.Range(7f, 22f) * scale, Random.Range(0.1f, 0.26f), Random.Range(1.1f, 2.6f), new Color(1f, Random.Range(0.35f, 0.75f), 0.12f));
        }
        for (int i = 0; i < 26; i++)
            Emit(i % 2 == 0 ? rocks : splinters, pos, (Random.onUnitSphere + Vector3.up).normalized * Random.Range(7f, 17f) * scale, Random.Range(0.25f, 0.8f), Random.Range(1.1f, 2f), Color.white, 700f);
        Ground(pos, scale);
        AnimeCameraRig.Instance.Shake(1.4f);
        AnimeCameraRig.Instance.Hitstop();

        // The column climbs after the flash: fire first, then soot rolling into a cap.
        for (int step = 0; step < 16; step++)
        {
            yield return ColumnStep;
            float h = step / 15f;
            Vector3 at = pos + Vector3.up * (h * 5.5f * scale) + Random.insideUnitSphere * 0.6f;
            if (step < 9) Emit(fire, at, Vector3.up * 5f + Random.insideUnitSphere * 2f, Random.Range(2f, 3.2f) * scale, Random.Range(0.45f, 0.8f), Seed(), 40f);
            float grey = Random.Range(0.16f, 0.3f);
            Vector3 roll = Random.insideUnitSphere * Mathf.Lerp(1.5f, 4f, h);
            for (int i = 0; i < 2; i++)
                Emit(soot, at, Vector3.up * Random.Range(2f, 4.5f) + roll * (i == 0 ? 1 : -1), Random.Range(2f, 3.6f) * scale, Random.Range(1.6f, 2.8f), new Color(grey * 1.15f, grey, grey * 0.95f, 0.8f), 35f);
        }
    }

    /// <summary>Shockwave ring, dust skirt and soot on whatever surface lies below the blast.</summary>
    void Ground(Vector3 pos, float scale)
    {
        if (!Physics.Raycast(pos + Vector3.up * 0.2f, Vector3.down, out RaycastHit hit, 14f, ~0, QueryTriggerInteraction.Ignore)) return;
        while (hit.rigidbody) // look through blocks: they are about to leave
            if (!Physics.Raycast(hit.point + Vector3.down * 0.05f, Vector3.down, out hit, 14f, ~0, QueryTriggerInteraction.Ignore)) return;
        for (int i = 0; i < 22; i++)
        {
            float a = i / 22f * Mathf.PI * 2;
            var dir = new Vector3(Mathf.Cos(a), 0.12f, Mathf.Sin(a));
            Emit(smoke, hit.point + dir + Vector3.up * 0.3f, dir * Random.Range(9f, 14f) * scale, Random.Range(1.2f, 2.2f) * scale, Random.Range(0.7f, 1.2f), new Color(1f, 0.9f, 0.76f, 0.75f), 60f);
        }
        StartCoroutine(Decal(waveMaterial, hit.point + hit.normal * 0.12f, hit.normal, 2f * scale, 24f * scale, 0.5f, new Color(1f, 0.85f, 0.6f, 0.9f)));
        StartCoroutine(Decal(scorchMaterial, hit.point + hit.normal * 0.05f, hit.normal, 6.5f * scale, 6.5f * scale, 7f, Seed()));
    }

    IEnumerator Decal(Material material, Vector3 at, Vector3 normal, float from, float to, float life, Color color)
    {
        var go = new GameObject("Blast Decal");
        go.transform.SetPositionAndRotation(at, Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0, Random.Range(0, 360f), 0));
        var mesh = Instantiate(groundQuad);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        var colors = new Color[mesh.vertexCount];
        for (float t = 0; t < 1; t += Time.deltaTime / life)
        {
            go.transform.localScale = Vector3.one * Mathf.Lerp(from, to, 1 - (1 - t) * (1 - t) * (1 - t));
            var c = color;
            c.a *= 1 - t;
            for (int i = 0; i < colors.Length; i++) colors[i] = c;
            mesh.colors = colors;
            yield return null;
        }
        Destroy(mesh);
        Destroy(go);
    }

    static readonly WaitForSeconds ColumnStep = new WaitForSeconds(0.045f), ConfettiStep = new WaitForSeconds(0.03f); // made once and reused
    static readonly Color[] Party = { new Color(1f, 0.35f, 0.3f), new Color(1f, 0.78f, 0.25f), new Color(0.35f, 0.9f, 1f), new Color(0.55f, 1f, 0.4f), new Color(1f, 0.5f, 0.85f), new Color(0.7f, 0.55f, 1f) };

    /// <summary>Rockets above the beaten fort, and confetti over everything.</summary>
    public void Fireworks(float floor, float seconds) => StartCoroutine(Celebrate(floor, seconds));

    IEnumerator Celebrate(float floor, float seconds)
    {
        ParticleSystem burst = Billboard("Fireworks", glowMaterial, Over(1f, 0.85f, 0f), 0.35f, 1.5f), paper = Billboard("Confetti", petalMaterial, Over(1f, 1f, 0.7f), 0.12f, 1.2f);
        foreach (var ps in new[] { burst, paper }) { var main = ps.main; main.maxParticles = 1600; }
        var sway = paper.noise;
        sway.enabled = true;
        sway.strength = 0.8f;
        float end = Time.time + seconds, nextRocket = 0f;
        while (Time.time < end)
        {
            if (Time.time >= nextRocket && Time.time < end - 0.7f)
            {
                nextRocket = Time.time + Random.Range(0.16f, 0.42f);
                StartCoroutine(Rocket(burst, new Vector3(Random.Range(-15f, 15f), floor + 1f, Random.Range(37f, 46f)), Random.Range(11f, 18f)));
            }
            Transform cam = Camera.main.transform;
            for (int i = 0; i < 3; i++)
                Emit(paper, cam.position + cam.forward * Random.Range(6f, 16f) + cam.right * Random.Range(-9f, 9f) + cam.up * Random.Range(4f, 7f),
                    new Vector3(Random.Range(-1f, 1f), -2.2f, Random.Range(-1f, 1f)), Random.Range(0.12f, 0.26f), 3.2f, Party[Random.Range(0, Party.Length)], 400f);
            yield return ConfettiStep;
        }
    }

    IEnumerator Rocket(ParticleSystem burst, Vector3 from, float height)
    {
        Color color = Party[Random.Range(0, Party.Length)], second = Party[Random.Range(0, Party.Length)];
        Vector3 top = from + new Vector3(Random.Range(-2f, 2f), height, 0);
        for (float t = 0; t < 1; t += Time.deltaTime / 0.55f)
        {
            Emit(burst, Vector3.Lerp(from, top, t * (2 - t)), Random.insideUnitSphere * 0.5f, 0.7f, 0.4f, new Color(1f, 0.85f, 0.55f));
            yield return null;
        }
        Emit(stars, top, Vector3.zero, 9f, 0.2f, color);
        Emit(rings, top, Vector3.zero, 16f, 0.5f, color);
        int count = 80;
        float speed = Random.Range(9f, 14f);
        bool ring = Random.value < 0.3f;
        Quaternion tilt = Random.rotation;
        for (int i = 0; i < count; i++)
        {
            float y = 1 - 2f * (i + 0.5f) / count, a = i * 2.39996f, q = Mathf.Sqrt(1 - y * y);
            Vector3 dir = ring ? tilt * new Vector3(Mathf.Cos(i * Mathf.PI * 2 / count), 0, Mathf.Sin(i * Mathf.PI * 2 / count)) : new Vector3(Mathf.Cos(a) * q, y, Mathf.Sin(a) * q);
            Emit(burst, top, dir * speed * (i % 3 == 0 ? 0.6f : 1f), Random.Range(0.65f, 1.1f), Random.Range(1.1f, 1.9f), i % 3 == 0 ? second : color);
        }
    }

    void Update()
    {
        if (blastGlow <= 0) return;
        blastGlow = Mathf.Max(0, blastGlow - Time.deltaTime * 1.5f);
        float glow = blastGlow * blastGlow * (0.85f + 0.15f * Mathf.Sin(Time.time * 60f));
        Shader.SetGlobalVector(BlastAt, new Vector4(blastAt.x, blastAt.y, blastAt.z, blastReach));
        Shader.SetGlobalColor(BlastColor, new Color(4f, 1.9f, 0.6f) * glow);
    }

    void OnDisable() => Shader.SetGlobalColor(BlastColor, Color.black);

    /// <summary>Called every physics step while a whirlwind is alive.</summary>
    public void Twister(Vector3 center, float age, float height)
    {
        for (int i = 0; i < 8; i++)
        {
            // Two spiral arms climb the funnel, which widens toward the top.
            float h = Random.value, a = age * 16f + (i % 2) * Mathf.PI + h * 7f, r = Mathf.Lerp(0.45f, 2.6f, h * h * 0.6f + h * 0.4f);
            var radial = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            Vector3 p = center + radial * r + Vector3.up * (h * height), v = Vector3.Cross(Vector3.up, radial) * -9f + Vector3.up * 4f;
            if (i < 4) Emit(smoke, p, v, Mathf.Lerp(0.45f, 1.1f, h), 0.45f, Gust, 90f);
            else if (i == 4) Emit(feathers, p, v, 0.28f, 0.6f, new Color(0.5f, 0.8f, 0.35f), 260f); // leaves
            else Emit(sparks, p, v, 0.14f, 0.35f, new Color(0.65f, 1f, 1f));
        }
        for (int i = 0; i < 2; i++) // dust dragged in along the floor
        {
            float a = Random.value * Mathf.PI * 2;
            var radial = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            Emit(smoke, center + radial * 2.4f + Vector3.up * 0.2f, Vector3.Cross(Vector3.up, radial) * -6f - radial * 4f, 0.7f, 0.5f, Dust, 60f);
        }
    }

    public void LaunchBurst(Vector3 pos, Vector3 dir, float power)
    {
        for (int i = 0; i < 3; i++)
            Emit(rings, pos + dir * (1.2f + i * 1.6f), dir * 2f, (4.2f - i * 0.8f) * Mathf.Lerp(0.6f, 1f, power), 0.3f + i * 0.1f, new Color(0.75f, 1f, 1f, 0.5f));
        for (int i = 0; i < 18; i++)
            Emit(sparks, pos, dir * Random.Range(6f, 22f) + Random.insideUnitSphere * 4f, 0.2f, Random.Range(0.25f, 0.5f), new Color(1f, 0.6f, 0.2f));
        for (int i = 0; i < 6; i++)
            Emit(smoke, pos + Vector3.down * 0.5f, -dir * 2f + Random.insideUnitSphere * 3f, Random.Range(0.5f, 1f), 0.7f, Color.white, 60f);
    }
}
