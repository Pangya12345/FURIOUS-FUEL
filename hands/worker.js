// Finds the hand in camera pictures, off the main thread so the game keeps its frame rate.
// hands.js starts two of these where the processor has room.
// MediaPipe (Apache 2.0, see LICENSE-mediapipe.txt) and its model are served with the game: nothing is sent anywhere.
// hand_landmarker.task holds MediaPipe's palm finder and its *lite* hand model (tools/make_lite_hand_model.py): 1.8 times as
// fast as the full one, with the same fist and open-hand decisions and hand positions within half a percent of the picture.
"use strict";
var exports = {}, module = { exports: exports };

// The models run on the processor, which leaves the graphics card to the game. MediaPipe still hands every picture to the
// graphics card and reads it back, and that makes the game wait. The pixels are already here, so the answer comes from memory.
let pixels = null, width = 0, height = 0;
// Older Safari has no OffscreenCanvas: hands.js then runs this file in the page itself (see inline() there), where MediaPipe draws on
// an ordinary canvas.
for (const Canvas of [self.OffscreenCanvas, self.HTMLCanvasElement]) {
  if (!Canvas) continue;
  const getContext = Canvas.prototype.getContext;
  Canvas.prototype.getContext = function (type, options) {
    const gl = getContext.call(this, type, options);
    if (!gl || !type.startsWith("webgl") || gl.furious) return gl;
    gl.furious = true;
    const read = gl.readPixels.bind(gl);
    gl.readPixels = (x, y, w, h, format, kind, target, at = 0) => {
      if (pixels && !x && !y && w === width && h === height && format === gl.RGBA && kind === gl.UNSIGNED_BYTE && target instanceof Uint8Array) target.set(pixels, at);
      else read(x, y, w, h, format, kind, target, at);
    };
    return gl;
  };
}
const paper = (w, h) => {
  if (self.OffscreenCanvas) return new OffscreenCanvas(w, h);
  const c = document.createElement("canvas");
  c.width = w; c.height = h;
  return c;
};

importScripts("vision_bundle.js");
const { HandLandmarker } = module.exports.HandLandmarker ? module.exports : exports;

let finder = null, onGpu = false, buffer = null, level = 0.5, lift = null, lifted = 1, canvas = null;
let box = null, onHand = 1, missed = 0; // where the hand was last seen (0 to 1, not mirrored), and how bright it is there

/** gpu: run the models on the graphics chip. Only in the page itself (see inline() in hands.js), where the processor is the
 * game's own and every millisecond there is one the game waits; the processor is used if the graphics chip will not. */
async function load(gpu) {
  const at = (name) => new URL(name, self.HANDS_FOLDER || location).href;
  const files = { wasmLoaderPath: at("vision_wasm_internal.js"), wasmBinaryPath: at("vision_wasm_internal.wasm") };
  const make = (delegate) => HandLandmarker.createFromOptions(files, {
    baseOptions: { modelAssetPath: at("hand_landmarker.task"), delegate }, runningMode: "VIDEO",
    numHands: 1, // looking for a second one in every picture would take twice as long
    minHandDetectionConfidence: 0.4, minHandPresenceConfidence: 0.4, minTrackingConfidence: 0.4,
  });
  if (gpu) {
    try { finder = await make("GPU"); onGpu = true; } catch (error) { console.warn("Camera tracking: the graphics chip would not, so the processor does it:", error); }
  }
  if (!finder) finder = await make("CPU");
  finder.detectForVideo(new ImageData(320, 180), 1); // so that the first real picture is not the slow one
}

/** The picture as plain bytes, without asking the graphics card where the browser allows it, the right way up.
 * upturn: hands.js saw the hand upside down for a while, so the camera's picture is turned over (see turnOver() there). */
async function grab(frame, upturn) {
  const w = frame.displayWidth || frame.width, h = frame.displayHeight || frame.height;
  if (!buffer || width !== w || height !== h) { buffer = new Uint8ClampedArray(w * h * 4); width = w; height = h; }
  let turned = false;
  if (frame.copyTo && frame.visibleRect.width === w && frame.visibleRect.height === h) {
    try {
      await frame.copyTo(buffer, { format: "RGBA", layout: [{ offset: 0, stride: w * 4 }] });
      // A phone's camera gives its pictures as the sensor sees them and says how to turn them. Copied bytes are not turned,
      // so a phone held sideways the other way round showed the player upside down. (A quarter turn never gets here.)
      turned = true;
      if (frame.flip) mirror();
      if (frame.rotation === 180) halfTurn();
    } catch (error) { turned = false; /* an older browser: draw it instead */ }
  }
  if (!turned) {
    if (!canvas || canvas.width !== w || canvas.height !== h) canvas = paper(w, h);
    const ink = canvas.getContext("2d", { willReadFrequently: true });
    ink.drawImage(frame, 0, 0, w, h); // drawing turns the picture as the camera asks
    buffer.set(ink.getImageData(0, 0, w, h).data);
  }
  if (upturn) halfTurn();
}

/** Upside down: the same pixels in the opposite order. */
function halfTurn() { new Uint32Array(buffer.buffer).reverse(); }

/** Left to right, row by row. */
function mirror() {
  const px = new Uint32Array(buffer.buffer);
  for (let row = 0; row < px.length; row += width) px.subarray(row, row + width).reverse();
}

/** How bright the hand itself is, where it was in the last picture: a window or a lamp behind the player leaves the
 * picture bright but the hand dark, and the whole picture alone would not show that. */
function handLight() {
  if (!box) return 1;
  const x0 = Math.floor(box[0] * width), x1 = Math.ceil(box[2] * width), y0 = Math.floor(box[1] * height), y1 = Math.ceil(box[3] * height);
  let sum = 0, n = 0;
  for (let y = y0; y < y1; y += Math.max(1, (y1 - y0) >> 4))
    for (let x = x0; x < x1; x += Math.max(1, (x1 - x0) >> 4)) {
      const i = (y * width + x) * 4;
      sum += Math.max(buffer[i], buffer[i + 1], buffer[i + 2]); n++;
    }
  return n ? sum / n / 255 : 1;
}

/** Measures the light and lifts dark or backlit pictures, as tracker.py does; with a hand in view, by the light on the hand. */
function brighten() {
  let sum = 0, n = 0;
  for (let i = 0; i < buffer.length; i += 4 * 211) { sum += Math.max(buffer[i], buffer[i + 1], buffer[i + 2]); n++; }
  level += 0.3 * (sum / n / 255 - level);
  onHand += 0.3 * (handLight() - onHand);
  const seen = Math.min(level, onHand);
  if (seen > 0.37 || level < 0.02) return;
  const gamma = Math.max(0.35, Math.min(1, Math.log(0.5) / Math.log(Math.max(seen, 0.03))));
  if (!lift || Math.abs(gamma - lifted) > 0.04) {
    lifted = gamma;
    lift = Uint8ClampedArray.from({ length: 256 }, (_, i) => Math.pow(i / 255, gamma) * 255);
  }
  for (let i = 0; i < buffer.length; i += 4) { buffer[i] = lift[buffer[i]]; buffer[i + 1] = lift[buffer[i + 1]]; buffer[i + 2] = lift[buffer[i + 2]]; }
}

/** The small mirrored picture for the game's camera panel. Made here, so the game itself spends no time on it. */
function small(w) {
  const h = Math.max(2, Math.round(w * height / width / 2) * 2), from = new Uint32Array(buffer.buffer), to = new Uint32Array(w * h), across = new Int32Array(w);
  for (let x = 0; x < w; x++) across[x] = Math.min(width - 2, Math.floor((w - 1 - x + 0.5) * width / w));
  for (let y = 0, i = 0; y < h; y++) {
    const row = Math.min(height - 2, Math.floor((y + 0.5) * height / h)) * width;
    for (let x = 0; x < w; x++, i++) { // the mean of two neighbours, for softer edges
      const at = row + across[x];
      to[i] = ((from[at] >>> 1) & 0x7f7f7f7f) + ((from[at + width + 1] >>> 1) & 0x7f7f7f7f) | 0xff000000;
    }
  }
  return { pixels: new Uint8ClampedArray(to.buffer), w, h };
}

/** Keeps the hand's outline, a little larger, for measuring its light in the next picture. Forgotten once it is gone for a while. */
function remember(hand) {
  if (!hand) { if (++missed > 15) { box = null; onHand = 1; } return; }
  missed = 0;
  let x0 = 1, y0 = 1, x1 = 0, y1 = 0;
  for (const p of hand) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
  const padX = (x1 - x0) * 0.15, padY = (y1 - y0) * 0.15;
  box = [Math.max(0, x0 - padX), Math.max(0, y0 - padY), Math.min(1, x1 + padX), Math.min(1, y1 + padY)];
}

onmessage = async ({ data }) => {
  if (data.load) {
    try { await load(data.gpu); postMessage({ ready: true }); }
    catch (error) { console.warn("Camera tracking is not available:", error); postMessage({ failed: true }); }
    return;
  }
  const began = performance.now();
  let image = [], world = [], view = null;
  try {
    await grab(data.frame, data.upturn);
    brighten();
    view = small(data.view);
    pixels = onGpu ? null : buffer; // on the graphics chip the models read their own results back
    const found = finder.detectForVideo(new ImageData(buffer, width, height), data.stamp);
    remember(found.landmarks[0]);
    // Mirrored, so that moving your hand to your right aims right.
    image = found.landmarks.map((list) => list.map((p) => [1 - p.x, p.y, p.z]));
    world = found.worldLandmarks.map((list) => list.map((p) => [-p.x, p.y, p.z]));
  } catch (error) {
    console.warn("Camera tracking skipped a picture:", error);
  }
  pixels = null;
  data.frame.close();
  postMessage({ image, world, level, view, upturn: !!data.upturn, taken: data.taken, aspect: width / Math.max(1, height), cost: performance.now() - began }, view ? [view.pixels.buffer] : []);
};
