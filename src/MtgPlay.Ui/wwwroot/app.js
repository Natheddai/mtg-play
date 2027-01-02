// MTG play, the human seat's page. Hand-written, no framework, nothing loaded from outside this machine.
// It shows what GET /api/state gives (seat 0's own view) and answers the pending request only with options that
// request lists (POST /api/answer with option indices). It holds no game logic: legality, costs and combat are the
// engine's; a rejected answer shows the engine's reason.
"use strict";

const app = document.getElementById("app");
const menu = document.getElementById("menu");

let S = null;               // the last /api/state body
let sel = fresh(-1);        // the selection for the pending request
let gone = false;          // Quit was pressed
let note = null;            // a message from the page itself (a stopped mana plan, a page error)
let busy = false;
let autoPass = localStorage.getItem("autoPass") !== "off";  // pass for the user when the engine offers nothing to do
let onlyHappening = localStorage.getItem("onlyHappening") === "on";  // pass unless something is happening (the server's quiet)
let chosenDeck = null, chosenSeed = null, chosenOpponents = null;
// A new game starts on a fresh seed; it is shown, and can be typed over to play the same deal again.
let largeText = localStorage.getItem("largeText") === "on";
document.documentElement.classList.toggle("large", largeText);
function toggleLarge() {
  largeText = !largeText;
  localStorage.setItem("largeText", largeText ? "on" : "off");
  document.documentElement.classList.toggle("large", largeText);
  render();
}
const freshSeed = () => Math.floor(Math.random() * 1e9);
const OPPONENT_TITLES = { "bot-v1": ["Normal", "they play to win"], "bot-hard": ["Hard", "they try moves ahead"], "random-2": ["Easy", "they choose at random"] };

function fresh(requestId) { return { requestId, picks: [], pairs: [], armed: null, query: "", showAll: false, focused: false, full: false }; }

const DECK_TITLES = { dain: "Dain", frodo: "Frodo", slow_samurai: "Slow Samurai", vrondiss: "Vrondiss" };
const STEP_NAMES = { Untap: "untap step", Upkeep: "upkeep", Draw: "draw step", Main1: "first main phase",
  BeginningOfCombat: "beginning of combat", DeclareAttackers: "declare attackers", DeclareBlockers: "declare blockers",
  FirstStrikeDamage: "first-strike damage", CombatDamage: "combat damage", EndOfCombat: "end of combat",
  Main2: "second main phase", End: "end step", Cleanup: "cleanup" };
const PASS_WORDS = { Upkeep: "go to draw step", Draw: "go to main phase", Main1: "go to combat",
  BeginningOfCombat: "go to attackers", DeclareAttackers: "go to blockers", DeclareBlockers: "go to damage",
  FirstStrikeDamage: "go to damage", CombatDamage: "end combat", EndOfCombat: "go to second main phase",
  Main2: "go to end step", End: "end the turn", Cleanup: "end the turn" };
const COLOR_LETTER = { White: "W", Blue: "U", Black: "B", Red: "R", Green: "G", Colorless: "C" };

// ------------------------------------------------------------------ server calls
let shown = "";   // the server's state as this page last drew it
async function load(onlyIfChanged) {
  if (!onlyIfChanged) hideMenu();
  const r = await fetch("/api/state", { cache: "no-store" });
  const text = await r.text();
  if (gone) return;   // Quit was pressed while this was on its way: keep the last page
  if (onlyIfChanged && (text === shown || busy || playing)) return;   // nothing new: leave the page, and an open menu, alone
  if (onlyIfChanged) hideMenu();
  shown = text;
  const before = S && S.play;
  S = JSON.parse(text);
  nameSeats(S);
  // Another version took over the address while this window stayed open: load its page.
  if (before && S.play !== before) return location.reload();
  stopPlaying();
  const moves = takeMoves();
  const p = prompt_();
  if (!p || p.requestId !== sel.requestId) {
    sel = fresh(p ? p.requestId : -1);
    // DeclareAttackers: the engine's suggested attack starts filled in, to be changed or sent.
    // Scry starts as the library is: everything on top, in order.
    if (p && p.mode === "scry") sel.pairs = p.options.map(o => [o.i]);
    if (p && p.mode === "attack" && p.suggested) sel.pairs = p.suggested.map(q => q.slice());
  }
  noteResolve();
  if (moves.length) return startPlaying(moves);
  if (!resolvingOnScreen()) render();
  maybeAutoPass();
}
// The engine's words call the players "P0" to "P3" (the seat): the page says the deck's name, or "you". Only what is shown
// changes; the game and its records keep the engine's words.
const SEAT_WORDS = new Set(["description", "sentence", "t"]);
function nameSeats(state) {
  if (!state.game || !state.view) return;
  const me = state.view.you.seat;
  const title = i => DECK_TITLES[state.game.seatDecks[i]] || state.game.seatDecks[i] || "Player " + (i + 1);
  const say = text => text.replace(/\bP([0-3])\b(['’]s)?/g, (all, n, owns, at) => {
    const seat = Number(n);   // the engine's "P0" is the first seat
    const word = seat === me ? (owns ? "your" : "you") : title(seat) + (owns ? "’s" : "");
    return at === 0 ? cap(word) : word;
  });
  const walk = x => {
    if (Array.isArray(x)) x.forEach(walk);
    else if (x && typeof x === "object") for (const [k, v] of Object.entries(x)) {
      if (typeof v === "string") { if (SEAT_WORDS.has(k)) x[k] = say(v); } else walk(v);
    }
  };
  walk(state);
}
// Auto-pass: when the engine offers only Pass, mana abilities, or things it marks unpayable (the server's nothingToDo);
// with "Only stop when something is happening" also when the server calls the moment quiet. It only ever passes.
// Skip until my turn: the turn it was pressed in, or null. It only ever passes, and ends at the first question that
// is not a plain priority pass, at a stack item the server marks (skipStops), and when your next turn starts. An item
// stops it once: pressed again, it goes past that item.
let skipFrom = null, skipWhy = null, skipSeen = new Set();
const newStops = p => (p.skipStops || []).filter(s => !skipSeen.has(s.sid));
const skipStops = p => !p || p.kind !== "PriorityActionRequest" ? "you have a choice to make" : p.mustAct ? "you must do something before you can pass" : newStops(p).length ? newStops(p)[0].why : null;
function startSkip() { skipFrom = view().turn; skipWhy = null; render(); maybeAutoPass(); }
function stopSkip(why) { skipFrom = null; skipWhy = why || null; render(); }
function passesForYou(p) {
  return !!p && !p.mustAct && p.kind === "PriorityActionRequest" && ((autoPass && p.nothingToDo) || (onlyHappening && p.quiet && !note));
}
function maybeAutoPass() {
  if (playing || paused || loopOpen(prompt_())) return;
  if (S.resolving) return pumpResolve();
  const p = prompt_();
  if (skipWhy && (!S.game || S.game.end)) skipWhy = null;
  if (skipFrom !== null && (!S.game || S.game.end)) stopSkip();
  if (skipFrom !== null && p) {
    const v = view();
    // A turn before the one it was pressed in is a new game.
    if (v.turn < skipFrom || (v.activePlayer === v.you.seat && v.turn > skipFrom)) stopSkip();
    else {
      const why = S.game.lastRejection || note ? "something went wrong" : skipStops(p);
      if (why) {
        if (p.kind === "PriorityActionRequest" && why === skipStops(p)) for (const s of newStops(p)) skipSeen.add(s.sid);
        stopSkip("Stopped skipping: " + why + ".");
      }
    }
  }
  // A run on top (ruling PLAY-2027-01-01-resolve-all): never passed one by one for you. "Always" and skipping resolve it
  // with the same stops; otherwise the pop-up, or your own passes.
  if (S.run && p && p.kind === "PriorityActionRequest") {
    const held = S.run.ids.some(i => heldRun.has(i));
    if (S.game && !S.game.end && !S.game.lastRejection && (skipFrom !== null ? !skipStops(p) : S.run.always && !held && !popForced))
      startResolve(S.run.count);
    return;
  }
  const passes = q => skipFrom !== null ? !skipStops(q) : passesForYou(q);
  if (!passes(p) || (S.game && (S.game.end || S.game.lastRejection))) return;
  const pass = p.options.find(o => o.action === "Pass");
  if (!pass) return;
  setTimeout(() => {
    const q = prompt_();
    if (passes(q) && !busy && !paused && !loopOpen(q) && q.requestId === p.requestId) answer([pass.i]);
  }, 150);
}
// ------------------------------------------------------------------ resolve all (ruling PLAY-2027-01-01-resolve-all)
// The program passes for you, a slice at a time, and says why it stopped; the page only asks it to go on, and Stop.
let resolveStop = false, resolveTimer = null;
let dismissed = new Set(), heldRun = new Set(), popForced = false;   // stack ids: "one at a time", and stopped by you
let popNumber = "", popAlways = false, popFor = -1, resolveGame = null;
function noteResolve() {
  if (!S.game) return;
  if (resolveGame !== S.game.id) { resolveGame = S.game.id; dismissed = new Set(); heldRun = new Set(); popForced = false; resolveStop = false; }
  const why = S.stopped && S.stopped.why;
  // Stopped by you, at the number you asked for, or where you must act first: the rest waits, also under "always".
  if (why === "must") skipFrom = null;   // or skipping would start the same run again, without end
  if (S.run && (why === "stop" || why === "done" || why === "must")) for (const i of S.run.ids) { dismissed.add(i); heldRun.add(i); }
}
// While a run resolves the table stays as it is and only the counts move: a redraw would replace the Stop button between
// your press and your release, and no click would happen.
function resolvingOnScreen() {
  const bar = app.querySelector(".prompt.resolving");
  if (!bar || !S.resolving || !S.game || bar.dataset.run !== S.game.id + " " + S.resolving.def) return false;
  INDEX = null;
  bar.querySelector(".hint").textContent = resolvedSoFar();
  const line = app.querySelector(".runline .nm");
  if (line && S.run) line.textContent = nameOf(S.run.def) + " ×" + big(S.run.count);
  return true;
}
const resolvedSoFar = () => big(S.resolving.done) + " of " + big(S.resolving.count) + " done.";
async function resolveCall(body) {
  if (busy) return;
  busy = true; note = null;
  try {
    const res = await post("/api/resolve", body);
    if (!res.ok && res.error) note = "The page sent something it should not have: " + res.error;
    if (res.stale) note = STALE;
    if (res.crashed) note = CRASHED;
    await load();
  } finally { busy = false; }
  maybeAutoPass();
}
function pumpResolve() {
  if (resolveTimer) return;
  resolveTimer = setTimeout(() => {
    resolveTimer = null;
    if (!S.resolving || paused) return;
    const body = resolveStop ? { stop: true } : {};
    resolveStop = false;
    resolveCall(body);
  }, 0);
}
function startResolve(n, always) {
  const p = prompt_();
  popForced = false;
  resolveStop = false;
  resolveCall({ requestId: p.requestId, count: n, always: !!always });
}
async function setAlways(def, on) {
  await post("/api/always", { def, on });
  await load();
  // While a run resolves the page is not redrawn (resolvingOnScreen), so the run line is replaced by itself.
  const line = app.querySelector(".runline");
  if (line && S.run) line.replaceWith(runLine());
}
const big = n => n.toLocaleString("en-US");
const whose = c => c === view().you.seat ? "your" : seatName(c) + "’s";
function popDue(p) {
  return !!S.run && !!S.run.all && !S.resolving && !playing && !S.game.end && !S.game.lastRejection && skipFrom === null
    && !!p && p.kind === "PriorityActionRequest" && (popForced || (!S.run.always && S.run.ids.some(i => !dismissed.has(i))));
}
// The engine's preview in sentences. Only the numbers it gives; nothing is worked out here.
function outcomeLines(o) {
  const me = view().you.seat;
  const lines = [];
  const who = s => s === me ? "you" : seatName(s);
  const does = (s, mine, theirs) => s === me ? "you " + mine : seatName(s) + " " + theirs;
  for (const x of o.players) {
    const own = x.seat === me ? "your" : seatName(x.seat) + "’s";
    if (x.life[0] !== x.life[1]) lines.push(does(x.seat, "go", "goes") + " from " + big(x.life[0]) + " to " + big(x.life[1]) + " life");
    if (x.poison[0] !== x.poison[1]) lines.push(does(x.seat, "go", "goes") + " from " + big(x.poison[0]) + " to " + big(x.poison[1]) + " poison counters");
    if (x.hand[0] !== x.hand[1]) lines.push(own + " hand goes from " + big(x.hand[0]) + " to " + big(x.hand[1]) + " cards");
    if (x.library[0] !== x.library[1]) lines.push(own + " library goes from " + big(x.library[0]) + " to " + big(x.library[1]) + " cards");
    if (x.lose) lines.push(does(x.seat, "lose", "loses") + " the game (" + x.lose + ")");
  }
  for (const g of o.gained) lines.push(does(g.controller, "get", "gets") + " " + big(g.count) + " × " + g.name + (g.token ? " (token)" : ""));
  for (const g of o.lost) lines.push(big(g.count) + " × " + g.name + " of " + who(g.controller) + (g.count === 1 ? " leaves" : " leave") + " the battlefield");
  for (const c of o.counters) lines.push((c.count > 1 ? big(c.count) + " × " : "") + c.name + " (" + whose(c.controller) + "): " + c.kind + " counters go from " + big(c.n[0]) + " to " + big(c.n[1]) + (c.count > 1 ? " on each" : ""));
  return lines;
}
function resolvePopup() {
  const run = S.run, p = prompt_(), name = nameOf(run.def);
  if (popFor !== p.requestId) { popFor = p.requestId; popNumber = String(Math.min(10, run.count)); popAlways = run.always; }
  const trigger = run.kind === "TriggeredAbility";
  const each = run.each.complete ? outcomeLines(run.each) : [];
  const top = view().stack[view().stack.length - 1];
  const all = outcomeLines(run.all);
  const waiting = run.all.waiting.map(w => w.name + " ×" + big(w.count) + " (" + whose(w.controller) + ")");
  const total = [];
  if (run.all.complete) total.push(el("p", { class: "result" }, "If they all resolve: " + (all.length ? all.join("; ") + "." : "no change to anyone’s life, cards, permanents or counters.")));
  else {
    total.push(el("p", { class: "result warnline" }, "⚠ The full result can’t be worked out. " + run.all.reasons.map(r => r.t).join(" ")));
    if (run.all.resolved > 0) total.push(el("p", { class: "result" }, "Counting the first " + big(run.all.resolved) + " only: " + (all.length ? all.join("; ") + "." : "no change to anyone’s life, cards, permanents or counters.")));
  }
  if (waiting.length) total.push(el("p", {}, "Sets off more, not counted above: " + waiting.join(", ") + "."));
  const close = () => { popForced = false; for (const i of run.ids) dismissed.add(i); render(); maybeAutoPass(); };
  const go = n => { for (const i of run.ids) dismissed.add(i); startResolve(n, popAlways); };
  const some = () => { const n = Math.floor(Number(popNumber)); if (n >= 1) go(Math.min(n, run.count)); };
  return el("div", { class: "over resolveover", role: "dialog", "aria-modal": "true", "aria-label": "resolve all",
      on: { keydown: e => { if (e.key === "Escape") close(); } } },
    el("div", { class: "box" },
      el("h2", {}, name + (trigger ? " triggered " + big(run.count) + " times" : " is on the stack " + big(run.count) + " times")),
      el("p", { class: "whose" }, cap(whose(run.controller)) + (trigger ? " triggers" : " spells or abilities")),
      el("p", {}, "Each one: " + (each.length ? each.join("; ") + "." : top && top.description ? plain(top.description) : "see the card.")),
      total,
      el("div", { class: "btns" },
        el("button", { class: "btn primary resolveall", on: { click: () => go(run.count) } }, "Resolve all " + big(run.count)),
        el("button", { class: "btn oneatatime", on: { click: close } }, "One at a time"),
        el("input", { type: "number", class: "resolvenumber", min: 1, max: run.count, value: popNumber, "aria-label": "how many to resolve",
          on: { input: e => { popNumber = e.target.value; }, keydown: e => { if (e.key === "Enter") some(); } } }),
        el("button", { class: "btn resolvesome", on: { click: some } }, "Resolve this many")),
      el("label", { class: "alwaysbox" }, el("input", { type: "checkbox", checked: popAlways, on: { change: e => { popAlways = e.target.checked; } } }),
        " Always resolve all for " + name + " this game"),
      el("p", { class: "lognote" }, "Stops by itself if someone responds or you have a choice to make.")));
}
// Why the last resolve ended, for the prompt line.
function stoppedLine() {
  const s = S.stopped;
  if (!s) return "";
  const name = nameOf(s.def), done = " Resolved " + big(s.done) + " of " + name + ".";
  switch (s.why) {
    case "new": return "Stopped: " + nameOf(s.newDef) + " (" + whose(s.newController) + ") went on the stack." + done;
    case "choice": return "Stopped: you have a choice to make." + done;
    case "stop": return "Stopped, as you asked." + done;
    case "must": return "Stopped: you must do something before you can pass." + done;
    case "refused": return "Stopped: the game refused a pass." + done;
    case "over": return "";
    default: return "Done." + done;
  }
}
function runLine() {
  const run = S.run, name = nameOf(run.def), p = prompt_();
  const trigger = run.kind === "TriggeredAbility";
  return el("div", { class: "stackitem runline " + colorClass(run.def), on: { mouseenter: () => pointAt(run.def, null, null) } },
    el("div", { class: "nm" }, name + " ×" + big(run.count)),
    el("div", { class: "sub" }, cap(whose(run.controller)) + (trigger ? " triggers" : " spells or abilities")),
    el("div", { class: "runtools" },
      el("label", {}, el("input", { type: "checkbox", class: "runalways", checked: run.always,
        on: { change: e => setAlways(run.def, e.target.checked) } }), " Always resolve all"),
      !S.resolving && run.all && p && p.kind === "PriorityActionRequest"
        ? el("button", { class: "btn runopen", on: { click: () => { popForced = true; popFor = -1; render(); } } }, "Resolve…") : null));
}

// ------------------------------------------------------------------ repeat (ruling PLAY-2027-01-01-repeat-loop)
// The engine says what can be repeated and what one time round does; the page only words it.
let looping = null;   // the pop-up: { game, requestId, res, numbers }
const loopOpen = p => !!looping && !!p && !!S.game && !S.game.end && looping.game === S.game.id && looping.requestId === p.requestId;
const MOST_TIMES = 10000;
function working(words) {
  const banner = el("div", { class: "thinking loopworking", role: "status" }, words);
  document.body.append(banner);
  return banner;
}
async function openLoops() {
  if (busy) return;
  busy = true; note = null;
  skipFrom = null;
  const banner = working("Looking for what can be repeated\u2026");
  try {
    const p = prompt_();
    const res = await post("/api/loops", { requestId: p.requestId });
    if (res.stale) { note = STALE; await load(); return; }
    if (res.crashed) { note = CRASHED; await load(); alert(CRASHED); return; }
    if (!res.ok) { note = res.error; render(); return; }
    nameSeats({ game: S.game, view: S.view, res });
    looping = { game: S.game.id, requestId: p.requestId, res, numbers: {} };
    render();
    app.querySelector(".loopover .btn:not(:disabled)").focus();
  } finally { banner.remove(); busy = false; }
}
function closeLoops() { looping = null; render(); maybeAutoPass(); }
async function repeatIt(loop, times) {
  if (busy) return;
  busy = true; note = null;
  const p = prompt_();
  looping = null;
  render();
  const banner = working("Repeating\u2026 this can take minutes.");
  try {
    const res = await post("/api/repeat", { requestId: p.requestId, pick: [], pairs: [[loop, times]] });
    if (!res.ok && res.error) note = res.error;
    if (res.stale) note = STALE;
    if (res.crashed) note = CRASHED;
    await load();
    if (res.crashed) alert(CRASHED);
  } finally { banner.remove(); busy = false; }
  maybeAutoPass();
}
// One time round, for each player it changes something for, from the engine's numbers.
function changeLines(changes) {
  const me = view().you.seat;
  const lines = [];
  const signed = n => (n > 0 ? "+" : "\u2212") + big(Math.abs(n));
  const count = (n, one, many) => big(Math.abs(n)) + " " + (Math.abs(n) === 1 ? one : many);
  for (const c of changes) {
    const mine = c.seat === me;
    const who = mine ? "you" : seatName(c.seat);
    const say = (you, they, rest) => lines.push(cap(who) + " " + (mine ? you : they) + " " + rest);
    if (c.life) say(c.life > 0 ? "gain" : "lose", c.life > 0 ? "gains" : "loses", big(Math.abs(c.life)) + " life");
    if (c.cards) say("draw", "draws", count(c.cards, "card", "cards"));
    if (c.poison) say("get", "gets", count(c.poison, "poison counter", "poison counters"));
    if (c.mana) say("have", "has", big(Math.abs(c.mana)) + (c.mana > 0 ? " more" : " less") + " mana left over");
    for (const x of c.permanents) {
      const whose = " (" + (mine ? "yours" : seatName(c.seat) + "\u2019s") + ")";
      const did = [];
      if (x.number) did.push(signed(x.number) + " on the battlefield");
      if (x.counters) did.push(signed(x.counters) + (Math.abs(x.counters) === 1 ? " counter" : " counters"));
      if (x.power || x.toughness) did.push("power " + signed(x.power || 0).replace("\u22120", "0") + ", toughness " + signed(x.toughness || 0).replace("\u22120", "0"));
      if (did.length) lines.push(x.name + whose + ": " + did.join(", "));
    }
  }
  return lines;
}
const eachTime = changes => { const l = changeLines(changes); return l.length ? l.join("; ") + "." : "no change to anyone\u2019s life, cards, mana or permanents."; };
function loopPopup() {
  const r = looping.res;
  const entry = l => {
    const most = l.most === null ? MOST_TIMES : l.most;
    if (looping.numbers[l.loop] === undefined) looping.numbers[l.loop] = String(Math.min(10, most));
    const go = () => { const n = Math.floor(Number(looping.numbers[l.loop])); if (n >= 1 && !l.whyNot) repeatIt(l.loop, n); };
    return el("div", { class: "loopentry" },
      el("ol", {}, l.steps.map(x => el("li", {}, x.t))),
      el("p", {}, "Each time: " + eachTime(l.perRound)),
      l.steady ? null : el("p", { class: "warnline" }, "\u26a0 The amounts may not repeat: they can differ from one time to the next."),
      l.whyNot ? el("p", { class: "result warnline" }, l.whyNot.t) : null,
      l.mostWhy ? el("p", {}, l.mostWhy.t) : null,
      l.whyNot ? null : el("div", { class: "btns" },
        el("label", {}, "Times ", el("input", { type: "number", class: "loopnumber", min: 1, max: most, value: looping.numbers[l.loop], "aria-label": "how many times",
          on: { input: e => { looping.numbers[l.loop] = e.target.value; }, keydown: e => { if (e.key === "Enter") go(); } } })),
        el("button", { class: "btn primary looprepeat", on: { click: go } }, "Repeat")));
  };
  // The engine also offers rounds it can't repeat (after a player leaves, up to twenty). Beside one that can be, they are
  // folded away; with none that can, only the first one's reason is said.
  const can = r.loops.filter(l => !l.whyNot), cannot = r.loops.filter(l => l.whyNot);
  const entries = can.map(entry);
  if (can.length && cannot.length) entries.push(el("details", { class: "loopdead", open: !!looping.openDead, on: { toggle: e => { looping.openDead = e.target.open; } } },
    el("summary", {}, "Can\u2019t be repeated now: " + cannot.length), cannot.map(entry)));
  return el("div", { class: "over resolveover loopover", role: "dialog", "aria-modal": "true", "aria-label": "repeat",
      on: { keydown: e => { if (e.key === "Escape") closeLoops(); } } },
    el("div", { class: "box" },
      el("h2", {}, can.length ? "Repeat what you did" : "Nothing can be repeated now"),
      can.length ? el("p", { class: "lognote" }, "Every other player can still stop it partway.") : null,
      r.whyNone ? el("p", {}, r.whyNone.t) : null,
      !can.length && cannot.length ? el("p", { class: "result warnline loopwhynot" }, cannot[0].whyNot.t) : null,
      entries,
      el("div", { class: "btns" }, el("button", { class: "btn loopclose", on: { click: closeLoops } }, "Close"))));
}
// How the last repeating ended, for the prompt line.
function repeatedLine() {
  const d = S.repeated;
  if (!d) return "";
  const who = d.proposer === view().you.seat ? "You" : seatName(d.proposer);
  if (d.rounds >= d.times) return who + " repeated it " + timesWords(d.rounds) + ".";
  return who + " repeated it " + timesWords(d.rounds) + " of " + big(d.times) + ", then it stopped: " + (d.reason ? d.reason.t : "");
}
const timesWords = n => n === 1 ? "once" : big(n) + " times";

// ------------------------------------------------------------------ play speed: the computer players' moves, one at a time
// Screen only: the program has already played them when they arrive, and each move carries what your seat could see
// then. How long each speed holds a move, in milliseconds, is said here and nowhere else.
const SPEEDS = { instant: ["Instant", 0], fast: ["Fast", 700], normal: ["Normal", 1600], slow: ["Slow", 3500], step: ["Step", Infinity] };
let speed = SPEEDS[localStorage.getItem("speed")] ? localStorage.getItem("speed") : "instant";
let paused = false;      // holds the moves and the passing made for you, at any speed
let playing = null;      // { moves, i, view, timer } while moves are being shown
let seenMove = null;     // the last move already taken up; null until the page has loaded once
let lastMoveKey = null;  // identical triggers count as one move, also across your passes
let moveGame = null;     // the game that lastMoveKey belongs to

const watching = () => speed !== "instant" && skipFrom === null;
function takeMoves() {
  const moves = S.moves || [];
  const unseen = seenMove === null ? [] : moves.filter(m => m.seq > seenMove);
  seenMove = S.moveSeq || 0;
  const game = S.game ? S.game.id : null;
  if (game !== moveGame) { moveGame = game; lastMoveKey = null; }
  return S.game && watching() ? oneOfEach(unseen) : [];
}
// Identical triggers that follow one another are shown once, with their count.
function oneOfEach(moves) {
  const out = [];
  for (const m of moves) {
    const last = out[out.length - 1];
    if (!last || !m.key || last.key !== m.key) { out.push(m); continue; }
    const items = [{ ...last.items[0], n: last.items[0].n + m.items[0].n }, ...last.items.slice(1)];
    out[out.length - 1] = { ...last, items, view: m.view || last.view, logTotal: m.logTotal };
  }
  return out;
}
function stopPlaying() { if (playing) { clearTimeout(playing.timer); playing = null; } }
function startPlaying(moves) {
  playing = { moves, i: -1, view: null, timer: null };
  nextMove();
}
function nextMove() {
  if (!playing) return;
  clearTimeout(playing.timer);
  let m;
  do { m = playing.moves[++playing.i]; } while (m && m.key && m.key === lastMoveKey);
  if (!m) { endPlaying(); return; }
  lastMoveKey = m.key || null;
  // A move without its own picture (a very large table) keeps the one before it.
  playing.view = { ...(m.view || playing.view || S.view), prompt: null };
  render();
  holdMove();
}
function holdMove() {
  if (!playing) return;
  clearTimeout(playing.timer);
  const ms = SPEEDS[speed][1];
  if (!paused && ms !== Infinity) playing.timer = setTimeout(nextMove, ms);
}
function endPlaying() { stopPlaying(); render(); maybeAutoPass(); }
function setSpeed(k) {
  speed = k;
  localStorage.setItem("speed", k);
  if (playing && k === "instant") return endPlaying();
  render();
  holdMove();
}
function togglePause() {
  paused = !paused;
  render();
  if (playing) holdMove(); else maybeAutoPass();
}
function speedControl() {
  return el("span", { class: "speeds", role: "group", "aria-label": "how fast the computer players’ moves are shown" }, el("span", {}, "Speed"),
    Object.entries(SPEEDS).map(([k, [title]]) => el("button", { class: "btn quiet speed" + (speed === k ? " picked" : ""), "data-speed": k,
      "aria-pressed": speed === k ? "true" : "false", on: { click: () => setSpeed(k) } }, (speed === k ? "✓ " : "") + title)),
    el("button", { class: "btn quiet pause" + (paused ? " picked" : ""), "aria-pressed": paused ? "true" : "false", on: { click: togglePause } }, paused ? "Resume" : "Pause"));
}

const currentMove = () => playing && playing.moves[playing.i];
const times = n => n > 1 ? " ×" + n.toLocaleString("en-US") : "";
const moveTargets = m => {
  const seen = new Map();
  for (const i of m.items) for (const t of i.targets) seen.set(t.type + (t.seat ?? t.sid ?? t.oid), t);
  return [...seen.values()];
};
const moveTargetName = t => t.type === "Player" ? seatName(t.seat) : t.def ? nameOf(t.def) : targetText(t);
function moveHeadline(m) {
  const who = deckOf(m.seat) || "Player " + (m.seat + 1), card = nameOf(m.items[0].def) + times(m.items[0].n);
  switch (m.kind) {
    case "land": return who + ": " + card + " comes into play";
    case "spell": return who + " casts " + card;
    case "copy": return who + ": a copy of " + card + " is put on the stack";
    case "ability": return who + " activates " + card;
    case "trigger": return who + ": a trigger of " + card + " finishes";
    case "attack": return who + " attacks " + [...new Set(moveTargets(m).map(moveTargetName))].join(" and ");
    default: return who + " blocks";
  }
}
function movePanel() {
  const m = currentMove();
  const board = new Map(view().battlefield.map(p => [p.oid, p]));
  const big = (def, p, cls) => el("div", { class: "card big " + colorClass(def, p ? p.colors : null, p) + (cls || "") }, cardBody(def, p || null, true));
  const targets = moveTargets(m);
  const combat = m.kind === "attack" || m.kind === "block";
  return el("div", { class: "panel movepanel", role: "status", "data-scroll": "move" + m.seq },
    el("h3", {}, moveHeadline(m)),
    m.description ? el("p", { class: "what" }, plain(m.description)) : null,
    m.items.map(i => [
      combat ? el("p", { class: "what" }, nameOf(i.def) + times(i.n) + (m.kind === "attack" ? " attacks " : " blocks ") + countWords(i.targets.map(moveTargetName))) : null,
      big(i.def, board.get(i.oids[0])),
    ]),
    targets.length && !combat ? el("p", { class: "what targetline" }, "Targets: ", el("b", {}, countWords(targets.map(moveTargetName)))) : null,
    m.kind === "attack" ? null : targets.filter(t => t.def).slice(0, 4).map(t => big(t.def, board.get(t.oid), " movetarget")));
}
function playBar() {
  const m = currentMove();
  return el("section", { class: "prompt playing" },
    el("span", { class: "ask" }, moveHeadline(m)),
    el("div", { class: "btns" },
      el("button", { class: "btn primary next", on: { click: nextMove } }, "Next"),
      el("button", { class: "btn", on: { click: () => { stopPlaying(); startSkip(); } } }, "Skip until my turn")),
    el("span", { class: "hint" }, "Move " + (playing.i + 1) + " of " + playing.moves.length + ". " +
      (paused ? "Paused." : speed === "step" ? "Press Next for the next one." : "Your buttons come back when the moves are shown.")));
}
// The move's targets, and what makes it, marked on the table itself.
function markMove() {
  const m = currentMove();
  if (!m) return;
  const card = oid => {
    let e = app.querySelector('.main [data-oid="' + oid + '"]');
    const family = !e && FAMILY.of.get(oid);
    if (family !== undefined && family !== false) for (const other of FAMILY.members.get(family)) if ((e = app.querySelector('.main [data-oid="' + other + '"]'))) break;
    return e;
  };
  const me = view().you.seat;
  for (const i of m.items) if (m.kind === "land" || m.kind === "attack" || m.kind === "block") for (const oid of i.oids) card(oid)?.classList.add("movesource");
  for (const t of moveTargets(m)) {
    if (t.type === "Player") app.querySelector(t.seat === me ? ".mine" : '.seat[data-seat="' + t.seat + '"]')?.classList.add("movetarget");
    else if (t.type !== "StackItem") card(t.oid)?.classList.add("movetarget");
  }
}
// While the computer players play, the page says who is deciding, so that it does not look frozen.
async function whileTheyPlay(work) {
  let over = false;
  const banner = el("div", { class: "thinking", role: "status" });
  const tick = async () => {
    if (over) return;
    try {
      const { seat } = await (await fetch("/api/thinking", { cache: "no-store" })).json();
      if (!over && seat >= 0) {
        const decks = S && S.game && S.game.seatDecks;
        banner.textContent = (decks ? (DECK_TITLES[decks[seat]] || decks[seat]) : "Seat " + (seat + 1)) + " is thinking\u2026";
        if (!banner.isConnected) document.body.append(banner);
      }
    } catch (e) { /* the answer itself reports a dead program */ }
    setTimeout(tick, 250);
  };
  setTimeout(tick, 300);
  try { return await work(); } finally { over = true; banner.remove(); }
}
async function post(path, body) {
  if (path === "/api/answer" || path === "/api/new" || path === "/api/repeat") body = { ...body, watch: watching() };   // whether to keep the others' moves
  const r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}) });
  return r.json();
}
async function answer(pick, pairs) {
  if (busy) return;
  busy = true; note = null;
  try {
    const p = prompt_();
    const res = await whileTheyPlay(() => post("/api/answer", { requestId: p.requestId, pick: pick || [], pairs: pairs || [] }));
    if (!res.ok && res.error) note = "The page sent something it should not have: " + res.error;
    if (res.stale) note = STALE;
    if (res.crashed) note = CRASHED;
    await load();
    if (res.crashed) alert(CRASHED);
  } finally { busy = false; }
}
const STALE = "That question was already answered, perhaps in another window. This is the game as it is now.";
const CRASHED = "The game hit an error. Press Report a bug and send the file it saves.";

// Saves the seed and the game log to a file the player can send.
async function reportBug() {
  const res = await post("/api/report");
  alert(res.ok ? "Saved " + res.file + " in the " + res.folder + " folder, next to the game's program. Send that file, and say what went wrong."
    : res.error);
}

// "Known problems" (the one list of faults a player should know of; review it with every new build: the verify skill).
const KNOWN_FAULTS = [
  "A card in your hand shows its printed cost. The price after discounts or extra costs shows when you pay, or when the cast is refused.",
  "Crucible of the Spirit Dragon: a Dragon that only the mana from its storage counters can pay for is not offered until that mana is made. Use the land first, then cast.",
  "The game log does not say when another player’s search found nothing.",
  "The screen is made for 1920x1080. On a smaller screen, or with Windows display scaling such as 150%, some of your cards can be cut off.",
  "On a very large board the computer players can take many seconds to move, rarely longer. Wait: the game has not frozen.",
  "“Skip until my turn” does not stop for The Eternal Wanderer’s −4, which leaves each player only one creature.",
  "When one card of yours triggers more than once at the same time (for example Warstorm Surge for two creatures), the order question shows them as one line. They move together: you can’t order them one by one or put another trigger between them.",
];

// The cards of the four decks that don't work yet, read by the program from the deck files.
let missing = null;
async function loadMissing() {
  if (missing === null) missing = await (await fetch("/api/missing", { cache: "no-store" })).json();
  return missing;
}
const count = (n, one) => n + " " + one + (n === 1 ? "" : "s");
// Both counts come from the two lists themselves.
function problemsLine() {
  const cards = missing.decks.reduce((n, d) => n + d.cards.length, 0);
  return "Version " + S.play + ": " + count(KNOWN_FAULTS.length, "known fault") + " and " + count(cards, "card") + " not working yet.";
}
async function showMissing() {
  const res = await loadMissing();
  const over = el("div", { class: "over", on: { click: e => { if (e.target === over) over.remove(); } } },
    el("div", { class: "box wide" }, el("h2", {}, "Known problems"),
      el("div", { class: "listbox missing" },
        el("h3", {}, "Faults"),
        el("ul", { class: "faults" }, KNOWN_FAULTS.map(f => el("li", {}, f))),
        el("h3", {}, "Cards that don't work yet"),
        el("p", {}, "Each of these plays as a basic land for now."),
        res.decks.map(d => el("section", {},
          el("h4", {}, (DECK_TITLES[d.deck] || d.deck) + ": " + d.cards.length + " of " + d.lines + " card names"),
          d.cards.length ? null : el("p", {}, "All of its cards work."),
          el("ul", { class: "list" }, d.cards.map(c => el("li", {}, el("strong", {}, c.name + (c.count > 1 ? " ×" + c.count : "")),
            el("div", { class: "lognote" }, "Missing: " + c.why))))))),
      el("p", {}, el("button", { class: "btn", on: { click: () => over.remove() } }, "Close"))));
  document.body.append(over);
  over.querySelector(".btn").focus();
}

// Card art: the one thing the program ever downloads, and only after "Download" in this box.
async function showArt() {
  if (document.querySelector(".over.artbox")) return;
  const body = el("div", {});
  let timer = null, open = true;
  const close = () => { open = false; clearTimeout(timer); over.remove(); };
  const over = el("div", { class: "over artbox", on: { click: e => { if (e.target === over) close(); } } },
    el("div", { class: "box" }, el("h2", {}, "Card art"), body));
  const button = (text, act, kind) => el("button", { class: "btn" + (kind || ""), on: { click: act } }, text);
  const pictures = n => count(n, "picture");
  const ask = async path => (await fetch(path, path === "/api/art" ? { cache: "no-store" }
    : { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}" })).json();
  let wasRunning = false;
  const draw = a => {
    if (!a.ok) { body.replaceChildren(el("p", {}, "This copy of the program has no place to keep pictures."), el("p", {}, button("Close", close))); return; }
    const plain = a.plain.length ? el("div", { class: "listbox" }, el("p", {}, "These keep their plain look:"),
      el("ul", { class: "list" }, a.plain.map(c => el("li", {}, el("b", {}, c.name), ": " + c.why)))) : null;
    const focused = over.contains(document.activeElement) ? document.activeElement.textContent : null;
    body.replaceChildren(...(a.running ? [
      el("p", { role: "status" }, "Downloading: " + a.done + " of about " + pictures(a.total) + "."),
      el("progress", { max: String(Math.max(a.total, 1)), value: String(a.done), "aria-label": "download progress" }),
      el("p", {}, "You can close this and keep playing."),
      el("p", { class: "btns" }, button("Stop", async () => draw(await ask("/api/art/stop"))), button("Close", close)),
    ] : a.missing ? [
      el("p", {}, "Show the real card pictures for the cards and tokens in your four decks. They are downloaded from ",
        el("b", {}, "Scryfall"), " (scryfall.com): ", el("b", {}, "about " + pictures(a.missing)), ", ",
        el("b", {}, "about " + a.megabytes + " MB"), ". Nothing is downloaded until you press Download."),
      a.have ? el("p", {}, "You already have " + pictures(a.have) + ". Only the missing ones are fetched.") : null,
      a.error ? el("p", { class: "err", role: "alert" }, "The download stopped: " + a.error + ". Press Download to carry on.") : null,
      plain,
      el("p", { class: "btns" }, button("Download", async () => { draw(await ask("/api/art/start")); }, " primary"), button("Cancel", close)),
    ] : [
      el("p", {}, "You have the pictures: " + pictures(a.have) + " (" + a.haveMegabytes + " MB). The game uses them without the internet."),
      plain,
      el("p", {}, button("Close", close)),
    ]).filter(Boolean));
    const again = [...body.querySelectorAll("button")];
    (again.find(b => b.textContent === focused) || again[again.length - 1]).focus();
    // New pictures show on the table as soon as the download ends or is stopped.
    if (wasRunning && !a.running && !busy && !playing) load();
    wasRunning = a.running;
    clearTimeout(timer);
    if (a.running) timer = setTimeout(async () => { const next = await ask("/api/art"); if (open) draw(next); }, 500);
  };
  document.body.append(over);
  draw(await ask("/api/art"));
}

// 0.1.12 (PlayerApi 1.4.0, CR 734.1): Back on a prompt the engine marks cancelable drops the staged cast or activation;
// the engine then asks for priority again with nothing changed.
async function back() {
  if (busy) return;
  busy = true; note = null;
  try {
    const p = prompt_();
    const res = await post("/api/answer", { requestId: p.requestId, cancel: true });
    if (!res.ok && res.error) note = "The page sent something it should not have: " + res.error;
    if (res.stale) note = STALE;
    await load();
  } finally { busy = false; }
}

// ------------------------------------------------------------------ lookups (display only)
// While moves are being shown, the table is the one of the move, and nothing is asked of you.
const view = () => playing ? playing.view : S && S.view;
const prompt_ = () => (!playing && S && S.view && S.view.prompt) || null;
const facts = def => (view() && view().cards[def]) || (S && S.log && S.log.cards[def]) || null;
const nameOf = def => (facts(def) ? facts(def).name : def);
const seatName = i => (view() && i === view().you.seat ? "you" : deckOf(i) || "Player " + (i + 1));
const deckOf = i => (S.game.seatDecks[i] ? DECK_TITLES[S.game.seatDecks[i]] || S.game.seatDecks[i] : "");
// Every object of the view by its id, built once per view: a board can hold thousands.
let INDEX = null;   // dropped by render()
function index() {
  const v = view();
  if (INDEX && INDEX.view === v) return INDEX;
  const ix = { view: v, all: new Map(), shown: new Set() };
  const add = (oid, o) => { if (!ix.all.has(oid)) ix.all.set(oid, o); };
  for (const p of v.battlefield) { add(p.oid, { def: p.def, perm: p }); ix.shown.add(p.oid); }
  for (const c of v.you.hand) { add(c.oid, { def: c.def }); ix.shown.add(c.oid); }
  for (const c of v.seats[v.you.seat].commandZone) ix.shown.add(c.oid);
  for (const s of v.seats) for (const z of [s.graveyard, s.commandZone]) for (const c of z) add(c.oid, { def: c.def });
  for (const c of v.exile) add(c.oid, { def: c.def });
  return INDEX = ix;
}
const findObj = oid => index().all.get(oid) || null;
// Drawn as a card that can be clicked: the battlefield, your hand and your command zone. A card in a graveyard or in
// exile is only a name in a list, so a choice of it needs its own button on the bar.
const onScreen = oid => index().shown.has(oid);
// "Soldier ×500, Plains": names said once each, with how many.
function countWords(names, sep) {
  const n = new Map();
  for (const x of names) n.set(x, (n.get(x) || 0) + 1);
  return [...n].map(([x, k]) => k > 1 ? x + " ×" + k.toLocaleString("en-US") : x).join(sep || ", ");
}
// DeclareAttackers: a pair's second number is a player of the option, or past them, one of its planeswalkers.
const attackTargets = o => o.players.length + (o.planeswalkers || []).length;
const attackTarget = (o, k) => k < o.players.length ? seatName(o.players[k]) : objName(o.planeswalkers[k - o.players.length].oid);
const objName = oid => { const o = findObj(oid); return o ? nameOf(o.def) : "a card"; };
// The mana a land makes: on the battlefield what the engine says (p.mana), elsewhere what its printed card says. Null: not
// a land. A land is coloured by this, not by its own colour.
let myColors = [];   // the colours of this seat's commander, kept from wherever it was last seen
function noteCommander() {
  const v = view();
  if (!v || !v.you) return;
  const mine = v.seats.find(s => s.seat === v.you.seat);
  const cards = [...((mine && mine.commandZone) || []), ...(v.battlefield || []).filter(p => p.isCommander && p.owner === v.you.seat)];
  const found = cards.flatMap(c => (facts(c.def) || {}).colors || []).map(c => COLOR_LETTER[c] || c);
  if (found.length) myColors = [...new Set(found)];
}
function landMana(def, p) {
  const f = def && facts(def);
  if (p) return p.types.includes("Land") ? (p.mana ? p.mana.colors : []) : null;
  if (!f || !f.makes) return null;
  if (!f.makes.includes("identity")) return f.makes;
  noteCommander();
  const own = myColors.length ? myColors : ["W", "U", "B", "R", "G"];
  return [...new Set([...f.makes.filter(m => m !== "identity"), ...own])];
}
function colorClass(def, colors, p) {
  const makes = landMana(def, p);
  if (makes) {
    const m = makes.filter(c => c !== "C");
    return m.length === 0 ? "cL" : m.length === 1 ? "c" + m[0] : m.length === 2 ? "c2 c" + m[0] + "1 c" + m[1] + "2" : "cM";
  }
  const f = facts(def);
  const cs = colors || (f ? f.colors : []);
  if (!cs || cs.length === 0) {   // no colour: artifacts grey, lands tan
    const types = f ? f.types : [];
    return types.includes("Land") && !types.includes("Artifact") ? "cL" : types.includes("Artifact") ? "cA" : "cC";
  }
  if (cs.length > 2) return "cM";
  const letters = cs.map(c => COLOR_LETTER[c] || c[0]);
  return letters.length === 2 ? "c2 c" + letters[0] + "1 c" + letters[1] + "2" : "c" + letters[0];
}
function targetText(t) {
  if (t.type === "Player") return seatName(t.seat);
  if (t.type === "StackItem") { const s = view().stack.find(x => x.sid === t.sid); return s ? nameOf(s.def) + " (on the stack)" : "a stack item"; }
  return t.label || objName(t.oid);
}
function el(tag, attrs, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === null || v === undefined || v === false) continue;
    if (k === "class") e.className = v; else if (k === "on") for (const [ev, f] of Object.entries(v)) e.addEventListener(ev, f);
    else if (k === "style") e.setAttribute("style", v); else e.setAttribute(k, v === true ? "" : v);
  }
  for (const k of kids.flat(Infinity)) if (k !== null && k !== undefined && k !== false) e.append(k.nodeType ? k : String(k));
  return e;
}

// ------------------------------------------------------------------ what the prompt makes clickable
// Returns, for the current prompt, maps from board things to what a click does.
function offers() {
  const p = prompt_();
  const o = { byOid: new Map(), bySeat: new Map(), bySid: new Map(), loose: [] };
  if (!p || S.resolving) return o;   // while a run resolves, nothing on the table is offered
  const add = (map, key, entry) => { if (!map.has(key)) map.set(key, []); map.get(key).push(entry); };
  if (p.kind === "PriorityActionRequest") {
    for (const a of p.options) {
      if (a.action === "Pass") continue;
      // An ability of a card in your graveyard (PlayerApi 1.8.0) has no card on the board: it gets a button.
      if (onScreen(a.oid)) add(o.byOid, a.oid, a); else o.loose.push(a);
      // A prepared copy is cast from exile: its creature offers it too.
      const copy = a.action === "CastSpell" && preparedCopy(a.oid);
      if (copy && onScreen(copy.preparedBy.oid)) add(o.byOid, copy.preparedBy.oid, a);
    }
    // No legal target: the card is dimmed, and pressing it says why.
    for (const n of view().noTargets || []) if (onScreen(n.oid)) add(o.byOid, n.oid, { noTarget: n });
  } else if (picking(p)) {
    for (const opt of p.options) {
      if (opt.target) {
        if (opt.target.type === "Player") add(o.bySeat, opt.target.seat, opt);
        else if (opt.target.type === "StackItem") add(o.bySid, opt.target.sid, opt);
        else if (onScreen(opt.target.oid)) add(o.byOid, opt.target.oid, opt); else o.loose.push(opt);
      } else if (opt.oid !== undefined && onScreen(opt.oid)) add(o.byOid, opt.oid, opt);
      else o.loose.push(opt);
    }
  } else if (p.mode === "sources") {
    for (const opt of p.options) { if (findObj(opt.oid)) add(o.byOid, opt.oid, opt); else o.loose.push(opt); }
  } else if (p.mode === "attack") {
    for (const opt of p.options) add(o.byOid, opt.oid, opt);
    if (sel.armed !== null) {
      const a = p.options[sel.armed];
      for (const pl of a.players) add(o.bySeat, pl, { seatPick: pl });
      (a.planeswalkers || []).forEach((w, k) => add(o.byOid, w.oid, { walkerPick: a.players.length + k }));
    }
  } else if (p.mode === "block") {
    for (const opt of p.options) add(o.byOid, opt.oid, opt);
    if (sel.armed !== null) p.options[sel.armed].attackers.forEach((a, k) => add(o.byOid, a.oid, { attackerPick: k }));
  }
  return o;
}

function onCardClick(oid, ev) {
  const p = prompt_(); if (!p || busy) return;
  const list = OFF.byOid.get(oid); if (!list) return;
  if (p.kind === "PriorityActionRequest") return openActions(list, ev.currentTarget);
  if (picking(p)) return toggle(list[0].i);
  if (p.mode === "sources") {
    // One option per permanent: a source that makes one thing toggles; one that makes several opens a small menu.
    const picked = list.find(x => sel.picks.includes(x.i));
    if (picked || list.length === 1) return toggleSource(picked ? picked.i : list[0].i);
    return showMenu(list.map(x => ({ label: x.sacrifices ? sourceText(p, x) : "Tap " + optionText(p, x) + " for " + x.makes, run: () => toggleSource(x.i) })), ev.currentTarget);
  }
  if (p.mode === "attack") {
    const walker = list.find(x => x.walkerPick !== undefined);
    if (walker && sel.armed !== null) { sel.pairs.push([sel.armed, walker.walkerPick]); sel.armed = null; return render(); }
    const atk = list.find(x => x.i !== undefined);
    if (atk) {
      const k = sel.pairs.findIndex(q => q[0] === atk.i);
      if (k >= 0) { sel.pairs.splice(k, 1); sel.armed = null; }
      else if (attackTargets(atk) === 1) sel.pairs.push([atk.i, 0]);
      else sel.armed = sel.armed === atk.i ? null : atk.i;
    }
    return render();
  }
  if (p.mode === "block") {
    const pick = list.find(x => x.attackerPick !== undefined);
    if (pick && sel.armed !== null) { sel.pairs = sel.pairs.filter(q => q[0] !== sel.armed); sel.pairs.push([sel.armed, pick.attackerPick]); sel.armed = null; return render(); }
    const blk = list.find(x => x.i !== undefined);
    if (blk) {
      const k = sel.pairs.findIndex(q => q[0] === blk.i);
      if (k >= 0) { sel.pairs.splice(k, 1); sel.armed = null; }
      else if (blk.attackers.length === 1) sel.pairs.push([blk.i, 0]);
      else sel.armed = sel.armed === blk.i ? null : blk.i;
    }
    return render();
  }
}
function onSeatClick(seat) {
  const p = prompt_(); if (!p || busy) return;
  const list = OFF.bySeat.get(seat); if (!list) return;
  if (picking(p)) return toggle(list[0].i);
  if (p.mode === "attack" && sel.armed !== null) {
    const k = p.options[sel.armed].players.indexOf(seat);
    sel.pairs.push([sel.armed, k]); sel.armed = null; render();
  }
}
function onStackClick(sid) {
  const p = prompt_(); if (!p || busy) return;
  const list = OFF.bySid.get(sid); if (list && picking(p)) toggle(list[0].i);
}
function toggleSource(i) {
  const p = prompt_();
  const oid = p.options[i].oid;
  const had = sel.picks.includes(i);
  sel.picks = sel.picks.filter(k => p.options[k].oid !== oid);
  if (!had) sel.picks.push(i);
  render();
}
// The pool after the chosen sources (display only: the engine judges the answer).
function poolAfter(p) {
  const t = Object.assign({}, p.pool);
  for (const i of sel.picks) for (const c of ["W", "U", "B", "R", "G", "C"]) t[c] += p.options[i].produced[c];  // colours only: the pool also lists its piles (1.2.0)
  const s = ["W", "U", "B", "R", "G", "C"].map(c => ("{" + c + "}").repeat(t[c])).join("");
  return s || "nothing";
}
// Picking things off the board: a selection, or new targets for given places ("retarget").
const picking = p => p.mode === "select" || p.mode === "retarget";
// A new target for one place: the armed one, else the first not yet changed. sel.pairs is (place, option).
function retarget(p, i) {
  const had = sel.pairs.findIndex(q => q[1] === i);
  if (had >= 0) sel.pairs.splice(had, 1);
  else {
    const free = p.current.findIndex((_, k) => !sel.pairs.some(q => q[0] === k));
    const place = sel.armed !== null ? sel.armed : Math.max(free, 0);
    sel.pairs = sel.pairs.filter(q => q[0] !== place);
    sel.pairs.push([place, i]);
  }
  sel.armed = null;
  sel.picks = sel.pairs.map(q => q[1]);   // the highlighting reads the picks
  render();
}
function toggle(i) {
  const p = prompt_();
  if (p.mode === "retarget") return retarget(p, i);
  const k = sel.picks.indexOf(i);
  if (k >= 0) sel.picks.splice(k, 1);
  else { if (p.max === 1) sel.picks = []; sel.picks.push(i); }   // one to choose: a second click changes the choice
  // A choice of exactly one thing goes straight away.
  if (p.min === 1 && p.max === 1 && sel.picks.length === 1) return answer(sel.picks);
  render();
}

// ------------------------------------------------------------------ priority actions and the engine's mana plan
function actionLabel(a) {
  const change = a.loyaltyChange === undefined || a.loyaltyChange === null ? "" : (a.loyaltyChange > 0 ? "+" : a.loyaltyChange < 0 ? "−" : "") + Math.abs(a.loyaltyChange) + ": ";
  return change && !(a.sentence || "").includes(change.slice(0, -2) + ":") ? change + actionName(a) : actionName(a);
}
function actionName(a) {
  const n = nameOf(a.def);
  const copy = a.action === "CastSpell" && preparedCopy(a.oid);
  if (copy) {
    const by = view().battlefield.find(q => q.oid === copy.preparedBy.oid);
    return "Cast " + n + (by ? " (the copy " + nameOf(by.def) + " prepared)" : " (a prepared copy)");
  }
  if (a.sneak) return "Cast " + n + " with sneak (an unblocked attacker goes back to your hand)";
  // PlayerApi 1.3.0 (§7): the engine's sentence is the menu line; "(ability n)" only where two lines would read the same.
  if (a.sentence) {
    const p = prompt_();
    const twin = p && p.options && p.options.some(o => o !== a && o.i !== a.i && o.sentence === a.sentence && o.def === a.def);
    return a.sentence + (twin ? " (ability " + (a.ability + 1) + ")" : "");
  }
  switch (a.action) {
    case "PlayLand": return "Play " + n;
    case "CastSpell": return "Cast " + n;
    case "CastAdventure": return "Cast " + n + " as an Adventure";
    case "ActivateManaAbility": return "Tap " + n + " for mana";
    case "ActivateAbility": return (a.fromHand ? "Use " + n + " from your hand" : "Activate " + n) + (a.ability ? " (ability " + (a.ability + 1) + ")" : "");
    default: return a.action + " " + n;
  }
}
const blockedText = n => (n.ability === undefined ? "Cast " + nameOf(n.def) : "Activate " + nameOf(n.def)) + ": " + n.reason;
const blockedReasons = oid => (view().noTargets || []).filter(n => n.oid === oid).map(blockedText);
function openActions(list, anchor) {
  const items = [];
  for (const a of list) {
    if (a.noTarget) items.push({ label: blockedText(a.noTarget), dim: true, off: true });
    else if (a.payable) items.push({ label: actionLabel(a), run: () => answer([a.i]) });
    else {
      if (a.affordable && a.plan.length) items.push({ label: actionLabel(a) + ": tap mana for me", run: () => runPlan(a) });
      items.push({ label: actionLabel(a) + (a.affordable ? " with mana already in your pool" : " (you may not have enough mana)"), dim: true,
        run: () => answer([a.i]) });
    }
  }
  if (items.length === 1 && !items[0].dim) return items[0].run();
  showMenu(items, anchor);
}
function showMenu(items, anchor) {
  menu.replaceChildren(...items.map(it => el("button", { class: it.off ? "dim off" : it.dim ? "dim" : null, "aria-disabled": it.off ? "true" : null,
    on: { click: () => { hideMenu(); if (!it.off) it.run(); } } }, it.label)));
  const r = anchor.getBoundingClientRect();
  menu.hidden = false;
  const top = Math.max(8, Math.min(window.innerHeight - menu.offsetHeight - 8, r.top - menu.offsetHeight - 6));
  menu.style.left = Math.max(8, Math.min(window.innerWidth - menu.offsetWidth - 8, r.left)) + "px";
  menu.style.top = top + "px";
  menu.querySelector("button").focus();
}
function hideMenu() { menu.hidden = true; }
document.addEventListener("click", e => { if (!menu.hidden && !menu.contains(e.target) && !e.target.closest(".card,.btn")) hideMenu(); });
document.addEventListener("keydown", e => { if (e.key === "Escape") { hideMenu(); if (sel.armed !== null) { sel.armed = null; render(); } } });

// "Tap mana for me": submit the engine's own ManaPlan one step at a time, then the action, each only if the request
// pending at that moment offers it. Anything else asked in between stops the plan and shows that request.
async function runPlan(a) {
  if (busy) return;
  busy = true; note = null;
  const same = (o, t, oid, ab) => o.action === t && o.oid === oid && o.ability === ab;
  try {
    const steps = a.plan.map(s => ({ action: s.action, oid: s.oid, ability: s.ability, choice: s.choice }));
    steps.push({ action: a.action, oid: a.oid, ability: a.ability, choice: null, last: true });
    for (const s of steps) {
      await load();
      let p = prompt_();
      const opt = p && p.kind === "PriorityActionRequest" ? p.options.find(o => same(o, s.action, s.oid, s.ability)) : null;
      if (!opt) { note = "Stopped tapping mana: " + (s.last ? actionLabel(a) : "tapping " + objName(s.oid)) + " is not offered now."; break; }
      let res = await post("/api/answer", { requestId: p.requestId, pick: [opt.i] });
      if (!res.ok) { note = res.rejected ? null : res.stale ? STALE : "Stopped: " + res.error; await load(); return; }
      if (s.last) break;
      await load();
      p = prompt_();
      if (p && p.kind === "ManaChoiceRequest" && p.source.oid === s.oid) {
        const k = p.options.findIndex(o => o.color === s.choice);
        if (s.choice === null || k < 0) { note = "Stopped tapping mana: the colour the plan names is not offered."; break; }
        res = await post("/api/answer", { requestId: p.requestId, pick: [k] });
        if (!res.ok) break;
      }
    }
    await load();
  } finally { busy = false; }
}

// ------------------------------------------------------------------ rendering
let OFF = offers();

// Which of the turn bar's six parts a step belongs to.
const PHASES = [["Upkeep", ["Untap", "Upkeep"]], ["Draw", ["Draw"]], ["Main 1", ["Main1"]],
  ["Combat", ["BeginningOfCombat", "DeclareAttackers", "DeclareBlockers", "FirstStrikeDamage", "CombatDamage", "EndOfCombat"]],
  ["Main 2", ["Main2"]], ["End", ["End", "Cleanup"]]];

function render() {
  hideMenu();
  if (!S) return;
  if (!S.game) { document.documentElement.classList.remove("playing"); return renderStart(); }
  document.documentElement.classList.add("playing");
  INDEX = null;
  OFF = offers();
  const v = view();
  PICKED = new Set(sel.picks);
  PAIRED = new Map(sel.pairs.map(y => [y[0], y[1]]));
  FAMILY = families();
  const me = v.you.seat;
  const opps = v.seats.filter(s => s.seat !== me);
  const p = prompt_();
  const prio = v.priorityPlayer >= 0 ? seatName(v.priorityPlayer) : "no one";
  // Redrawing keeps each scrolled area where it was.
  const scrolled = new Map([...app.querySelectorAll("[data-scroll]")].map(e => [e.dataset.scroll, e.scrollTop]));
  const seatEls = opps.map(s => seatPanel(s));
  seatEls.forEach((e, i) => e.dataset.scroll = "seat" + opps[i].seat);
  const kids = [
    el("header", { class: "turnbar" },
      el("span", { class: "who" }, v.status.isPreGame ? "Before the game: mulligans"
        : [el("b", {}, "Turn " + shortText(v.turn) + ", " + (v.activePlayer === me ? "your" : seatName(v.activePlayer) + "’s") + " turn"), ", " + (STEP_NAMES[v.step] || v.step)]),
      el("ol", { class: "phases", "aria-label": "phases" }, PHASES.map(([name, steps]) => {
        const now = !v.status.isPreGame && steps.includes(v.step);
        return el("li", { class: now ? "now" : null, "aria-current": now ? "step" : null }, name);
      })),
      el("span", { class: "who" }, "Priority: ", el("b", {}, prio)),
      el("span", { class: "spacer" }),
      el("span", { class: "meta" }, "Game " + S.game.id + ", seed " + S.game.seed + " · " + buildText()),
      el("nav", { class: "menubar", "aria-label": "menu" },
        speedControl(),
        el("button", { class: "btn", on: { click: reportBug } }, "Report a bug"),
        el("button", { class: "btn quiet", on: { click: showMissing } }, "Known problems"),
        el("button", { class: "btn quiet cardart", on: { click: showArt } }, "Card art"),
        el("button", { class: "btn quiet" + (largeText ? " picked" : ""), "aria-pressed": largeText ? "true" : "false", on: { click: toggleLarge } }, "Large text" + (largeText ? ": on" : "")),
        el("button", { class: "btn warn", on: { click: concede } }, "Concede"),
        el("button", { class: "btn quiet", on: { click: quit } }, "Quit"))),
    el("div", { class: "main" },
      el("div", { class: "opps" }, seatEls),
      el("div", { class: "mine" + (OFF.bySeat.has(me) ? " seat offer" : "") + (sel.picks.some(i => isSeatPick(i, me)) ? " seat picked" : "") + (v.battlefield.some(q => q.attacking === me) ? " attacked" : ""),
        "data-scroll": "mine", on: { click: e => { if (!e.target.closest(".card,.linkish")) onSeatClick(me); } } },
        spots(me)),
      Object.assign(playing ? playBar() : promptBar(p), { id: "prompt" }),
      youRow(v)),
    playing ? el("aside", { class: "side" }, movePanel(), pointedPanel()) : el("aside", { class: "side" },
      el("div", { class: "sidelist", "data-scroll": "side" },
        combatPanel(),
        el("div", { class: "panel" }, el("h3", {}, "The stack"), stackList()),
        effectsPanel(),
        exilePanel()),
      logPanel(),
      pointedPanel()),
  ];
  const typing = document.activeElement && document.activeElement.classList.contains("search") ? document.activeElement.selectionStart : null;
  app.replaceChildren(el("div", { class: "table" }, kids));
  app.querySelector("#prompt").dataset.scroll = "prompt" + (p ? p.requestId : "");
  drawPointed();
  fitCards();
  for (const e of app.querySelectorAll("[data-scroll]")) e.scrollTop = scrolled.get(e.dataset.scroll) || 0;
  const lg = app.querySelector(".log");
  if (lg) lg.scrollTop = lg.scrollHeight;   // newest at the bottom, in view
  // The search box is ready to type in when a question first shows, and keeps the caret through a redraw.
  const search = app.querySelector("#prompt .search");
  if (search && !S.game.end && (typing !== null || !sel.focused)) {
    search.focus();
    const at = typing === null ? search.value.length : typing;
    search.setSelectionRange(at, at);
    sel.focused = true;
  }
  if (playing) { markMove(); app.querySelector(".prompt .next").focus(); }
  else if (S.resolving && !S.game.end) app.querySelector(".resolvestop").focus();   // Enter stops
  if (S.game.end && !playing) app.append(endOverlay());
  else if (loopOpen(p) && !playing) {
    app.append(loopPopup());
  }
  else if (popDue(p)) {
    app.append(resolvePopup());
    if (!app.querySelector(".resolveover :focus")) app.querySelector(".resolveall").focus();
  }
}

const pointedPanel = () => el("div", { class: "panel pointedpanel" }, el("h3", {}, "Card you point at"), el("div", { id: "detail" }));

// One size for every card on the table: the largest at which all of your own cards are on screen.
function fitCards() {
  const table = app.querySelector(".table");
  if (!table) return;
  // The opponents' row gives way to your board first, but keeps as much as it uses, up to a quarter of the window
  // (250px at most): empty panels take no more room than they need. If your board still does not fit at the smallest
  // card, the row keeps less. Its panels scroll inside it, so what it uses is read from each panel, not from the row.
  const opps = table.querySelector(".opps");
  if (opps) opps.style.minHeight = "0";
  const used = opps ? Math.max(0, ...[...opps.children].map(e => e.scrollHeight + e.offsetHeight - e.clientHeight)) : 0;
  const most = Math.min(used, 250, window.innerHeight * 0.24);
  const widths = largeText ? [118, 108, 100, 92, 84, 76] : [96, 88, 80, 72];
  const fits = () => [...table.querySelectorAll(".mine, .hand")].every(e => e.scrollHeight <= e.clientHeight + 1);
  for (const share of [1, .75, .55]) {
    if (opps) opps.style.minHeight = most * share + "px";
    for (const w of widths) { table.style.setProperty("--cw", w + "px"); if (fits()) return; }
  }
}
window.addEventListener("resize", fitCards);

// ------------------------------------------------------------------ the game log (§2) and the combat panel (§3)
const COMBAT_STEPS = new Set(["BeginningOfCombat", "DeclareAttackers", "DeclareBlockers", "FirstStrikeDamage", "CombatDamage", "EndOfCombat"]);
function cap(t) { return t ? t[0].toUpperCase() + t.slice(1) : t; }
function logPart(pt, first) {
  const v = view();
  if (pt.t !== undefined) return first ? cap(pt.t) : pt.t;
  if (pt.card !== undefined) return el("button", { class: "linkish cardref", on: { click: () => showCard(pt.card) } }, nameOf(pt.card));
  const you = pt.seat === v.you.seat;
  const w = you ? (pt.poss ? "your" : "you") : (deckOf(pt.seat) || "Player " + (pt.seat + 1)) + (pt.poss ? "’s" : "");
  return el("span", { class: "who" + (you ? " me" : "") }, first ? cap(w) : w);
}
function logPanel() {
  const L = S.log;
  if (!L) return null;
  const lines = L.lines.map(l => el("li", { class: "ll " + l.kind }, l.parts.map((pt, k) => logPart(pt, k === 0))));
  return el("div", { class: "panel logpanel" },
    el("h3", {}, "Game log"),
    el("p", { class: "lognote" }, L.note + (L.total > L.lines.length ? " Showing the last " + L.lines.length + " of " + L.total + " lines." : "")),
    el("ol", { class: "log", "aria-label": "game log" }, lines.length ? lines : el("li", { class: "ll" }, "Nothing yet.")));
}
function combatPanel() {
  const v = view();
  if (!COMBAT_STEPS.has(v.step)) return null;
  const attackers = v.battlefield.filter(p => p.attacking !== null);
  if (!attackers.length) return el("div", { class: "panel combat" }, el("h3", {}, "Combat"), el("p", { class: "list" }, "No attackers."));
  const blockers = new Map();
  for (const b of v.battlefield) for (const x of b.blocking) { if (!blockers.has(x.oid)) blockers.set(x.oid, []); blockers.get(x.oid).push(b); }
  const lines = new Map();   // identical attackers, blocked alike, share a line
  for (const a of attackers) {
    const bl = blockers.get(a.oid) || [];
    const key = [a.def, a.controller, attackedName(a), bl.map(b => b.def).sort().join()].join("|");
    if (lines.has(key)) lines.get(key).n++; else lines.set(key, { a, bl, n: 1 });
  }
  const link = (def, label) => el("button", { class: "linkish cardref", on: { click: () => showCard(def) } }, label);
  return el("div", { class: "panel combat" }, el("h3", {}, "Combat"),
    el("ul", { class: "list combatlist" }, [...lines.values()].map(({ a, bl, n }) => {
      const by = new Map();
      for (const b of bl) by.set(b.def, (by.get(b.def) || 0) + 1);
      return el("li", {},
        link(a.def, nameOf(a.def) + (n > 1 ? " ×" + n.toLocaleString("en-US") : "")),
        " (" + seatName(a.controller) + ") attacks ", el("b", {}, attackedName(a)),
        by.size ? [(n > 1 ? ": each blocked by " : ": blocked by "), [...by].map(([def, k], i) => [i ? ", " : "", link(def, nameOf(def) + (k > 1 ? " ×" + k : ""))])] : ": not blocked");
    })));
}

function isSeatPick(i, seat) { const p = prompt_(); const o = p && p.options[i]; return o && o.target && o.target.type === "Player" && o.target.seat === seat; }

const MANA = ["W", "U", "B", "R", "G", "C"];
function seatPanel(s) {
  const v = view();
  const out = s.hasLost || s.hasLeft;
  const dmgToMe = v.seats[v.you.seat].commanderDamageTaken.filter(d => d.fromSeat === s.seat).reduce((a, d) => a + d.amount, 0);
  const cmdr = s.commanderCasts.length ? s.commanderCasts[0].def : (s.commandZone[0] && s.commandZone[0].def);
  const inZone = s.commandZone.length > 0;
  const offered = OFF.bySeat.has(s.seat);
  const picked = sel.picks.some(i => isSeatPick(i, s.seat));
  const attacked = v.battlefield.some(p => p.attacking === s.seat);
  const dmgFromMe = s.commanderDamageTaken.filter(d => d.fromSeat === v.you.seat);
  return el("section", {
      class: "seat" + (out ? " out" : "") + (v.activePlayer === s.seat ? " active" : "") + (offered ? " offer" : "") + (picked ? " picked" : "") + (attacked ? " attacked" : ""),
      "data-seat": s.seat, on: { click: e => { if (!e.target.closest(".card,.linkish")) onSeatClick(s.seat); } },
      "aria-label": deckOf(s.seat) },
    el("div", { class: "seathead" },
      el("div", { class: "seatname" }, el("h2", {}, deckOf(s.seat)), v.monarch === s.seat ? el("span", { class: "monarch" }, "Monarch") : null,
        v.activePlayer === s.seat ? el("span", { class: "tag turnmark" }, "their turn") : null,
        attacked ? el("span", { class: "tag atk" }, "being attacked") : null,
        el("span", { class: "deckname" }, s.name + ", computer" + (out ? (s.hasLeft ? ", left the game" : ", lost") : ""))),
      el("div", { class: "life" + (s.life <= 10 ? " low" : ""), title: "life " + s.life }, short(s.life), s.life <= 10 ? el("small", {}, "low") : null)),
    el("div", { class: "facts" },
      el("span", {}, "Hand ", el("b", {}, short(s.handSize))),
      el("button", { class: "linkish", on: { click: () => showList(deckOf(s.seat) + "’s graveyard", s.graveyard, "Owner: " + deckOf(s.seat)) } }, "Graveyard " + shortText(s.graveyard.length)),
      el("span", {}, "Library ", el("b", {}, short(s.librarySize))),
      s.poison ? el("span", {}, "Poison ", el("b", {}, short(s.poison))) : null,
      el("span", {}, "Commander ", el("b", {}, cmdr ? nameOf(cmdr) : "?"), inZone ? " (in command zone)" : ""),
      el("span", {}, "Commander damage to you ", el("b", {}, short(dmgToMe))),
      el("span", { class: "dealt" }, "Commander damage from you ", dmgFromMe.length
        ? dmgFromMe.map((d, k) => [k ? ", " : "", el("b", {}, short(d.amount)), " (" + nameOf(d.def) + ")"])
        : el("b", {}, 0)),
      taxLines(s, "them")),
    opponentMana(s),
    spots(s.seat));
}

// Each player's own spots, by the card's types as the view gives them: a creature with creatures, a land with lands.
// A mana rock or Treasure (an artifact that makes mana) has a spot of its own next to the lands.
const SPOTS = ["Creature", "Planeswalker", "Battle", "Artifact", "Enchantment", "Other", "Rock", "Land"];
const SPOT_NAMES = { Creature: "Creatures", Planeswalker: "Planeswalkers", Battle: "Battles", Artifact: "Artifacts", Enchantment: "Enchantments", Other: "Other", Rock: "Mana rocks", Land: "Lands" };
const typeSpot = p => ["Creature", "Land", "Planeswalker", "Battle", "Artifact", "Enchantment"].find(t => p.types.includes(t)) || "Other";
const spotOf = p => { const t = typeSpot(p); return t === "Artifact" && p.mana ? "Rock" : t; };
function spots(seat) {
  const all = view().battlefield;
  const present = new Set(all.map(p => p.oid));
  const on = new Map();   // host -> what is attached to it, whoever controls it
  for (const p of all) if (p.attachedTo && present.has(p.attachedTo.oid)) {
    if (!on.has(p.attachedTo.oid)) on.set(p.attachedTo.oid, []);
    on.get(p.attachedTo.oid).push(p);
  }
  const mine = all.filter(p => p.controller === seat && !(p.attachedTo && present.has(p.attachedTo.oid)));
  const piles = pileUp(mine);
  const zones = new Map();
  for (const kind of SPOTS) {
    const list = piles.filter(g => spotOf(g[0]) === kind);
    if (!list.length) continue;
    zones.set(kind, el("div", { class: "zone " + kind.toLowerCase(), "aria-label": SPOT_NAMES[kind] }, el("h4", {}, SPOT_NAMES[kind]),
      el("div", { class: "cards" }, kind === "Land" ? landPiles(list, on) : list.map(g => g.length > 1 ? pileSlot(g) : permSlot(g[0], on)))));
  }
  const beside = [zones.get("Rock"), zones.get("Land")].filter(Boolean);
  const out = [...zones].filter(([kind]) => kind !== "Rock" && kind !== "Land").map(([, z]) => z);
  if (beside.length) out.push(el("div", { class: "manaside" }, beside));
  return el("div", { class: "spots" }, out.length ? out : el("p", { class: "none" }, "Nothing on the battlefield"));
}

// ------------------------------------------------------------------ land piles
// Lands are grouped by the mana they make: one colour each, then those that make several, then those that make none.
// Within a group they lie in diagonal piles of up to four, every name showing; tapped ones in their own sideways piles
// beside the untapped. Identical token lands keep their counted pile, and a land with something on it lies alone.
const LAND_GROUPS = ["W", "U", "B", "R", "G", "C", "several", "none"];
const LAND_PILE = 4;
const landGroup = p => { const c = (p.mana && p.mana.colors) || []; return c.length > 1 ? "several" : c[0] || "none"; };
function landPiles(list, on) {
  const alone = list.filter(g => g.length > 1 || on.has(g[0].oid));
  const loose = list.filter(g => !alone.includes(g)).map(g => g[0])
    .sort((a, b) => nameOf(a.def).localeCompare(nameOf(b.def)) || a.oid - b.oid);
  const groups = LAND_GROUPS.map(key => {
    const lands = loose.filter(p => landGroup(p) === key);
    if (!lands.length) return null;
    const piles = [false, true].flatMap(tapped => {
      const these = lands.filter(p => p.tapped === tapped), out = [];
      for (let i = 0; i < these.length; i += LAND_PILE) out.push(landPile(these.slice(i, i + LAND_PILE), tapped));
      return out;
    });
    return el("div", { class: "landgroup", "data-mana": key }, piles);
  });
  return [...groups, ...alone.map(g => g.length > 1 ? pileSlot(g) : permSlot(g[0], on))];
}
function landPile(lands, tapped) {
  return el("div", { class: "slot landpile" + (tapped ? " sideways" : ""), style: "--n:" + lands.length },
    lands.map((p, i) => { const card = permCard(p, " inpile"); card.style.setProperty("--i", i); return card; }));
}

// ------------------------------------------------------------------ mana
const colorPips = (pool, cls) => MANA.map(k => {
  const tagged = (pool.piles || []).filter(p => p.color === k);
  const n = (pool[k] || 0) + tagged.reduce((a, p) => a + p.count, 0);
  const marks = [...new Set(tagged.flatMap(p => [p.restricted ? "restricted" : null, p.kept ? "kept" : null]).filter(Boolean))];
  return el("span", { class: "pip " + (cls || "") + (n ? "" : " zero"), "data-color": k, title: n + " " + MANA_NAMES[k] + (marks.length ? " (some " + marks.join(" and ") + ")" : "") },
    manaSymbol(k), el("b", {}, shortText(n)), marks.length ? el("span", { class: "marked" }, "*") : null);
});
const NO_POOL = { piles: [] };
const taggedLines = pool => (pool.piles || []).length
  ? el("div", { class: "facts piles", "aria-label": "tagged mana" }, pool.piles.map(p => el("span", {}, "* " + pileText(p)))) : null;
const readyText = (n, atLeast) => (atLeast ? "at least " : "") + shortText(n) + " mana ready";
function opponentMana(s) {
  const pool = s.manaPool || NO_POOL, more = s.moreMana;
  return el("div", { class: "manaline" },
    el("span", { class: "pool", role: "group", "aria-label": "floating mana" }, colorPips(pool)),
    el("span", { class: "ready" }, readyText(more ? more.total : 0, more && more.atLeast)),
    taggedLines(pool));
}
// What you can still tap for: the total, then each colour by itself. A colour is "up to", never a sum; where the engine
// says the number may be higher, "at least".
function stillTapFor(more) {
  const head = el("span", {}, "You can still tap for");
  if (!more) return el("div", { class: "pool tapfor", "aria-label": "mana you can still make" }, head, el("span", { class: "ready" }, "nothing more"));
  return el("div", { class: "pool tapfor", "aria-label": "mana you can still make" }, head,
    el("span", { class: "ready" }, (more.atLeast ? "at least " : "") + shortText(more.total) + " mana, each colour " + (more.colorsAtLeast ? "at least" : "up to") + ":"),
    MANA.filter(k => more[k]).map(k => el("span", { class: "pip", "data-color": k, title: (more.colorsAtLeast ? "at least " : "up to ") + more[k] + " " + MANA_NAMES[k] },
      manaSymbol(k), el("b", {}, shortText(more[k])))));
}

// ------------------------------------------------------------------ token piles
// Tokens share a pile only when everything the view says about them is equal, what points at them included (a target
// on the stack, a blocker, a lasting effect), and the question pending treats them alike. "Family" is that without
// what you have picked so far; a pile is a family's members picked the same way.
let FAMILY = null;
function families() {
  const v = view();
  const refs = new Map();
  const ref = (oid, what) => { if (!refs.has(oid)) refs.set(oid, []); refs.get(oid).push(what); };
  for (const s of v.stack) for (const t of s.targets) if (t.oid !== undefined) ref(t.oid, "t" + s.sid);
  for (const b of v.battlefield) {
    for (const x of b.blocking) ref(x.oid, "b" + b.oid);
    if (b.attackingPlaneswalker) ref(b.attackingPlaneswalker.oid, "w" + b.oid);
  }
  (v.chosenEffects || []).forEach((e, i) => e.affected.forEach(a => ref(a.oid, "e" + i)));
  const p = prompt_();
  const together = new Set(p && p.mustAttackTogether ? p.mustAttackTogether.creatures.map(c => c.oid) : []);
  const offered = oid => (OFF.byOid.get(oid) || []).map(x => {
    const { i, oid: _, plan, attackerPick, walkerPick, target, noTarget, ...rest } = x;
    return JSON.stringify([rest, attackerPick !== undefined, walkerPick !== undefined, target ? target.type : null, noTarget ? noTarget.reason : null]);
  }).sort();
  const of = new Map(), members = new Map();
  for (const q of v.battlefield) {
    if (!q.isToken || q.attachedTo || q.attachedHere.length) continue;
    const { oid, ...same } = q;
    const key = JSON.stringify([same, refs.get(oid) || null, offered(oid), together.has(oid)]);
    of.set(oid, key);
    if (!members.has(key)) members.set(key, []);
    members.get(key).push(q);
  }
  return { of, members };
}
// What you have picked of one permanent so far, as the pending question counts it.
function pickState(oid) {
  const p = prompt_();
  const list = p && OFF.byOid.get(oid);
  if (!list) return "";
  return list.filter(x => x.i !== undefined).map(x => {
    if (p.mode === "attack" || p.mode === "block") {
      const pair = PAIRED.get(x.i);
      const what = pair === undefined ? "" : p.mode === "block" ? "to " + (FAMILY.of.get(x.attackers[pair].oid) || x.attackers[pair].oid) : "to " + pair;
      return what + (sel.armed === x.i ? " armed" : "");
    }
    if (p.mode === "retarget") { const q = sel.pairs.find(y => y[1] === x.i); return q ? "place " + q[0] : ""; }
    return PICKED.has(x.i) ? "picked " + (x.makes || "") : "";
  }).filter(Boolean).join();
}
let PICKED = new Set(), PAIRED = new Map();
function pileUp(list) {
  const piles = new Map(), out = [];
  for (const q of list) {
    const family = FAMILY.of.get(q.oid);
    if (family === undefined) { out.push([q]); continue; }
    const key = family + pickState(q.oid);
    if (!piles.has(key)) { const g = []; piles.set(key, g); out.push(g); }
    piles.get(key).push(q);
  }
  return out;
}
const HUGE_PILE = 100;
function pileSlot(g) {
  const q = g[0], n = g.length, huge = n >= HUGE_PILE, count = n.toLocaleString("en-US");
  const card = permCard(q);
  card.classList.add("pile");
  card.setAttribute("aria-label", count + " × " + nameOf(q.def) + (q.tapped ? ", tapped" : ""));
  card.dataset.count = n;
  if (huge) {
    // A huge pile (picture 2): the number first, then the name, each one's size and what sets the pile apart.
    const marks = [q.summoningSick && q.types.includes("Creature") ? "just arrived" : null, q.tapped ? "tapped" : null,
      q.attacking !== null ? "attacking " + attackedName(q) : null, q.blocking.length ? "blocking" : null,
      q.plusOne ? "+1/+1 ×" + shortText(q.plusOne) : null, ...q.counters.map(c => keywordText(c.name) + " ×" + shortText(c.count)),
      q.damage ? "damaged" : null, card.classList.contains("picked") ? "✓ picked" : null].filter(Boolean);
    const colors = (q.colors || []).map(c => manaSymbol(COLOR_LETTER[c] || c[0]));
    const symbols = el("span", { class: "pilemarks" }, colors), number = el("b", { class: "pilecount" }, count);
    const name = el("span", { class: "namebar" }, el("span", { class: "nm" }, nameOf(q.def)));
    const each = q.power !== null && q.power !== undefined ? el("span", { class: "each" }, shortText(q.power) + "/" + shortText(q.toughness) + " each") : null;
    const labels = el("span", { class: "tags" }, marks.map(t => el("span", { class: "tag" }, t)));
    const face = card.querySelector("img.face");
    if (face) card.replaceChildren(name, face, el("span", { class: "over-info" }, number, each, labels));
    else card.replaceChildren(symbols, number, name, each, labels);
  } else card.append(el("span", { class: "count" }, "×" + count));
  return el("div", { class: "slot pile" + (huge ? " huge" : "") + (q.tapped ? " turned" : "") }, card);
}
// A click on a pile: how many of it the pending question takes. Anything else acts on one of them.
function onPileClick(oid, ev) {
  const p = prompt_(); if (!p || busy) return;
  const list = OFF.byOid.get(oid); if (!list) return;
  const members = FAMILY.members.get(FAMILY.of.get(oid));
  // A blocker is armed and an attacker pile is clicked: it blocks the one with the fewest blockers so far.
  if (p.mode === "block" && sel.armed !== null && list.some(x => x.attackerPick !== undefined)) {
    const k = fewestBlocked(p, p.options[sel.armed], members);
    if (k >= 0) { sel.pairs = sel.pairs.filter(q => q[0] !== sel.armed); sel.pairs.push([sel.armed, k]); sel.armed = null; return render(); }
  }
  const many = (p.mode === "attack" && sel.armed === null) || p.mode === "block" || p.mode === "sources" || (p.mode === "select" && p.max !== 1);
  if (many && members.length > 1 && list.some(x => x.i !== undefined)) return choosePile(p, members);
  onCardClick(oid, ev);
}
function fewestBlocked(p, blocker, attackers, taken) {
  const count = taken || new Map();
  if (!taken) for (const [i, k] of sel.pairs) { const oid = p.options[i].attackers[k].oid; count.set(oid, (count.get(oid) || 0) + 1); }
  const here = new Set(attackers.map(a => a.oid));
  let best = -1, least = Infinity;
  blocker.attackers.forEach((a, k) => { if (here.has(a.oid) && (count.get(a.oid) || 0) < least) { best = k; least = count.get(a.oid) || 0; } });
  return best;
}
// The rows a pile can be shared among, each with how many are there now and how to put one there. The answer built
// is the same one clicking each token builds.
function pileRows(p, members) {
  const option = q => (OFF.byOid.get(q.oid) || []).find(x => x.i !== undefined);
  const first = option(members[0]);
  if (p.mode === "attack") return Array.from({ length: attackTargets(first) }, (_, k) => ({
    label: attackTarget(first, k),
    has: q => sel.pairs.some(y => y[0] === option(q).i && y[1] === k),
    put: q => sel.pairs.push([option(q).i, k]) }));
  if (p.mode === "block") {
    const groups = new Map();   // identical attackers are one row
    for (const a of first.attackers) {
      const key = FAMILY.of.get(a.oid) || a.oid;
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push(a);
    }
    const count = new Map();
    const family = new Set(members.map(q => option(q).i));
    for (const [i, k] of sel.pairs) if (!family.has(i)) { const oid = p.options[i].attackers[k].oid; count.set(oid, (count.get(oid) || 0) + 1); }
    return [...groups.values()].map(g => {
      const oids = new Set(g.map(a => a.oid));
      return {
        label: countWords(g.map(a => objName(a.oid))),
        has: q => sel.pairs.some(y => y[0] === option(q).i && oids.has(p.options[y[0]].attackers[y[1]].oid)),
        put: q => {
          const o = option(q), k = fewestBlocked(p, o, g, count);
          if (k < 0) return;
          count.set(o.attackers[k].oid, (count.get(o.attackers[k].oid) || 0) + 1);
          sel.pairs.push([o.i, k]);
        } };
    });
  }
  if (p.mode === "sources") {
    const kinds = [...new Set((OFF.byOid.get(members[0].oid) || []).map(x => x.makes))];
    const of = (q, m) => (OFF.byOid.get(q.oid) || []).find(x => x.makes === m);
    return kinds.map(m => ({ label: "Tap for " + m, has: q => sel.picks.includes(of(q, m).i), put: q => sel.picks.push(of(q, m).i) }));
  }
  return [{ label: "How many", has: q => sel.picks.includes(option(q).i), put: q => sel.picks.push(option(q).i) }];
}
function choosePile(p, members) {
  const rows = pileRows(p, members);
  const mine = new Set(members.flatMap(q => (OFF.byOid.get(q.oid) || []).map(x => x.i)));
  // A choice with an upper limit leaves room only for what is not picked elsewhere.
  const room = p.mode === "select" && p.max !== null ? Math.min(members.length, p.max - sel.picks.filter(i => !mine.has(i)).length) : members.length;
  const inputs = rows.map(r => el("input", { type: "number", min: 0, max: room, value: members.filter(r.has).length, "aria-label": r.label }));
  const problem = el("p", { class: "err", role: "alert" });
  const over = el("div", { class: "over pilechooser" });
  const apply = counts => {
    const now = prompt_();
    over.remove();
    if (!now || now.requestId !== p.requestId) return;
    if (p.mode === "attack" || p.mode === "block") sel.pairs = sel.pairs.filter(y => !mine.has(y[0]));
    else sel.picks = sel.picks.filter(i => !mine.has(i));
    sel.armed = null;
    let at = 0;
    rows.forEach((r, k) => { for (let c = 0; c < counts[k]; c++) r.put(members[at++]); });
    render();
  };
  const typed = () => {
    const counts = inputs.map(i => Math.max(0, Math.floor(Number(i.value) || 0)));
    if (counts.reduce((a, b) => a + b, 0) > room) { problem.textContent = "That is more than " + room.toLocaleString("en-US") + "."; return; }
    apply(counts);
  };
  over.addEventListener("click", e => { if (e.target === over) over.remove(); });
  over.addEventListener("keydown", e => { if (e.key === "Escape") over.remove(); if (e.key === "Enter" && e.target.tagName === "INPUT") typed(); });
  over.append(el("div", { class: "box" },
    el("h2", {}, members.length.toLocaleString("en-US") + " × " + nameOf(members[0].def)),
    el("p", {}, p.mode === "attack" ? "How many attack each?" : p.mode === "block" ? "How many block each?" : "How many?"),
    rows.map((r, k) => el("div", { class: "pilerow" }, el("span", {}, r.label), inputs[k],
      el("button", { class: "btn all", on: { click: () => apply(rows.map((_, j) => j === k ? room : 0)) } }, room === members.length ? "All" : "All " + room))),
    problem,
    el("p", {}, el("button", { class: "btn primary", on: { click: typed } }, "OK"), " ",
      el("button", { class: "btn", on: { click: () => apply(rows.map(() => 0)) } }, "None"), " ",
      el("button", { class: "btn quiet", on: { click: () => over.remove() } }, "Cancel"))));
  document.body.append(over);
  inputs[0].select();
}

// The planeswalker a creature attacks, or else the player.
const attackedName = p => p.attackingPlaneswalker ? objName(p.attackingPlaneswalker.oid) : seatName(p.attacking);

// The engine names a keyword "first_strike"; a card says "first strike".
// Protection and landwalk carry their argument after a colon.
const COLOR_WORDS = { W: "white", U: "blue", B: "black", R: "red", G: "green" };
function keywordText(k) {
  const at = k.indexOf(":");
  if (at < 0) return k.replace(/^cant_/, "can’t_").replaceAll("_", " ");
  const name = k.slice(0, at), arg = k.slice(at + 1);
  if (name === "protection") {
    if (/^[WUBRG]([ ,+]*[WUBRG])*$/.test(arg)) return "protection from " + arg.match(/[WUBRG]/g).map(c => COLOR_WORDS[c]).join(" and ");
    if (arg === "outsideCommanderIdentity") return "protection from colors outside your commander’s identity";
    if (arg === "@chosen:color") return "protection from the chosen color";
    return "protection from " + arg.replaceAll("_", " ");
  }
  if (name === "landwalk") {
    try {
      const w = JSON.parse(arg);
      const nonbasic = (w.notSupertypes || []).includes("Basic") ? "nonbasic " : "";
      return nonbasic + ((w.subtypes || [])[0] || "land").toLowerCase() + "walk";
    } catch (e) { return "landwalk"; }
  }
  return name.replaceAll("_", " ");
}
const roman = n => ["0", "I", "II", "III", "IV", "V", "VI"][n] || String(n);
// The copy of a prepare spell that waits in exile (PlayerApi 1.36.0).
const preparedCopy = oid => view().exile.find(c => c.oid === oid && c.preparedBy);
// "Attacking costs {2} per creature until X's next turn" (PlayerApi 1.35.0).
function taxLines(s, who) {
  return (s.attackTaxes || []).map(t => el("span", { class: "tag atk" }, "attacking " + who + " costs " + t.cost + " per creature until " +
    (t.untilTurnOf === view().you.seat ? "your" : seatName(t.untilTurnOf) + "’s") + " next turn"));
}
// Numbers above 9,999 are shortened ("12.3K"); the exact number shows on hover.
function shortText(n) {
  const a = Math.abs(n);
  if (!(a > 9999)) return String(n);
  const [size, letter] = [[1e12, "T"], [1e9, "B"], [1e6, "M"], [1e3, "K"]].find(([s]) => a >= s);
  return (n < 0 ? "-" : "") + Math.floor(a / size * 10) / 10 + letter;   // rounded down: never shows more than there is
}
const short = n => (Math.abs(n) > 9999 ? el("span", { title: n.toLocaleString("en-US") }, shortText(n)) : String(n));

// Our own drawn symbols (20×20), no Wizards files or fonts. Each mana colour has its own shape, not only its own colour.
const SYMBOLS = {
  W: '<circle cx="10" cy="10" r="3.4"/><path d="M10 2v3M10 15v3M2 10h3M15 10h3M4.4 4.4l2.1 2.1M13.5 13.5l2.1 2.1M4.4 15.6l2.1-2.1M13.5 6.5l2.1-2.1" stroke="currentColor" stroke-width="1.8"/>',
  U: '<path d="M10 2.5c3 4.2 5 6.7 5 9.6a5 5 0 0 1-10 0c0-2.9 2-5.4 5-9.6z"/>',
  B: '<path d="M10 3a6.3 6.3 0 0 0-3.6 11.5V17h2v-2h1v2h1.2v-2h1v2h2v-2.5A6.3 6.3 0 0 0 10 3zM7.6 11.6a1.7 1.7 0 1 1 0-3.4 1.7 1.7 0 0 1 0 3.4zm4.8 0a1.7 1.7 0 1 1 0-3.4 1.7 1.7 0 0 1 0 3.4z" fill-rule="evenodd"/>',
  R: '<path d="M10.8 2c.6 3.3 4.7 5 4.7 9.4A5.5 5.5 0 0 1 10 17a5.3 5.3 0 0 1-5.5-5.3c0-2 1-3.5 2.3-4.6 0 1.6.7 2.6 1.7 3C8 6.6 9 4 10.8 2z"/>',
  G: '<path d="M10 2.5 5.5 8H7l-3 4h4.7v5h2.6v-5H16l-3-4h1.5z"/>',
  C: '<path d="M10 2.5 16 10l-6 7.5L4 10z"/>',
  Creature: '<ellipse cx="10" cy="13" rx="4.2" ry="3.6"/><ellipse cx="4.6" cy="8.6" rx="1.9" ry="2.4"/><ellipse cx="8" cy="5" rx="1.9" ry="2.5"/><ellipse cx="12.4" cy="5" rx="1.9" ry="2.5"/><ellipse cx="15.6" cy="8.6" rx="1.9" ry="2.4"/>',
  Artifact: '<path d="M6 2.5h8v2h-1.5c0 1.6 3 3 3 6.3 0 2.8-2 4.7-3.8 5.2v1.5H8.3V16c-1.8-.5-3.8-2.4-3.8-5.2 0-3.3 3-4.7 3-6.3H6z"/>',
  Enchantment: '<circle cx="10" cy="10" r="3.6"/><path d="M10 1.5l1.6 4.2h-3.2zM10 18.5l-1.6-4.2h3.2zM1.5 10l4.2-1.6v3.2zM18.5 10l-4.2 1.6V8.4zM4 4l4.1 1.9L5.9 8.1zM16 16l-4.1-1.9 2.2-2.2zM16 4l-1.9 4.1-2.2-2.2zM4 16l1.9-4.1 2.2 2.2z"/>',
  Instant: '<path d="M11.5 1.5 4.5 11h4l-1 7.5 8-10.5h-4.3z"/>',
  Sorcery: '<path d="M9 2c3 2.500 6.500 5 6.500 9.500A5.5 6 0 0 1 4.500 12c0-2 1-3 2-3.500 0 1.500.500 2.300 1.500 2.500C7 8 7.500 5 9 2z"/><path d="M3 18h14" stroke="currentColor" stroke-width="1.800"/>',
  Land: '<path d="M1.5 16.5 7.5 6l3.3 5.5L13 8.5l5.500 8z"/>',
  Planeswalker: '<path d="M10 1.5 12 9l5.500-3.500-2.800 7.500L12 12l-2 6.500L8 12l-2.700 1-2.800-7.500L8 9z"/>',
  Battle: '<path d="M4 3h12v7c0 4-3.500 6.500-6 8-2.500-1.500-6-4-6-8z"/>',
  Equipment: '<path d="M16.500 2 17 6l-7.800 7.800 1.500 1.500-1.400 1.400-2.200-2.200-2.800 3.200-1.500-1.500 3.100-2.800-2.200-2.200 1.400-1.400 1.500 1.500L14.400 4z"/>',
};
const MANA_NAMES = { W: "white mana", U: "blue mana", B: "black mana", R: "red mana", G: "green mana", C: "colourless mana" };
// The strings above are the page's own: nothing from a game ever goes through innerHTML.
function drawn(name, cls) {
  const s = document.createElement("span");
  s.className = cls;
  s.innerHTML = '<svg viewBox="0 0 20 20" fill="currentColor" aria-hidden="true">' + SYMBOLS[name] + "</svg>";
  return s;
}
function manaSymbol(code) {
  if (SYMBOLS[code] && code.length === 1) { const s = drawn(code, "mana " + code); s.title = MANA_NAMES[code]; return s; }
  // A number, X, or a symbol with two halves: written out.
  return el("span", { class: "mana N", title: "{" + code + "}" }, code.length > 3 ? code.slice(0, 3) : code);
}
// What a spell costs now, with the printed cost beside it when they differ. The engine states the price only while you
// pay and when it refuses a cast, and never says which permanent changed it.
function priced(def, price) {
  const f = def && facts(def);
  return f && f.cost && f.cost !== price ? price + " (printed " + f.cost + ")" : price;
}
function manaCost(cost) {
  const codes = (cost.match(/\{[^}]+\}/g) || []).map(c => c.slice(1, -1));
  return el("span", { class: "cost", role: "img", "aria-label": "cost " + cost }, codes.map(manaSymbol));
}
const TYPE_ORDER = ["Creature", "Planeswalker", "Battle", "Land", "Artifact", "Enchantment", "Instant", "Sorcery"];
const mainType = types => TYPE_ORDER.find(t => types.includes(t)) || types[0] || "";

// The engine's card text opens with a line of name, cost and types, which a card face already shows.
function rulesText(def, p) {
  const f = facts(def);
  const text = (p && p.text) || (f && f.text) || "";
  const [first, ...rest] = text.split("\n");
  return f && first.startsWith(f.name + " ") && first.includes(" — ") ? rest.join("\n") : text;
}

// The downloaded pictures of a card, front then back: the server names them by definition. An adventure or prepared
// spell is on its card's front; "::back" is the other side. Without one the plain face stays.
function artOf(def) {
  const art = (S && S.art) || {};
  if (art[def]) return art[def];
  const [base, part] = def.split("::");
  if (part === "adventure" || part === "prepare") return art[base] || null;
  if (part === "back") return art[base] && art[base][1] ? [art[base][1]] : null;
  return null;
}
const picture = src => el("img", { class: "face", src, alt: "", draggable: "false" });

// A card's face. full = the card pointed at: every label, every line, nothing cut.
function cardBody(def, p, full) {
  const f = facts(def) || {};
  const types = p ? p.types : (f.types || []);
  const subs = p ? p.subtypes : (f.subtypes || []);
  const kws = p ? p.keywords : (f.keywords || []);
  const power = p ? p.power : f.power, tough = p ? p.toughness : f.toughness;
  const tags = [];
  if (p) {
    const tag = (text, kind) => tags.push(el("span", { class: "tag" + (kind ? " " + kind : "") }, text));
    if (p.attacking !== null) tag("attacking " + attackedName(p), "atk");
    if (p.blocking.length) tag("blocking " + countWords(p.blocking.map(b => objName(b.oid))), "blk");
    if (p.tapped && full) tag("tapped");
    if (p.summoningSick && types.includes("Creature")) tag("summoning sick", "sick");
    if (p.loyalty !== undefined) tag(["loyalty ", short(p.loyalty)]);
    if (p.level !== undefined || subs.includes("Class")) tag("level " + (p.level || 1));
    if (p.goadedBy) tag("goaded by " + p.goadedBy.map(seatName).join(" and "), "atk");
    if (p.noCombatDamage) tag("deals no combat damage this turn");
    if (p.isCommander) tag("commander");
    if (p.isToken) tag("token");
    if (p.plusOne) tag(["+1/+1 ×", short(p.plusOne)]);
    // A Saga's lore counters are its current chapter (714.2).
    for (const c of p.counters) tag(c.name === "lore" && subs.includes("Saga") ? "chapter " + roman(c.count) : [keywordText(c.name) + " counter ×", short(c.count)]);
    if (p.prepared) tag("prepared: " + (preparedCopy(p.prepared.oid) ? "can cast " + nameOf(preparedCopy(p.prepared.oid).def) : "has a spell to cast"));
    if (p.attachedTo) tag("on " + objName(p.attachedTo.oid));
    if (p.attachedHere.length) tag("with " + countWords(p.attachedHere.map(a => objName(a.oid))));
    if (p.ward) tag("ward " + p.ward);
    if (p.chosen) tag("Chosen: " + (COLOR_WORDS[p.chosen] || p.chosen));
    if (p.transformed) tag("back face up");
    if (p.damage && full) tag(["damage marked: ", short(p.damage)], "atk");
  }
  const hasPt = power !== null && power !== undefined;
  const typeLine = types.join(" ") + (subs.length ? " — " + subs.join(" ") : "");
  const kind = subs.includes("Equipment") ? "Equipment" : subs.includes("Aura") ? "Aura" : mainType(types);
  const symbol = SYMBOLS[kind] ? kind : mainType(types);
  const rules = rulesText(def, p);
  const text = [
    kws.length ? el("span", { class: "kw" }, kws.map(keywordText).join(", ")) : null,
    rules ? el("span", { class: "kw" }, rules) : null,
  ];
  const colors = (p ? p.colors : f.colors) || [];
  // Only a mana cost goes in the cost corner. A card or token with colours and no cost says them in words under its type
  // (words, not symbols or a tint alone: symbols there read as a cost, and a tint can't be told apart by everyone).
  const marks = f.cost ? manaCost(f.cost) : null;
  const colorWords = !f.cost && colors.length ? el("span", { class: "colorwords" }, colors.map(c => cap(COLOR_WORDS[COLOR_LETTER[c] || c] || c)).join(" ")) : null;
  // A land shows what it makes, large, in the art: square tiles, so it can't be read as a casting cost in the corner.
  const makes = landMana(def, p);
  const landSymbols = makes && makes.length ? el("span", { class: "landmana" + (makes.length > 2 ? " many" : ""), role: "img", "aria-label": "makes " + makes.map(c => MANA_NAMES[c]).join(", "), title: "Makes " + makes.map(c => MANA_NAMES[c]).join(", ") },
    makes.map(c => drawn(c, "mana " + c))) : null;
  const name = el("span", { class: "namebar" }, p && p.tapped && (p.attachedTo || p.types.includes("Land")) ? el("span", { class: "tapmark", title: "tapped" }, "⟳ ") : null,
    el("span", { class: "nm" }, nameOf(def)));
  const pt = hasPt ? el("span", { class: "pt" + (p && p.damage ? " hurt" : ""), title: power + "/" + tough + (p && p.damage ? ", " + p.damage + " damage" : "") },
    shortText(power) + "/" + shortText(tough) + (p && p.damage ? " (" + shortText(p.damage) + " dmg)" : "")) : null;
  const art = artOf(def);
  if (art) return artBody(def, p, full, f, art, name, tags, pt);
  return [
    name,
    el("span", { class: "art", title: typeLine }, marks, landSymbols || (SYMBOLS[symbol] ? drawn(symbol, "typesym") : null), el("span", { class: "tl" }, full ? typeLine : kind), colorWords),
    el("span", { class: "rules" }, tags.length ? el("span", { class: "tags" }, tags) : null, text),
    pt,
  ];
}
// A card with its picture: the name strip, the picture whole (never cropped), and over it only what the picture can't
// know: what the card has gained or changed, and its size now. The printed card says the rest.
function artBody(def, p, full, f, art, name, tags, pt) {
  const note = text => tags.push(el("span", { class: "tag" }, text));
  if (p) {
    const more = (p.keywords || []).filter(k => !(f.keywords || []).includes(k));
    if (more.length) note("has " + more.map(keywordText).join(", "));
    const other = (a, b) => b && [...(a || [])].sort().join() !== [...b].sort().join();
    if (other(p.types, f.types)) note("now " + p.types.join(" "));
    if (other(p.colors, f.colors)) note("now " + (p.colors.map(c => COLOR_WORDS[COLOR_LETTER[c] || c] || c).join(" ") || "colorless"));
    if (p.text && p.text !== f.text) note(full ? "text now:" : "text changed");
  }
  // The plain size is on the picture already.
  const size = p && pt && (full || p.power !== f.power || p.toughness !== f.toughness || p.damage) ? pt : null;
  const over = el("span", { class: "over-info" }, tags.length ? el("span", { class: "tags" }, tags) : null,
    p && p.text && p.text !== f.text && full ? el("span", { class: "kw" }, p.text) : null, size);
  if (!full) return [name, picture(art[p && p.transformed ? 1 : 0] || art[0]), over];
  // The card pointed at: both sides of a two-sided card that isn't on the table.
  const shown = p ? [art[p.transformed ? 1 : 0] || art[0]] : art;
  return [name, ...shown.map(picture), over];
}

function cardClasses(oid, def, colors, p) {
  const perm = p;
  const list = OFF.byOid.get(oid);
  p = prompt_();
  let c = "card " + colorClass(def, colors, perm);
  if (list) {
    const pickedHere = p && (picking(p) || p.mode === "sources" ? list.some(x => sel.picks.includes(x.i))
      : (p.mode === "attack" || p.mode === "block") ? list.some(x => x.i !== undefined && sel.pairs.some(q => q[0] === x.i)) : false);
    if (pickedHere) c += " picked";
    else if (list.every(x => x.noTarget)) c += " notarget";
    else {
      c += " offer";
      if (p.kind === "PriorityActionRequest" && !list.some(a => a.payable || a.affordable)) c += " dim";
    }
    if ((p.mode === "attack" || p.mode === "block") && sel.armed !== null && list.some(x => x.i === sel.armed)) c += " armed";
  }
  return c;
}

const cardEvents = (def, p, key) => ({ mouseenter: () => pointAt(def, p, key), focus: () => pointAt(def, p, key) });

function permCard(p, extra) {
  const clickable = OFF.byOid.has(p.oid);
  return el(clickable ? "button" : "div", {
    class: cardClasses(p.oid, p.def, p.colors, p) + (p.tapped ? " tapped" : "") + (p.attacking !== null ? " attacker" : "") + (p.blocking.length ? " blocker" : "") + (extra || ""),
    tabindex: clickable ? null : "0",
    "aria-label": nameOf(p.def) + (p.tapped ? ", tapped" : ""), "data-oid": p.oid, title: blockedReasons(p.oid).join("\n") || null,
    on: { click: e => { e.stopPropagation(); if (e.currentTarget.classList.contains("pile")) onPileClick(p.oid, e); else onCardClick(p.oid, e); },
      ...cardEvents(p.def, p, p.oid) },
  }, cardBody(p.def, p));
}

// A card with what is on it: each Equipment or Aura sits behind, its name showing above the card (and above each other).
function permSlot(p, on) {
  const tucked = [];
  const under = (host, seen) => { for (const a of on.get(host.oid) || []) if (!seen.has(a.oid)) { seen.add(a.oid); tucked.push(a); under(a, seen); } };
  under(p, new Set([p.oid]));
  const host = permCard(p);
  if (!tucked.length) return el("div", { class: "slot" + (p.tapped ? " turned" : "") }, host);
  return el("div", { class: "slot tuck" + (p.tapped ? " turned" : ""), style: "--n:" + tucked.length },
    tucked.map((a, i) => {
      const card = permCard(a, " tucked");
      card.style.setProperty("--i", i);
      if (a.controller !== p.controller) card.querySelector(".nm").prepend(seatName(a.controller) + ": ");
      return card;
    }),
    host);
}

function handCard(c) {
  const clickable = OFF.byOid.has(c.oid);
  return el(clickable ? "button" : "div", {
    class: cardClasses(c.oid, c.def),
    tabindex: clickable ? null : "0",
    "aria-label": nameOf(c.def), "data-oid": c.oid, title: blockedReasons(c.oid).join("\n") || null,
    draggable: handSort === "custom" ? "true" : null,
    on: { click: e => onCardClick(c.oid, e), ...cardEvents(c.def, null, c.oid), ...(handSort === "custom" ? dragEvents(c.oid) : {}) },
  }, cardBody(c.def));
}

// ------------------------------------------------------------------ the order of your hand (on the screen only)
const SORTS = { type: "Type", cost: "Cost", custom: "Custom" };
let handSort = SORTS[localStorage.getItem("handSort")] ? localStorage.getItem("handSort") : "type";
let handOrder = null;   // Custom: the ids as you last arranged them; a new card goes to the right
try { handOrder = JSON.parse(localStorage.getItem("handOrder")); } catch { handOrder = null; }
const HAND_TYPES = ["Creature", "Planeswalker", "Battle", "Instant", "Sorcery", "Artifact", "Enchantment"];
function sortedHand(hand) {
  const f = c => facts(c.def) || {};
  const types = c => f(c).types || [];
  const land = c => types(c).includes("Land");
  const value = c => f(c).manaValue || 0;
  const typeRank = c => { if (land(c)) return HAND_TYPES.length + 1; const i = HAND_TYPES.findIndex(t => types(c).includes(t)); return i < 0 ? HAND_TYPES.length : i; };
  const then = (a, b) => value(a) - value(b) || nameOf(a.def).localeCompare(nameOf(b.def)) || a.oid - b.oid;
  if (handSort === "type") return [...hand].sort((a, b) => typeRank(a) - typeRank(b) || then(a, b));
  if (handSort === "cost") return [...hand].sort((a, b) => land(b) - land(a) || then(a, b));
  const at = new Map((handOrder || []).map((oid, i) => [oid, i]));
  const out = [...hand].sort((a, b) => (at.has(a.oid) ? at.get(a.oid) : Infinity) - (at.has(b.oid) ? at.get(b.oid) : Infinity) || 0);
  keepOrder(out.map(c => c.oid));
  return out;
}
function keepOrder(oids) { handOrder = oids; localStorage.setItem("handOrder", JSON.stringify(oids)); }
function setHandSort(kind) {
  // Custom starts from the order on the screen, so nothing jumps.
  if (kind === "custom" && handSort !== "custom") keepOrder(sortedHand(view().you.hand).map(c => c.oid));
  handSort = kind; localStorage.setItem("handSort", kind); render();
}
// Custom: a card dragged onto another goes before it, or after it when dropped on its right half.
function dropCard(oid, before) {
  const order = sortedHand(view().you.hand).map(c => c.oid).filter(x => x !== oid);
  const at = before === null ? order.length : order.indexOf(before.oid) + (before.after ? 1 : 0);
  order.splice(at, 0, oid);
  keepOrder(order); render();
}
function dragEvents(oid) {
  return {
    dragstart: e => { e.dataTransfer.setData("text/x-card", String(oid)); e.dataTransfer.effectAllowed = "move"; },
    dragover: e => e.preventDefault(),
    drop: e => {
      e.preventDefault(); e.stopPropagation();
      const from = Number(e.dataTransfer.getData("text/x-card") || NaN);
      if (Number.isNaN(from) || from === oid) return;
      const r = e.currentTarget.getBoundingClientRect();
      dropCard(from, { oid, after: e.clientX > r.left + r.width / 2 });
    },
  };
}
function handSortControl() {
  return el("div", { class: "handsort", role: "group", "aria-label": "sort your hand" }, el("span", {}, "Sort hand by"),
    Object.entries(SORTS).map(([k, label]) => el("button", { class: "btn" + (handSort === k ? " picked" : ""), "aria-pressed": String(handSort === k),
      title: k === "custom" ? "Drag cards into your own order" : null, on: { click: () => setHandSort(k) } }, (handSort === k ? "✓ " : "") + label)));
}

// The card pointed at, whole, in the right column. It stays until another card is pointed at.
let pointed = null;
function pointAt(def, p, key) { pointed = { def, p, key }; drawPointed(); }
function drawPointed() {
  const box = document.getElementById("detail");
  if (!box) return;
  const on = pointed && view().battlefield.find(q => q.oid === pointed.key);
  const def = on ? on.def : pointed && pointed.def;
  if (!def || !facts(def)) { box.replaceChildren(el("p", { class: "lognote" }, "Point at a card to read it.")); return; }
  const p = on || null;
  box.replaceChildren(el("div", { class: "card big " + colorClass(def, p ? p.colors : null, p) }, cardBody(def, p, true)),
    ...blockedReasons(pointed.key).map(t => el("p", { class: "lognote" }, t)));
  box.parentElement.scrollTop = 0;   // a scroll left from the card before would cut this one
}

function stackList() {
  let st = view().stack;
  if (!st.length) return el("p", { class: "list" }, "Empty");
  const line = S.run ? runLine() : null;
  if (line) { const ids = new Set(S.run.ids); st = st.filter(s => !ids.has(s.sid)); }
  return el("div", { class: "stack" }, st.map(s => {
    const offered = OFF.bySid.has(s.sid);
    const picked = offered && OFF.bySid.get(s.sid).some(o => sel.picks.includes(o.i));
    const what = s.kind === "Spell" ? (s.isCopy ? "Copy of a spell" : s.asAdventure ? "Adventure" : "Spell") : s.kind === "TriggeredAbility" ? "Triggered ability" : "Activated ability";
    return el(offered ? "button" : "div", { class: "stackitem " + colorClass(s.def) + (picked ? " picked" : offered ? " offer" : ""),
        on: { click: () => onStackClick(s.sid), mouseenter: () => pointAt(s.def, null, null) } },
      el("div", { class: "nm" }, nameOf(s.def)),
      el("div", { class: "sub" }, what + ", " + (s.controller === view().you.seat ? "yours" : seatName(s.controller) + "’s")),
      s.description ? el("div", { class: "sub" }, s.description) : null,
      s.x !== undefined && !(s.description || "").includes("X = ") ? el("div", { class: "sub" }, "X = " + s.x) : null,
      s.targets.length ? el("div", { class: "sub" }, "Targets: " + s.targets.map(targetText).join(", ")) : null);
  }), line);
}

// What is in effect: a line for each permanent with a choice made as it entered (equal lines grouped), then the effects
// still going on that depend on a colour or creature type chosen as they were made.
const choiceText = c => COLOR_WORDS[c] || c;
function effectsPanel() {
  const v = view();
  const who = seat => (seat === v.you.seat ? "you" : seatName(seat));
  const ref = def => el("button", { class: "linkish cardref", on: { click: () => showCard(def) } }, nameOf(def));
  const permanents = new Map();
  for (const p of v.battlefield) {
    if (!p.chosen) continue;
    const key = JSON.stringify([nameOf(p.def), p.chosen, p.controller]);
    if (!permanents.has(key)) permanents.set(key, { p, n: 0 });
    permanents.get(key).n++;
  }
  const lines = [...permanents.values()].map(({ p, n }) => el("li", {}, ref(p.def), n > 1 ? " ×" + n : "",
    ": " + choiceText(p.chosen) + (p.controller === v.you.seat ? "" : " (" + who(p.controller) + ")")));
  for (const e of v.chosenEffects || []) lines.push(el("li", {}, ref(e.def),
    ": " + choiceText(e.chosen) + " chosen by " + who(e.controller),
    e.affected.length ? ", on " + countWords(e.affected.map(a => objName(a.oid))) : "",
    e.until ? ", " + e.until.replace(/([A-Z])/g, " $1").toLowerCase() : ""));
  return lines.length ? el("div", { class: "panel effects" }, el("h3", {}, "In effect now"), el("ul", { class: "list" }, lines)) : null;
}

function exilePanel() {
  const ex = view().exile;
  if (!ex.length) return null;
  return el("div", { class: "panel" }, el("h3", {}, "Exile"),
    el("p", { class: "lognote" }, "Owner: not shown."),
    el("ul", { class: "list" }, ex.map(c => el("li", {}, c.faceDown ? el("span", {}, faceDownText(c), c.def ? [": ", cardRef(c.def)] : null) : cardRef(c.def)))));
}

const cardRef = def => el("button", { class: "linkish cardref", on: { click: () => showCard(def, "Exiled. Its owner is not shown.") } }, nameOf(def));
function faceDownText(c) {
  const by = c.exiledWith && view().battlefield.find(q => q.oid === c.exiledWith.oid);
  return "a face-down card" + (by ? " (" + nameOf(by.def) + ")" : "");
}

// §5 (PlayerApi 1.2.0): a tagged pile of mana, with the card it came from.
function pileText(pl) { return pl.mana + " from " + nameOf(pl.def) + (pl.restricted ? ", restricted" : "") + (pl.kept ? ", kept until the turn ends" : ""); }
function youRow(v) {
  const me = v.seats[v.you.seat];
  const pool = v.you.manaPool;
  const loose = OFF.loose.filter(a => a.action);  // priority actions on cards not on the board (command zone, exile)
  return el("section", { class: "you" },
    el("div", { class: "stats" },
      el("div", { class: "lifeline" },
        el("div", { class: "life" + (me.life <= 10 ? " low" : ""), title: "your life " + me.life }, short(me.life), me.life <= 10 ? el("small", {}, "low") : null),
        el("div", { class: "facts" }, el("span", {}, el("b", {}, "You (" + deckOf(v.you.seat) + ")"), me.hasLeft ? ", left the game" : me.hasLost ? ", lost" : "", v.monarch === v.you.seat ? el("span", { class: "monarch" }, "Monarch") : null),
          el("button", { class: "linkish", on: { click: () => showList("Your graveyard", me.graveyard, "Owner: you") } }, "Graveyard " + shortText(me.graveyard.length)),
          el("span", {}, "Library ", el("b", {}, short(v.you.librarySize))),
          me.poison ? el("span", {}, "Poison ", el("b", {}, short(me.poison))) : null)),
      el("div", { class: "pool", "aria-label": "mana pool" }, el("span", {}, "Mana in your pool"), colorPips(pool)),
      taggedLines(pool),
      stillTapFor(me.moreMana),
      el("div", { class: "facts" },
        el("span", {}, "Command zone: ", me.commandZone.length ? me.commandZone.map(c => nameOf(c.def)).join(", ") : "empty"), taxLines(me, "you"),
        v.you.libraryTop ? el("span", {}, "Top of your library: ", v.you.libraryTop.map(c => el("button", { class: "linkish cardref", on: { click: () => showCard(c.def) } }, nameOf(c.def)))) : null),
      loose.length ? el("div", { class: "btns" }, loose.map(a => el("button", { class: "btn", on: { click: e => openActions([a], e.currentTarget) } }, actionLabel(a)))) : null),
    me.commandZone.some(c => OFF.byOid.has(c.oid)) ? el("div", { class: "command", "aria-label": "command zone" },
      me.commandZone.map(c => OFF.byOid.has(c.oid) ? el("button", { class: cardClasses(c.oid, c.def), "data-oid": c.oid, "aria-label": nameOf(c.def) + ", command zone", on: { click: e => onCardClick(c.oid, e), ...cardEvents(c.def, null, c.oid) } }, cardBody(c.def)) : null)) : null,
    el("div", { class: "hand", "aria-label": "your hand",
      on: handSort === "custom" ? { dragover: e => e.preventDefault(), drop: e => { e.preventDefault(); const from = Number(e.dataTransfer.getData("text/x-card") || NaN); if (!Number.isNaN(from)) dropCard(from, null); } } : {} },
      v.you.hand.length ? sortedHand(v.you.hand).map(handCard) : el("span", { class: "who" }, "Your hand is empty")),
    handSortControl());
}

// ------------------------------------------------------------------ the prompt line
// The engine's text without its rule numbers.
const plain = s => (s || "").replace(/\s*\([^()]*\d{3}\.\d+[a-z]?[^()]*\)/g, "");
const NOTHING = { reveal: "Reveal nothing", copy: "Copy nothing" };
function promptBar(p) {
  const v = view();
  const parts = [];
  if (S.game.end) return el("section", { class: "prompt waiting" }, "The game is over.");
  if (!p) return el("section", { class: "prompt waiting" }, "Waiting for the other players…");
  if (S.resolving) return el("section", { class: "prompt resolving", "data-run": S.game.id + " " + S.resolving.def },
    el("div", {}, el("b", {}, "Resolving " + nameOf(S.resolving.def)), el("p", { class: "hint" }, resolvedSoFar())),
    el("div", { class: "btns" }, el("button", { class: "btn primary resolvestop", on: { click: () => { resolveStop = true; skipFrom = null; } } }, "Stop")));
  const btn = (label, f, cls, dis) => el("button", { class: "btn " + (cls || ""), disabled: dis, on: { click: f } }, label);
  let ask = "", hint = "", btns = [], aside = null;
  switch (p.kind) {
    case "MulliganRequest":
      ask = "Keep this hand?"; hint = p.mulligansTaken ? "Mulligans taken: " + p.mulligansTaken + "." : "Your opening hand is below.";
      btns = [btn("Keep", () => answer([0]), "primary"), btn("Mulligan", () => answer([1]))]; break;
    case "BottomCardsRequest":
      ask = "Put " + p.min + " card" + (p.min === 1 ? "" : "s") + " from your hand on the bottom of your library";
      hint = "Click cards in your hand." + (p.min > 1 ? " The last one you click ends up at the very bottom." + pickOrder(p) : "");
      btns = [confirmBtn(p, "Put on the bottom")]; break;
    case "DiscardRequest":
      ask = "Discard " + p.min + " card" + (p.min === 1 ? "" : "s"); hint = (p.reason ? p.reason + " " : "") + "Click cards in your hand." + (p.min > 1 ? pickOrder(p) : ""); btns = [confirmBtn(p, "Discard")]; break;
    case "PriorityActionRequest": {
      ask = v.activePlayer === v.you.seat ? "Your move" : "You may respond";
      const n = p.options.filter(o => o.action !== "Pass").length;
      hint = n ? "Glowing cards can be played or used. Dim ones are offered but you may lack the mana." : "Nothing to play right now.";
      const pass = p.options.find(o => o.action === "Pass");
      if (S.run) hint = "Pass resolves one of " + nameOf(S.run.def) + " ×" + big(S.run.count) + ".";
      else if (p.nothingToDo && autoPass) hint = "Nothing you can do: passing for you.";
      else if (passesForYou(p)) hint = "Nothing is happening: passing for you.";
      if (p.mustAct) hint = "You stopped the repeating, so you must do something different before you can pass.";
      btns = pass ? [btn(passLabel(), () => answer([pass.i]), "primary", !!p.mustAct)] : [];
      aside = btn("Repeat\u2026", openLoops, "repeat");   // on the hint's line: a row of buttons here is full at Large text
      if (skipFrom !== null) { hint = "Skipping until your turn."; btns.push(btn("Stop skipping", () => stopSkip(), "picked")); }
      else { if (skipWhy) hint = skipWhy + " " + hint; btns.push(btn("Skip until my turn", startSkip)); }
      btns.push(el("label", { class: "autopass" }, el("input", { type: "checkbox", checked: autoPass, on: { change: e => {
        autoPass = e.target.checked; localStorage.setItem("autoPass", autoPass ? "on" : "off"); render(); maybeAutoPass(); } } }),
        " Auto-pass when I can’t do anything"));
      btns.push(el("label", { class: "autopass" }, el("input", { type: "checkbox", class: "onlyhappening", checked: onlyHappening, on: { change: e => {
        onlyHappening = e.target.checked; localStorage.setItem("onlyHappening", onlyHappening ? "on" : "off"); render(); maybeAutoPass(); } } }),
        " Only stop when something is happening"));
      break;
    }
    case "TargetSelectionRequest":
    case "AbilityTargetsRequest":
    case "ChooseCopyTargetsRequest": {
      const what = p.def ? nameOf(p.def) : p.source ? objName(p.source.oid) : "it";
      const copy = p.original ? what + " itself (not a copy)" : "the copy of " + what;
      if (p.mode === "retarget") {   // PlayerApi 1.33.0: the present targets, each changed or kept
        ask = "New targets for " + copy;
        const now = p.current.map((t, k) => {
          const q = sel.pairs.find(x => x[0] === k);
          return targetText(t) + (q ? " → " + optionText(p, p.options[q[1]]) : "");
        });
        hint = "Targets now: " + now.join(", ") + ". Click a highlighted card or player to change " + (now.length > 1 ? "one, or keep them all." : "it, or keep it.");
        const places = p.current.length > 1 ? p.current.map((t, k) => btn("Change target " + (k + 1) + ": " + targetText(t),
          () => { sel.armed = k; render(); }, sel.armed === k ? "picked" : "")) : [];
        btns = [btn(sel.pairs.length ? "Confirm targets" : "Keep them all", () => answer([], sel.pairs), "primary")].concat(places, listButtons(p));
        break;
      }
      ask = p.kind === "ChooseCopyTargetsRequest" ? "Choose new targets for " + copy : "Choose targets for " + what;
      if (p.sentence) ask = plain(p.sentence);   // §8 (1.3.0): the engine's sentence heads the prompt
      hint = (p.description && !p.sentence ? plain(p.description) + " " : "") + "Click the highlighted cards or players." + (p.kind === "ChooseCopyTargetsRequest" ? " Choose none to keep the old targets." : "");
      if (sel.picks.length) hint = "Picked: " + countWords(sel.picks.map(i => optionText(p, p.options[i]))) + ". Press “Confirm targets” to go on, or click a pick again to take it back.";
      btns = [confirmBtn(p, p.kind === "ChooseCopyTargetsRequest" && !sel.picks.length ? "Keep the old targets" : "Confirm targets")].concat(listButtons(p));
      break;
    }
    case "ManaPaymentRequest":
      ask = "Pay " + priced(p.def, p.cost) + " for " + nameOf(p.def); btns = p.options.map(o => btn(o.label, () => answer([o.i]), o.i === 0 ? "primary" : "")); break;
    case "ManaSourcesRequest": {
      const what = p.def ? nameOf(p.def) : p.source ? objName(p.source.oid) : "it";
      ask = "Pay " + (p.source ? p.cost : priced(p.def, p.cost)) + " for " + what + ": your pool has " + p.poolText + ". Tap mana:";
      hint = sel.picks.length
        ? "Using: " + countWords(sel.picks.map(i => sourceText(p, p.options[i]))) + ". Your pool will have " + poolAfter(p) + ". Press “Pay”, or click a source again to take it back."
        : "Click the glowing lands or other sources to use, then “Pay”. Or press “Tap for me” to have the lands picked for you.";
      btns = [btn("Tap for me", () => answer(p.suggested.slice()), "primary"),
        btn("Pay" + (sel.picks.length ? " (" + sel.picks.length + ")" : ""), () => answer(sel.picks.slice()), "", !sel.picks.length)]
        .concat(p.options.filter(o => !findObj(o.oid)).map(o => el("button", { class: "btn" + (sel.picks.includes(o.i) ? " picked" : ""), on: { click: () => toggleSource(o.i) } }, sourceText(p, o))));
      break;
    }
    case "AbilityCostChoiceRequest":
      ask = ({ sacrifice: "Choose what to sacrifice for ", discard: "Choose what to discard for ", tap: "Choose what to tap for ", exile: "Choose what to exile for ", return: "Return which attacker to its owner’s hand? Paying for " }[String(p.costKind).toLowerCase()]
        || "Choose how to pay the cost of ") + objName(p.source.oid);
    {
      // Options that give up identical tokens read the same and are the same: one button each.
      const seen = new Set();
      btns = p.options.filter(o => {
        const key = o.cards.map(c => FAMILY.of.get(c.oid) || c.oid).sort().join("|");
        return !seen.has(key) && seen.add(key);
      }).map(o => btn(countWords(o.cards.map(c => c.def ? nameOf(c.def) : objName(c.oid))) || "Nothing", () => answer([o.i])));
      break;
    }
    case "AbilityManaPaymentRequest":
      ask = "Pay " + p.cost + " for " + objName(p.source.oid); btns = p.options.map(o => btn(o.label, () => answer([o.i]))); break;
    case "ManaChoiceRequest":
      ask = p.combinations ? "Choose the mana " + objName(p.source.oid) + " makes" : "Choose the colour of mana " + objName(p.source.oid) + " makes";
      btns = searchable(p.options.map(o => btn(o.label, () => answer([o.i])))); break;
    case "EntryChoiceRequest":
      // §1 (PlayerApi 1.2.0, 614.12a): headed by the entering card; a reveal or copy option names its card and shows its text.
      if (p.entryKind === "creatureType") { ({ ask, hint, btns } = typePicker(p, p.def)); break; }
      ask = "As " + nameOf(p.def) + " enters"; hint = plain(p.description);
      btns = searchable(p.options.map(o => cardBtn(o.def, o.label === "None" ? NOTHING[p.entryKind] || "None" : cap(optionText(p, o)), () => answer([o.i])))); break;
    case "LibraryLookRequest": ({ ask, hint, btns } = lookPrompt(p)); break;
    case "ChooseModesRequest":
      ask = "Choose " + (p.min === p.max ? p.min : p.min + " to " + p.max) + " mode" + (p.max === 1 ? "" : "s");
      btns = [confirmBtn(p, "Confirm")].concat(listButtons(p)); break;
    case "GiftRequest":
      ask = "Promise a gift? (the player you promise it to draws a card)"; btns = p.options.map(o => btn(o.player !== undefined ? "Give it to " + seatName(o.player) : o.label, () => answer([o.i]))); break;
    case "ChooseXRequest":
      ask = p.pays ? "Pay how much for " + objName(p.pays.oid) + "?" : plain(p.sentence) || "Choose X"; btns = searchable(p.options.map(o => btn(p.pays ? o.label.replace("X = ", "Pay ") : o.label, () => answer([o.i])))); break;
    case "ChooseManaMixRequest": {
      // 106.1: one click for each mana; the answer is sent when the amount is reached.
      ask = "Choose " + p.amount + " mana in any combination of colours";
      const had = i => sel.picks.filter(x => x === i).length;
      hint = sel.picks.length + " of " + p.amount + " chosen.";
      btns = p.options.map(o => btn(o.label + (had(o.i) ? " (" + had(o.i) + ")" : ""), () => {
        sel.picks.push(o.i);
        if (sel.picks.length === p.amount) return answer([], p.options.filter(c => had(c.i)).map(c => [c.i, had(c.i)]));
        render();
      }));
      if (sel.picks.length) btns.push(btn("Start over", () => { sel.picks.length = 0; render(); }));
      break;
    }
    case "FreeCastRequest":
      ask = p.options.every(o => o.land || !o.def) && p.options.some(o => o.land) ? "Play this land?" : "Cast one of these without paying its mana cost?";
      btns = searchable(p.options.map(o => cardBtn(o.def, !o.def ? o.label : (o.land ? "Play " : "") + nameOf(o.def), () => answer([o.i])))); break;
    case "ChooseWordRequest": {
      if (p.wordKind !== "color") {
        ({ ask, hint, btns } = typePicker(p, v.typeChoice && v.typeChoice.def)); break;
      }
      ask = plain(p.sentence) || "Choose a colour";
      btns = p.options.map(o => btn(cap(o.label), () => answer([o.i]))); break;
    }
    case "AlternativeCostRequest":
      ask = "Which cost do you pay?";
      btns = p.options.map(o => btn(o.label + (o.def ? " (" + nameOf(o.def) + ")" : ""), () => answer([o.i]), "", !o.affordable));
      break;
    case "ProliferateRequest":
      ask = plain(p.sentence) || "Proliferate";
      hint = "Click any permanents and players to give each one more of every counter it has. Choosing none is allowed.";
      btns = [confirmBtn(p, "Proliferate")]; break;
    case "OptionalEffectRequest":
      if (p.cost !== undefined) {   // "unless you pay"
        ask = plain(p.description) || "Pay " + p.cost + "?";
        btns = [btn("Pay " + p.cost, () => answer([0]), "primary"), btn("Don’t pay", () => answer([1]))]; break;
      }
      ask = (plain(p.description) || "Use this optional effect?") + (p.forPlayer !== undefined ? " (against " + seatName(p.forPlayer) + ")" : ""); btns = [btn("Yes", () => answer([0]), "primary"), btn("No", () => answer([1]))]; break;
    case "CommanderZoneChoiceRequest":
      ask = "Move " + objName(p.commander.oid) + " to the command zone?"; hint = plain(p.description);
      btns = [btn("Yes, command zone", () => answer([0]), "primary"), btn("No", () => answer([1]))]; break;
    case "SearchLibraryRequest":
      ask = p.heading;
      // The purpose is the engine's log text: shown only when it gave no sentence for the question.
      hint = (p.purpose && !p.named ? cap(p.purpose.replace("battlefieldTapped", "battlefield tapped")) + ". " : "") + (p.options.length ? "" : "There is nothing to find.");
      btns = [searchBtn(p)].concat(listButtons(p)); break;
    case "ScryRequest":
      ask = plain(p.sentence) || "Scry: choose what stays on top";
      hint = sel.armed === null ? "To move a card, click it and then the place it should go. To keep this order, press Done."
        : "Now click the place " + optionText(p, p.options[sel.armed]) + " should go.";
      btns = [scryPiles(p), btn("Done", () => answer(sel.picks.slice(), sel.pairs.slice()), "primary")];
      break;
    case "ChooseSourceRequest":
    case "ChooseObjectsRequest":
      ask = plain(p.sentence) || "Choose " + (p.max === 1 ? "one" : p.max);
      hint = "Click the highlighted cards or the buttons.";
      if (p.forPlayer !== undefined && p.forPlayer !== null) ask += " (" + seatName(p.forPlayer) + ")";
      if (p.ordered) hint += " The first one you pick ends up on top." +
        (sel.picks.length ? " Order: " + sel.picks.map(i => optionText(p, p.options[i])).join(", then ") + "." : "");
      btns = [confirmBtn(p, "Confirm")].concat(listButtons(p)); break;
    case "AttackCostRequest":
      ask = "Pay " + p.cost + " to attack: your pool has " + p.poolText + ". Tap mana:";
      hint = sel.picks.length ? "Using: " + countWords(sel.picks.map(i => sourceText(p, p.options[i]))) + ". Press “Pay”."
        : "Click the glowing sources, then “Pay”, or press “Tap for me”. “Back” lets you declare attackers again.";
      btns = [btn("Tap for me", () => answer(p.suggested.slice()), "primary"),
        btn("Pay" + (sel.picks.length ? " (" + sel.picks.length + ")" : ""), () => answer(sel.picks.slice()), "", !sel.picks.length)]
        .concat(p.options.filter(o => !findObj(o.oid)).map(o => el("button", { class: "btn" + (sel.picks.includes(o.i) ? " picked" : ""), on: { click: () => toggleSource(o.i) } }, sourceText(p, o))));
      // 107.4f: a Phyrexian half may be paid with 2 life instead of mana.
      if (p.phyrexian) btns.push(btn("Pay, with 2 life for each Phyrexian symbol", () => answer(sel.picks.slice(), [[1]])));
      break;
    case "DeclareAttackersRequest": {
      ask = "Declare attackers";
      const walkers = p.options.some(o => o.planeswalkers);
      hint = sel.armed !== null ? "Now click the player" + (walkers ? " or planeswalker " : " ") + objName(p.options[sel.armed].oid) + " attacks."
        : "Click a glowing creature, then the player it attacks. Click it again to take it back.";
      const list = sel.pairs.map(([i, k]) => objName(p.options[i].oid) + " → " + attackTarget(p.options[i], k));
      if (list.length) hint += " Attacking: " + countWords(list, "; ") + ".";
      const must = p.options.filter(o => o.mustAttack).map(o => objName(o.oid));
      if (must.length) hint += " Must attack if able: " + countWords(must) + ".";
      if (p.mustAttackTogether) hint += " At least " + p.mustAttackTogether.count + " of " + countWords(p.mustAttackTogether.creatures.map(c => objName(c.oid))) + " must attack.";
      // With a suggestion, some creature has to attack: "No attacks" is not on offer.
      btns = [btn(sel.pairs.length ? "Attack" : "No attacks", () => answer([], sel.pairs), "primary", !sel.pairs.length && !!p.suggested)];
      if (p.suggested) btns.push(btn("Use the suggested attack", () => { sel.pairs = p.suggested.map(q => q.slice()); sel.armed = null; render(); }));
      break;
    }
    case "DeclareBlockersRequest": {
      ask = "Declare blockers";
      // The engine's "attacking" on this request is the attacker's controller: who is attacked is on the creature.
      const atk = countWords(p.attackers.map(a => {
        const q = v.battlefield.find(b => b.oid === a.oid);
        const at = !q || q.attacking === null || (q.attacking === v.you.seat && !q.attackingPlaneswalker) ? "you" : attackedName(q);
        return a.label + " (attacking " + at + ")";
      }), "; ");
      hint = (sel.armed !== null ? "Now click the attacker " + objName(p.options[sel.armed].oid) + " blocks." : "Click a glowing creature of yours, then the attacker it blocks.") + " Attackers: " + atk + ".";
      const list = sel.pairs.map(([i, k]) => objName(p.options[i].oid) + " blocks " + objName(p.options[i].attackers[k].oid));
      if (list.length) hint += " Blocking: " + countWords(list, "; ") + ".";
      btns = [btn(sel.pairs.length ? "Block" : "No blocks", () => answer([], sel.pairs), "primary")];
      if (p.mustObey) {
        hint += " A card requires blocks here (at least " + p.mustObey + ").";
        btns.push(btn("Use the required blocks", () => answer([], p.suggested)));
      }
      break;
    }
    case "AssignFoundCardsRequest":
      ask = "Choose where the cards you found go";
      hint = "Click the card for " + placeName(p.slots[0]) + " first" + (p.options.length > 1 ? ", then the next." : ".");
      btns = [assignChoice(p)]; break;
    case "TriggerOrderRequest":
    case "ReplacementOrderRequest":
    case "OrderBlockersRequest":
    case "ArrangeLibraryTopRequest":
      ask = { TriggerOrderRequest: "Put your triggers on the stack in an order", ReplacementOrderRequest: "Choose the order of the replacement effects",
        OrderBlockersRequest: "Order the blockers of " + (p.attacker ? objName(p.attacker.oid) : "the attacker"),
        ArrangeLibraryTopRequest: "Arrange the top of your library" }[p.kind];
      hint = (p.description ? plain(p.description) + " " : "")
        + (p.kind === "TriggerOrderRequest" ? "The first one you click resolves last. " : p.kind === "ReplacementOrderRequest" ? "The first one you click applies first. " : p.kind === "ArrangeLibraryTopRequest" ? "The first one you click ends up on top. " : "") + "Click them in the order you want, or keep the order shown.";
      btns = orderButtons(p); break;
    case "LoopAnswerRequest": {
      // 733.2b: another player repeats what they did; you let it happen, or name where it stops.
      ask = cap(seatName(p.proposer)) + " wants to repeat this " + big(p.times) + " times";
      hint = "Each time: " + p.steps.map(x => x.t).join(" ") + " That gives, each time: " + eachTime(p.perRound) + " You can let it happen, or stop it at a moment when you may act.";
      btns = [btn("Let it happen", () => answer([], []), "primary")];
      if (p.options.length) {
        const round = el("input", { type: "number", class: "looproundn", min: 1, max: p.lastRound, value: 1, "aria-label": "stop at this time" });
        const place = el("select", { class: "loopplace", "aria-label": "stop when" }, p.options.map(o => el("option", { value: o.i }, o.label)));
        btns.push(el("span", { class: "loopstop" }, "Stop at time ", round, " when ", place, " ",
          btn("Stop it there", () => answer([], [[Math.floor(Number(round.value) || 0), Number(place.value)]]))));
      }
      break;
    }
    default:
      ask = "The game asked a question this page cannot answer yet.";
      hint = "You can concede; the other players then finish the game.";
      btns = [btn("Concede", concede, "warn")];
  }
  if (S.stopped) hint = stoppedLine() + " " + hint;
  if (S.repeated) hint = repeatedLine() + " " + hint;
  if (p.cancelable) btns = btns.concat([btn("Back", back)]);   // 0.1.12: every prompt the engine marks cancelable
  // The picker is a row of its own, under the question, its buttons and its hint.
  const picker = btns.filter(b => b.classList.contains("cardpicker"));
  parts.push(el("span", { class: "ask" }, ask), el("span", { class: "btns" }, btns.filter(b => !b.classList.contains("cardpicker"))));
  if (hint || aside) parts.push(el("span", { class: "hint" }, hint, aside));
  const refused = refusalText(S.game.lastRejection);
  parts.push(...picker);
  const err = refused && refused + priceNote(S.game.lastRejection);
  if (err) parts.push(el("span", { class: "err", role: "alert" }, err));
  if (note) parts.push(el("span", { class: "err", role: "status" }, note));
  return el("section", { class: "prompt" + (picker.length ? " picking" : ""), "data-request": p.requestId }, parts);
}

function passLabel() {
  const v = view();
  if (v.stack.length) return "Pass (let " + nameOf(v.stack[v.stack.length - 1].def) + " resolve)";
  return "Pass (" + (PASS_WORDS[v.step] || "continue") + ")";
}
const pickOrder = p => sel.picks.length ? " Order: " + sel.picks.map(i => optionText(p, p.options[i])).join(", then ") + "." : "";
function confirmBtn(p, label) {
  const n = sel.picks.length;
  return el("button", { class: "btn primary", disabled: (p.min !== null && n < p.min) || (p.max !== null && n > p.max),
    on: { click: () => answer(sel.picks.slice()) } }, label + (p.max > 1 ? " (" + n + ")" : ""));
}
// §4b: with nothing picked and none required, the button takes none, after one question.
function searchBtn(p) {
  if (!p.options.length) return el("button", { class: "btn primary", on: { click: () => answer([]) } }, "Done");
  if (!(p.mayTakeNone && sel.picks.length === 0)) {
    const b = confirmBtn(p, "Take these");
    b.textContent = "Take these (" + sel.picks.length + ")";
    return b;
  }
  return el("button", { class: "btn primary", on: { click: () => {
    const over = el("div", { class: "over" }, el("div", { class: "box" },
      el("h2", {}, "Take no card from this search?"),
      el("p", {}, el("button", { class: "btn primary", on: { click: () => { over.remove(); answer([]); } } }, "Yes"), " ",
        el("button", { class: "btn", on: { click: () => over.remove() } }, "Back"))));
    document.body.append(over);
    over.querySelector(".btn").focus();
  } } }, "Take none");
}
// 0.1.12: the engine's refusal of a start or a target ("Can't cast …", "Can't activate …") is shown as it is; any other
// rejection keeps its frame.
function refusalText(r) {
  if (!r) return null;
  return r.startsWith("Can't ") ? r : "That didn’t work: " + r + " Try again.";
}
// A cast refused over its price also says the printed cost, when that differs. The engine doesn't say which permanent
// changed it.
function priceNote(r) {
  const m = /^Can't cast (.+?): it costs ((?:\{[^}]+\})+)/.exec(r || "");
  if (!m) return "";
  const you = view().you;
  const mine = view().seats.find(s => s.seat === you.seat);
  const f = [...you.hand, ...mine.commandZone, ...view().exile].map(c => facts(c.def)).find(x => x && x.name === m[1]);
  return f && f.cost && f.cost !== m[2] ? " Printed cost: " + f.cost + ". Price now: " + m[2] + "." : "";
}
// 0.1.12 (PlayerApi 1.4.0): a source used by sacrificing it reads "Sacrifice Treasure: add {W}".
function sourceText(p, o) {
  return o.sacrifices ? "Sacrifice " + optionText(p, o) + ": add " + o.makes : optionText(p, o) + " (" + o.makes + ")";
}
function optionText(p, o) {
  if (o.target) return targetText(o.target) + (o.ward ? " (ward " + o.ward + ")" : "");
  if (o.def) return nameOf(o.def);
  if (p.kind === "SearchLibraryRequest" && o.label) return o.label;
  if (o.oid !== undefined) { const f = findObj(o.oid); return f ? nameOf(f.def) : "A card"; }
  return o.label || "Option " + (o.i + 1);
}
// Scry (701.22a): the two piles in their final order. sel.pairs is the top pile (first = next draw), sel.picks the
// bottom pile (last = very bottom), sel.armed the card picked up.
function scryMove(i, toBottom, at) {
  sel.pairs = sel.pairs.filter(q => q[0] !== i);
  sel.picks = sel.picks.filter(x => x !== i);
  if (toBottom) sel.picks.splice(at, 0, i); else sel.pairs.splice(at, 0, [i]);
  sel.armed = null;
  render();
}
function scryPiles(p) {
  const top = sel.pairs.map(q => q[0]), bottom = sel.picks;
  // The next card drawn: the first on top; with none on top, one not seen, unless the whole library was scried.
  const whole = view().you.librarySize === p.options.length;
  const pile = (cards, isBottom) => el("div", { class: "scrypile", "data-pile": isBottom ? "bottom" : "top" },
    el("span", { class: "scryhead" }, isBottom ? "Bottom of your library (last is the very bottom):" : "Top of your library:"),
    cards.map((i, k) => {
      const o = p.options[i];
      const next = k === 0 && (!isBottom || (whole && !top.length));
      const click = () => {
        if (sel.armed === null) { sel.armed = i; return render(); }
        if (sel.armed === i) { sel.armed = null; return render(); }
        scryMove(sel.armed, isBottom, k);
      };
      return el("span", { class: "scry" },
        cardBtn(o.def, (k + 1) + ". " + optionText(p, o) + (next ? " (you draw this next)" : ""), click, sel.armed === i ? "picked" : ""),
        el("button", { class: "btn quiet", on: { click: () => scryMove(i, !isBottom, (isBottom ? top : bottom).length) } }, isBottom ? "To top" : "To bottom"));
    }),
    sel.armed !== null ? el("button", { class: "btn quiet", on: { click: () => scryMove(sel.armed, isBottom, cards.filter(i => i !== sel.armed).length) } }, "Put it last here")
      : !cards.length ? el("span", { class: "lognote" }, isBottom ? "Nothing." : whole ? "Nothing." : "Nothing: you draw a card you haven’t seen next.") : null);
  return el("div", { class: "scrypiles" }, pile(top, false), pile(bottom, true));
}

// ------------------------------------------------------------------ searching a long list of choices
// A list longer than SHORT_LIST gets a search box: typing narrows it, Enter presses the best match (an empty box
// presses nothing). With "top", only those buttons show until something is typed or "Show all" is pressed.
const SHORT_LIST = 12, MATCHES = 12;
function matchRank(label, q) {
  if (label === q) return 0;
  if (label.startsWith(q)) return 1;
  if (label.split(/[^a-z0-9]+/).some(w => w.startsWith(q))) return 2;
  return label.includes(q) ? 3 : -1;
}
function searchable(all, { top = null, showAll = "" } = {}) {
  if (!top && all.length <= SHORT_LIST) return all;
  const list = el("div", { class: "found" });
  const box = el("input", { type: "search", class: "search", placeholder: "Type to search, Enter picks", "aria-label": "search the choices", autocomplete: "off", spellcheck: "false", value: sel.query });
  let best = null;
  const draw = () => {
    const q = sel.query.trim().toLowerCase();
    best = null;
    for (const b of all) b.classList.remove("first");
    if (q) {
      const found = all.map((b, i) => ({ b, i, rank: matchRank((b.dataset.name || b.textContent).toLowerCase(), q), n: Number(b.dataset.count || 0) }))
        .filter(m => m.rank >= 0).sort((x, y) => x.rank - y.rank || y.n - x.n || x.i - y.i).slice(0, top ? MATCHES : all.length).map(m => m.b);
      best = found.find(b => !b.disabled) || null;
      if (best) best.classList.add("first");
      list.replaceChildren(found.length ? el("div", { class: "words" }, found) : el("span", { class: "lognote" }, "Nothing matches."));
    } else list.replaceChildren(...[top && top.length ? el("div", { class: "likely" }, top) : null,
      !top || sel.showAll ? el("div", { class: "words" }, all) : null].filter(Boolean));
  };
  box.addEventListener("input", () => { sel.query = box.value; draw(); });
  box.addEventListener("keydown", e => {
    if (e.key === "Enter") { e.preventDefault(); if (best && !e.repeat) best.click(); }
    if (e.key === "Escape" && box.value) { e.stopPropagation(); box.value = sel.query = ""; draw(); }
  });
  draw();
  const more = top ? el("button", { class: "btn quiet", "aria-pressed": sel.showAll ? "true" : "false",
    on: { click: () => { sel.showAll = !sel.showAll; sel.query = ""; render(); } } }, sel.showAll ? "Hide the full list" : showAll) : null;
  return [el("div", { class: "picker" }, el("div", { class: "searchrow" }, box, more), list)];
}

// ------------------------------------------------------------------ choosing a creature type
// The types you are likeliest to want come first, counted from your own decklist and your creatures on the battlefield;
// from the opponents' creatures instead when the card's own words are about them. The engine states no such fact, so
// this reads the card's text; it only orders buttons, and every type stays offered.
const LIKELY = 6;
const chosenTypeLines = text => text.split("\n").slice(1).filter(l => /chosen (creature )?type|that (creature )?type/i.test(l) && !/^As /.test(l));
function hitsOpponents(lines) {
  return lines.some(l => l.split(/\. /).some(s => /chosen (creature )?type|that (creature )?type/i.test(s) && !/n['’]t |\bnot\b|\bother than\b/i.test(s)
    && (/opponent/i.test(s) || /\b(all|each)\b[^.]*creature/i.test(s) && !/you (control|cast|own)|\byour\b/i.test(s))));
}
function typePicker(p, def) {
  const v = view(), me = v.you.seat;
  const text = (def && (facts(def) || {}).text) || "";
  const lines = chosenTypeLines(text);
  const theirs = hitsOpponents(lines);
  const deck = (v.typeChoice && v.typeChoice.deck) || {};
  const board = new Map();
  for (const q of v.battlefield) if ((theirs ? q.controller !== me : q.controller === me) && q.types.includes("Creature"))
    for (const t of q.subtypes) board.set(t, (board.get(t) || 0) + 1);
  const inDeck = t => theirs ? 0 : deck[t] || 0, onBoard = t => board.get(t) || 0, score = t => inDeck(t) + onBoard(t);
  const about = t => theirs ? onBoard(t) + " on opponents’ boards"
    : [inDeck(t) ? inDeck(t) + " in your deck" : "", onBoard(t) ? onBoard(t) + " on your board" : ""].filter(Boolean).join(", ");
  const typeBtn = (o, cls) => {
    const b = el("button", { class: "btn " + cls, "data-name": o.label, "data-count": score(o.label), on: { click: () => answer([o.i]) } },
      el("span", { class: "typename" }, o.label), score(o.label) ? el("span", { class: "typecount" }, about(o.label)) : null);
    return b;
  };
  const ranked = p.options.filter(o => score(o.label)).sort((a, b) => score(b.label) - score(a.label) || a.label.localeCompare(b.label));
  const likely = ranked.slice(0, LIKELY);
  // Your deck's commonest type is always among them, however many tokens are on the board.
  const main = ranked.slice().sort((a, b) => inDeck(b.label) - inDeck(a.label))[0];
  if (main && !likely.includes(main)) likely[likely.length - 1] = main;
  const source = def ? nameOf(def) : "";
  const does = lines.length ? lines : text.split("\n").slice(1);
  return { ask: (source ? source + ": " : "") + "choose a creature type",
    hint: does.join(" ") || plain(p.sentence || p.description || ""),
    btns: searchable(p.options.map(o => typeBtn(o, "")), { top: likely.map(o => typeBtn(o, "big")), showAll: "Show all types" }) };
}

// Every option also as a button, for options with no place on the board (and for keyboard use). A card that is not on
// the screen (searched, revealed, in a graveyard) is shown as a card in the picker.
function listButtons(p) {
  const off = p.options.filter(o => !(o.target && o.target.type === "Player") && !(o.target && o.target.oid !== undefined && onScreen(o.target.oid)) && !(o.oid !== undefined && onScreen(o.oid)) && !(o.target && o.target.type === "StackItem"));
  const cards = off.filter(o => cardOf(o));
  const btns = searchable(off.filter(o => !cardOf(o)).map(o => cardBtn(o.def, optionText(p, o), () => { sel.query = ""; toggle(o.i); }, sel.picks.includes(o.i) ? "picked" : "")));
  return cards.length ? btns.concat(cardChoice(p, cards)) : btns;
}

// ------------------------------------------------------------------ the card picker
// Cards to choose from that are not on the table: real cards, a click picks one and a second click puts it back, and
// pointing at one shows it in full. No pick is ever dropped without the slots above the cards saying so.
const cardOf = o => (o.oid !== undefined || (o.target && o.target.type === "Card"))
  ? o.def || (findObj(o.oid !== undefined ? o.oid : o.target.oid) || {}).def : null;
function pickTile(def, picked, can, label, f, under) {
  return el("div", { class: "pickcard" },
    el("button", { class: "card " + colorClass(def) + (picked ? " picked" : can ? " offer" : " notarget"),
      "aria-pressed": picked ? "true" : "false", "aria-disabled": can ? null : "true", "aria-label": label,
      on: { click: () => { if (can) f(); }, ...cardEvents(def, null, null) } }, cardBody(def)),
    under);
}
// A long list of cards gets the same search box as a long list of words: typing narrows the cards by name, Enter picks
// the best match.
function pickerBox(slots, tiles) {
  const grid = el("div", { class: "pickgrid" }, tiles);
  let box = null;
  if (tiles.length > SHORT_LIST) {
    box = el("input", { type: "search", class: "search", placeholder: "Type to search, Enter picks", "aria-label": "search the cards", autocomplete: "off", spellcheck: "false", value: sel.query });
    const named = tiles.map(t => t.firstChild.getAttribute("aria-label").toLowerCase());
    let best = null;
    const draw = () => {
      const q = sel.query.trim().toLowerCase(), found = named.map((n, i) => ({ i, rank: q ? matchRank(n, q) : 0 })).filter(m => m.rank >= 0);
      const first = q ? found.slice().sort((a, b) => a.rank - b.rank || a.i - b.i).find(m => tiles[m.i].firstChild.getAttribute("aria-disabled") !== "true") : null;
      best = first ? tiles[first.i].firstChild : null;
      for (const t of tiles) t.firstChild.classList.remove("first");
      if (best) best.classList.add("first");
      grid.replaceChildren(...(found.length ? found.map(m => tiles[m.i]) : [el("span", { class: "lognote" }, "Nothing matches.")]));
    };
    box.addEventListener("input", () => { sel.query = box.value; draw(); });
    box.addEventListener("keydown", e => {
      if (e.key === "Enter") { e.preventDefault(); if (best && !e.repeat) { sel.query = ""; best.click(); } }
      if (e.key === "Escape" && box.value) { e.stopPropagation(); box.value = sel.query = ""; draw(); }
    });
    draw();
  }
  return el("div", { class: "cardpicker" }, el("div", { class: "pickslots", role: "status" }, slots), box ? el("div", { class: "searchrow" }, box) : null, grid);
}
const slot = (title, cards) => el("span", { class: "pickslot" + (cards.length ? " filled" : "") }, el("b", {}, title + ": "), cards.length ? countWords(cards) : "none yet");

// One more pick, or one taken back. With one to choose, a second pick changes the choice; with the choice full, the
// page says so and keeps what is picked.
function pickCard(i, max) {
  sel.full = false;
  if (sel.picks.includes(i)) sel.picks = sel.picks.filter(x => x !== i);
  else if (max === null || sel.picks.length < max) sel.picks.push(i);
  else if (max === 1) sel.picks = [i];
  else sel.full = true;
  render();
}
const fullNote = max => sel.full ? el("span", { class: "pickfull", role: "alert" }, "You already have " + max + ". Click one of them to put it back first.") : null;

// A search, a graveyard or any other choice of cards that are not on the table.
function cardChoice(p, options) {
  if (p.kind === "SearchLibraryRequest") return searchChoice(p, options);
  const again = p.mode === "retarget";   // new targets: sel.pairs is (place, option), so a click goes through retarget
  const names = sel.picks.map(i => optionText(p, p.options[i]));
  const title = again ? "New target" : "Picked" + (p.max > 1 ? " (" + sel.picks.length + " of " + p.max + ")" : "");
  return pickerBox([slot(title, names), again ? null : fullNote(p.max)],
    options.map(o => {
      const def = cardOf(o), text = optionText(p, o);
      return pickTile(def, sel.picks.includes(o.i), true, text, () => again ? toggle(o.i) : pickCard(o.i, p.max), text === nameOf(def) ? null : el("span", { class: "under" }, text));
    }));
}

// Copies of one card in a library are alike, so a search shows each card once with how many there are. With one to
// choose a click picks it and a second click puts it back; with more, each click takes one more copy.
function searchChoice(p, options) {
  const groups = new Map();
  for (const o of options) {
    const key = cardOf(o) + "|" + optionText(p, o);
    groups.set(key, (groups.get(key) || []).concat(o));
  }
  const title = "Picked" + (p.max > 1 ? " (" + sel.picks.length + " of " + p.max + ")" : "");
  return pickerBox([slot(title, sel.picks.map(i => optionText(p, p.options[i]))), fullNote(p.max), el("span", { class: "lognote" }, "The others stay in your library.")],
    [...groups.values()].map(copies => {
      const o = copies[0], def = cardOf(o), text = optionText(p, o);
      const picked = copies.filter(c => sel.picks.includes(c.i)), next = copies.find(c => !sel.picks.includes(c.i));
      const take = () => {
        if (p.max === 1) return pickCard(picked.length ? picked[0].i : o.i, 1);
        if (next) return pickCard(next.i, p.max);
        sel.full = false; sel.picks = sel.picks.filter(i => !copies.some(c => c.i === i)); render();
      };
      const under = [copies.length > 1 ? el("span", { class: "under" }, copies.length + " copies" + (picked.length ? ", " + picked.length + " picked" : "")) : null,
        p.max > 1 && copies.length > 1 && picked.length ? el("button", { class: "btn", on: { click: () => pickCard(picked[picked.length - 1].i, p.max) } }, "Put one back") : null,
        text === nameOf(def) ? null : el("span", { class: "under" }, text)];
      return pickTile(def, picked.length > 0, true, text + (copies.length > 1 ? ", " + copies.length + " copies" : ""), take, under);
    }));
}

// Cards found by one search that go to different places (Cultivate): the first card clicked takes the first place.
const PLACES = { battlefield: "the battlefield", battlefieldTapped: "the battlefield tapped", hand: "your hand", graveyard: "your graveyard", exile: "exile" };
const placeName = s => PLACES[s] || String(s).replace(/([A-Z])/g, " $1").toLowerCase();
function assignChoice(p) {
  const slots = p.options.map((o, k) => {
    const i = sel.picks[k];
    return slot("To " + placeName(p.slots[k]), i === undefined ? [] : [optionText(p, p.options[i])]);
  });
  const keep = el("button", { class: "btn primary", on: { click: () => answer(p.options.map(o => o.i)) } }, "Keep this order");
  return pickerBox(slots.concat(keep), p.options.map(o => {
    const at = sel.picks.indexOf(o.i);
    return pickTile(o.def, at >= 0, true, optionText(p, o), () => {
      if (at >= 0) sel.picks.splice(at, 1); else sel.picks.push(o.i);
      if (sel.picks.length === p.options.length) return answer(sel.picks.slice());
      render();
    }, at >= 0 ? el("span", { class: "under" }, "To " + placeName(p.slots[at])) : null);
  }));
}

// Kinds of card, one of each at most (701.20a, "a creature card and/or a land card"): which pick stands for which kind,
// or null when these picks can't each have a kind of their own.
function assignKinds(groups, picks) {
  const out = groups.map(() => null);
  const place = k => {
    if (k === picks.length) return true;
    for (let g = 0; g < groups.length; g++) if (out[g] === null && groups[g].cards.includes(picks[k])) {
      out[g] = picks[k];
      if (place(k + 1)) return true;
      out[g] = null;
    }
    return false;
  };
  return place(0) ? out : null;
}
// A second card of a kind takes the first one's place, never another kind's.
function pickKind(p, i) {
  sel.pairs = sel.pairs.filter(q => q[0] !== i);
  if (sel.picks.includes(i)) sel.picks = sel.picks.filter(x => x !== i);
  else {
    let next = sel.picks.concat(i);
    const now = assignKinds(p.groups, sel.picks);
    for (let g = 0; !assignKinds(p.groups, next) && g < p.groups.length; g++)
      if (p.groups[g].cards.includes(i) && now[g] !== null) next = sel.picks.filter(x => x !== now[g]).concat(i);
    if (assignKinds(p.groups, next)) sel.picks = next;
  }
  render();
}

const kindName = (g, k) => g.name || "card of kind " + (k + 1);
function lookRule(p) {
  const may = p.least > 0 ? "Take " : "You may take ";
  if (!p.eligible.length) return "There is nothing here you can take";
  if (p.faceDown) return "Pick one card to exile face down";
  if (p.groups) {
    const here = p.groups.map((g, k) => ({ text: "one " + kindName(g, k) + (g.name ? " card" : ""), n: g.cards.length, none: kindName(g, k) + (g.name ? " card" : "") }));
    const have = here.filter(x => x.n), lack = here.filter(x => !x.n).map(x => " There is no " + x.none + " here.").join("");
    const list = have.map(x => x.text);
    if (list.length === 1) return may + list[0] + "." + lack;
    if (list.length === 2) return may + (p.least >= 2 ? list.join(" and ") : list.join(", ") + ", or both") + (lack ? "." + lack : "");
    return may + "at most one of each: " + list.join(", ") + (p.least > 1 ? " (at least " + p.least + ")" : "") + (lack ? "." + lack : "");
  }
  const cards = n => n + (n === 1 ? " card" : " cards");
  if (p.least === p.maxTake) return "Take " + cards(p.maxTake);
  if (p.least > 0) return "Take at least " + p.least + " and at most " + cards(p.maxTake);
  return "You may take " + (p.maxTake === 1 ? "1 card" : "up to " + cards(p.maxTake));
}
function lookPrompt(p) {
  // picks: cards taken; pairs: cards sent to the graveyard.
  const yardHas = i => sel.pairs.some(q => q[0] === i);
  const name = i => optionText(p, p.options[i]);
  const places = p.destinations || [];
  const WHERE = { battlefield: "onto the battlefield", hand: "into your hand", exile: "into exile face down" };
  const goes = places.length ? places.map(d => WHERE[d]).join(" or ") : WHERE[p.faceDown ? "exile" : "hand"];
  const one = p.options.length === 1;
  const rest = !p.rest ? "What you don’t take is handled as the card says." : (one ? "A card you don’t take " : "The others ")
    + (p.rest === "bottom" ? (one ? "goes" : "go") + " to the bottom of your library in a random order" : (one ? "stays" : "stay") + " on top of your library")
    + (p.mayGraveyard ? ", unless you send " + (one ? "it" : "them") + " to your graveyard" : "") + ".";
  const hint = (p.sentence ? plain(p.sentence) + ". " : "") + (p.eligible.length ? "What you take goes " + goes + ". " : "") + rest + (one ? "" : " Top of your library first.");

  const take = i => {
    sel.pairs = sel.pairs.filter(q => q[0] !== i);
    if (p.groups) return pickKind(p, i);
    pickCard(i, p.maxTake);
  };
  const yard = i => {
    if (yardHas(i)) sel.pairs = sel.pairs.filter(q => q[0] !== i);
    else { sel.pairs.push([i]); sel.picks = sel.picks.filter(x => x !== i); }
    render();
  };

  const kinds = p.groups && assignKinds(p.groups, sel.picks);
  const slots = p.groups ? p.groups.map((g, k) => g.cards.length ? slot(cap(kindName(g, k)), kinds[k] === null ? [] : [name(kinds[k])])
      : el("span", { class: "pickslot" }, el("b", {}, cap(kindName(g, k)) + ": "), "none here"))
    : p.eligible.length && p.maxTake > 0 ? [slot((p.faceDown ? "Exile face down" : "Taken") + (p.maxTake > 1 ? " (" + sel.picks.length + " of " + p.maxTake + ")" : ""), sel.picks.map(name))] : [];
  if (p.mayGraveyard) slots.push(slot("To your graveyard", sel.pairs.map(q => name(q[0]))));
  if (!p.groups) slots.push(fullNote(p.maxTake));

  const tiles = p.options.map(o => pickTile(o.def, sel.picks.includes(o.i), p.eligible.includes(o.i) && p.maxTake > 0, name(o.i), () => take(o.i),
    p.mayGraveyard ? el("button", { class: "btn" + (yardHas(o.i) ? " picked" : ""), "aria-pressed": yardHas(o.i) ? "true" : "false", on: { click: () => yard(o.i) } }, "Graveyard") : null));

  // The kinds still empty that a card here could fill: the button names them, so nothing is left behind unnoticed.
  const missing = p.groups ? p.groups.map((g, k) => kinds[k] === null && g.cards.some(c => !sel.picks.includes(c) && p.eligible.includes(c) && assignKinds(p.groups, sel.picks.concat(c))) ? kindName(g, k) : null).filter(x => x) : [];
  const n = sel.picks.length, y = sel.pairs.length, count = k => k + (k === 1 ? " card" : " cards");
  const done = (place, extra, cls) => {
    const said = [n ? (p.faceDown ? "Exile " + count(n) + " face down" : "Put " + count(n) + " " + WHERE[place]) : null,
      y ? (n ? y : "Put " + count(y)) + " into your graveyard" : null].filter(x => x).join(", ");
    const label = n < (p.least || 0) ? "Pick a card first" : (said || "Take nothing") + missing.map(m => ", no " + m).join("");
    return el("button", { class: "btn pickdone " + cls, disabled: n < (p.least || 0), on: { click: () => answer(sel.picks.concat(extra), sel.pairs.slice()) } }, label);
  };
  // "hand", or "hand" and "battlefield": one place for all the cards taken, named by an index past the cards.
  const btns = places.length && n && n >= (p.least || 0)
    ? places.map((d, k) => done(d, [p.options.length + k], d === "battlefield" ? "primary" : "")).reverse()
    : [done("hand", [], "primary")];
  return { ask: lookRule(p), hint, btns: btns.concat(pickerBox(slots, tiles)) };
}
// A button for an option; one that names a card (§10: a searched card, §1: a revealed card) shows its text on hover or focus.
function cardBtn(def, label, f, cls) {
  const on = { click: f };
  if (def) Object.assign(on, cardEvents(def, null, null));
  return el("button", { class: "btn" + (cls ? " " + cls : ""), on }, label);
}
// 603.3b: your identical triggers are one line, moved as a block. Other orders list every item.
function orderBlocks(p) {
  const blocks = new Map();
  for (const o of p.options) {
    // The engine gives nothing else that tells them apart (OrderItem): what set each off is listed on the one line.
    const key = p.kind === "TriggerOrderRequest" && o.text !== undefined ? JSON.stringify([o.label, o.text]) : o.i;
    if (!blocks.has(key)) blocks.set(key, []);
    blocks.get(key).push(o);
  }
  return [...blocks.values()];
}
function orderButtons(p) {
  const out = [];
  const blocks = orderBlocks(p);
  const picked = new Set(sel.picks);
  const order = blocks.filter(b => picked.has(b[0].i)).sort((a, b) => sel.picks.indexOf(a[0].i) - sel.picks.indexOf(b[0].i));
  for (const block of blocks) {
    const o = block[0];
    const at = order.indexOf(block);
    const pickIt = () => {
      if (at >= 0) { const mine = new Set(block.map(x => x.i)); sel.picks = sel.picks.filter(i => !mine.has(i)); }
      else sel.picks = sel.picks.concat(block.map(x => x.i));
      if (sel.picks.length === p.options.length) return answer(sel.picks.slice());
      render();
    };
    const place = at >= 0 ? (at + 1) + ". " : "";
    if (o.text === undefined) out.push(cardBtn(o.def, place + optionText(p, o), pickIt, at >= 0 ? "picked" : ""));
    // Rows are numbered as listed, so two that read the same can still be told apart.
    else out.push(el("button", { class: "btn orderrow" + (at >= 0 ? " picked" : ""), on: { click: pickIt } },
      el("strong", {}, place + (block.length > 1 ? big(block.length) + " × " + o.label : o.label + " (" + (o.i + 1) + ")")), el("span", { class: "abtext" }, o.text),
      block.some(x => x.cause) ? el("span", { class: "lognote" }, "Because: " + [...new Set(block.map(x => x.cause).filter(Boolean))].join("; ")) : null));
  }
  out.push(el("button", { class: "btn primary", on: { click: () => answer(blocks.flatMap(b => b.map(o => o.i))) } }, "Keep this order"));
  return out;
}

// ------------------------------------------------------------------ details, lists, end screen, start page
// A list of public cards (a graveyard); each name opens that card's text beside the list (§4).
function showList(title, cards, owner) {
  const text = el("div", { class: "cardtext" }, el("p", { class: "lognote" }, cards.length ? "Click a card to read it." : ""));
  const pick = def => text.replaceChildren(...cardText(def));
  const over = el("div", { class: "over", on: { click: e => { if (e.target === over) over.remove(); } } },
    el("div", { class: "box wide" }, el("h2", {}, title), owner ? el("p", {}, owner) : null,
      el("div", { class: "split" },
        el("div", { class: "listbox" }, cards.length ? el("ol", { class: "list" }, cards.slice().reverse().map(c => el("li", {}, el("button", { class: "linkish cardref", on: { click: () => pick(c.def) } }, nameOf(c.def))))) : el("p", {}, "Empty.")),
        text),
      el("p", {}, el("button", { class: "btn", on: { click: () => over.remove() } }, "Close"))));
  document.body.append(over);
  over.querySelector(".btn").focus();
}
function cardText(def) {
  const f = facts(def);
  if (!f) return [el("p", {}, nameOf(def))];
  return [el("h4", {}, f.name + (f.cost ? "  " + f.cost : "")),
    el("div", { class: "tl" }, (f.types || []).join(" ") + ((f.subtypes || []).length ? " — " + f.subtypes.join(" ") : "") + (f.power !== null && f.power !== undefined ? "  " + f.power + "/" + f.toughness : "")),
    el("p", { class: "txt" }, rulesText(def))];
}
// One card's text, from a name in the log, the combat panel or exile.
function showCard(def, extra) {
  const over = el("div", { class: "over", on: { click: e => { if (e.target === over) over.remove(); } } },
    el("div", { class: "box" }, el("div", { class: "cardtext" }, cardText(def)), extra ? el("p", {}, extra) : null,
      el("p", {}, el("button", { class: "btn", on: { click: () => over.remove() } }, "Close"))));
  document.body.append(over);
  over.querySelector(".btn").focus();
}

async function newAfterEnd() {
  const deck = S.game.deck;
  chosenOpponents = S.game.opponents;
  await post("/api/leave");
  chosenSeed = freshSeed(); chosenDeck = deck; sel = fresh(-1); note = null; skipSeen = new Set();
  await load();
}

function endOverlay() {
  const v = view(), e = S.game.end, st = v.status;
  const won = st.winner === v.you.seat;
  const title = st.winner === null || st.winner === undefined ? (e.endedBy === "won" ? "A draw" : "Game stopped") : won ? "You won" : seatName(st.winner) + " won";
  const reasons = { turnCap: "the turn limit was reached", stepCap: "the step limit was reached", logCap: "the event limit was reached",
    noDecision: "the game stopped asking for choices", agentError: "a computer player failed: " + (e.agentError || "") };
  return el("div", { class: "over" }, el("div", { class: "box" },
    el("h2", {}, title),
    el("p", {}, "How it ended: ", el("b", {}, st.endReason || reasons[e.endedBy] || e.endedBy)),
    el("p", {}, "Replay check: ", el("b", {}, e.replayOk ? "the game replays exactly from its log" : "FAILED" + (e.replayDifference ? " (" + e.replayDifference + ")" : ""))),
    el("p", {}, "Seed ", el("b", {}, S.game.seed), ", your rejected clicks: ", el("b", {}, S.game.rejections)),
    el("p", {}, e.recordError ? "The record could not be written: " + e.recordError : e.recordsPath ? "Saved to " + e.recordsPath : ""),
    el("p", {}, el("button", { class: "btn primary", on: { click: newAfterEnd } }, "New game"), " ",
      el("button", { class: "btn", on: { click: reportBug } }, "Report a bug"), " ",
      el("button", { class: "btn quiet", on: { click: showMissing } }, "Known problems"))));
}

async function concede() {
  if (busy || !confirm("Concede this game? The computer players then finish it without you.")) return;
  busy = true;
  // The others play the whole rest of the game before the answer comes back: it can take a minute or two.
  const wait = el("div", { class: "over", role: "status" }, el("div", { class: "box" }, el("h2", {}, "You conceded"),
    el("p", {}, "The computer players are finishing the game. This can take a minute or two.")));
  document.body.append(wait);
  try { const res = await whileTheyPlay(() => post("/api/concede")); await load(); if (res.crashed) alert(CRASHED); } finally { wait.remove(); busy = false; }
}

// UI-3: stops the program. The page stays; there is nothing more it can do.
async function quit() {
  if (S.game && !S.game.end && !confirm("Quit now? The game in progress is not saved.")) return;
  gone = true;
  try { await post("/api/quit"); } catch (e) { /* the program may stop before the answer arrives */ }
  S = null;
  app.replaceChildren(el("div", { class: "start" }, el("h1", {}, "The game has stopped."), el("p", { class: "lede" }, "You can close this window.")));
  window.close();
}

// Which build is running (the user's ask, 2026-12-10: a way to see that an update reached the PC).
function buildText() { return "version " + S.play + " (engine " + S.engine + ")"; }

// The largest whole number the page can hold exactly; anything typed is brought into 0..that, and shown on leaving the box.
const MAX_SEED = Number.MAX_SAFE_INTEGER;
const seedFrom = t => Math.min(MAX_SEED, Math.max(0, Math.floor(Number(t) || 0)));
function renderStart() {
  if (chosenDeck === null) chosenDeck = S.defaultDeck;
  if (chosenOpponents === null) chosenOpponents = S.opponentChoices[0];
  if (chosenSeed === null) chosenSeed = freshSeed();
  if (missing === null) loadMissing().then(() => { if (S && !S.game) renderStart(); }).catch(() => {});
  const seedInput = el("input", { type: "number", min: "0", max: String(MAX_SEED), step: "1", value: String(chosenSeed), id: "seed", on: { input: e => { chosenSeed = seedFrom(e.target.value); }, change: e => { e.target.value = String(chosenSeed); } } });
  app.replaceChildren(el("div", { class: "start" },
    el("h1", {}, "Commander, four at the table"),
    el("p", { class: "lede" }, "You take the first seat with one of your decks. The computer plays the other three decks. Every new game deals a new seed; type an earlier seed to get the same deal again."),
    el("div", { class: "decks", role: "group", "aria-label": "Your deck" }, S.decks.map(d => el("button", { class: "deck", "aria-pressed": d === chosenDeck ? "true" : "false",
      on: { click: () => { chosenDeck = d; renderStart(); } } }, el("strong", {}, DECK_TITLES[d] || d), el("span", {}, d === chosenDeck ? "Your deck" : "")))),
    el("div", { class: "opponents", role: "group", "aria-label": "Opponents" }, el("span", {}, "Opponents"), S.opponentChoices.map(a => {
      const [title, what] = OPPONENT_TITLES[a] || [a, ""];
      return el("button", { class: "btn opponent", "aria-pressed": a === chosenOpponents ? "true" : "false", on: { click: () => { chosenOpponents = a; renderStart(); } } }, title + " (" + what + ")");
    })),
    el("div", { class: "seedrow" }, el("label", { for: "seed" }, "Seed"), seedInput,
      el("button", { class: "btn quiet", on: { click: () => { chosenSeed = freshSeed(); renderStart(); } } }, "New seed")),
    el("button", { class: "btn primary", on: { click: start } }, "Start the game"),
    el("button", { class: "btn quiet", on: { click: quit } }, "Quit"),
    el("div", { class: "problems" }, el("button", { class: "btn quiet cardart", on: { click: showArt } }, "Card art"),
      el("button", { class: "btn quiet", on: { click: showMissing } }, "Known problems"),
      el("span", { class: "meta" }, missing ? problemsLine() : "")),
    el("p", { class: "meta build" }, buildText())));
}
async function start() {
  if (busy) return;
  busy = true;
  try { const res = await whileTheyPlay(() => post("/api/new", { deck: chosenDeck, seed: chosenSeed, opponents: chosenOpponents })); sel = fresh(-1); note = null; skipSeen = new Set(); await load();
    if (res.crashed) alert(CRASHED); else if (!res.ok) alert("The game could not start: " + res.error); }
  finally { busy = false; }
}

// A second window on the same game catches up when you come back to it.
window.addEventListener("focus", () => { if (!busy && S && S.game && !S.game.end) load(true); });

// Held open while this window shows the game: the program stops a few minutes after the last window closed.
// A window that is closed or reloaded says goodbye. One that goes without it (a tab the browser unloaded to save memory)
// keeps a game in progress running for hours. A discarded tab still gets pagehide, but while hidden and with no
// beforeunload; a close or reload asks beforeunload first.
const windowId = Math.random().toString(36).slice(2);
let presence = new EventSource("/api/presence?window=" + windowId);
let leaving = false;
window.addEventListener("beforeunload", () => { leaving = true; });
window.addEventListener("pagehide", () => {
  presence.close();
  if (!leaving && document.visibilityState !== "visible") return;
  navigator.sendBeacon("/api/goodbye", new Blob([JSON.stringify({ window: windowId })], { type: "application/json" }));
});
// Back and forward can restore the page as it was.
window.addEventListener("pageshow", e => { leaving = false; if (e.persisted) presence = new EventSource("/api/presence?window=" + windowId); });

load();
