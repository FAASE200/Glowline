namespace Glowline.Services;

/// <summary>
/// Page that OBS shows as a "Browser" source. Transparent background; it draws the lyrics the way the app does
/// (the same glide, focus blur, line emphasis, word-by-word highlight, waiting dots and glow with the beat) from the
/// lines it fetches once per song and a clock of its own that the position from /state keeps in step.
/// Five looks (design=1..5, set in the app and overridable in the link) and options in the link, for example:
/// http://localhost:7531/?size=56&amp;align=left&amp;cover=0&amp;lines=3
/// </summary>
static class OverlayPage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Glowline overlay</title>
<style>
  :root { --size: 52px; --align: center; --justify: center; --ink: 255,255,255; --hl: 255,255,255; --glow: 255,255,255;
          --dim: .22; --wordfade: .11s; }
  html, body { margin: 0; height: 100%; background: transparent; overflow: hidden; }
  body {
    font-family: "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif;
    color: rgb(var(--ink));
    display: flex; flex-direction: column; justify-content: flex-end;
    padding: 4vh 5vw; box-sizing: border-box;
  }
  .wrap { display: flex; flex-direction: column; min-height: 0; flex: 0 1 auto; justify-content: flex-end;
          text-shadow: 0 2px 18px rgba(0,0,0,.65), 0 1px 3px rgba(0,0,0,.8); box-sizing: border-box; }
  .wrap.grow { flex: 1 1 auto; }
  .wrap.grow .stage { flex: 1 1 auto; }
  .track { display: flex; align-items: center; gap: 14px; justify-content: var(--justify);
           margin-bottom: 18px; opacity: .92; transition: opacity .4s; flex: 0 0 auto; }
  .track img { width: 64px; height: 64px; border-radius: 10px; object-fit: cover;
               box-shadow: 0 6px 24px rgba(0,0,0,.45); }
  .meta { text-align: left; }
  .title { font-size: calc(var(--size) * .42); font-weight: 700; }
  .artist { font-size: calc(var(--size) * .34); opacity: .75; margin-top: 2px; }

  .stage { position: relative; overflow: hidden; flex: 0 0 auto; min-height: 1.2em; }
  .stage.fadeedges { -webkit-mask-image: linear-gradient(to bottom, transparent 0, #000 16%, #000 84%, transparent 100%);
                     mask-image: linear-gradient(to bottom, transparent 0, #000 16%, #000 84%, transparent 100%); }
  .ln { position: absolute; left: 0; right: 0; top: 0; text-align: var(--align); opacity: 0; will-change: transform, opacity, filter;
        display: none; box-sizing: border-box; padding: 0 .35em; }
  .main { font-size: var(--size); font-weight: 700; line-height: 1.18; }
  .bg { font-size: calc(var(--size) * .56); font-weight: 400; line-height: 1.2; margin-top: 4px; }
  .rm { font-size: calc(var(--size) * .45); font-style: italic; font-weight: 400; opacity: .78; margin-top: 6px; }
  .tr { font-size: calc(var(--size) * .45); font-weight: 400; opacity: .78; margin-top: 6px; }
  .w { color: rgb(var(--ink)); transition: color var(--wordfade) cubic-bezier(.215,.61,.355,1); }
  .ln.cur .w:not(.on) { color: rgba(var(--ink), var(--dim)); }
  .ln.cur .w.on { color: rgb(var(--hl)); }
  .bw { color: rgba(var(--ink), .6); transition: color var(--wordfade) cubic-bezier(.215,.61,.355,1); }
  .ln.cur .bw.on { color: rgba(var(--hl), .92); }
  .hidden { display: none !important; }

  /* The three waiting dots (before the first line and in long instrumental breaks). */
  .dots { position: absolute; left: 0; right: 0; top: 0; justify-content: var(--justify); align-items: center;
          gap: calc(var(--size) * .2); opacity: 0; pointer-events: none; display: none; }
  .dots i { display: block; width: calc(var(--size) * .2); height: calc(var(--size) * .2); border-radius: 50%;
            background: rgb(var(--hl)); will-change: transform, opacity; }

  body.box .wrap { background: rgba(10,10,14,.72); border-radius: 18px; padding: 22px 28px; text-shadow: none; }
  body.light { --ink: 17,17,17; --hl: 17,17,17; --glow: 17,17,17; }
  body.light .wrap { text-shadow: 0 1px 10px rgba(255,255,255,.7); }

  /* 2 Subtitles: one small line with a heavy shadow, like the subtitles of a film. */
  body.d-subtitle .wrap { text-shadow: 0 0 3px #000, 0 0 6px #000, 0 2px 8px rgba(0,0,0,.95); }
  body.d-subtitle .main { font-weight: 600; }
  /* 3 Card: left aligned, with the cover and the title above. */
  body.d-card .track { justify-content: flex-start; margin-bottom: 14px; }
  body.d-card .track img { width: 76px; height: 76px; border-radius: 14px; }
</style>
</head>
<body>
<div class="wrap" id="wrap">
  <div class="track" id="track">
    <img id="cover" alt="">
    <div class="meta"><div class="title" id="title"></div><div class="artist" id="artist"></div></div>
  </div>
  <div class="stage" id="stage"></div>
</div>
<script>
(function () {
  const q = new URLSearchParams(location.search);
  const rootStyle = document.documentElement.style;
  const num = (key, fallback, min, max) => {
    const v = parseFloat(q.get(key));
    return isFinite(v) ? Math.min(max, Math.max(min, v)) : fallback;
  };
  const el = id => document.getElementById(id);
  const stage = el("stage");

  // The three looks: lines before and after the current one, size factor, header, alignment.
  const DESIGNS = [null,
    { key: "list",     before: 1, after: 2, scale: 1.00, header: true,  compact: false, align: null },
    { key: "subtitle", before: 0, after: 0, scale: 0.80, header: false, compact: true,  align: "center" },
    { key: "card",     before: 0, after: 1, scale: 0.90, header: true,  compact: true,  align: "left" },
  ];
  const baseSize = num("size", 52, 12, 200);
  const urlDesign = q.has("design") ? Math.round(num("design", 1, 1, 3)) : 0;
  const urlAlign = q.get("align") === "left" || q.get("align") === "right" ? q.get("align") : null;
  const showTranslation = q.get("trans") !== "0";
  const showRomanized = q.get("roman") !== "0";
  const glowOn = q.get("glow") !== "0";
  if (q.get("cover") === "0") el("cover").classList.add("hidden");
  if (q.get("box") === "1") document.body.classList.add("box");
  if (q.get("theme") === "light") document.body.classList.add("light");

  // The look in use: from the link, otherwise the one chosen in the app (it arrives with the state).
  let design = 0, before = 1, after = 2, single = false, compact = false, alignNow = "center", size = baseSize;
  function applyDesign(n) {
    n = Math.min(3, Math.max(1, n | 0));
    if (n === design) return;
    design = n;
    const d = DESIGNS[n];
    DESIGNS.forEach(x => { if (x) document.body.classList.toggle("d-" + x.key, x.key === d.key); });
    // `lines=N` and `next=0` in the link win over the look's own window.
    if (q.has("lines")) {
      before = after = Math.round(num("lines", 2, 0, 6));
      if (q.get("next") === "0") after = 0;
    } else if (q.get("next") === "0") {
      before = after = 0;
    } else { before = d.before; after = d.after; }
    single = before + after === 0;
    compact = d.compact || single;
    alignNow = urlAlign || d.align || "center";
    size = Math.round(baseSize * d.scale * 10) / 10;
    rootStyle.setProperty("--size", size + "px");
    rootStyle.setProperty("--align", alignNow);
    rootStyle.setProperty("--justify", alignNow === "left" ? "flex-start" : alignNow === "right" ? "flex-end" : "center");
    const header = q.has("track") ? q.get("track") !== "0" : d.header;
    el("track").classList.toggle("hidden", !header);
    el("wrap").classList.toggle("grow", !compact);
    stage.classList.toggle("fadeedges", !compact);
    stage.style.height = "";
    layout();
  }

  // The motion constants are the app's own (FullscreenWindow.LyricsLayout.cs).
  const GLIDE = 0.9, OMEGA = 11.5, DAMPING = 0.82, STAGGER = 0.042, STAGGER_LINES = 5;
  const ACTIVE_TAU = 0.11, INACTIVE_SCALE = 0.96, INACTIVE_OPACITY = 0.42, DIM_ALPHA = 0.22;
  const BLUR_PER_LINE = 1.1, MAX_BLUR = 4.5;
  const INTRO_THRESHOLD = 7, INTERLUDE_MIN = 12;

  function spring(t) {
    if (t <= 0) return 0;
    if (t >= GLIDE) return 1;
    const z = DAMPING, w = OMEGA, root = Math.sqrt(1 - z * z), wd = w * root;
    return 1 - Math.exp(-z * w * t) * (Math.cos(wd * t) + z / root * Math.sin(wd * t));
  }
  const smooth = x => { x = Math.min(1, Math.max(0, x)); return x * x * (3 - 2 * x); };

  let lyr = { key: "", lines: [] };
  let items = [];           // one entry per line: element, words, state
  let tops = [], heights = [];
  let stageH = 0, spacing = 0, tallest = 0;
  let loadingKey = null;

  // ---- the clock: the position comes with the moment it was taken, and the page runs on from there ----
  let base = 0, baseAt = 0, playing = false, stateKey = "";
  let fakeNow = null;   // set only by the page's own test (?debug=1): a clock that is moved by hand
  const clock = () => fakeNow === null ? performance.now() : fakeNow;
  function positionAt(now) { return playing ? base + (now - baseAt) / 1000 : base; }
  function onState(s) {
    const now = clock();
    const age = s.at > 0 && fakeNow === null ? Math.max(0, Date.now() - s.at) : 0;
    const sample = (s.lp || 0) + (s.playing ? age / 1000 : 0);
    const current = positionAt(now);
    // Small differences are absorbed little by little (so the jitter of the reports never shows);
    // a big one is a seek or a new song.
    if (!playing || !s.playing || stateKey !== s.lk || Math.abs(sample - current) > 0.35) base = sample;
    else base = current + (sample - current) * 0.25;
    baseAt = now;
    playing = !!s.playing;
    stateKey = s.lk || "";
    if (!urlDesign && s.design) applyDesign(s.design);
  }

  // ---- building the lines ----
  function addWords(parent, words, cls) {
    const out = [];
    words.forEach((w, k) => {
      const span = document.createElement("span");
      span.className = cls;
      span.textContent = w[1];
      parent.appendChild(span);
      if (k < words.length - 1 && w[2]) parent.appendChild(document.createTextNode(" "));
      out.push({ el: span, t: w[0], on: false });
    });
    return out;
  }

  // The waiting dots: one element with three dots, placed by the frame loop.
  const dotsBox = document.createElement("div");
  dotsBox.className = "dots";
  const dotEls = [0, 1, 2].map(() => { const d = document.createElement("i"); dotsBox.appendChild(d); return d; });

  // When a line is sung until: its last word plus a little, never past the next line (as the app measures it).
  function finishOf(ln, nextTime) {
    let fin = ln.t + 4;
    if (ln.w && ln.w.length) fin = Math.max(ln.t + 1, ln.w[ln.w.length - 1][0] + 0.6);
    if (nextTime !== null) fin = Math.min(fin, nextTime);
    return fin;
  }

  function build(data) {
    lyr = data;
    stage.textContent = "";
    stage.appendChild(dotsBox);
    items = data.lines.map((ln, i) => {
      const box = document.createElement("div");
      box.className = "ln";
      const main = document.createElement("div");
      main.className = "main";
      let words = [];
      if (ln.w && ln.w.length) words = addWords(main, ln.w, "w");
      else main.textContent = ln.x || "";
      box.appendChild(main);
      let bgWords = [];
      if (ln.b) {
        const bg = document.createElement("div");
        bg.className = "bg";
        if (ln.bw && ln.bw.length) bgWords = addWords(bg, ln.bw, "bw");
        else bg.textContent = ln.b;
        box.appendChild(bg);
      }
      if (ln.r && showRomanized) {
        const r = document.createElement("div"); r.className = "rm"; r.textContent = ln.r; box.appendChild(r);
      }
      if (ln.tr && showTranslation) {
        const t = document.createElement("div"); t.className = "tr"; t.textContent = ln.tr; box.appendChild(t);
      }
      stage.appendChild(box);
      const next = i + 1 < data.lines.length ? data.lines[i + 1].t : null;
      return { box, main, words, bgWords, time: ln.t, finish: finishOf(ln, next), active: 0, blur: 0, vis: 0, painted: -1,
               bgPainted: -1, entered: true, isCur: false, written: {} };
    });
    resetMotion();
    layout();
  }

  // Where the current line sits in the stage: the middle for the list, otherwise as many lines from the top as come before it.
  function anchor() {
    return compact ? vpad() + before * (tallest + spacing) + tallest / 2 : stageH / 2;
  }

  // Room above and below a compact look, so the shadow, the glow and the letters' tails are never cut.
  const vpad = () => Math.round(size * 0.3);

  function layout() {
    if (!items.length) { stageH = stage.clientHeight; return; }
    const width = stage.clientWidth || 800;
    spacing = Math.round(size * 0.55);
    let y = 0;
    tallest = 0;
    items.forEach((it, i) => {
      it.box.style.width = width + "px";
      const shown = it.box.style.display;
      it.box.style.display = "block";
      heights[i] = it.box.offsetHeight;
      tallest = Math.max(tallest, heights[i]);
      tops[i] = y;
      y += heights[i] + spacing;
      it.box.style.display = shown;
    });
    if (compact) stage.style.height = Math.max(tallest, size * 0.6) * (before + after + 1) + spacing * (before + after) + vpad() * 2 + "px";
    stageH = stage.clientHeight;
    scroll = targetScroll();
  }
  new ResizeObserver(() => layout()).observe(stage);

  // ---- motion ----
  let cur = -2, scroll = 0, glideFrom = 0, glideAt = 0, glideOn = false, lastPos = -1;
  let gapLine = -1, gapAmount = 0, dotsVis = 0, dotsKind = "", dotsStart = 0, dotsEnd = 0;
  function resetMotion() { cur = -2; glideOn = false; lastPos = -1; scroll = 0; gapLine = -1; gapAmount = 0; dotsVis = 0; }
  function focus() { return Math.max(cur, 0); }
  function targetScroll() {
    const i = focus();
    if (i >= tops.length) return 0;
    return anchor() - (tops[i] + heights[i] / 2);
  }

  function setLine(next, now) {
    const previous = cur;
    cur = next;
    items.forEach((it, i) => {
      const isCur = i === cur;
      if (isCur === it.isCur) return;
      it.isCur = isCur;
      it.box.classList.toggle("cur", isCur);
      if (isCur) {
        // Its words start from the look of an inactive line and settle to the dim color (see stepEntry).
        it.painted = -1; it.bgPainted = -1; it.entered = false;
        it.words.forEach(w => { w.on = false; w.el.classList.remove("on"); });
        it.bgWords.forEach(w => { w.on = false; w.el.classList.remove("on"); });
      } else {
        it.words.forEach(w => { w.el.style.color = ""; w.el.style.transition = ""; w.el.classList.add("on"); });
        it.bgWords.forEach(w => w.el.classList.add("on"));
      }
    });
    remeasure();
    const distance = Math.abs(targetScroll() - scroll);
    if (previous >= 0 && next >= 0 && distance < stageH * 1.5) {
      glideFrom = scroll; glideAt = now; glideOn = true;
    } else {
      glideOn = false; scroll = targetScroll();
    }
  }

  // A line that has just become current is built from words and can wrap differently from the plain one.
  function remeasure() {
    let y = 0, tall = 0, changed = false;
    items.forEach((it, i) => {
      const shown = it.box.style.display;
      it.box.style.display = "block";
      const h = it.box.offsetHeight;
      it.box.style.display = shown;
      if (h !== heights[i]) { heights[i] = h; changed = true; }
      tops[i] = y; y += h + spacing; tall = Math.max(tall, h);
    });
    if (tall > tallest) {
      tallest = tall;
      if (compact) stage.style.height = Math.max(tallest, size * 0.6) * (before + after + 1) + spacing * (before + after) + vpad() * 2 + "px";
      stageH = stage.clientHeight;
    }
  }

  function lineIndex(pos) {
    let lo = 0, hi = items.length - 1, ans = -1;
    while (lo <= hi) {
      const mid = (lo + hi) >> 1;
      if (items[mid].time <= pos) { ans = mid; lo = mid + 1; } else hi = mid - 1;
    }
    return ans;
  }

  function paint(it, pos) {
    // Same rule as the app: a word is lit once its time has come; going back a little never un-lights it.
    if (pos < lastPos - 0.35) { it.painted = -1; it.bgPainted = -1; it.words.forEach(w => { w.on = false; w.el.classList.remove("on"); }); }
    let p = -1;
    for (let k = 0; k < it.words.length; k++) { if (it.words[k].t <= pos) p = k; else break; }
    if (p > it.painted) {
      for (let k = it.painted + 1; k <= p; k++) {
        const w = it.words[k];
        w.el.style.color = ""; w.el.style.transition = "";
        w.on = true; w.el.classList.add("on");
      }
      it.painted = p;
    }
    let b = -1;
    for (let k = 0; k < it.bgWords.length; k++) { if (it.bgWords[k].t <= pos) b = k; else break; }
    if (b > it.bgPainted) {
      for (let k = it.bgPainted + 1; k <= b; k++) { it.bgWords[k].on = true; it.bgWords[k].el.classList.add("on"); }
      it.bgPainted = b;
    }
  }

  // The unsung words of a line that has just become current keep the look the line had while it was inactive
  // (white at the inactive opacity) and settle to the dim color as the line brightens: opacity times alpha stays
  // continuous instead of dipping or flashing at the change.
  function stepEntry(it) {
    if (it.entered) return;
    const a = Math.min(1, Math.max(0, it.active));
    const ratio = Math.min(1, DIM_ALPHA / INACTIVE_OPACITY);
    let alpha = INACTIVE_OPACITY / (INACTIVE_OPACITY + (1 - INACTIVE_OPACITY) * a) * (1 + (ratio - 1) * a);
    alpha = Math.min(1, Math.max(DIM_ALPHA, alpha));
    const done = a >= 0.995;
    for (let k = Math.max(it.painted + 1, 0); k < it.words.length; k++) {
      const s = it.words[k].el.style;
      if (done) { s.color = ""; s.transition = ""; }
      else { s.transition = "none"; s.color = "rgba(var(--ink)," + alpha.toFixed(3) + ")"; }
    }
    if (done) it.entered = true;
  }

  // ---- the waiting dots: before the first line, and in a long instrumental break between two lines ----
  function waitingDots(pos) {
    const n = items.length;
    if (!n) return null;
    if (items[0].time >= INTRO_THRESHOLD && pos >= 0 && pos < items[0].time) return { kind: "intro", line: -1, start: 0, end: items[0].time };
    const c = cur;
    if (c >= 0 && c + 1 < n) {
      const start = items[c].finish, end = items[c + 1].time;
      if (end - start > INTERLUDE_MIN && pos >= start && pos < end) return { kind: "gap", line: c, start, end };
    }
    return null;
  }
  const gapPx = () => size * 0.85;

  function stepDots(dt, pos, wait) {
    const target = wait ? 1 : 0;
    dotsVis += (target - dotsVis) * (1 - Math.exp(-dt / 0.08));
    if (Math.abs(target - dotsVis) < 0.01) dotsVis = target;
    if (dotsVis <= 0.01 && !wait) { if (dotsBox.style.display !== "none") dotsBox.style.display = "none"; return; }
    if (wait) { dotsKind = wait.kind; dotsStart = wait.start; dotsEnd = wait.end; }
    // Their place: above the first line (list), between the two lines of the break, or the middle of a compact look.
    let y;
    const dot = size * 0.2;
    if (compact) y = anchor() - dot / 2;
    else if (dotsKind === "intro") y = (tops[0] || 0) + scroll - size * 0.65 - dot / 2;
    else {
      const gl = Math.max(gapLine, 0);
      y = (tops[gl] || 0) + (heights[gl] || 0) + scroll + (spacing + gapPx() * gapAmount) / 2 - dot / 2;
    }
    const progress = dotsEnd > dotsStart ? Math.min(1, Math.max(0, (pos - dotsStart) / (dotsEnd - dotsStart))) : 1;
    const breath = 1 + 0.09 * Math.sin(2 * Math.PI * Math.max(0, pos - dotsStart) / 2.4);
    const remaining = Math.max(0, dotsEnd - pos);
    const swell = dotsEnd > dotsStart ? Math.min(1, Math.max(0, 1 - remaining / 1.3)) : 0;
    let entryScale, entryFade;
    if (swell < 0.45) { entryScale = 1 + 0.65 * smooth(swell / 0.45); entryFade = 1; }
    else { const t = smooth((swell - 0.45) / 0.55); entryScale = 1.65 * (1 - t); entryFade = 1 - t; }
    const LIGHT = [0.3, 0.6, 0.9];
    for (let i = 0; i < 3; i++) {
      const lit = smooth((progress - (LIGHT[i] - 0.08)) / 0.10);
      dotEls[i].style.opacity = ((0.28 + 0.72 * lit) * entryFade).toFixed(3);
      dotEls[i].style.transform = "scale(" + (breath * entryScale).toFixed(3) + ")";
    }
    dotsBox.style.display = "flex";
    dotsBox.style.opacity = dotsVis.toFixed(3);
    dotsBox.style.transform = "translate3d(0," + y.toFixed(1) + "px,0)";
  }

  // ---- the beat: the app's own glow on the current line ----
  let beatTarget = 0, pulse = 0;
  function glowText(weight) {
    if (!glowOn || weight <= 0 || pulse < 0.01) return "";
    const a = Math.min(0.9, pulse * 0.95 * weight);
    return "0 0 " + Math.round(size * 0.45) + "px rgba(var(--glow)," + a.toFixed(3) + "), 0 0 " + Math.round(size * 0.18) +
           "px rgba(var(--glow)," + (a * 0.6).toFixed(3) + "), 0 2px 10px rgba(0,0,0,.6)";
  }

  let lastFrame = performance.now();
  function frame(now) {
    if (fakeNow === null) requestAnimationFrame(frame);
    const dt = Math.min(0.1, Math.max(0, (now - lastFrame) / 1000));
    lastFrame = now;
    if (!items.length) return;
    const pos = positionAt(now);
    const live = stateKey !== "" && lyr.key === stateKey;
    const idx = live ? lineIndex(pos) : -1;
    if (cur === -2) { cur = -3; setLine(idx, now); }
    else if (idx !== cur) setLine(idx, now);
    if (cur >= 0) paint(items[cur], pos);
    lastPos = pos;
    const wait = live ? waitingDots(pos) : null;

    // The break opens a gap under the line that has just been sung (the lines below move down to make room).
    const wantGap = wait && wait.kind === "gap" ? 1 : 0;
    if (wait && wait.kind === "gap") gapLine = wait.line;
    gapAmount += (wantGap - gapAmount) * (1 - Math.exp(-10 * dt));
    if (!wantGap && gapAmount < 0.005) { gapAmount = 0; gapLine = -1; }
    const quiet = compact && dotsVis > 0.02;       // a compact look shows only the dots while they are there

    const target = targetScroll();
    let distance = 0, lead = 0, t = 0;
    if (glideOn) {
      t = (now - glideAt) / 1000;
      if (t >= GLIDE + STAGGER * STAGGER_LINES) { glideOn = false; scroll = target; }
      else { distance = target - glideFrom; lead = spring(t); scroll = glideFrom + distance * lead; }
    } else scroll = target;

    pulse += (beatTarget - pulse) * (1 - Math.exp(-16 * dt));
    if (pulse < 0.001) pulse = 0;

    const k = 1 - Math.exp(-dt / ACTIVE_TAU);
    const f = focus();
    for (let i = 0; i < items.length; i++) {
      const it = items[i];
      const inWindow = i >= f - before && i <= f + after && live && !quiet;
      const visTarget = inWindow ? 1 : 0;
      if (it.vis === 0 && visTarget === 0) continue;
      it.vis += (visTarget - it.vis) * k;
      if (Math.abs(visTarget - it.vis) < 0.004) it.vis = visTarget;

      const aTarget = i === cur ? 1 : 0;
      if (it.active !== aTarget) {
        it.active += (aTarget - it.active) * k;
        if (Math.abs(aTarget - it.active) < 0.002) it.active = aTarget;
      }
      const bTarget = i === cur ? 0 : Math.min(MAX_BLUR, BLUR_PER_LINE * Math.abs(i - f));
      if (it.blur !== bTarget) {
        it.blur += (bTarget - it.blur) * k;
        if (Math.abs(bTarget - it.blur) < 0.02) it.blur = bTarget;
      }
      if (i === cur) stepEntry(it);

      // The cascade of the glide: lines below the current one set off a little later than the one above.
      let y = tops[i] + scroll;
      if (glideOn) {
        const delay = i <= cur ? 0 : STAGGER * Math.min(i - cur, STAGGER_LINES);
        y += distance * (spring(t - delay) - lead);
      }
      if (gapLine >= 0 && i > gapLine && !compact) y += gapPx() * gapAmount;
      const centre = y + heights[i] / 2;
      const fade = compact ? 1 : Math.min(1, Math.max(0, 1 - Math.abs(centre - stageH / 2) / (stageH * 0.42)));
      const opacity = (INACTIVE_OPACITY + (1 - INACTIVE_OPACITY) * it.active) * fade * it.vis;
      const scale = INACTIVE_SCALE + (1 - INACTIVE_SCALE) * it.active;
      const blur = Math.round(it.blur * 8) / 8;

      const w = it.written, s = it.box.style;
      const visible = opacity > 0.004;
      if (!visible) { if (w.shown !== false) { s.display = "none"; w.shown = false; } continue; }
      if (w.shown !== true) { s.display = "block"; w.shown = true; }
      const transform = "translate3d(0," + y.toFixed(2) + "px,0) scale(" + scale.toFixed(4) + ")";
      if (w.transform !== transform) { s.transform = transform; w.transform = transform; }
      const op = opacity.toFixed(3);
      if (w.opacity !== op) { s.opacity = op; w.opacity = op; }
      const filter = blur > 0.06 ? "blur(" + blur + "px)" : "none";
      if (w.filter !== filter) { s.filter = filter; w.filter = filter; }
      const origin = alignNow === "left" ? "0% 50%" : alignNow === "right" ? "100% 50%" : "50% 50%";
      if (w.origin !== origin) { s.transformOrigin = origin; w.origin = origin; }
      // The glow with the beat follows how current the line is, so it fades in on the new line and out on the old one.
      const shadow = glowText(smooth((it.active - 0.3) / 0.7));
      if (w.shadow !== shadow) { it.main.style.textShadow = shadow; w.shadow = shadow; }
    }
    stepDots(dt, pos, wait);
  }

  // ---- talking to Glowline ----
  let lastCover = -1;
  function setText(node, text) { if (node.textContent !== text) node.textContent = text; }

  async function loadLyrics(key) {
    if (loadingKey === key) return;
    loadingKey = key;
    try {
      const res = await fetch("/lyrics", { cache: "no-store" });
      const data = await res.json();
      if (data.key === key || key === "") build(data);
    } catch (e) {
    } finally {
      loadingKey = null;
    }
  }

  async function poll() {
    try {
      const res = await fetch("/state", { cache: "no-store" });
      const s = await res.json();
      setText(el("title"), s.title || "");
      setText(el("artist"), s.artist || "");
      el("track").style.opacity = s.title ? "" : "0";
      if (s.cover !== lastCover) {
        lastCover = s.cover;
        el("cover").src = "/cover?v=" + s.cover;
      }
      onState(s);
      const key = s.lk || "";
      if (key !== lyr.key) {
        if (key === "") build({ key: "", lines: [] });
        else loadLyrics(key);
      }
    } catch (e) {
      // Glowline is closed: retry silently.
    }
    setTimeout(poll, 150);
  }

  function listenToTheBeat() {
    if (!glowOn || typeof EventSource === "undefined") return;
    const source = new EventSource("/pulse");
    source.onmessage = e => { const v = parseFloat(e.data); beatTarget = isFinite(v) ? v : 0; };
    source.onerror = () => { beatTarget = 0; };
  }

  el("cover").onerror = () => { el("cover").style.visibility = "hidden"; };
  el("cover").onload = () => { el("cover").style.visibility = ""; };
  applyDesign(urlDesign || 1);
  if (q.get("debug") === "1") {
    window.__glowline = { onState, build, frame, setClock: v => { fakeNow = v; }, setBeat: v => { beatTarget = v; }, applyDesign };
  } else {
    poll();
    listenToTheBeat();
    requestAnimationFrame(frame);
  }
})();
</script>
</body>
</html>
""";
}
