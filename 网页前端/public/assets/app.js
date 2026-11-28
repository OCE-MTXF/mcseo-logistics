(() => {
  "use strict";

  const STATUS_LABELS = {
    pending_approval: "待审批",
    approved: "已批准",
    dispatched: "已下发",
    executing: "执行中",
    completed: "已完成",
    rejected: "已拒绝",
    cancelled: "已取消",
    change_pending: "变更审核中",
    terminating: "终止处理中",
    recycling: "回收中",
    terminated: "已终止",
    execution_failed: "执行失败"
  };

  const ACTIVE_STATUSES = new Set([
    "pending_approval",
    "approved",
    "dispatched",
    "executing",
    "change_pending",
    "terminating",
    "recycling"
  ]);

  const EVENT_LABELS = {
    created: "申请已创建",
    submitted: "申请已提交",
    approved: "审批通过",
    rejected: "申请被拒绝",
    cancelled: "申请已取消",
    dispatched: "已下发执行",
    executing: "开始执行",
    completed: "配送完成",
    change_requested: "提交变更申请",
    change_approved: "变更已通过",
    change_rejected: "变更被拒绝",
    termination_requested: "提交终止申请",
    termination_approved: "终止已通过",
    termination_rejected: "终止被拒绝",
    terminated: "申请已终止",
    recycling: "进入回收流程",
    recovered: "物品回收完成",
    execution_failed: "执行失败",
    status_changed: "状态更新"
  };

  const DIMENSION_LABELS = {
    "minecraft:overworld": "主世界",
    "minecraft:the_nether": "下界",
    "minecraft:the_end": "末地",
    overworld: "主世界",
    the_nether: "下界",
    the_end: "末地"
  };

  const CONTAINER_LABELS = {
    chest: "箱子",
    double_chest: "大箱子",
    barrel: "木桶",
    shulker_box: "潜影盒",
    hopper: "漏斗"
  };

  const ACTOR_LABELS = {
    player: "玩家",
    applicant: "申请人",
    admin: "管理员",
    bot: "游戏服代理",
    game: "游戏内",
    system: "系统"
  };

  const state = {
    items: [],
    categories: [],
    filteredItems: [],
    selectedCategory: "",
    searchTerm: "",
    visibleItems: 30,
    selectedItem: null,
    applications: [],
    currentGameId: "",
    currentApplication: null,
    loadingItems: false,
    loadingApplications: false,
    itemsError: "",
    applicationsError: "",
    pollTimer: null
  };

  const $ = (id) => document.getElementById(id);
  const dom = {};

  document.addEventListener("DOMContentLoaded", init);

  function init() {
    cacheDom();
    bindEvents();
    restoreGameId();
    renderSelectedItem();
    loadItems();

    const savedGameId = dom.gameId.value.trim();
    if (savedGameId) {
      dom.gameIdFilter.value = savedGameId;
      loadApplications({ silent: true });
    } else {
      renderApplicationPrompt();
    }

    state.pollTimer = window.setInterval(() => {
      if (document.visibilityState !== "visible") return;
      if (state.currentGameId && !state.loadingApplications) {
        loadApplications({ silent: true });
      }
      if (state.currentApplication && !dom.drawerRoot.hidden) {
        refreshOpenApplication();
      }
    }, 26000);
  }

  function cacheDom() {
    [
      "itemSearch", "categoryChips", "catalogSummary", "catalogSource", "catalogLoading",
      "itemGrid", "catalogEmpty", "loadMoreBtn", "itemCount", "heroItemCount", "heroCategoryCount",
      "heroActiveCount", "gameId", "quantity", "selectedItem", "requirement", "sourceServer",
      "sourceDimension", "sourceX", "sourceY", "sourceZ", "sourceContainer", "targetServer",
      "targetDimension", "targetX", "targetY", "targetZ", "targetContainer", "targetBlock",
      "applyForm", "submitApplication", "formMessage", "gameIdFilter", "refreshApplications",
      "mySummary", "myList", "drawerRoot", "drawerTitle", "drawerSub", "drawerBody", "drawerActions",
      "modalRoot", "toastStack"
    ].forEach((id) => { dom[id] = $(id); });
  }

  function bindEvents() {
    dom.itemSearch.addEventListener("input", () => {
      state.searchTerm = dom.itemSearch.value.trim().toLowerCase();
      state.visibleItems = 30;
      renderCatalog();
    });

    dom.loadMoreBtn.addEventListener("click", () => {
      state.visibleItems += 30;
      renderCatalog();
    });

    dom.applyForm.addEventListener("submit", handleSubmitApplication);
    dom.applyForm.addEventListener("input", () => {
      if (dom.formMessage.textContent) dom.formMessage.textContent = "";
      dom.formMessage.className = "form-message";
    });

    dom.gameId.addEventListener("input", () => {
      const value = dom.gameId.value.trim();
      if (value) localStorage.setItem("senyu.gameId", value);
    });

    dom.refreshApplications.addEventListener("click", () => {
      loadApplications();
    });

    dom.gameIdFilter.addEventListener("keydown", (event) => {
      if (event.key === "Enter") {
        event.preventDefault();
        loadApplications();
      }
    });

    document.querySelectorAll('a[href="#myApplications"]').forEach((link) => {
      link.addEventListener("click", () => {
        if (!dom.gameIdFilter.value.trim() && dom.gameId.value.trim()) {
          dom.gameIdFilter.value = dom.gameId.value.trim();
          loadApplications({ silent: true });
        }
      });
    });

    dom.drawerRoot.querySelectorAll("[data-drawer-close]").forEach((node) => {
      node.addEventListener("click", closeDrawer);
    });

    document.addEventListener("keydown", (event) => {
      if (event.key !== "Escape") return;
      if (dom.modalRoot.firstElementChild) {
        closeModal();
      } else if (!dom.drawerRoot.hidden) {
        closeDrawer();
      }
    });
  }

  function restoreGameId() {
    let saved = "";
    try {
      saved = localStorage.getItem("senyu.gameId") || "";
    } catch (_) {
      saved = "";
    }
    if (saved) {
      dom.gameId.value = saved;
      dom.gameIdFilter.value = saved;
    }
  }

  /* ------------------------------------------------------------------
     API helpers
     ------------------------------------------------------------------ */

  async function apiFetch(path, options = {}) {
    const method = options.method || "GET";
    const headers = { Accept: "application/json", ...(options.headers || {}) };
    const init = { method, headers, credentials: "same-origin" };

    if (options.body !== undefined && options.body !== null) {
      headers["Content-Type"] = "application/json";
      init.body = typeof options.body === "string" ? options.body : JSON.stringify(options.body);
    }

    let response;
    try {
      response = await fetch(path, init);
    } catch (_) {
      throw new Error("无法连接物流服务，请检查网络后重试");
    }

    const rawText = await response.text();
    let payload = null;
    if (rawText) {
      try {
        payload = JSON.parse(rawText);
      } catch (_) {
        payload = rawText;
      }
    }

    if (!response.ok) {
      throw new Error(errorMessage(payload, response.status));
    }
    return payload;
  }

  function unwrap(payload) {
    let current = payload;
    for (let i = 0; i < 3; i += 1) {
      if (
        current &&
        typeof current === "object" &&
        !Array.isArray(current) &&
        Object.prototype.hasOwnProperty.call(current, "data") &&
        Object.keys(current).length <= 2
      ) {
        current = current.data;
      } else {
        break;
      }
    }
    return current;
  }

  function extractList(payload, preferredKeys = []) {
    const value = unwrap(payload);
    if (Array.isArray(value)) return value;
    if (!value || typeof value !== "object") return [];
    for (const key of preferredKeys) {
      if (Array.isArray(value[key])) return value[key];
    }
    for (const key of ["items", "applications", "results", "list", "records", "rows"]) {
      if (Array.isArray(value[key])) return value[key];
    }
    return [];
  }

  function errorMessage(payload, status) {
    if (payload && typeof payload === "object") {
      if (typeof payload.message === "string" && payload.message) return payload.message;
      if (typeof payload.error === "string" && payload.error) return payload.error;
      if (payload.error && typeof payload.error === "object") {
        if (typeof payload.error.message === "string") return payload.error.message;
      }
      if (payload.errors && typeof payload.errors === "object") {
        const messages = Object.values(payload.errors).flat().filter((item) => typeof item === "string");
        if (messages.length) return messages.join("；");
      }
      if (typeof payload.details === "string" && payload.details) return payload.details;
      if (typeof payload.title === "string" && payload.title) return payload.title;
    }
    if (typeof payload === "string" && payload.length < 180 && !payload.trim().startsWith("<")) {
      return payload;
    }
    if (status === 401) return "登录状态已失效，请重新登录";
    if (status === 403) return "没有执行此操作的权限";
    if (status === 404) return "请求的记录不存在";
    if (status >= 500) return "服务暂时不可用，请稍后重试";
    return "请求失败，请稍后重试";
  }

  /* ------------------------------------------------------------------
     DOM helpers
     ------------------------------------------------------------------ */

  function make(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  function clear(node) {
    while (node.firstChild) node.removeChild(node.firstChild);
  }

  function textOf(value, fallback = "—") {
    if (value === null || value === undefined || value === "") return fallback;
    return String(value);
  }

  function statusLabel(status) {
    return STATUS_LABELS[status] || status || "未知状态";
  }

  function statusBadge(status) {
    const known = STATUS_LABELS[status] ? `status-${status}` : "status-unknown";
    const badge = make("span", `status-badge ${known}`, statusLabel(status));
    return badge;
  }

  function dimensionLabel(value) {
    if (!value) return "未知维度";
    return DIMENSION_LABELS[value] || value;
  }

  function containerLabel(value) {
    if (!value) return "未知容器";
    return CONTAINER_LABELS[value] || value;
  }

  function formatDate(value, withYear = false) {
    if (!value) return "—";
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return String(value);
    const opts = withYear
      ? { year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false }
      : { month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false };
    try {
      return new Intl.DateTimeFormat("zh-CN", opts).format(date);
    } catch (_) {
      return String(value);
    }
  }

  function formatFullDate(value) {
    if (!value) return "—";
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return String(value);
    try {
      return new Intl.DateTimeFormat("zh-CN", {
        year: "numeric", month: "2-digit", day: "2-digit",
        hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false
      }).format(date);
    } catch (_) {
      return String(value);
    }
  }

  function prettyJson(value) {
    if (value === null || value === undefined || value === "") return "";
    let parsed = value;
    if (typeof value === "string") {
      try {
        parsed = JSON.parse(value);
      } catch (_) {
        return value;
      }
    }
    try {
      return JSON.stringify(parsed, null, 2);
    } catch (_) {
      return String(value);
    }
  }

  function toneFor(text) {
    let sum = 0;
    const value = String(text || "");
    for (let i = 0; i < value.length; i += 1) sum = (sum + value.charCodeAt(i)) % 6;
    return sum;
  }

  function setBusy(button, busy, busyLabel) {
    if (!button) return;
    if (busy) {
      if (!button.dataset.originalLabel) button.dataset.originalLabel = button.textContent;
      button.disabled = true;
      clear(button);
      button.appendChild(make("span", "spinner"));
      button.appendChild(document.createTextNode(busyLabel || "处理中…"));
    } else {
      button.disabled = false;
      clear(button);
      button.textContent = button.dataset.originalLabel || "确认";
      delete button.dataset.originalLabel;
    }
  }

  function showToast(message, type = "info", timeout = 4200) {
    const toast = make("div", `toast ${type}`);
    const icon = make("span", "toast-icon", type === "success" ? "✓" : type === "error" ? "!" : "·");
    const copy = make("span", "toast-copy", message);
    toast.appendChild(icon);
    toast.appendChild(copy);
    dom.toastStack.appendChild(toast);

    while (dom.toastStack.children.length > 4) {
      dom.toastStack.removeChild(dom.toastStack.firstElementChild);
    }

    window.setTimeout(() => {
      if (!toast.isConnected) return;
      toast.classList.add("is-leaving");
      window.setTimeout(() => toast.remove(), 190);
    }, timeout);
  }

  function syncScrollLock() {
    const locked = !dom.drawerRoot.hidden || dom.modalRoot.firstElementChild !== null;
    document.body.classList.toggle("no-scroll", locked);
  }

  /* ------------------------------------------------------------------
     Item catalog
     ------------------------------------------------------------------ */

  async function loadItems() {
    if (state.loadingItems) return;
    state.loadingItems = true;
    state.itemsError = "";
    dom.catalogLoading.hidden = false;
    dom.itemGrid.hidden = true;
    dom.catalogEmpty.hidden = true;
    dom.catalogSummary.textContent = "正在读取物品目录…";

    try {
      const payload = await apiFetch("/api/items");
      const value = unwrap(payload) || {};
      const rawItems = Array.isArray(value) ? value : (Array.isArray(value.items) ? value.items : []);
      state.items = rawItems.map(normalizeItem).filter((item) => item.id && item.displayName);
      const rawCategories = !Array.isArray(value) && Array.isArray(value.categories)
        ? value.categories
        : [...new Set(state.items.map((item) => item.category).filter(Boolean))];
      state.categories = rawCategories.map((category) => String(category)).filter(Boolean);
      state.itemsError = "";

      dom.itemCount.textContent = String(state.items.length);
      dom.heroItemCount.textContent = String(state.items.length);
      dom.heroCategoryCount.textContent = String(state.categories.length);
      dom.catalogSource.textContent = value.sourceRevision
        ? `目录版本 ${String(value.sourceRevision).slice(0, 18)}`
        : "";
      renderCategoryChips();
      renderCatalog();
    } catch (error) {
      state.items = [];
      state.itemsError = error.message || "物品目录加载失败";
      dom.catalogLoading.hidden = true;
      dom.itemGrid.hidden = true;
      dom.catalogEmpty.hidden = false;
      clear(dom.catalogEmpty);
      const icon = make("span", "empty-icon", "!");
      const title = make("strong", null, "物品目录暂时不可用");
      const copy = make("p", null, state.itemsError);
      const retry = make("button", "btn btn-outline btn-sm", "重新加载");
      retry.type = "button";
      retry.addEventListener("click", loadItems);
      dom.catalogEmpty.append(icon, title, copy, retry);
      dom.catalogSummary.textContent = "目录读取失败";
    } finally {
      state.loadingItems = false;
      dom.catalogLoading.hidden = true;
    }
  }

  function normalizeItem(item) {
    if (!item || typeof item !== "object") return {};
    return {
      id: item.id || item.itemKey || item.namespaceId || "",
      namespaceId: item.namespaceId || item.namespace_id || item.id || "",
      displayName: item.displayName || item.display_name || item.name || item.namespaceId || "未命名物品",
      category: item.category || "未分类",
      obtainable: item.obtainable !== false && item.allowed !== false && item.filterAction !== "deny"
    };
  }

  function renderCategoryChips() {
    clear(dom.categoryChips);
    const categories = ["", ...state.categories];
    categories.forEach((category) => {
      const label = category || "全部";
      const chip = make("button", `chip${state.selectedCategory === category ? " active" : ""}`, label);
      chip.type = "button";
      chip.setAttribute("aria-pressed", state.selectedCategory === category ? "true" : "false");
      chip.addEventListener("click", () => {
        state.selectedCategory = category;
        state.visibleItems = 30;
        renderCategoryChips();
        renderCatalog();
      });
      dom.categoryChips.appendChild(chip);
    });
  }

  function filterItems() {
    const term = state.searchTerm;
    return state.items.filter((item) => {
      if (state.selectedCategory && item.category !== state.selectedCategory) return false;
      if (!term) return true;
      return `${item.displayName} ${item.namespaceId} ${item.category}`.toLowerCase().includes(term);
    });
  }

  function renderCatalog() {
    if (state.itemsError) return;
    const filtered = filterItems();
    state.filteredItems = filtered;

    dom.itemGrid.hidden = filtered.length === 0;
    dom.catalogEmpty.hidden = filtered.length !== 0;
    if (!filtered.length) {
      clear(dom.catalogEmpty);
      dom.catalogEmpty.append(
        make("span", "empty-icon", "◇"),
        make("strong", null, state.items.length ? "没有找到匹配的物品" : "目录中暂无物品"),
        make("p", null, state.items.length ? "试试更短的关键词，或切换到全部分类。" : "物品目录尚在同步，请稍后再试。")
      );
    }

    dom.catalogSummary.textContent = state.items.length
      ? `显示 ${Math.min(state.visibleItems, filtered.length)} / ${filtered.length} 件${state.searchTerm ? "匹配物品" : "物品"}`
      : "暂无目录数据";

    clear(dom.itemGrid);
    const slice = filtered.slice(0, state.visibleItems);
    const fragment = document.createDocumentFragment();
    slice.forEach((item) => fragment.appendChild(buildItemCard(item)));
    dom.itemGrid.appendChild(fragment);

    dom.loadMoreBtn.hidden = filtered.length <= state.visibleItems;
    if (!dom.loadMoreBtn.hidden) {
      dom.loadMoreBtn.textContent = `显示更多物品（剩余 ${filtered.length - state.visibleItems} 件）`;
    }
  }

  function buildItemCard(item) {
    const card = make("button", `item-card${state.selectedItem && state.selectedItem.id === item.id ? " selected" : ""}`);
    card.type = "button";
    card.dataset.itemId = item.id;
    card.setAttribute("aria-pressed", state.selectedItem && state.selectedItem.id === item.id ? "true" : "false");
    if (!item.obtainable) card.classList.add("is-unavailable");

    const top = make("span", "item-card-top");
    const glyph = makeItemIcon(item, `item-glyph tone-${toneFor(item.category + item.id)}`);
    const category = make("span", "category-tag", item.category || "未分类");
    top.append(glyph, category);

    const main = make("span", "item-card-main");
    const name = make("span", "item-name", item.displayName);
    const id = make("span", "item-id", item.namespaceId);
    main.append(name, id);

    const foot = make("span", "item-card-foot");
    const obtainable = make("span", `obtainable-mark${item.obtainable ? "" : " no"}`);
    obtainable.append(make("i", null, ""), document.createTextNode(item.obtainable ? "可获取" : "暂不可获取"));
    const hint = make("span", "item-pick-hint", item.obtainable ? "选择 →" : "不可选");
    foot.append(obtainable, hint);

    card.append(top, main, foot);
    card.addEventListener("click", () => {
      if (!item.obtainable) {
        showToast("该物品当前不可获取，无法提交预定", "error");
        return;
      }
      selectItem(item);
    });
    return card;
  }

  function firstGlyph(name) {
    const clean = String(name || "?").replace(/^[^\p{L}\p{N}]+/u, "");
    return Array.from(clean)[0] || "?";
  }

  function makeItemIcon(item, className) {
    const wrap = make("span", className);
    wrap.setAttribute("aria-hidden", "true");
    const image = make("img", "item-icon");
    image.alt = "";
    image.loading = "lazy";
    image.decoding = "async";
    image.src = `/assets/item-icons/${encodeURIComponent(item.id)}.png`;
    image.addEventListener("load", () => wrap.classList.add("has-icon"));
    image.addEventListener("error", () => {
      image.remove();
      wrap.textContent = firstGlyph(item.displayName);
    });
    wrap.appendChild(image);
    return wrap;
  }

  function selectItem(item) {
    state.selectedItem = item;
    renderSelectedItem();
    dom.itemGrid.querySelectorAll(".item-card").forEach((card) => {
      const selected = card.dataset.itemId === item.id;
      card.classList.toggle("selected", selected);
      card.setAttribute("aria-pressed", selected ? "true" : "false");
    });
    showToast(`已选择：${item.displayName}`, "success", 2400);
  }

  function clearSelectedItem() {
    state.selectedItem = null;
    renderSelectedItem();
    dom.itemGrid.querySelectorAll(".item-card").forEach((card) => {
      card.classList.remove("selected");
      card.setAttribute("aria-pressed", "false");
    });
  }

  function renderSelectedItem() {
    clear(dom.selectedItem);
    if (!state.selectedItem) {
      dom.selectedItem.className = "selected-item empty";
      dom.selectedItem.appendChild(make("span", null, "尚未选择物品，请从左侧目录中点击一张物品卡片。"));
      return;
    }

    dom.selectedItem.className = "selected-item";
    const item = state.selectedItem;
    const glyph = makeItemIcon(item, "mini-glyph");
    const copy = make("span", "selected-copy");
    copy.append(
      make("strong", null, item.displayName),
      make("span", null, item.namespaceId)
    );
    const clearButton = make("button", "clear-pick", "×");
    clearButton.type = "button";
    clearButton.setAttribute("aria-label", "清除已选物品");
    clearButton.addEventListener("click", clearSelectedItem);
    dom.selectedItem.append(glyph, copy, clearButton);
  }

  /* ------------------------------------------------------------------
     Submit application
     ------------------------------------------------------------------ */

  async function handleSubmitApplication(event) {
    event.preventDefault();
    dom.formMessage.textContent = "";
    dom.formMessage.className = "form-message";

    if (!dom.applyForm.reportValidity()) return;
    if (!state.selectedItem) {
      setFormMessage("请先从物品目录中选择要预定的物品。", "error");
      return;
    }

    const gameId = dom.gameId.value.trim();
    const requirement = dom.requirement.value.trim();
    const quantity = Number(dom.quantity.value);

    if (!gameId) return setFormMessage("请填写游戏 ID。", "error");
    if (!requirement) return setFormMessage("请填写需求描述。", "error");
    if (!Number.isInteger(quantity) || quantity < 1) return setFormMessage("申请数量必须是大于 0 的整数。", "error");

    const source = readLocation("source");
    const target = readLocation("target");
    if (!source) return setFormMessage("请完整填写源位置的服务器、坐标与容器类型。", "error");
    if (!target) return setFormMessage("请完整填写目标地点的服务器、坐标与容器类型。", "error");

    const body = {
      gameId,
      requirement,
      itemId: state.selectedItem.id,
      quantity,
      source,
      target,
      targetBlock: dom.targetBlock.value.trim() || null
    };

    setBusy(dom.submitApplication, true, "提交中…");
    try {
      const response = await apiFetch("/api/applications", { method: "POST", body });
      const created = unwrap(response);
      const createdId = created && typeof created === "object" ? created.id : "";
      try {
        localStorage.setItem("senyu.gameId", gameId);
      } catch (_) {
        // Local storage may be unavailable in private mode; submission still succeeds.
      }
      dom.gameIdFilter.value = gameId;
      state.currentGameId = gameId;
      setFormMessage(createdId ? `申请已提交，单号 ${createdId}。` : "申请已提交，可在下方追踪进度。", "success");
      showToast("预定申请已提交，等待管理员审批", "success");
      dom.requirement.value = "";
      dom.quantity.value = "1";
      clearSelectedItem();
      await loadApplications({ silent: true });
      if (createdId) window.setTimeout(() => openApplicationDetail(createdId, created), 280);
    } catch (error) {
      setFormMessage(error.message || "提交失败，请稍后重试。", "error");
      showToast(error.message || "提交失败", "error");
    } finally {
      setBusy(dom.submitApplication, false);
    }
  }

  function readLocation(prefix) {
    const server = dom[`${prefix}Server`].value.trim();
    const dimension = dom[`${prefix}Dimension`].value;
    const x = Number(dom[`${prefix}X`].value);
    const y = Number(dom[`${prefix}Y`].value);
    const z = Number(dom[`${prefix}Z`].value);
    const containerType = dom[`${prefix}Container`].value;
    if (!server || !dimension || !containerType) return null;
    if (![x, y, z].every((value) => Number.isInteger(value))) return null;
    return { serverId: server, dimension, x, y, z, containerType };
  }

  function setFormMessage(message, type) {
    dom.formMessage.textContent = message;
    dom.formMessage.className = `form-message ${type || ""}`.trim();
  }

  /* ------------------------------------------------------------------
     My applications
     ------------------------------------------------------------------ */

  function renderApplicationPrompt(message) {
    clear(dom.myList);
    const empty = make("div", "empty-state");
    empty.append(
      make("span", "empty-icon", "⌕"),
      make("strong", null, message || "输入游戏 ID 开始查询"),
      make("p", null, "提交申请后，系统会自动读取并显示该游戏 ID 下的申请记录。")
    );
    dom.myList.appendChild(empty);
    clear(dom.mySummary);
  }

  function renderApplicationLoading() {
    clear(dom.myList);
    for (let i = 0; i < 3; i += 1) dom.myList.appendChild(make("div", "skeleton-row"));
  }

  async function loadApplications(options = {}) {
    const silent = options.silent === true;
    const gameId = (options.gameId || dom.gameIdFilter.value.trim() || dom.gameId.value.trim()).trim();
    if (!gameId) {
      state.currentGameId = "";
      state.applications = [];
      renderApplicationPrompt("输入游戏 ID 开始查询");
      return;
    }

    if (state.loadingApplications) return;
    state.loadingApplications = true;
    state.currentGameId = gameId;
    state.applicationsError = "";

    if (!silent) {
      renderApplicationLoading();
    }

    try {
      const payload = await apiFetch(`/api/applications?gameId=${encodeURIComponent(gameId)}`);
      const list = extractList(payload, ["applications"]);
      state.applications = list
        .map(normalizeApplication)
        .sort((a, b) => String(b.createdAt || "").localeCompare(String(a.createdAt || "")));
      renderApplications();
    } catch (error) {
      state.applicationsError = error.message || "申请列表加载失败";
      if (!silent) {
        clear(dom.myList);
        const empty = make("div", "empty-state");
        const retry = make("button", "btn btn-outline btn-sm", "重新查询");
        retry.type = "button";
        retry.addEventListener("click", () => loadApplications());
        empty.append(
          make("span", "empty-icon", "!"),
          make("strong", null, "申请列表加载失败"),
          make("p", null, state.applicationsError),
          retry
        );
        dom.myList.appendChild(empty);
        clear(dom.mySummary);
      } else {
        showToast("自动刷新失败，稍后将重试", "error", 2800);
      }
    } finally {
      state.loadingApplications = false;
    }
  }

  function normalizeApplication(app) {
    if (!app || typeof app !== "object") return {};
    const item = app.item && typeof app.item === "object" ? app.item : null;
    return {
      ...app,
      id: app.id || app.applicationId || "",
      gameId: app.gameId || app.game_id || "",
      requirement: app.requirement || app.requirementText || "",
      itemId: app.itemId || app.item_id || (item && item.id) || "",
      itemDisplayName: app.itemDisplayName || app.itemName || (item && item.displayName) || app.itemId || "未知物品",
      quantity: app.quantity ?? 0,
      source: normalizeLocation(app.source),
      target: normalizeLocation(app.target),
      status: app.status || "unknown",
      events: Array.isArray(app.events) ? app.events : [],
      activeChange: app.activeChange || null,
      activeTermination: app.activeTermination || null
    };
  }

  function normalizeLocation(location) {
    if (!location) return null;
    if (typeof location === "string") {
      try {
        return normalizeLocation(JSON.parse(location));
      } catch (_) {
        return null;
      }
    }
    return {
      ...location,
      serverId: location.serverId || location.server || "",
      x: location.x ?? 0,
      y: location.y ?? 0,
      z: location.z ?? 0,
      dimension: location.dimension || "minecraft:overworld",
      containerType: location.containerType || location.container || "chest"
    };
  }

  function renderApplications() {
    clear(dom.myList);
    clear(dom.mySummary);

    if (!state.applications.length) {
      const empty = make("div", "empty-state");
      empty.append(
        make("span", "empty-icon", "□"),
        make("strong", null, "这个游戏 ID 下还没有申请"),
        make("p", null, "在右上方的申请表单填写物品与位置，提交后会出现在这里。")
      );
      dom.myList.appendChild(empty);
      dom.heroActiveCount.textContent = "0";
      return;
    }

    const counts = { total: state.applications.length, pending: 0, active: 0, done: 0, issue: 0 };
    state.applications.forEach((app) => {
      if (APPLICATION_ACTIVE_STATUSES(app.status)) counts.active += 1;
      if (app.status === "pending_approval" || app.status === "change_pending" || app.status === "terminating") counts.pending += 1;
      if (app.status === "completed") counts.done += 1;
      if (["rejected", "cancelled", "terminated", "execution_failed"].includes(app.status)) counts.issue += 1;
    });
    dom.heroActiveCount.textContent = String(counts.active);

    [
      ["全部", counts.total],
      ["待处理", counts.pending],
      ["进行中", counts.active],
      ["已完成", counts.done],
      ["异常/关闭", counts.issue]
    ].forEach(([label, value]) => {
      const chip = make("span", "summary-chip", label);
      chip.appendChild(make("strong", null, String(value)));
      dom.mySummary.appendChild(chip);
    });

    const fragment = document.createDocumentFragment();
    state.applications.forEach((app) => fragment.appendChild(buildApplicationCard(app)));
    dom.myList.appendChild(fragment);
  }

  function APPLICATION_ACTIVE_STATUSES(status) {
    return ACTIVE_STATUSES.has(status);
  }

  function buildApplicationCard(app) {
    const card = make("article", "application-card");
    card.dataset.status = app.status || "unknown";

    const main = make("div", "app-card-main");
    const topLine = make("div", "app-card-topline");
    topLine.appendChild(statusBadge(app.status));
    topLine.appendChild(make("span", "app-number", app.id ? `#${app.id}` : "—"));
    if (app.activeChange) topLine.appendChild(make("span", "summary-chip", "有变更待审核"));
    if (app.activeTermination) topLine.appendChild(make("span", "summary-chip", "有终止待处理"));
    main.appendChild(topLine);

    const title = make("div", "app-card-title");
    title.appendChild(make("span", null, app.itemDisplayName));
    title.appendChild(make("span", "app-qty", `× ${textOf(app.quantity, 0)}`));
    main.appendChild(title);

    const requirement = make("p", "app-requirement", app.requirement || "未填写需求描述");
    main.appendChild(requirement);

    const meta = make("div", "app-card-meta");
    meta.appendChild(make("span", null, `源 ${locationShort(app.source)}`));
    meta.appendChild(make("span", null, `→ 目标 ${locationShort(app.target)}`));
    meta.appendChild(make("span", null, `创建 ${formatDate(app.createdAt)}`));
    main.appendChild(meta);

    const side = make("div", "app-card-side");
    side.appendChild(make("span", "app-time", formatDate(app.updatedAt || app.createdAt, true)));
    const detailButton = make("button", "btn btn-outline btn-sm", "查看详情");
    detailButton.type = "button";
    detailButton.addEventListener("click", () => openApplicationDetail(app.id, app));
    side.appendChild(detailButton);

    card.append(main, side);
    return card;
  }

  function locationShort(location) {
    if (!location) return "—";
    return `${textOf(location.serverId)} · ${dimensionLabel(location.dimension)} (${location.x}, ${location.y}, ${location.z})`;
  }

  /* ------------------------------------------------------------------
     Application detail
     ------------------------------------------------------------------ */

  function openDrawerShell(title, subtitle) {
    dom.drawerTitle.textContent = title || "申请详情";
    dom.drawerSub.textContent = subtitle || "";
    dom.drawerBody.scrollTop = 0;
    clear(dom.drawerActions);
    dom.drawerRoot.hidden = false;
    syncScrollLock();
  }

  function closeDrawer() {
    dom.drawerRoot.hidden = true;
    dom.drawerActions.replaceChildren();
    state.currentApplication = null;
    syncScrollLock();
  }

  async function openApplicationDetail(id, fallbackApp) {
    if (!id) return;
    openDrawerShell("申请详情", id ? `单号 #${id}` : "");
    clear(dom.drawerBody);
    dom.drawerBody.appendChild(make("div", "load-state", "正在读取申请详情…"));

    const gameId = (fallbackApp && fallbackApp.gameId) || state.currentGameId || dom.gameIdFilter.value.trim() || dom.gameId.value.trim();
    let app = fallbackApp || state.applications.find((item) => item.id === id) || null;

    try {
      if (!gameId) throw new Error("缺少游戏 ID，无法读取详情");
      const payload = await apiFetch(`/api/applications/${encodeURIComponent(id)}?gameId=${encodeURIComponent(gameId)}`);
      const value = unwrap(payload);
      if (value && typeof value === "object") app = normalizeApplication(value);
      if (!app) throw new Error("申请详情为空");
    } catch (error) {
      if (!app) {
        clear(dom.drawerBody);
        const empty = make("div", "empty-state");
        const retry = make("button", "btn btn-outline btn-sm", "重新读取");
        retry.type = "button";
        retry.addEventListener("click", () => openApplicationDetail(id, fallbackApp));
        empty.append(make("span", "empty-icon", "!"), make("strong", null, "详情加载失败"), make("p", null, error.message), retry);
        dom.drawerBody.appendChild(empty);
        return;
      }
      showToast("详情暂时无法刷新，已显示已加载的数据", "error", 3200);
    }

    if (!app) return;
    state.currentApplication = app;
    renderApplicationDetail(app);
  }

  async function refreshOpenApplication() {
    if (!state.currentApplication || !state.currentApplication.id || dom.modalRoot.firstElementChild) return;
    const app = state.currentApplication;
    try {
      const payload = await apiFetch(
        `/api/applications/${encodeURIComponent(app.id)}?gameId=${encodeURIComponent(app.gameId || state.currentGameId)}`
      );
      const value = unwrap(payload);
      if (value && typeof value === "object") {
        state.currentApplication = normalizeApplication(value);
        renderApplicationDetail(state.currentApplication);
      }
    } catch (_) {
      // Polling is best-effort; keep the existing view instead of replacing it with an error.
    }
  }

  function renderApplicationDetail(app) {
    clear(dom.drawerBody);
    clear(dom.drawerActions);
    dom.drawerTitle.textContent = app.itemDisplayName || "申请详情";
    dom.drawerSub.textContent = `单号 #${app.id || "—"}`;

    const statusRow = make("div", "detail-status-row");
    statusRow.appendChild(statusBadge(app.status));
    statusRow.appendChild(make("span", "app-number", `版本 ${textOf(app.version, "—")}`));
    if (app.activeChange) statusRow.appendChild(make("span", "summary-chip", "变更审核中"));
    if (app.activeTermination) statusRow.appendChild(make("span", "summary-chip", "终止处理中"));
    dom.drawerBody.appendChild(statusRow);

    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("物品", app.itemDisplayName, true));
    grid.appendChild(detailCell("申请数量", `× ${textOf(app.quantity, 0)}`));
    grid.appendChild(detailCell("游戏 ID", app.gameId || state.currentGameId));
    grid.appendChild(detailCell("创建时间", formatFullDate(app.createdAt)));
    grid.appendChild(detailCell("最近更新", formatFullDate(app.updatedAt)));
    if (app.approvedBy) grid.appendChild(detailCell("审批人", app.approvedBy));
    dom.drawerBody.appendChild(grid);

    if (app.rejectReason) {
      const rejected = make("div", "recovery-note");
      rejected.append(make("span", null, "!"), make("span", null, `拒绝原因：${app.rejectReason}`));
      dom.drawerBody.appendChild(rejected);
    }

    const requirementSection = make("section", "detail-section");
    const reqHead = make("div", "detail-section-head");
    reqHead.append(make("h3", null, "需求描述"), make("span", null, "完整内容，不截断"));
    requirementSection.append(reqHead, make("p", "requirement-text", app.requirement || "未填写需求描述"));
    dom.drawerBody.appendChild(requirementSection);

    const locationSection = make("section", "detail-section");
    const locHead = make("div", "detail-section-head");
    locHead.append(make("h3", null, "位置信息"), make("span", null, "源容器 → 目标容器"));
    const compare = make("div", "location-compare");
    compare.appendChild(locationBox("源位置", app.source, null));
    compare.appendChild(locationBox("目标地点", app.target, app.targetBlock));
    locationSection.append(locHead, compare);
    dom.drawerBody.appendChild(locationSection);

    if (app.activeChange) {
      dom.drawerBody.appendChild(buildActiveChangeSection(app.activeChange));
    }
    if (app.activeTermination) {
      dom.drawerBody.appendChild(buildActiveTerminationSection(app.activeTermination));
    }

    const timelineSection = make("section", "detail-section");
    const timelineHead = make("div", "detail-section-head");
    const events = Array.isArray(app.events) ? [...app.events] : [];
    timelineHead.append(make("h3", null, "事件时间线"), make("span", null, `${events.length} 条记录`));
    timelineSection.appendChild(timelineHead);

    if (!events.length) {
      timelineSection.appendChild(make("p", "muted", "暂时没有事件记录。"));
    } else {
      events.sort((a, b) => {
        const idA = Number(a.id);
        const idB = Number(b.id);
        if (Number.isFinite(idA) && Number.isFinite(idB) && idA !== idB) return idA - idB;
        return String(a.createdAt || "").localeCompare(String(b.createdAt || ""));
      });
      const timeline = make("div", "timeline");
      events.forEach((event) => timeline.appendChild(buildTimelineItem(event)));
      timelineSection.appendChild(timeline);
    }
    dom.drawerBody.appendChild(timelineSection);

    renderDrawerActions(app);
  }

  function detailCell(label, value, mono) {
    const cell = make("div", "detail-cell");
    cell.appendChild(make("span", "detail-label", label));
    const text = make("span", `detail-value${mono ? " mono" : ""}`, textOf(value));
    text.title = textOf(value);
    cell.appendChild(text);
    return cell;
  }

  function locationBox(label, location, targetBlock) {
    const box = make("div", "location-box");
    box.appendChild(make("span", "loc-label", label));
    if (!location) {
      box.appendChild(make("span", "loc-main", "未提供"));
      return box;
    }
    box.appendChild(make("span", "loc-main", `${textOf(location.serverId)} · ${dimensionLabel(location.dimension)}`));
    box.appendChild(make("span", "loc-coords", `X ${location.x} / Y ${location.y} / Z ${location.z}`));
    box.appendChild(make("span", "loc-block", `容器：${containerLabel(location.containerType)}`));
    if (targetBlock) box.appendChild(make("span", "loc-block", `目标方块：${targetBlock}`));
    return box;
  }

  function buildActiveChangeSection(change) {
    const section = make("section", "detail-section");
    const head = make("div", "detail-section-head");
    head.append(make("h3", null, "进行中的变更申请"), statusBadge(change.status));
    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("原目标", locationShort(normalizeLocation(change.oldTarget))));
    grid.appendChild(detailCell("新目标", locationShort(normalizeLocation(change.newTarget))));
    grid.appendChild(detailCell("原数量", textOf(change.oldQuantity)));
    grid.appendChild(detailCell("新数量", textOf(change.newQuantity)));
    grid.appendChild(detailCell("申请时间", formatFullDate(change.requestedAt), true));
    if (change.targetBlock) grid.appendChild(detailCell("目标方块", change.targetBlock));
    section.append(head, grid);
    return section;
  }

  function buildActiveTerminationSection(termination) {
    const section = make("section", "detail-section");
    const head = make("div", "detail-section-head");
    head.append(make("h3", null, "进行中的终止申请"), statusBadge(termination.status));
    const note = make("p", "requirement-text", termination.reason || "未填写原因");
    section.append(head, note);
    return section;
  }

  function buildTimelineItem(event) {
    const item = make("div", "timeline-item");
    const title = make("div", "timeline-title");
    const label = EVENT_LABELS[event.eventType] || event.eventType || "状态更新";
    title.appendChild(make("span", null, label));
    title.appendChild(make("time", null, formatFullDate(event.createdAt)));
    item.appendChild(title);

    const metaParts = [];
    if (event.fromStatus || event.toStatus) {
      metaParts.push(`${event.fromStatus ? statusLabel(event.fromStatus) : "—"} → ${event.toStatus ? statusLabel(event.toStatus) : "—"}`);
    }
    metaParts.push(`${ACTOR_LABELS[event.actorType] || event.actorType || "系统"}${event.actorId ? ` · ${event.actorId}` : ""}`);
    item.appendChild(make("div", "timeline-meta", metaParts.join("　")));

    if (event.detailsJson) {
      const details = document.createElement("details");
      details.className = "timeline-details";
      details.appendChild(make("summary", null, "查看事件数据"));
      details.appendChild(make("pre", null, prettyJson(event.detailsJson)));
      item.appendChild(details);
    }
    return item;
  }

  function renderDrawerActions(app) {
    const status = app.status;
    const addButton = (label, className, handler) => {
      const button = make("button", `btn ${className}`, label);
      button.type = "button";
      button.addEventListener("click", handler);
      dom.drawerActions.appendChild(button);
    };

    if (status === "pending_approval" || status === "approved") {
      addButton("修改申请", "btn-outline", () => openEditModal("patch", app));
      addButton("取消申请", "btn-danger-soft", () => openCancelModal(app));
    } else if (status === "dispatched" || status === "executing") {
      addButton("申请变更", "btn-outline", () => openEditModal("change", app));
      addButton("申请终止", "btn-danger-soft", () => openTerminateModal(app));
    } else if (status === "change_pending") {
      dom.drawerActions.appendChild(make("span", "muted", "变更申请正在等待管理员审核。"));
    } else if (status === "terminating") {
      dom.drawerActions.appendChild(make("span", "muted", "终止申请正在等待管理员处理。"));
    } else if (status === "recycling") {
      dom.drawerActions.appendChild(make("span", "muted", "物品正在回收中，请等待管理员确认结果。"));
    }

    if (!dom.drawerActions.children.length) {
      dom.drawerActions.hidden = true;
    } else {
      dom.drawerActions.hidden = false;
    }
  }

  /* ------------------------------------------------------------------
     Application actions
     ------------------------------------------------------------------ */

  function openEditModal(mode, app) {
    const isChange = mode === "change";
    const body = document.createElement("div");
    body.className = "modal-fields";

    const note = make(
      "p",
      "recovery-note",
      isChange
        ? "变更申请提交后需管理员审批；审批通过前原目标仍然有效。"
        : "直接修改适用于待审批或已批准申请，保存后立即生效。"
    );
    body.appendChild(note);

    const quantityField = buildField("申请数量", "number");
    quantityField.input.min = "1";
    quantityField.input.step = "1";
    quantityField.input.value = String(app.quantity || 1);
    body.appendChild(quantityField.field);

    const target = normalizeLocation(app.target) || normalizeLocation({}) || {};
    const locationFields = buildLocationFields("新的目标地点", target);
    body.appendChild(locationFields.wrap);

    const blockField = buildField("目标方块（可选）", "text");
    blockField.input.maxLength = 128;
    blockField.input.placeholder = "minecraft:chest";
    blockField.input.value = app.targetBlock || "";
    body.appendChild(blockField.field);

    openModal({
      title: isChange ? "申请变更配送" : "修改申请信息",
      description: isChange ? "填写新的目标地点与数量，提交后等待审批。" : "确认后将立即更新申请内容。",
      body,
      confirmText: isChange ? "提交变更" : "保存修改",
      onConfirm: async (setError) => {
        const quantity = Number(quantityField.input.value);
        if (!Number.isInteger(quantity) || quantity < 1) {
          setError("数量必须是大于 0 的整数");
          return false;
        }
        const newTarget = locationFields.read();
        if (!newTarget) {
          setError("请完整填写目标服务器、维度、坐标与容器类型");
          return false;
        }
        const targetBlock = blockField.input.value.trim() || null;

        if (isChange) {
          await apiFetch(`/api/applications/${encodeURIComponent(app.id)}/change`, {
            method: "POST",
            body: {
              gameId: app.gameId || state.currentGameId,
              newTarget,
              newQuantity: quantity,
              targetBlock
            }
          });
          showToast("变更申请已提交，等待管理员审批", "success");
        } else {
          await apiFetch(`/api/applications/${encodeURIComponent(app.id)}`, {
            method: "PATCH",
            body: {
              gameId: app.gameId || state.currentGameId,
              target: newTarget,
              quantity,
              targetBlock
            }
          });
          showToast("申请信息已更新", "success");
        }
        await loadApplications({ silent: true });
        await refreshDetailSoon(app.id);
        return true;
      }
    });
  }

  function openCancelModal(app) {
    const body = document.createElement("div");
    body.appendChild(make("p", "requirement-text", "取消后将无法恢复该申请。如果已经进入执行阶段，请改用“申请终止”。"));
    openModal({
      title: "取消这条申请？",
      description: `单号 #${app.id} · ${app.itemDisplayName}`,
      body,
      confirmText: "确认取消",
      danger: true,
      onConfirm: async () => {
        await apiFetch(`/api/applications/${encodeURIComponent(app.id)}/cancel`, {
          method: "POST",
          body: { gameId: app.gameId || state.currentGameId }
        });
        showToast("申请已取消", "success");
        await loadApplications({ silent: true });
        await refreshDetailSoon(app.id);
        return true;
      }
    });
  }

  function openTerminateModal(app) {
    const body = document.createElement("div");
    body.className = "modal-fields";
    const note = make("p", "recovery-note", "终止申请会交给管理员审核。已搬运的物品可能会进入回收流程，请说明原因以便处理。");
    const field = buildField("终止原因", "textarea");
    field.input.rows = 4;
    field.input.maxLength = 1000;
    field.input.placeholder = "例如：目标位置变更，需终止本次配送…";
    field.field.classList.add("span-2");
    body.append(note, field.field);

    openModal({
      title: "申请终止配送",
      description: `单号 #${app.id} · ${app.itemDisplayName}`,
      body,
      confirmText: "提交终止申请",
      danger: true,
      onConfirm: async (setError) => {
        const reason = field.input.value.trim();
        if (!reason) {
          setError("请填写终止原因");
          return false;
        }
        await apiFetch(`/api/applications/${encodeURIComponent(app.id)}/terminate`, {
          method: "POST",
          body: { gameId: app.gameId || state.currentGameId, reason }
        });
        showToast("终止申请已提交，等待管理员处理", "success");
        await loadApplications({ silent: true });
        await refreshDetailSoon(app.id);
        return true;
      }
    });
  }

  async function refreshDetailSoon(id) {
    if (!dom.drawerRoot.hidden && state.currentApplication && state.currentApplication.id === id) {
      await openApplicationDetail(id, state.currentApplication);
    }
  }

  function buildField(labelText, type) {
    const field = make("div", "field");
    const label = make("label", null, labelText);
    const input = document.createElement(type === "textarea" ? "textarea" : "input");
    if (type === "textarea") {
      input.className = "textarea";
    } else {
      input.className = "input";
      input.type = type;
    }
    field.append(label, input);
    return { field, input, label };
  }

  function buildLocationFields(title, location) {
    const wrap = make("div", "field");
    wrap.appendChild(make("span", "field-label", title));
    const grid = make("div", "field-grid");
    wrap.appendChild(grid);

    const serverField = buildField("服务器 ID", "text");
    serverField.input.value = location.serverId || "";
    serverField.input.placeholder = "例如 survival";
    grid.appendChild(serverField.field);

    const dimensionField = make("div", "field");
    dimensionField.appendChild(make("label", null, "维度"));
    const dimension = document.createElement("select");
    dimension.className = "select";
    [
      ["minecraft:overworld", "主世界 · Overworld"],
      ["minecraft:the_nether", "下界 · Nether"],
      ["minecraft:the_end", "末地 · End"]
    ].forEach(([value, label]) => {
      const option = document.createElement("option");
      option.value = value;
      option.textContent = label;
      dimension.appendChild(option);
    });
    dimension.value = location.dimension || "minecraft:overworld";
    dimensionField.appendChild(dimension);
    grid.appendChild(dimensionField);

    const coordsField = make("div", "field span-2");
    coordsField.appendChild(make("span", "field-label", "容器坐标"));
    const coords = make("div", "coord-grid");
    const coordinateInputs = {};
    ["x", "y", "z"].forEach((axis) => {
      const input = document.createElement("input");
      input.className = "input";
      input.type = "number";
      input.step = "1";
      input.placeholder = axis.toUpperCase();
      input.setAttribute("aria-label", `目标位置 ${axis.toUpperCase()}`);
      input.value = location[axis] ?? "";
      coordinateInputs[axis] = input;
      coords.appendChild(input);
    });
    coordsField.appendChild(coords);
    grid.appendChild(coordsField);

    const containerField = make("div", "field span-2");
    containerField.appendChild(make("label", null, "容器类型"));
    const container = document.createElement("select");
    container.className = "select";
    [
      ["chest", "箱子 · Chest"],
      ["double_chest", "大箱子 · Double Chest"],
      ["barrel", "木桶 · Barrel"],
      ["shulker_box", "潜影盒 · Shulker Box"],
      ["hopper", "漏斗 · Hopper"]
    ].forEach(([value, label]) => {
      const option = document.createElement("option");
      option.value = value;
      option.textContent = label;
      container.appendChild(option);
    });
    container.value = location.containerType || "chest";
    containerField.appendChild(container);
    grid.appendChild(containerField);

    return {
      wrap,
      read() {
        const serverId = serverField.input.value.trim();
        const x = Number(coordinateInputs.x.value);
        const y = Number(coordinateInputs.y.value);
        const z = Number(coordinateInputs.z.value);
        if (!serverId || !dimension.value || !container.value) return null;
        if (![x, y, z].every((value) => Number.isInteger(value))) return null;
        return { serverId, dimension: dimension.value, x, y, z, containerType: container.value };
      }
    };
  }

  /* ------------------------------------------------------------------
     Modal
     ------------------------------------------------------------------ */

  function openModal(options) {
    closeModal();
    const layer = make("div", "modal-layer");
    const backdrop = make("div", "modal-backdrop");
    backdrop.addEventListener("click", closeModal);

    const panel = make("div", "modal-panel");
    panel.setAttribute("role", "dialog");
    panel.setAttribute("aria-modal", "true");

    const head = make("div", "modal-head");
    const titleWrap = make("div");
    titleWrap.appendChild(make("h3", null, options.title || "操作确认"));
    if (options.description) titleWrap.appendChild(make("p", null, options.description));
    const closeButton = make("button", "icon-btn", "✕");
    closeButton.type = "button";
    closeButton.setAttribute("aria-label", "关闭对话框");
    closeButton.addEventListener("click", closeModal);
    head.append(titleWrap, closeButton);

    const body = make("div", "modal-body");
    if (options.body) body.appendChild(options.body);
    const inlineError = make("p", "modal-error");
    inlineError.setAttribute("role", "alert");
    body.appendChild(inlineError);

    const foot = make("div", "modal-foot");
    const cancelButton = make("button", "btn btn-ghost", "取消");
    cancelButton.type = "button";
    cancelButton.addEventListener("click", closeModal);
    const confirmButton = make("button", `btn ${options.danger ? "btn-danger" : "btn-primary"}`, options.confirmText || "确认");
    confirmButton.type = "button";
    foot.append(cancelButton, confirmButton);

    panel.append(head, body, foot);
    layer.append(backdrop, panel);
    dom.modalRoot.appendChild(layer);
    syncScrollLock();

    const setError = (message) => { inlineError.textContent = message || ""; };
    confirmButton.addEventListener("click", async () => {
      setError("");
      setBusy(confirmButton, true, "处理中…");
      cancelButton.disabled = true;
      try {
        const result = await options.onConfirm(setError);
        if (result !== false) closeModal();
      } catch (error) {
        setError(error.message || "操作失败，请稍后重试");
        showToast(error.message || "操作失败", "error");
      } finally {
        if (confirmButton.isConnected) setBusy(confirmButton, false);
        if (cancelButton.isConnected) cancelButton.disabled = false;
      }
    });

    const focusTarget = body.querySelector("input, textarea, select");
    window.setTimeout(() => {
      if (focusTarget) focusTarget.focus();
      else confirmButton.focus();
    }, 30);
  }

  function closeModal() {
    clear(dom.modalRoot);
    syncScrollLock();
  }
})();
