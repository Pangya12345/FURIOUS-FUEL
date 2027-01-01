// Turns the player's bare hand into the slingshot, inside the web page. Same rules as tracker/tracker.py:
//   aim    move the open hand; the palm is the pointer
//   lock   make a fist: the target stays where it is
//   power  keep the fist and pull it back: the further from the screen, the harder the shot
//   fire   open the hand (with next to no power this only unlocks the target)
// The line of movement is red until the pull is strong enough to reach the target, then green.
// The camera picture is only looked at here, in the player's own browser.
"use strict";
(() => {
  const KNUCKLES = [5, 9, 13, 17], TIPS = [8, 12, 16, 20], MIDDLE_KNUCKLE = 9;
  const FIST = 1.28, OPEN = 1.5; // see openness(); in between, the hand keeps its last state
  const LOST_GRACE = 0.4, LOCKED_GRACE = 1.2; // seconds the hand may be missing; longer once the target is locked
  const READY_PULL = 0.62;  // the gold mark on the game's power gauge: from here on the bird reaches the target
  const PHONE = !!window.matchMedia && window.matchMedia("(pointer: coarse)").matches;
  // Full power when the fist has come this much further from the camera than where the target was locked: 0.45 means from
  // 60 cm to 87 cm, or from 30 cm to 43.5 cm. A share of the distance, not metres, so every lens gives the same feel: the wide
  // camera of a phone or an iPad made the hand look further away than it is, and full power came after a much shorter pull.
  const FULL_PULL = 0.45;
  const MIN_PULL = 0.15;    // less than this is not a shot: opening the hand then only unlocks the target
  const BEFORE_FIST = 0.22; // seconds closing or opening the hand takes, which also moves it: look back that far
  const AHEAD = 0.045;      // seconds the aim runs ahead, to make up for the time a picture takes
  const TRAIL = 0.9;        // seconds the line of movement stays visible
  const VIEW_WIDTH = 448;
  const BONES = [[0, 1], [1, 2], [2, 3], [3, 4], [0, 5], [5, 6], [6, 7], [7, 8], [5, 9], [9, 10], [10, 11], [11, 12],
    [9, 13], [13, 14], [14, 15], [15, 16], [13, 17], [17, 18], [18, 19], [19, 20], [0, 17]];

  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));
  const gap = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1], (a[2] || 0) - (b[2] || 0));
  const flat = (p, aspect) => [p[0] * aspect, p[1]];

  /** One Euro filter: heavy smoothing when still, little lag when moving (Casiez et al., 2012). */
  class OneEuro {
    constructor(cutoff, beta) { this.cutoff = cutoff; this.beta = beta; this.reset(); }
    reset() { this.x = null; this.dx = 0; }
    next(value, dt) {
      const alpha = (cutoff) => 1 / (1 + 1 / (2 * Math.PI * cutoff * dt));
      if (this.x === null) return (this.x = value);
      this.dx += alpha(2) * ((value - this.x) / dt - this.dx);
      this.x += alpha(this.cutoff + this.beta * Math.abs(this.dx)) * (value - this.x);
      return this.x;
    }
  }

  /** Open hand or fist, with hysteresis. A change must last two pictures, which rejects single-picture glitches. */
  class Grip {
    constructor() { this.closed = false; this.pending = 0; }
    update(open) {
      this.pending = (this.closed ? open > OPEN : open < FIST) ? this.pending + 1 : 0;
      if (this.pending >= 2) { this.closed = !this.closed; this.pending = 0; }
      return this.closed;
    }
  }

  /** Palm length in picture heights; the wider of two spans, so a hand pointing at the camera does not shrink. */
  const palmSize = (hand, aspect) => {
    const p = (i) => flat(hand[i], aspect);
    return Math.max(gap(p(0), p(MIDDLE_KNUCKLE)), gap(p(KNUCKLES[0]), p(KNUCKLES[3])) * 1.25, 0.02);
  };

  /** How large the hand appears for its real size: falls as it moves away from the camera, however it is turned. */
  const closeness = (hand, world, aspect) => {
    let seen = 0, real = 0;
    for (const [a, b] of BONES) {
      seen += gap(flat(hand[a], aspect), flat(hand[b], aspect));
      real += Math.hypot(world[a][0] - world[b][0], world[a][1] - world[b][1]);
    }
    return Math.max(seen / Math.max(real, 1e-4), 1e-4);
  };

  /** Metres from the camera, for the usual webcam lens. */
  const distance = (near) => 0.96 / near; // the lite hand model sees hands 6.6 % larger than the full one did

  /** How far the two straightest fingers reach, in palm lengths: about 1.9 for an open hand, 1 for a fist. */
  const openness = (world) => {
    const reach = KNUCKLES.map((k, i) => gap(world[0], world[TIPS[i]]) / Math.max(gap(world[0], world[k]), 1e-4)).sort((a, b) => b - a);
    return (reach[0] + reach[1]) / 2;
  };

  /** The middle of the palm: hardly moves when the fingers do. */
  const palmOf = (hand) => [0, 1].map((i) => (hand[0][i] + hand[KNUCKLES[0]][i] + hand[KNUCKLES[1]][i] + hand[KNUCKLES[3]][i]) / 4);

  class Sling {
    constructor() {
      this.middle = null;   // the palm position that means "aim at the middle of the fort"
      this.reach = null;    // how far the palm travels from there to the edge of the aiming area
      this.lastSeen = -99;
      this.steadySince = null;
      this.aimX = new OneEuro(2, 3.5); // the smaller aiming area magnifies the hand's tremble, so still hands stay still
      this.aimY = new OneEuro(2, 3.5);
      this.far = new OneEuro(2, 6);
      this.out = { aim_x: 0, aim_y: 0, pull_strength: 0, is_pinched: false, tracked: false, style: "", ready: false, hint: "" };
      this.forget();
    }

    forget() {
      this.grip = new Grip();
      this.palm = null;      // where the palm is in the picture
      this.lastWrist = null;
      this.recent = [];      // recent [time, aim x, aim y, metres from the screen, power]
      this.unlock();
      this.aimX.reset(); this.aimY.reset(); this.far.reset();
    }

    /** Back to aiming. The game asks for this too, when a fist was meant for something else. */
    unlock() {
      this.locked = false;
      this.from = null;      // metres from the screen when the target was locked
      this.lockedAt = null;  // where the palm was in the picture
    }

    /** hands: { image, world }, mirrored, x and y from 0 to 1. */
    update(hands, aspect, now, dt) {
      const o = this.out, i = this.pick(hands.image, aspect);
      if (i >= 0) {
        this.follow(hands.image[i], hands.world[i], aspect, now, dt);
        this.lastSeen = now;
        if (this.steadySince === null) this.steadySince = now;
        if (!this.middle && !this.locked && now - this.steadySince > 1) this.recenter();
      }
      o.tracked = now - this.lastSeen < (this.locked ? LOCKED_GRACE : LOST_GRACE);
      if (!o.tracked) { this.forget(); this.steadySince = null; } // the game treats this as "cancel", so losing the hand never fires the bird
      o.is_pinched = this.locked;
      o.style = o.tracked ? "palm" : "";
      this.judge();
      return o;
    }

    /** The hand from the previous picture; at first the one held highest. */
    pick(image, aspect) {
      let best = -1, least = Infinity;
      image.forEach((h, i) => { const d = this.lastWrist ? gap(flat(h[0], aspect), this.lastWrist) : h[0][1]; if (d < least) { least = d; best = i; } });
      return best;
    }

    follow(hand, world, aspect, now, dt) {
      const o = this.out, open = openness(world), was = this.grip.closed, closed = this.grip.update(open);
      const metres = this.far.next(distance(closeness(hand, world, aspect)), dt);
      this.lastWrist = flat(hand[0], aspect);
      this.palm = palmOf(hand);
      const before = this.recent.filter((r) => r[0] <= now - BEFORE_FIST).pop() || this.recent[0];

      if (closed && !was && !this.locked) { // the fist: the target stays where the open hand last pointed
        this.locked = true;
        this.lockedAt = this.palm;
        this.from = before ? before[3] : metres;
        if (before) { o.aim_x = before[1]; o.aim_y = before[2]; }
        o.pull_strength = 0;
        this.recent = [];
        return;
      }
      if (!closed && was && this.locked) { // the hand opens: the packet that fires carries the power from before it began to open
        o.pull_strength = before ? before[4] : o.pull_strength;
        if (o.pull_strength < MIN_PULL) o.pull_strength = 0;
        this.unlock();
        this.recent = [];
        return;
      }
      if (this.locked) {
        if (open < (FIST + OPEN) / 2) o.pull_strength = this.power(metres / this.from - 1); // half open: about to fire, so leave the power alone
      } else if (!closed) {
        this.setAim(this.palm, palmSize(hand, aspect), aspect, dt);
        o.pull_strength = 0;
      }
      this.recent.push([now, o.aim_x, o.aim_y, metres, o.pull_strength]);
      if (this.recent.length > 40) this.recent.shift();
    }

    power(further) { return clamp((further / FULL_PULL - 0.05) / 0.95, 0, 1); }

    /** Is this the right position to shoot? Says so, or names the next step. */
    judge() {
      const o = this.out;
      o.ready = o.tracked && this.locked && o.pull_strength >= (o.ready ? READY_PULL - 0.03 : READY_PULL); // no flicker at the edge
      const inside = this.palm && this.reach && this.center().every((c, i) => Math.abs(this.palm[i] - c) < this.reach[i] * 1.3);
      o.hint = !o.tracked ? "" : this.locked
        ? o.ready ? "READY! OPEN YOUR HAND TO FIRE" : "PULL YOUR FIST BACK"
        : this.grip.closed ? "OPEN YOUR HAND TO AIM" : inside ? "MAKE A FIST TO LOCK" : "MOVE INTO THE FRAME";
    }

    /** The whole aiming area must lie inside the picture, whatever the player chose as the middle. */
    center() {
      const c = this.middle || [0.5, 0.5];
      return [0, 1].map((i) => clamp(c[i], this.reach[i] + 0.03, 0.97 - this.reach[i]));
    }

    setAim(at, palm, aspect, dt) {
      // From the middle to the edge of the aim is 0.8 palm lengths (at most 18 % of the picture): the whole fort is within a
      // hand's width or so of movement, on every device, as the palm's size in the picture follows its distance and the lens.
      const height = clamp(palm * 0.8, 0.09, 0.18), wanted = [height / aspect * 1.25, height];
      this.reach = this.reach ? this.reach.map((r, i) => r + 0.05 * (wanted[i] - r)) : wanted;
      const c = this.center();
      this.out.aim_x = this.lead(this.aimX, (at[0] - c[0]) / this.reach[0], dt);
      this.out.aim_y = this.lead(this.aimY, -(at[1] - c[1]) / this.reach[1], dt);
    }

    lead(filter, value, dt) {
      const x = filter.next(value, dt), speed = Math.abs(filter.dx);
      return clamp(x + (speed > 0.5 ? filter.dx * AHEAD * Math.min(1, speed - 0.5) : 0), -1, 1);
    }

    recenter() { if (this.palm) this.middle = this.palm.slice(); }
  }

  // ------------------------------------------------------------------ camera and models

  const folder = new URL("./", document.currentScript.src).href;
  const video = document.createElement("video");
  video.muted = video.playsInline = video.autoplay = true;
  video.setAttribute("playsinline", ""); // Safari on a phone only plays what is part of the page
  Object.assign(video.style, { position: "fixed", width: "2px", height: "2px", opacity: "0.01", pointerEvents: "none", left: "0", top: "0", zIndex: "-1" });
  if (document.body) document.body.appendChild(video);
  const shot = document.createElement("canvas"), ink = shot.getContext("2d", { willReadFrequently: true }); // kept in ordinary memory: going through the graphics chip made the whole game wait

  // Runs in a worker. Where the processor has room, two take turns with the pictures, which doubles the rate.
  const eyes = { hands: {}, again: {} };
  const roomy = !PHONE && (navigator.hardwareConcurrency || 4) >= 8; // a phone would only get hot
  let broken = false, running = false, turn = 0, opening = false, stream = null, camera = 0, tried = false;
  let sling = new Sling(), inbox = [], fps = 0, last = 0, lastCheck = 0, light = 0.5, stamp = 1, retryAt = 0;
  let picture = false, fresh = false, shown = -1, handed = -1, view = null;
  let hands = { image: [], world: [] }, handsAt = 0, trail = [];

  const push = (packet) => { inbox.push(JSON.stringify(packet)); if (inbox.length > 120) inbox.shift(); };
  const tell = (status) => push({ tracked: false, status });

  /** The worker's own file, run in a hidden frame of the page, for browsers whose workers cannot draw (Safari before 17, which has
   * no OffscreenCanvas there). It costs the game some frame rate, so it is only the second choice. Answers like a Worker. */
  function inline() {
    const frame = document.createElement("iframe"), queue = [];
    let inside = null;
    Object.assign(frame.style, { position: "fixed", width: "1px", height: "1px", border: "0", opacity: "0", pointerEvents: "none", left: "0", top: "0" });
    const self = {
      onmessage: null, onerror: null,
      postMessage(data) { if (inside) setTimeout(() => inside.onmessage({ data })); else queue.push(data); },
      terminate() { inside = null; frame.remove(); },
    };
    frame.onload = () => {
      const w = frame.contentWindow, d = w.document;
      w.HANDS_FOLDER = folder;
      w.postMessage = (data) => setTimeout(() => { if (self.onmessage) self.onmessage({ data }); });
      // As in a worker: each file runs at once, in the frame's own global scope.
      w.importScripts = (...names) => names.forEach((name) => {
        const get = new XMLHttpRequest();
        get.open("GET", new URL(String(name), folder).href, false);
        get.send();
        if (get.status !== 200) throw new Error("Could not load " + name);
        const script = d.createElement("script");
        script.text = get.responseText + "\n//# sourceURL=" + name;
        d.head.appendChild(script);
      });
      try { w.importScripts("worker.js"); } catch (error) { if (self.onerror) self.onerror(error); return; }
      inside = w;
      queue.splice(0).forEach((data) => self.postMessage(data));
    };
    frame.srcdoc = "<!DOCTYPE html><html><head></head><body></body></html>";
    document.body.appendChild(frame);
    return self;
  }

  function wake(kind, here = false) {
    const eye = eyes[kind];
    if (eye.worker) return;
    eye.ready = eye.busy = false;
    eye.seen = -1;
    eye.here = here;
    const lost = () => { // the files did not load, or this browser cannot run them
      if (eye.worker) eye.worker.terminate();
      eye.worker = null;
      eye.ready = eye.busy = false;
      if (kind !== "hands") return;
      if (!here) wake(kind, true); // try again in the page itself
      else broken = true; // touch and the mouse still work
    };
    try { eye.worker = here ? inline() : new Worker(folder + "worker.js"); }
    catch (error) { eye.worker = null; lost(); return; }
    eye.worker.onmessage = ({ data }) => {
      if (data.ready) { eye.ready = true; if (kind === "hands" && roomy && !here) wake("again"); return; }
      if (data.failed) { lost(); return; }
      eye.busy = false;
      eye.cost = data.cost;
      if (running && stream) digest(data);
    };
    eye.worker.onerror = lost;
    eye.worker.postMessage({ load: true, gpu: here });
  }

  /** Nobody touches the screen while playing with the hand, and a phone would switch it off. */
  let awake = null;
  async function stayAwake() {
    try { if (running && navigator.wakeLock && document.visibilityState === "visible") awake = await navigator.wakeLock.request("screen"); } catch (error) { /* the battery is low */ }
  }
  if (document.addEventListener) document.addEventListener("visibilitychange", () => {
    if (!running || document.visibilityState !== "visible") return;
    stayAwake();
    if (video.srcObject && video.paused) video.play().catch(() => {}); // phones stop the camera when another app comes to the front
  });

  /** Gives the newest camera picture to a worker that has nothing to do. */
  function look(eye, now) {
    if (!eye.ready || eye.busy || video.currentTime === eye.seen) return false;
    if (eye.here && now - (eye.sentAt || 0) < 1 / 15) return false; // in the page itself, fewer pictures leave the game its frame rate
    eye.sentAt = now;
    eye.busy = true;
    eye.seen = video.currentTime;
    const send = (frame) => {
      if (!eye.worker) { frame.close(); return; }
      eye.worker.postMessage({ frame, upturn, view: VIEW_WIDTH, taken: now, stamp: (stamp = Math.max(stamp + 1, Math.round(now * 1000))) }, [frame]);
    };
    const skip = () => { eye.busy = false; };
    try { // a video frame can be read without the graphics card; other browsers get a small copy
      if (window.VideoFrame) send(new VideoFrame(video, { timestamp: Math.round(now * 1e6) }));
      else createImageBitmap(video, { resizeWidth: 640, resizeHeight: Math.round(640 * video.videoHeight / video.videoWidth) }).then(send, skip);
    } catch (error) { skip(); }
    return true;
  }

  async function open() {
    const mine = ++turn;
    close();
    opening = true;
    try {
      // 60 pictures a second: each one waits half as long before it is looked at. The workers take only the newest picture,
      // so a phone that cannot keep up skips pictures instead of falling behind; a camera that cannot do 60 gives what it can.
      const wish = { width: { ideal: 640 }, height: { ideal: 360 }, frameRate: { ideal: 60 } };
      const cameras = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === "videoinput" && d.deviceId);
      if (camera && cameras.length) wish.deviceId = { ideal: cameras[camera % cameras.length].deviceId };
      else wish.facingMode = { ideal: "user" }; // a phone: the one that looks at the player
      const got = await navigator.mediaDevices.getUserMedia({ video: wish, audio: false });
      if (mine !== turn || !running) { got.getTracks().forEach((t) => t.stop()); return; }
      stream = got;
      video.srcObject = got;
      got.getVideoTracks()[0].onended = () => { if (stream === got) close(); }; // unplugged
      await video.play();
    } catch (error) {
      if (mine === turn) console.warn("No camera:", error.name || error); // refused, missing, in use, or a page without https
    }
    if (mine === turn) opening = false;
  }

  function close() {
    upturn = false; // another camera may be the right way up
    upsideDown = 0;
    if (stream) stream.getTracks().forEach((t) => t.stop());
    stream = null;
    video.srcObject = null;
    picture = false;
    view = null;
    hands = { image: [], world: [] };
    trail = [];
  }

  /** After a refusal only a fresh permission helps, so ask again only if the browser would not nag. */
  async function listen() {
    try {
      const state = navigator.permissions && (await navigator.permissions.query({ name: "camera" })).state;
      if (state === "denied" || state === "prompt" && tried) return;
    } catch (error) { if (tried) return; }
    tried = true;
    if (running && !stream && !opening) open();
  }

  function beat() {
    if (!running) return;
    requestAnimationFrame(beat);
    const now = performance.now() / 1000;
    if (now - lastCheck > 0.25) {
      lastCheck = now;
      if (broken) tell("no_model");
      else if (opening || stream && !eyes.hands.ready) tell("starting");
      else if (!stream) {
        tell("no_camera");
        if (now > retryAt) { retryAt = now + 4; listen(); }
      }
    }
    if (!stream || video.readyState < 2) return;
    if (video.currentTime !== handed && (look(eyes.hands, now) || look(eyes.again, now))) handed = video.currentTime;
    if (view) { draw(now); view = null; }
    else if (now - handsAt > 0.5 && video.currentTime !== shown) { shown = video.currentTime; draw(now); } // the tracking is still starting
  }

  /** Whatever the camera, the phone or the browser does, a hand held up has its wrist below its knuckles. Seen upside down for
   * about a second, the picture is turned over from then on, and turned back the same way. */
  let upturn = false, upsideDown = 0;
  function turnOver(hand) {
    if (!hand || sling.locked) return; // pulling back, the hand points at the camera and its shape says little
    const up = hand[0][1] - hand[9][1], across = Math.abs(hand[0][0] - hand[9][0]); // wrist to the middle knuckle; y grows downwards
    const knuckles = Math.hypot(hand[5][0] - hand[17][0], hand[5][1] - hand[17][1]);
    if (up < 0 && -up > 1.5 * across && -up > 0.7 * knuckles) upsideDown++; // a hand seen flat, not one pointing at the camera
    else if (up > 0) upsideDown = Math.max(0, upsideDown - 3);
    if (upsideDown < 25) return;
    upturn = !upturn;
    upsideDown = 0;
    trail = [];
    sling.unlock();
  }

  function digest(data) {
    if (data.taken <= last) return; // overtaken by the other worker
    const dt = clamp(data.taken - last, 0.001, 0.2);
    last = data.taken;
    fps += 0.1 * (1 / dt - fps);
    light = data.level;
    view = data.view;
    hands = { image: data.image, world: data.world };
    handsAt = data.taken;
    if (data.upturn === upturn) turnOver(data.image[0]);
    const out = sling.update(hands, data.aspect, data.taken, dt);
    push(Object.assign({}, out, { status: light < 0.025 ? "dark" : "ok", fps: Math.round(fps) }));
    if (out.tracked && sling.palm) trail.push([data.taken, sling.palm[0], sling.palm[1]]);
  }

  // ------------------------------------------------------------------ the picture in the game's camera panel

  const WRONG = "#FF3B3B", RIGHT = "#35F26B", FREE = "#FFFFFF"; // the line: red until the player is in the right position to shoot. The target: white, green once locked

  function draw(now) {
    const w = VIEW_WIDTH, h = view ? view.h : Math.max(2, Math.round(VIEW_WIDTH * video.videoHeight / video.videoWidth / 2) * 2);
    if (shot.width !== w || shot.height !== h) { shot.width = w; shot.height = h; }
    if (view) ink.putImageData(new ImageData(view.pixels, view.w, view.h), 0, 0); // the very picture the hand was found in
    else {
      ink.setTransform(-1, 0, 0, 1, w, 0);
      ink.drawImage(video, 0, 0, w, h);
      ink.setTransform(1, 0, 0, 1, 0, 0);
    }
    ink.lineCap = ink.lineJoin = "round";
    picture = fresh = true;

    const out = sling.out, px = (p) => [p[0] * w, p[1] * h];
    if (now - handsAt < 0.4) for (const hand of hands.image) drawHand(hand, w, h);
    const color = out.ready ? RIGHT : WRONG, target = sling.locked ? RIGHT : FREE;
    drawTrail(now, w, h, color);
    if (!out.tracked || !sling.reach || !sling.palm) return;
    const at = px(sling.palm);
    if (sling.locked) { // how far the hand has come since the lock
      const start = px(sling.lockedAt);
      ink.setLineDash([5, 6]);
      line([start, at], 2.5, RIGHT, 0.9);
      ink.setLineDash([]);
      ring(start, 9, RIGHT, 3);
      dot(start, 3, RIGHT);
      meter(at, out.pull_strength, color);
      return;
    }
    const c = sling.center();
    corners((c[0] - sling.reach[0]) * w, (c[1] - sling.reach[1]) * h, sling.reach[0] * 2 * w, sling.reach[1] * 2 * h, target);
    ring(at, 12, target, 3);
    dot(at, 3, target);
  }

  function drawHand(hand, w, h) {
    ink.beginPath();
    for (const [a, b] of BONES) { ink.moveTo(hand[a][0] * w, hand[a][1] * h); ink.lineTo(hand[b][0] * w, hand[b][1] * h); }
    ink.lineWidth = 2;
    ink.strokeStyle = "#5AE66EDD";
    ink.stroke();
    ink.fillStyle = "#FFFFFF";
    ink.beginPath();
    for (const p of hand) { const x = p[0] * w, y = p[1] * h; ink.moveTo(x + 2, y); ink.arc(x, y, 2, 0, 7); }
    ink.fill();
  }

  /** The line of movement: a glowing ribbon that thins out and fades with age. */
  function drawTrail(now, w, h, color) {
    while (trail.length && now - trail[0][0] > TRAIL) trail.shift();
    ink.strokeStyle = color;
    for (const [wide, strength] of [[11, 0.22], [4, 0.95]])
      for (let i = 1; i < trail.length; i++) {
        const a = trail[i - 1], b = trail[i];
        if (b[0] - a[0] > 0.25 || Math.hypot(b[1] - a[1], b[2] - a[2]) > 0.3) continue; // another hand, or it was lost in between
        const young = clamp(1 - (now - b[0]) / TRAIL, 0, 1);
        ink.globalAlpha = strength * young;
        ink.lineWidth = 1 + wide * young;
        ink.beginPath();
        ink.moveTo(a[1] * w, a[2] * h);
        ink.lineTo(b[1] * w, b[2] * h);
        ink.stroke();
      }
    ink.globalAlpha = 1;
  }

  function line(points, width, color, alpha) {
    ink.globalAlpha = alpha;
    ink.lineWidth = width;
    ink.strokeStyle = color;
    ink.beginPath();
    points.forEach((p, i) => i ? ink.lineTo(p[0], p[1]) : ink.moveTo(p[0], p[1]));
    ink.stroke();
    ink.globalAlpha = 1;
  }

  function ring(p, radius, color, width) { ink.lineWidth = width; ink.strokeStyle = color; ink.beginPath(); ink.arc(p[0], p[1], radius, 0, 7); ink.stroke(); }
  function dot(p, radius, color) { ink.fillStyle = color; ink.beginPath(); ink.arc(p[0], p[1], radius, 0, 7); ink.fill(); }

  function meter(p, power, color) {
    ring(p, 17, "#0008", 7);
    ink.lineWidth = 5;
    ink.strokeStyle = color;
    ink.beginPath();
    ink.arc(p[0], p[1], 17, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * Math.max(power, 0.01));
    ink.stroke();
  }

  function corners(x, y, w, h, color) {
    for (const [cx, cy, sx, sy] of [[x, y, 14, 14], [x + w, y, -14, 14], [x, y + h, 14, -14], [x + w, y + h, -14, -14]])
      line([[cx + sx, cy], [cx, cy], [cx, cy + sy]], 2.5, color, 0.9);
  }

  window.FuriousHands = {
    start() {
      if (running) return;
      running = true;
      tried = broken = false;
      light = 0.5;
      inbox = [];
      sling = new Sling();
      stayAwake();
      wake("hands");
      open();
      requestAnimationFrame(beat);
    },
    stop() { running = opening = false; turn++; close(); inbox = []; if (awake) awake.release().catch(() => {}); awake = null; },
    next() { camera++; tried = false; if (running) open(); },
    center() { sling.recenter(); },
    unlock() { sling.unlock(); },
    read() { return inbox.shift() || ""; },
    /** The panel's picture; with onlyNew only if it changed. */
    view(onlyNew) {
      if (!picture || onlyNew && !fresh) return null;
      if (onlyNew) fresh = false;
      return shot;
    },
    test: { Sling, eyes },
  };
})();
