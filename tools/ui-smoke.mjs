/*
 * UI 冒烟测试（真实浏览器 · Chrome DevTools Protocol）
 * 覆盖：物品目录渲染 → 分类/搜索 → 选中物品 → 提交预定申请 → 我的申请追踪
 *      → 管理端登录 → 审批通过 → 假人(Bot)执行 → 完成核销
 * 用法: node tools/ui-smoke.mjs <截图输出目录>
 */
import { spawn } from "node:child_process";
import fs from "node:fs/promises";
import os from "node:os";
import path from "node:path";

const BASE = process.env.SMOKE_BASE || "http://127.0.0.1:8787";
const EDGE =
  process.env.SMOKE_EDGE ||
  "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe";
const CDP_PORT = Number(process.env.SMOKE_CDP_PORT || 9333);
const SHOTS = path.resolve(process.argv[2] || "artifacts/shots");
const GAME_ID = "UI_Smoke_" + new Date().toISOString().replace(/\D/g, "").slice(8, 14);

const results = [];
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

function record(name, ok, detail = "") {
  results.push({ name, ok, detail });
  console.log(`  ${ok ? "✓" : "✗"} ${name}${detail ? ` · ${detail}` : ""}`);
  return ok;
}

class Cdp {
  constructor(ws) {
    this.ws = ws;
    this.seq = 0;
    this.pending = new Map();
    ws.addEventListener("message", (ev) => {
      const msg = JSON.parse(typeof ev.data === "string" ? ev.data : ev.data.toString());
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        msg.error ? reject(new Error(JSON.stringify(msg.error))) : resolve(msg.result);
      }
    });
    ws.addEventListener("close", () => {
      for (const { reject } of this.pending.values()) reject(new Error("CDP 连接已关闭"));
      this.pending.clear();
    });
  }
  send(method, params = {}) {
    const id = ++this.seq;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
}

async function waitForHttp(url, timeoutMs = 20000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(url);
      if (res.ok) return await res.json();
    } catch {
      /* not up yet */
    }
    await sleep(200);
  }
  throw new Error(`等待 ${url} 超时`);
}

async function main() {
  await fs.mkdir(SHOTS, { recursive: true });
  const userDataDir = await fs.mkdtemp(path.join(os.tmpdir(), "ui-smoke-"));
  const browser = spawn(
    EDGE,
    [
      "--headless=new",
      "--disable-gpu",
      "--no-first-run",
      "--no-default-browser-check",
      "--disable-extensions",
      "--hide-scrollbars",
      `--remote-debugging-port=${CDP_PORT}`,
      `--user-data-dir=${userDataDir}`,
      "--window-size=1440,2400",
      "about:blank",
    ],
    { stdio: "ignore" }
  );

  let cdp;
  try {
    const version = await waitForHttp(`http://127.0.0.1:${CDP_PORT}/json/version`);
    console.log(`浏览器: ${version["Browser"]}`);
    const targets = await waitForHttp(`http://127.0.0.1:${CDP_PORT}/json/list`);
    const page = targets.find((t) => t.type === "page");
    if (!page) throw new Error("未找到可用的页面 target");

    const ws = new WebSocket(page.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => {
      ws.addEventListener("open", resolve, { once: true });
      ws.addEventListener("error", reject, { once: true });
    });
    cdp = new Cdp(ws);
    await cdp.send("Page.enable");
    await cdp.send("Runtime.enable");

    const evaluate = async (expression) => {
      const r = await cdp.send("Runtime.evaluate", {
        expression,
        returnByValue: true,
        awaitPromise: true,
        userGesture: true,
      });
      if (r.exceptionDetails) {
        const desc =
          r.exceptionDetails.exception?.description ||
          r.exceptionDetails.text ||
          JSON.stringify(r.exceptionDetails);
        throw new Error(`页面脚本异常: ${desc}`);
      }
      return r.result.value;
    };

    const waitUntil = async (expression, label, timeoutMs = 30000) => {
      const deadline = Date.now() + timeoutMs;
      let last;
      while (Date.now() < deadline) {
        try {
          last = await evaluate(expression);
          if (last) return last;
        } catch (err) {
          last = err.message;
        }
        await sleep(250);
      }
      throw new Error(`等待「${label}」超时，最后一次结果: ${JSON.stringify(last)}`);
    };

    const shot = async (name) => {
      const { data } = await cdp.send("Page.captureScreenshot", {
        format: "png",
        captureBeyondViewport: true,
      });
      const target = path.join(SHOTS, name);
      await fs.writeFile(target, Buffer.from(data, "base64"));
      console.log(`    · 截图 ${target}`);
    };

    const goto = async (url, readyExpr, label) => {
      await cdp.send("Page.navigate", { url });
      await waitUntil(`document.readyState === "complete"`, `${label} 文档加载`, 30000);
      await waitUntil(readyExpr, label, 30000);
    };

    console.log(`\n=== 申请人端 UI (${BASE}/) ===`);
    await goto(
      `${BASE}/`,
      `document.querySelectorAll(".item-card").length > 0`,
      "物品目录渲染"
    );

    const catalog = await evaluate(`(() => ({
      cards: document.querySelectorAll(".item-card").length,
      chips: document.querySelectorAll("#categoryChips .chip").length,
      heroTotal: document.getElementById("heroItemCount")?.textContent?.trim() || "",
      summary: document.getElementById("catalogSummary")?.textContent?.trim() || ""
    }))()`);
    record(
      "1.1 物品目录渲染首屏 30 张卡片",
      catalog.cards === 30,
      `卡片=${catalog.cards} 分类chip=${catalog.chips} 顶部统计=${catalog.heroTotal} 汇总=${catalog.summary}`
    );

    await evaluate(`(() => {
      document.getElementById("itemGrid")?.scrollIntoView({ block: "center" });
      return true;
    })()`);
    const iconsLoaded = await waitUntil(
      `document.querySelectorAll(".item-glyph.has-icon").length`,
      "物品图标 PNG 解码完成",
      20000
    ).catch(() => 0);
    record("1.2 物品图标真实加载（PNG 解码成功）", iconsLoaded > 0, `已加载=${iconsLoaded}`);

    const paging = await evaluate(`(() => {
      const before = document.querySelectorAll(".item-card").length;
      const btn = document.getElementById("loadMoreBtn");
      const label = btn?.textContent?.trim() || "";
      btn.click();
      return { before, label };
    })()`);
    await sleep(600);
    const afterMore = await evaluate(`document.querySelectorAll(".item-card").length`);
    record(
      "1.3 「显示更多物品」分页生效",
      afterMore > paging.before,
      `按钮「${paging.label}」 ${paging.before} → ${afterMore} 张`
    );

    const filtered = await evaluate(`(() => {
      const before = document.querySelectorAll(".item-card").length;
      const chip = Array.from(document.querySelectorAll("#categoryChips .chip"))
        .find(el => el.getAttribute("aria-pressed") !== "true" && el.textContent.trim() !== "全部");
      if (!chip) return { before, after: -1, category: "" };
      const category = chip.textContent.trim();
      chip.click();
      return { before, category };
    })()`);
    await sleep(700);
    const chipResult = await evaluate(`(() => ({
      count: document.querySelectorAll(".item-card").length,
      tags: [...new Set(Array.from(document.querySelectorAll(".item-card .category-tag")).map(t => t.textContent.trim()))],
      active: document.querySelector("#categoryChips .chip.active, #categoryChips .chip[aria-pressed='true']")?.textContent?.trim() || ""
    }))()`);
    record(
      "1.4 分类筛选生效",
      chipResult.count > 0 &&
        chipResult.count < filtered.before &&
        chipResult.tags.length === 1 &&
        chipResult.tags[0] === filtered.category,
      `分类「${filtered.category}」 全部=${filtered.before} → ${chipResult.count} 张，卡片分类=${chipResult.tags.join(",")}`
    );

    // 选一个仓库里真有库存的物品：钻石
    await evaluate(`(() => {
      const chip = Array.from(document.querySelectorAll("#categoryChips .chip")).find(el => el.textContent.trim() === "全部");
      if (chip) chip.click();
      const input = document.getElementById("itemSearch");
      input.value = "diamond";
      input.dispatchEvent(new Event("input", { bubbles: true }));
      return true;
    })()`);
    await sleep(900);
    const searchHits = await evaluate(`(() => Array.from(document.querySelectorAll(".item-card")).map(c => c.innerText))()`);
    record(
      "1.5 关键词搜索命中",
      searchHits.some((t) => /minecraft:diamond\b/i.test(t)),
      `命中 ${searchHits.length} 张可见卡片`
    );

    const selected = await evaluate(`(() => {
      const cards = Array.from(document.querySelectorAll(".item-card"));
      const target = cards.find(c => c.innerText.includes("minecraft:diamond") && !c.innerText.includes("diamond_")) || cards[0];
      target.click();
      return { picked: target.innerText.split("\\n").slice(0, 3).join(" | "), id: target.dataset.itemId };
    })()`);
    await sleep(600);
    const selectedPanel = await evaluate(
      `(() => { const el = document.getElementById("selectedItem"); return el ? el.innerText.trim() : ""; })()`
    );
    record(
      "1.6 点击卡片回填申请表单",
      selectedPanel.length > 0 && !/尚未选择/.test(selectedPanel),
      `${selected.picked} → 面板「${selectedPanel.split("\n")[0]}」`
    );
    await shot("ui-01-catalog-selected.png");

    const submit = await evaluate(`(() => {
      document.getElementById("gameId").value = ${JSON.stringify(GAME_ID)};
      document.getElementById("quantity").value = "5";
      document.getElementById("requirement").value = "UI 冒烟测试：请把钻石送到仓库";
      ["gameId", "quantity", "requirement"].forEach(id =>
        document.getElementById(id).dispatchEvent(new Event("input", { bubbles: true })));
      document.getElementById("applyForm").requestSubmit();
      return true;
    })()`);
    const formMessage = await waitUntil(
      `(() => { const t = document.getElementById("formMessage")?.innerText?.trim() || ""; return t.length ? t : ""; })()`,
      "提交结果提示"
    ).catch((e) => `ERR ${e.message}`);
    console.log(`    表单提示: ${formMessage}`);
    const orderId = /(APP-[0-9A-Z]+)/i.exec(String(formMessage))?.[1] || "";
    record("1.7 提交预定申请成功", submit && /申请已提交/.test(String(formMessage)), `提示=${formMessage}`);

    const listFlow = await waitUntil(
      `(async () => {
        const r = await fetch("/api/applications?gameId=" + encodeURIComponent(${JSON.stringify(GAME_ID)}), { credentials: "same-origin" });
        const j = await r.json();
        const list = Array.isArray(j) ? j : (j.applications || j.Applications || []);
        return list.length ? list.length : 0;
      })()`,
      "我的申请列表返回记录"
    ).catch(() => 0);
    record("1.8 我的申请列表可查询到该单", listFlow > 0, `记录数=${listFlow}`);

    // 刷新前端列表，确认 UI 上可见
    await evaluate(`(() => {
      const f = document.getElementById("gameIdFilter");
      f.value = ${JSON.stringify(GAME_ID)};
      f.dispatchEvent(new Event("input", { bubbles: true }));
      document.getElementById("refreshApplications").click();
    })()`);
    await sleep(1500);
    const myListText = await evaluate(
      `(() => (document.getElementById("myList") || document.body).innerText)()`
    );
    record(
      "1.9 申请人页面展示该申请卡片",
      myListText.includes(GAME_ID) || Boolean(orderId && myListText.includes(orderId)),
      `页面文本含单号=${Boolean(orderId && myListText.includes(orderId))}`
    );
    await shot("ui-02-submitted.png");

    console.log(`\n=== 管理端 UI (${BASE}/admin) ===`);
    await goto(`${BASE}/admin`, `!!document.getElementById("loginForm")`, "管理端登录页");
    await evaluate(`(() => {
      document.getElementById("loginUsername").value = "admin";
      document.getElementById("loginPassword").value = "Admin@123456";
      document.getElementById("loginForm").requestSubmit();
    })()`);
    await waitUntil(
      `(() => { const v = document.getElementById("loginView"); return !!v && (v.hidden || v.classList.contains("hidden") || getComputedStyle(v).display === "none"); })()`,
      "管理端登录成功"
    );
    const csrfToken = await evaluate(`sessionStorage.getItem("csrfToken") || ""`);
    record("2.1 管理员登录成功并拿到 CSRF 令牌", Boolean(csrfToken), `token 长度=${csrfToken.length}`);
    await sleep(2000);
    await shot("ui-03-admin-dashboard.png");

    const pendingRows = await evaluate(`(() => {
      const text = document.body.innerText;
      return { hasGameId: text.includes(${JSON.stringify(GAME_ID)}), text: text.slice(0, 0) };
    })()`);
    record("2.2 后台列表出现该玩家的待审批申请", pendingRows.hasGameId, `含 ${GAME_ID}=${pendingRows.hasGameId}`);

    // 通过 UI 点击「通过」→ 弹窗确认（定位到本测试那一行）
    const clicked = await evaluate(`(() => {
      const row = Array.from(document.querySelectorAll("tr")).find(tr => tr.innerText.includes(${JSON.stringify(GAME_ID)}));
      if (!row) return { ok: false, n: 0 };
      const btn = Array.from(row.querySelectorAll("button")).find(b => b.innerText.trim() === "通过");
      if (!btn) return { ok: false, n: 0 };
      btn.click();
      return { ok: true, n: 1 };
    })()`);
    await sleep(700);
    const modalOk = await evaluate(`(() => {
      const foot = document.querySelector(".modal-foot");
      if (!foot) return false;
      const btn = Array.from(foot.querySelectorAll("button")).find(b => /确认通过/.test(b.innerText));
      if (!btn) return false;
      btn.click();
      return true;
    })()`);
    record("2.3 点击「通过」并确认弹窗", clicked.ok && modalOk, `可点按钮=${clicked.n} 弹窗确认=${modalOk}`);
    await sleep(2500);
    await shot("ui-04-admin-after-approve.png");

    const afterApprove = await evaluate(`(async () => {
      const r = await fetch("/api/applications?gameId=" + encodeURIComponent(${JSON.stringify(GAME_ID)}), { credentials: "same-origin" });
      const j = await r.json();
      const list = Array.isArray(j) ? j : (j.applications || []);
      return list.length ? { status: list[0].status, id: list[0].id } : null;
    })()`);
    record(
      "2.4 审批后自动下发（库存冻结 → 假人已领取）",
      Boolean(afterApprove) && /dispatched|executing|in_progress|completed/i.test(String(afterApprove.status)),
      `status=${afterApprove ? afterApprove.status : "?"}`
    );

    console.log("\n=== 假人执行与核销 ===");
    const finalStatus = await waitUntil(
      `(async () => {
        const r = await fetch("/api/applications?gameId=" + encodeURIComponent(${JSON.stringify(GAME_ID)}), { credentials: "same-origin" });
        const j = await r.json();
        const list = Array.isArray(j) ? j : (j.applications || []);
        if (!list.length) return "";
        const s = list[0].status || "";
        return /completed/.test(s) ? s : "";
      })()`,
      "假人完成配送",
      180000
    ).catch(() => "");
    record("3.1 假人(Bot)领取并完成配送", /completed/i.test(finalStatus), `最终状态=${finalStatus}`);

    const detail = await evaluate(`(async () => {
      const r = await fetch("/api/applications?gameId=" + encodeURIComponent(${JSON.stringify(GAME_ID)}), { credentials: "same-origin" });
      const j = await r.json();
      const list = Array.isArray(j) ? j : (j.applications || []);
      return JSON.stringify(list[0] || {});
    })()`);
    console.log(`    申请最终快照: ${detail.slice(0, 900)}`);

    console.log("\n=== 无库存物品：审批应给出明确提示 ===");
    const GAME_ID_NO_STOCK = GAME_ID + "NS";
    const createdNoStock = await evaluate(`(async () => {
      const body = {
        gameId: ${JSON.stringify(GAME_ID_NO_STOCK)},
        requirement: "UI 冒烟：无库存物品审批提示",
        itemId: "anvil",
        quantity: 3,
        source: { serverId: "demo-server", dimension: "minecraft:overworld", x: 100, y: 64, z: 100, containerType: "chest" },
        target: { serverId: "demo-server", dimension: "minecraft:overworld", x: 200, y: 70, z: 200, containerType: "chest" },
        targetBlock: null
      };
      const r = await fetch("/api/applications", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        credentials: "same-origin",
        body: JSON.stringify(body)
      });
      const j = await r.json();
      return { status: r.status, id: (j && j.id) || "" };
    })()`);
    record("4.1 提交无库存物品申请", createdNoStock.status === 200 || createdNoStock.status === 201, `id=${createdNoStock.id} http=${createdNoStock.status}`);

    await cdp.send("Page.reload");
    await waitUntil(`!!document.getElementById("loginForm") || !!document.getElementById("workbenchTable") || !!document.querySelector("tr")`, "后台重载", 30000);
    await sleep(2500);
    await waitUntil(
      `Array.from(document.querySelectorAll("tr")).some(tr => tr.innerText.includes(${JSON.stringify(GAME_ID_NO_STOCK)}))`,
      "后台列表出现无库存申请",
      30000
    );
    const clickedNoStock = await evaluate(`(() => {
      const row = Array.from(document.querySelectorAll("tr")).find(tr => tr.innerText.includes(${JSON.stringify(GAME_ID_NO_STOCK)}));
      if (!row) return false;
      const btn = Array.from(row.querySelectorAll("button")).find(b => b.innerText.trim() === "通过");
      if (!btn) return false;
      btn.click();
      return true;
    })()`);
    await sleep(600);
    await evaluate(`(() => {
      const foot = document.querySelector(".modal-foot");
      const btn = foot && Array.from(foot.querySelectorAll("button")).find(b => /确认通过/.test(b.innerText));
      if (btn) btn.click();
      return true;
    })()`);
    const toastText = await waitUntil(
      `(() => { const t = document.querySelector(".toast-stack")?.innerText || ""; return /库存不足|暂未自动下发/.test(t) ? t : ""; })()`,
      "库存不足提示",
      15000
    ).catch(() => "");
    record(
      "4.2 审批后提示「库存不足未自动下发」",
      Boolean(clickedNoStock) && /库存不足|暂未自动下发/.test(toastText),
      `提示=${String(toastText).replace(/\s+/g, " ").slice(0, 80)}`
    );
    const noStockStatus = await evaluate(`(async () => {
      const r = await fetch("/api/applications?gameId=" + encodeURIComponent(${JSON.stringify(GAME_ID_NO_STOCK)}), { credentials: "same-origin" });
      const j = await r.json();
      const list = Array.isArray(j) ? j : (j.applications || []);
      return list[0] ? list[0].status : "";
    })()`);
    record(
      "4.3 无库存申请保持「已批准」等待补货",
      noStockStatus === "approved",
      `status=${noStockStatus}`
    );
    await shot("ui-06-no-stock-warning.png");

    await evaluate(`(() => { if (location.pathname.startsWith("/admin")) location.href = "/"; })()`);
    await sleep(500);
    await goto(`${BASE}/`, `document.querySelectorAll(".item-card").length > 0`, "回到申请人端");
    await evaluate(`(() => {
      const f = document.getElementById("gameIdFilter");
      f.value = ${JSON.stringify(GAME_ID)};
      f.dispatchEvent(new Event("input", { bubbles: true }));
      document.getElementById("refreshApplications").click();
    })()`);
    await sleep(2000);
    const doneText = await evaluate(`(() => (document.getElementById("myList") || document.body).innerText)()`);
    record(
      "3.2 申请人页面显示已完成",
      /已完成|已送达|完成/.test(doneText),
      `页面含「已完成」=${/已完成|已送达/.test(doneText)}`
    );
    await shot("ui-05-completed.png");
  } finally {
    try {
      await cdp?.send("Browser.close");
    } catch {
      /* ignore */
    }
    try {
      browser.kill();
    } catch {
      /* ignore */
    }
    await sleep(500);
    await fs.rm(userDataDir, { recursive: true, force: true }).catch(() => {});
  }

  const failed = results.filter((r) => !r.ok);
  console.log(`\n================ UI 冒烟 ${results.length - failed.length}/${results.length} 通过 ================`);
  if (failed.length) {
    for (const f of failed) console.log(`  失败: ${f.name} · ${f.detail}`);
    process.exitCode = 1;
  }
  console.log(`游戏 ID: ${GAME_ID}`);
}

main().catch((err) => {
  console.error(`UI 冒烟测试异常: ${err.message}`);
  process.exitCode = 1;
});