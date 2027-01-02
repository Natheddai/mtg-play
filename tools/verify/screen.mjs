// The screen check: a made-up four-player turn-40 board in the packaged page, at 1920x1080, with and without Large
// text. Fails when cards overlap other than tucked, when one of your cards or the question is off screen, when a card
// name is under 12px (16px Large), when text is under 4.5:1, or when a too-full opponent area does not scroll itself.
// Your lands: every name can be seen and every land picked; the four mana displays show the view's numbers; "In effect
// now" lists the choices. Then a crowd of 1,000 identical tokens: one pile, attacking with all of them in three clicks; your hand sorted; and
// "Skip until my turn" sending only Pass; a computer player's move shown large with its targets marked. All of it
// twice: with the plain cards, and with card pictures (whose artist line nothing may cover).
//   node tools/verify/screen.mjs --app out/ui/MtgPlay.Ui.exe [--out out/verify] [--headed]
import { spawn } from "node:child_process";
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { launch, sleep } from "./browser.mjs";

const arg = (name, fallback) => { const i = process.argv.indexOf("--" + name); return i < 0 ? fallback : process.argv[i + 1]; };
const APP = resolve(arg("app", "out/ui/MtgPlay.Ui.exe")), OUT = resolve(arg("out", "out/verify"));
const PORT = Number(arg("port", "5198")), URL_ = "http://127.0.0.1:" + PORT;
mkdirSync(OUT, { recursive: true });
const faults = [];
const fault = (kind, detail) => { faults.push(kind + ": " + detail); console.log("FAULT " + kind + ": " + detail); };

// Runs in the page: replaces the table of the game that is open with the made-up one.
function madeUp() {
  const v = S.view;
  const kinds = [
    // name, types, subtypes, colours, cost, keywords
    ["Ancient Cinderwing Matriarch of the Deep", ["Creature"], ["Dragon"], ["Red"], "{4}{R}{R}", ["flying", "trample"]],
    ["Grove Warden", ["Creature"], ["Elf"], ["Green"], "{G}", ["vigilance"]],
    ["Tidecaller Adept", ["Creature"], ["Wizard"], ["Blue"], "{2}{U}", []],
    ["Twin Oath Paladin", ["Creature"], ["Knight"], ["White", "Black"], "{W}{B}", ["lifelink"]],
    ["Myriad Sky Sovereign", ["Creature"], ["Spirit"], ["White", "Blue", "Black"], "{1}{W}{U}{B}", ["flying"]],
    ["Night Stalker", ["Creature"], ["Vampire"], ["Black"], "{1}{B}", ["menace"]],
    ["Clockwork Servitor", ["Artifact", "Creature"], ["Construct"], [], "{3}", []],
    ["Signet of the Long Road", ["Artifact"], [], [], "{2}", []],
    ["Blade of Many Winters", ["Artifact"], ["Equipment"], [], "{2}", []],
    ["Chains of Quiet Custody", ["Enchantment"], ["Aura"], ["White"], "{1}{W}", []],
    ["Banner of the Verdant Host", ["Enchantment"], [], ["Green"], "{2}{G}", []],
    ["Windswept Ridge of the Elder Kings", ["Land"], ["Mountain"], [], null, []],
    ["Verdant Hollow", ["Land"], [], [], null, []],
    ["Silent Ridge of No Water", ["Land"], [], [], null, []],
  ];
  kinds.forEach((k, i) => v.cards["x" + i] = { name: k[0], types: k[1], subtypes: k[2], colors: k[3], cost: k[4], keywords: k[5],
    power: k[1].includes("Creature") ? 3 : null, toughness: k[1].includes("Creature") ? 4 : null,
    // The engine's shape: a line of name, cost and types, then the rules; "Grove Warden" has none.
    text: k[0] + (k[4] ? " " + k[4] : "") + " — " + k[1].join(" ") + (k[2].length ? " — " + k[2].join(" ") : "") +
      (i === 1 ? "" : "\nWhenever this becomes the target of a spell, draw a card, then discard a card.") });
  let oid = 9000;
  const bf = [];
  const put = (seat, i, more) => {
    const k = kinds[i], c = v.cards["x" + i];
    const p = { oid: oid++, def: "x" + i, owner: seat, controller: seat, tapped: false, summoningSick: false, damage: 0,
      isToken: false, plusOne: 0, counters: [], attachedTo: null, attachedHere: [], types: k[1], subtypes: k[2], colors: k[3],
      power: c.power, toughness: c.toughness, keywords: k[5], chosen: null, transformed: false, ward: null,
      isCommander: false, attacking: null, blocking: [], ...more };
    bf.push(p);
    return p;
  };
  const attach = (host, i, seat) => { const a = put(seat, i, { attachedTo: { oid: host.oid } }); host.attachedHere.push({ oid: a.oid }); };
  for (const s of v.seats) {
    const seat = s.seat, big = seat === v.seats[1].seat;
    for (let n = 0; n < (big ? 40 : 13); n++) {
      const p = put(seat, n % 7, { tapped: n % 4 === 1, plusOne: n % 5 === 2 ? 12000 : 0, summoningSick: n % 6 === 3,
        damage: n % 7 === 4 ? 2 : 0, counters: n === 6 ? [{ name: "shield", count: 1 }] : [] });
      if (n === 0 || n === 1) attach(p, 8, seat);
      if (n === 0) attach(p, 9, seat);
    }
    const makes = (...colors) => ({ colors, usable: true });
    for (let n = 0; n < 4; n++) put(seat, 7, { tapped: n === 0, mana: makes("W", "U") });
    for (let n = 0; n < 2; n++) put(seat, 10, { chosen: "Red" });
    for (let n = 0; n < 6; n++) put(seat, 11, { tapped: n < 2, mana: makes("R") });
    for (let n = 0; n < 3; n++) put(seat, 12, { tapped: n < 1, mana: makes("G", "W") });
    for (let n = 0; n < 2; n++) put(seat, 13);
    s.life = seat === v.you.seat ? 7 : 1234567;
    s.commandZone = [];
    const amounts = (total, w, u, b, r, g, c, more) => ({ total, W: w, U: u, B: b, R: r, G: g, C: c, atLeast: false, colorsAtLeast: false, ...more });
    const pile = (color, count, more) => ({ color, count, mana: "{" + color + "}", def: "x10", restricted: false, kept: false, ...more });
    const nth = (seat - v.you.seat + 4) % 4;
    s.manaPool = [{ W: 0, U: 2, B: 0, R: 0, G: 0, C: 1, piles: [pile("G", 3, { restricted: true })] },
      { W: 0, U: 0, B: 0, R: 4, G: 0, C: 0, piles: [] }, { W: 0, U: 0, B: 0, R: 0, G: 0, C: 0, piles: [] },
      { W: 1, U: 0, B: 0, R: 0, G: 0, C: 0, piles: [pile("R", 2, { kept: true })] }][nth];
    s.moreMana = [amounts(9, 4, 4, 0, 6, 3, 0), amounts(7, 0, 0, 0, 7, 0, 0), amounts(12, 12, 0, 0, 0, 5, 0, { atLeast: true }), null][nth];
    if (nth === 0) { v.you.manaPool = s.manaPool; }
  }
  bf[2].text = v.cards[bf[2].def].text + " (its own text)";   // a permanent's own text has the same shape
  v.battlefield = bf;
  v.turn = 40;
  v.status = { ...v.status, isPreGame: false };
  v.step = "Main1";
  v.activePlayer = v.you.seat;
  v.you.hand = Array.from({ length: 12 }, (_, i) => ({ oid: 8000 + i, def: "x" + (i % 13) }));
  v.stack = Array.from({ length: 14 }, (_, i) => ({ sid: 700 + i, kind: i % 2 ? "TriggeredAbility" : "Spell", def: "x" + (i % 13),
    controller: i % 4, source: null, targets: [], isCopy: false, asAdventure: false, description: "Draw a card, then discard a card." }));
  v.prompt = { requestId: 999999, kind: "PriorityActionRequest", mode: "priority", nothingToDo: false, quiet: false,
    options: [{ i: 0, action: "Pass" }, ...v.you.hand.filter((_, i) => i % 3 === 0).map((c, i) => ({ i: i + 1, action: "CastSpell", oid: c.oid, payable: i % 2 === 0, affordable: false }))] };
  sel = fresh(999999);
  render();
}

// Runs in the page: adds 1,000 identical tokens of yours, a tapped, a countered and an equipped one among them, and
// asks for attackers. Answers are caught, not sent.
function crowd() {
  const v = S.view, me = v.you.seat;
  v.cards.tok = { name: "Soldier", types: ["Creature"], subtypes: ["Soldier"], colors: ["White"], cost: null, keywords: [], power: 1, toughness: 1, text: "Soldier — Creature — Soldier" };
  v.cards.gear = v.cards.x8;
  let oid = 20000;
  const token = more => ({ oid: oid++, def: "tok", owner: me, controller: me, tapped: false, summoningSick: false, damage: 0, isToken: true,
    plusOne: 0, counters: [], attachedTo: null, attachedHere: [], types: ["Creature"], subtypes: ["Soldier"], colors: ["White"],
    power: 1, toughness: 1, keywords: [], chosen: null, transformed: false, ward: null, isCommander: false, attacking: null, blocking: [], ...more });
  const many = Array.from({ length: 1000 }, () => token());
  const odd = [token({ tapped: true }), token({ plusOne: 1, power: 2, toughness: 2 }), token()];
  const gear = { ...token(), oid: oid++, def: "gear", isToken: false, types: ["Artifact"], subtypes: ["Equipment"], power: null, toughness: null, attachedTo: { oid: odd[2].oid } };
  odd[2].attachedHere = [{ oid: gear.oid }];
  v.battlefield = v.battlefield.filter(p => p.controller !== me || p.types.includes("Land")).concat(many, odd, gear);
  const players = v.seats.filter(s => s.seat !== me).map(s => s.seat);
  const attackers = [...many, odd[1], odd[2]];
  v.prompt = { requestId: 999998, kind: "DeclareAttackersRequest", mode: "attack", seats: players, mustAttackTogether: null,
    options: attackers.map((t, i) => ({ i, oid: t.oid, players, planeswalkers: [], mustAttack: false })) };
  sel = fresh(999998);
  window.sent = [];
  answer = (pick, pairs) => window.sent.push({ pick, pairs });
  render();
}

// Runs in the page: Patchwork Banner asks for a creature type, with a Dragon deck and Goblins only findable by search.
function typeQuestion() {
  const v = S.view;
  v.cards.banner = { name: "Patchwork Banner", types: ["Artifact"], subtypes: [], colors: [], cost: "{3}", keywords: [], power: null, toughness: null,
    text: "Patchwork Banner {3} — Artifact\nAs Patchwork Banner enters, choose a creature type.\nCreatures you control of the chosen type get +1/+1." };
  const types = ["Advisor", "Angel", "Dragon", "Goblin", "Human", "Shaman", "Soldier", "Spirit", ...Array.from({ length: 300 }, (_, i) => "Type" + i)];
  v.typeChoice = { deck: { Dragon: 14, Shaman: 4, Human: 3 } };
  v.prompt = { requestId: 999970, kind: "EntryChoiceRequest", mode: "choice", entryKind: "creatureType", def: "banner", description: "Choose a creature type.",
    options: types.map((label, i) => ({ i, label })) };
  sel = fresh(999970);
  window.sent = [];
  answer = (pick, pairs) => window.sent.push({ pick, pairs });
  render();
}

// Runs in the page: a look at six cards with "a creature card and/or a land card" (two kinds), or a search for up to
// two cards. Answers are caught, not sent.
function cardQuestion(kind) {
  const v = S.view;
  const defs = ["x0", "x1", "x11", "x2", "x12", "x7"];
  const options = defs.map((def, i) => ({ i, oid: 30000 + i, def }));
  v.prompt = kind === "look"
    ? { requestId: 999970, kind: "LibraryLookRequest", mode: "look", options, sentence: "Choose from among the revealed cards", maxTake: 2,
        mayGraveyard: false, least: 1, destinations: ["hand", "battlefield"], eligible: [0, 1, 2, 3, 4], rest: "bottom",
        groups: [{ name: "creature", cards: [0, 1, 3] }, { name: "land", cards: [2, 4] }] }
    : { requestId: 999971, kind: "SearchLibraryRequest", mode: "select", options, min: 0, max: 2, heading: "Find up to two cards.", mayTakeNone: true };
  sel = fresh(v.prompt.requestId);
  window.sent = [];
  answer = (pick, pairs) => window.sent.push({ pick, pairs });
  render();
}

// Runs in the page: a red and green token with no mana cost, on your side.
function dragonSpirit() {
  const v = S.view, me = v.you.seat;
  v.cards.spirit = { name: "Dragon Spirit", types: ["Creature"], subtypes: ["Dragon", "Spirit"], colors: ["Red", "Green"], cost: null, keywords: [], power: 5, toughness: 5, text: "Dragon Spirit — Creature — Dragon Spirit" };
  v.battlefield = v.battlefield.filter(p => p.controller !== me).concat({ oid: 30000, def: "spirit", owner: me, controller: me, tapped: false, summoningSick: false, damage: 0,
    isToken: true, plusOne: 0, counters: [], attachedTo: null, attachedHere: [], types: ["Creature"], subtypes: ["Dragon", "Spirit"], colors: ["Red", "Green"],
    power: 5, toughness: 5, keywords: [], chosen: null, transformed: false, ward: null, isCommander: false, attacking: null, blocking: [] });
  v.prompt = { requestId: 999960, kind: "PriorityActionRequest", mode: "priority", nothingToDo: false, quiet: false, options: [{ i: 0, action: "Pass" }] };
  sel = fresh(999960);
  render();
}

// Runs in the page: lands of each kind, on your side and in your hand.
function landLook() {
  const v = S.view, me = v.you.seat;
  const kinds = [["Forest", ["G"]], ["Mountain", ["R"]], ["Grove", ["R", "G"]], ["Orchard", ["W", "U", "B", "R", "G"]], ["Wastes", ["C"]], ["Maze", []]];
  for (const [name, makes] of kinds) v.cards["land" + name] = { name, types: ["Land"], subtypes: [], colors: [], cost: null, keywords: [], power: null, toughness: null, makes, text: name + " — Land" };
  v.battlefield = v.battlefield.filter(p => p.controller !== me).concat(kinds.map(([name, makes], i) => ({ oid: 31000 + i, def: "land" + name, owner: me, controller: me, tapped: false, summoningSick: false, damage: 0,
    isToken: false, plusOne: 0, counters: [], attachedTo: null, attachedHere: [], types: ["Land"], subtypes: [], colors: [], mana: makes.length ? { colors: makes, usable: true } : undefined,
    power: null, toughness: null, keywords: [], chosen: null, transformed: false, ward: null, isCommander: false, attacking: null, blocking: [] })));
  v.you.hand = kinds.map(([name], i) => ({ oid: 32000 + i, def: "land" + name }));
  render();
}

// Runs in the page: gives every card a made-up picture the size of a Scryfall one, its artist line at the foot, as if the
// art had been downloaded.
function pictures() {
  const made = {};
  const draw = def => made[def] || (made[def] = (() => {
    const c = document.createElement("canvas"); c.width = 488; c.height = 680;
    const g = c.getContext("2d");
    g.fillStyle = "#111"; g.fillRect(0, 0, 488, 680);
    g.fillStyle = "#d9d2c0"; g.fillRect(20, 20, 448, 70);
    g.fillStyle = "#5b7f95"; g.fillRect(36, 100, 416, 300);
    g.fillStyle = "#eee8da"; g.fillRect(36, 430, 416, 190);
    g.fillStyle = "#222"; g.font = "bold 40px sans-serif"; g.fillText(view().cards[def].name.slice(0, 20), 34, 68);
    g.fillStyle = "#fff"; g.font = "28px sans-serif"; g.fillText("Illus. Some Artist  (c) owner", 34, 658);
    return c.toDataURL("image/jpeg", 0.8);
  })());
  // x3 stands for a two-faced card: two pictures.
  S.art = new Proxy({}, { get: (_, def) => typeof def === "string" && view().cards[def] ? (def === "x3" ? [draw(def), draw(def)] : [draw(def)]) : undefined });
  render();
}

// Runs in the page: points at a card of one kind and says how much of its first picture is outside the panel or window.
function pointedCut(which) {
  const v = S.view;
  if (which === "hand") pointAt(v.you.hand[0].def, null, v.you.hand[0].oid);
  else if (which === "two-faced") pointAt("x3", null, null);
  else {
    const p = v.battlefield.find(q => q.controller === v.you.seat && q.attachedHere.length);
    if (!p.keywords.includes("haste")) p.keywords = [...p.keywords, "haste"];
    pointAt(p.def, p, p.oid);
  }
  const panel = document.querySelector(".pointedpanel").getBoundingClientRect();
  const r = document.querySelector("#detail img.face").getBoundingClientRect();
  const over = Math.max(panel.top - r.top, r.bottom - Math.min(panel.bottom, innerHeight), panel.left - r.left, r.right - Math.min(panel.right, innerWidth));
  return { cut: Math.round(over), height: Math.round(r.height), facts: document.querySelector("#detail .over-info").textContent };
}

// Runs in the page: 1,000 identical triggers wait on top of the stack; with ask, the pop-up is up.
function madeRun(ask) {
  const me = view().you.seat;
  const out = (resolved, life) => ({ resolved, complete: true, reasons: [], gained: [], lost: [], counters: [], waiting: [],
    players: [{ seat: me, life: [27, life], poison: [0, 0], hand: [0, 0], library: [0, 0] }] });
  S.run = { def: "x0", controller: me, kind: "TriggeredAbility", count: 1000, always: false, ids: [900001], each: out(1, 28), all: out(1000, 1027) };
  view().prompt = { requestId: 999970, kind: "PriorityActionRequest", mode: "priority", options: [{ i: 0, action: "Pass" }] };
  popFor = -1; popForced = ask; render();
}

// Runs in the page: "Repeat" was pressed with priority and the engine offers two rounds, one of which can't be repeated
// (or, with noneCan, three rounds of which none can).
function madeLoops(noneCan) {
  const me = view().you.seat;
  view().prompt = { requestId: 999960, kind: "PriorityActionRequest", mode: "priority", options: [{ i: 0, action: "Pass" }] };
  const step = { t: "You activate Ancient Cinderwing Matriarch of the Deep." };
  const change = seat => ({ seat, life: 1, cards: 1, poison: 0, mana: 2, permanents: [{ name: "Soldier", number: 1, counters: 1, power: 1, toughness: 1 }] });
  const loop = (n, more) => ({ loop: n, steps: [step, step, step], perRound: [change(me), change((me + 1) % 4)], steady: false, whyNot: null, most: null, mostWhy: null, ...more });
  looping = { game: S.game.id, requestId: 999960, numbers: {}, res: { whyNone: null,
    loops: noneCan ? [1, 2, 3].map(n => loop(n, { whyNot: { t: "A player left the game in it." + " ".repeat(n - 1) } }))
      : [loop(1, { most: 2, mostWhy: { t: "There are only 2 Treasures." } }), loop(2, { whyNot: { t: "A card is drawn from a library you look into." } })] } };
  render();
}

// Runs in the page: "Repeat" pressed in the moment before a pass is made for you.
function repeatBeforeAutoPass() {
  view().prompt = { requestId: 999958, kind: "PriorityActionRequest", mode: "priority", nothingToDo: true, options: [{ i: 0, action: "Pass" }] };
  window.realPost = post; window.realAnswer = answer; window.sent = [];
  post = async () => ({ ok: true, whyNone: { t: "Nothing was repeated." }, loops: [] });
  answer = () => window.sent.push(1);
  render();
  maybeAutoPass();
  openLoops();
}

// Runs in the page: how much of the run line and its switch the stack list hides.
function runLineCut() {
  const line = document.querySelector(".runline").getBoundingClientRect();
  const list = document.querySelector(".runline").closest(".sidelist").getBoundingClientRect();
  return Math.round(Math.max(list.top - line.top, line.bottom - list.bottom, 0));
}

// Runs in the page: three identical triggers of yours and one other are waiting to be ordered.
function orderQuestion() {
  const same = { label: "Soul Warden", text: "Whenever another creature enters, you gain 1 life." };
  view().prompt = { requestId: 999969, kind: "TriggerOrderRequest", mode: "order",
    options: [{ i: 0, ...same, cause: "Bear entered" }, { i: 1, label: "Impact Tremors", text: "Impact Tremors deals 1 damage to each opponent." }, { i: 2, ...same, cause: "Elk entered" }, { i: 3, ...same, cause: "Elk entered" }] };
  sel = fresh(999969);
  window.sent = [];
  answer = (pick, pairs) => window.sent.push({ pick, pairs });
  render();
}

// Runs in the page: what is wrong with what is drawn.
function inspect(minName) {
  const bad = [];
  const rect = e => e.getBoundingClientRect();
  // The part of an element that can be seen: cut by the window and by every ancestor that clips.
  const seen = e => {
    let { left, top, right, bottom } = rect(e);
    for (let a = e.parentElement; a; a = a.parentElement) {
      if (getComputedStyle(a).overflow === "visible") continue;
      const r = rect(a);
      left = Math.max(left, r.left); top = Math.max(top, r.top); right = Math.min(right, r.right); bottom = Math.min(bottom, r.bottom);
    }
    return { left: Math.max(0, left), top: Math.max(0, top), right: Math.min(innerWidth, right), bottom: Math.min(innerHeight, bottom) };
  };
  const what = e => (e.getAttribute("aria-label") || e.textContent.trim().slice(0, 30)) + " [" + e.className + "]";
  const cards = [...document.querySelectorAll(".card:not(.big)")].map(e => ({ e, r: seen(e) })).filter(c => c.r.right > c.r.left && c.r.bottom > c.r.top);
  let overlaps = 0;
  for (let i = 0; i < cards.length; i++) for (let j = i + 1; j < cards.length; j++) {
    const a = cards[i], b = cards[j];
    const w = Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left), h = Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top);
    const slot = a.e.closest(".slot");
    if (w > 1 && h > 1 && !(slot && slot === b.e.closest(".slot")) && overlaps++ < 5) bad.push("cards overlap: " + what(a.e) + " and " + what(b.e));
  }
  const whole = e => { const r = rect(e), s = seen(e); return s.left - r.left < 1 && s.top - r.top < 1 && r.right - s.right < 1 && r.bottom - s.bottom < 1; };
  for (const [name, list] of [["your card off screen", ".mine .card, .hand .card"], ["question off screen", ".prompt, .prompt .ask, .prompt .btns button"]]) {
    const off = [...document.querySelectorAll(list)].filter(e => !whole(e));
    if (off.length) bad.push(name + ": " + off.length + ", first " + what(off[0]));
  }
  const d = document.documentElement;
  if (d.scrollWidth > innerWidth || d.scrollHeight > innerHeight) bad.push("the page scrolls: " + d.scrollWidth + "x" + d.scrollHeight);
  for (const e of document.querySelectorAll(".card .nm")) {
    const size = parseFloat(getComputedStyle(e).fontSize);
    if (size < minName) { bad.push("card name at " + size + "px: " + e.textContent); break; }
  }
  const headed = [...document.querySelectorAll(".card")].filter(c => {
    const name = c.querySelector(".nm")?.textContent;
    return [...c.querySelectorAll(".rules .kw")].some(t => t.textContent.startsWith(name + " "));
  });
  if (headed.length) bad.push("card text starts with its header line: " + headed.length + ", first " + what(headed[0]));
  // Contrast (WCAG 2.x) of every piece of text against what is behind it.
  const rgba = s => { const n = s.match(/[\d.]+/g).map(Number); return { c: n.slice(0, 3), a: n.length > 3 ? n[3] : 1 }; };
  const lum = c => c.map(x => x / 255).map(x => x <= 0.03928 ? x / 12.92 : ((x + 0.055) / 1.055) ** 2.4).reduce((s, x, i) => s + x * [0.2126, 0.7152, 0.0722][i], 0);
  const over = (top, under) => top.c.map((x, i) => x * top.a + under[i] * (1 - top.a));
  const behind = e => {
    if (!e) return [[255, 255, 255]];
    const cs = getComputedStyle(e), own = rgba(cs.backgroundColor);
    const stops = cs.backgroundImage.includes("gradient") ? cs.backgroundImage.match(/rgba?\([^)]*\)/g) : null;
    if (stops) return stops.map(x => rgba(x).c);
    if (own.a === 1) return [own.c];
    const below = behind(e.parentElement);
    return own.a === 0 ? below : below.map(b => over(own, b));
  };
  const low = new Map();
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let n; (n = walker.nextNode());) {
    const e = n.parentElement;
    if (!n.textContent.trim() || e.closest("[hidden], button[disabled], script, style") || !e.getClientRects().length) continue;
    const ink = rgba(getComputedStyle(e).color);
    for (const bg of behind(e)) {
      const a = lum(over(ink, bg)), b = lum(bg), ratio = (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
      if (ratio < 4.5) low.set(e.className || e.tagName, ratio.toFixed(2) + " \"" + n.textContent.trim().slice(0, 30) + "\" [" + (e.className || e.tagName) + "]");
    }
  }
  for (const x of [...low.values()].slice(0, 8)) bad.push("text under 4.5:1: " + x);
  // A picture keeps its foot, where the artist and copyright are: nothing of its own card lies over it.
  // (Measured with tapped cards stood upright again.)
  const covered = [];
  const upright = document.head.appendChild(document.createElement("style"));
  upright.textContent = ".card { transform: none !important; }";
  for (const img of document.querySelectorAll(".card > img.face")) {
    const r = rect(img);
    if (!r.width || img.closest(".sideways")) continue;
    const h = Math.min(r.height, r.width * 680 / 488), foot = r.bottom - h * 0.07;
    for (const e of img.parentElement.children) {   // a child that clips its own content stands for all in it
      if (e.tagName === "IMG") continue;
      const o = rect(e);
      if (o.width && o.height && o.bottom > foot + 1 && o.top < r.bottom - 1 && o.right > r.left + 1 && o.left < r.right - 1) { covered.push(what(img.parentElement) + " by " + e.className); break; }
    }
  }
  const lost = [...document.querySelectorAll(".card:not(.tucked) > .over-info > .pt")].filter(e => {
    const o = rect(e), c = rect(e.parentElement);
    return o.width && (o.bottom > c.bottom + 1 || o.top < c.top - 1 || o.left < c.left - 1 || o.right > c.right + 1);
  });
  upright.remove();
  if (lost.length) bad.push("the size now is cut off: " + lost.length + ", first " + what(lost[0].closest(".card")));
  if (covered.length) bad.push("the artist line is covered: " + covered.length + ", first " + covered[0]);
  const full = document.querySelector(".seat");   // the first opponent has far more cards than fit
  if (!(full.scrollHeight > full.clientHeight + 1 && /auto|scroll/.test(getComputedStyle(full).overflowY))) bad.push("the full opponent area does not scroll by itself: " + full.scrollHeight + " in " + full.clientHeight);
  return { bad, cards: cards.length, width: getComputedStyle(document.querySelector(".table")).getPropertyValue("--cw") };
}

const dll = APP.endsWith(".dll");
const app = spawn(dll ? "dotnet" : APP, [...(dll ? [APP] : []), "--port", String(PORT), "--no-browser"], { stdio: "ignore", cwd: dirname(APP) });
let browser;
try {
  for (let i = 0; i < 300; i++) { try { if ((await fetch(URL_ + "/api/state")).ok) break; } catch { /* not yet */ } await sleep(100); }
  browser = await launch({ headed: process.argv.includes("--headed"), width: 1920, height: 1080 });
  const page = await browser.page(URL_, fault);
  if (!await page.click(`[...document.querySelectorAll(".start button")].find(b => b.textContent.startsWith("Start the game"))`, "Start the game")) throw new Error("no start button");
  for (let i = 0; i < 300 && !await page.eval("!!(S && S.view && S.view.prompt)"); i++) await sleep(100);
  // The whole check twice: the plain cards, then with pictures downloaded.
  for (const withArt of [false, true]) {
  const label = withArt ? "with art, " : "";
  const shot = name => join(OUT, "screen-" + (withArt ? "art-" : "") + name + ".png");
  if (withArt) {
    await page.eval("window.old = true; location.reload()");
    for (let i = 0; i < 300 && !await page.eval("!window.old && !!(window.document.querySelector('.table') && S && S.view && S.view.prompt)"); i++) await sleep(100);
  }
  await page.eval("(" + madeUp + ")()");
  if (withArt) await page.eval("(" + pictures + ")()");
  for (const [name, large, min] of [["normal", false, 12], ["large", true, 16]]) {
    await page.eval(`if (largeText !== ${large}) toggleLarge()`);
    await sleep(200);
    const r = await page.eval("(" + inspect + ")(" + min + ")");
    console.log(label + name + ": " + r.cards + " cards in sight, card width " + r.width);
    for (const b of r.bad) fault(label + name, b);
    await page.screenshot(shot(name));
    // "Resolve all": the pop-up fits and reads, and the stack list keeps its one line when it is closed.
    const before = await page.eval("view().prompt");
    await page.eval("(" + madeRun + ")(true)");
    await sleep(200);
    const box = await page.eval(`(() => { const b = document.querySelector(".resolveover .box"); if (!b) return null; const r = b.getBoundingClientRect();
      return { fits: r.top >= 0 && r.bottom <= innerHeight && r.left >= 0 && r.right <= innerWidth, says: b.querySelector("h2").textContent, result: b.querySelector(".result").textContent }; })()`);
    if (!box || !box.fits || !box.says.endsWith("triggered 1,000 times") || !box.result.includes("27 to 1,027 life")) fault(label + name, "resolve pop-up: " + JSON.stringify(box));
    for (const b of (await page.eval("(" + inspect + ")(" + min + ")")).bad) fault(label + name + ", resolve pop-up", b);
    await page.screenshot(shot("resolve-" + name));
    await page.eval("(" + madeRun + ")(false)");
    await sleep(200);
    await page.eval(`document.querySelector(".resolveover .oneatatime")?.click()`);
    await sleep(200);
    const line = await page.eval(`document.querySelector(".runline")?.textContent`);
    if (!line || !line.includes("×1,000")) fault(label + name, "the stack list has no run line: " + line);
    await page.eval("delete S.run; popForced = false; view().prompt = " + JSON.stringify(before) + "; render()");
    // "Repeat": the pop-up fits and reads, one entry per round.
    await page.eval("(" + madeLoops + ")()");
    await sleep(200);
    const again = await page.eval(`(() => { const b = document.querySelector(".loopover .box"); if (!b) return null; const r = b.getBoundingClientRect();
      const d = b.querySelector(".loopdead");
      return { fits: r.top >= 0 && r.bottom <= innerHeight && r.left >= 0 && r.right <= innerWidth, entries: b.querySelectorAll(":scope > .loopentry").length, go: b.querySelectorAll(".looprepeat").length,
        folded: d ? d.querySelectorAll(".loopentry").length : 0, open: !!d && d.open }; })()`);
    if (!again || !again.fits || again.entries !== 1 || again.go !== 1 || again.folded !== 1 || again.open) fault(label + name, "repeat pop-up: " + JSON.stringify(again));
    for (const b of (await page.eval("(" + inspect + ")(" + min + ")")).bad) fault(label + name + ", repeat pop-up", b);
    await page.screenshot(shot("repeat-" + name));
    await page.eval("(" + madeLoops + ")(true)");
    await sleep(200);
    const none = await page.eval(`(() => { const b = document.querySelector(".loopover .box"); if (!b) return null;
      return { head: b.querySelector("h2").textContent, reasons: b.querySelectorAll(".loopwhynot").length, entries: b.querySelectorAll(".loopentry").length, go: b.querySelectorAll(".looprepeat").length }; })()`);
    if (!none || none.head !== "Nothing can be repeated now" || none.reasons !== 1 || none.entries !== 0 || none.go !== 0) fault(label + name, "repeat pop-up, none can: " + JSON.stringify(none));
    for (const b of (await page.eval("(" + inspect + ")(" + min + ")")).bad) fault(label + name + ", repeat pop-up, none can", b);
    await page.eval("looping = null; view().prompt = " + JSON.stringify(before) + "; render()");
  }
  await page.eval("if (largeText) toggleLarge()");
  await sleep(200);

  // A stop because you must act first holds the run: "Always" and skipping would start it again without end.
  {
    const before = await page.eval("view().prompt");
    await page.eval("(" + madeRun + ")(false)");
    const held = await page.eval(`(() => { const real = startResolve; let started = 0; startResolve = () => started++;
      S.run.always = true; S.stopped = { why: "must", def: "x0", done: 1 }; skipFrom = view().turn;
      noteResolve(); maybeAutoPass(); const r = { started, skipping: skipFrom !== null };
      startResolve = real; delete S.run; delete S.stopped; heldRun = new Set(); dismissed = new Set(); return r; })()`);
    if (held.started || held.skipping) fault(label + "resolve", "a forced action does not hold the run: " + JSON.stringify(held));
    await page.eval("view().prompt = " + JSON.stringify(before) + "; render()");
  }

  // "Repeat" pressed just before an automatic pass holds the pass and keeps the pop-up.
  {
    const before = await page.eval("view().prompt");
    await page.eval("(" + repeatBeforeAutoPass + ")()");
    await sleep(500);
    const got = await page.eval(`({ passed: window.sent.length, open: !!document.querySelector(".loopover") })`);
    if (got.passed || !got.open) fault(label + "repeat", "an automatic pass went ahead of Repeat: " + JSON.stringify(got));
    await page.eval("post = window.realPost; answer = window.realAnswer; looping = null; view().prompt = " + JSON.stringify(before) + "; render()");
  }

  // The order question: identical triggers are one line, and it moves them as a block.
  {
    const before = await page.eval("({ prompt: view().prompt, answer: 0 }).prompt");
    await page.eval("window.realAnswer = answer; (" + orderQuestion + ")()");
    const rows = await page.eval(`[...document.querySelectorAll(".orderrow strong")].map(e => e.textContent)`);
    const because = await page.eval(`document.querySelector(".orderrow .lognote")?.textContent`);
    if (rows.length !== 2 || rows[0] !== "3 × Soul Warden" || because !== "Because: Bear entered; Elk entered") fault(label + "order", "rows: " + JSON.stringify(rows));
    await page.eval(`document.querySelectorAll(".orderrow")[1].click()`);
    await page.eval(`document.querySelectorAll(".orderrow")[0].click()`);
    const sent = await page.eval("JSON.stringify(window.sent.map(s => s.pick))");
    if (sent !== "[[1,0,2,3]]") fault(label + "order", "sent " + sent);
    await page.eval("answer = window.realAnswer; view().prompt = " + JSON.stringify(before) + "; render()");
  }

  // The card pointed at: its picture whole, the artist line with it, also in a window the height of a real browser's.
  if (withArt) {
    for (const height of [1080, 950]) for (const large of [false, true]) {
      await page.send("Emulation.setDeviceMetricsOverride", { width: 1920, height, deviceScaleFactor: 1, mobile: false });
      await page.eval(`if (largeText !== ${large}) toggleLarge(); else render()`);
      await sleep(200);
      for (const which of ["hand", "gained facts", "two-faced"]) {
        const r = await page.eval("(" + pointedCut + ")(" + JSON.stringify(which) + ")");
        const where = "1920x" + height + (large ? " large" : "") + ", " + which;
        if (r.cut > 1 || r.height < 360) fault("pointed card", where + ": " + r.cut + "px of the picture is cut off, drawn " + r.height + "px high");
        if (which === "gained facts" && !r.facts.includes("has haste")) fault("pointed card", where + ": no gained fact shown: " + r.facts);
      }
      const before = await page.eval("view().prompt");
      await page.eval("(" + madeRun + ")(false)");
      await page.eval(`(() => { for (const i of S.run.ids) dismissed.add(i); render(); })()`);
      await sleep(200);
      await page.eval("(" + pointedCut + ")('hand')");
      const hidden = await page.eval("(" + runLineCut + ")()");
      if (hidden > 1) fault("pointed card", "1920x" + height + (large ? " large" : "") + ": " + hidden + "px of the stack's run line is hidden");
      await page.eval("delete S.run; view().prompt = " + JSON.stringify(before) + "; render()");
      await page.screenshot(shot("pointed-" + height + (large ? "-large" : "")));
    }
    await page.send("Emulation.setDeviceMetricsOverride", { width: 1920, height: 1080, deviceScaleFactor: 1, mobile: false });
    await page.eval("if (largeText) toggleLarge()");
    await sleep(200);
  }

  // Every land of yours: its name is not under another card, and a click there reaches that land.
  const lands = await page.eval(`(() => {
    const mine = view().battlefield.filter(p => p.controller === view().you.seat && p.types.includes("Land"));
    const hidden = [];
    for (const p of mine) {
      const card = document.querySelector('.mine .card[data-oid="' + p.oid + '"]');
      const r = card && card.querySelector(".nm").getBoundingClientRect();
      const at = r && document.elementFromPoint(r.left + 4, r.top + r.height / 2);
      if (!at || at.closest(".card") !== card) hidden.push(nameOf(p.def) + " " + p.oid);
    }
    const piles = [...document.querySelectorAll(".mine .landpile")].map(e => e.querySelectorAll(".card").length);
    return { n: mine.length, hidden, most: Math.max(...piles), groups: [...document.querySelectorAll(".mine .landgroup")].map(e => e.dataset.mana) };
  })()`);
  if (lands.n !== 11 || lands.hidden.length) fault("lands", lands.n + " lands, hidden or unclickable: " + lands.hidden.join());
  if (lands.most !== 4 || lands.groups.join() !== "R,several,none") fault("lands", "piles of up to four by colour: " + JSON.stringify(lands));

  const mana = await page.eval(`(() => {
    const text = e => [...e.children].map(c => c.textContent).join(" | ");
    const you = document.querySelector(".you");
    return { pool: text(you.querySelector('[aria-label="mana pool"]')), tap: text(you.querySelector(".pool.tapfor")),
      tagged: you.querySelector('[aria-label="tagged mana"]').textContent,
      others: [...document.querySelectorAll(".seat .manaline")].map(e => text(e.querySelector(".pool")) + " / " + e.querySelector(".ready").textContent),
      effects: document.querySelector(".panel.effects").textContent };
  })()`);
  const want = {
    pool: "Mana in your pool | 0 | 2 | 0 | 0 | 3* | 1",
    tap: "You can still tap for | 9 mana, each colour up to: | 4 | 4 | 6 | 3",
    others: ["0 | 0 | 0 | 4 | 0 | 0 / 7 mana ready", "0 | 0 | 0 | 0 | 0 | 0 / at least 12 mana ready", "1 | 0 | 0 | 2* | 0 | 0 / 0 mana ready"],
  };
  for (const k of ["pool", "tap", "others"]) if (JSON.stringify(mana[k]) !== JSON.stringify(want[k])) fault("mana", k + " shows " + JSON.stringify(mana[k]));
  if (!mana.tagged.includes("restricted") || !mana.effects.includes("×2: Red")) fault("mana", "tagged or in effect: " + JSON.stringify([mana.tagged, mana.effects]));

  await page.eval("(" + crowd + ")()");
  await sleep(200);
  console.log("drawing 1,000 tokens: " + await page.eval("(() => { const t = performance.now(); render(); return Math.round(performance.now() - t); })()") + " ms");
  const slots = await page.eval(`[...document.querySelectorAll(".mine .card")].filter(c => c.getAttribute("aria-label").includes("Soldier")).map(c => c.dataset.count || "1")`);
  if (slots.sort().join() !== "1,1,1,1000") fault("piles", "expected one pile of 1,000 and three tokens apart, got " + slots.join());
  await page.screenshot(shot("crowd"));
  const r = await page.eval("(" + inspect + ")(12)");
  for (const b of r.bad.filter(x => !x.startsWith("the full opponent"))) fault("crowd", b);
  await page.click(`document.querySelector(".mine .slot.huge .card")`, "the pile");
  await page.screenshot(shot("pile"));
  await page.click(`document.querySelector(".pilechooser .pilerow .all")`, "All");
  await page.click(`[...document.querySelectorAll(".prompt .btn")].find(b => b.textContent.startsWith("Attack"))`, "Attack");
  const sent = await page.eval("window.sent");
  if (sent.length !== 1 || sent[0].pairs.length !== 1000 || new Set(sent[0].pairs.map(p => p[0])).size !== 1000)
    fault("attack by number", "three clicks did not send 1,000 attackers: " + JSON.stringify(sent).slice(0, 200));

  // A typed number: part of the pile attacks, and shows as its own pile.
  await page.eval("sel = fresh(999998); render()");
  await page.click(`document.querySelector(".mine .slot.huge .card")`, "the pile");
  await page.eval(`(() => { const i = document.querySelectorAll(".pilechooser input"); i[0].value = 300; i[1].value = 200; })()`);
  await page.click(`[...document.querySelectorAll(".pilechooser .btn")].find(b => b.textContent === "OK")`, "OK");
  const split = await page.eval(`({ pairs: sel.pairs.length, first: sel.pairs.filter(p => p[1] === 0).length, piles: [...document.querySelectorAll(".mine .card.pile")].map(c => c.dataset.count).sort() })`);
  if (split.pairs !== 500 || split.first !== 300 || split.piles.join() !== "200,300,500") fault("attack by number", "300 and 200 typed: " + JSON.stringify(split));

  // The hand: Type at first, then Cost (lands first), then Custom, remembered.
  const names = `[...document.querySelectorAll(".hand .card .nm")].map(e => e.textContent)`;
  const byType = await page.eval(names);
  await page.click(`[...document.querySelectorAll(".handsort .btn")].find(b => b.textContent.endsWith("Cost"))`, "Cost");
  const byCost = await page.eval(names);
  if (!/Ridge|Hollow/.test(byCost[0]) || !/Ridge|Hollow/.test(byType[byType.length - 1])) fault("hand sort", "lands first by Cost and last by Type: " + byType.join() + " / " + byCost.join());
  await page.click(`[...document.querySelectorAll(".handsort .btn")].find(b => b.textContent.endsWith("Custom"))`, "Custom");
  await page.eval(`(() => { const h = view().you.hand; dropCard(h[h.length - 1].oid, null); })()`);
  const custom = await page.eval(`({ kept: localStorage.getItem("handSort"), last: document.querySelector(".hand").lastElementChild.dataset.oid, want: String(view().you.hand[view().you.hand.length - 1].oid) })`);
  if (custom.kept !== "custom" || custom.last !== custom.want) fault("hand sort", "a card moved to the right did not stay there: " + JSON.stringify(custom));
  await page.eval(`localStorage.removeItem("handSort"); localStorage.removeItem("handOrder")`);

  // The card picker: one creature and one land; a second creature replaces the first, never the land; the button
  // names the kind left empty; every pick there is shows in a slot.
  await page.eval(`(${cardQuestion})("look")`);
  const tile = i => page.click(`document.querySelectorAll(".pickgrid .pickcard > .card")[${i}]`, "card " + i);
  const pickerState = () => page.eval(`({ ask: document.querySelector(".prompt .ask").textContent,
    slots: [...document.querySelectorAll(".pickslot")].map(e => e.textContent),
    done: [...document.querySelectorAll(".prompt .pickdone")].map(e => e.textContent),
    on: [...document.querySelectorAll('.pickgrid [aria-pressed="true"]')].length, full: !!document.querySelector(".pickfull") })`);
  const nameOfTile = i => page.eval(`nameOf(view().prompt.options[${i}].def)`);
  const is = (what, got, wanted) => { if (JSON.stringify(got) !== JSON.stringify(wanted)) fault("picker", what + ": " + JSON.stringify(got) + ", expected " + JSON.stringify(wanted)); };
  let now = await pickerState();
  is("the rule", now.ask, "Take one creature card, one land card, or both");
  is("nothing picked", [now.slots, now.done], [["Creature: none yet", "Land: none yet"], ["Pick a card first"]]);
  await tile(0);
  now = await pickerState();
  is("one creature", now.done, ["Put 1 card onto the battlefield, no land", "Put 1 card into your hand, no land"]);
  await tile(2);
  await tile(1);
  now = await pickerState();
  is("a second creature keeps the land", [now.slots, now.on], [["Creature: " + await nameOfTile(1), "Land: " + await nameOfTile(2)], 2]);
  await page.screenshot(shot("picker"));
  for (const b of (await page.eval("(" + inspect + ")(12)")).bad.filter(x => !x.startsWith("the full opponent"))) fault("picker", b);
  await page.click(`document.querySelector(".prompt .pickdone")`, "onto the battlefield");
  is("the answer", await page.eval("window.sent"), [{ pick: [2, 1, 7], pairs: [] }]);
  await tile(1);
  now = await pickerState();
  is("a second click puts it back", now.slots, ["Creature: none yet", "Land: " + await nameOfTile(2)]);
  await page.eval(`(${cardQuestion})("search")`);
  await tile(0); await tile(1); await tile(2);
  now = await pickerState();
  is("a third of two is refused aloud", [now.on, now.full], [2, true]);
  // New targets among cards that are not on the table: a click must change the target that is sent.
  await page.eval(`(() => { ${cardQuestion.toString()}; cardQuestion("search");
    const v = view(); v.prompt = { requestId: 999965, kind: "ChooseCopyTargetsRequest", mode: "retarget", def: "x0", current: [{ type: "Card", oid: 29999 }],
      options: v.prompt.options.map(o => ({ i: o.i, def: o.def, target: { type: "Card", oid: o.oid } })) };
    sel = fresh(999965); render(); })()`);
  await tile(1);
  await page.click(`document.querySelector(".prompt .btns .btn.primary")`, "confirm the new target");
  is("a new target among cards is sent", await page.eval("window.sent"), [{ pick: [], pairs: [[0, 1]] }]);
  // A long list of cards: typing narrows it, Enter picks.
  await page.eval(`(${cardQuestion})("search")`);
  await page.eval(`(() => { const v = view(), p = v.prompt; for (let i = 0; i < 30; i++) v.cards["y" + i] = { ...v.cards.x0, name: "Library card number " + i };
    p.options = Array.from({ length: 30 }, (_, i) => ({ i, oid: 30000 + i, def: "y" + i })); sel = fresh(p.requestId); render(); })()`);
  const found = await page.eval(`(() => { const s = document.querySelector(".prompt .search"); s.value = nameOf("y17"); s.dispatchEvent(new Event("input", { bubbles: true }));
    const shown = document.querySelectorAll(".pickgrid .pickcard").length; s.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    return { shown, picked: sel.picks }; })()`);
  is("search a long list of cards", found, { shown: 1, picked: [17] });

  // Copies of one card are shown once: each click takes one more, and one can be put back.
  await page.eval(`(${cardQuestion})("search")`);
  await page.eval(`(() => { const p = view().prompt; p.options = Array.from({ length: 31 }, (_, i) => ({ i, oid: 30000 + i, def: i === 30 ? "x11" : "x0" })); sel = fresh(p.requestId); render(); })()`);
  const copies = () => page.eval(`({ shown: document.querySelectorAll(".pickgrid .pickcard").length, picked: sel.picks.length, says: document.querySelector(".pickgrid .under").textContent })`);
  await tile(0); await tile(0);
  is("two copies of one card", await copies(), { shown: 2, picked: 2, says: "30 copies, 2 picked" });
  await page.click(`[...document.querySelectorAll(".pickgrid .btn")].find(b => b.textContent === "Put one back")`, "Put one back");
  is("one copy put back", await copies(), { shown: 2, picked: 1, says: "30 copies, 1 picked" });

  // Cards that go to different places are shown as cards: the first click takes the first place.
  await page.eval(`(() => { ${cardQuestion.toString()}; cardQuestion("search");
    const v = view(); v.prompt = { requestId: 999960, kind: "AssignFoundCardsRequest", mode: "order", slots: ["battlefieldTapped", "hand"],
      options: [{ i: 0, oid: 30000, def: "x11" }, { i: 1, oid: 30001, def: "x12" }] };
    sel = fresh(999960); render(); })()`);
  await tile(1);
  const places = await page.eval(`[...document.querySelectorAll(".pickslot")].map(e => e.textContent)`);
  is("the first place is taken", places, ["To the battlefield tapped: " + await page.eval(`nameOf("x12")`), "To your hand: none yet"]);
  for (const b of (await page.eval("(" + inspect + ")(12)")).bad.filter(x => !x.startsWith("the full opponent"))) fault("places", b);
  await tile(0);
  is("the places are sent in order", await page.eval("window.sent"), [{ pick: [1, 0] }]);

  // The other ordering questions draw their own words and take the order clicked.
  for (const kind of ["TriggerOrderRequest", "ReplacementOrderRequest", "OrderBlockersRequest", "ArrangeLibraryTopRequest"]) {
    const ask = await page.eval(`(() => { ${cardQuestion.toString()}; cardQuestion("search");
      view().prompt = { requestId: 999950, kind: "${kind}", mode: "order", options: [{ i: 0, label: "the first" }, { i: 1, label: "the second" }] };
      try { sel = fresh(999950); render(); } catch (e) { return String(e); }
      return document.querySelector(".prompt .ask").textContent; })()`);
    if (!/order|Arrange/i.test(ask)) fault("ordering question", kind + ": " + ask);
  }

  // A computer player's move being shown: who, the card large, its targets marked, Next, and no answer buttons.
  await page.eval(`(() => { ${cardQuestion.toString()}; cardQuestion("search"); const v = view(); v.prompt = null;
    const them = v.seats[1].seat, mine = v.battlefield.find(p => p.controller === v.you.seat && p.types.includes("Creature"));
    const theirs = v.battlefield.find(p => p.controller === them);
    speed = "step";
    startPlaying([{ seq: 1, seat: them, kind: "spell", items: [{ def: "x2", n: 1, oids: [theirs.oid],
      targets: [{ type: "Permanent", oid: mine.oid, def: mine.def }, { type: "Player", seat: v.you.seat }] }], view: v },
      { seq: 2, seat: them, kind: "attack", items: [{ def: theirs.def, n: 3, oids: [theirs.oid], targets: [{ type: "Player", seat: v.you.seat }] }] }]); })()`);
  await sleep(200);
  const shown = () => page.eval(`({ head: document.querySelector(".movepanel h3")?.textContent || "", big: document.querySelectorAll(".movepanel .card.big").length,
    marked: document.querySelectorAll(".main .movetarget").length, buttons: [...document.querySelectorAll(".prompt .btn")].map(b => b.textContent) })`);
  let move = await shown();
  if (!move.head.includes("casts") || move.big < 2 || move.marked < 2 || move.buttons.join() !== "Next,Skip until my turn") fault("move shown", JSON.stringify(move));
  await page.screenshot(shot("move"));
  for (const b of (await page.eval("(" + inspect + ")(12)")).bad.filter(x => !x.startsWith("the full opponent"))) fault("move shown", b);
  await page.click(`document.querySelector(".prompt .next")`, "Next");
  move = await shown();
  if (!move.head.includes("attacks") || !move.head.includes("×") && !(await page.eval(`document.querySelector(".movepanel").textContent.includes("×3")`))) fault("move shown", "the attack: " + JSON.stringify(move));
  await page.click(`document.querySelector(".prompt .next")`, "Next");
  if ((await shown()).head) fault("move shown", "the last move was not put away");
  await page.eval(`speed = "instant"; render()`);

  // Skip until my turn: on a priority question it sends Pass and nothing else, and stops at a stop reason.
  await page.eval(`(() => { window.sent = []; view().activePlayer = (view().you.seat + 1) % 4;
    view().prompt = { requestId: 999997, kind: "PriorityActionRequest", mode: "priority", nothingToDo: false, quiet: false,
      options: [{ i: 0, action: "PlayLand", oid: view().you.hand[0].oid }, { i: 1, action: "Pass" }] }; sel = fresh(999997); render(); })()`);
  await page.click(`[...document.querySelectorAll(".prompt .btn")].find(b => b.textContent === "Skip until my turn")`, "Skip until my turn");
  await sleep(600);
  const skipped = await page.eval("window.sent");
  if (skipped.length !== 1 || skipped[0].pick.join() !== "1") fault("skip", "expected one Pass, sent " + JSON.stringify(skipped));
  const again = (id, stops) => page.eval(`(() => { window.sent = []; view().prompt = { ...view().prompt, requestId: ${id}, skipStops: ${JSON.stringify(stops)} }; render(); maybeAutoPass(); })()`);
  const wipe = { sid: 701, why: "something on the stack would hit all your creatures" };
  await again(999996, [wipe]);
  await sleep(600);
  const stopped = await page.eval(`({ sent: window.sent.length, on: skipFrom !== null, says: document.querySelector(".prompt").textContent })`);
  if (stopped.sent || stopped.on || !stopped.says.includes("Stopped skipping")) fault("skip", "did not stop at a stop reason: " + JSON.stringify(stopped));
  await again(999995, [wipe]);
  await page.click(`[...document.querySelectorAll(".prompt .btn")].find(b => b.textContent === "Skip until my turn")`, "Skip until my turn");
  await sleep(600);
  const resumed = await page.eval("window.sent");
  if (resumed.length !== 1 || resumed[0].pick.join() !== "1") fault("skip", "the item that stopped it stopped it again: " + JSON.stringify(resumed));
  await again(999994, [wipe, { sid: 702, why: "you or something of yours is targeted" }]);
  await sleep(600);
  if (await page.eval("window.sent.length || skipFrom !== null")) fault("skip", "did not stop at a new item");
  // Every other question stops it (blocks, discards, choices), and so does the start of your next turn.
  const others = await page.eval(`(() => {
    const me = view().you.seat, bad = [];
    const ask = (kind, mode, more) => ({ kind, mode, options: [], min: 1, max: 1, attackers: [], players: [], ...more });
    const questions = [ask("DeclareBlockersRequest", "block"), ask("DiscardRequest", "select"), ask("TargetSelectionRequest", "select"),
      ask("ModeSelectionRequest", "select"), ask("MulliganRequest", "mulligan"), ask("ManaSourcesRequest", "sources")];
    window.sent = [];
    for (const q of questions) {
      skipFrom = view().turn; view().activePlayer = (me + 1) % 4; view().prompt = { ...q, requestId: 999990 };
      maybeAutoPass();
      if (skipFrom !== null) bad.push(q.kind);
    }
    skipFrom = view().turn - 1; view().activePlayer = me;
    view().prompt = { requestId: 999980, kind: "PriorityActionRequest", mode: "priority", options: [{ i: 0, action: "Pass" }] };
    maybeAutoPass();
    if (skipFrom !== null) bad.push("my next turn");
    return bad;
  })()`);
  await sleep(600);
  if (others.length) fault("skip", "did not stop at: " + others.join(", "));

  // Choosing a creature type: your commonest types first with their counts, the search ready, Enter picks the top match.
  await page.eval("(" + typeQuestion + ")()");
  await sleep(200);
  const picker = await page.eval(`({ first: [...document.querySelectorAll(".prompt .likely .btn")].map(b => b.textContent), focus: document.activeElement.className, all: !!document.querySelector(".prompt .words"), ask: document.querySelector(".prompt .ask").textContent })`);
  // The 1,000 Soldier tokens of the step above are still on your board: they lead, and your deck's Dragons follow.
  if (!picker.first[0]?.startsWith("Soldier") || !picker.first[1]?.startsWith("Dragon14 in your deck") || picker.first.length > 6 || picker.focus !== "search" || picker.all || !picker.ask.startsWith("Patchwork Banner: choose")) fault("type picker", JSON.stringify(picker));
  await page.screenshot(shot("types"));
  for (const b of (await page.eval("(" + inspect + ")(12)")).bad.filter(x => !x.startsWith("the full opponent"))) fault("type picker", b);
  const typed = await page.eval(`(() => { const s = document.querySelector(".prompt .search"); s.value = "gob"; s.dispatchEvent(new Event("input"));
    s.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); return { sent: window.sent, found: [...document.querySelectorAll(".prompt .words .btn")].map(b => b.textContent) }; })()`);
  if (typed.sent.length !== 1 || typed.sent[0].pick.join() !== "3" || !typed.found[0].startsWith("Goblin")) fault("type picker", "typing gob and Enter: " + JSON.stringify(typed));

  // A token with colours and no cost: nothing in the cost corner, the colours in words.
  await page.eval("(" + dragonSpirit + ")()");
  await sleep(200);
  const corner = await page.eval(`(() => { const c = document.querySelector('.mine .card[data-oid="30000"]'); return c && { cost: !!c.querySelector(".cost"), words: c.querySelector(".colorwords")?.textContent }; })()`);
  if (!withArt && (!corner || corner.cost || corner.words !== "Red Green")) fault("no cost", JSON.stringify(corner));
  await page.screenshot(shot("token"));

  // Lands: coloured by what they make, with the symbols large in the art and never a cost.
  await page.eval("(" + landLook + ")()");
  await sleep(200);
  const looks = await page.eval(`[".mine .card", ".hand .card"].map(q => [...document.querySelectorAll(q)].filter(c => /^3[12]/.test(c.dataset.oid)).map(c =>
    ["cG", "cR", "cM", "cL", "c2"].filter(k => c.classList.contains(k)).join("") + ":" + c.querySelectorAll(".landmana .mana").length + (c.querySelector(".cost") ? "$" : "")).sort().join(" "))`);
  if (!withArt && looks.some(l => l !== "c2:2 cG:1 cL:0 cL:1 cM:5 cR:1")) fault("land look", looks.join(" | "));
  await page.screenshot(shot("lands"));

  // The engine's "P0" to "P3" are seats: shown as "you" and the deck names, in what is shown only.
  const named = await page.eval(`(() => { const state = { game: S.game, view: { you: { seat: 0 }, stack: [{ description: "P0 cast Boots. P1 gained life, P0's too.", def: "P1" }] } };
    nameSeats(state); const s = state.view.stack[0]; return { words: s.description, def: s.def, one: DECK_TITLES[S.game.seatDecks[1]] }; })()`);
  if (named.words !== "You cast Boots. " + named.one + " gained life, your too." || named.def !== "P1") fault("seat names", JSON.stringify(named));

  // A price that changed: shown with the printed cost while paying and when the cast is refused.
  const price = await page.eval(`(() => { view().cards.x0.cost = "{14}{G}"; view().you.hand[0].def = "x0";
    const r = "Can't cast " + view().cards.x0.name + ": it costs {8}{G}, your pool is empty.";
    return refusalText(r) + priceNote(r) + " | " + priced("x0", "{8}{G}"); })()`);
  if (!price.includes("Printed cost: {14}{G}. Price now: {8}{G}.") || !price.endsWith("{8}{G} (printed {14}{G})")) fault("price", price);
  }
} catch (e) {
  fault("check", e.message);
} finally {
  if (browser) await browser.close();
  app.kill();
}
writeFileSync(join(OUT, "screen.md"), "# Screen check\n\n" + (faults.length ? faults.map(f => "- " + f).join("\n") : "No fault.") + "\n");
console.log("RESULT " + faults.length + " fault(s)");
process.exit(faults.length ? 1 : 0);
