const DEFAULT_TARGET = "http://localhost:5078";

const isSimplifiedChinese = /^zh(?:-(?:CN|SG|Hans))?$/i.test(navigator.language || "") || /^zh-(CN|SG|Hans)/i.test(navigator.language || "");
const translations = {
  zh: {
    title: "Gemini Cookie 发送器",
    destination: "目标地址",
    startSync: "开始同步",
    stopSync: "停止同步",
    jsonOutput: "发送的 JSON",
    normalMode: "普通模式",
    incognitoMode: "无痕模式",
    sending: "正在发送…",
    syncStopped: "同步已停止。",
    invalidUrl: "请输入有效的目标地址。",
    invalidHttpUrl: "目标地址必须是有效的 HTTP 或 HTTPS 地址，且不能包含登录凭据。",
    currentTabUnavailable: "无法读取当前标签页地址。",
    openGemini: "请先打开 https://gemini.google.com/。",
    permissionDenied: "未获得访问目标地址的权限。",
    sentSuccess: "发送成功。",
    sendFailed: "发送失败。",
    unableToReadSettings: "无法读取设置：",
    accountLookupFailed: "无法读取 Google 账户列表。请确认当前 Gemini 会话已登录，然后重试。",
    httpError: "目标地址返回 HTTP "
  },
  en: {
    title: "Gemini Cookie Sender",
    destination: "Destination",
    startSync: "Start Sync",
    stopSync: "Stop Sync",
    jsonOutput: "Sent JSON",
    normalMode: "Regular mode",
    incognitoMode: "Incognito mode",
    sending: "Sending…",
    syncStopped: "Sync stopped.",
    invalidUrl: "Please enter a valid target URL.",
    invalidHttpUrl: "The target must be a valid HTTP or HTTPS URL and must not contain credentials.",
    currentTabUnavailable: "Unable to read the current tab URL.",
    openGemini: "Please open https://gemini.google.com first.",
    permissionDenied: "Permission to access the target URL was not granted.",
    sentSuccess: "Sent successfully.",
    sendFailed: "Failed to send.",
    unableToReadSettings: "Unable to read settings: ",
    accountLookupFailed: "Unable to read the Google account list. Confirm that you are signed in to Gemini and try again.",
    httpError: "Target returned HTTP "
  }
};
const uiLanguage = isSimplifiedChinese ? "zh" : "en";
const t = translations[uiLanguage];

document.documentElement.lang = uiLanguage === "zh" ? "zh-CN" : "en";
document.querySelectorAll("[data-i18n]").forEach(element => {
  element.textContent = t[element.dataset.i18n];
});
document.querySelectorAll("[data-i18n-aria]").forEach(element => {
  element.setAttribute("aria-label", t[element.dataset.i18nAria]);
});

const targetInput = document.querySelector("#target");
const sendButton = document.querySelector("#send");
const statusMessage = document.querySelector("#status");
const jsonOutput = document.querySelector("#json-output");
let isSyncing = false;
let syncAccounts;
sendButton.textContent = t.startSync;

function setStatus(message, state = "") {
  statusMessage.textContent = message;
  statusMessage.dataset.state = state;
}

async function getActiveTab() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab) {
    throw new Error(t.currentTabUnavailable);
  }
  return tab;
}

async function loadTarget() {
  const { target } = await chrome.storage.local.get("target");
  if (typeof target === "string" && target.trim()) {
    targetInput.value = target;
  }
}

function updateSyncState(syncState) {
  if (Array.isArray(syncState.accounts)) {
    syncAccounts = syncState.accounts;
  }
  isSyncing = Boolean(syncState.enabled);
  sendButton.textContent = isSyncing ? t.stopSync : t.startSync;
  const output = {};
  if (typeof syncState.incognito === "boolean") {
    output.mode = syncState.incognito ? t.incognitoMode : t.normalMode;
  }
  if (syncAccounts) {
    output.accounts = syncAccounts;
  }
  jsonOutput.textContent = Object.keys(output).length ? JSON.stringify(output, null, 2) : "";
  if (syncState.status) {
    setStatus(syncState.status.message, syncState.status.state);
  }
}

async function loadSyncState() {
  const syncState = await chrome.runtime.sendMessage({ type: "get-sync-state" });
  if (syncState.error) {
    throw new Error(syncState.error);
  }
  updateSyncState(syncState);
}

function parseTarget(value) {
  let target;
  try {
    target = new URL(value.trim());
  } catch {
    throw new Error(t.invalidUrl);
  }

  if (!["http:", "https:"].includes(target.protocol) || target.username || target.password) {
    throw new Error(t.invalidHttpUrl);
  }

  return target;
}

sendButton.addEventListener("click", async () => {
  try {
    if (isSyncing) {
      const syncState = await chrome.runtime.sendMessage({
        type: "stop-sync",
        message: t.syncStopped
      });
      if (syncState.error) {
        throw new Error(syncState.error);
      }
      updateSyncState(syncState);
      return;
    }

    const target = parseTarget(targetInput.value);
    const tab = await getActiveTab();
    if (!tab.url) {
      throw new Error(t.currentTabUnavailable);
    }

    const pageUrl = new URL(tab.url);
    if (pageUrl.protocol !== "https:" || pageUrl.hostname !== "gemini.google.com") {
      throw new Error(t.openGemini);
    }

    const permissionGranted = await chrome.permissions.request({
      origins: [`${target.protocol}//${target.hostname}/*`]
    });
    if (!permissionGranted) {
      throw new Error(t.permissionDenied);
    }

    const syncState = await chrome.runtime.sendMessage({
      type: "start-sync",
      tabId: tab.id,
      target: target.href,
      messages: {
        accountLookupFailed: t.accountLookupFailed,
        currentTabUnavailable: t.currentTabUnavailable,
        httpError: t.httpError,
        openGemini: t.openGemini,
        sendFailed: t.sendFailed,
        sentSuccess: t.sentSuccess,
        sending: t.sending
      }
    });
    if (syncState.error) {
      throw new Error(syncState.error);
    }
    updateSyncState(syncState);
  } catch (error) {
    setStatus(error instanceof Error ? error.message : t.sendFailed, "error");
  }
});

chrome.runtime.onMessage.addListener(message => {
  if (message.type === "sync-state") {
    if (Array.isArray(message.syncState.accounts)) {
      syncAccounts = message.syncState.accounts;
    }
    updateSyncState(message.syncState);
  }
});

Promise.all([loadTarget(), loadSyncState()]).catch(error => {
  setStatus(`${t.unableToReadSettings}${error.message}`, "error");
});
