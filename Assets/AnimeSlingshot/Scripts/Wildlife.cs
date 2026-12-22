using UnityEngine;

/// <summary>Small living things in the scenery. One component with a few habits, so every level has something moving.</summary>
public class Wildlife : MonoBehaviour
{
    public enum Habit { Butterfly, SkyLantern, ShootingStar, Dolphin, Formation }

    public Habit habit;
    [Tooltip("Parts that beat: left wing, right wing, and so on.")]
    public Transform[] wings = new Transform[0];
    public float range = 3f, pace = 1f;

    Vector3 home, velocity, goal;
    float phase, clock, rest;
    TrailRenderer trail;
    Renderer[] parts;
    bool shown = true;

    void Awake()
    {
        home = goal = transform.position;
        phase = Mathf.Repeat(home.x * 0.731f + home.z * 1.317f, 1f);
        trail = GetComponent<TrailRenderer>();
        clock = phase * 12f;
        if (habit == Habit.ShootingStar) rest = 2f + phase * 9f;
    }

    void Update()
    {
        float dt = Time.deltaTime;
        clock += dt;
        switch (habit)
        {
            case Habit.Butterfly: Flutter(dt); break;
            case Habit.SkyLantern: Rise(); break;
            case Habit.ShootingStar: Shoot(dt); break;
            case Habit.Dolphin: Leap(); break;
            case Habit.Formation: Cross(); break;
        }
    }

    void Beat(float speed, float low, float high)
    {
        float a = Mathf.Lerp(low, high, 0.5f + 0.5f * Mathf.Sin(clock * speed + phase * 6f));
        for (int i = 0; i < wings.Length; i++) wings[i].localRotation = Quaternion.Euler(0, 0, i % 2 == 0 ? -a : a);
    }

    void Flutter(float dt)
    {
        if ((goal - transform.position).sqrMagnitude < 0.3f || clock > rest)
        {
            rest = clock + Random.Range(1f, 3f);
            goal = home + new Vector3(Random.Range(-range, range), Random.Range(0.1f, 1.7f), Random.Range(-range, range));
        }
        velocity += ((goal - transform.position).normalized * 5f + Random.insideUnitSphere * 14f + Vector3.up * (Mathf.Sin(clock * 11f) * 5f)) * dt;
        velocity = Vector3.ClampMagnitude(velocity, 1.7f * pace);
        transform.position += velocity * dt;
        var flat = new Vector3(velocity.x, 0, velocity.z);
        if (flat.sqrMagnitude > 0.05f) transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(flat), 1 - Mathf.Exp(-5f * dt));
        Beat(24f, -20f, 72f);
    }

    /// <summary>Climbs slowly into the sky, swaying, and starts over near the ground behind the hills.</summary>
    void Rise()
    {
        float t = Mathf.Repeat(clock * pace * 0.012f + phase, 1f), ease = Mathf.Min(1f, Mathf.Min(t, 1 - t) * 14f);
        transform.position = home + new Vector3(Mathf.Sin(clock * 0.21f + phase * 20f) * 2.4f + t * 9f, t * range, Mathf.Cos(clock * 0.17f + phase * 9f) * 2f);
        transform.rotation = Quaternion.Euler(Mathf.Sin(clock * 0.8f + phase * 5f) * 5f, clock * 7f, Mathf.Cos(clock * 0.7f) * 5f);
        transform.localScale = Vector3.one * ease;
    }

    void Shoot(float dt)
    {
        rest -= dt;
        if (rest > 0) return;
        if (rest > -0.02f || velocity == Vector3.zero)
        {
            if (trail) { trail.emitting = false; trail.Clear(); }
            transform.position = home + new Vector3(Random.Range(-range, range), Random.Range(-18f, 18f), 0);
            velocity = new Vector3(Random.Range(0.6f, 1f) * (Random.value < 0.5f ? -1 : 1), Random.Range(-0.55f, -0.25f), 0).normalized * (150f * pace);
            if (trail) { trail.Clear(); trail.emitting = true; }
        }
        transform.position += velocity * dt;
        if (rest < -1.1f) { rest = Random.Range(4f, 13f); velocity = Vector3.zero; if (trail) trail.emitting = false; }
    }

    void Leap()
    {
        float round = 7f / pace, t = Mathf.Repeat(clock, round) / 1.7f;
        bool jumping = t < 1f;
        if (jumping != shown) // only when it changes; looking the parts up in every frame left litter behind
        {
            shown = jumping;
            parts ??= GetComponentsInChildren<Renderer>();
            foreach (var r in parts) r.enabled = jumping;
        }
        if (!jumping) return;
        float side = Mathf.Floor(clock / round) % 2 == 0 ? 1 : -1, height = 4 * t * (1 - t) * range;
        transform.position = home + new Vector3((t - 0.5f) * side * range * 2.6f, height - 1.4f, 0);
        float pitch = Mathf.Atan2(4 * (1 - 2 * t) * range, range * 2.6f) * Mathf.Rad2Deg;
        transform.rotation = Quaternion.Euler(0, side > 0 ? 90 : -90, 0) * Quaternion.Euler(-pitch, 0, 0);
    }

    /// <summary>A skein of birds crossing the sky far behind the fort.</summary>
    void Cross()
    {
        float t = Mathf.Repeat(clock * pace * 0.02f + phase, 1f);
        transform.position = home + new Vector3((t - 0.5f) * range * 2f, Mathf.Sin(clock * 0.3f) * 2.5f, 0);
        for (int i = 0; i < wings.Length; i++)
        {
            float a = Mathf.Sin(clock * 6.5f - i / 2 * 0.7f) * 32f + 8f;
            wings[i].localRotation = Quaternion.Euler(0, 0, i % 2 == 0 ? -a : a);
        }
    }
}
