(() => {
"use strict";
const $ = (q, el = document) => el.querySelector(q), $$ = (q, el = document) => [...el.querySelectorAll(q)];
const root = document.documentElement, calm = matchMedia("(prefers-reduced-motion: reduce)").matches;
const clamp = (v, a, b) => Math.max(a, Math.min(b, v)), mix = (a, b, t) => a + (b - a) * t, smooth = (a, b, x) => { const k = clamp((x - a) / (b - a), 0, 1); return k * k * (3 - 2 * k); };

/** Fits a canvas to its size on the page and paints it in page pixels. */
const walls = new Map();
function wall(id, paint) {
  const c = document.getElementById(id);
  const go = () => {
    const w = c.offsetWidth, h = c.offsetHeight, s = Math.min(devicePixelRatio || 1, 2);
    if (!w || !h) return;
    if (c.width !== Math.round(w * s) || c.height !== Math.round(h * s)) { c.width = Math.round(w * s); c.height = Math.round(h * s); }
    const g = c.getContext("2d");
    g.setTransform(s, 0, 0, s, 0, 0);
    paint(g, w, h);
  };
  walls.set(id, go);
  return go;
}
const ribbon = (g, w, h, y, amp, len, phase, color) => {
  g.fillStyle = color;
  g.beginPath(); g.moveTo(0, h);
  for (let x = 0; x <= w + 8; x += 8) g.lineTo(x, y + Math.sin(x / len + phase) * amp + Math.sin(x / (len * .37) + phase * 2) * amp * .18);
  g.lineTo(w, h); g.closePath(); g.fill();
};

// ------------------------------------------------------------------ hero: a beam of light, split by the slab
const slab = $("#slab");
const SPECTRUM = ["#e5383b", "#f3722c", "#f9b81f", "#43aa5b", "#1f9fc4", "#3f58d4", "#7b3fc4"];
const beam = wall("beam", (g, w, h) => {
  const box = slab.getBoundingClientRect(), home = $("#beam").getBoundingClientRect();
  const x = box.left - home.left + box.width / 2, y = box.top - home.top + box.height / 2;
  const night = root.hasAttribute("data-night");
  g.fillStyle = getComputedStyle(root).getPropertyValue("--paper");
  g.fillRect(0, 0, w, h);
  // In from the upper left corner, all colours together.
  g.fillStyle = night ? "#f4fbfa" : "#fff";
  g.beginPath(); g.moveTo(-10, y - h * .34); g.lineTo(-10, y - h * .34 + 74); g.lineTo(x + box.width * .2, y + 16); g.lineTo(x + box.width * .2, y - 16); g.fill();
  // Out to the right, each colour bent a little further.
  const far = Math.max(w - x, 200) + 60, from = .02, spread = .62;
  SPECTRUM.forEach((c, i) => {
    const a = from + spread * i / 7, b = from + spread * (i + 1) / 7 + .002;
    const edge = x + box.width * .2;
    g.fillStyle = c;
    g.beginPath();
    g.moveTo(edge, y - 16 + 32 * i / 7); g.lineTo(edge, y - 16 + 32 * (i + 1) / 7 + .6);
    g.lineTo(x + far, y + Math.tan(b) * far); g.lineTo(x + far, y + Math.tan(a) * far);
    g.fill();
  });
});
{
  let at = null;
  const move = (x, y) => {
    const r = slab.offsetParent.getBoundingClientRect();
    slab.style.left = clamp(x, -slab.offsetWidth * .4, r.width - slab.offsetWidth * .6) + "px";
    slab.style.top = clamp(y, -20, r.height - slab.offsetHeight * .7) + "px";
    slab.style.right = slab.style.bottom = "auto";
    slab.classList.add("moved");
    beam();
    Glass.repaint($(".hero"));
  };
  slab.addEventListener("pointerdown", e => { at = [e.clientX - slab.offsetLeft, e.clientY - slab.offsetTop]; slab.setPointerCapture(e.pointerId); });
  slab.addEventListener("pointermove", e => { if (at) move(e.clientX - at[0], e.clientY - at[1]); });
  for (const t of ["pointerup", "pointercancel"]) slab.addEventListener(t, () => at = null);
  slab.addEventListener("keydown", e => {
    const d = { ArrowLeft: [-24, 0], ArrowRight: [24, 0], ArrowUp: [0, -24], ArrowDown: [0, 24] }[e.key];
    if (d) { e.preventDefault(); move(slab.offsetLeft + d[0], slab.offsetTop + d[1]); }
  });
}

// ------------------------------------------------------------------ the bench: things worth looking at through glass
wall("bench", (g, w, h) => {
  g.fillStyle = "#123a3c"; g.fillRect(0, 0, w, h);
  g.strokeStyle = "rgba(255,255,255,.13)"; g.lineWidth = 1;
  for (let x = .5; x < w; x += 46) { g.beginPath(); g.moveTo(x, 0); g.lineTo(x, h); g.stroke(); }
  for (let y = .5; y < h; y += 46) { g.beginPath(); g.moveTo(0, y); g.lineTo(w, y); g.stroke(); }
  const blocks = [[.56, .06, 300, 210, "#f9b81f"], [.80, .16, 280, 240, "#e5383b"], [.57, .52, 330, 200, "#1f9fc4"], [.72, .58, 300, 250, "#7b3fc4"], [.90, .60, 260, 180, "#43aa5b"], [.66, .34, 220, 160, "#f4fbfa"]];
  const slim = w < 900; // on a phone the words are on top: the scenery stays below them
  blocks.forEach(([x, y, bw, bh, c], i) => {
    if (slim) { x = (x - .5) * 1.7 - .06; y = .40 + y * .72; }
    g.fillStyle = c; g.beginPath(); g.roundRect(w * x, h * y, bw, bh, 14); g.fill();
    g.fillStyle = c === "#f4fbfa" || c === "#f9b81f" ? "#10292b" : "#fff";
    g.font = "780 40px 'Archivo Wide', sans-serif";
    g.fillText(["Ab", "Qy", "&58", "Rg", "Jk", "Glar"][i], w * x + 20, h * y + 56);
    g.font = "500 15px Archivo, sans-serif";
    for (let l = 0; l < 4; l++) g.fillText("The edge flips what is under it", w * x + 21, h * y + 86 + l * 21, bw - 40);
  });
});
{
  const look = { ...Glass.look }, styles = { clear: [.4, .02], frosted: [2.2, .07], milky: [3, .2] }, form = $("#tune");
  const show = () => {
    for (const i of $$("[data-look]", form)) {
      i.style.setProperty("--v", (i.value - i.min) / (i.max - i.min) * 100 + "%");
      i.previousElementSibling.textContent = (+i.value).toFixed(i.dataset.look === "thickness" ? 0 : 2);
    }
    Glass.repaint();
  };
  form.addEventListener("input", e => {
    const t = e.target;
    if (t.dataset.look) Glass.look[t.dataset.look] = +t.value;
    else {
      [Glass.look.frost, Glass.look.tint] = styles[t.value];
      $(".thumb", form).style.setProperty("--at", Object.keys(styles).indexOf(t.value));
      slide(300);
    }
    show();
  });
  $(".reset", form).addEventListener("click", () => {
    Object.assign(Glass.look, look);
    for (const i of $$("[data-look]", form)) i.value = look[i.dataset.look];
    $("[value=clear]", form).checked = true;
    $(".thumb", form).style.setProperty("--at", 0);
    slide(300);
    show();
  });
  show();
}
/** Keeps the glass up with a control that is moving under it. */
function slide(ms) { let left = ms / 1000; Glass.run(dt => { Glass.repaint(); return (left -= dt) > 0; }); }

// ------------------------------------------------------------------ a small desktop, with the dock at any edge
const stage = $(".stage");
const windows = [
  { x: .13, y: .12, w: .40, h: .58, t: 0, to: 0, paint(g, w, h) {
    g.fillStyle = "#1c1f2b"; g.fillRect(0, 0, w, h);
    ["#e5383b", "#f9b81f", "#43aa5b", "#1f9fc4", "#7b3fc4", "#e0447c"].forEach((c, i) => { g.fillStyle = c; g.beginPath(); g.roundRect(w * (.06 + (i % 3) * .305), h * (.40 + (i / 3 | 0) * .29), w * .27, h * .24, 8); g.fill(); });
    g.fillStyle = "#fff"; g.font = `780 ${h * .105}px 'Archivo Wide', sans-serif`; g.fillText("Tonight", w * .06, h * .28);
  } },
  { x: .47, y: .26, w: .38, h: .54, t: 0, to: 0, paint(g, w, h) {
    g.fillStyle = "#f6f8f4"; g.fillRect(0, 0, w, h);
    g.fillStyle = "#14292b"; g.font = `700 ${h * .085}px 'Archivo Wide', sans-serif`; g.fillText("Notes", w * .07, h * .27);
    g.font = `500 ${h * .056}px Archivo, sans-serif`;
    ["Water the big plant", "Send Ann the photos", "Fix the wobbly chair", "Glass dock on the left?", "Bread"].forEach((t, i) => {
      g.strokeStyle = "#0b6058"; g.lineWidth = 2; g.strokeRect(w * .07, h * (.35 + i * .11), h * .045, h * .045);
      g.fillText(t, w * .07 + h * .08, h * (.392 + i * .11));
    });
  } }];
function picture(o, w, h) {
  const c = document.createElement("canvas"), s = Math.min(devicePixelRatio || 1, 2);
  c.width = Math.max(2, w * s); c.height = Math.max(2, h * s);
  const g = c.getContext("2d");
  g.scale(s, s);
  o.paint(g, w, h);
  g.fillStyle = "rgba(20,40,44,.92)"; g.fillRect(0, 0, w, 26);
  g.strokeStyle = "#fff"; g.lineWidth = 1.4;
  g.beginPath(); g.moveTo(w - 62, 13); g.lineTo(w - 52, 13); g.moveTo(w - 19, 8); g.lineTo(w - 10, 17); g.moveTo(w - 10, 8); g.lineTo(w - 19, 17); g.stroke();
  g.strokeRect(w - 40, 8, 9, 9);
  return c;
}
/** The minimise animation, sliced: sideways docks are the same thing with the world turned. */
function pour(g, W, H, img, src, dst, t, edge) {
  const turn = { bottom: ([l, u, r, b]) => [l, u, r, b], top: ([l, u, r, b]) => [l, H - b, r, H - u], left: ([l, u, r, b]) => [u, W - r, b, W - l], right: ([l, u, r, b]) => [u, l, b, r] }[edge];
  const S = turn(src), D = turn(dst), w = src[2] - src[0], h = src[3] - src[1];
  const c = document.createElement("canvas"), k = img.width / w;
  const side = edge === "left" || edge === "right";
  c.width = side ? img.height : img.width; c.height = side ? img.width : img.height;
  const q = c.getContext("2d");
  if (edge === "top") q.setTransform(1, 0, 0, -1, 0, c.height);
  if (edge === "left") q.setTransform(0, -1, 1, 0, 0, c.height);
  if (edge === "right") q.setTransform(0, 1, 1, 0, 0, 0);
  q.drawImage(img, 0, 0);
  g.save();
  if (edge === "top") g.transform(1, 0, 0, -1, 0, H);
  if (edge === "left") g.transform(0, 1, -1, 0, W, 0);
  if (edge === "right") g.transform(0, 1, 1, 0, 0, 0);
  const bend = smooth(0, .5, t), low = smooth(0, .55, t), high = smooth(.3, 1, t);
  const top = mix(S[1], D[1], high), bottom = mix(S[3], D[3], low), n = Math.max(1, bottom - top);
  g.globalAlpha = 1 - smooth(.86, 1, t);
  for (let y = 0; y < n; y += 1.5) {
    const at = top + y, curve = .5 - .5 * Math.cos(Math.PI * clamp((at - S[1]) / Math.max(D[3] - S[1], 1), 0, 1)), f = clamp(Math.max(bend * curve, high), 0, 1);
    const l = mix(S[0], D[0], f), r = mix(S[2], D[2], f);
    g.drawImage(c, 0, y / n * c.height, c.width, Math.max(1, 1.5 / n * c.height), l, at, r - l, 2.1);
  }
  g.restore();
}
const desk = wall("desk", (g, w, h) => {
  g.fillStyle = "#8fd0d6"; g.fillRect(0, 0, w, h);
  g.fillStyle = "#fbe9b0"; g.beginPath(); g.arc(w * .76, h * .24, h * .12, 0, 7); g.fill();
  [["#4fb3b5", .46, 26, 190, .3], ["#2b8f8d", .58, 34, 150, 1.7], ["#f0a11f", .70, 22, 210, 2.6], ["#dd5a36", .79, 26, 170, .9], ["#8b2f4e", .89, 18, 200, 3.4]].forEach(([c, y, a, l, p]) => ribbon(g, w, h, h * y, a, l, p, c));
  const edge = stage.dataset.edge, home = stage.getBoundingClientRect(), tall = h > w * .75;
  windows.forEach((o, i) => {
    const X = tall ? .06 + i * .16 : o.x, Wd = tall ? .72 : o.w, ww = w * Wd, hh = h * o.h, r = [w * X, h * o.y, w * X + ww, h * o.y + hh];
    if (!o.img || Math.abs(o.iw - ww) > 1) { o.img = picture(o, ww, hh); o.iw = ww; }
    if (o.t >= 1) return;
    if (o.t <= 0) {
      g.save(); g.shadowColor = "rgba(10,30,34,.35)"; g.shadowBlur = 26; g.shadowOffsetY = 8; g.beginPath(); g.roundRect(r[0], r[1], ww, hh, 9); g.fill(); g.restore();
      g.save(); g.beginPath(); g.roundRect(r[0], r[1], ww, hh, 9); g.clip(); g.drawImage(o.img, r[0], r[1], ww, hh); g.restore();
      return;
    }
    const b = $(`[data-win="${i}"]`).getBoundingClientRect();
    pour(g, w, h, o.img, r, [b.left - home.left, b.top - home.top, b.right - home.left, b.bottom - home.top], o.t, edge);
  });
});
for (const b of $$("[data-win]")) b.addEventListener("click", () => {
  const o = windows[b.dataset.win];
  o.to = o.to ? 0 : 1;
  Glass.run(dt => {
    const step = calm ? 1 : dt / .42;
    o.t = o.to > o.t ? Math.min(1, o.t + step) : Math.max(0, o.t - step);
    desk();
    Glass.repaint(stage);
    return o.t !== o.to;
  });
});
for (const i of $$("[name=edge]")) i.addEventListener("change", () => { stage.dataset.edge = i.value; desk(); Glass.changed(); });

// ------------------------------------------------------------------ music
const SONGS = [
  { title: "Paper Lanterns", artist: "The Night Swimmers", colors: ["#f2436f", "#4a35a8", "#ffb23e"], accent: "#c92f63", paint: "lantern",
    words: ["We lit the paper lanterns", "And let them go at ten", "They drifted over rooftops", "Not coming back again", "Count the windows, count the stars", "Count the headlights of the cars", "Everything is quiet now", "Everything is ours"] },
  { title: "Greenhouse", artist: "Ada Fern", colors: ["#5cb947", "#0d5b46", "#d9e36a"], accent: "#3b8a35", paint: "leaves",
    words: ["Rain on the glass above us", "Tomatoes in July", "You talk to every seedling", "I never ask you why", "Leave the door a little open", "Let the summer breathe", "Something here is growing", "Something underneath"] },
  { title: "Cold Coast", artist: "Low Pines", colors: ["#2ea8dc", "#123c78", "#bfe9f2"], accent: "#1b7fb4", paint: "sea",
    words: ["Morning on the cold coast", "Coffee in the van", "Salt on every window", "Footprints in the sand", "Tell me what the tide said", "Tell me how it goes", "Out beyond the breakers", "Nobody knows"] },
  { title: "Copper Wire", artist: "Mill Road", colors: ["#ef7a2d", "#7a2413", "#ffd08a"], accent: "#c4561a", paint: "coil",
    words: ["Humming down the copper wire", "Voices from the hill", "Every light in Mill Road", "Flickers and is still", "Hold the line another minute", "Hold it one more bar", "I can hear you breathing", "I know where you are"] },
];
const music = { song: 0, at: 0, on: false, line: -1 }, LINE = 2.9;
function cover(g, n, s) {
  const [a, b, c] = s.colors;
  g.fillStyle = b; g.fillRect(0, 0, n, n);
  if (s.paint === "lantern") {
    const sky = g.createLinearGradient(0, 0, 0, n); sky.addColorStop(0, a); sky.addColorStop(.75, b); g.fillStyle = sky; g.fillRect(0, 0, n, n);
    g.fillStyle = c; [[.62, .36, .2], [.26, .58, .1], [.80, .74, .07], [.42, .18, .05]].forEach(([x, y, r]) => { g.beginPath(); g.ellipse(n * x, n * y, n * r, n * r * 1.15, 0, 0, 7); g.fill(); });
  } else if (s.paint === "leaves") {
    for (let i = 0; i < 11; i++) { g.save(); g.translate(n * .5, n * 1.05); g.rotate(-1.35 + i * .27); g.fillStyle = [a, "#2f8a3c", c][i % 3]; g.beginPath(); g.ellipse(0, -n * .52, n * .085, n * .42, 0, 0, 7); g.fill(); g.restore(); }
  } else if (s.paint === "sea") {
    g.fillStyle = c; g.fillRect(0, 0, n, n * .42); g.fillStyle = "#fff"; g.beginPath(); g.arc(n * .3, n * .24, n * .1, 0, 7); g.fill();
    [a, "#1d73b0", b].forEach((f, i) => ribbon(g, n, n, n * (.44 + i * .19), n * .03, n * .1, i * 2, f));
  } else {
    g.strokeStyle = a; g.lineWidth = n * .055; for (let i = 1; i < 6; i++) { g.beginPath(); g.arc(n * .5, n * .5, n * .085 * i, i * .8, i * .8 + 5.2); g.stroke(); }
    g.fillStyle = c; g.beginPath(); g.arc(n * .5, n * .5, n * .045, 0, 7); g.fill();
  }
}
const mood = wall("mood", (g, w, h) => {
  const [a, b, c] = SONGS[music.song].colors;
  g.fillStyle = b; g.fillRect(0, 0, w, h);
  const slim = w < 900, r = slim ? w * .52 : h * .27;
  g.fillStyle = c; g.beginPath(); g.arc(w * (slim ? .3 : .80), h * (slim ? .74 : .30), r, 0, 7); g.fill();
  g.fillStyle = a; g.beginPath(); g.arc(w * .93, h * (slim ? .88 : .74), slim ? w * .5 : h * .36, 0, 7); g.fill();
  g.globalAlpha = .55; ribbon(g, w, h, h * .80, 40, 260, music.song + .5, a); g.globalAlpha = 1;
  ribbon(g, w, h, h * .91, 26, 210, music.song * 2 + 2, c);
});
SONGS.forEach((s, i) => {
  const b = document.createElement("button"), c = document.createElement("canvas");
  b.type = "button"; b.setAttribute("aria-label", `${s.title} by ${s.artist}`);
  c.width = c.height = 184; cover(c.getContext("2d"), 184, s);
  b.append(c); $(".covers").append(b);
  b.addEventListener("click", () => { choose(i); if (!music.on) toggle(); });
});
function choose(i) {
  music.song = (i + SONGS.length) % SONGS.length;
  music.at = 0; music.line = -1;
  const s = SONGS[music.song];
  $("#title").textContent = s.title; $("#artist").textContent = s.artist;
  cover($("#cover").getContext("2d"), 184, s);
  cover($(".notch canvas:not(.optic)").getContext("2d"), 48, s);
  $$(".covers button").forEach((b, k) => b.setAttribute("aria-pressed", k === music.song));
  $("#words").replaceChildren(...s.words.map(t => Object.assign(document.createElement("p"), { textContent: t })));
  s.colors.forEach((c, k) => root.style.setProperty("--c" + (k + 1), c));
  mood(); sing(); colours();
}
function sing() {
  const s = SONGS[music.song], n = Math.min(s.words.length - 1, Math.floor(music.at / LINE));
  $("#progress").style.width = music.at / (s.words.length * LINE) * 100 + "%";
  if (n === music.line) return;
  music.line = n;
  $$("#words p").forEach((p, k) => { p.style.transform = `translateY(${(k - n) * 34}px)`; p.classList.toggle("now", k === n); });
}
function colours() {
  const s = SONGS[music.song];
  root.classList.toggle("playing", music.on);
  if (music.on) root.style.setProperty("--accent", s.accent); else root.style.removeProperty("--accent");
  Glass.album(music.on ? s.colors.map(Glass.rgb) : null);
  Glass.glows($("#player"), music.on ? null : [[40, 40, 190, .8, Glass.rgb(s.colors[0])], [360, 260, 180, .6, Glass.rgb(s.colors[1])]]);
  Glass.changed();
}
function toggle() {
  music.on = !music.on;
  $("#play").setAttribute("aria-label", music.on ? "Pause" : "Play");
  colours(); notch();
  if (music.on) Glass.run((dt, now) => {
    if (!music.on) return false;
    music.at += dt;
    if (music.at > SONGS[music.song].words.length * LINE) choose(music.song + 1);
    sing();
    if (!calm) $$(".bars i").forEach((b, i) => b.style.setProperty("--h", (.55 + .42 * Math.sin(now / (170 + 40 * i) + i * 1.8)).toFixed(2)));
  });
}
$("#play").addEventListener("click", toggle);
$("#prev").addEventListener("click", () => choose(music.song - 1));
$("#next").addEventListener("click", () => choose(music.song + 1));

// ------------------------------------------------------------------ the notch, and timers
let ends = 0;
function notch() {
  const n = $(".notch");
  n.hidden = !music.on && !ends;
  n.classList.toggle("quiet", !music.on);
  Glass.changed();
}
function timer(seconds) {
  ends = Date.now() + seconds * 1000;
  notch();
  const tick = () => {
    const left = Math.ceil((ends - Date.now()) / 1000);
    $("#countdown").textContent = left > 0 ? `${left / 60 | 0}:${String(left % 60).padStart(2, "0")}` : "Time's up";
    if (left > -8) return setTimeout(tick, 250);
    ends = 0; $("#countdown").textContent = ""; notch();
  };
  tick();
}

// ------------------------------------------------------------------ Alt+Tab
const skies = wall("sky", (g, w, h) => {
  g.fillStyle = "#2b3f8c"; g.fillRect(0, 0, w, h);
  [["#4462bd", .16, 34, 260, .4], ["#7a55d8", .36, 40, 230, 2], ["#e0447c", .58, 34, 280, 3.3], ["#f0a11f", .80, 26, 220, 1]].forEach(([c, y, a, l, p]) => ribbon(g, w, h, h * y, a, l, p, c));
});
{
  const extra = [
    { name: "Browser", a: 1.5, paint(g, w, h) { g.fillStyle = "#fff"; g.fillRect(0, 0, w, h); g.fillStyle = "#1f8f86"; g.fillRect(0, 26, w, h * .36); g.fillStyle = "#fff"; g.font = `780 ${h * .13}px 'Archivo Wide'`; g.fillText("Glass", w * .06, h * .37); g.fillStyle = "#c9d6d6"; for (let i = 0; i < 6; i++) g.fillRect(w * .06, h * (.60 + i * .06), w * (.86 - (i % 3) * .13), h * .025); } },
    { name: "Tonight", a: 1.35, paint: windows[0].paint }, { name: "Notes", a: 1.2, paint: windows[1].paint },
    { name: "Terminal", a: 1.4, paint(g, w, h) { g.fillStyle = "#0d1f22"; g.fillRect(0, 0, w, h); g.font = `500 ${h * .058}px ui-monospace, Consolas, monospace`; ["> build", "  42 files", "  0 warnings", "> run", "  glass is on"].forEach((t, i) => { g.fillStyle = t[0] === ">" ? "#6fd0c2" : "#cfe0de"; g.fillText(t, w * .05, h * (.24 + i * .1)); }); } },
    { name: "Photos", a: 1.5, paint(g, w, h) { g.fillStyle = "#8fd0d6"; g.fillRect(0, 0, w, h); g.fillStyle = "#fbe9b0"; g.beginPath(); g.arc(w * .7, h * .36, h * .13, 0, 7); g.fill(); [["#2b8f8d", .6], ["#dd5a36", .76], ["#8b2f4e", .9]].forEach(([c, y], i) => ribbon(g, w, h, h * y, h * .05, w * .12, i, c)); } }];
  let now = 1;
  const cards = extra.map((o, i) => {
    const b = document.createElement("button"), s = document.createElement("span");
    b.type = "button"; b.className = "win"; s.textContent = o.name;
    b.append(s, picture(o, 300 * o.a / 1.5 | 0, 200)); $("#switcher").append(b);
    b.addEventListener("click", () => pick(i));
    return b;
  });
  const pick = i => { now = (i + cards.length) % cards.length; cards.forEach((b, k) => { b.setAttribute("aria-pressed", k === now); if (k === now) b.dataset.lift = 1.1; else delete b.dataset.lift; }); Glass.repaint($("#switcher").parentElement); };
  $("#tab").addEventListener("click", e => pick(now + (e.shiftKey ? -1 : 1)));
  pick(1);
}

// ------------------------------------------------------------------ controls
wall("room", (g, w, h) => {
  g.fillStyle = "#4a2f86"; g.fillRect(0, 0, w, h);
  // A window with evening light across the floor.
  const slim = w < 900, top = slim ? h * .56 : 0, k = slim ? 2.6 : 1;
  for (const x of [.03, .18]) {
    g.fillStyle = "#f3b04a"; g.fillRect(w * x * k, top, w * .13 * k, h * (slim ? .24 : .62));
    g.fillStyle = "#e8743b"; g.fillRect(w * x * k, h * (slim ? .69 : .34), w * .13 * k, h * (slim ? .11 : .28));
  }
  g.fillStyle = "#6a45ad"; g.fillRect(0, h * (slim ? .86 : .72), w, h * .28);
  g.fillStyle = "#c26a7c"; if (!slim) for (const x of [.03, .18]) { g.beginPath(); g.moveTo(w * (x + .05), h * .74); g.lineTo(w * (x + .18), h * .74); g.lineTo(w * (x + .27), h); g.lineTo(w * (x + .12), h); g.fill(); }
});
for (const b of $$(".tog")) b.addEventListener("click", () => {
  const on = b.getAttribute("aria-pressed") !== "true", s = $("span", b);
  b.setAttribute("aria-pressed", on);
  if (s.dataset.on) s.textContent = on ? s.dataset.on : s.dataset.off;
  if (b.id === "night") { root.toggleAttribute("data-night", on); beam(); setTimeout(() => { beam(); Glass.changed(); }, 550); }
  light();
  slide(600);
});
function light() {
  const i = $("#bright"), v = +i.value, warm = $("#warm").getAttribute("aria-pressed") === "true", shade = $(".shade");
  i.parentElement.style.setProperty("--v", v + "%");
  i.parentElement.classList.toggle("low", v < 86);
  $("output", i.parentElement).textContent = v;
  root.toggleAttribute("data-warm", warm && v > 95);
  shade.style.opacity = warm && v > 95 ? .22 : (100 - v) / 100 * .85;
}
$("#bright").addEventListener("input", () => { light(); Glass.repaint($(".control")); });

// ------------------------------------------------------------------ effects
{
  const v = $("#clip"); v.loop = !calm; const all = $$("[data-clip]");
  const show = b => { all.forEach(o => o.setAttribute("aria-pressed", o === b)); v.poster = `clips/${b.dataset.clip}.jpg`; v.src = `clips/${b.dataset.clip}.mp4`; v.play().catch(() => {}); };
  all.forEach(b => b.addEventListener("click", () => show(b)));
  all[0].setAttribute("aria-pressed", true);
  v.addEventListener("click", () => { v.currentTime = 0; v.play().catch(() => {}); });
  new IntersectionObserver((e, o) => { if (e[0].isIntersecting) { o.disconnect(); if (!calm) show(all[0]); } }, { threshold: .4 }).observe(v);
}

// ------------------------------------------------------------------ every feature
const items = $$(".item").map(el => ({ el, name: $("dt", el).textContent, what: $("dd", el).textContent, how: $(".how", el).textContent }));
const fold = s => s.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "");
for (const i of items) i.all = fold([i.name, i.what, i.how, i.el.closest(".group").querySelector("h3").textContent].join(" "));
$("#filter").addEventListener("input", e => {
  const q = fold(e.target.value.trim()).split(/\s+/);
  let n = 0;
  for (const i of items) { const ok = q.every(w => i.all.includes(w)); i.el.hidden = !ok; i.el.style.display = ok ? "" : "none"; n += ok; }
  for (const g of $$(".group")) g.style.display = $$(".item", g).some(i => !i.hidden) ? "" : "none";
  $(".nothing").hidden = n > 0;
  Glass.changed();
});

// ------------------------------------------------------------------ the launcher
const launcher = $("#launcher"), query = $("#query"), results = $("#results");
let found = [], chosen = 0;
const FIRST = ["Album colours", "Glass Alt+Tab", "Shatter", "Any edge", "Clipboard history", "Send to phone"];
function sum(q) {
  if (!/^[\d\s.,+\-*/()^%]+$/.test(q) || !/[+\-*/^%]/.test(q.replace(/^\s*-/, ""))) return null;
  // Its own little reader, one precedence at a time.
  const t = q.replace(/,/g, ".").match(/\d*\.?\d+|[-+*/()^%]/g); let i = 0;
  const atom = () => { const x = t[i++]; if (x === "(") { const v = add(); i++; return v; } if (x === "-") return -atom(); return parseFloat(x); };
  const pow = () => { const a = atom(); return t[i] === "^" ? (i++, a ** pow()) : a; };
  const mul = () => { let a = pow(); while (t[i] === "*" || t[i] === "/" || t[i] === "%") { const o = t[i++], b = pow(); a = o === "*" ? a * b : o === "/" ? a / b : a % b; } return a; };
  const add = () => { let a = mul(); while (t[i] === "+" || t[i] === "-") { const o = t[i++], b = mul(); a = o === "+" ? a + b : a - b; } return a; };
  const v = add();
  return i >= t.length && Number.isFinite(v) ? +v.toPrecision(12) : null;
}
function search() {
  const raw = query.value.trim(), q = fold(raw);
  found = [];
  const time = raw.match(/^timer\s+(\d+)\s*(s|sec|m|min|h)?\w*$/i), value = sum(raw);
  if (time) { const s = time[1] * ({ s: 1, h: 3600 }[(time[2] || "m")[0].toLowerCase()] || 60); found.push({ name: `Start a timer: ${s / 60 | 0}:${String(s % 60).padStart(2, "0")}`, what: "It counts down at the top of the page.", run: () => timer(s) }); }
  if (value !== null) found.push({ name: "= " + value, what: "Press Enter to copy it.", run: () => navigator.clipboard?.writeText(String(value)).catch(() => {}) });
  if (!q) found = FIRST.map(n => items.find(i => i.name === n)).filter(Boolean);
  else if (!time) {
    const rank = i => fold(i.name).startsWith(q) ? 0 : fold(i.name).includes(q) ? 1 : 2;
    found.push(...items.filter(i => q.split(/\s+/).every(w => i.all.includes(w))).sort((a, b) => rank(a) - rank(b)).slice(0, 7));
  }
  chosen = 0;
  list();
}
function list() {
  results.replaceChildren(...found.map((f, i) => {
    const li = document.createElement("li"), b = document.createElement("b"), s = document.createElement("span");
    li.id = "r" + i; li.setAttribute("role", "option"); li.setAttribute("aria-selected", i === chosen);
    b.textContent = f.name; s.textContent = f.what; li.append(b, s);
    li.addEventListener("pointerdown", e => e.preventDefault());
    li.addEventListener("click", () => take(i));
    return li;
  }));
  if (!found.length) results.append(Object.assign(document.createElement("li"), { textContent: "Nothing here by that name." }));
  query.setAttribute("aria-activedescendant", found.length ? "r" + chosen : "");
  Glass.repaint();
}
function take(i) {
  const f = found[i];
  if (!f) return;
  shut();
  if (f.run) return f.run();
  if ($("#filter").value) { $("#filter").value = ""; $("#filter").dispatchEvent(new Event("input")); }
  $$(".found").forEach(e => e.classList.remove("found"));
  f.el.classList.add("found");
  f.el.scrollIntoView({ block: "center" });
}
const open = text => { launcher.hidden = false; $("#open-launcher").setAttribute("aria-expanded", true); query.value = text || ""; search(); query.focus({ preventScroll: true }); Glass.changed(); };
const shut = () => { if (launcher.hidden) return; launcher.hidden = true; $("#open-launcher").setAttribute("aria-expanded", false); Glass.changed(); };
$("#open-launcher").addEventListener("click", () => launcher.hidden ? open() : shut());
query.addEventListener("input", search);
query.addEventListener("keydown", e => {
  if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); chosen = (chosen + (e.key === "ArrowDown" ? 1 : -1) + found.length) % Math.max(1, found.length); list(); $("#r" + chosen)?.scrollIntoView({ block: "nearest" }); }
  else if (e.key === "Enter") take(chosen);
});
addEventListener("keydown", e => { if (e.key === "Escape" && !launcher.hidden) { shut(); $("#open-launcher").focus(); } });
addEventListener("pointerdown", e => { if (!launcher.contains(e.target) && !$("#open-launcher").contains(e.target)) shut(); });
for (const b of $$(".try")) b.addEventListener("click", () => setTimeout(() => open(b.dataset.type)));

// ------------------------------------------------------------------ the dock over the page
{
  const nav = $("#nav"), apps = $$(".app", nav), tip = $(".tip");
  const wave = x => {
    for (const a of apps) {
      const r = a.getBoundingClientRect(), d = x === null ? 9 : (x - r.left - r.width / 2) / 60;
      a.style.setProperty("--mag", (1 + .16 * Math.exp(-d * d)).toFixed(3));
    }
  };
  if (!calm) { nav.addEventListener("pointermove", e => { if (e.pointerType === "mouse") wave(e.clientX); }); nav.addEventListener("pointerleave", () => wave(null)); }
  for (const a of apps) {
    const show = () => { const r = a.getBoundingClientRect(); tip.textContent = a.dataset.tip; tip.style.left = r.left + r.width / 2 + "px"; tip.hidden = !launcher.hidden; };
    a.addEventListener("pointerenter", e => { if (e.pointerType === "mouse") show(); });
    a.addEventListener("focus", () => { if (a.matches(":focus-visible")) show(); });
    for (const t of ["pointerleave", "blur", "click"]) a.addEventListener(t, () => tip.hidden = true);
  }
  // The icons colour the glass around them, as in Glar.
  const glow = () => { const n = nav.getBoundingClientRect(); Glass.glows(nav, apps.filter(a => a.offsetParent).map(a => { const r = a.getBoundingClientRect(), c = getComputedStyle($("rect", a)).fill; return [r.left - n.left + r.width / 2, r.top - n.top + r.height * .8, 42, .5, Glass.rgb(c)]; })); };
  glow(); addEventListener("resize", glow);
  const parts = apps.filter(a => a.hash).map(a => [a, $(a.hash)]);
  const where = () => {
    let now = null;
    for (const [a, s] of parts) if (s.getBoundingClientRect().top < innerHeight * .5) now = a;
    for (const [a] of parts) if (a === now) a.setAttribute("aria-current", "true"); else a.removeAttribute("aria-current");
    // Light text over what is dark, dark text over what is light.
    const y = innerHeight - 40, dark = document.elementsFromPoint(innerWidth / 2, y).some(e => e.matches?.("section.glass, .music, .control, .switch-stage"));
    nav.classList.toggle("on-dark", dark || music.on || root.hasAttribute("data-night"));
  };
  addEventListener("scroll", where, { passive: true });
  setInterval(where, 700);
  where();
  const clock = () => $("#clock").textContent = new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  clock(); setInterval(clock, 5000);
}

// ------------------------------------------------------------------ go
choose(0);
light();
const all = () => { for (const go of walls.values()) go(); Glass.changed(); };
Glass.start();
all();
document.fonts.ready.then(all);
let wait;
addEventListener("resize", () => { clearTimeout(wait); wait = setTimeout(all, 80); });
$$("details").forEach(d => d.addEventListener("toggle", () => Glass.changed()));
})();
