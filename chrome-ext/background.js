importScripts("payload.js");

const syncAlarmName = "gemini-payload-sync";
const syncIntervalMinutes = 3;
let isSending = false;

chrome.runtime.onInstalled.addListener(() => {
  chrome.declarativeContent.onPageChanged.removeRules(undefined, () => {
    if (chrome.runtime.lastError) {
      console.error("Failed to reset page visibility rules:", chrome.runtime.lastError.message);
      return;
    }

    chrome.declarativeContent.onPageChanged.addRules(
      [{
        conditions: [
          new chrome.declarativeContent.PageStateMatcher({
            pageUrl: {
              hostEquals: "gemini.google.com",
              schemes: ["https"]
            }
          })
        ],
        actions: [new chrome.declarativeContent.ShowAction()]
      }],
      () => {
        if (chrome.runtime.lastError) {
          console.error("Failed to register page visibility rules:", chrome.runtime.lastError.message);
        }
      }
    );
  });
});

async function getSyncState() {
  const { syncState } = await chrome.storage.local.get("syncState");
  return syncState || { enabled: false };
}

function broadcastSyncState(syncState) {
  chrome.runtime.sendMessage({ type: "sync-state", syncState }, () => {
    void chrome.runtime.lastError;
  });
}

async function updateSyncStatus(message, state, accounts) {
  const syncState = await getSyncState();
  syncState.status = { message, state };
  if (Array.isArray(accounts)) {
    syncState.accounts = accounts;
  }
  await chrome.storage.local.set({ syncState });
  broadcastSyncState(syncState);
  return syncState;
}

async function stopSync(message) {
  await chrome.alarms.clear(syncAlarmName);
  const syncState = await getSyncState();
  syncState.enabled = false;
  syncState.status = { message, state: "" };
  await chrome.storage.local.set({ syncState });
  broadcastSyncState(syncState);
  return syncState;
}

async function syncTab() {
  if (isSending) {
    return;
  }

  const syncState = await getSyncState();
  if (!syncState.enabled) {
    return;
  }

  isSending = true;
  try {
    let tab;
    try {
      tab = await chrome.tabs.get(syncState.tabId);
    } catch {
      await stopSync(syncState.messages.currentTabUnavailable);
      return;
    }

    if (!tab.url) {
      await updateSyncStatus(syncState.messages.currentTabUnavailable, "error");
      return;
    }

    const pageUrl = new URL(tab.url);
    if (pageUrl.protocol !== "https:" || pageUrl.hostname !== "gemini.google.com") {
      await stopSync(syncState.messages.openGemini);
      return;
    }

    await updateSyncStatus(syncState.messages.sending, "");
    const payload = await Payload.create(tab.url, syncState.messages.accountLookupFailed);
    const encryptedPayload = await Payload.encrypt(payload);
    const target = new URL(syncState.target);
    const response = await fetch(target.href, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(encryptedPayload),
      signal: AbortSignal.timeout(20000)
    });

    if (!response.ok) {
      const detail = (await response.text()).trim().slice(0, 200);
      throw new Error(`${syncState.messages.httpError}${response.status}${detail ? `: ${detail}` : ""}`);
    }

    await updateSyncStatus(syncState.messages.sentSuccess, "success", payload.accounts);
  } catch (error) {
    const message = error instanceof Error ? error.message : syncState.messages.sendFailed;
    await updateSyncStatus(message, "error");
  } finally {
    isSending = false;
  }
}

async function startSync({ tabId, target, messages }) {
  const tab = await chrome.tabs.get(tabId);
  const previousState = await getSyncState();
  const syncState = {
    enabled: true,
    tabId,
    incognito: tab.incognito === true,
    target,
    messages,
    ...(Array.isArray(previousState.accounts) ? { accounts: previousState.accounts } : {}),
    status: { message: messages.sending, state: "" }
  };
  await chrome.storage.local.set({ target, syncState });
  await chrome.alarms.create(syncAlarmName, { periodInMinutes: syncIntervalMinutes });
  broadcastSyncState(syncState);
  await syncTab();
  return getSyncState();
}

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (message.type === "get-sync-state") {
    getSyncState().then(sendResponse, error => sendResponse({ error: error.message }));
    return true;
  }

  if (message.type === "start-sync") {
    startSync(message).then(sendResponse, error => sendResponse({ error: error.message }));
    return true;
  }

  if (message.type === "stop-sync") {
    stopSync(message.message).then(sendResponse, error => sendResponse({ error: error.message }));
    return true;
  }

  return false;
});

chrome.alarms.onAlarm.addListener(alarm => {
  if (alarm.name === syncAlarmName) {
    void syncTab();
  }
});

chrome.tabs.onRemoved.addListener(async tabId => {
  const syncState = await getSyncState();
  if (syncState.enabled && syncState.tabId === tabId) {
    await stopSync(syncState.messages.currentTabUnavailable);
  }
});

chrome.tabs.onUpdated.addListener(async (tabId, changeInfo) => {
  if (!changeInfo.url) {
    return;
  }
  const syncState = await getSyncState();
  if (syncState.enabled && syncState.tabId === tabId) {
    const pageUrl = new URL(changeInfo.url);
    if (pageUrl.protocol !== "https:" || pageUrl.hostname !== "gemini.google.com") {
      await stopSync(syncState.messages.openGemini);
    }
  }
});
