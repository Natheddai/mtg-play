// "Stop" during a resolve, pressed as a person presses it: the mouse held down about 100 ms, and Enter. The address
// is a running game with a long run on top of the stack (the test "resolve all: Stop takes the first press").
// Exit 0: every press stopped the run. Exit 1: says which did not.
import { launch, sleep } from "./browser.mjs";

const url = process.argv[2];
const browser = await launch({ width: 1920, height: 1080 });
const faults = [];
try {
  const page = await browser.page(url, (kind, detail) => faults.push(kind + ": " + detail));
  const has = s => page.eval(`!!document.querySelector(${JSON.stringify(s)})`);
  const until = async (what, ms) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(20)) if (await page.eval(what)) return true; return false; };
  await until(`!!document.querySelector(".resolveall, .runopen")`, 30000);
  for (const press of ["mouse 1", "mouse 2", "mouse 3", "mouse 4", "mouse 5", "Enter"]) {
    if (!await has(".resolveall")) await page.click(`document.querySelector(".runopen")`, "Resolve…");
    // Not page.click: it waits for the requests to end, which is the whole run.
    const middle = s => page.eval(`(() => { const r = document.querySelector(${JSON.stringify(s)}).getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
    const go = await middle(".resolveall");
    await page.mouse(go.x, go.y);
    if (!await until(`!!document.querySelector(".resolvestop")`, 5000)) { faults.push(press + ": no Stop button"); break; }
    await sleep(300);
    if (press === "Enter") {
      if (!await page.eval(`document.activeElement.classList.contains("resolvestop")`)) faults.push("Enter: Stop does not have the keyboard focus");
      await page.key("Enter", "Enter", 13, "\r");
    } else {
      const at = await middle(".resolvestop");
      const mouse = type => page.send("Input.dispatchMouseEvent", { type, ...at, button: "left", clickCount: 1 });
      await mouse("mouseMoved");
      await mouse("mousePressed");
      await sleep(100);
      await mouse("mouseReleased");
    }
    const stopped = await until(`!S.resolving && !!S.stopped && S.stopped.why === "stop"`, 2000);
    const at = await page.eval(`JSON.stringify(S.stopped || S.resolving)`);
    console.log(press + ": " + (stopped ? "stopped " : "NOT stopped ") + at);
    if (!stopped) { faults.push(press + ": the press did not stop the run"); break; }
    await page.settle(100);
  }
} finally { await browser.close(); }
for (const f of faults) console.log("FAIL " + f);
process.exit(faults.length ? 1 : 0);
