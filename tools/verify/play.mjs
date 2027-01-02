// The verify run: start the packaged app as a player would, play whole games by clicking its page, and try to break
// it. Usage (see .claude/skills/verify/SKILL.md):
//   node tools/verify/play.mjs --app out/ui/MtgPlay.Ui.exe [--games 1] [--seed 0] [--decks frodo,dain] [--headed]
//                              [--only games|breaks|stops|rest] [--out out/verify]
// Exit 0: no fault. Exit 1: faults, listed in <out>/report.md with screenshots.
import { spawn, execFileSync } from "node:child_process";
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { createServer } from "node:net";
import { dirname, join, resolve } from "node:path";
import { launch, sleep, waits } from "./browser.mjs";

const arg = (name, fallback) => { const i = process.argv.indexOf("--" + name); return i < 0 ? fallback : process.argv[i + 1]; };
const flag = name => process.argv.includes("--" + name);
const APP = resolve(arg("app", "out/ui/MtgPlay.Ui.exe"));
const OUT = resolve(arg("out", "out/verify"));
const DECKS = arg("decks", "frodo,dain,slow_samurai,vrondiss").split(",");
const GAMES = Number(arg("games", "1")), SEED = Number(arg("seed", "0")), ONLY = arg("only", "all");
const PORT = Number(arg("port", "5199"));
const URL_ = "http://127.0.0.1:" + PORT;
mkdirSync(OUT, { recursive: true });

// ------------------------------------------------------------------ faults and notes
const faults = new Map();   // "kind|detail" -> { kind, detail, count, where }
let where = "start", page = null, shots = 0;
function fault(kind, detail) {
  // A hang: say whether the program or only the browser stopped answering.
  if (kind === "no answer" || kind === "stuck") {
    const at = where;
    fetch(URL_ + "/api/state", { signal: AbortSignal.timeout(10000) })
      .then(r => r.text()).then(t => note(at + ": after that " + kind + " fault the program answered, " + t.length + " bytes"),
        e => note(at + ": after that " + kind + " fault the program did not answer within 10 s: " + e.name));
  }
  detail = String(detail).split("\n").slice(0, 6).join("\n").slice(0, 600);
  const key = kind + "|" + detail.replace(/\d+/g, "#");
  const f = faults.get(key);
  if (f) { f.count++; return; }
  faults.set(key, { kind, detail, count: 1, where });
  console.log("FAULT [" + where + "] " + kind + ": " + detail);
  if (page && shots < 30) page.screenshot(join(OUT, "fault-" + (++shots) + ".png")).catch(() => {});
}
const notes = [];
const note = text => { notes.push(text); console.log(text); };

// A small seeded generator, so a run can be repeated click for click.
function random(seed) {
  let a = (seed + 1) * 0x9e3779b1 >>> 0;
  return () => { a = a + 0x6d2b79f5 >>> 0; let t = a; t = Math.imul(t ^ t >>> 15, t | 1); t ^= t + Math.imul(t ^ t >>> 7, t | 61); return ((t ^ t >>> 14) >>> 0) / 4294967296; };
}

// ------------------------------------------------------------------ the program
function start(extra = []) {
  const dll = APP.endsWith(".dll");
  const proc = spawn(dll ? "dotnet" : APP, [...(dll ? [APP] : []), ...extra], { stdio: ["ignore", "pipe", "pipe"], cwd: dirname(APP) });
  proc.text = "";
  proc.stdout.on("data", d => proc.text += d);
  proc.stderr.on("data", d => proc.text += d);
  proc.done = new Promise(ok => proc.on("exit", code => ok(code)));
  return proc;
}
const within = (promise, ms) => Promise.race([promise, sleep(ms).then(() => "still running")]);
async function up(url = URL_) {
  for (let i = 0; i < 300; i++) {
    try { if ((await fetch(url + "/api/state")).ok) return true; } catch { /* not yet */ }
    await sleep(100);
  }
  return false;
}
const state = async () => (await fetch(URL_ + "/api/state", { cache: "no-store" })).json();

// ------------------------------------------------------------------ reading the page, as a player sees it
const button = (scope, text) => `[...document.querySelectorAll(${JSON.stringify(scope)})].find(b => b.textContent.trim().startsWith(${JSON.stringify(text)}))`;
const nth = (selector, i) => `document.querySelectorAll(${JSON.stringify(selector)})[${i}]`;

const LOOK = `(() => {
  const t = e => e ? e.textContent.trim() : "";
  const all = s => [...document.querySelectorAll(s)];
  const list = s => all(s).map((e, i) => ({ i, text: t(e), disabled: !!e.disabled, dim: e.classList.contains("dim"), picked: e.classList.contains("picked"), done: e.classList.contains("pickdone") }));
  const prompt = document.querySelector("section.prompt");
  return {
    start: !!document.querySelector(".start .decks"),
    stopped: !!document.querySelector(".start h1") && /stopped/.test(t(document.querySelector(".start h1"))),
    over: t(document.querySelector(".over h2")),
    popup: !!document.querySelector(".over") && !document.querySelector(".over h2"),   // a card's text, opened by clicking its name
    overText: t(document.querySelector(".over .box")),
    menu: document.getElementById("menu").hidden ? [] : list("#menu button"),
    request: prompt ? prompt.dataset.request || null : null,
    ask: t(document.querySelector(".prompt .ask")) || t(prompt),
    hint: t(document.querySelector(".prompt .hint")),
    busy: typeof busy !== "undefined" && !!busy,
    quiet: typeof prompt_ === "function" && !!(prompt_() && prompt_().quiet),
    err: all(".prompt .err").map(t).join(" | "),
    buttons: list(".prompt .btns button"),
    loose: list(".you .stats .btns button"),
    offer: list(".card.offer"),
    sneak: typeof prompt_ === "function" && !!(prompt_() && (prompt_().options || []).some(o => o && o.sneak)),
    picked: list(".card.picked"),
    seats: list(".seat.offer"),
    pile: list(".pilechooser button"),
    stack: list("button.stackitem.offer"),
    text: document.body.innerText,
    ninja: typeof S !== "undefined" && !!(S && S.view && S.view.you && (S.view.you.hand || []).some(c => c.def === "leonardo_sewer_samurai")),
    wide: document.documentElement.scrollWidth - window.innerWidth,
  };
})()`;

// Page text that should never be there.
const BAD_TEXT = [/\bundefined\b/, /\bNaN\b/, /\[object /, /\bnull\b/, /cannot answer yet/, /sent something it should not/,
  /The game hit an error/, /Exception\b/, /#\d+\b.*Card #/, /Card #\d+/, /\b[a-z]+_[a-z][a-z_]*\b/, /\{"|":\[?"/, /\b(protection|landwalk|ward):\S/];
function readText(seen) {
  for (const re of BAD_TEXT) {
    const m = seen.text.match(re);
    if (m) fault("wrong text on the page", JSON.stringify(seen.text.slice(Math.max(0, m.index - 80), m.index + 80)));
  }
  if (seen.wide > 2) fault("page wider than the window", seen.wide + " pixels, during " + seen.ask);
}

/** Closes the resolve pop-up or a card's text, whichever is up. The end screen and a question box stay. */
async function uncover() {
  const close = `document.querySelector(".loopover .loopclose") || document.querySelector(".resolveover .oneatatime") || (document.querySelector(".over h2") ? null : document.querySelector(".over button"))`;
  return await page.click(close, "close the pop-up", { quiet: true, uncovered: true });
}

// ------------------------------------------------------------------ one click of play
const ENDED = /^(You won|.* won|A draw|Game stopped)$/;   // the end screen's heading
let slowestConcede = 0;
const asked = new Map();   // prompt heading -> times met, for the report
const met = head => asked.set(head, (asked.get(head) || 0) + 1);
const PREPARED = /\(the copy .+ prepared\)/;   // the button that casts a prepared creature's copy

async function step(rng, seen, stuck, passQuiet = false) {
  // The end screen is for playOn to read; its "New game" button is not a move (a game can end between two looks).
  if (ENDED.test(seen.over)) return false;
  const pick = list => list[Math.floor(rng() * list.length)];
  // An auto-pass can bring up a pop-up or the end screen after the look (it outlasts the settle): a click that finds
  // one new on the page is not a fault. A cover that was already there, or is neither of these, still is.
  const excused = async () => { const l = await page.eval(LOOK); return (!!l.over && !seen.over) || (l.popup && !seen.popup); };
  const click = (find, what) => page.click(find, what, { excused });
  if (seen.menu.length) {
    const good = seen.menu.filter(b => !b.dim);
    const sneaky = good.find(b => /with sneak/.test(b.text));
    if (sneaky) met("(clicked) a sneak cast");
    const copy = good.find(b => PREPARED.test(b.text));
    if (copy && !sneaky) met("(clicked) a prepared creature's copy");
    const b = sneaky ? sneaky : copy ? copy : good.length && rng() < 0.9 ? pick(good) : pick(seen.menu);
    return click(nth("#menu button", b.i), "menu line " + b.text);
  }
  // The stop count: a priority the server calls quiet is passed without drawing, so both settings play the same game.
  if (passQuiet && !seen.over && !seen.popup && /^(Your move|You may respond)/.test(seen.ask) && seen.quiet) {
    const pass = seen.buttons.find(b => !b.disabled && /^Pass/.test(b.text));
    if (!pass) return false;
    return click(nth(".prompt .btns button", pass.i), "button " + pass.text);
  }
  if (seen.popup) return click(button(".over button", "Close"), "Close (card text)");
  if (seen.pile.length) { met("(clicked) a pile of tokens"); const one = pick(seen.pile); return click(nth(".pilechooser button", one.i), "pile chooser " + one.text); }
  if (seen.over) {   // the "take no card?" question
    return click(button(".over button", rng() < 0.7 ? "Yes" : "Back") + ' || document.querySelector(".over button")', "question box");
  }
  const enabled = seen.buttons.filter(b => !b.disabled && b.text !== "Concede");
  const back = enabled.find(b => b.text === "Back");
  if (back && (stuck > 12 ? rng() < 0.5 : rng() < 0.02)) return click(nth(".prompt .btns button", back.i), "Back");
  const forward = enabled.filter(b => b.text !== "Back");
  const things = [
    ...seen.offer.map(c => ({ find: nth(".card.offer", c.i), what: "card " + c.text, dim: c.dim })),
    ...seen.picked.map(c => ({ find: nth(".card.picked", c.i), what: "picked card " + c.text, picked: true })),
    ...seen.seats.map(c => ({ find: nth(".seat.offer .seathead", c.i), what: "player", seat: true })),
    ...seen.stack.map(c => ({ find: nth("button.stackitem.offer", c.i), what: "stack item " + c.text })),
    ...seen.loose.filter(b => !b.disabled).map(b => ({ find: nth(".you .stats .btns button", b.i), what: "button " + b.text })),
  ];
  const press = b => click(nth(".prompt .btns button", b.i), "button " + b.text);
  // Refused: take a pick back, as a person would.
  const taken = seen.buttons.filter(b => b.picked && !b.disabled);
  // Too many picked (Confirm greys out), or refused: take a pick back, as a person would.
  const tooMany = seen.buttons.some(b => b.disabled && /\(\d+\)$/.test(b.text) && /^(Confirm|Discard|Put on the bottom|Take|Proliferate)/.test(b.text))
    && (seen.picked.length + taken.length > 1);
  if ((seen.err || tooMany) && (seen.picked.length || taken.length) && rng() < 0.6)
    return taken.length ? press(pick(taken)) : click(nth(".card.picked", pick(seen.picked).i), "picked card");
  const touch = o => click(o.find, o.what);
  const named = re => forward.find(b => re.test(b.text));

  const priority = /^(Your move|You may respond)/.test(seen.ask);
  if (priority) {
    const good = things.filter(o => !o.dim && !o.picked);
    const pass = named(/^Pass/);
    // The new questions are rare: a sneak offer and Strionic Resonator are taken when they are there.
    const rare = good.find(o => seen.sneak ? /Leonardo/.test(o.what) : /Strionic Resonator/.test(o.what));
    if (rare && stuck < 4 && rng() < 0.9) { if (seen.sneak) met("(clicked) a sneak cast"); return touch(rare); }
    // So are a prepared creature's copy, Summon: Yojimbo and the creature that gets prepared.
    const copy = good.find(o => PREPARED.test(o.what));
    if (copy && stuck < 4) { met("(clicked) a prepared creature's copy"); return touch(copy); }
    const finished = good.find(o => /Summon: Yojimbo|Lorehold Archivist/.test(o.what));
    if (finished && stuck < 4 && rng() < 0.9) return touch(finished);
    // Leonardo castable without sneak: pass, so the mana is still there when an attacker is unblocked.
    if (!seen.sneak && pass && stuck < 4 && good.some(o => /Leonardo/.test(o.what))) return press(pass);
    if (good.length && rng() < (stuck > 20 ? 0.2 : 0.85)) return touch(pick(good));
    if (things.length && rng() < 0.08) return touch(pick(things));
    if (pass) return press(pass);
  }
  if (named(/^Keep$/)) return press(rng() < 0.75 ? named(/^Keep$/) : named(/^Mulligan/));
  if (named(/^Tap for me/)) {
    const pay = named(/^Pay \(/);
    if (pay && rng() < 0.5) return press(pay);
    const sources = things.filter(o => !o.picked);
    if (sources.length && rng() < 0.3) return touch(pick(sources));
    return press(named(/^Tap for me/));
  }
  if (/^Declare/.test(seen.ask)) {
    const go = named(/^(Attack|Block|No attacks|No blocks)$/);
    // With Leonardo in hand, attack with one creature, so that sneak can be offered.
    if (seen.ninja && /^Declare attackers/.test(seen.ask) && stuck < 4) {
      // An attack button, else the player for the chosen creature, else a creature.
      const attack = forward.find(b => /^Attack/.test(b.text));
      if (attack) return press(attack);
      const to = things.find(o => o.seat) || things.find(o => !o.picked && !o.dim);
      if (to) return touch(to);
    }
    if (things.length && rng() < (stuck > 10 ? 0.2 : 0.7)) return touch(pick(things));
    if (named(/^Use the required/) && rng() < 0.5) return press(named(/^Use the required/));
    if (go) return press(go);
  }
  // The card picker has its own finish buttons (one per destination).
  const finish = forward.filter(b => b.done);
  const confirm = finish.length ? pick(finish) : named(/^(Confirm|Discard|Put on the bottom|Take|Keep the old|Done|Keep this order|Proliferate)/);
  const choices = [...things.filter(o => !o.picked), ...forward.filter(b => b !== confirm && !b.done).map(b => ({ find: nth(".prompt .btns button", b.i), what: "button " + b.text }))];
  if (confirm && (rng() < (stuck > 6 ? 0.8 : 0.35) || !choices.length)) return press(confirm);
  if (choices.length) return touch(pick(choices));
  if (things.length) return touch(pick(things));
  if (confirm) return press(confirm);
  return false;
}

/** Plays the game now on the page to its end by clicking. `meddle(n, seen)` may do something odd between clicks. */
async function playOn(rng, label, { maxClicks = 6000, meddle = null, passQuiet = false } = {}) {
  let stops = 0, clicks = 0, stuck = 0, last = "", idle = 0, lastErr = "", shot = false;
  for (;;) {
    await page.settle();
    const seen = await page.eval(LOOK);
    readText(seen);
    if (ENDED.test(seen.over)) {
      const s = await state();
      note(label + ": " + seen.over + " after " + clicks + " clicks, turn " + s.view.turn + ", engine rejections " + s.game.rejections);
      if (!/replays exactly/.test(seen.overText)) fault("replay check failed", seen.overText);
      if (/could not be written/.test(seen.overText)) fault("record not written", seen.overText);
      if (s.game.end.endedBy !== "won") note(label + ": ended by " + s.game.end.endedBy);
      await page.screenshot(join(OUT, label.replace(/\W+/g, "-") + "-end.png"));
      return { clicks, ended: true, stops, result: seen.over + ", turn " + s.view.turn };
    }
    if (seen.start || seen.stopped) { fault("the game left the table", "back on the start page mid-game; after " + clicks + " clicks"); return { clicks, ended: false }; }
    if (seen.err && seen.err !== lastErr) note(label + ": the page says: " + seen.err.slice(0, 200));
    lastErr = seen.err;
    if (!seen.request) {   // waiting, or an auto-pass about to happen
      if (++idle > 300) { fault("stuck", "no question for 30 s: " + seen.ask); return { clicks, ended: false }; }
      await sleep(100);
      continue;
    }
    idle = 0;
    if (/passing for you/.test(seen.hint)) { await sleep(200); const again = await page.eval(LOOK); if (again.request !== seen.request) continue; }
    stuck = seen.request === last ? stuck + 1 : 0;
    if (stuck === 0) {
      if (/^(Your move|You may respond)/.test(seen.ask) && !/passing for you/.test(seen.hint)) stops++;
      const head = seen.ask.replace(/\d+/g, "#").split(/ for | of /)[0].slice(0, 60);
      met(head);
      if (/\bchapter (IV|I{1,3})\b/.test(seen.text)) met("(on the page) a Saga showing its chapter");
    }
    last = seen.request;
    if (!shot && clicks > 80) { shot = true; await page.screenshot(join(OUT, label.replace(/\W+/g, "-") + "-mid.png")); }
    if (stuck === 80) {
      fault("stuck", "80 clicks did not get past: " + seen.ask + " / " + seen.hint + " / " + seen.err + " / buttons " + seen.buttons.map(b => b.text).join(", "));
      return { clicks, ended: false };
    }
    if (clicks >= maxClicks) { note(label + ": stopped after " + clicks + " clicks"); return { clicks, ended: false }; }
    if (meddle) await meddle(clicks, await page.eval(LOOK));
    let now = await page.eval(LOOK);
    if (passQuiet) {
      // One snapshot, and never a draw on a question the page is answering itself: rng draws must not depend on timing.
      if (/passing for you/.test(now.hint)) { await sleep(500); const later = await page.eval(LOOK); if (later.request !== now.request) continue; now = later; }
      if (now.busy || !now.request) continue;
    }
    await step(rng, now, stuck, passQuiet);
    clicks++;
  }
}

/** Back to the start page, the way a player gets there: concede a running game, then New game. */
async function toStart() {
  await page.goto(URL_);
  if (await page.eval(`!!document.querySelector(".start .decks")`)) return;
  if (!(await page.eval(LOOK)).over) {
    const began = Date.now();
    await page.click(button(".turnbar button", "Concede"), "Concede");
    await page.settle(300, 600000);
    const took = Math.round((Date.now() - began) / 1000);
    slowestConcede = Math.max(slowestConcede, took);
  }
  await page.click(button(".over button", "New game"), "New game");
}

async function newGame(deck, seed, { twice = false } = {}) {
  await toStart();
  const title = { dain: "Dain", frodo: "Frodo", slow_samurai: "Slow Samurai", vrondiss: "Vrondiss" }[deck];
  await page.click(button(".deck", title), "deck " + title);
  await page.click(`document.querySelector("#seed")`, "seed box");
  await page.eval(`document.querySelector("#seed").select()`);
  await page.type(String(seed));
  await page.click(button(".start button", "Start the game"), "Start the game", { twice });
  await page.settle(200);
  const s = await state();
  if (!s.game || s.game.end) { fault("start failed", deck + " seed " + seed); return false; }
  if (s.game.deck !== deck || s.game.seed !== seed) fault("wrong game started", "asked " + deck + " seed " + seed + ", got " + s.game.deck + " seed " + s.game.seed);
  if (s.game.opponents !== "bot-v1") fault("wrong opponents", "a new game plays against " + s.game.opponents + ", not bot-v1");
  return true;
}

// Play speed: at Step, until the computer players have moved; Next, Pause, Resume, a reload, then back to Instant.
const MOVES = `(() => {
  const bar = document.querySelector(".prompt.playing");
  const m = bar && bar.querySelector(".hint").textContent.match(/Move (\\d+) of (\\d+)/);
  return { at: m ? +m[1] : 0, of: m ? +m[2] : 0, answers: document.querySelectorAll(".card.offer, .seat.offer, button.stackitem.offer").length,
    speed: (document.querySelector(".speed.picked") || {}).dataset?.speed || null, stored: localStorage.getItem("speed") };
})()`;
async function speeds(rng) {
  const press = async (sel, what) => { await page.click(`document.querySelector(${JSON.stringify(sel)})`, what); await page.settle(200); };
  await press('button[data-speed="step"]', "Step");
  let at = null;
  for (let i = 0; i < 300 && !at; i++) {
    const m = await page.eval(MOVES);
    if (m.of - m.at >= 1) { at = m; break; }   // the moves between two questions are often only two
    if (m.of) { await press(".prompt .next", "Next"); continue; }
    const seen = await page.eval(LOOK);
    if (ENDED.test(seen.over)) break;
    if (seen.request) await step(rng, seen, 0); else await sleep(100);
    await page.settle(200);
  }
  if (!at) fault("play speed", "no run of computer moves was shown at Step");
  else {
    met("(clicked) the play speed, with moves shown");
    readText(await page.eval(LOOK));
    await page.screenshot(join(OUT, "move-shown.png"));
    if (at.answers) fault("play speed", at.answers + " answer buttons are on while a move is shown");
    await sleep(5000);
    if ((await page.eval(MOVES)).at !== at.at) fault("play speed", "Step moved on without Next");
    await press(".prompt .next", "Next");
    const next = await page.eval(MOVES);
    if (next.at <= at.at) fault("play speed", "Next did not show the next move: " + at.at + " then " + next.at);
    await press("button.pause", "Pause");
    await press('button[data-speed="fast"]', "Fast");
    await sleep(3000);
    if ((await page.eval(MOVES)).at !== next.at) fault("play speed", "Pause did not hold the move");
    await press("button.pause", "Resume");
    await sleep(2000);
    if ((await page.eval(MOVES)).at === next.at) fault("play speed", "Fast did not move on after Resume");
  }
  await press('button[data-speed="slow"]', "Slow");
  await page.reload();
  const after = await page.eval(MOVES);
  if (after.speed !== "slow") fault("play speed", "the choice was not remembered over a reload: " + after.speed + ", stored " + after.stored);
  await press('button[data-speed="instant"]', "Instant");
  if ((await page.eval(MOVES)).of) fault("play speed", "Instant still shows moves");
}

// ------------------------------------------------------------------ trying to break it
async function reportButton(label) {
  const before = page.dialogs.length;
  if (!(await page.click(button(".over button", "Report a bug") + " || " + button(".turnbar button", "Report a bug"), "Report a bug"))) return;
  await page.settle(300);
  const said = page.dialogs[before] || "";
  const m = said.match(/^Saved (\S+) in the (\S+) folder/);
  if (!m) { fault("bug report", label + ": the page said " + JSON.stringify(said)); return; }
  const file = join(dirname(APP), m[2], m[1]);
  if (!existsSync(file)) { fault("bug report", "the page names " + m[1] + " but it is not beside the program"); return; }
  const text = readFileSync(file, "utf8");
  const s = await state();
  if (!text.includes("Seed: " + s.game.seed) || !text.includes("Replay data")) fault("bug report", "no seed or replay data in " + m[1]);
  if (/[A-Za-z]:\\|\/Users\/|\/home\/|runneradmin/.test(text)) fault("bug report", "a path or a name in " + m[1]);
}

async function windowSizes(label) {
  await uncover();   // a pop-up would cover every button behind it
  for (const [w, h] of [[1920, 1080], [1366, 657], [1024, 640], [800, 600], [500, 700]]) {
    await page.send("Emulation.setDeviceMetricsOverride", { width: w, height: h, deviceScaleFactor: 1, mobile: false });
    await sleep(100);
    const seen = await page.eval(LOOK);
    if (seen.wide > 2) fault("page wider than the window", w + "x" + h + ": " + seen.wide + " pixels too wide");
    // Every answer button and offered card must still be reachable at this size.
    const reach = await page.eval(`(() => [...document.querySelectorAll(".prompt .btns button, .card.offer, .turnbar button")].filter(e => {
      e.scrollIntoView({ block: "center", inline: "nearest" });
      const r = e.getBoundingClientRect();
      const hit = (x, y) => { const h = document.elementFromPoint(x, y); return !!h && (h === e || e.contains(h)); };
      // A card under another in a land pile shows only its name strip and left edge, narrower than the nine points reach.
      const n = e.querySelector(".nm")?.getBoundingClientRect();
      if (n && hit(n.left + 4, n.top + n.height / 2)) return false;
      return ![0.5, 0.15, 0.85].some(fx => [0.5, 0.15, 0.85].some(fy => hit(r.left + r.width * fx, r.top + r.height * fy)));
    }).map(e => e.textContent.trim().slice(0, 40)))()`);
    if (reach.length) fault("cannot be clicked", "at " + w + "x" + h + ": " + reach.join(" / "));
    await page.screenshot(join(OUT, label + "-" + w + "x" + h + ".png"));
    await page.eval(`window.scrollTo(0, 0)`);
  }
  await page.send("Emulation.setDeviceMetricsOverride", { width: 1280, height: 800, deviceScaleFactor: 1, mobile: false });
}

async function lists() {
  await page.click(button(".turnbar button, .start button", "Known problems"), "Known problems");
  if (!(await page.eval(`!!document.querySelector(".over .listbox.missing")`))) return fault("list", "Known problems showed nothing");
  await page.screenshot(join(OUT, "cards-not-working.png"));
  await page.click(button(".over button", "Close"), "Close (known problems)");
  if (await page.eval(`!!document.querySelector(".over")`)) fault("list", "Close left the list open");
}

/** Clicks anywhere at all, as a child or a cat would. Concede and Quit are fenced off; they have their own tries. */
async function mash(rng, times) {
  for (let i = 0; i < times; i++) {
    const at = await page.eval(`({ w: window.innerWidth, h: window.innerHeight })`);
    const x = Math.floor(rng() * at.w), y = Math.floor(rng() * at.h);
    const fenced = await page.eval(`(() => { const h = document.elementFromPoint(${x}, ${y}); const b = h && h.closest("button"); return !!b && /^(Concede|Quit|Report a bug|New game)/.test(b.textContent.trim()); })()`);
    if (fenced) continue;
    await page.mouse(x, y, rng() < 0.2 ? 2 : 1);
    if (rng() < 0.05) await page.key("Escape", "Escape", 27);
    if (rng() < 0.05) await page.key("Tab", "Tab", 9);
    if (rng() < 0.05) {   // Tab can leave the focus on a fenced button: Enter must not press those either
      await page.eval(`(() => { const b = document.activeElement; if (b && b.tagName === "BUTTON" && /^(Concede|Quit|Report a bug|New game)/.test(b.textContent.trim())) b.blur(); })()`);
      await page.key("Enter", "Enter", 13, "\r");
    }
  }
  await page.settle(300);
}

async function breaks(browser) {
  const rng = random(SEED + 77);
  where = "start page";
  await toStart();
  await page.screenshot(join(OUT, "start-page.png"));
  await lists();
  // Odd seeds typed into the box.
  for (const typed of ["-5", "2.7", "abc", "", "99999999999999999999", "1e30", "9007199254740993"]) {
    where = "seed box " + JSON.stringify(typed);
    await toStart();
    await page.click(`document.querySelector("#seed")`, "seed box");
    await page.eval(`document.querySelector("#seed").select()`);
    if (typed) await page.type(typed); else await page.key("Delete", "Delete", 46);
    const shown = await page.eval(`document.querySelector("#seed").value`);
    await page.click(button(".start button", "Start the game"), "Start the game");
    await page.settle(300);
    const s = await state();
    if (!s.game) fault("seed box", "typing " + JSON.stringify(typed) + ": Start the game did nothing and said nothing");
    else {
      note("seed box: typed " + JSON.stringify(typed) + " (box shows " + JSON.stringify(shown) + "), game seed " + s.game.seed);
    }
  }
  where = "double click on Start";
  await newGame("frodo", SEED, { twice: true });
  where = "window sizes";
  await windowSizes("start-of-game");
  where = "reload";
  let repeatTried = false;
  const meddle = async (n, seen) => {
    // Repeat, from a priority: the pop-up opens, says what can be repeated or why nothing can, and closes with nothing changed.
    // Not where a pass is about to be made for you: closing the pop-up would then rightly pass and change the table.
    if (!repeatTried && n >= 30 && await page.eval(`!!document.querySelector(".prompt .repeat") && !document.querySelector(".over") && !/passing for you/.test(document.querySelector(".prompt .hint")?.textContent || "")`)) {
      repeatTried = true;
      where = "the repeat button";
      const before = (await state()).view;
      await page.click(`document.querySelector(".prompt .repeat")`, "Repeat");
      for (let i = 0; i < 20; i++) { await page.settle(500); if (await page.eval(`!!document.querySelector(".loopover")`)) break; }
      const head = await page.eval(`document.querySelector(".loopover h2")?.textContent || ""`);
      readText(await page.eval(LOOK));
      if (!head) fault("repeat", "pressing Repeat opened nothing; the prompt says: " + (await page.eval(`document.querySelector(".prompt")?.textContent || ""`)));
      else {
        note("repeat pop-up: " + head);
        await page.click(`document.querySelector(".loopover .loopclose")`, "Close the repeat pop-up");
        await page.settle(500);
        if (await page.eval(`!!document.querySelector(".loopover")`)) fault("repeat", "Close left the pop-up up");
        if (JSON.stringify(before) !== JSON.stringify((await state()).view)) fault("repeat", "looking at what can be repeated changed the table");
      }
    }
    if (n === 25) { where = "report a bug mid-game"; await reportButton("mid-game"); where = "lists mid-game"; await lists(); }
    if (n === 40) {
      where = "reload mid-game";
      // The page may be about to pass for the player (150 ms after it draws the question). Read the table only once it
      // has been quiet for longer than that, or the pass lands between the two reads.
      for (let i = 0; i < 20; i++) { await page.settle(500); if (!/passing for you/.test((await page.eval(LOOK)).hint)) break; }
      const before = (await state()).view;
      await page.reload();
      const after = (await state()).view;
      if (JSON.stringify(before) !== JSON.stringify(after)) {
        const keys = Object.keys(before).filter(k => JSON.stringify(before[k]) !== JSON.stringify(after[k]));
        fault("reload changed the game", "the table differs after a reload in: " + keys.join(", ") + "; turn " + before.turn + " then " + after.turn);
      }
    }
    if (n === 60) { where = "clicking everywhere"; await mash(rng, 250); await page.eval(`if (typeof setSpeed === "function") { if (paused) togglePause(); setSpeed("instant"); }`); }
    if (n === 75) { where = "play speed"; await speeds(rng); }
    if (n === 90) {
      where = "double clicks";
      for (let i = 0; i < 8; i++) {
        const s2 = await page.eval(LOOK);
        const b = s2.buttons.find(b => !b.disabled && /^(Pass|Keep|Tap for me|No attacks|No blocks|Yes|Confirm|Done)/.test(b.text));
        if (b) await page.click(nth(".prompt .btns button", b.i), "double click " + b.text, { twice: true });
        else await step(rng, s2, 0);
        await page.settle(300);
        readText(await page.eval(LOOK));
      }
    }
    if (n === 110) {
      // Double-clicking the program again opens a second window on the running game; then the first is out of date.
      where = "a second window";
      const first = page;
      page = await browser.page(URL_, fault);
      page.uncover = uncover;
      for (let i = 0; i < 6; i++) { await step(rng, await page.eval(LOOK), 0); await page.settle(300); }
      const second = page;
      page = first;
      // Switch back as a person does: the window comes to the front and catches up before anything on it is read.
      // Without this the first click's own focus redraws the page under it and the menu it opened goes.
      await page.send("Page.bringToFront");
      await page.eval(`window.dispatchEvent(new Event("focus"))`);
      await sleep(1000);
      await page.settle(500);
      for (let i = 0; i < 4; i++) {
        await step(rng, await page.eval(LOOK), 0);
        await page.settle(300);
        readText(await page.eval(LOOK));
      }
      await second.send("Page.close").catch(() => {});
    }
    where = "break game";
    if (n === 150) { where = "window sizes mid-game"; await windowSizes("mid-game"); where = "break game"; }
  };
  where = "break game";
  await playOn(rng, "break game", { meddle, maxClicks: 1500 });

  where = "concede";
  if (await newGame("vrondiss", SEED + 1)) {
    for (let i = 0; i < 12; i++) { await step(rng, await page.eval(LOOK), 0); await page.settle(); }
    const began = Date.now();
    await page.click(button(".turnbar button", "Concede"), "Concede");
    await page.settle(1000, 600000);
    slowestConcede = Math.max(slowestConcede, Math.round((Date.now() - began) / 1000));
    const seen = await page.eval(LOOK);
    readText(seen);
    const s = await state();
    if (!s.game.end) fault("concede", "the game did not end; the page asks: " + seen.ask);
    else {
      note("concede: " + seen.over);
      await reportButton("after conceding");
      await page.click(button(".over button", "New game"), "New game");
      if (!(await page.eval(LOOK)).start) fault("new game", "New game did not show the start page");
      await page.reload();
      if (!(await page.eval(LOOK)).start) fault("new game", "after New game a reload shows the finished game again");
    }
  }

  where = "second start of the program";
  const again = start(["--no-browser", "--port", String(PORT)]);
  const code = await within(again.done, 20000);
  if (code !== 0) { fault("second start", "starting the program again while it runs: " + code + " " + again.text); again.kill(); }
}

async function quitting() {
  where = "quit";
  await newGame("slow_samurai", SEED + 2);
  page.acceptDialogs = false;
  await page.click(button(".turnbar button", "Quit"), "Quit");
  if (!(await up())) fault("quit", "answering No to 'Quit now?' still stopped the program");
  page.acceptDialogs = true;
  await page.click(button(".turnbar button", "Quit"), "Quit");
  await sleep(1500);
  const seen = await page.eval(LOOK);
  if (!seen.stopped) fault("quit", "the page does not say the game has stopped");
}

/** One whole game twice on the same seed, "Only stop when something is happening" off and then on: how often the
 *  game stopped for priority each time. Auto-pass is on both times (its default). */
async function stopCount(deck, seed) {
  const runs = [];
  for (const setting of ["off", "on"]) {
    where = "stop count, toggle " + setting;
    await page.goto(URL_);
    await page.eval(`localStorage.setItem("onlyHappening", ${JSON.stringify(setting)})`);
    if (!(await newGame(deck, seed))) return;
    const run = await playOn(random(seed), where, { passQuiet: true });
    if (!run.ended) return fault("stop count", "the game with the toggle " + setting + " did not end");
    runs.push(run);
  }
  await page.eval(`localStorage.removeItem("onlyHappening")`);
  const [off, on] = runs;
  note("priority stops, " + deck + " seed " + seed + ": " + off.stops + " with the toggle off (" + off.result + "), " + on.stops + " with it on (" + on.result + ")");
  if (off.result !== on.result) note("stop count: the two games ended differently, so the counts are not of one game");
  if (on.stops >= off.stops) fault("stop count", "the toggle did not reduce the stops: " + off.stops + " off, " + on.stops + " on");
}

// ------------------------------------------------------------------ Windows only: the start a double-click does
async function doubleClickStart() {
  if (process.platform !== "win32") return note("not on Windows: the double-click start and its window are not checked");
  where = "double-click start";
  const ps = command => execFileSync("powershell", ["-NoProfile", "-Command", command], { encoding: "utf8" });
  const edges = () => ps("Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | Where-Object { $_.CommandLine -like '*--app=http://127.0.0.1:5170*' } | ForEach-Object { $_.ProcessId }").trim();
  const windows = () => ps("Get-Process | Where-Object { $_.MainWindowTitle } | ForEach-Object { $_.ProcessName + ': ' + $_.MainWindowTitle }").split(/\r?\n/).filter(Boolean);
  const before = new Set(windows());   // the runner has windows of its own
  ps("Start-Process explorer.exe -ArgumentList '\"" + APP + "\"'");
  const url = "http://127.0.0.1:5170";
  if (!(await up(url))) return fault("double-click start", "no page at " + url + " 30 s after starting the program from Explorer");
  for (let i = 0; i < 60 && !edges(); i++) await sleep(500);
  if (!edges()) fault("double-click start", "no Edge window with --app=" + url + " appeared");
  await sleep(5000);
  try {
    ps("Add-Type -AssemblyName System.Windows.Forms,System.Drawing; $b=[System.Windows.Forms.SystemInformation]::VirtualScreen; $i=New-Object System.Drawing.Bitmap $b.Width,$b.Height; " +
      "$g=[System.Drawing.Graphics]::FromImage($i); $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $i.Save('" + join(OUT, "desktop-after-double-click.png") + "')");
  } catch (e) { note("no desktop picture: " + String(e.message).split("\n")[0]); }
  const opened = windows().filter(w => !before.has(w));
  note("windows opened by the double-click:\n" + opened.join("\n"));
  const extra = opened.filter(w => !w.startsWith("msedge:"));
  if (extra.length) fault("double-click start", "a window opened besides the game: " + extra.join(" / "));
  await fetch(url + "/api/quit", { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}" });
  await sleep(1000);
  if (edges()) ps("Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }");
}

async function portTaken() {
  where = "port taken";
  const other = createServer(s => s.end("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"));
  await new Promise(ok => other.listen(PORT, "127.0.0.1", ok));
  const app = start(["--no-browser", "--port", String(PORT)]);
  const code = await within(app.done, 20000);
  if (code !== 1 || !/Another program uses the port/.test(app.text)) { fault("port taken", "exit " + code + ": " + app.text.slice(-300)); app.kill(); }
  other.close();
}

// ------------------------------------------------------------------ the run
if (!existsSync(APP)) { console.error("no program at " + APP); process.exit(2); }
let server = null, browser = null;
try {
  if (ONLY !== "games") {   // "games" is verify-windows' second job: the two starts run once, in its "rest" job
    await doubleClickStart();
    await portTaken();
  }
  where = "start";
  server = start(["--no-browser", "--port", String(PORT)]);
  if (!(await up())) throw new Error("the program did not start: " + server.text);
  browser = await launch({ headed: flag("headed") });
  page = await browser.page(URL_, fault);
  page.uncover = uncover;
  if (ONLY === "all" || ONLY === "stops" || ONLY === "rest") await stopCount(DECKS[0], SEED);
  if (ONLY === "all" || ONLY === "games") {
    for (let g = 0; g < GAMES; g++) {
      const deck = DECKS[g % DECKS.length], seed = SEED + g, label = "game " + deck + " seed " + seed;
      where = label;
      const began = Date.now();
      if (!(await newGame(deck, seed))) continue;
      const r = await playOn(random(seed), label);
      if (!r.ended) fault("game not finished", label + " after " + r.clicks + " clicks");
      else await reportButton("end screen");
      note(label + ": " + Math.round((Date.now() - began) / 1000) + " s");
    }
  }
  if (ONLY !== "games" && ONLY !== "stops") await breaks(browser);
  await quitting();
  const code = await within(server.done, 20000);
  if (code !== 0) fault("quit", "the program did not stop after Quit: " + code);
} catch (e) {
  fault("the run itself failed", e.stack || e.message);
  if (page) await page.screenshot(join(OUT, "run-failed.png")).catch(() => {});
} finally {
  if (browser) await browser.close();
  if (server && server.exitCode === null) server.kill();
}
const tail = server ? server.text.trim().split("\n").filter(l => /exception|error|fail/i.test(l)).slice(0, 20) : [];
if (tail.length) fault("program output", tail.join("\n"));
const reports = existsSync(join(dirname(APP), "bug-reports")) ? readdirSync(join(dirname(APP), "bug-reports")).length : 0;
writeFileSync(join(OUT, "report.md"), [
  "# Verify run", "", faults.size + " fault(s).", "",
  ...[...faults.values()].map(f => "- **" + f.kind + "** (" + f.where + (f.count > 1 ? ", ×" + f.count : "") + "): " + f.detail.replace(/\n/g, " ")),
  "", "## Notes", ...notes.map(n => "- " + n.replace(/\n/g, "\n  ")),
  "- bug reports saved: " + reports,
  "- slowest Concede: " + slowestConcede + " s",
  "- longest wait for the computer players after a click: " + (waits.longest / 1000).toFixed(1) + " s",
  "", "## Questions the page asked", ...[...asked].sort((a, b) => b[1] - a[1]).map(([k, n]) => "- " + n + " × " + k), "",
].join("\n"));
console.log("RESULT " + faults.size + " fault(s); " + join(OUT, "report.md"));
process.exit(faults.size ? 1 : 0);
