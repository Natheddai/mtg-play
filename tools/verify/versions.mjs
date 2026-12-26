// The verify run's second half: a new version opened over an old one, and the program after its window closed.
//   node tools/verify/versions.mjs --app <new program> --old <old program>[,<old program>...] [--out out/versions]
// Each old program is a published 0.5.0, 0.6.0, ... (the real ones, built from their own commits). On Windows the new
// program is started as a double-click starts it and its message box is read and pressed; elsewhere there is no box,
// so --replace stands in for "Yes". Exit 0: no fault. Exit 1: faults, listed in <out>/report.md.
import { spawn, execFileSync } from "node:child_process";
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { launch, sleep } from "./browser.mjs";

const arg = (name, fallback) => { const i = process.argv.indexOf("--" + name); return i < 0 ? fallback : process.argv[i + 1]; };
const APP = resolve(arg("app"));
const OLD = arg("old").split(",").map(p => resolve(p));
const OUT = resolve(arg("out", "out/versions"));
const PORT = Number(arg("port", "5198"));
const URL_ = "http://127.0.0.1:" + PORT;
const WINDOWS = process.platform === "win32";
mkdirSync(OUT, { recursive: true });

const faults = [], notes = [];
const fault = (where, detail) => { faults.push(where + ": " + detail); console.log("FAULT [" + where + "] " + detail); };
const note = text => { notes.push(text); console.log(text); };

function start(app, extra) {
  const dll = app.endsWith(".dll");
  const proc = spawn(dll ? "dotnet" : app, [...(dll ? [app] : []), ...extra], { stdio: ["ignore", "pipe", "pipe"], cwd: dirname(app) });
  proc.text = "";
  proc.stdout.on("data", d => proc.text += d);
  proc.stderr.on("data", d => proc.text += d);
  proc.done = new Promise(ok => proc.on("exit", code => ok(code)));
  return proc;
}
const within = (promise, ms) => Promise.race([promise, sleep(ms).then(() => "still running")]);
async function state() {
  try { return await (await fetch(URL_ + "/api/state", { cache: "no-store", signal: AbortSignal.timeout(3000) })).json(); }
  catch { return null; }
}
async function until(test, seconds) {
  for (let i = 0; i < seconds * 10; i++) { const s = await state(); if (test(s)) return s ?? true; await sleep(100); }
  return null;
}
const post = (path, body) => fetch(URL_ + path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body || {}) });

// ------------------------------------------------------------------ Windows: the double-click start and its box
const ps = command => execFileSync("powershell", ["-NoProfile", "-Command", command], { encoding: "utf8" }).trim();
const BOX = `
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class Box {
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern uint GetDlgItemText(IntPtr box, int id, StringBuilder text, int max);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint msg, IntPtr w, IntPtr l);
  public static string Text(IntPtr box) { var s = new StringBuilder(2000); GetDlgItemText(box, 65535, s, 2000); return s.ToString(); }
}
"@
$box = [Box]::FindWindow("#32770", "MTG play")
`;
const boxText = () => ps(BOX + `if ($box -ne [IntPtr]::Zero) { [Box]::Text($box) }`);
const press = id => ps(BOX + `[void][Box]::PostMessage($box, 0x111, [IntPtr]${id}, [IntPtr]::Zero)`);   // WM_COMMAND: 6 Yes, 7 No
/** Starts the program the way a double-click does (no streams), returns its process id. */
const doubleClick = () => Number(ps(`(Start-Process -FilePath '${APP}' -ArgumentList '--port','${PORT}','--no-browser' -PassThru).Id`));
const alive = pid => { try { process.kill(pid, 0); return true; } catch { return false; } };
async function waitBox() {
  for (let i = 0; i < 60; i++) { const t = boxText(); if (t) return t; await sleep(500); }
  return "";
}

async function over(oldApp, inGame) {
  const where = "over " + dirname(oldApp).split(/[\\/]/).pop() + (inGame ? ", game in progress" : ", no game");
  const old = start(oldApp, ["--no-browser", "--port", String(PORT)]);
  let pid = 0;
  try {
    const first = await until(s => s, 60);
    if (!first) return fault(where, "the old version did not start: " + old.text);
    const was = first.play;
    if (inGame) await post("/api/new", { deck: "frodo", seed: 0 });
    let mine;
    if (WINDOWS) {
      pid = doubleClick();
      const said = await waitBox();
      note(where + ": the box says " + JSON.stringify(said));
      if (!said.includes("version " + was + " is still running")) return fault(where, "no question naming the old version: " + JSON.stringify(said));
      if (said.includes("that game is lost") !== inGame) fault(where, "the warning about a game in progress is " + (inGame ? "missing" : "shown with no game"));
      press(7);   // No: nothing changes
      for (let i = 0; i < 50 && alive(pid); i++) await sleep(200);
      if (alive(pid)) fault(where, "after No the new program is still running");
      if ((await state())?.play !== was) return fault(where, "after No version " + was + " no longer answers");
      pid = doubleClick();
      if (!(await waitBox())) return fault(where, "no question the second time");
      press(6);   // Yes
    } else {
      mine = start(APP, ["--no-browser", "--port", String(PORT), "--replace"]);
    }
    const now = await until(s => s && s.play !== was, 60);
    if (!now) return fault(where, "version " + was + " was not replaced" + (mine ? ": " + mine.text : ""));
    if (now.game !== null) fault(where, "the new version started with a game");
    note(where + ": " + was + " was closed and " + now.play + " answers");
    if ((await within(old.done, 20000)) === "still running") fault(where, "the old program did not exit");
    await post("/api/quit");
    if (!(await until(s => !s, 30))) fault(where, "the new version did not stop after Quit");
  } finally {
    if (old.exitCode === null) old.kill();
    if (pid && alive(pid)) process.kill(pid);
  }
}

/** A real tab discard (the browser's own discards page), else the tab's process crashed: either way the page goes
 *  without a goodbye. Says which it was. */
async function unload(browser, page) {
  const walk = "const all=[]; const walk=r=>{for(const e of r.querySelectorAll('*')){all.push(e); if(e.shadowRoot)walk(e.shadowRoot)}}; walk(document);";
  let why = "";
  try {
    const tool = await browser.page("chrome://chrome-urls", () => {});
    await sleep(2000);
    await tool.eval(`(()=>{${walk} const b=all.find(e=>/BUTTON$/.test(e.tagName)&&/enable/i.test(e.textContent)); if(b) b.click(); })()`);
    await sleep(1000);
    await tool.goto("chrome://discards");
    await sleep(3000);
    // A row's cells may hold their text in shadow trees, so a row is read and searched through them.
    const clicked = await tool.eval(`(()=>{${walk} const within=e=>[e,...[...e.querySelectorAll("*"),...(e.shadowRoot?e.shadowRoot.querySelectorAll("*"):[])].flatMap(c=>c.shadowRoot?[c,...c.shadowRoot.querySelectorAll("*")]:[c])];
      const row=all.find(e=>e.tagName==="TR"&&within(e).some(c=>c.textContent.includes("127.0.0.1:${PORT}")));
      const link=row&&within(row).find(c=>c.children.length===0&&/Urgent Discard/.test(c.textContent)); if(link) link.click(); return !!link; })()`);
    if (clicked) {
      await sleep(3000);
      const gone = await within(page.eval("1").catch(() => "gone"), 5000);
      if (gone !== 1) return "the tab was really discarded by the browser";
      why = "Urgent Discard left the tab as it was";
    } else why = "the discards page had no row to discard";
  } catch (e) { why = String(e.message).split("\n")[0]; }
  page.send("Page.crash").catch(() => {});
  return "a real discard could not be done (" + why + "), so the tab's process was crashed";
}

async function closedWindow() {
  const where = "closed window";
  const app = start(APP, ["--no-browser", "--port", String(PORT), "--stop-after", "10"]);
  let browser = null;
  try {
    if (!(await until(s => s, 60))) return fault(where, "the program did not start: " + app.text);
    await post("/api/new", { deck: "frodo", seed: 0 });
    browser = await launch({ headed: true });
    const page = await browser.page(URL_, (kind, detail) => fault(where, kind + ": " + detail));
    await sleep(15000);
    if (!(await state())) return fault(where, "stopped with the window open");
    await page.reload();
    await sleep(15000);
    const s = await state();
    if (!s || !s.game || s.game.end) return fault(where, "a reload lost the game");
    // 0.10.0: the browser unloads the hidden tab, as it does to save memory; the game must outlive the short limit.
    const how = await unload(browser, page);
    await sleep(25000);
    const after = await state();
    if (!after || !after.game || after.game.end) return fault(where, "the game was lost when the tab was unloaded (" + how + ")");
    note(where + ": " + how + "; 25 s later (limit 10 s) the program and its game were still there");
    // The player comes back, then closes the window as with its close button.
    const back = await browser.page(URL_, (kind, detail) => fault(where, kind + ": " + detail));
    await sleep(3000);
    await back.send("Page.close");
    const code = await within(app.done, 40000);
    if (code !== 0) fault(where, "the program did not stop after its window closed: " + code);
    else note(where + ": the program stopped by itself after the window was closed; open and reloaded it kept running");
  } finally {
    if (browser) await browser.close();
    if (app.exitCode === null) app.kill();
  }
}

try {
  for (const [i, old] of OLD.entries()) await over(old, i === 0 || i === OLD.length - 1);
  await closedWindow();
} catch (e) {
  fault("the run itself failed", e.stack || e.message);
}
if (!WINDOWS) note("not on Windows: the message box is not checked");
writeFileSync(resolve(OUT, "report.md"), ["# Versions and window", "", faults.length + " fault(s)", ...faults.map(f => "- " + f), "", ...notes.map(n => "- " + n), ""].join("\n"));
process.exit(faults.length ? 1 : 0);
