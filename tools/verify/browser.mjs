// A browser driven the way a person drives it: real mouse and key events at screen positions, over the DevTools
// protocol. No packages (P7): Node's own fetch and WebSocket, and the Edge or Chrome already on the machine.
import { spawn } from "node:child_process";
import { closeSync, existsSync, mkdirSync, mkdtempSync, openSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

export const sleep = ms => new Promise(r => setTimeout(r, ms));

export function findBrowser() {
  const pf = [process.env["ProgramFiles(x86)"], process.env.ProgramFiles].filter(Boolean);
  const all = [process.env.VERIFY_BROWSER,
    ...pf.map(d => join(d, "Microsoft", "Edge", "Application", "msedge.exe")),
    "/opt/pw-browsers/chromium", "/usr/bin/microsoft-edge", "/usr/bin/google-chrome", "/usr/bin/chromium"];
  const found = all.find(p => p && existsSync(p));
  if (!found) throw new Error("no Edge or Chrome found; set VERIFY_BROWSER");
  return found;
}

/** A two-file extension whose only use is chrome.tabs.discard: the unload a browser does to save memory. */
function discarder(profile) {
  const dir = join(profile, "discarder");
  mkdirSync(dir);
  writeFileSync(join(dir, "manifest.json"), JSON.stringify({ manifest_version: 3, name: "verify discard", version: "1", permissions: ["tabs"], background: { service_worker: "worker.js" } }));
  writeFileSync(join(dir, "worker.js"), "");
  writeFileSync(join(dir, "page.html"), "<!doctype html><title>discard</title>");
  return dir;
}

export async function launch({ headed = false, width = 1280, height = 800, canDiscard = false } = {}) {
  const profile = mkdtempSync(join(tmpdir(), "verify-"));
  const args = ["--remote-debugging-port=0", "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check",
    "--disable-features=msEdgeFirstRunExperience,DisableLoadExtensionCommandLineSwitch", "--window-size=" + width + "," + height, "about:blank"];
  if (canDiscard) args.unshift("--load-extension=" + discarder(profile));
  if (!headed) args.unshift("--headless=new");
  if (process.platform === "linux") args.unshift("--no-sandbox");
  const exe = findBrowser();
  // Its messages go to a file, not a pipe: nothing here has to keep reading them.
  const log = join(profile, "browser-stderr.txt"), fd = openSync(log, "w");
  const proc = spawn(exe, args, { stdio: ["ignore", "ignore", fd] });
  closeSync(fd);
  let ended = null;
  proc.on("exit", (code, signal) => ended = signal || "exit code " + code);
  proc.on("error", e => ended = e.message);
  // The browser writes the file when its debugging port is open; a busy CI machine has taken more than 30 s.
  const portFile = join(profile, "DevToolsActivePort");
  const read = () => existsSync(portFile) ? readFileSync(portFile, "utf8").trim().split("\n") : [];
  for (let i = 0; i < 900 && read().length < 2 && !ended; i++) await sleep(100);
  const [port, path] = read();
  if (!path) {
    proc.kill();
    throw new Error(exe + " opened no debugging port: " + (ended || "still running after 90 s") + "; it said:\n" + readFileSync(log, "utf8").slice(-4000));
  }
  const ws = new WebSocket("ws://127.0.0.1:" + port + path);
  await new Promise((ok, bad) => { ws.onopen = ok; ws.onerror = bad; });
  const waiting = new Map(), pages = new Map();
  let next = 1;
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.id !== undefined) {
      const w = waiting.get(m.id); waiting.delete(m.id);
      if (w) m.error ? w.bad(new Error(w.method + ": " + m.error.message)) : w.ok(m.result);
    } else if (m.sessionId && pages.has(m.sessionId)) pages.get(m.sessionId).event(m.method, m.params);
  };
  const send = (method, params, sessionId) => new Promise((ok, bad) => {
    const id = next++;
    waiting.set(id, { ok, bad, method });
    ws.send(JSON.stringify({ id, method, params: params || {}, sessionId }));
  });
  // The worker names the extension's address; the browser stops an idle worker after half a minute, so ask at once.
  let extension = "";
  for (let i = 0; canDiscard && i < 100 && !extension; i++) {
    const w = (await send("Target.getTargets", { filter: [{}] })).targetInfos.find(t => t.type === "service_worker" && /^chrome-extension:.*\/worker\.js$/.test(t.url));
    if (w) extension = w.url.slice(0, -"worker.js".length); else await sleep(100);
  }
  return {
    async page(url, faults) {
      const { targetId } = await send("Target.createTarget", { url: "about:blank" });
      const { sessionId } = await send("Target.attachToTarget", { targetId, flatten: true });
      const p = new Page((m, a) => send(m, a, sessionId), faults);
      pages.set(sessionId, p);
      for (const d of ["Page", "Runtime", "Network", "Log"]) await p.send(d + ".enable");
      await p.send("Emulation.setDeviceMetricsOverride", { width, height, deviceScaleFactor: 1, mobile: false });
      await p.goto(url);
      return p;
    },
    /** Really discards the tab showing `url` (launch with canDiscard). Throws when the browser will not. */
    async discard(url) {
      if (!extension) throw new Error("the discard extension did not load");
      const { targetId } = await send("Target.createTarget", { url: extension + "page.html" });
      const { sessionId } = await send("Target.attachToTarget", { targetId, flatten: true });
      await sleep(1000);
      const r = await send("Runtime.evaluate", { returnByValue: true, awaitPromise: true, expression: `(async () => {
        const tab = (await chrome.tabs.query({})).find(t => (t.url || "").startsWith(${JSON.stringify(url)}));
        if (!tab) return "no tab shows " + ${JSON.stringify(url)};
        await chrome.tabs.create({ url: "about:blank", active: true, windowId: tab.windowId });   // only a hidden tab can be discarded
        await new Promise(ok => setTimeout(ok, 2000));
        const gone = await chrome.tabs.discard(tab.id);
        return gone && gone.discarded ? "" : "chrome.tabs.discard left the tab as it was";
      })()` }, sessionId);
      if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text);
      if (r.result.value) throw new Error(r.result.value);
    },
    async close() { try { await send("Browser.close"); } catch { /* already gone */ } proc.kill(); },
  };
}

/** The longest a player waited on a click that had the computer players play, over every page (ms). */
export const waits = { longest: 0 };

class Page {
  constructor(send, faults) {
    this.send = send;
    this.faults = faults;          // (kind, detail) => void
    this.pending = new Map();      // requests in flight: id -> method and path
    this.started = new Map();      // request id -> when an answer or a new game was asked for
    this.loaders = new Map();      // request id -> the document that asked
    this.dialogs = [];             // text of every alert/confirm, newest last
    this.acceptDialogs = true;
  }

  event(method, p) {
    if (method === "Runtime.exceptionThrown")
      this.faults("page script error", p.exceptionDetails.exception?.description || p.exceptionDetails.text);
    else if (method === "Runtime.consoleAPICalled" && p.type === "error")
      this.faults("console error", p.args.map(a => a.value ?? a.description).join(" "));
    // The presence stream is open for as long as the page is; it is not something to wait for.
    else if (method === "Network.requestWillBeSent") {
      if (!p.request.url.includes("/api/presence")) {
        this.pending.set(p.requestId, p.request.method + " " + new URL(p.request.url).pathname);
        this.loaders.set(p.requestId, p.loaderId);
      }
      if (/\/api\/(answer|new)$/.test(p.request.url)) this.started.set(p.requestId, p.timestamp);
    } else if (method === "Network.loadingFinished" || method === "Network.loadingFailed") {
      this.pending.delete(p.requestId);
      if (this.started.has(p.requestId)) { waits.longest = Math.max(waits.longest, Math.round(1000 * (p.timestamp - this.started.get(p.requestId)))); this.started.delete(p.requestId); }
    }
    // A page that is navigated away from says nothing more about its requests, not even that they failed.
    else if (method === "Page.frameNavigated" && !p.frame.parentId) {
      for (const id of [...this.pending.keys()])
        if (this.loaders.get(id) !== p.frame.loaderId) { this.pending.delete(id); this.started.delete(id); }
    }
    else if (method === "Network.responseReceived" && p.response.status >= 400 && !p.response.url.endsWith("favicon.ico"))
      this.faults("server error", p.response.status + " " + new URL(p.response.url).pathname);
    else if (method === "Page.javascriptDialogOpening") {
      this.dialogs.push(p.message);
      this.send("Page.handleJavaScriptDialog", { accept: this.acceptDialogs }).catch(() => {});
    }
  }

  async goto(url) { await this.send("Page.navigate", { url }); await this.settle(300); }
  async reload() { await this.send("Page.reload"); await sleep(200); await this.settle(200); }

  async eval(expression) {
    const r = await this.send("Runtime.evaluate", { expression, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error("driver script: " + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result.value;
  }

  /** Waits until no request has been in flight for `quiet` ms. */
  async settle(quiet = 40, timeout = 30000) {
    const end = Date.now() + timeout;
    let calm = Date.now();
    while (Date.now() < end) {
      await sleep(10);
      if (this.pending.size) calm = Date.now();
      else if (Date.now() - calm >= quiet) return true;
    }
    this.faults("no answer", "still running after " + timeout / 1000 + " s: " + ([...this.pending.values()].join(", ") || "requests kept starting"));
    this.pending.clear();
    return false;
  }

  async mouse(x, y, count = 1) {
    await this.send("Input.dispatchMouseEvent", { type: "mouseMoved", x, y });
    await this.send("Input.dispatchMouseEvent", { type: "mousePressed", x, y, button: "left", clickCount: count });
    await this.send("Input.dispatchMouseEvent", { type: "mouseReleased", x, y, button: "left", clickCount: count });
  }

  async key(key, code, keyCode, text) {
    await this.send("Input.dispatchKeyEvent", { type: text ? "keyDown" : "rawKeyDown", key, code, windowsVirtualKeyCode: keyCode, text });
    await this.send("Input.dispatchKeyEvent", { type: "keyUp", key, code, windowsVirtualKeyCode: keyCode });
  }

  async type(text) { await this.send("Input.insertText", { text }); }

  /**
   * Clicks the element the script `find` returns, where a person could: at a point of it that is on screen and not
   * under something else, scrolling only what a person can scroll. Returns false (and records why) when there is none.
   */
  async click(find, what, { twice = false, quiet = false, wait = 600000, excused = null, uncovered = false } = {}) {
    // A pop-up the game brings up by itself can cover any button at any moment (the resolve pop-up, after a pass).
    // `uncover` closes such a pop-up as a person would, and the click is tried once more; any other cover is a fault.
    const fail = async (kind, detail) => {
      if (quiet || (excused && await excused())) return false;
      if (!uncovered && this.uncover && await this.uncover())
        return this.click(find, what, { twice, quiet, wait, excused, uncovered: true });
      this.faults(kind, detail);
      return false;
    };
    // Measure, point, look again: hovering can move a card (the hand lifts it), and the page redraws itself.
    let at, under = "";
    for (let tries = 0; ; tries++) {
      at = await this.eval(`(() => {
      const e = (${find});
      if (!e) return { gone: true };
      const sees = () => {
        const r = e.getBoundingClientRect();
        for (const fy of [0.5, 0.2, 0.8]) for (const fx of [0.5, 0.12, 0.88, 0.3, 0.7]) {
          const x = r.left + r.width * fx, y = r.top + r.height * fy;
          const hit = document.elementFromPoint(x, y);
          if (hit && (hit === e || e.contains(hit))) return { x, y };
        }
        return null;
      };
      let p = sees();
      if (p) return p;
      const hidden = [];
      for (let a = e.parentElement; a && a !== document.body; a = a.parentElement)
        if (/hidden|clip/.test(getComputedStyle(a).overflow)) hidden.push([a, a.scrollLeft, a.scrollTop]);
      e.scrollIntoView({ block: "center", inline: "nearest" });   // above the bar that stays at the bottom
      for (const [a, l, t] of hidden) { a.scrollLeft = l; a.scrollTop = t; }
      p = sees();
      if (p) return p;
      const r = e.getBoundingClientRect();
      const over = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
      return { blocked: (over ? "under " + over.tagName.toLowerCase() + "." + over.className : "off the screen")
        + " at " + Math.round(r.left) + "," + Math.round(r.top) + " size " + Math.round(r.width) + "x" + Math.round(r.height) };
    })()`);
      if (at.gone) return false;
      if (at.blocked) return fail("cannot be clicked", what + ": " + at.blocked);
      await this.send("Input.dispatchMouseEvent", { type: "mouseMoved", x: at.x, y: at.y });
      await sleep(20);
      under = await this.eval(`(() => { const e = (${find}); const h = document.elementFromPoint(${at.x}, ${at.y});
        if (!!e && !!h && (h === e || e.contains(h))) return "";
        const box = x => { const r = x.getBoundingClientRect(); return Math.round(r.left) + "," + Math.round(r.top) + " size " + Math.round(r.width) + "x" + Math.round(r.height); };
        const card = h && h.closest(".card");
        return (h ? h.tagName.toLowerCase() + "." + h.className : "nothing") + (card ? " of " + card.getAttribute("aria-label") + " at " + box(card) : h ? " at " + box(h) : "")
          + (e ? "; wanted at " + box(e) : "; wanted gone"); })()`);
      if (!under) break;
      if (tries === 3) return fail("moves away from the pointer", what + " (then under it: " + under + ")");
      await sleep(60);
    }
    await this.mouse(at.x, at.y);
    if (twice) await this.mouse(at.x, at.y, 2);
    await this.settle(40, wait);
    return true;
  }

  async screenshot(file) {
    const r = await this.send("Page.captureScreenshot", { format: "png" });
    writeFileSync(file, Buffer.from(r.data, "base64"));
  }
}
