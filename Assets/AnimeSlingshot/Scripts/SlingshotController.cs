using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

/// <summary>
/// Runs the shot loop, the same for the open hand (webcam), the mouse and a touch screen: aim, lock the target, pull back, fire.
/// Works out the launch angle that hits the target. Whichever of them the player used last is in charge.
/// </summary>
public class SlingshotController : MonoBehaviour
{
    enum State { Ready, Flying, Ended }

    [Header("Input")]
    [Tooltip("Without tracked hands for this long, control falls back to the mouse.")]
    public float webcamTimeout = 0.5f;
    [Tooltip("After a click the mouse stays in charge this long, even if the camera sees hands.")]
    public float mousePriority = 2f;

    [Header("Slingshot")]
    public Transform aimPivot;
    public Transform leftTip, rightTip, pouch;
    public LineRenderer leftBand, rightBand;
    public Bird[] birdPrefabs;

    [Header("Aiming")]
    [Tooltip("The area the player can aim at: half width, and lowest and highest point above the stage floor.")]
    public float aimHalfWidth = 10f;
    public float aimBottom = 0.2f, aimTop = 11.8f;
    [Tooltip("Distance of that area, just in front of the fort.")]
    public float aimDistance = 30f;
    [Tooltip("Pulls from this strength up reach whatever is under the crosshair; weaker ones fall short.")]
    public float fullReachPull = 0.6f;
    [Tooltip("Degrees the fork leans toward the aim point, which shifts the rubber base.")]
    public float maxLean = 8f;
    public float maxPullDistance = 1.7f;

    [Header("Launch")]
    public float minSpeed = 9f, maxSpeed = 34f;
    [Tooltip("Pulls weaker than this are treated as a cancelled shot.")]
    public float minPull = 0.12f;
    public float resetDelay = 4f;
    public float gravity = 12f;

    readonly List<RaycastResult> under = new List<RaycastResult>();

    State state;
    Bird bird;
    Vector2 targetAim, aim;
    float targetPull, pull, flightTime, lastHands = -99f, lastClick = -99f;
    bool holding;       // the target is locked
    bool mouseHolding;  // by the mouse or a finger on the screen
    bool wasPinched;
    static int selected; // kept when the stage reloads
    int[] stock;

    /// <summary>Birds left of each kind. A full set is handed out when the level starts.</summary>
    int[] Stock => stock ??= System.Array.ConvertAll(birdPrefabs, b => b.Quota(GameModes.Instance.Current.firepower));
    public int BirdsLeft { get { int sum = 0; foreach (int n in Stock) sum += n; return sum; } }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => selected = 0;
    Vector2 pullFrom, lastMouse;
    Vector3 aimTarget, aimDirection = Vector3.forward;

    bool WebcamActive => Time.unscaledTime - lastHands < webcamTimeout && Time.unscaledTime - lastClick > mousePriority;
    /// <summary>Point the crosshair is on.</summary>
    public Vector3 AimTarget => aimTarget;
    /// <summary>Locked and pulled: the next click or fist fires, wherever the pointer is.</summary>
    public bool AboutToFire => holding && targetPull >= minPull;
    float StageFloor => GameModes.Instance.Current.stage.transform.position.y;
    float LaunchSpeed(float p) => Mathf.Lerp(minSpeed, maxSpeed, p);

    void Awake()
    {
        Application.runInBackground = true; // the OpenCV window usually has focus
        Physics.gravity = Vector3.down * gravity;
        Time.timeScale = 1f;
        Time.maximumDeltaTime = 0.1f; // after a hitch the game goes on calmly instead of catching up in one jump
    }

    void Start()
    {
        aimTarget = PointOnFort(aim);
        if (TrackerLink.Instance) TrackerLink.Instance.Unlock(); // a lock from before the level loaded
        RollWind();
        SpawnBird();
    }

    /// <summary>Swaps the bird in the sling, or queues the choice while one is flying.</summary>
    public void SelectBird(int index)
    {
        index = Mathf.Clamp(index, 0, birdPrefabs.Length - 1);
        if (Stock[index] <= 0)
        {
            GameHUD.Instance.Popup(Loc.T("NONE LEFT!"), pouch.position + Vector3.up * 1.5f, 0.5f);
            return;
        }
        selected = index;
        BirdSelector.Instance.Show(selected, birdPrefabs[selected], Stock);
        if (state != State.Ready || !bird) return;
        Destroy(bird.gameObject);
        bird = null;
        AnimeVFX.Instance.Poof(pouch.position, 0.4f);
        SpawnBird();
    }

    // ---------------------------------------------------------------- input

    void ReadWebcam()
    {
        // Every packet is processed, so a quick fist between two frames is never missed.
        while (TrackerLink.Instance && TrackerLink.Instance.TryRead(out TrackerLink.Packet p))
        {
            if (!p.tracked) // hand lost: never fire by accident
            {
                if (holding && !mouseHolding) Unlock();
                wasPinched = false;
                continue;
            }
            lastHands = Time.unscaledTime;
            bool fist = p.is_pinched && !wasPinched;
            wasPinched = p.is_pinched;
            if (fist && Time.unscaledTime - lastClick > 1f) // a fist takes control back from a mouse that lies still
            {
                if (mouseHolding) Unlock(false);
                lastClick = -99f;
            }
            if (mouseHolding || !WebcamActive) continue;

            if (state != State.Ready) // nothing to lock while a bird flies: a fist uses its power
            {
                if (fist && state == State.Flying && bird) bird.TryUsePower();
                if (p.is_pinched) TrackerLink.Instance.Unlock();
                continue;
            }
            if (holding && !p.is_pinched) { Fire(p.pull_strength); continue; }
            targetAim = new Vector2(Mathf.Clamp(p.aim_x, -1, 1), Mathf.Clamp(p.aim_y, -1, 1));
            targetPull = p.is_pinched ? Mathf.Clamp01(p.pull_strength) : 0f;
            if (p.is_pinched && !holding && CanShoot) Lock();
        }
    }

    /// <summary>
    /// Mouse: move to aim, click to lock the target, pull the mouse back for power, click to fire; the right button unlocks.
    /// Touch: tap the target to lock it, drag down for power, let go to fire; tapping elsewhere moves the target.
    /// </summary>
    void ReadMouse(Pointer mouse, bool pressed)
    {
        Vector2 pos = mouse.position.ReadValue();
        if (pressed && state == State.Flying && bird) bird.TryUsePower();

        if (!mouseHolding)
        {
            targetPull = 0f;
            if (state == State.Ready) targetAim = AimUnderCursor(pos);
            if (pressed && CanShoot)
            {
                mouseHolding = true;
                pullFrom = pos;
                Lock();
            }
            return;
        }

        if ((pos - lastMouse).sqrMagnitude > 4f) lastClick = Time.unscaledTime;
        lastMouse = pos;
        float room = Mathf.Clamp(pullFrom.y / Screen.height - 0.05f, 0.15f, 0.32f); // full power always fits below the target
        float drag = Mathf.Clamp01((pullFrom.y - pos.y) / Screen.height / room);
        if (mouse is Touchscreen)
        {
            if (pressed) { pullFrom = pos; drag = 0f; }
            targetPull = mouse.press.isPressed ? drag : 0f;
            if (!mouse.press.wasReleasedThisFrame) return;
            if (drag >= minPull) Fire(drag);
            else if ((pos - pullFrom).magnitude < Screen.height * 0.02f) targetAim = AimUnderCursor(pos);
            return;
        }
        targetPull = drag;
        if (pressed) Fire(drag);
        else if (mouse is Mouse m && m.rightButton.wasPressedThisFrame) Unlock();
    }

    /// <summary>Asks the interface directly: on a phone the answer is needed in the very moment the finger lands.</summary>
    bool OverButton(Vector2 screen)
    {
        if (!EventSystem.current) return false;
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = screen }, under);
        return under.Count > 0;
    }

    Vector2 AimUnderCursor(Vector2 screen)
    {
        Camera cam = Camera.main;
        if (!cam) return targetAim;
        Ray ray = cam.ScreenPointToRay(screen);
        if (ray.direction.z < 0.05f) return targetAim;
        Vector3 p = ray.GetPoint((aimDistance - ray.origin.z) / ray.direction.z);
        return new Vector2(Mathf.Clamp(p.x / aimHalfWidth, -1, 1), Mathf.Clamp(Mathf.InverseLerp(aimBottom, aimTop, p.y - StageFloor) * 2 - 1, -1, 1));
    }

    /// <summary>The fort ignores hits while it settles, so shooting waits for that too.</summary>
    bool CanShoot => state == State.Ready && bird && !AnimeCameraRig.Instance.InIntro && Time.timeSinceLevelLoad > Destructible.SettleTime;

    /// <summary>From here on the target stays where it is.</summary>
    void Lock()
    {
        holding = true;
        GameHUD.Instance.TargetLocked();
    }

    /// <summary>Back to aiming without a shot.</summary>
    void Unlock(bool handsToo = true)
    {
        holding = mouseHolding = false;
        targetPull = 0f;
        if (handsToo && TrackerLink.Instance) TrackerLink.Instance.Unlock();
    }

    /// <summary>Fires at the locked target; with next to no power it only unlocks it.</summary>
    void Fire(float power)
    {
        holding = mouseHolding = false;
        targetPull = 0f;
        power = Mathf.Clamp01(power);
        if (state != State.Ready || !bird || power < minPull) return;
        arriving = 1f;
        aim = targetAim;
        pull = power;
        aimTarget = PointOnFort(aim);
        ApplyPose();
        Launch(power);
    }

    // ---------------------------------------------------------------- loop

    void Update()
    {
        var modes = GameModes.Instance;
        var keys = Keyboard.current;
        if (keys != null && HandleKeys(keys, modes)) return;

        if (modes.MenuOpen || BirdSelector.Instance.GuideOpen)
        {
            while (TrackerLink.Instance && TrackerLink.Instance.TryRead(out TrackerLink.Packet p)) // keeps the camera panel up to date
                if (p.is_pinched) TrackerLink.Instance.Unlock();
            wasPinched = false;
            if (holding) Unlock();
            GameHUD.Instance.SetAim(default, false, false, false, false);
            if (modes.MenuOpen) { targetAim = Vector2.zero; pull = 0f; ApplyPose(); }
            return;
        }

        ReadWebcam();
        var mouse = Pointer.current; // a finger on a touch screen works like the mouse
        bool pressed = mouse != null && mouse.press.wasPressedThisFrame && !OverButton(mouse.position.ReadValue());
        if (pressed) lastClick = Time.unscaledTime;
        if (pressed || holding || wasPinched) AnimeCameraRig.Instance.SkipIntro();
        bool webcam = WebcamActive && !mouseHolding;
        if (!webcam)
        {
            if (holding && !mouseHolding) Unlock(); // the tracker went silent in the middle of a pull
            if (mouse != null) ReadMouse(mouse, pressed);
        }

        if (state != State.Ended && GameHUD.Instance.StageClear && (clearFor += Time.unscaledDeltaTime) > 1.2f) EndStage(); // after the slow motion
        bool ready = state == State.Ready;
        float k = 1 - Mathf.Exp(-(webcam ? 34f : 18f) * Time.unscaledDeltaTime); // the page has smoothed the hand already: only glide between its pictures
        aim = Vector2.Lerp(aim, targetAim, k);
        pull = Mathf.Lerp(pull, ready && holding ? targetPull : 0f, k);
        aimTarget = Vector3.Lerp(aimTarget, PointOnFort(aim), 1 - Mathf.Exp(-26f * Time.unscaledDeltaTime));

        ApplyPose();
        if (!ready && (flightTime += Time.deltaTime) >= resetDelay)
        {
            if (state == State.Ended) { FinishStage(); return; }
            NextTurn();
        }

        GameHUD.Instance.SetPower(pull, holding, webcam);
        GameHUD.Instance.SetAim(aimTarget, state == State.Ready && !AnimeCameraRig.Instance.InIntro, holding, pull >= fullReachPull, webcam);
        GameHUD.Instance.SetPowerPrompt(state == State.Flying && bird && bird.PowerReady ? bird : null);
        if (state == State.Ready) AnimeCameraRig.Instance.SetAim(aim, pull);
    }

    /// <summary>Returns true when the level is about to reload.</summary>
    bool HandleKeys(Keyboard keys, GameModes modes)
    {
        if (keys.escapeKey.wasPressedThisFrame)
        {
            if (BirdSelector.Instance.GuideOpen) BirdSelector.Instance.ToggleGuide();
            else modes.Back();
            return false;
        }
        if (modes.TitleOpen)
        {
            if (keys.enterKey.wasPressedThisFrame || keys.spaceKey.wasPressedThisFrame) modes.ShowLevels();
            return false;
        }
        if (keys.mKey.wasPressedThisFrame) modes.ToggleMenu();
        if (modes.MenuOpen)
        {
            for (int i = 0; i < modes.modes.Length; i++)
                if (keys[Key.Digit1 + i].wasPressedThisFrame) { modes.Play(i); return true; }
            return false;
        }
        if (keys.tKey.wasPressedThisFrame) { modes.Restart(); return true; }
        if (keys.tabKey.wasPressedThisFrame) BirdSelector.Instance.ToggleGuide();
        if (BirdSelector.Instance.GuideOpen) return false;
        if (keys.rKey.wasPressedThisFrame) NewBird();
        if (keys.cKey.wasPressedThisFrame && TrackerLink.Instance) TrackerLink.Instance.Center();
        if (keys.spaceKey.wasPressedThisFrame && state == State.Flying && bird) bird.TryUsePower();
        for (int i = 0; i < birdPrefabs.Length; i++)
            if (keys[Key.Digit1 + i].wasPressedThisFrame) SelectBird(i);
        return false;
    }

    // ---------------------------------------------------------------- aiming

    /// <summary>The spot on the fort under an aim of -1..1, on the surface of whatever stands there.</summary>
    Vector3 PointOnFort(Vector2 a)
    {
        var p = new Vector3(a.x * aimHalfWidth, StageFloor + Mathf.Lerp(aimBottom, aimTop, (a.y + 1) * 0.5f), aimDistance);
        Vector3 eye = AnimeCameraRig.Instance.aimPosition;
        // From the eye, so the crosshair covers the same block on screen that the bird will hit.
        if (Physics.Raycast(eye, p - eye, out RaycastHit hit, 70f) && hit.rigidbody && hit.point.z > aimDistance - 12f) return hit.point;
        return p;
    }

    /// <summary>Launch direction whose flight passes through the target: the flatter of the two ballistic arcs.</summary>
    Vector3 Solve(Vector3 from, Vector3 target, float speed)
    {
        Vector3 d = target - from;
        var flat = new Vector3(d.x, 0, d.z);
        float x = Mathf.Max(flat.magnitude, 0.5f), v2 = speed * speed;
        float y = d.y + 0.5f * gravity * Time.fixedDeltaTime * (x / speed); // the physics step drops a little more than the formula
        float root = v2 * v2 - gravity * (gravity * x * x + 2 * y * v2);
        float slope = root > 0 ? (v2 - Mathf.Sqrt(root)) / (gravity * x) : v2 / (gravity * x);
        float pitch = Mathf.Clamp(Mathf.Atan(slope), -0.35f, 1.05f);
        return (flat / x * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch)).normalized;
    }

    float sinceLaunch = 9f, launchPower, clearFor, arriving = 1f;
    Vector3 arriveFrom;

    void ApplyPose()
    {
        // The base stays planted; leaning and a slight stretch move the fork tips toward the aim point.
        float twang = Mathf.Exp(-5f * sinceLaunch) * Mathf.Sin(sinceLaunch * 42f) * launchPower; // rubber and wood ring after a shot
        aimPivot.rotation = Quaternion.Euler(twang * 5f - pull * 4f, 0, -aim.x * maxLean) * Quaternion.Euler(0, Mathf.Atan2(aimTarget.x, aimTarget.z) * Mathf.Rad2Deg, 0);
        aimPivot.localScale = new Vector3(1, 1 + aim.y * 0.05f, 1);
        sinceLaunch += Time.deltaTime;

        Vector3 center = (leftTip.position + rightTip.position) * 0.5f;
        float speed = LaunchSpeed(Mathf.Max(pull, fullReachPull));
        for (int i = 0; i < 2; i++) aimDirection = Solve(center - aimDirection * (pull * maxPullDistance), aimTarget, speed);
        Vector3 dir = aimDirection;
        Vector3 seat = center - dir * (pull * maxPullDistance);
        if (state == State.Ready && bird)
        {
            Vector3 strain = Random.insideUnitSphere * (Mathf.Max(0, pull - 0.75f) * 0.05f);
            Vector3 at = seat + strain;
            Quaternion turn = Quaternion.LookRotation(dir);
            if (arriving < 1f) // jumping in from the grass
            {
                arriving = Mathf.Min(1f, arriving + Time.deltaTime / 0.45f);
                at = Vector3.Lerp(arriveFrom, at, arriving) + Vector3.up * (Mathf.Sin(arriving * Mathf.PI) * 1.5f);
                turn *= Quaternion.Euler(-360f * arriving, 0, 0);
            }
            bird.transform.SetPositionAndRotation(at, turn);
        }

        if (state != State.Ready) seat += dir * (twang * 0.7f);
        pouch.SetPositionAndRotation(seat - dir * 0.55f, Quaternion.LookRotation(dir));
        Vector3 side = pouch.right * 0.36f;
        DrawBand(leftBand, leftTip.position, seat - side, pouch.position);
        DrawBand(rightBand, rightTip.position, seat + side, pouch.position);
    }

    void DrawBand(LineRenderer band, Vector3 tip, Vector3 side, Vector3 back)
    {
        band.SetPosition(0, tip);
        band.SetPosition(1, side);
        band.SetPosition(2, back);
        band.widthMultiplier = Mathf.Lerp(0.17f, 0.085f, pull); // rubber thins as it stretches
        band.startColor = band.endColor = Color.Lerp(new Color(0.95f, 0.16f, 0.12f), new Color(1f, 0.62f, 0.15f), pull);
    }

    void Launch(float power)
    {
        state = State.Flying;
        flightTime = sinceLaunch = 0f;
        launchPower = power;
        Stock[selected]--;
        BirdSelector.Instance.Show(selected, birdPrefabs[selected], Stock);
        Vector3 dir = aimDirection;
        bird.Launch(dir * LaunchSpeed(power));
        AnimeVFX.Instance.LaunchBurst(bird.transform.position, dir, power);
        AnimeVFX.Instance.Feathers(bird.transform.position, Mathf.RoundToInt(Mathf.Lerp(6, 18, power)), bird.color);
        AnimeCameraRig.Instance.Follow(bird, power);
        GameHUD.Instance.OnLaunch(power);
    }

    /// <summary>Skips the wait and loads a fresh bird (R key or the HUD button).</summary>
    public void NewBird()
    {
        if (state != State.Flying) return;
        Unlock();
        NextTurn();
    }

    void NextTurn()
    {
        bool clear = GameHUD.Instance.StageClear;
        if (state == State.Flying && (clear || GameHUD.Instance.BirdsLeft <= 0))
        {
            if (!clear) GameHUD.Instance.ShowBanner(Loc.T("OUT OF BIRDS!"), new Color(1f, 0.45f, 0.4f));
            EndStage();
            return;
        }
        RollWind();
        SpawnBird();
    }

    /// <summary>Once per turn, so swapping birds cannot be used to fish for calm air.</summary>
    void RollWind()
    {
        float wind = GameModes.Instance.Current.maxWind;
        Bird.Wind = Vector3.right * (Random.Range(0.5f, 1f) * wind * (Random.value < 0.5f ? -1 : 1));
        GameHUD.Instance.SetWind(Bird.Wind.x);
    }

    void EndStage()
    {
        Unlock();
        state = State.Ended;
        flightTime = resetDelay - 2.5f; // hold on the banner before the next stage
        if (!GameHUD.Instance.StageClear) return;
        flightTime = resetDelay - 5f;
        AnimeCameraRig.Instance.Celebrate();
        AnimeVFX.Instance.Fireworks(StageFloor, 4.6f);
        if (WaitingBirds.Instance) WaitingBirds.Instance.Cheer();
    }

    void FinishStage()
    {
        if (GameHUD.Instance.StageClear) GameModes.Instance.Advance();
        else GameModes.Instance.Restart();
    }

    void SpawnBird()
    {
        if (state == State.Flying && bird)
        {
            AnimeVFX.Instance.Poof(bird.transform.position, 0.7f);
            Destroy(bird.gameObject);
            bird = null;
        }
        for (int i = 0; i < Stock.Length && Stock[selected] <= 0; i++) selected = (selected + 1) % Stock.Length; // that kind ran out
        if (!bird) bird = Instantiate(birdPrefabs[selected]);
        if (WaitingBirds.Instance)
        {
            Vector3? from = WaitingBirds.Instance.Take(selected);
            arriving = from.HasValue ? 0f : 1f;
            arriveFrom = from ?? Vector3.zero;
            WaitingBirds.Instance.Show(birdPrefabs, Stock, selected);
        }
        BirdSelector.Instance.Show(selected, birdPrefabs[selected], Stock);
        state = State.Ready;
        pull = 0f;
        ApplyPose();
        AnimeCameraRig.Instance.ReturnToAim();
    }
}
