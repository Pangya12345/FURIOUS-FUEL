"""FURIOUS FUEL webcam tracker: turns your bare hand into the slingshot.

The game starts this by itself. To run it alone (Windows), double-click start_tracker.bat, or:
    python -m venv .venv
    .venv\\Scripts\\python -m pip install -r requirements.txt
    .venv\\Scripts\\python tracker.py

Works with a laptop's built-in camera or a desktop USB webcam. The first camera that delivers a picture is used,
an unplugged camera is picked up again when it returns, and slow computers move to a lighter body model.

How to play:
    aim    move the open hand; the palm is the pointer
    lock   make a fist: the target stays where it is
    power  keep the fist and pull it back: the further from the screen, the harder the shot
    fire   open the hand (with next to no power this only unlocks the target)
The line of movement in the picture is red until the pull is strong enough to reach the target, then green.
The browser version follows the same rules: Assets/WebGLTemplates/FuriousFuel/hands/hands.js.

Everything stays on this computer. UDP on 127.0.0.1 only:
    tracker -> game  {"aim_x": -1..1, "aim_y": -1..1, "pull_strength": 0..1, "is_pinched": bool (locked), "tracked": bool,
                      "status": "ok" | "starting" | "no_camera" | "dark", "style": "palm", "ready": bool, "hint": text, "fps": n}
    game -> tracker  {"hello": 1, "cmd": "" | "camera" | "center" | "unlock"}
    tracker -> game  b"FFCAM1" + JPEG, only to a game that said hello in the last 3 seconds

Keys in the preview window:
    V  switch to the next camera            C  centre the aim on where your hand is now
    Q or Esc  quit
"""
from __future__ import annotations

import argparse
import hashlib
import http.client
import json
import logging
import logging.handlers
import math
import os
import socket
import sys
import tempfile
import time
import urllib.request
from collections import deque
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from threading import Condition, Thread

os.environ.setdefault("OPENCV_LOG_LEVEL", "SILENT")  # searching for cameras is noisy
import cv2
import mediapipe as mp
import numpy as np
from mediapipe.tasks.python import BaseOptions, vision

if getattr(sys, "frozen", False):  # the packed program lives in tracker/app and needs neither Python nor the internet
    HERE = Path(sys.executable).resolve().parent.parent
else:
    HERE = Path(__file__).resolve().parent
MODEL_DIR = HERE / "models"
SETTINGS = HERE / "settings.json"
MODEL_ROOT = "https://storage.googleapis.com/mediapipe-models/"
# Address and accepted SHA-256 checksums. A file that does not match is deleted and never loaded.
MODELS = {
    "pose_landmarker_lite.task": ("pose_landmarker/pose_landmarker_lite/float16/1/pose_landmarker_lite.task",
                                  {"59929e1d1ee95287735ddd833b19cf4ac46d29bc7afddbbf6753c459690d574a"}),
    "pose_landmarker_full.task": ("pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task",
                                  {"5134a3aad27a58b93da0088d431f366da362b44e3ccfbe3462b3827a839011b1",
                                   "4eaa5eb7a98365221087693fcc286334cf0858e2eb6e15b506aa4a7ecdcec4ad"}),
    "hand_landmarker.task": ("hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task",
                             {"fbc2a30080c3c557093b5ddfc334698132eb341044ccee322ccf8bcf3607cde1"}),
}
log = logging.getLogger("tracker")
WINDOW = "Slingshot Tracker"

# Pose landmark indices as (left, right). The input is mirrored, so "left" is the person's right side.
SHOULDER, ELBOW, WRIST = (11, 12), (13, 14), (15, 16)
HAND_BONES = [(0, 1), (1, 2), (2, 3), (3, 4), (0, 5), (5, 6), (6, 7), (7, 8), (5, 9), (9, 10), (10, 11), (11, 12),
              (9, 13), (13, 14), (14, 15), (15, 16), (13, 17), (17, 18), (18, 19), (19, 20), (0, 17)]
KNUCKLES, TIPS, MIDDLE_KNUCKLE = (5, 9, 13, 17), (8, 12, 16, 20), 9

FIST, OPEN = 1.28, 1.5                # see openness(); in between, the hand keeps its last state
LOST_GRACE, LOCKED_GRACE = 0.4, 1.2   # seconds the hand may be missing; longer once the target is locked
READY_PULL = 0.62                     # the gold mark on the game's power gauge: from here on the bird reaches the target
FULL_PULL = 0.45                      # full power this much further from the camera than at the lock (60 cm -> 87 cm): a share, so any lens feels the same
MIN_PULL = 0.15                       # less than this is not a shot: opening the hand then only unlocks the target
BEFORE_FIST = 0.22                    # seconds closing or opening the hand takes, which also moves it: look back that far
AHEAD = 0.045                         # seconds the aim runs ahead, to make up for the time a picture takes
TRAIL = 0.9                           # seconds the line of movement stays visible

PORTS = 4                             # the game listens on the first free port from --port upward
LOCK_PORT = 5070                      # held while running, so two trackers never fight over the camera
VIEW_SIZE = (448, 252)                # picture sent to the game's camera panel
VIEW_MAGIC = b"FFCAM1"

GREEN, RED, WHITE, DARK = (107, 242, 53), (59, 59, 255), (255, 255, 255), (45, 25, 35)


class OneEuro:
    """One Euro filter: heavy smoothing when still, little lag when moving (Casiez et al., 2012)."""

    def __init__(self, min_cutoff: float, beta: float, d_cutoff: float = 2.0):
        self.min_cutoff, self.beta, self.d_cutoff = min_cutoff, beta, d_cutoff
        self.reset()

    def reset(self) -> None:
        self.x = None
        self.dx = 0.0

    @staticmethod
    def _alpha(cutoff: float, dt: float) -> float:
        return 1.0 / (1.0 + 1.0 / (2 * math.pi * cutoff * dt))

    def __call__(self, value: float, dt: float) -> float:
        if self.x is None:
            self.x = value
            return value
        self.dx += self._alpha(self.d_cutoff, dt) * ((value - self.x) / dt - self.dx)
        self.x += self._alpha(self.min_cutoff + self.beta * abs(self.dx), dt) * (value - self.x)
        return self.x


class Grip:
    """Open hand or fist, with hysteresis. A change must last two pictures, which rejects single-picture glitches."""

    def __init__(self):
        self.closed = False
        self._pending = 0

    def update(self, opened: float) -> bool:
        self._pending = self._pending + 1 if (opened > OPEN if self.closed else opened < FIST) else 0
        if self._pending >= 2:
            self.closed = not self.closed
            self._pending = 0
        return self.closed


def clamp(v: float, lo: float, hi: float) -> float:
    return max(lo, min(hi, v))


def points(landmarks) -> np.ndarray:
    return np.array([(p.x, p.y, p.z) for p in landmarks], dtype=float)


def gap(a: np.ndarray, b: np.ndarray) -> float:
    return float(np.linalg.norm(a - b))


def checksum(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def ensure_models() -> dict[str, bytes]:
    """The models come with the game. Only a missing or damaged file is downloaded."""
    try:
        return _read_models()
    except (OSError, http.client.HTTPException) as e:
        raise RuntimeError(f"A hand tracking file is missing and could not be downloaded: {e}") from e


def _read_models() -> dict[str, bytes]:
    MODEL_DIR.mkdir(exist_ok=True)
    loaded = {}
    for name, (address, sums) in MODELS.items():
        path = MODEL_DIR / name
        if path.exists() and checksum(path) not in sums:
            log.warning("%s is damaged; downloading it again.", name)
            path.unlink()
        if not path.exists():
            log.info("Downloading %s ...", name)
            partial = path.with_suffix(".part")
            with urllib.request.urlopen(MODEL_ROOT + address, timeout=30) as reply, open(partial, "wb") as out:
                while chunk := reply.read(1 << 16):
                    out.write(chunk)
            if checksum(partial) not in sums:
                partial.unlink()
                raise RuntimeError(f"{name} did not match its checksum and was thrown away.")
            partial.replace(path)
        loaded[name] = path.read_bytes()  # handed over as data: the library cannot open every folder name
    return loaded


def load_settings() -> dict:
    try:
        data = json.loads(SETTINGS.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def palm_size(hand: np.ndarray, scale: np.ndarray) -> float:
    """Palm length in picture heights. The wider of two spans, so a hand pointing at the camera does not shrink."""
    p = hand[:, :2] * scale
    return max(gap(p[0], p[MIDDLE_KNUCKLE]), gap(p[KNUCKLES[0]], p[KNUCKLES[3]]) * 1.25, 0.02)


def closeness(hand: np.ndarray, world: np.ndarray, scale: np.ndarray) -> float:
    """How large the hand appears for its real size: falls as it moves away from the camera, however it is turned."""
    a, b = np.array(HAND_BONES).T
    seen = np.linalg.norm((hand[a, :2] - hand[b, :2]) * scale, axis=1).sum()
    real = np.linalg.norm(world[a, :2] - world[b, :2], axis=1).sum()
    return max(float(seen / max(real, 1e-4)), 1e-4)


def distance(near: float) -> float:
    """Metres from the camera, for the usual webcam lens."""
    return 0.9 / near


def openness(world: np.ndarray) -> float:
    """How far the two straightest fingers reach, in palm lengths: about 1.9 for an open hand, 1 for a fist."""
    reach = sorted((gap(world[0], world[t]) / max(gap(world[0], world[k]), 1e-4) for k, t in zip(KNUCKLES, TIPS)), reverse=True)
    return (reach[0] + reach[1]) / 2


def palm_of(hand: np.ndarray) -> np.ndarray:
    """The middle of the palm: hardly moves when the fingers do."""
    return (hand[0, :2] + hand[KNUCKLES[0], :2] + hand[KNUCKLES[1], :2] + hand[KNUCKLES[3], :2]) / 4


class Sling:
    """Turns the player's bare hand into the slingshot. Same rules as hands.js in the browser version."""

    def __init__(self):
        self.middle = None    # the palm position that means "aim at the middle of the fort"
        self.reach = None     # how far the palm travels from there to the edge of the aiming area
        self.last_seen = -99.0
        self.steady_since = None
        self.aim_filters = OneEuro(2.0, 3.5), OneEuro(2.0, 3.5)  # the small aiming area magnifies tremble
        self.far_filter = OneEuro(2.0, 6.0)
        self.trail = deque()  # the line of movement: (time, x, y)
        self.out = dict(aim_x=0.0, aim_y=0.0, pull_strength=0.0, is_pinched=False, tracked=False, style="", ready=False, hint="")
        self._forget()

    def _forget(self) -> None:
        self.grip = Grip()
        self.palm = None       # where the palm is in the picture
        self.last_wrist = None
        self.recent = deque(maxlen=40)  # recent (time, aim x, aim y, metres from the screen, power)
        self.unlock()
        for f in (*self.aim_filters, self.far_filter):
            f.reset()

    def unlock(self) -> None:
        """Back to aiming. The game asks for this too, when a fist was meant for something else."""
        self.locked = False
        self.start = None      # metres from the screen when the target was locked
        self.locked_at = None  # where the palm was in the picture

    def update(self, found: HandSet, aspect: float, now: float, dt: float) -> dict:
        o, scale = self.out, np.array([aspect, 1.0])
        if found.image:
            # The hand from the previous picture; at first the one held highest.
            i = min(range(len(found.image)), key=lambda k: found.image[k][0, 1] if self.last_wrist is None else gap(found.image[k][0, :2] * scale, self.last_wrist))
            self._follow(found.image[i], found.world[i], scale, now, dt)
            self.last_seen = now
            if self.steady_since is None:
                self.steady_since = now
            if self.middle is None and not self.locked and now - self.steady_since > 1.0:
                self.recenter()
        o["tracked"] = now - self.last_seen < (LOCKED_GRACE if self.locked else LOST_GRACE)
        if not o["tracked"]:
            self.steady_since = None
            self._forget()  # the game treats this as "cancel", so losing the hand never fires the bird
        o["is_pinched"] = self.locked
        o["style"] = "palm" if o["tracked"] else ""
        self._judge()
        if o["tracked"] and self.palm is not None and found.image:
            self.trail.append((now, *self.palm))
        while self.trail and now - self.trail[0][0] > TRAIL:
            self.trail.popleft()
        return o

    def _follow(self, hand: np.ndarray, world: np.ndarray, scale: np.ndarray, now: float, dt: float) -> None:
        o, opened, was = self.out, openness(world), self.grip.closed
        closed = self.grip.update(opened)
        metres = self.far_filter(distance(closeness(hand, world, scale)), dt)
        self.last_wrist = hand[0, :2] * scale
        self.palm = palm_of(hand)
        earlier = [r for r in self.recent if r[0] <= now - BEFORE_FIST]
        before = earlier[-1] if earlier else self.recent[0] if self.recent else None

        if closed and not was and not self.locked:  # the fist: the target stays where the open hand last pointed
            self.locked, self.locked_at = True, self.palm
            self.start = before[3] if before else metres
            if before:
                o["aim_x"], o["aim_y"] = before[1], before[2]
            o["pull_strength"] = 0.0
            self.recent.clear()
            return
        if was and not closed and self.locked:  # the hand opens: the packet that fires carries the power from before it began to open
            power = before[4] if before else o["pull_strength"]
            o["pull_strength"] = power if power >= MIN_PULL else 0.0
            self.unlock()
            self.recent.clear()
            return
        if self.locked:
            if opened < (FIST + OPEN) / 2:  # half open: about to fire, so leave the power alone
                o["pull_strength"] = self._power(metres / self.start - 1)
        elif not closed:
            self._set_aim(self.palm, palm_size(hand, scale), scale, dt)
            o["pull_strength"] = 0.0
        self.recent.append((now, o["aim_x"], o["aim_y"], metres, o["pull_strength"]))

    @staticmethod
    def _power(further: float) -> float:
        return clamp((further / FULL_PULL - 0.05) / 0.95, 0, 1)

    def _judge(self) -> None:
        """Is this the right position to shoot? Says so, or names the next step."""
        o = self.out
        o["ready"] = o["tracked"] and self.locked and o["pull_strength"] >= READY_PULL - (0.03 if o["ready"] else 0)  # no flicker at the edge
        if not o["tracked"]:
            o["hint"] = ""
        elif self.locked:
            o["hint"] = "READY! OPEN YOUR HAND TO FIRE" if o["ready"] else "PULL YOUR FIST BACK"
        elif self.grip.closed:
            o["hint"] = "OPEN YOUR HAND TO AIM"
        elif self.palm is not None and self.reach is not None and bool(np.all(np.abs(self.palm - self.aim_center()) < self.reach * 1.3)):
            o["hint"] = "MAKE A FIST TO LOCK"
        else:
            o["hint"] = "MOVE INTO THE FRAME"

    def aim_center(self) -> np.ndarray:
        """The whole aiming area must lie inside the picture, whatever the player chose as the middle."""
        return np.clip(np.array([0.5, 0.5]) if self.middle is None else self.middle, self.reach + 0.03, 0.97 - self.reach)

    def _set_aim(self, at: np.ndarray, palm: float, scale: np.ndarray, dt: float) -> None:
        height = clamp(palm * 0.8, 0.09, 0.18)  # middle to edge of the aim: 0.8 palm lengths, a hand's width or so of movement
        reach = np.array([height / scale[0] * 1.25, height])
        self.reach = reach if self.reach is None else self.reach + 0.05 * (reach - self.reach)
        raw = (at - self.aim_center()) / self.reach
        self.out["aim_x"] = self._lead(self.aim_filters[0], float(raw[0]), dt)
        self.out["aim_y"] = self._lead(self.aim_filters[1], float(-raw[1]), dt)

    @staticmethod
    def _lead(f: OneEuro, value: float, dt: float) -> float:
        x, speed = f(value, dt), abs(f.dx)
        return clamp(x + (f.dx * AHEAD * min(1.0, speed - 0.5) if speed > 0.5 else 0.0), -1, 1)

    def recenter(self) -> None:
        if self.palm is not None:
            self.middle = self.palm.copy()


class Camera:
    """Finds, reads and re-finds a webcam on its own thread, and always hands out the newest picture."""

    MAX_INDEX = 5
    RETRY = 3.0  # seconds between searches while no camera is available

    def __init__(self, source: str, size: tuple[int, int], remembered):
        self.source, self.size = source, size
        self.index = remembered if isinstance(remembered, int) and 0 <= remembered < self.MAX_INDEX else 0
        self.frame, self.count, self.status = None, 0, "starting"
        self.finished = False  # a video file has ended
        self.ready = Condition()
        self._skip = self._stop = False
        self._thread = Thread(target=self._run, daemon=True)
        self._thread.start()

    # -- called from the main thread

    def wait(self, seen: int, timeout: float = 0.5):
        with self.ready:
            self.ready.wait_for(lambda: self.count != seen or self.finished, timeout=timeout)
            return self.frame, self.count

    def next(self) -> None:
        self._skip = True

    def stop(self) -> None:
        self._stop = True
        self._thread.join(timeout=3)

    # -- camera thread

    def _run(self) -> None:
        file = self.source != "auto" and not self.source.isdigit()
        while not self._stop:
            cap = None
            try:
                cap = cv2.VideoCapture(self.source) if file else self._find()
                if cap is None:
                    self.status = "no_camera"
                    self._pause(self.RETRY)
                    continue
                self._read(cap, 1 / (cap.get(cv2.CAP_PROP_FPS) or 30) if file else 0.0)
            except Exception:  # a driver fault must not end the game session
                log.exception("Camera error")
                self._pause(self.RETRY)
            finally:
                if cap is not None:
                    cap.release()
            if file:
                with self.ready:
                    self.finished = True
                    self.ready.notify_all()
                return

    def _pause(self, seconds: float) -> None:
        end = time.monotonic() + seconds
        while not self._stop and not self._skip and time.monotonic() < end:
            time.sleep(0.05)

    def _read(self, cap, pace: float) -> None:
        misses = 0
        while not self._stop:
            if self._skip:
                self._skip = False
                self.index = (self.index + 1) % self.MAX_INDEX
                self.status = "starting"
                return
            if pace:
                time.sleep(pace)
            ok, frame = cap.read()
            if ok and frame is not None:
                misses = 0
                with self.ready:
                    self.frame, self.count, self.status = frame, self.count + 1, "ok"
                    self.ready.notify_all()
                continue
            misses += 1
            if pace or misses > 40:
                log.warning("The camera stopped sending pictures; looking for it again.")
                self.status = "starting"
                return
            time.sleep(0.025)

    def _find(self):
        self._skip = False
        if self.source.isdigit():
            return self._open(int(self.source), allow_dark=True)
        order = [(self.index + i) % self.MAX_INDEX for i in range(self.MAX_INDEX)]
        for allow_dark in (False, True):  # a black picture is a covered lens or a dead virtual camera: last resort
            for index in order:
                if self._stop:
                    return None
                cap = self._open(index, allow_dark)
                if cap is not None:
                    self.index = index
                    return cap
        return None

    def _open(self, index: int, allow_dark: bool):
        # Built-in and USB cameras differ in which Windows driver interface they like, so try each.
        backends = [cv2.CAP_DSHOW, cv2.CAP_MSMF] if sys.platform == "win32" else [cv2.CAP_ANY]
        for backend in backends:
            cap = cv2.VideoCapture(index, backend)
            if cap.isOpened():
                cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))  # full frame rate on USB webcams
                cap.set(cv2.CAP_PROP_FRAME_WIDTH, self.size[0])
                cap.set(cv2.CAP_PROP_FRAME_HEIGHT, self.size[1])
                cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)
                for _ in range(15):  # cameras may need a moment
                    ok, frame = cap.read()
                    if ok and frame is not None and (allow_dark or frame.mean() > 3):
                        log.info("Using camera %d (%dx%d)", index, frame.shape[1], frame.shape[0])
                        return cap
                    time.sleep(0.03)
            cap.release()
        return None


class HandSet:
    """Hand landmarks in full-frame coordinates, merged from the full image and zoomed crops."""

    def __init__(self, result=None):
        self.image = [points(h) for h in result.hand_landmarks] if result else []
        self.world = [points(h) for h in result.hand_world_landmarks] if result else []


def brighten(frame: np.ndarray) -> np.ndarray:
    """Lifts dark or backlit pictures; leaves well-lit ones untouched."""
    level = float(np.median(cv2.resize(frame, (64, 36), interpolation=cv2.INTER_AREA).max(axis=2)))
    if level > 95:
        return frame
    gamma = clamp(math.log(130 / 255) / math.log(max(level, 4) / 255), 0.3, 1.0)
    table = (np.linspace(0, 1, 256) ** gamma * 255).astype(np.uint8)
    frame = cv2.LUT(frame, table)
    return cv2.medianBlur(frame, 3) if level < 45 else frame  # dark webcams are noisy


class Vision:
    """Finds the hands. The body is looked for at the same time, only to know where to zoom in when a hand far away was missed."""

    def __init__(self, models: dict[str, bytes], pose: str):
        self.models = models
        self.lite = pose == "lite"
        self.adaptive = pose == "auto"
        self.pose = self._make_pose()
        self.hands = self._make_hands(vision.RunningMode.VIDEO, 2)
        self.zooms = [self._make_hands(vision.RunningMode.IMAGE, 1) for _ in (0, 1)]  # one per wrist, so both can run at once
        self.pool = ThreadPoolExecutor(max_workers=4)
        self.body = None  # last frame's pose
        self.far = 0      # frames in a row in which only the zoomed look found the hands
        self.tick = 0
        self.slow_since = None
        self.started = time.perf_counter()

    def _make_pose(self):
        name = "pose_landmarker_lite.task" if self.lite else "pose_landmarker_full.task"
        return vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(
            base_options=BaseOptions(model_asset_buffer=self.models[name]), running_mode=vision.RunningMode.VIDEO,
            num_poses=1, min_pose_detection_confidence=0.5, min_tracking_confidence=0.5))

    def _make_hands(self, mode, count: int):
        return vision.HandLandmarker.create_from_options(vision.HandLandmarkerOptions(
            base_options=BaseOptions(model_asset_buffer=self.models["hand_landmarker.task"]), running_mode=mode, num_hands=count,
            min_hand_detection_confidence=0.4, min_hand_presence_confidence=0.4, min_tracking_confidence=0.4))

    def process(self, frame: np.ndarray, stamp: int):
        begin = time.perf_counter()
        rgb = cv2.cvtColor(brighten(frame), cv2.COLOR_BGR2RGB)
        image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
        pose_job = self.pool.submit(self.pose.detect_for_video, image, stamp)
        self.tick += 1
        # A player standing far away is only seen by the zoomed look: skip the full search, except for a check now and then.
        zoom_only = self.far > 5 and self.body is not None and self.tick % 12
        hands = HandSet()
        if zoom_only:
            self._look_closer(rgb, self.body, hands)
        else:
            hands = HandSet(self.hands.detect_for_video(image, stamp))
        pose = pose_job.result()
        self.body = points(pose.pose_landmarks[0]) if pose.pose_landmarks else None
        if self.body is None:
            self.far = 0
        elif not zoom_only:
            direct = len(hands.image)
            self._look_closer(rgb, self.body, hands)
            self.far = self.far + 1 if direct == 0 and hands.image else 0
        elif not hands.image:
            self.far = 0
        self._adapt(begin)
        return hands

    def _look_closer(self, rgb: np.ndarray, body: np.ndarray, hands: HandSet) -> None:
        missing = [s for s in (0, 1) if not self._has_hand(rgb, body, hands, s)]
        for found in self.pool.map(lambda s: self._zoom(rgb, body, s), missing):
            hands.image += found.image
            hands.world += found.world

    @staticmethod
    def _forearm(size: np.ndarray, body: np.ndarray, s: int):
        wrist, elbow = body[WRIST[s], :2] * size, body[ELBOW[s], :2] * size
        return wrist, elbow, max(gap(wrist, elbow), gap(body[SHOULDER[0], :2] * size, body[SHOULDER[1], :2] * size) * 0.5, 30)

    def _has_hand(self, rgb, body, hands: HandSet, s: int) -> bool:
        size = np.array([rgb.shape[1], rgb.shape[0]])
        wrist, _, forearm = self._forearm(size, body, s)
        return any(gap(p[0, :2] * size, wrist) < forearm * 0.6 for p in hands.image)

    def _zoom(self, rgb: np.ndarray, body: np.ndarray, s: int) -> HandSet:
        h, w = rgb.shape[:2]
        size = np.array([w, h])
        wrist, elbow, forearm = self._forearm(size, body, s)
        center = wrist + (wrist - elbow) * 0.3  # the hand lies past the wrist
        half = forearm * 0.8
        x0, y0 = np.maximum(center - half, 0).astype(int)
        x1, y1 = np.minimum(center + half, size).astype(int)
        if x1 - x0 < 24 or y1 - y0 < 24:
            return HandSet()  # the hand is outside the picture
        k = 320 / max(x1 - x0, y1 - y0)
        crop = cv2.resize(rgb[y0:y1, x0:x1], None, fx=k, fy=k, interpolation=cv2.INTER_LINEAR)
        found = HandSet(self.zooms[s].detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=np.ascontiguousarray(crop))))
        for p in found.image:
            p[:, 0] = (x0 + p[:, 0] * (x1 - x0)) / w
            p[:, 1] = (y0 + p[:, 1] * (y1 - y0)) / h
        return found

    def _adapt(self, begin: float) -> None:
        """Moves to the lighter pose model after 2 seconds of running below about 18 fps."""
        now = time.perf_counter()
        if not self.adaptive or self.lite or now - self.started < 3:
            return
        self.slow_since = (self.slow_since or now) if now - begin > 1 / 18 else None
        if self.slow_since and now - self.slow_since > 2:
            log.info("Switching to the lite pose model to keep the frame rate up.")
            self.pose.close()
            self.lite = True
            self.pose = self._make_pose()

    def close(self) -> None:
        self.pool.shutdown()
        for model in (self.pose, self.hands, *self.zooms):
            model.close()


def text(img, s: str, pos, scale=0.6, color=WHITE) -> None:
    cv2.putText(img, s, pos, cv2.FONT_HERSHEY_DUPLEX, scale, DARK, 4, cv2.LINE_AA)
    cv2.putText(img, s, pos, cv2.FONT_HERSHEY_DUPLEX, scale, color, 1, cv2.LINE_AA)


def draw_tracking(img, t: Sling, hands: HandSet, now: float) -> None:
    """The hand, the aiming area and the target (white, green once locked), and the line of movement:
    red until the player is in the right position to shoot, then green."""
    h, w = img.shape[:2]
    thin = max(1, round(h / 270))
    color, target = GREEN if t.out["ready"] else RED, GREEN if t.locked else WHITE

    def px(p):
        return int(p[0] * w), int(p[1] * h)

    for p in hands.image:
        for a, b in HAND_BONES:
            cv2.line(img, px(p[a]), px(p[b]), WHITE, thin, cv2.LINE_AA)
    glow, line = img.copy(), list(t.trail)
    for a, b in zip(line, line[1:]):
        if b[0] - a[0] > 0.25 or math.hypot(b[1] - a[1], b[2] - a[2]) > 0.3:
            continue  # another hand, or it was lost in between
        young = clamp(1 - (now - b[0]) / TRAIL, 0, 1)
        cv2.line(glow, px(a[1:]), px(b[1:]), color, 1 + round(11 * thin * young), cv2.LINE_AA)
        cv2.line(img, px(a[1:]), px(b[1:]), color, 1 + round(3 * thin * young), cv2.LINE_AA)
    cv2.addWeighted(glow, 0.3, img, 0.7, 0, dst=img)
    if not t.out["tracked"] or t.reach is None or t.palm is None:
        return

    if t.locked:  # how far the hand has come since the lock, and the power as a ring that closes
        cv2.line(img, px(t.locked_at), px(t.palm), GREEN, thin + 1, cv2.LINE_AA)
        cv2.circle(img, px(t.locked_at), 8 * thin, GREEN, 2 * thin, cv2.LINE_AA)
        cv2.circle(img, px(t.palm), 16 * thin, DARK, 6 * thin, cv2.LINE_AA)
        cv2.ellipse(img, px(t.palm), (16 * thin, 16 * thin), -90, 0, max(3, int(360 * t.out["pull_strength"])), color, 4 * thin, cv2.LINE_AA)
        return
    center, n = t.aim_center(), 13 * thin
    for sx, sy in ((-1, -1), (1, -1), (-1, 1), (1, 1)):
        x, y = px(center + t.reach * (sx, sy))
        cv2.line(img, (x, y), (x - sx * n, y), target, thin + 1, cv2.LINE_AA)
        cv2.line(img, (x, y), (x, y - sy * n), target, thin + 1, cv2.LINE_AA)
    cv2.circle(img, px(t.palm), 11 * thin, target, 2 * thin, cv2.LINE_AA)
    cv2.circle(img, px(t.palm), 2 * thin, target, -1, cv2.LINE_AA)


def draw_labels(img, t: Sling, fps: float) -> None:
    """Text and power meter for the stand-alone preview window."""
    h, w = img.shape[:2]
    o = t.out
    x, top, bottom = w - 50, 70, h - 60
    level = int(bottom - (bottom - top) * o["pull_strength"])
    color = GREEN if o["ready"] else RED
    cv2.rectangle(img, (x - 3, top - 3), (x + 27, bottom + 3), DARK, -1)
    cv2.rectangle(img, (x, level), (x + 24, bottom), color, -1)
    text(img, f"{o['pull_strength'] * 100:.0f}%", (x - 30, bottom + 35), 0.65)
    text(img, o["hint"], (16, 36), 0.8, color)
    text(img, f"aim {o['aim_x']:+.2f} {o['aim_y']:+.2f}   {fps:.0f} fps", (16, 64), 0.5)
    text(img, "C centre   V camera   Q quit", (16, h - 16), 0.5)


class Link:
    """UDP to and from the game, on this computer only."""

    def __init__(self, port: int, exact: bool):
        self.ports = [port] if exact else list(range(port, port + PORTS))
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.setblocking(False)
        self.game, self.game_seen, self.last_view = None, -99.0, 0.0

    def send(self, message: dict) -> None:
        data = json.dumps(message).encode()
        for port in self.ports:
            self._send(data, port)

    def _send(self, data: bytes, port: int) -> None:
        try:
            self.sock.sendto(data, ("127.0.0.1", port))
        except OSError:
            pass  # the game is closed or busy; the next packet may get through

    def commands(self) -> list[str]:
        found = []
        for _ in range(32):
            try:
                data, (_, port) = self.sock.recvfrom(512)
            except BlockingIOError:
                break
            except OSError:
                continue  # Windows reports "nobody listens on that port" here
            try:
                message = json.loads(data)
            except ValueError:
                continue
            if isinstance(message, dict) and message.get("hello") == 1 and port in self.ports:
                self.game, self.game_seen = port, time.monotonic()
                if message.get("cmd"):
                    found.append(str(message["cmd"]))
        return found

    def wants_view(self) -> bool:
        now = time.monotonic()
        if self.game is None or now - self.game_seen > 3 or now - self.last_view < 0.03:
            return False
        self.last_view = now
        return True

    def send_view(self, img: np.ndarray) -> None:
        ok, jpeg = cv2.imencode(".jpg", img, [cv2.IMWRITE_JPEG_QUALITY, 72])
        if ok and len(jpeg) < 60000:
            self._send(VIEW_MAGIC + jpeg.tobytes(), self.game)


def fit(frame: np.ndarray, size: tuple[int, int]) -> np.ndarray:
    """Small copy for the game's panel, keeping the shape of the picture."""
    k = min(size[0] / frame.shape[1], size[1] / frame.shape[0])
    return cv2.resize(frame, (max(1, round(frame.shape[1] * k)), max(1, round(frame.shape[0] * k))), interpolation=cv2.INTER_AREA)


def parse_args():
    p = argparse.ArgumentParser(description="Webcam hand controller for the Unity slingshot game.")
    p.add_argument("--camera", default="auto", help="auto, a camera number such as 1, or a video file")
    p.add_argument("--model", choices=["auto", "lite", "full"], default="auto", help="pose model; auto starts full and drops to lite when slow")
    p.add_argument("--width", type=int, default=960)
    p.add_argument("--height", type=int, default=540)
    p.add_argument("--port", type=int, default=5055)
    p.add_argument("--game", action="store_true", help="started by the game: no window, exact port, stops with the game")
    return p.parse_args()


def set_up_log(quiet: bool) -> None:
    log.setLevel(logging.INFO)
    handlers = []
    for folder in (HERE, Path(tempfile.gettempdir())):  # the game may be installed where players cannot write
        try:
            handlers.append(logging.handlers.RotatingFileHandler(folder / "tracker.log", maxBytes=200_000, backupCount=1, encoding="utf-8"))
            break
        except OSError:
            pass
    if not quiet:
        handlers.append(logging.StreamHandler())
    for handler in handlers:
        handler.setFormatter(logging.Formatter("%(asctime)s %(message)s", "%H:%M:%S"))
        log.addHandler(handler)


def only_one() -> socket.socket:
    """Holds a port for as long as this tracker runs. A second copy cannot take it."""
    lock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    if sys.platform == "win32":
        lock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
    for _ in range(20):  # the previous one may still be closing its camera
        try:
            lock.bind(("127.0.0.1", LOCK_PORT))
            return lock
        except OSError:
            time.sleep(0.2)
    sys.exit("The tracker is already running.")


def follow_game() -> None:
    """The game holds our standard input open. When it closes, crashes included, we stop too."""
    try:
        while sys.stdin.buffer.read(64):
            pass
    except (OSError, ValueError, AttributeError):
        pass
    os._exit(0)  # the camera driver is released with the process


def main() -> None:
    args = parse_args()
    set_up_log(args.game)
    if args.game:
        Thread(target=follow_game, daemon=True).start()
    lock = only_one()
    link = Link(args.port, args.game)
    link.send({"tracked": False, "status": "starting"})
    while True:
        try:
            models = ensure_models()
            break
        except RuntimeError as e:
            log.error("%s", e)
            for _ in range(40):  # the mouse works meanwhile; try again every 10 seconds in case the internet returns
                link.send({"tracked": False, "status": "no_model"})
                time.sleep(0.25)

    settings = load_settings()
    camera = Camera(args.camera, (args.width, args.height), settings.get("camera"))
    eyes = Vision(models, args.model)
    tracker = Sling()
    start = previous = time.perf_counter()
    stamp, fps, seen, faults, dark = -1, 0.0, 0, 0, 0.0
    log.info("Streaming to 127.0.0.1:%d.", args.port)

    try:
        while not camera.finished:
            frame, count = camera.wait(seen)
            for command in link.commands():
                if command == "camera":
                    camera.next()
                elif command == "center":
                    tracker.recenter()
                elif command == "unlock":
                    tracker.unlock()
            if count == seen:
                link.send({"tracked": False, "status": camera.status if camera.status != "ok" else "starting"})
                if not args.game:
                    blank = np.zeros((args.height, args.width, 3), np.uint8)
                    text(blank, "No camera found. Plug one in, or allow it in Windows Settings > Privacy > Camera."
                         if camera.status == "no_camera" else "Starting the camera...", (30, args.height // 2), 0.6)
                    cv2.imshow(WINDOW, blank)
                    if cv2.waitKey(1) & 0xFF in (ord("q"), 27):
                        break
                continue
            seen = count
            if args.camera == "auto" and settings.get("camera") != camera.index:
                settings["camera"] = camera.index
                try:
                    SETTINGS.write_text(json.dumps(settings), encoding="utf-8")
                except OSError:
                    pass

            # Mirror the image so that moving your hand to your right aims right.
            frame = cv2.flip(frame, 1)
            now = time.perf_counter()
            dt = clamp(now - previous, 1e-3, 0.2)
            previous = now
            fps += 0.1 * (1 / dt - fps)
            stamp = max(stamp + 1, int((now - start) * 1000))  # VIDEO mode needs increasing timestamps
            dark += 0.1 * (float(frame[::16, ::16].mean() < 6) - dark)

            try:
                hands = eyes.process(frame, stamp)
                out = tracker.update(hands, frame.shape[1] / frame.shape[0], now, dt)
                faults = 0
            except Exception:
                faults += 1
                log.exception("Tracking error %d", faults)
                if faults > 30:
                    raise
                if faults % 10 == 0:  # start the models afresh
                    eyes.close()
                    eyes = Vision(models, args.model)
                link.send({"tracked": False, "status": "starting"})
                continue
            link.send({**out, "status": "dark" if dark > 0.7 else "ok", "fps": round(fps)})

            if link.wants_view():
                view = fit(frame, VIEW_SIZE)
                draw_tracking(view, tracker, hands, now)
                link.send_view(view)
            if args.game:
                continue
            draw_tracking(frame, tracker, hands, now)
            draw_labels(frame, tracker, fps)
            cv2.imshow(WINDOW, frame)
            key = cv2.waitKey(1) & 0xFF
            if key in (ord("q"), 27) or cv2.getWindowProperty(WINDOW, cv2.WND_PROP_VISIBLE) < 1:
                break
            if key == ord("v"):
                camera.next()
            elif key == ord("c"):
                tracker.recenter()
    finally:
        camera.stop()
        eyes.close()
        lock.close()
        cv2.destroyAllWindows()


if __name__ == "__main__":
    code = 0
    try:
        main()
    except SystemExit as e:
        code = e.code if isinstance(e.code, int) else 1
        if e.code and code == 1:
            print(e.code, file=sys.stderr)
    except Exception:
        log.exception("The tracker stopped")
        code = 1
    logging.shutdown()
    os._exit(code)  # a normal exit would wait for, and trip over, the thread that listens to the game
