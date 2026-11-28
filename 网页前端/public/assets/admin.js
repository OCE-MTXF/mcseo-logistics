(() => {
  "use strict";

  const CSRF_KEY = "csrfToken";
  const USER_KEY = "adminUsername";
  const EXPIRES_KEY = "adminExpiresAt";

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
    execution_failed: "执行失败",
    awaiting_bot: "等待代理确认",
    pending: "待处理",
    open: "待处理",
    requested: "待处理",
    confirmed: "已确认",
    queued: "排队中",
    processing: "处理中",
    delivered: "已投递",
    claimed: "已领取",
    acknowledged: "已确认",
    dead: "死信",
    dead_letter: "死信",
    failed: "失败",
    retrying: "重试中",
    resolved: "已核销",
    recovered: "已回收",
    online: "在线",
    offline: "离线",
    degraded: "异常",
    allow: "白名单",
    deny: "黑名单",
    inherit: "默认",
    success: "成功"
  };

  const STATUS_CLASS = {
    pending: "status-pending_approval",
    open: "status-open",
    requested: "status-pending_approval",
    confirmed: "status-completed",
    queued: "status-queued",
    processing: "status-processing",
    delivered: "status-completed",
    claimed: "status-processing",
    acknowledged: "status-completed",
    dead: "status-dead",
    dead_letter: "status-dead",
    failed: "status-failed",
    retrying: "status-pending",
    resolved: "status-resolved",
    recovered: "status-completed",
    online: "status-online",
    offline: "status-offline",
    degraded: "status-pending_approval",
    allow: "status-allowed",
    deny: "status-denied",
    inherit: "status-unknown",
    success: "status-success",
    awaiting_bot: "status-processing"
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

  const QUEUE_TYPE_LABELS = {
    transport: "配送",
    retarget: "改址",
    stop: "停止",
    recovery: "回收",
    dispatch: "下发"
  };

  const ACTOR_LABELS = {
    admin: "管理员",
    player: "玩家",
    game: "游戏内",
    bot: "游戏服代理",
    system: "系统",
    applicant: "申请人"
  };

  const ALERT_LEVEL_LABELS = {
    info: "提示",
    warning: "警告",
    error: "错误",
    critical: "严重"
  };

  const SECTION_TITLES = {
    workbench: "审批工作台",
    recoveries: "回收与挂账",
    queue: "消息队列",
    storage: "储量",
    servers: "服务器",
    items: "物品复核",
    audits: "审计日志"
  };

  const state = {
    csrf: "",
    username: "管理员",
    expiresAt: "",
    isLoggedIn: false,
    section: "workbench",
    workTab: "applications",
    workSearch: "",
    workStatus: "",
    applications: [],
    changes: [],
    terminations: [],
    recoveries: [],
    discrepancies: [],
    queueStats: {},
    queueMessages: [],
    queueFilter: "",
    storageRows: [],
    storageServer: "",
    servers: [],
    adminItems: [],
    audits: [],
    alerts: [],
    itemSearch: "",
    itemFilter: "",
    itemsVisible: 50,
    auditSearch: "",
    workbenchLoaded: false,
    itemCatalogLoaded: false,
    loadingItemCatalog: false,
    loading: {},
    errors: {},
    lastWorkbenchRefresh: null,
    currentApp: null,
    sse: null,
    sseRefreshTimer: null,
    autoTimer: null,
    loginBusy: false
  };

  const $ = (id) => document.getElementById(id);
  const dom = {};

  document.addEventListener("DOMContentLoaded", init);

  function init() {
    cacheDom();
    bindEvents();
    restoreSession();
    state.autoTimer = window.setInterval(() => {
      if (!state.isLoggedIn || document.visibilityState !== "visible") return;
      if (dom.modalRoot.firstElementChild) return;
      loadSection(state.section, { silent: true, force: true });
    }, 30000);
  }

  function cacheDom() {
    [
      "loginView", "loginForm", "loginUsername", "loginPassword", "loginError", "loginSubmit",
      "togglePassword", "adminShell", "adminSidebar", "sidebarScrim", "mobileMenuBtn",
      "topbarTitle", "refreshSection", "alertsButton", "alertsPopover", "alertCount", "alertsMeta",
      "alertsList", "topbarUser", "topbarAvatar", "topbarUsername", "sidebarAvatar", "sidebarUsername",
      "logoutButton", "sseStatus", "navWorkbenchCount", "adminContent",
      "statPending", "statChanges", "statTerminations", "statActive",
      "tabApplicationsCount", "tabChangesCount", "tabTerminationsCount",
      "workStatusFilter", "workSearch", "workbenchMeta", "workTable",
      "recoveryStatTotal", "recoveryStatOpen", "discrepancyStatTotal", "discrepancyStatOpen",
      "recoveryPanelCount", "discrepancyPanelCount", "recoveriesTable", "discrepanciesTable",
      "queueStatusFilter", "refreshQueue", "queueStats", "queueTypeStrip", "queuePanelCount", "queueTable",
      "storageServer", "refreshStorage", "storageSummary", "storagePanelCount", "storageTable",
      "refreshServers", "serverGrid", "parseForm", "parseServer", "parseDimension", "parseX",
      "parseY", "parseZ", "parseRadius", "parseSubmit", "parseResult", "itemsTable",
      "itemReviewSearch", "itemFilterSelect", "refreshItems", "itemsPanelCount", "itemsFootMeta",
      "itemsLoadMore", "auditSearch", "refreshAudits", "auditsPanelCount", "auditsTable",
      "adminDrawerRoot", "adminDrawerTitle", "adminDrawerSub", "adminDrawerBody", "adminDrawerActions",
      "modalRoot", "toastStack"
    ].forEach((id) => { dom[id] = $(id); });
  }

  function bindEvents() {
    dom.loginForm.addEventListener("submit", handleLogin);
    dom.togglePassword.addEventListener("click", togglePasswordVisibility);

    document.querySelectorAll(".sidebar-nav [data-section]").forEach((button) => {
      button.addEventListener("click", () => {
        setSection(button.dataset.section);
        closeMobileNav();
      });
    });

    document.querySelectorAll("[data-worktab]").forEach((button) => {
      button.addEventListener("click", () => setWorkTab(button.dataset.worktab));
    });

    dom.workSearch.addEventListener("input", () => {
      state.workSearch = dom.workSearch.value.trim().toLowerCase();
      renderWorkTable();
    });
    dom.workStatusFilter.addEventListener("change", () => {
      state.workStatus = dom.workStatusFilter.value;
      renderWorkTable();
    });

    dom.refreshSection.addEventListener("click", () => {
      loadSection(state.section, { force: true });
      loadAlerts();
    });

    dom.mobileMenuBtn.addEventListener("click", openMobileNav);
    dom.sidebarScrim.addEventListener("click", closeMobileNav);

    dom.logoutButton.addEventListener("click", handleLogout);
    dom.topbarUser.addEventListener("click", openAccountModal);

    dom.alertsButton.addEventListener("click", (event) => {
      event.stopPropagation();
      const willOpen = dom.alertsPopover.hidden;
      dom.alertsPopover.hidden = !willOpen;
      dom.alertsButton.setAttribute("aria-expanded", willOpen ? "true" : "false");
      if (willOpen) loadAlerts();
    });
    document.addEventListener("click", (event) => {
      if (dom.alertsPopover.hidden) return;
      if (dom.alertsPopover.contains(event.target) || dom.alertsButton.contains(event.target)) return;
      dom.alertsPopover.hidden = true;
      dom.alertsButton.setAttribute("aria-expanded", "false");
    });

    [dom.recoveriesTable, dom.discrepanciesTable].forEach((container) => {
      if (!container) return;
    });

    dom.refreshQueue.addEventListener("click", () => loadQueue({ force: true }));
    dom.queueStatusFilter.addEventListener("change", () => {
      state.queueFilter = dom.queueStatusFilter.value;
      renderQueueTable();
    });

    dom.refreshStorage.addEventListener("click", () => loadStorage({ force: true }));
    dom.storageServer.addEventListener("change", () => {
      state.storageServer = dom.storageServer.value;
      renderStorage();
    });

    dom.refreshServers.addEventListener("click", () => loadServers({ force: true }));
    dom.parseForm.addEventListener("submit", handleParseSubmit);

    dom.itemReviewSearch.addEventListener("input", () => {
      state.itemSearch = dom.itemReviewSearch.value.trim().toLowerCase();
      state.itemsVisible = 50;
      renderAdminItems();
    });
    dom.itemFilterSelect.addEventListener("change", () => {
      state.itemFilter = dom.itemFilterSelect.value;
      state.itemsVisible = 50;
      renderAdminItems();
    });
    dom.refreshItems.addEventListener("click", () => loadAdminItems({ force: true }));
    dom.itemsLoadMore.addEventListener("click", () => {
      state.itemsVisible += 50;
      renderAdminItems();
    });

    dom.auditSearch.addEventListener("input", () => {
      state.auditSearch = dom.auditSearch.value.trim().toLowerCase();
      renderAudits();
    });
    dom.refreshAudits.addEventListener("click", () => loadAudits({ force: true }));

    dom.adminDrawerRoot.querySelectorAll("[data-admin-drawer-close]").forEach((node) => {
      node.addEventListener("click", closeAdminDrawer);
    });

    document.addEventListener("keydown", (event) => {
      if (event.key !== "Escape") return;
      if (dom.modalRoot.firstElementChild) {
        closeModal();
      } else if (!dom.adminDrawerRoot.hidden) {
        closeAdminDrawer();
      } else if (dom.alertsPopover && !dom.alertsPopover.hidden) {
        dom.alertsPopover.hidden = true;
        dom.alertsButton.setAttribute("aria-expanded", "false");
      } else {
        closeMobileNav();
      }
    });
  }

  /* ------------------------------------------------------------------
     Session and authentication
     ------------------------------------------------------------------ */

  function restoreSession() {
    let csrf = "";
    let username = "管理员";
    let expiresAt = "";
    try {
      csrf = sessionStorage.getItem(CSRF_KEY) || "";
      username = sessionStorage.getItem(USER_KEY) || "管理员";
      expiresAt = sessionStorage.getItem(EXPIRES_KEY) || "";
    } catch (_) {
      csrf = "";
    }

    if (csrf && expiresAt && new Date(expiresAt).getTime() <= Date.now()) {
      clearLocalSession();
      showLogin("登录会话已过期，请重新登录");
      return;
    }

    if (!csrf) {
      showLogin();
      return;
    }

    state.csrf = csrf;
    state.username = username;
    state.expiresAt = expiresAt;
    enterConsole({ restored: true });
  }

  async function handleLogin(event) {
    event.preventDefault();
    if (state.loginBusy) return;
    dom.loginError.classList.remove("visible");
    dom.loginError.textContent = "";

    const username = dom.loginUsername.value.trim();
    const password = dom.loginPassword.value;
    if (!username || !password) {
      showLoginError("请填写管理员账号与密码");
      return;
    }

    state.loginBusy = true;
    setBusy(dom.loginSubmit, true, "正在验证…");
    try {
      const payload = await apiFetch("/api/admin/login", {
        method: "POST",
        body: { username, password },
        admin: false,
        noAuthRedirect: true
      });
      const data = unwrap(payload) || {};
      const csrf = data.csrfToken || data.CsrfToken || data.csrf_token || data.token || "";
      if (!csrf) throw new Error("登录响应缺少安全令牌，请联系管理员");

      state.csrf = csrf;
      state.username = data.username || username;
      state.expiresAt = data.expiresAt || data.expires_at || "";
      try {
        sessionStorage.setItem(CSRF_KEY, state.csrf);
        sessionStorage.setItem(USER_KEY, state.username);
        if (state.expiresAt) sessionStorage.setItem(EXPIRES_KEY, state.expiresAt);
      } catch (_) {
        // The session remains usable for this page even when storage is unavailable.
      }
      dom.loginPassword.value = "";
      enterConsole({ restored: false });
    } catch (error) {
      showLoginError(error.message || "登录失败，请检查账号与密码");
    } finally {
      state.loginBusy = false;
      setBusy(dom.loginSubmit, false);
    }
  }

  function showLoginError(message) {
    dom.loginError.textContent = message;
    dom.loginError.classList.add("visible");
  }

  function togglePasswordVisibility() {
    const isPassword = dom.loginPassword.type === "password";
    dom.loginPassword.type = isPassword ? "text" : "password";
    dom.togglePassword.textContent = isPassword ? "◎" : "◉";
    dom.togglePassword.setAttribute("aria-label", isPassword ? "隐藏密码" : "显示密码");
  }

  function enterConsole(options = {}) {
    state.isLoggedIn = true;
    dom.loginView.hidden = true;
    dom.adminShell.hidden = false;
    updateUserChrome();
    setSection("workbench");
    ensureItemCatalog();
    startSSE();
    loadAlerts();
    if (options.restored) {
      showToast("已恢复管理员会话", "info", 2200);
    } else {
      showToast(`欢迎回来，${state.username}`, "success");
    }
  }

  function showLogin(message) {
    state.isLoggedIn = false;
    closeSSE();
    dom.adminShell.hidden = true;
    dom.loginView.hidden = false;
    dom.alertsPopover.hidden = true;
    closeAdminDrawer();
    closeModal();
    if (message) showLoginError(message);
    window.setTimeout(() => {
      if (!dom.loginView.hidden) dom.loginUsername.focus();
    }, 50);
  }

  function clearLocalSession() {
    state.csrf = "";
    state.username = "管理员";
    state.expiresAt = "";
    try {
      sessionStorage.removeItem(CSRF_KEY);
      sessionStorage.removeItem(USER_KEY);
      sessionStorage.removeItem(EXPIRES_KEY);
    } catch (_) {
      // Ignore storage failures.
    }
  }

  function handleUnauthorized() {
    if (!state.isLoggedIn) return;
    clearLocalSession();
    showLogin("登录状态已失效，请重新登录");
  }

  async function handleLogout() {
    const button = dom.logoutButton;
    button.disabled = true;
    try {
      await apiFetch("/api/admin/logout", { method: "POST", noAuthRedirect: true });
    } catch (_) {
      // Clear the local session even if the server is temporarily unreachable.
    } finally {
      button.disabled = false;
      clearLocalSession();
      showLogin();
      showToast("已退出管理后台", "success");
    }
  }

  function updateUserChrome() {
    const initial = Array.from(state.username || "A")[0]?.toUpperCase() || "A";
    dom.sidebarUsername.textContent = state.username;
    dom.topbarUsername.textContent = state.username;
    dom.sidebarAvatar.textContent = initial;
    dom.topbarAvatar.textContent = initial;
  }

  function openAccountModal() {
    if (!state.isLoggedIn) return;
    const body = document.createElement("div");
    body.className = "detail-grid";
    body.appendChild(detailCell("当前账号", state.username));
    body.appendChild(detailCell("会话有效期", state.expiresAt ? formatFullDate(state.expiresAt) : "由服务器 Cookie 决定"));
    body.appendChild(detailCell("安全机制", "同源 Cookie + CSRF Token"));
    body.appendChild(detailCell("连接状态", dom.sseStatus.textContent || "—"));
    openModal({
      title: "当前管理员会话",
      description: "账号信息与本次登录状态",
      body,
      cancelText: "关闭",
      showConfirm: false
    });
  }

  /* ------------------------------------------------------------------
     API and SSE
     ------------------------------------------------------------------ */

  async function apiFetch(path, options = {}) {
    const method = options.method || "GET";
    const admin = options.admin !== false;
    const headers = { Accept: "application/json", ...(options.headers || {}) };
    const init = { method, headers, credentials: "same-origin" };

    if (options.body !== undefined && options.body !== null) {
      headers["Content-Type"] = "application/json";
      init.body = typeof options.body === "string" ? options.body : JSON.stringify(options.body);
    }

    const mutating = !["GET", "HEAD", "OPTIONS"].includes(method.toUpperCase());
    if (admin && mutating) {
      if (!state.csrf) {
        handleUnauthorized();
        throw new Error("登录状态已失效，请重新登录");
      }
      headers["X-CSRF-Token"] = state.csrf;
    }

    let response;
    try {
      response = await fetch(path, init);
    } catch (_) {
      throw new Error("无法连接物流服务，请检查网络后重试");
    }

    const raw = await response.text();
    let payload = null;
    if (raw) {
      try {
        payload = JSON.parse(raw);
      } catch (_) {
        payload = raw;
      }
    }

    if (response.status === 401 && admin && !options.noAuthRedirect) {
      handleUnauthorized();
      throw new Error("登录状态已失效，请重新登录");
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
    for (const key of ["items", "applications", "servers", "messages", "audits", "results", "list", "rows", "records"]) {
      if (Array.isArray(value[key])) return value[key];
    }
    return [];
  }

  function errorMessage(payload, status) {
    if (payload && typeof payload === "object") {
      if (typeof payload.message === "string" && payload.message) return payload.message;
      if (typeof payload.error === "string" && payload.error) return payload.error;
      if (payload.error && typeof payload.error === "object" && typeof payload.error.message === "string") {
        return payload.error.message;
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
    if (status === 409) return "记录已被其他人更新，请刷新后重试";
    if (status >= 500) return "服务暂时不可用，请稍后重试";
    return "请求失败，请稍后重试";
  }

  function startSSE() {
    closeSSE();
    if (typeof EventSource === "undefined") {
      dom.sseStatus.textContent = "不支持";
      return;
    }
    try {
      const source = new EventSource("/api/admin/events", { withCredentials: true });
      state.sse = source;
      dom.sseStatus.textContent = "连接中";
      source.onopen = () => {
        dom.sseStatus.textContent = "已连接";
      };
      source.onerror = () => {
        dom.sseStatus.textContent = "重连中";
      };
      source.onmessage = () => scheduleSseRefresh();
      source.addEventListener("stats", handleSseStats);
      ["refresh", "updated", "application.updated", "application.created", "application.approved",
        "change.created", "termination.created", "queue.updated", "alert.created"].forEach((eventName) => {
        source.addEventListener(eventName, () => {
          scheduleSseRefresh();
          if (eventName === "alert.created" || eventName.startsWith("alert")) loadAlerts();
        });
      });
    } catch (_) {
      dom.sseStatus.textContent = "不可用";
      state.sse = null;
    }
  }

  function closeSSE() {
    if (state.sse) {
      state.sse.close();
      state.sse = null;
    }
    if (state.sseRefreshTimer) {
      clearTimeout(state.sseRefreshTimer);
      state.sseRefreshTimer = null;
    }
    dom.sseStatus.textContent = "未连接";
  }

  function handleSseStats(event) {
    if (!state.isLoggedIn) return;
    dom.sseStatus.textContent = "已连接";
    let payload;
    try {
      payload = JSON.parse(event.data);
    } catch (_) {
      return;
    }
    if (!payload || typeof payload !== "object") return;

    if (Number.isFinite(Number(payload.alerts))) {
      const count = Number(payload.alerts);
      dom.alertCount.textContent = String(count);
      dom.alertCount.classList.toggle("visible", count > 0);
    }

    if (payload.stats && typeof payload.stats === "object") {
      state.queueStats = normalizeQueueStats(payload.stats, state.queueMessages);
      if (state.section === "queue") renderQueueStats();
    }

    if (Array.isArray(payload.servers) && payload.servers.length && state.servers.length) {
      let changed = false;
      payload.servers.forEach((incoming) => {
        if (!incoming || !incoming.id) return;
        const server = state.servers.find((entry) => entry.id === incoming.id);
        if (!server) return;
        if (server.status !== incoming.status || server.lastSeenAt !== incoming.lastSeenAt) {
          server.status = incoming.status;
          server.lastSeenAt = incoming.lastSeenAt;
          changed = true;
        }
      });
      if (changed && state.section === "servers") renderServers();
    }
  }

  function scheduleSseRefresh() {
    if (state.sseRefreshTimer) clearTimeout(state.sseRefreshTimer);
    dom.sseStatus.textContent = "有新事件";
    state.sseRefreshTimer = window.setTimeout(() => {
      state.sseRefreshTimer = null;
      if (!state.isLoggedIn) return;
      loadSection(state.section, { silent: true, force: true });
      loadAlerts();
      window.setTimeout(() => {
        if (state.sse && state.sse.readyState === EventSource.OPEN) dom.sseStatus.textContent = "已连接";
      }, 1200);
    }, 700);
  }

  /* ------------------------------------------------------------------
     Navigation and section loading
     ------------------------------------------------------------------ */

  function setSection(section) {
    if (!SECTION_TITLES[section]) section = "workbench";
    state.section = section;
    dom.topbarTitle.textContent = SECTION_TITLES[section];
    document.title = `${SECTION_TITLES[section]} · mcseo全物品物流系统`;
    document.querySelectorAll(".sidebar-nav [data-section]").forEach((button) => {
      button.classList.toggle("active", button.dataset.section === section);
    });
    document.querySelectorAll("[data-panel]").forEach((panel) => {
      panel.hidden = panel.dataset.panel !== section;
    });
    dom.alertsPopover.hidden = true;
    loadSection(section);
  }

  function loadSection(section, options = {}) {
    const force = options.force === true;
    const silent = options.silent === true;
    if (state.loading[section] && !force) return Promise.resolve();

    switch (section) {
      case "workbench":
        return loadWorkbench(options);
      case "recoveries":
        return loadRecoveries(options);
      case "queue":
        return loadQueue(options);
      case "storage":
        return loadStorage(options);
      case "servers":
        return loadServers(options);
      case "items":
        return loadAdminItems(options);
      case "audits":
        return loadAudits(options);
      default:
        return Promise.resolve();
    }
  }

  function openMobileNav() {
    dom.adminSidebar.classList.add("open");
    dom.sidebarScrim.classList.add("visible");
  }

  function closeMobileNav() {
    dom.adminSidebar.classList.remove("open");
    dom.sidebarScrim.classList.remove("visible");
  }

  /* ------------------------------------------------------------------
     Workbench
     ------------------------------------------------------------------ */

  const APPLICATION_STATUSES = [
    "pending_approval", "approved", "dispatched", "executing", "completed", "rejected",
    "cancelled", "change_pending", "terminating", "recycling", "terminated", "execution_failed"
  ];

  const CHANGE_STATUSES = ["pending", "pending_approval", "awaiting_bot", "approved", "rejected", "cancelled"];
  const TERMINATION_STATUSES = ["pending", "pending_approval", "approved", "rejected", "cancelled"];

  async function loadWorkbench(options = {}) {
    const silent = options.silent === true;
    if (state.loading.workbench) return;
    state.loading.workbench = true;
    state.errors.workbench = "";
    if (!silent || !state.workbenchLoaded) renderWorkbenchLoading();

    const results = await Promise.allSettled([
      apiFetch("/api/admin/applications"),
      apiFetch("/api/admin/changes"),
      apiFetch("/api/admin/terminations")
    ]);

    if (results[0].status === "fulfilled") {
      state.applications = extractList(results[0].value, ["applications"]).map(normalizeApplication);
      state.errors.applications = "";
    } else {
      state.errors.applications = results[0].reason?.message || "申请列表加载失败";
    }

    if (results[1].status === "fulfilled") {
      state.changes = extractList(results[1].value, ["changes"]).map(normalizeChange);
      state.errors.changes = "";
    } else {
      state.errors.changes = results[1].reason?.message || "变更列表加载失败";
    }

    if (results[2].status === "fulfilled") {
      state.terminations = extractList(results[2].value, ["terminations"]).map(normalizeTermination);
      state.errors.terminations = "";
    } else {
      state.errors.terminations = results[2].reason?.message || "终止列表加载失败";
    }

    state.workbenchLoaded = true;
    state.loading.workbench = false;
    state.lastWorkbenchRefresh = new Date();
    renderWorkbenchStats();
    renderWorkTablesIfVisible();
    renderWorkTable();
    populateWorkStatusOptions();
    loadAlerts();
  }

  function renderWorkbenchLoading() {
    renderTableLoading(dom.workTable, 8, "正在加载审批数据…");
    dom.workbenchMeta.textContent = "加载中…";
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

  function normalizeChange(change) {
    if (!change || typeof change !== "object") return {};
    return {
      ...change,
      id: change.id || change.changeId || "",
      applicationId: change.applicationId || change.application_id || "",
      oldTarget: normalizeLocation(change.oldTarget),
      newTarget: normalizeLocation(change.newTarget),
      oldQuantity: change.oldQuantity ?? change.old_quantity ?? null,
      newQuantity: change.newQuantity ?? change.new_quantity ?? null,
      status: change.status || "pending",
      rejectReason: change.rejectReason || change.rejectionReason || "",
      requestedAt: change.requestedAt || change.createdAt || ""
    };
  }

  function normalizeTermination(termination) {
    if (!termination || typeof termination !== "object") return {};
    return {
      ...termination,
      id: termination.id || termination.terminationId || "",
      applicationId: termination.applicationId || termination.application_id || "",
      reason: termination.reason || "",
      requestedByType: termination.requestedByType || termination.requested_by_type || "player",
      status: termination.status || "pending",
      stage: termination.stage || "",
      createdAt: termination.createdAt || termination.requestedAt || ""
    };
  }

  function renderWorkbenchStats() {
    const pendingApps = state.applications.filter((app) => app.status === "pending_approval").length;
    const pendingChanges = state.changes.filter((item) => isPending(item.status)).length;
    const pendingTerminations = state.terminations.filter((item) => isPending(item.status)).length;
    const activeApps = state.applications.filter((app) =>
      ["approved", "dispatched", "executing", "change_pending", "terminating", "recycling"].includes(app.status)
    ).length;

    dom.statPending.textContent = String(pendingApps);
    dom.statChanges.textContent = String(pendingChanges);
    dom.statTerminations.textContent = String(pendingTerminations);
    dom.statActive.textContent = String(activeApps);

    dom.tabApplicationsCount.textContent = String(state.applications.length);
    dom.tabChangesCount.textContent = String(state.changes.length);
    dom.tabTerminationsCount.textContent = String(state.terminations.length);
    dom.navWorkbenchCount.textContent = String(pendingApps + pendingChanges + pendingTerminations);
  }

  function populateWorkStatusOptions() {
    const statuses = state.workTab === "applications"
      ? APPLICATION_STATUSES
      : state.workTab === "changes"
        ? CHANGE_STATUSES
        : TERMINATION_STATUSES;
    const previous = dom.workStatusFilter.value;
    clear(dom.workStatusFilter);
    dom.workStatusFilter.appendChild(optionElement("", "全部状态"));
    statuses.forEach((status) => {
      dom.workStatusFilter.appendChild(optionElement(status, statusLabel(status)));
    });
    if (statuses.includes(previous)) {
      dom.workStatusFilter.value = previous;
      state.workStatus = previous;
    } else {
      dom.workStatusFilter.value = "";
      state.workStatus = "";
    }
  }

  function setWorkTab(tab) {
    if (!["applications", "changes", "terminations"].includes(tab)) return;
    state.workTab = tab;
    state.workStatus = "";
    document.querySelectorAll("[data-worktab]").forEach((button) => {
      button.classList.toggle("active", button.dataset.worktab === tab);
      button.setAttribute("aria-selected", button.dataset.worktab === tab ? "true" : "false");
    });
    populateWorkStatusOptions();
    renderWorkTable();
  }

  function renderWorkTablesIfVisible() {
    if (state.section === "workbench" && state.workTab !== "applications") return;
  }

  function renderWorkTable() {
    if (!state.workbenchLoaded) return;
    clear(dom.workTable);

    const error = state.errors[state.workTab === "applications" ? "applications" : state.workTab];
    if (error) {
      renderTableError(dom.workTable, error, () => loadWorkbench({ force: true }));
      dom.workbenchMeta.textContent = "读取失败";
      return;
    }

    if (state.workTab === "applications") {
      renderApplicationsTable();
    } else if (state.workTab === "changes") {
      renderChangesTable();
    } else {
      renderTerminationsTable();
    }
  }

  function renderApplicationsTable() {
    let rows = state.applications.slice();
    if (state.workStatus) rows = rows.filter((app) => app.status === state.workStatus);
    if (state.workSearch) {
      rows = rows.filter((app) => matches(app, [
        app.id, app.gameId, app.itemDisplayName, app.itemId, app.requirement, app.status,
        statusLabel(app.status), app.target?.serverId
      ], state.workSearch));
    }

    updateWorkbenchMeta(rows.length, state.applications.length);
    if (!rows.length) {
      renderTableEmpty(dom.workTable, "没有符合条件的申请", "调整筛选条件，或等待新的物品预定。");
      return;
    }

    const table = createTable([
      "申请单号", "游戏 ID", "物品", "数量", "状态", "目标地点", "更新时间", "操作"
    ]);
    rows.forEach((app) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(app.id)}`, app.id, "mono", app.id));
      tr.appendChild(tdText(app.gameId || "—", "nowrap"));
      tr.appendChild(cellStack(app.itemDisplayName || "未知物品", app.itemId || "", "cell-item"));
      tr.appendChild(tdText(`× ${formatNumber(app.quantity)}`, "cell-number nowrap"));
      tr.appendChild(tdNode(statusBadge(app.status)));
      tr.appendChild(targetCell(app.target));
      tr.appendChild(tdText(formatDate(app.updatedAt || app.createdAt, true), "nowrap"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      actions.appendChild(smallButton("详情", "btn-outline", () => openAdminApplication(app.id, app)));
      if (app.status === "pending_approval") {
        actions.appendChild(smallButton("通过", "btn-success-soft", () => confirmApproveApplication(app)));
        actions.appendChild(smallButton("拒绝", "btn-danger-soft", () => openRejectApplication(app)));
      } else if (app.status === "approved") {
        actions.appendChild(smallButton("下发", "btn-primary", () => confirmDispatchApplication(app)));
      }
      if (["pending_approval", "approved", "dispatched", "executing"].includes(app.status)) {
        actions.appendChild(smallButton("强终", "btn-warning-soft", () => openForceTerminate(app)));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.workTable.appendChild(table.wrap);
  }

  function renderChangesTable() {
    let rows = state.changes.slice();
    if (state.workStatus) rows = rows.filter((item) => item.status === state.workStatus);
    if (state.workSearch) {
      rows = rows.filter((item) => matches(item, [
        item.id, item.applicationId, item.status, statusLabel(item.status),
        item.oldTarget?.serverId, item.newTarget?.serverId
      ], state.workSearch));
    }
    updateWorkbenchMeta(rows.length, state.changes.length);
    if (!rows.length) {
      renderTableEmpty(dom.workTable, "没有符合条件的变更申请", "新的变更请求会显示在这里。");
      return;
    }

    const table = createTable([
      "变更单号", "申请单号", "变更内容", "数量变化", "状态", "申请时间", "操作"
    ]);
    rows.forEach((change) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(change.id)}`, change.id, "mono", change.id));
      tr.appendChild(tdText(change.applicationId ? `#${shortId(change.applicationId)}` : "—", "mono nowrap", change.applicationId));
      const content = make("td", "wrap-cell");
      content.appendChild(make("span", "cell-title", `${locationShort(change.oldTarget)} → ${locationShort(change.newTarget)}`));
      tr.appendChild(content);
      tr.appendChild(tdText(`${textOf(change.oldQuantity)} → ${textOf(change.newQuantity)}`, "cell-number nowrap"));
      tr.appendChild(tdNode(statusBadge(change.status)));
      tr.appendChild(tdText(formatDate(change.requestedAt, true), "nowrap"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      if (isPending(change.status)) {
        actions.appendChild(smallButton("通过", "btn-success-soft", () => confirmChangeApprove(change)));
        actions.appendChild(smallButton("拒绝", "btn-danger-soft", () => openChangeReject(change)));
      } else {
        actions.appendChild(make("span", "muted", change.rejectReason || "已处理"));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.workTable.appendChild(table.wrap);
  }

  function renderTerminationsTable() {
    let rows = state.terminations.slice();
    if (state.workStatus) rows = rows.filter((item) => item.status === state.workStatus);
    if (state.workSearch) {
      rows = rows.filter((item) => matches(item, [
        item.id, item.applicationId, item.reason, item.status, statusLabel(item.status), item.stage
      ], state.workSearch));
    }
    updateWorkbenchMeta(rows.length, state.terminations.length);
    if (!rows.length) {
      renderTableEmpty(dom.workTable, "没有符合条件的终止申请", "执行中的终止请求会显示在这里。");
      return;
    }

    const table = createTable([
      "终止单号", "申请单号", "终止原因", "申请方 / 阶段", "状态", "申请时间", "操作"
    ]);
    rows.forEach((termination) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(termination.id)}`, termination.id, "mono", termination.id));
      tr.appendChild(tdText(termination.applicationId ? `#${shortId(termination.applicationId)}` : "—", "mono nowrap", termination.applicationId));
      const reasonCell = make("td", "wrap-cell");
      reasonCell.appendChild(make("span", "cell-title", termination.reason || "—"));
      tr.appendChild(reasonCell);
      tr.appendChild(cellStack(stageLabel(termination.stage), ACTOR_LABELS[termination.requestedByType] || termination.requestedByType || "—"));
      tr.appendChild(tdNode(statusBadge(termination.status)));
      tr.appendChild(tdText(formatDate(termination.createdAt, true), "nowrap"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      if (isPending(termination.status)) {
        actions.appendChild(smallButton("通过", "btn-success-soft", () => confirmTerminationApprove(termination)));
        actions.appendChild(smallButton("拒绝", "btn-danger-soft", () => openTerminationReject(termination)));
      } else {
        actions.appendChild(make("span", "muted", "已处理"));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.workTable.appendChild(table.wrap);
  }

  function updateWorkbenchMeta(visible, total) {
    const updated = state.lastWorkbenchRefresh ? formatDate(state.lastWorkbenchRefresh, true) : "—";
    dom.workbenchMeta.textContent = `显示 ${visible} / ${total} 条 · 更新于 ${updated}`;
  }

  function confirmApproveApplication(app) {
    const body = document.createElement("div");
    body.appendChild(make("p", "requirement-text", `确认通过 ${app.gameId || "该玩家"} 的「${app.itemDisplayName}」申请（×${formatNumber(app.quantity)}）？`));
    openModal({
      title: "通过物品申请",
      description: `单号 #${app.id}`,
      body,
      confirmText: "确认通过",
      onConfirm: async () => {
        const payload = await apiFetch(`/api/admin/applications/${encodeURIComponent(app.id)}/approve`, { method: "POST" });
        const result = unwrap(payload) || {};
        const status = String(result.status || "");
        const autoDispatched = ["dispatched", "executing", "completed"].includes(status);
        showToast(
          autoDispatched
            ? "申请已通过，已自动下发配送任务"
            : "申请已通过；源容器可用库存不足，暂未自动下发。补充库存后可点「下发」，或点「强终」结束该单。",
          autoDispatched ? "success" : "warning",
          autoDispatched ? 4200 : 8000
        );
        await afterApplicationAction(app.id);
        return true;
      }
    });
  }

  function confirmDispatchApplication(app) {
    openModal({
      title: "下发配送任务",
      description: `单号 #${app.id} · ${app.itemDisplayName} × ${formatNumber(app.quantity)}`,
      body: textBlock("下发后游戏服代理将领取任务并开始执行，是否继续？"),
      confirmText: "确认下发",
      onConfirm: async () => {
        await apiFetch(`/api/admin/applications/${encodeURIComponent(app.id)}/dispatch`, { method: "POST" });
        showToast("配送任务已下发", "success");
        await afterApplicationAction(app.id);
        return true;
      }
    });
  }

  function openRejectApplication(app) {
    const field = buildField("拒绝原因", "textarea");
    field.input.rows = 4;
    field.input.maxLength = 1000;
    field.input.placeholder = "说明拒绝原因，申请人可在详情中看到…";
    const body = make("div", "modal-fields");
    body.appendChild(field.field);
    openModal({
      title: "拒绝物品申请",
      description: `单号 #${app.id} · ${app.itemDisplayName}`,
      body,
      confirmText: "确认拒绝",
      danger: true,
      onConfirm: async (setError) => {
        const reason = field.input.value.trim();
        if (!reason) {
          setError("请填写拒绝原因");
          return false;
        }
        await apiFetch(`/api/admin/applications/${encodeURIComponent(app.id)}/reject`, {
          method: "POST",
          body: { reason }
        });
        showToast("申请已拒绝", "success");
        await afterApplicationAction(app.id);
        return true;
      }
    });
  }

  function openForceTerminate(app) {
    const field = buildField("强制终止原因", "textarea");
    field.input.rows = 4;
    field.input.maxLength = 1000;
    field.input.placeholder = "说明强制终止原因，此操作会写入审计记录…";
    const body = make("div", "modal-fields");
    body.appendChild(field.field);
    openModal({
      title: "强制终止申请",
      description: `单号 #${app.id} · 当前状态：${statusLabel(app.status)}`,
      body,
      confirmText: "强制终止",
      danger: true,
      onConfirm: async (setError) => {
        const reason = field.input.value.trim();
        if (!reason) {
          setError("请填写强制终止原因");
          return false;
        }
        await apiFetch(`/api/admin/applications/${encodeURIComponent(app.id)}/force-terminate`, {
          method: "POST",
          body: { reason }
        });
        showToast("申请已强制终止", "success");
        await afterApplicationAction(app.id);
        return true;
      }
    });
  }

  function confirmChangeApprove(change) {
    openModal({
      title: "通过变更申请",
      description: `变更单 #${change.id}`,
      body: textBlock(`确认将目标改为 ${locationShort(change.newTarget)}，数量改为 ${textOf(change.newQuantity)}？`),
      confirmText: "确认通过",
      onConfirm: async () => {
        await apiFetch(`/api/admin/changes/${encodeURIComponent(change.id)}/approve`, { method: "POST" });
        showToast("变更申请已通过", "success");
        await loadWorkbench({ silent: true, force: true });
        return true;
      }
    });
  }

  function openChangeReject(change) {
    const field = buildField("拒绝原因", "textarea");
    field.input.rows = 3;
    field.input.maxLength = 1000;
    field.input.placeholder = "填写变更拒绝原因…";
    const body = make("div", "modal-fields");
    body.appendChild(field.field);
    openModal({
      title: "拒绝变更申请",
      description: `变更单 #${change.id}`,
      body,
      confirmText: "确认拒绝",
      danger: true,
      onConfirm: async (setError) => {
        const reason = field.input.value.trim();
        if (!reason) {
          setError("请填写拒绝原因");
          return false;
        }
        await apiFetch(`/api/admin/changes/${encodeURIComponent(change.id)}/reject`, {
          method: "POST",
          body: { reason }
        });
        showToast("变更申请已拒绝", "success");
        await loadWorkbench({ silent: true, force: true });
        return true;
      }
    });
  }

  function confirmTerminationApprove(termination) {
    openModal({
      title: "通过终止申请",
      description: `终止单 #${termination.id}`,
      body: textBlock(`确认通过申请单 #${termination.applicationId} 的终止请求？系统将按终止阶段执行后续处理。`),
      confirmText: "确认通过",
      onConfirm: async () => {
        await apiFetch(`/api/admin/terminations/${encodeURIComponent(termination.id)}/approve`, { method: "POST" });
        showToast("终止申请已通过", "success");
        await loadWorkbench({ silent: true, force: true });
        return true;
      }
    });
  }

  function openTerminationReject(termination) {
    const field = buildField("拒绝原因", "textarea");
    field.input.rows = 3;
    field.input.maxLength = 1000;
    const body = make("div", "modal-fields");
    body.appendChild(field.field);
    openModal({
      title: "拒绝终止申请",
      description: `终止单 #${termination.id}`,
      body,
      confirmText: "确认拒绝",
      danger: true,
      onConfirm: async (setError) => {
        const reason = field.input.value.trim();
        if (!reason) {
          setError("请填写拒绝原因");
          return false;
        }
        await apiFetch(`/api/admin/terminations/${encodeURIComponent(termination.id)}/reject`, {
          method: "POST",
          body: { reason }
        });
        showToast("终止申请已拒绝", "success");
        await loadWorkbench({ silent: true, force: true });
        return true;
      }
    });
  }

  async function afterApplicationAction(applicationId) {
    await loadWorkbench({ silent: true, force: true });
    if (!dom.adminDrawerRoot.hidden && state.currentApp && state.currentApp.id === applicationId) {
      await openAdminApplication(applicationId, state.currentApp);
    }
  }

  /* ------------------------------------------------------------------
     Admin application detail drawer
     ------------------------------------------------------------------ */

  function openAdminApplication(id, fallbackApp) {
    if (!id) return;
    dom.adminDrawerTitle.textContent = "申请详情";
    dom.adminDrawerSub.textContent = `单号 #${id}`;
    dom.adminDrawerBody.scrollTop = 0;
    clear(dom.adminDrawerActions);
    dom.adminDrawerRoot.hidden = false;
    syncScrollLock();
    renderTableLoading(dom.adminDrawerBody, 1, "正在读取申请详情…");

    apiFetch(`/api/admin/applications/${encodeURIComponent(id)}`)
      .then((payload) => {
        const value = unwrap(payload);
        const app = value && typeof value === "object" ? normalizeApplication(value) : fallbackApp;
        if (!app) throw new Error("申请详情为空");
        state.currentApp = app;
        renderAdminApplicationDetail(app);
      })
      .catch((error) => {
        if (fallbackApp) {
          state.currentApp = normalizeApplication(fallbackApp);
          renderAdminApplicationDetail(state.currentApp);
          showToast(`详情刷新失败：${error.message}`, "error", 3200);
        } else {
          renderDrawerError(dom.adminDrawerBody, error.message, () => openAdminApplication(id));
        }
      });
  }

  function closeAdminDrawer() {
    dom.adminDrawerRoot.hidden = true;
    clear(dom.adminDrawerActions);
    state.currentApp = null;
    syncScrollLock();
  }

  function renderAdminApplicationDetail(app) {
    clear(dom.adminDrawerBody);
    clear(dom.adminDrawerActions);
    dom.adminDrawerTitle.textContent = app.itemDisplayName || "申请详情";
    dom.adminDrawerSub.textContent = `单号 #${app.id || "—"} · ${app.gameId || "未知玩家"}`;

    const statusRow = make("div", "detail-status-row");
    statusRow.appendChild(statusBadge(app.status));
    statusRow.appendChild(make("span", "app-number", `版本 ${textOf(app.version, "—")}`));
    if (app.activeChange) statusRow.appendChild(make("span", "summary-chip", "变更审核中"));
    if (app.activeTermination) statusRow.appendChild(make("span", "summary-chip", "终止处理中"));
    dom.adminDrawerBody.appendChild(statusRow);

    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("物品", app.itemDisplayName, true));
    grid.appendChild(detailCell("数量", `× ${formatNumber(app.quantity)}`));
    grid.appendChild(detailCell("游戏 ID", app.gameId));
    grid.appendChild(detailCell("申请状态", statusLabel(app.status)));
    grid.appendChild(detailCell("创建时间", formatFullDate(app.createdAt)));
    grid.appendChild(detailCell("最近更新", formatFullDate(app.updatedAt)));
    if (app.approvedBy) grid.appendChild(detailCell("审批人", app.approvedBy));
    if (app.rejectReason) grid.appendChild(detailCell("拒绝原因", app.rejectReason));
    dom.adminDrawerBody.appendChild(grid);

    const requirementSection = make("section", "detail-section");
    const reqHead = make("div", "detail-section-head");
    reqHead.append(make("h3", null, "需求描述"), make("span", null, "完整内容，不截断"));
    requirementSection.append(reqHead, make("p", "requirement-text", app.requirement || "未填写需求描述"));
    dom.adminDrawerBody.appendChild(requirementSection);

    const locationSection = make("section", "detail-section");
    const locHead = make("div", "detail-section-head");
    locHead.append(make("h3", null, "位置信息"), make("span", null, "源容器 → 目标容器"));
    const compare = make("div", "location-compare");
    compare.appendChild(locationBox("源位置", app.source, null));
    compare.appendChild(locationBox("目标地点", app.target, app.targetBlock));
    locationSection.append(locHead, compare);
    dom.adminDrawerBody.appendChild(locationSection);

    if (app.activeChange) dom.adminDrawerBody.appendChild(activeChangeSection(app.activeChange));
    if (app.activeTermination) dom.adminDrawerBody.appendChild(activeTerminationSection(app.activeTermination));

    const timelineSection = make("section", "detail-section");
    const timelineHead = make("div", "detail-section-head");
    const events = Array.isArray(app.events) ? [...app.events] : [];
    timelineHead.append(make("h3", null, "事件时间线"), make("span", null, `${events.length} 条记录`));
    timelineSection.appendChild(timelineHead);
    if (!events.length) {
      timelineSection.appendChild(make("p", "muted", "暂无事件记录。"));
    } else {
      events.sort((a, b) => {
        const idA = Number(a.id);
        const idB = Number(b.id);
        if (Number.isFinite(idA) && Number.isFinite(idB) && idA !== idB) return idA - idB;
        return String(a.createdAt || "").localeCompare(String(b.createdAt || ""));
      });
      const timeline = make("div", "timeline");
      events.forEach((event) => timeline.appendChild(timelineItem(event)));
      timelineSection.appendChild(timeline);
    }
    dom.adminDrawerBody.appendChild(timelineSection);

    const actions = [];
    if (app.status === "pending_approval") {
      actions.push(["通过申请", "btn-success-soft", () => confirmApproveApplication(app)]);
      actions.push(["拒绝申请", "btn-danger-soft", () => openRejectApplication(app)]);
    }
    if (app.status === "approved") {
      actions.push(["下发配送", "btn-primary", () => confirmDispatchApplication(app)]);
    }
    if (["pending_approval", "approved", "dispatched", "executing"].includes(app.status)) {
      actions.push(["强制终止", "btn-warning-soft", () => openForceTerminate(app)]);
    }
    actions.forEach(([label, className, handler]) => {
      const button = make("button", `btn ${className}`, label);
      button.type = "button";
      button.addEventListener("click", handler);
      dom.adminDrawerActions.appendChild(button);
    });
    dom.adminDrawerActions.hidden = actions.length === 0;
  }

  function activeChangeSection(change) {
    const section = make("section", "detail-section");
    const head = make("div", "detail-section-head");
    head.append(make("h3", null, "进行中的变更申请"), statusBadge(change.status));
    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("原目标", locationShort(normalizeLocation(change.oldTarget))));
    grid.appendChild(detailCell("新目标", locationShort(normalizeLocation(change.newTarget))));
    grid.appendChild(detailCell("原数量", textOf(change.oldQuantity)));
    grid.appendChild(detailCell("新数量", textOf(change.newQuantity)));
    grid.appendChild(detailCell("申请时间", formatFullDate(change.requestedAt), true));
    if (change.rejectReason) grid.appendChild(detailCell("拒绝原因", change.rejectReason));
    section.append(head, grid);
    return section;
  }

  function activeTerminationSection(termination) {
    const section = make("section", "detail-section");
    const head = make("div", "detail-section-head");
    head.append(make("h3", null, "进行中的终止申请"), statusBadge(termination.status));
    section.append(head, make("p", "requirement-text", termination.reason || "未填写原因"));
    return section;
  }

  function timelineItem(event) {
    const item = make("div", "timeline-item");
    const title = make("div", "timeline-title");
    const label = EVENT_LABELS[event.eventType] || event.eventType || "状态更新";
    title.append(make("span", null, label), make("time", null, formatFullDate(event.createdAt)));
    item.appendChild(title);
    const meta = [];
    if (event.fromStatus || event.toStatus) {
      meta.push(`${event.fromStatus ? statusLabel(event.fromStatus) : "—"} → ${event.toStatus ? statusLabel(event.toStatus) : "—"}`);
    }
    meta.push(`${ACTOR_LABELS[event.actorType] || event.actorType || "系统"}${event.actorId ? ` · ${event.actorId}` : ""}`);
    item.appendChild(make("div", "timeline-meta", meta.join("　")));
    if (event.detailsJson) {
      const details = document.createElement("details");
      details.className = "timeline-details";
      details.appendChild(make("summary", null, "查看事件数据"));
      details.appendChild(make("pre", null, prettyJson(event.detailsJson)));
      item.appendChild(details);
    }
    return item;
  }

  /* ------------------------------------------------------------------
     Recovery and discrepancy
     ------------------------------------------------------------------ */

  async function loadRecoveries(options = {}) {
    if (state.loading.recoveries) return;
    state.loading.recoveries = true;
    state.errors.recoveries = "";
    if (!options.silent) {
      renderTableLoading(dom.recoveriesTable, 6, "正在加载回收任务…");
      renderTableLoading(dom.discrepanciesTable, 6, "正在加载库存差异…");
    }

    const results = await Promise.allSettled([
      apiFetch("/api/admin/recoveries"),
      apiFetch("/api/admin/discrepancies")
    ]);

    if (results[0].status === "fulfilled") {
      state.recoveries = extractList(results[0].value, ["recoveries", "tasks"]).map(normalizeRecovery);
      state.errors.recoveries = "";
    } else {
      state.errors.recoveries = results[0].reason?.message || "回收任务加载失败";
    }
    if (results[1].status === "fulfilled") {
      state.discrepancies = extractList(results[1].value, ["discrepancies"]).map(normalizeDiscrepancy);
      state.errors.discrepancies = "";
    } else {
      state.errors.discrepancies = results[1].reason?.message || "库存差异加载失败";
    }

    state.loading.recoveries = false;
    renderRecoveryStats();
    renderRecoveriesTable();
    renderDiscrepanciesTable();
  }

  function normalizeRecovery(item) {
    if (!item || typeof item !== "object") return {};
    return {
      ...item,
      id: item.id || item.recoveryId || "",
      applicationId: item.applicationId || item.application_id || "",
      taskId: item.taskId || item.originTaskId || item.origin_task_id || "",
      itemId: item.itemId || item.item_id || "",
      movedQty: item.movedQty ?? item.moved_qty ?? 0,
      recoveredQty: item.recoveredQty ?? item.recovered_qty ?? 0,
      missingQty: item.missingQty ?? item.missing_qty ?? 0,
      status: item.status || "unknown",
      attempts: item.attempts ?? 0,
      lastError: item.lastError || item.last_error || "",
      updatedAt: item.updatedAt || item.updated_at || ""
    };
  }

  function normalizeDiscrepancy(item) {
    if (!item || typeof item !== "object") return {};
    return {
      ...item,
      id: item.id || "",
      applicationId: item.applicationId || item.application_id || "",
      taskId: item.taskId || item.task_id || "",
      itemId: item.itemId || item.item_id || "",
      quantity: item.quantity ?? 0,
      status: item.status || "open",
      resolution: item.resolution || "",
      note: item.note || "",
      serverId: item.serverId || item.server_id || "",
      dimension: item.dimension || "",
      x: item.x ?? null,
      y: item.y ?? null,
      z: item.z ?? null,
      containerType: item.containerType || item.container_type || "",
      createdAt: item.createdAt || item.created_at || ""
    };
  }

  function renderRecoveryStats() {
    dom.recoveryStatTotal.textContent = String(state.recoveries.length);
    dom.recoveryStatOpen.textContent = String(state.recoveries.filter((item) =>
      !["completed", "recovered", "failed", "cancelled"].includes(item.status)
    ).length);
    dom.discrepancyStatTotal.textContent = String(state.discrepancies.length);
    dom.discrepancyStatOpen.textContent = String(state.discrepancies.filter((item) => item.status === "open").length);
    dom.recoveryPanelCount.textContent = String(state.recoveries.length);
    dom.discrepancyPanelCount.textContent = String(state.discrepancies.length);
  }

  function renderRecoveriesTable() {
    clear(dom.recoveriesTable);
    if (state.errors.recoveries) {
      renderTableError(dom.recoveriesTable, state.errors.recoveries, () => loadRecoveries({ force: true }));
      return;
    }
    if (!state.recoveries.length) {
      renderTableEmpty(dom.recoveriesTable, "暂无回收任务", "执行失败或终止的配送会生成回收记录。");
      return;
    }
    const table = createTable(["任务", "物品 / 单据", "数量", "状态", "尝试", "操作"]);
    state.recoveries.forEach((item) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(item.id)}`, item.taskId ? `原任务 ${shortId(item.taskId)}` : "", "mono", item.id));
      tr.appendChild(cellStack(itemName(item.itemId), item.applicationId ? `申请 #${shortId(item.applicationId)}` : ""));
      tr.appendChild(cellStack(`移 ${formatNumber(item.movedQty)} / 收 ${formatNumber(item.recoveredQty)}`, `缺 ${formatNumber(item.missingQty)}`, "cell-number"));
      tr.appendChild(tdNode(statusBadge(item.status)));
      tr.appendChild(tdText(`${item.attempts} 次`, "cell-number"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      if (!["completed", "recovered", "cancelled"].includes(item.status)) {
        actions.appendChild(smallButton("重试", "btn-outline", () => confirmRecoveryRetry(item)));
      }
      if (item.lastError) {
        actions.appendChild(smallButton("错误", "btn-ghost", () => openTextModal("回收任务错误", item.lastError)));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.recoveriesTable.appendChild(table.wrap);
  }

  function renderDiscrepanciesTable() {
    clear(dom.discrepanciesTable);
    if (state.errors.discrepancies) {
      renderTableError(dom.discrepanciesTable, state.errors.discrepancies, () => loadRecoveries({ force: true }));
      return;
    }
    if (!state.discrepancies.length) {
      renderTableEmpty(dom.discrepanciesTable, "暂无库存差异", "当实际位置与上报库存不一致时会产生挂账。");
      return;
    }
    const table = createTable(["单据", "物品 / 数量", "状态", "处置结果", "创建时间", "操作"]);
    state.discrepancies.forEach((item) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(item.id)}`, item.applicationId ? `申请 #${shortId(item.applicationId)}` : "", "mono", item.id));
      tr.appendChild(cellStack(itemName(item.itemId), `× ${formatNumber(item.quantity)}`, "cell-number"));
      tr.appendChild(tdNode(statusBadge(item.status)));
      tr.appendChild(tdText(item.resolution || item.note || "—", "wrap-cell"));
      tr.appendChild(tdText(formatDate(item.createdAt, true), "nowrap"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      if (item.status === "open") {
        actions.appendChild(smallButton("核销", "btn-success-soft", () => openResolveDiscrepancy(item)));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.discrepanciesTable.appendChild(table.wrap);
  }

  function confirmRecoveryRetry(item) {
    openModal({
      title: "重新执行回收任务",
      description: `任务 #${item.id}`,
      body: textBlock("重试会将回收任务重新放入消息队列，由游戏服代理再次执行。"),
      confirmText: "确认重试",
      onConfirm: async () => {
        await apiFetch(`/api/admin/recoveries/${encodeURIComponent(item.id)}/retry`, { method: "POST" });
        showToast("回收任务已重新入队", "success");
        await loadRecoveries({ force: true, silent: true });
        return true;
      }
    });
  }

  function openResolveDiscrepancy(item) {
    const body = make("div", "modal-fields");
    const resolutionField = make("div", "field");
    resolutionField.appendChild(make("label", null, "处置方式"));
    const resolution = document.createElement("select");
    resolution.className = "select";
    resolution.appendChild(optionElement("restore", "补回库存 · Restore"));
    resolution.appendChild(optionElement("write_off", "核销差异 · Write off"));
    resolutionField.appendChild(resolution);

    const noteField = buildField("处置备注", "textarea");
    noteField.input.rows = 3;
    noteField.input.maxLength = 1000;
    noteField.input.placeholder = "说明盘点结果、补偿方式或后续处理…";
    body.append(resolutionField, noteField.field);

    openModal({
      title: "核销库存差异",
      description: `挂账单 #${item.id} · ${item.itemId || ""} × ${formatNumber(item.quantity)}`,
      body,
      confirmText: "确认核销",
      onConfirm: async () => {
        await apiFetch(`/api/admin/discrepancies/${encodeURIComponent(item.id)}/resolve`, {
          method: "POST",
          body: { resolution: resolution.value, note: noteField.input.value.trim() }
        });
        showToast("库存差异已核销", "success");
        await loadRecoveries({ force: true, silent: true });
        return true;
      }
    });
  }

  /* ------------------------------------------------------------------
     Queue
     ------------------------------------------------------------------ */

  async function loadQueue(options = {}) {
    if (state.loading.queue) return;
    state.loading.queue = true;
    state.errors.queue = "";
    if (!options.silent) {
      renderTableLoading(dom.queueTable, 8, "正在读取消息队列…");
      renderQueueStatsLoading();
    }

    try {
      const payload = await apiFetch("/api/admin/queue");
      const value = unwrap(payload) || {};
      if (Array.isArray(value)) {
        state.queueMessages = value.map(normalizeQueueMessage);
        state.queueStats = computeQueueStats(state.queueMessages);
      } else {
        state.queueMessages = extractList(value, ["messages"]).map(normalizeQueueMessage);
        state.queueStats = normalizeQueueStats(value.stats, state.queueMessages);
      }
      renderQueueStats();
      renderQueueTable();
    } catch (error) {
      state.errors.queue = error.message || "消息队列加载失败";
      state.queueMessages = [];
      renderQueueStats();
      renderQueueTable();
    } finally {
      state.loading.queue = false;
    }
  }

  function normalizeQueueMessage(message) {
    if (!message || typeof message !== "object") return {};
    return {
      ...message,
      id: message.id || message.messageId || "",
      type: message.type || "unknown",
      priority: message.priority ?? 0,
      partitionKey: message.partitionKey || message.partition_key || "",
      applicationId: message.applicationId || message.application_id || "",
      serverId: message.serverId || message.server_id || "",
      status: message.status || "unknown",
      attempts: message.attempts ?? 0,
      maxAttempts: message.maxAttempts ?? message.max_attempts ?? 0,
      lastError: message.lastError || message.last_error || "",
      createdAt: message.createdAt || message.created_at || "",
      deliveredAt: message.deliveredAt || message.delivered_at || "",
      deadAt: message.deadAt || message.dead_at || "",
      sourceJson: message.sourceJson || message.source_json || "",
      targetJson: message.targetJson || message.target_json || "",
      payloadJson: message.payloadJson || message.payload_json || ""
    };
  }

  function normalizeQueueStats(stats, messages) {
    const computed = computeQueueStats(messages);
    if (!stats || typeof stats !== "object") return computed;
    const byStatus = prop(stats, ["byStatus", "ByStatus", "by_status"], {}) || {};
    const byType = prop(stats, ["byType", "ByType", "by_type"], {}) || {};
    return {
      total: numberOr(prop(stats, ["total", "Total"], computed.total), computed.total),
      queued: numberOr(prop(stats, ["queued", "Queued"], computed.queued), computed.queued),
      deadLetters: numberOr(prop(stats, ["deadLetters", "DeadLetters", "dead_letters"], computed.deadLetters), computed.deadLetters),
      byStatus: normalizeCountObject(byStatus),
      byType: normalizeCountObject(byType),
      processing: numberOr(findCount(byStatus, ["processing", "claimed"]), 0),
      delivered: numberOr(findCount(byStatus, ["delivered", "acknowledged"]), 0)
    };
  }

  function computeQueueStats(messages) {
    const byStatus = {};
    const byType = {};
    messages.forEach((message) => {
      byStatus[message.status] = (byStatus[message.status] || 0) + 1;
      byType[message.type] = (byType[message.type] || 0) + 1;
    });
    return {
      total: messages.length,
      queued: byStatus.queued || 0,
      deadLetters: (byStatus.dead || 0) + (byStatus.dead_letter || 0) + (byStatus.failed || 0),
      byStatus,
      byType,
      processing: (byStatus.processing || 0) + (byStatus.claimed || 0),
      delivered: (byStatus.delivered || 0) + (byStatus.acknowledged || 0)
    };
  }

  function normalizeCountObject(value) {
    const out = {};
    if (!value || typeof value !== "object") return out;
    Object.entries(value).forEach(([key, count]) => {
      out[String(key).toLowerCase()] = Number(count) || 0;
    });
    return out;
  }

  function renderQueueStatsLoading() {
    clear(dom.queueStats);
    for (let i = 0; i < 4; i += 1) dom.queueStats.appendChild(make("div", "skeleton-card"));
    clear(dom.queueTypeStrip);
  }

  function renderQueueStats() {
    const stats = state.queueStats || {};
    clear(dom.queueStats);
    [
      ["消息总数", stats.total ?? 0, "所有队列消息"],
      ["排队中", stats.queued ?? 0, "等待代理领取"],
      ["处理中", stats.processing ?? 0, "已被代理领取"],
      ["死信", stats.deadLetters ?? 0, "需要人工排查"]
    ].forEach(([label, value, sub], index) => {
      const card = make("div", `queue-stat${index === 3 && Number(value) > 0 ? " danger" : ""}`);
      card.append(
        make("span", "stat-label", label),
        make("strong", "stat-value", formatNumber(value)),
        make("span", "stat-sub", sub)
      );
      dom.queueStats.appendChild(card);
    });

    clear(dom.queueTypeStrip);
    const byType = stats.byType || {};
    Object.entries(byType).forEach(([type, count]) => {
      const pill = make("span", "queue-type-pill");
      pill.append(document.createTextNode(QUEUE_TYPE_LABELS[type] || type), make("strong", null, formatNumber(count)));
      dom.queueTypeStrip.appendChild(pill);
    });
    if (!Object.keys(byType).length) {
      dom.queueTypeStrip.appendChild(make("span", "muted", "暂无类型统计"));
    }
  }

  function renderQueueTable() {
    clear(dom.queueTable);
    if (state.errors.queue) {
      renderTableError(dom.queueTable, state.errors.queue, () => loadQueue({ force: true }));
      dom.queuePanelCount.textContent = "0";
      return;
    }
    const filter = state.queueFilter || dom.queueStatusFilter.value;
    const rows = filter ? state.queueMessages.filter((message) => message.status === filter) : state.queueMessages;
    dom.queuePanelCount.textContent = String(state.queueMessages.length);
    if (!rows.length) {
      renderTableEmpty(dom.queueTable, filter ? "没有该状态的消息" : "队列为空", "新任务下发后会出现在这里。");
      return;
    }

    const table = createTable(["消息 ID", "类型", "状态", "分区键", "申请", "尝试", "创建时间", "操作"]);
    rows.forEach((message) => {
      const tr = document.createElement("tr");
      tr.appendChild(cellStack(`#${shortId(message.id)}`, message.serverId || "", "mono", message.id));
      tr.appendChild(tdText(QUEUE_TYPE_LABELS[message.type] || message.type, "nowrap"));
      tr.appendChild(tdNode(statusBadge(message.status)));
      tr.appendChild(tdText(message.partitionKey || "—", "mono nowrap"));
      tr.appendChild(tdText(message.applicationId ? `#${shortId(message.applicationId)}` : "—", "mono nowrap", message.applicationId));
      tr.appendChild(tdText(`${message.attempts} / ${message.maxAttempts || "—"}`, "cell-number nowrap"));
      tr.appendChild(tdText(formatDate(message.createdAt, true), "nowrap"));
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      actions.appendChild(smallButton("详情", "btn-outline", () => openQueueMessage(message)));
      if (["dead", "dead_letter", "failed"].includes(message.status)) {
        actions.appendChild(smallButton("重入队", "btn-success-soft", () => confirmRequeue(message)));
      }
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.queueTable.appendChild(table.wrap);
  }

  function openQueueMessage(message) {
    const body = document.createElement("div");
    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("消息 ID", message.id, true));
    grid.appendChild(detailCell("类型", QUEUE_TYPE_LABELS[message.type] || message.type));
    grid.appendChild(detailCell("状态", statusLabel(message.status)));
    grid.appendChild(detailCell("尝试次数", `${message.attempts} / ${message.maxAttempts || "—"}`));
    grid.appendChild(detailCell("分区键", message.partitionKey));
    grid.appendChild(detailCell("服务器", message.serverId));
    grid.appendChild(detailCell("申请单", message.applicationId));
    grid.appendChild(detailCell("创建时间", formatFullDate(message.createdAt), true));
    if (message.lastError) grid.appendChild(detailCell("最近错误", message.lastError));
    body.appendChild(grid);
    const payload = {
      source: parseMaybeJson(message.sourceJson),
      target: parseMaybeJson(message.targetJson),
      payload: parseMaybeJson(message.payloadJson)
    };
    const pre = make("pre", "code-block", JSON.stringify(payload, null, 2));
    body.appendChild(pre);
    openModal({
      title: "队列消息详情",
      description: `#${message.id}`,
      body,
      cancelText: "关闭",
      showConfirm: false
    });
  }

  function confirmRequeue(message) {
    openModal({
      title: "重新入队",
      description: `消息 #${message.id}`,
      body: textBlock("确认将这条异常消息重新放入队列？若连续失败，请先检查游戏服在线状态与错误信息。"),
      confirmText: "确认重入队",
      onConfirm: async () => {
        await apiFetch(`/api/admin/queue/${encodeURIComponent(message.id)}/requeue`, { method: "POST" });
        showToast("消息已重新入队", "success");
        await loadQueue({ force: true, silent: true });
        return true;
      }
    });
  }

  /* ------------------------------------------------------------------
     Storage
     ------------------------------------------------------------------ */

  async function loadStorage(options = {}) {
    if (state.loading.storage) return;
    state.loading.storage = true;
    state.errors.storage = "";
    if (!options.silent) renderTableLoading(dom.storageTable, 8, "正在读取储量数据…");

    try {
      const payload = await apiFetch("/api/admin/storage");
      state.storageRows = flattenStorage(payload);
      renderStorage();
    } catch (error) {
      state.errors.storage = error.message || "储量数据加载失败";
      state.storageRows = [];
      renderStorage();
    } finally {
      state.loading.storage = false;
    }
  }

  function flattenStorage(payload) {
    const root = unwrap(payload);
    const collected = [];
    const visited = new Set();

    function visit(node, context = {}) {
      if (!node) return;
      if (Array.isArray(node)) {
        node.forEach((item) => visit(item, context));
        return;
      }
      if (typeof node !== "object") return;
      if (visited.has(node)) return;
      visited.add(node);

      const next = { ...context, ...node };
      if (Array.isArray(node.slots)) {
        node.slots.forEach((slot) => collected.push({ ...next, ...slot }));
        return;
      }
      if (Array.isArray(node.containers)) {
        node.containers.forEach((container) => visit(container, next));
        return;
      }
      if (Array.isArray(node.stocks)) {
        node.stocks.forEach((stock) => collected.push({ ...next, ...stock }));
        return;
      }
      if (Array.isArray(node.items)) {
        node.items.forEach((item) => collected.push({ ...next, ...item }));
        return;
      }

      const arrayEntries = Object.entries(node).filter(([, value]) => Array.isArray(value));
      if (arrayEntries.length) {
        arrayEntries.forEach(([key, value]) => {
          value.forEach((item) => visit(item, { ...next, __bucket: key }));
        });
        return;
      }

      if (looksLikeStock(node)) {
        collected.push(next);
        return;
      }

      Object.entries(node).forEach(([key, value]) => {
        if (value && typeof value === "object") {
          visit(value, { ...next, __bucket: next.__bucket || key });
        }
      });
    }

    visit(root);
    return collected.map(normalizeStorageRow).filter((row) =>
      row.itemId || row.reportedQty !== null || row.availableQty !== null
    );
  }

  function looksLikeStock(node) {
    return ["itemId", "item_id", "itemKey", "item", "availableQty", "available_qty", "reportedQty", "quantity", "count", "slots"]
      .some((key) => Object.prototype.hasOwnProperty.call(node, key));
  }

  function normalizeStorageRow(row) {
    if (!row || typeof row !== "object") {
      return { itemId: "", reportedQty: null, availableQty: null, frozenQty: null, discrepancyQty: null };
    }
    const item = row.item && typeof row.item === "object" ? row.item : {};
    const container = row.container && typeof row.container === "object" ? row.container : {};
    const itemId = row.itemId || row.item_id || row.itemKey || item.id || item.itemKey || "";
    return {
      ...row,
      serverId: row.serverId || row.server_id || row.server || row.__bucket || "",
      dimension: row.dimension || container.dimension || "",
      x: numericOrNull(row.x ?? container.x),
      y: numericOrNull(row.y ?? container.y),
      z: numericOrNull(row.z ?? container.z),
      containerType: row.containerType || row.container_type || container.containerType || container.type || "",
      itemId,
      itemDisplayName: row.itemDisplayName || row.displayName || item.displayName || "",
      reportedQty: numericOrNull(row.reportedQty ?? row.reported_qty ?? row.reported ?? row.quantity ?? row.count),
      availableQty: numericOrNull(row.availableQty ?? row.available_qty ?? row.available),
      frozenQty: numericOrNull(row.frozenQty ?? row.frozen_qty ?? row.frozen),
      discrepancyQty: numericOrNull(row.discrepancyQty ?? row.discrepancy_qty ?? row.discrepancy),
      updatedAt: row.updatedAt || row.updated_at || ""
    };
  }

  function renderStorage() {
    clear(dom.storageSummary);
    clear(dom.storageTable);
    populateStorageServerOptions();

    if (state.errors.storage) {
      renderTableError(dom.storageTable, state.errors.storage, () => loadStorage({ force: true }));
      dom.storagePanelCount.textContent = "0";
      return;
    }

    const filtered = state.storageServer
      ? state.storageRows.filter((row) => String(row.serverId) === state.storageServer)
      : state.storageRows;
    dom.storagePanelCount.textContent = String(filtered.length);

    const totals = filtered.reduce((acc, row) => {
      acc.available += Number(row.availableQty || 0);
      acc.frozen += Number(row.frozenQty || 0);
      acc.discrepancy += Number(row.discrepancyQty || 0);
      const locationKey = `${row.serverId}|${row.dimension}|${row.x}|${row.y}|${row.z}|${row.containerType}`;
      acc.containers.add(locationKey);
      return acc;
    }, { available: 0, frozen: 0, discrepancy: 0, containers: new Set() });

    [
      ["库存记录", `${filtered.length}`],
      ["容器数量", `${totals.containers.size}`],
      ["可用合计", formatNumber(totals.available)],
      ["冻结合计", formatNumber(totals.frozen)],
      ["差异合计", formatNumber(totals.discrepancy)]
    ].forEach(([label, value]) => {
      const chip = make("span", null, `${label} `);
      chip.appendChild(make("strong", null, value));
      dom.storageSummary.appendChild(chip);
    });

    if (!filtered.length) {
      renderTableEmpty(dom.storageTable, "暂无储量数据", "游戏服上报库存后会显示在这里，也可以到服务器页面执行区域解析。");
      return;
    }

    const table = createTable(["服务器", "位置", "容器", "物品", "上报", "可用", "冻结", "差异", "更新时间"]);
    filtered.forEach((row) => {
      const tr = document.createElement("tr");
      tr.appendChild(tdText(row.serverId || "—", "nowrap"));
      const location = make("td", "nowrap");
      location.appendChild(make("span", "location-main", `${dimensionLabel(row.dimension)} · ${row.x ?? "?"}, ${row.y ?? "?"}, ${row.z ?? "?"}`));
      tr.appendChild(location);
      tr.appendChild(tdText(containerLabel(row.containerType), "nowrap"));
      tr.appendChild(cellStack(row.itemDisplayName || itemName(row.itemId), row.itemId || "", "cell-item"));
      tr.appendChild(tdText(formatNumber(row.reportedQty), "cell-number"));
      const availableCell = make("td", "nowrap");
      const bar = make("div", "stock-bar");
      const track = make("span", "stock-bar-track");
      const fill = make("span", "stock-bar-fill");
      const ratio = row.reportedQty && row.availableQty !== null
        ? Math.max(0, Math.min(1, Number(row.availableQty) / Number(row.reportedQty)))
        : 0;
      fill.style.width = `${Math.round(ratio * 100)}%`;
      track.appendChild(fill);
      bar.append(track, make("span", "cell-number", formatNumber(row.availableQty)));
      availableCell.appendChild(bar);
      tr.appendChild(availableCell);
      tr.appendChild(tdText(formatNumber(row.frozenQty), "cell-number"));
      tr.appendChild(tdText(formatNumber(row.discrepancyQty), `cell-number${Number(row.discrepancyQty) > 0 ? " danger-text" : ""}`));
      tr.appendChild(tdText(formatDate(row.updatedAt, true), "nowrap"));
      table.tbody.appendChild(tr);
    });
    dom.storageTable.appendChild(table.wrap);
  }

  function populateStorageServerOptions() {
    const selected = state.storageServer || dom.storageServer.value || "";
    const servers = new Set();
    state.storageRows.forEach((row) => { if (row.serverId) servers.add(String(row.serverId)); });
    state.servers.forEach((server) => { if (server.id) servers.add(String(server.id)); });
    clear(dom.storageServer);
    dom.storageServer.appendChild(optionElement("", "全部服务器"));
    [...servers].sort().forEach((server) => dom.storageServer.appendChild(optionElement(server, server)));
    if (servers.has(selected)) {
      dom.storageServer.value = selected;
      state.storageServer = selected;
    } else {
      dom.storageServer.value = "";
      state.storageServer = "";
    }
  }

  /* ------------------------------------------------------------------
     Servers
     ------------------------------------------------------------------ */

  async function loadServers(options = {}) {
    if (state.loading.servers) return;
    state.loading.servers = true;
    state.errors.servers = "";
    if (!options.silent) clear(dom.serverGrid);

    try {
      const payload = await apiFetch("/api/admin/servers");
      state.servers = extractList(payload, ["servers"]).map(normalizeServer);
      renderServers();
      populateServerOptions();
    } catch (error) {
      state.errors.servers = error.message || "服务器列表加载失败";
      renderServers();
    } finally {
      state.loading.servers = false;
    }
  }

  function normalizeServer(server) {
    if (!server || typeof server !== "object") return {};
    return {
      ...server,
      id: server.id || server.serverId || "",
      displayName: server.displayName || server.name || server.id || "未命名服务器",
      status: server.status || "offline",
      lastSeenAt: server.lastSeenAt || server.last_seen_at || "",
      keyPrefix: server.keyPrefix || server.key_prefix || "",
      keyStatus: server.keyStatus || server.key_status || ""
    };
  }

  function renderServers() {
    clear(dom.serverGrid);
    if (state.errors.servers) {
      renderInlineError(dom.serverGrid, state.errors.servers, () => loadServers({ force: true }));
      return;
    }
    if (!state.servers.length) {
      const empty = make("div", "table-empty");
      empty.append(make("span", "empty-icon", "□"), make("strong", null, "暂无服务器"), make("p", null, "游戏服首次心跳后会显示在这里。"));
      dom.serverGrid.appendChild(empty);
      return;
    }
    state.servers.forEach((server) => {
      const card = make("article", "server-card");
      const head = make("div", "server-card-head");
      const title = make("div", "server-title");
      const initial = Array.from(server.displayName || "S")[0]?.toUpperCase() || "S";
      title.append(
        make("span", "server-icon", initial),
        (() => {
          const copy = make("div", "server-title-copy");
          copy.append(make("strong", null, server.displayName), make("span", null, server.id));
          return copy;
        })()
      );
      head.append(title, statusBadge(server.status));
      card.appendChild(head);

      const meta = make("div", "server-meta");
      const fields = [
        ["最近心跳", server.lastSeenAt ? formatFullDate(server.lastSeenAt) : "—"],
        ["密钥前缀", server.keyPrefix || "—"],
        ["密钥状态", server.keyStatus ? statusLabel(server.keyStatus) : "—"],
        ["服务器 ID", server.id || "—"]
      ];
      fields.forEach(([label, value]) => {
        const div = make("div");
        div.append(make("span", null, label), make("strong", null, value));
        meta.appendChild(div);
      });
      card.appendChild(meta);
      dom.serverGrid.appendChild(card);
    });
  }

  function populateServerOptions() {
    const parseSelected = dom.parseServer.value;
    clear(dom.parseServer);
    dom.parseServer.appendChild(optionElement("", "请选择服务器"));
    state.servers.forEach((server) => {
      dom.parseServer.appendChild(optionElement(server.id, server.displayName || server.id));
    });
    if (state.servers.some((server) => server.id === parseSelected)) dom.parseServer.value = parseSelected;
    populateStorageServerOptions();
  }

  async function handleParseSubmit(event) {
    event.preventDefault();
    dom.parseResult.hidden = true;
    dom.parseResult.textContent = "";
    if (!dom.parseForm.reportValidity()) return;

    const serverId = dom.parseServer.value;
    const dimension = dom.parseDimension.value;
    const x = Number(dom.parseX.value);
    const y = Number(dom.parseY.value);
    const z = Number(dom.parseZ.value);
    const radius = Number(dom.parseRadius.value);
    if (!serverId) {
      showToast("请选择目标服务器", "error");
      return;
    }
    if (![x, y, z, radius].every((value) => Number.isInteger(value)) || radius < 1 || radius > 128) {
      showToast("请填写有效的坐标与半径（1-128）", "error");
      return;
    }

    setBusy(dom.parseSubmit, true, "提交解析…");
    try {
      const payload = await apiFetch(`/api/admin/servers/${encodeURIComponent(serverId)}/parse`, {
        method: "POST",
        body: { dimension, x, y, z, radius }
      });
      dom.parseResult.hidden = false;
      dom.parseResult.textContent = `解析命令已提交\n${prettyJson(unwrap(payload))}`;
      showToast("区域解析命令已提交", "success");
      await loadServers({ force: true, silent: true });
    } catch (error) {
      dom.parseResult.hidden = false;
      dom.parseResult.textContent = `解析失败：${error.message}`;
      showToast(error.message || "区域解析失败", "error");
    } finally {
      setBusy(dom.parseSubmit, false);
    }
  }

  /* ------------------------------------------------------------------
     Item review
     ------------------------------------------------------------------ */

  async function ensureItemCatalog() {
    if (state.itemCatalogLoaded || state.loadingItemCatalog) return;
    state.loadingItemCatalog = true;
    try {
      const payload = await apiFetch("/api/admin/items");
      state.adminItems = extractList(payload, ["items"]).map(normalizeAdminItem).filter((item) => item.id);
      state.itemCatalogLoaded = true;
      if (state.section === "storage") renderStorage();
      if (state.section === "recoveries") {
        renderRecoveriesTable();
        renderDiscrepanciesTable();
      }
    } catch (_) {
      // Item names are a display enhancement; the rest of the console remains usable.
    } finally {
      state.loadingItemCatalog = false;
    }
  }

  async function loadAdminItems(options = {}) {
    if (state.loading.items) return;
    state.loading.items = true;
    state.errors.items = "";
    if (!options.silent) renderTableLoading(dom.itemsTable, 7, "正在读取物品目录…");

    try {
      const payload = await apiFetch("/api/admin/items");
      state.adminItems = extractList(payload, ["items"]).map(normalizeAdminItem).filter((item) => item.id);
      state.itemCatalogLoaded = true;
      renderAdminItems();
    } catch (error) {
      state.errors.items = error.message || "物品目录加载失败";
      state.adminItems = [];
      renderAdminItems();
    } finally {
      state.loading.items = false;
    }
  }

  function normalizeAdminItem(item) {
    if (!item || typeof item !== "object") return {};
    const filter = item.filter && typeof item.filter === "object" ? item.filter : {};
    return {
      ...item,
      id: item.id || item.itemKey || item.item_key || item.namespaceId || "",
      namespaceId: item.namespaceId || item.namespace_id || item.itemKey || "",
      displayName: item.displayName || item.display_name || item.name || "未命名物品",
      category: item.category || "未分类",
      obtainable: item.obtainable !== false && item.baseObtainable !== false,
      filterAction: item.filterAction || item.filter_action || filter.action || "",
      filterNote: item.filterNote || item.filter_note || filter.note || item.filterReason || ""
    };
  }

  function renderAdminItems() {
    clear(dom.itemsTable);
    clear(dom.itemsFootMeta);
    if (state.errors.items) {
      renderTableError(dom.itemsTable, state.errors.items, () => loadAdminItems({ force: true }));
      dom.itemsPanelCount.textContent = "0";
      dom.itemsFootMeta.textContent = "读取失败";
      return;
    }

    let rows = state.adminItems.slice();
    if (state.itemSearch) {
      rows = rows.filter((item) => matches(item, [
        item.displayName, item.namespaceId, item.id, item.category, item.filterNote
      ], state.itemSearch));
    }
    if (state.itemFilter) {
      rows = rows.filter((item) => item.filterAction === state.itemFilter);
    }
    dom.itemsPanelCount.textContent = String(rows.length);
    dom.itemsFootMeta.textContent = `显示 ${Math.min(state.itemsVisible, rows.length)} / ${rows.length} 件 · 目录共 ${state.adminItems.length} 件`;

    if (!rows.length) {
      renderTableEmpty(dom.itemsTable, "没有符合条件的物品", "调整关键词或过滤条件后重试。");
      dom.itemsLoadMore.hidden = true;
      return;
    }

    const table = createTable(["物品", "分类", "物品 ID", "默认状态", "过滤标记", "备注", "操作"]);
    rows.slice(0, state.itemsVisible).forEach((item) => {
      const tr = document.createElement("tr");
      const nameCell = make("td", "cell-item");
      const wrapper = make("div", "item-review-name");
      const icon = make("img", "review-icon");
      icon.alt = "";
      icon.loading = "lazy";
      icon.src = `/assets/item-icons/${encodeURIComponent(item.id || item.namespaceId || "")}.png`;
      icon.addEventListener("error", () => icon.replaceWith(make("span", "review-glyph", firstGlyph(item.displayName))));
      wrapper.appendChild(icon);
      const copy = make("div", "cell-stack");
      copy.append(make("span", "cell-title", item.displayName), make("span", "cell-sub", item.namespaceId || item.id));
      wrapper.appendChild(copy);
      nameCell.appendChild(wrapper);
      tr.appendChild(nameCell);
      tr.appendChild(tdText(item.category, "nowrap"));
      tr.appendChild(tdText(item.id, "mono wrap-cell"));
      tr.appendChild(tdNode(obtainableBadge(item.obtainable)));
      tr.appendChild(tdNode(filterState(item.filterAction)));
      const note = make("td", "filter-note");
      note.textContent = item.filterNote || "—";
      note.title = item.filterNote || "";
      tr.appendChild(note);
      const actionCell = make("td", "cell-actions");
      const actions = make("div", "row-actions");
      actions.appendChild(smallButton("白名单", "btn-success-soft", () => openFilterItemModal(item, "allow")));
      actions.appendChild(smallButton("黑名单", "btn-danger-soft", () => openFilterItemModal(item, "deny")));
      actionCell.appendChild(actions);
      tr.appendChild(actionCell);
      table.tbody.appendChild(tr);
    });
    dom.itemsTable.appendChild(table.wrap);
    dom.itemsLoadMore.hidden = rows.length <= state.itemsVisible;
    dom.itemsLoadMore.textContent = `加载更多（剩余 ${rows.length - state.itemsVisible} 件）`;
  }

  function obtainableBadge(obtainable) {
    return make("span", `status-badge ${obtainable ? "status-allowed" : "status-denied"}`, obtainable ? "可获取" : "不可获取");
  }

  function filterState(action) {
    const label = action === "allow" ? "白名单" : action === "deny" ? "黑名单" : "继承默认";
    const classValue = action === "allow" ? "allow" : action === "deny" ? "deny" : "inherit";
    const stateNode = make("span", `filter-state ${classValue}`);
    stateNode.append(make("i", null, "●"), document.createTextNode(label));
    return stateNode;
  }

  function openFilterItemModal(item, action) {
    const actionLabel = action === "allow" ? "加入白名单" : "加入黑名单";
    const field = buildField("过滤说明", "textarea");
    field.input.rows = 3;
    field.input.maxLength = 500;
    field.input.placeholder = "说明设置原因或审核依据（可选）…";
    const body = make("div", "modal-fields");
    body.appendChild(make("p", "recovery-note", action === "allow"
      ? "白名单会覆盖物品的默认禁止状态，让申请人可以获取该物品。"
      : "黑名单会阻止申请人选择该物品，已有申请不会自动取消。"));
    body.appendChild(field.field);

    openModal({
      title: actionLabel,
      description: `${item.displayName} · ${item.id}`,
      body,
      confirmText: action === "allow" ? "设为白名单" : "设为黑名单",
      danger: action === "deny",
      onConfirm: async () => {
        await apiFetch(`/api/admin/items/${encodeURIComponent(item.id)}/filter`, {
          method: "PATCH",
          body: { action, note: field.input.value.trim() }
        });
        showToast(`${item.displayName} 已${actionLabel}`, "success");
        await loadAdminItems({ force: true, silent: true });
        return true;
      }
    });
  }

  /* ------------------------------------------------------------------
     Audit
     ------------------------------------------------------------------ */

  async function loadAudits(options = {}) {
    if (state.loading.audits) return;
    state.loading.audits = true;
    state.errors.audits = "";
    if (!options.silent) renderTableLoading(dom.auditsTable, 6, "正在读取审计日志…");

    try {
      const payload = await apiFetch("/api/admin/audits?limit=100");
      state.audits = extractList(payload, ["audits", "logs"]).map(normalizeAudit);
      renderAudits();
    } catch (error) {
      state.errors.audits = error.message || "审计日志加载失败";
      state.audits = [];
      renderAudits();
    } finally {
      state.loading.audits = false;
    }
  }

  function normalizeAudit(item) {
    if (!item || typeof item !== "object") return {};
    return {
      ...item,
      id: item.id || "",
      actorType: item.actorType || item.actor_type || "",
      actorId: item.actorId || item.actor_id || "",
      action: item.action || "",
      subjectType: item.subjectType || item.subject_type || "",
      subjectId: item.subjectId || item.subject_id || "",
      detailsJson: item.detailsJson || item.details_json || "",
      ip: item.ip || "",
      createdAt: item.createdAt || item.created_at || ""
    };
  }

  function renderAudits() {
    clear(dom.auditsTable);
    if (state.errors.audits) {
      renderTableError(dom.auditsTable, state.errors.audits, () => loadAudits({ force: true }));
      dom.auditsPanelCount.textContent = "0";
      return;
    }
    let rows = state.audits.slice();
    if (state.auditSearch) {
      rows = rows.filter((item) => matches(item, [
        item.actorType, item.actorId, item.action, item.subjectType, item.subjectId, item.ip, item.detailsJson
      ], state.auditSearch));
    }
    dom.auditsPanelCount.textContent = String(rows.length);
    if (!rows.length) {
      renderTableEmpty(dom.auditsTable, "暂无审计记录", "管理员操作或系统事件会写入审计日志。");
      return;
    }
    const table = createTable(["时间", "操作人", "动作", "对象", "IP", "详情"]);
    rows.forEach((item) => {
      const tr = document.createElement("tr");
      tr.appendChild(tdText(formatFullDate(item.createdAt), "nowrap"));
      tr.appendChild(cellStack(`${item.actorType || "—"}${item.actorId ? ` · ${item.actorId}` : ""}`, "", "nowrap"));
      const actionCell = make("td");
      const badge = make("span", "audit-action", item.action || "—");
      actionCell.appendChild(badge);
      tr.appendChild(actionCell);
      tr.appendChild(cellStack(item.subjectType || "—", item.subjectId || "", "mono"));
      tr.appendChild(tdText(item.ip || "—", "mono nowrap"));
      const detailCellNode = make("td", "cell-actions");
      const detailButton = smallButton("查看", "btn-ghost", () => openAuditDetails(item));
      detailButton.classList.add("audit-details-btn");
      detailCellNode.appendChild(detailButton);
      tr.appendChild(detailCellNode);
      table.tbody.appendChild(tr);
    });
    dom.auditsTable.appendChild(table.wrap);
  }

  function openAuditDetails(item) {
    const body = document.createElement("div");
    const grid = make("div", "detail-grid");
    grid.appendChild(detailCell("时间", formatFullDate(item.createdAt, true)));
    grid.appendChild(detailCell("操作人", `${item.actorType || "—"} · ${item.actorId || "—"}`));
    grid.appendChild(detailCell("动作", item.action || "—"));
    grid.appendChild(detailCell("对象", `${item.subjectType || "—"} · ${item.subjectId || "—"}`));
    grid.appendChild(detailCell("IP", item.ip || "—"));
    body.appendChild(grid);
    const pre = make("pre", "code-block", prettyJson(item.detailsJson) || "无详细信息");
    body.appendChild(pre);
    openModal({
      title: "审计记录详情",
      description: item.action || "操作详情",
      body,
      cancelText: "关闭",
      showConfirm: false
    });
  }

  /* ------------------------------------------------------------------
     Alerts
     ------------------------------------------------------------------ */

  async function loadAlerts() {
    if (!state.isLoggedIn) return;
    try {
      const payload = await apiFetch("/api/admin/alerts");
      state.alerts = extractList(payload, ["alerts"]).map(normalizeAlert);
      renderAlerts();
    } catch (_) {
      // Alerts are supplementary; a failed alert request must never break the console.
    }
  }

  function normalizeAlert(alert) {
    if (!alert || typeof alert !== "object") return {};
    return {
      ...alert,
      id: alert.id || "",
      level: alert.level || "info",
      code: alert.code || "",
      message: alert.message || "",
      applicationId: alert.applicationId || alert.application_id || "",
      taskId: alert.taskId || alert.task_id || "",
      acknowledged: alert.acknowledged === true,
      createdAt: alert.createdAt || alert.created_at || ""
    };
  }

  function renderAlerts() {
    clear(dom.alertsList);
    const unread = state.alerts.filter((alert) => !alert.acknowledged).length;
    dom.alertCount.textContent = String(unread);
    dom.alertCount.classList.toggle("visible", unread > 0);
    dom.alertsMeta.textContent = state.alerts.length ? `${unread} 条未确认 / 共 ${state.alerts.length} 条` : "暂无告警";
    if (!state.alerts.length) {
      dom.alertsList.appendChild(make("div", "table-empty", "当前没有系统告警"));
      return;
    }
    state.alerts.forEach((alert) => {
      const item = make("div", "alert-item");
      item.dataset.level = alert.level;
      const dot = make("span", "alert-dot");
      const copy = make("div", "alert-item-copy");
      copy.appendChild(make("strong", null, `${alert.code || "ALERT"} · ${ALERT_LEVEL_LABELS[alert.level] || alert.level}`));
      copy.appendChild(make("p", null, alert.message || "无告警内容"));
      const meta = [formatDate(alert.createdAt, true)];
      if (alert.applicationId) meta.push(`申请 #${shortId(alert.applicationId)}`);
      if (alert.taskId) meta.push(`任务 #${shortId(alert.taskId)}`);
      copy.appendChild(make("time", null, meta.join(" · ")));
      item.append(dot, copy);
      dom.alertsList.appendChild(item);
    });
  }

  /* ------------------------------------------------------------------
     Shared DOM, tables, modal, toast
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

  function optionElement(value, label) {
    const option = document.createElement("option");
    option.value = value;
    option.textContent = label;
    return option;
  }

  function textOf(value, fallback = "—") {
    if (value === null || value === undefined || value === "") return fallback;
    return String(value);
  }

  function numberOr(value, fallback) {
    const number = Number(value);
    return Number.isFinite(number) ? number : fallback;
  }

  function numericOrNull(value) {
    if (value === null || value === undefined || value === "") return null;
    const number = Number(value);
    return Number.isFinite(number) ? number : null;
  }

  function prop(object, names, fallback = undefined) {
    if (!object || typeof object !== "object") return fallback;
    for (const name of names) {
      if (Object.prototype.hasOwnProperty.call(object, name)) return object[name];
    }
    const lowerEntries = Object.keys(object).map((key) => [key.toLowerCase(), object[key]]);
    for (const name of names) {
      const found = lowerEntries.find(([key]) => key === name.toLowerCase());
      if (found) return found[1];
    }
    return fallback;
  }

  function findCount(object, keys) {
    if (!object || typeof object !== "object") return 0;
    const lower = {};
    Object.entries(object).forEach(([key, value]) => { lower[key.toLowerCase()] = value; });
    for (const key of keys) {
      if (Number.isFinite(Number(lower[key.toLowerCase()]))) return Number(lower[key.toLowerCase()]);
    }
    return 0;
  }

  function statusLabel(status) {
    return STATUS_LABELS[status] || status || "未知状态";
  }

  function statusBadge(status) {
    const key = STATUS_CLASS[status] || (STATUS_LABELS[status] ? `status-${status}` : "status-unknown");
    return make("span", `status-badge ${key}`, statusLabel(status));
  }

  function isPending(status) {
    return ["pending", "pending_approval", "requested", "open", "change_pending"].includes(status);
  }

  function dimensionLabel(value) {
    if (!value) return "未知维度";
    return DIMENSION_LABELS[value] || value;
  }

  function containerLabel(value) {
    if (!value) return "未知容器";
    return CONTAINER_LABELS[value] || value;
  }

  function stageLabel(stage) {
    const labels = {
      before_dispatch: "下发前",
      after_dispatch: "下发后",
      executing: "执行中",
      delivered: "送达后",
      recovery: "回收阶段"
    };
    return labels[stage] || stage || "未知阶段";
  }

  function formatNumber(value) {
    const number = Number(value);
    if (!Number.isFinite(number)) return "—";
    try {
      return new Intl.NumberFormat("zh-CN").format(number);
    } catch (_) {
      return String(number);
    }
  }

  function formatDate(value, withYear = false) {
    if (!value) return "—";
    const date = value instanceof Date ? value : new Date(value);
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

  function shortId(value) {
    if (!value) return "—";
    const text = String(value);
    return text.length > 12 ? `${text.slice(0, 8)}…` : text;
  }

  function firstGlyph(name) {
    const clean = String(name || "?").replace(/^[^\p{L}\p{N}]+/u, "");
    return Array.from(clean)[0] || "?";
  }

  function matches(item, values, term) {
    if (!term) return true;
    const haystack = values.filter((value) => value !== null && value !== undefined).join(" ").toLowerCase();
    return haystack.includes(term);
  }

  function locationShort(location) {
    if (!location) return "—";
    return `${textOf(location.serverId)} · ${dimensionLabel(location.dimension)} (${location.x}, ${location.y}, ${location.z})`;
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

  function detailCell(label, value, mono) {
    const cell = make("div", "detail-cell");
    cell.appendChild(make("span", "detail-label", label));
    const text = make("span", `detail-value${mono ? " mono" : ""}`, textOf(value));
    text.title = textOf(value);
    cell.appendChild(text);
    return cell;
  }

  function cellStack(title, subtitle, extraClass, titleAttr) {
    const cell = make("td", extraClass || "");
    cell.appendChild(make("span", "cell-title", title));
    if (subtitle) cell.appendChild(make("span", "cell-sub", subtitle));
    if (titleAttr) cell.title = titleAttr;
    return cell;
  }

  function tdText(value, className, titleAttr) {
    const cell = make("td", className || "");
    cell.textContent = textOf(value);
    if (titleAttr) cell.title = titleAttr;
    return cell;
  }

  function tdNode(node) {
    const cell = document.createElement("td");
    cell.appendChild(node);
    return cell;
  }

  function targetCell(target) {
    const cell = make("td", "wrap-cell");
    if (!target) {
      cell.textContent = "—";
      return cell;
    }
    cell.appendChild(make("span", "cell-title", `${textOf(target.serverId)} · ${dimensionLabel(target.dimension)}`));
    cell.appendChild(make("span", "cell-sub", `${target.x}, ${target.y}, ${target.z} · ${containerLabel(target.containerType)}`));
    return cell;
  }

  function createTable(columns) {
    const wrap = make("div", "table-wrap");
    const table = make("table", "data-table");
    const thead = document.createElement("thead");
    const headerRow = document.createElement("tr");
    columns.forEach((column) => {
      const th = document.createElement("th");
      th.scope = "col";
      th.textContent = column;
      headerRow.appendChild(th);
    });
    thead.appendChild(headerRow);
    const tbody = document.createElement("tbody");
    table.append(thead, tbody);
    wrap.appendChild(table);
    return { wrap, table, tbody };
  }

  function renderTableLoading(container, colspan, message) {
    clear(container);
    const loading = make("div", "table-loading");
    loading.append(make("span", "spinner"), make("span", null, message || "正在加载…"));
    container.appendChild(loading);
  }

  function renderTableEmpty(container, title, description) {
    clear(container);
    const empty = make("div", "table-empty");
    empty.append(
      make("span", "empty-icon", "◇"),
      make("strong", null, title || "暂无数据"),
      make("p", null, description || "")
    );
    container.appendChild(empty);
  }

  function renderTableError(container, message, retry) {
    clear(container);
    const empty = make("div", "table-empty");
    const button = make("button", "btn btn-outline btn-sm", "重新加载");
    button.type = "button";
    if (retry) button.addEventListener("click", retry);
    empty.append(
      make("span", "empty-icon", "!"),
      make("strong", null, "数据加载失败"),
      make("p", null, message || "请稍后重试"),
      button
    );
    container.appendChild(empty);
  }

  function renderDrawerError(container, message, retry) {
    clear(container);
    const empty = make("div", "empty-state");
    const button = make("button", "btn btn-outline btn-sm", "重新读取");
    button.type = "button";
    if (retry) button.addEventListener("click", retry);
    empty.append(make("span", "empty-icon", "!"), make("strong", null, "详情加载失败"), make("p", null, message || "请稍后重试"), button);
    container.appendChild(empty);
  }

  function renderInlineError(container, message, retry) {
    renderTableError(container, message, retry);
  }

  function smallButton(label, className, handler) {
    const button = make("button", `btn ${className}`, label);
    button.type = "button";
    button.addEventListener("click", (event) => {
      event.stopPropagation();
      handler();
    });
    return button;
  }

  function textBlock(message) {
    const body = document.createElement("div");
    body.appendChild(make("p", "requirement-text", message));
    return body;
  }

  function buildField(labelText, type) {
    const field = make("div", "field");
    const label = make("label", null, labelText);
    const input = document.createElement(type === "textarea" ? "textarea" : "input");
    if (type === "textarea") {
      input.className = "textarea";
    } else {
      input.className = "input";
      input.type = type || "text";
    }
    field.append(label, input);
    return { field, input, label };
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

  function parseMaybeJson(value) {
    if (!value) return null;
    if (typeof value === "object") return value;
    try {
      return JSON.parse(value);
    } catch (_) {
      return value;
    }
  }

  function itemName(itemId) {
    if (!itemId) return "未知物品";
    const item = state.adminItems.find((entry) => entry.id === itemId || entry.namespaceId === itemId);
    return item ? item.displayName : itemId;
  }

  function openTextModal(title, message) {
    const body = document.createElement("div");
    body.appendChild(make("p", "requirement-text", message || "—"));
    openModal({ title, body, cancelText: "关闭", showConfirm: false });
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
    toast.appendChild(make("span", "toast-icon", type === "success" ? "✓" : type === "error" ? "!" : type === "warning" ? "!" : "·"));
    toast.appendChild(make("span", "toast-copy", message));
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
    const locked = !dom.adminDrawerRoot.hidden || dom.modalRoot.firstElementChild !== null;
    document.body.classList.toggle("no-scroll", locked);
  }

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
    const cancelButton = make("button", "btn btn-ghost", options.cancelText || "取消");
    cancelButton.type = "button";
    cancelButton.addEventListener("click", closeModal);
    foot.appendChild(cancelButton);

    let confirmButton = null;
    if (options.showConfirm !== false) {
      confirmButton = make("button", `btn ${options.danger ? "btn-danger" : "btn-primary"}`, options.confirmText || "确认");
      confirmButton.type = "button";
      foot.appendChild(confirmButton);
    }

    panel.append(head, body, foot);
    layer.append(backdrop, panel);
    dom.modalRoot.appendChild(layer);
    syncScrollLock();

    const setError = (message) => { inlineError.textContent = message || ""; };
    if (confirmButton) {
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
    }

    const focusTarget = body.querySelector("input, textarea, select");
    window.setTimeout(() => {
      if (focusTarget) focusTarget.focus();
      else if (confirmButton) confirmButton.focus();
      else cancelButton.focus();
    }, 30);
  }

  function closeModal() {
    clear(dom.modalRoot);
    syncScrollLock();
  }
})();
