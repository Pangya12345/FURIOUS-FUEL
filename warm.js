// While the game downloads, the graphics chip has nothing to do: let it compile the game's shaders already. The browser remembers
// the result, so the game finds them ready instead of stopping for each one when it first appears.
// shaders.json is a recording (see tools/record_shaders.js). If it is missing or out of date the game is merely a little slower to start.
"use strict";
const warm = (() => {
  let gl = null, programs = [];
  const start = async () => {
    const reply = await fetch("shaders.json");
    if (!reply.ok) return;
    const { text, list } = await reply.json();
    gl = document.createElement("canvas").getContext("webgl2", { powerPreference: "high-performance" });
    if (!gl || !gl.getExtension("KHR_parallel_shader_compile")) return; // otherwise this would hold up the page
    for (const name of gl.getSupportedExtensions()) gl.getExtension(name);
    const shaders = new Map();
    const shader = (kind, i) => {
      if (!shaders.has(i)) { const s = gl.createShader(kind); gl.shaderSource(s, text[i]); gl.compileShader(s); shaders.set(i, s); }
      return shaders.get(i);
    };
    for (const [vertex, fragment, places] of list) {
      const p = gl.createProgram();
      gl.attachShader(p, shader(gl.VERTEX_SHADER, vertex));
      gl.attachShader(p, shader(gl.FRAGMENT_SHADER, fragment));
      for (const [at, name] of places) gl.bindAttribLocation(p, at, name);
      gl.linkProgram(p);
      programs.push(p);
    }
    gl.flush();
  };
  start().catch(() => {});
  return { done() { setTimeout(() => { programs = []; const lose = gl && gl.getExtension("WEBGL_lose_context"); if (lose) lose.loseContext(); gl = null; }, 20000); } };
})();
