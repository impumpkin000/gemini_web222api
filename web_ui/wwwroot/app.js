const english = {
  pageTitle: "Gemini Web API · System Management",
  pageHeading: "System Management",
  heartbeatChecking: "Checking…",
  heartbeatOnline: "Online",
  heartbeatOffline: "Offline",
  languageLabel: "Language",
  guideTitle: "User Guide",
  guideStartup: `<h2>Startup and Ports</h2><p>The Web UI listens on <code>http://localhost:5078</code> by default. Specify a port with a command-line argument:</p><pre><code>web_ui.exe --urls http://localhost:6080</code></pre>`,
  guideAccounts: `<h2>Account Groups and Proxy</h2><p>Paste a complete Gemini web Cookie to save it encrypted as an account group. One group can contain multiple signed-in Google accounts. When sent by the extension, the account group is named after the first account in <code>accounts[0]</code>. The service checks the login session every 30 minutes. Refresh succeeds only when the page contains a non-empty session token; groups are automatically deleted only when the session is confirmed invalid, while network or service errors do not delete groups.</p><h3>Copy a Gemini Cookie from Chrome</h3><ol class="cookie-steps"><li>Open <code>https://gemini.google.com/</code> in Chrome, sign in, and confirm the account currently signed in.</li><li>Press <kbd>F12</kbd> or right-click the page and select “Inspect” to open Chrome DevTools.</li><li>Open the <strong>Network</strong> tab and enable <strong>Preserve log</strong>.</li><li>Enter <code>gemini.google.com</code> in the DevTools filter, or select the <code>Doc</code> filter type, then refresh the Gemini page.</li><li>Select the first document request to <code>gemini.google.com</code> in the request list. It usually starts with the domain or the home-page path.</li><li>Open <strong>Headers</strong> on the right and expand <strong>Request Headers</strong>. If headers are not visible, enable <strong>View source</strong>.</li><li>Find the <code>Cookie</code> request-header line, right-click it, and select “Copy value”.</li><li>Paste the complete Cookie value into this page's Cookie field and save. Duplicate Cookie values will not be added again.</li><li>When finished, close the Gemini page for this account in Chrome and do not open it again.</li></ol><h3>Send Cookies with the Extension</h3><ol class="cookie-steps"><li>Open and sign in to <code>https://gemini.google.com/</code> in Chrome, and confirm the active account.</li><li>Click the extension button, then click <strong>Send</strong>. The extension encrypts the data with the public key included in its download before sending.</li></ol><p class="usage-warning"><strong>Security:</strong> A Cookie is equivalent to a login credential and can be used to access your Gemini account. Never screenshot, forward, or publish a complete Cookie. To invalidate it, sign out of Gemini from your Google Account when it is no longer needed.</p><p>To access Gemini through a proxy, enable an HTTP or HTTPS proxy in Network Proxy and save the proxy address.</p>`, 
  guideChat: `<h2>Chat API</h2><p>OpenAI-compatible format: send <code>model</code>, <code>messages</code>, and an optional <code>stream</code> parameter to <code>POST /v1/chat/completions</code>. Set <code>stream: true</code> to receive OpenAI-compatible SSE chunks as Gemini generates text.</p><pre><code>{
  "model": "gemini-2.5-flash",
  "messages": [{ "role": "user", "content": "Hello" }],
  "stream": false
}</code></pre><p>Use <code>GET /v1/models</code> to view the known model list.</p>`,
  guideMultimodal: `<h2>Multimodal and Files</h2><p><code>/v1/chat/completions</code> supports OpenAI-format <code>image_url</code>, <code>input_image</code>, and <code>input_file</code>. Attachments use base64 data URLs, such as <code>data:image/png;base64,...</code> or <code>data:text/plain;base64,...</code>.</p><p>The request body limit for chat text, images, and files combined is 12 MiB per request; the total attachment limit is 8 MiB.</p><pre><code>{
  "role": "user",
  "content": [
    { "type": "text", "text": "Analyze this image" },
    { "type": "image_url", "image_url": { "url": "data:image/png;base64,..." } }
  ]
}</code></pre>`,
  guideFiles: `<h2>File Responses and Debugging</h2><p>To have the model return a file, include <code>response_format: { "type": "file", "filename": "answer.txt" }</code> in the request. <code>files[0].data</code> in the response contains the UTF-8 file content encoded as base64.</p><p>Debug logs are printed to the server console.</p>`,
  guideExtension: `<h2>Manually Install the Chrome Extension</h2><ol class="cookie-steps"><li>Click “Install Extension” below to download and extract the ZIP.</li><li>Open <code>chrome://extensions/</code> in Chrome and enable <strong>Developer mode</strong> in the upper-right corner.</li><li>Click <strong>Load unpacked</strong> and select the extracted <code>chrome-ext</code> folder.</li><li>Open <code>https://gemini.google.com/</code> and click the extension icon in the toolbar.</li></ol>`,
  installExtension: "Install Extension",
  addAccount: "Add Account Group",
  cookiePlaceholder: "Paste Cookie content",
  saveEncrypted: "Save Encrypted",
  savedAccounts: "Saved Account Groups",
  accountModels: "Account Model Mappings",
  loadingModels: "Loading model catalog…",
  loadingAccounts: "Loading account-group list…",
  refresh: "Refresh",
  loadingAccountList: "Loading account groups…",
  networkProxy: "Network Proxy",
  enableProxy: "Enable proxy",
  proxyAddress: "Proxy address",
  proxyPlaceholder: "e.g. http://127.0.0.1:7890",
  loadingProxy: "Loading proxy settings…",
  proxyTests: "Connection Tests",
  testGeminiSession: "Count Valid Gemini Accounts",
  sendRpcProbe: "Send RPC Probe",
  getModelList: "Get Model List",
  testOutputPlaceholder: "Test results will appear here.",
  saveProxy: "Save Proxy",
  cookieWarning: "Cookies are sensitive credentials. Do not expose this local service to untrusted networks.",
  loadingAccountCount: count => `${count} account group${count === 1 ? "" : "s"}`
};

const englishPhrases = {
  "代理配置已保存。": "Proxy settings saved.",
  "账号 Cookie 已加密保存。": "Account-group Cookie saved encrypted.",
  "正在通过已保存的代理逐一检查所有账号组…": "Checking all account groups one by one through the saved proxy…",
  "Gemini 页面和会话令牌已就绪": "Gemini page and session token are ready",
  "页面可访问，但未发现会话令牌": "Page is reachable, but no session token was found",
  "请求被重定向到其他页面，Cookie 可能失效": "Request redirected to another page; the Cookie may be invalid",
  "Gemini 返回了 HTTP 重定向": "Gemini returned an HTTP redirect",
  "Gemini 返回了 HTTP 错误": "Gemini returned an HTTP error",
  "无最终主机": "No final host",
  "已发现（内容未显示）": "Found (content hidden)",
  "未发现": "Not found",
  "正在通过 Gemini 网页协议发送一次固定探测消息…": "Sending a fixed probe message through the Gemini web protocol…",
  "正在获取模型列表…": "Fetching the model list…",
  "模型列表（": "Model list (",
  " 个）：": "): ",
  "未发现可用模型。": "No available models were found.",
  "模型列表响应格式无效。": "The model list response is invalid.",
  "Gemini 登录页请求失败": "Gemini sign-in page request failed",
  "Gemini RPC 返回 HTTP 错误": "Gemini RPC returned an HTTP error",
  "RPC 已响应，但帧格式无法解析": "RPC responded, but the frame format could not be parsed",
  "RPC 帧不是预期 JSON 格式": "RPC frame is not in the expected JSON format",
  "RPC 已响应，但响应结构未匹配": "RPC responded, but the response shape was not recognized",
  "所有账号配额均不足": "Quota is insufficient for all accounts",
  "Gemini RPC 调用和响应解析成功": "Gemini RPC call and response parsing succeeded",
  "代理已启用": "Proxy enabled",
  "代理未启用": "Proxy disabled",
  "还没有添加账号。": "No account groups have been added yet.",
  "活跃账号": "Active group",
  "组内活跃账号：": "Active Google account: ",
  "已从 Gemini 响应更新 Cookie": "Cookie updated from Gemini response",
  "会话检查正常，Gemini 未返回新 Cookie": "Session check passed; Gemini returned no new Cookie",
  "最近一次自动检查未成功": "The latest automatic check did not succeed",
  "等待自动检查": "Waiting for automatic check",
  "Cookie 已加密保存": "Cookie saved encrypted",
  "自动续期：": "Auto-refresh: ",
  " 个字符": " characters",
  " · 添加于 ": " · Added ",
  " · 最近检查于 ": " · Last checked ",
  " · ": " · ",
  "删除": "Delete",
  "账号已删除。": "Account group deleted.",
  "请求失败（": "Request failed (",
  "）": ")",
  "账号：": "Account: ",
  "会话令牌：": "Session token: ",
  "页面：": "Page: ",
  "会话 HTTP ": "Session HTTP ",
  "RPC HTTP ": "RPC HTTP ",
  "RPC 帧：": "RPC frames: ",
  "响应结构：": "Response shape: ",
  "回复：": "Reply: ",
  " 个账号": " account groups"
};

const languageSelect = document.querySelector("#language-select");
const systemLanguage = navigator.language || navigator.languages?.[0] || "";
const systemUsesSimplifiedChinese = /^zh$/i.test(systemLanguage) || /^zh-(cn|sg|hans)(-|$)/i.test(systemLanguage);
let language = localStorage.getItem("gemini-web-ui-language") || (systemUsesSimplifiedChinese ? "zh" : "en");
language = language === "en" ? "en" : "zh";
languageSelect.value = language;

function translateText(text) {
  if (language === "zh") return text;
  return Object.entries(englishPhrases)
    .sort(([left], [right]) => right.length - left.length)
    .reduce((translated, [chinese, englishText]) => translated.replaceAll(chinese, englishText), text);
}

function applyLanguage() {
  document.documentElement.lang = language === "zh" ? "zh-CN" : "en";
  document.querySelectorAll("[data-i18n]").forEach(element => {
    element.dataset.originalText ??= element.textContent;
    element.textContent = language === "en" ? english[element.dataset.i18n] : element.dataset.originalText;
  });
  document.querySelectorAll("[data-i18n-html]").forEach(element => {
    element.dataset.originalHtml ??= element.innerHTML;
    element.innerHTML = language === "en" ? english[element.dataset.i18nHtml] : element.dataset.originalHtml;
  });
  document.querySelectorAll("[data-i18n-placeholder]").forEach(element => {
    element.dataset.originalPlaceholder ??= element.placeholder;
    element.placeholder = language === "en" ? english[element.dataset.i18nPlaceholder] : element.dataset.originalPlaceholder;
  });
  document.querySelectorAll("[data-i18n-aria-label]").forEach(element => {
    element.dataset.originalAriaLabel ??= element.getAttribute("aria-label");
    element.setAttribute("aria-label", language === "en" ? english[element.dataset.i18nAriaLabel] : element.dataset.originalAriaLabel);
  });
}

applyLanguage();
languageSelect.addEventListener("change", () => {
  language = languageSelect.value;
  localStorage.setItem("gemini-web-ui-language", language);
  applyLanguage();
  showNotice("", false);
  loadAccounts();
  loadModelCatalog();
  loadProxySettings();
});

const accountForm = document.querySelector("#account-form");
const accountList = document.querySelector("#accounts");
const accountCount = document.querySelector("#account-count");
const notice = document.querySelector("#notice");
const proxyForm = document.querySelector("#proxy-form");
const proxyStatus = document.querySelector("#proxy-status");
const proxyTestOutput = document.querySelector("#proxy-test-output");
const heartbeatStatus = document.querySelector("#heartbeat-status");
let modelCatalogLoading = false;
let modelCatalogRefreshRequested = false;
let accountsLoading = false;

loadProxySettings();
loadAccounts();
loadModelCatalog(true);
setInterval(loadAccounts, 5_000);
setInterval(loadModelCatalog, 1_000);

document.querySelector("#gemini-probe-button").addEventListener("click", probeGeminiSession);
document.querySelector("#gemini-rpc-button").addEventListener("click", probeGeminiRpc);
document.querySelector("#model-list-button").addEventListener("click", loadModelList);

proxyForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const submitButton = proxyForm.querySelector("button[type=submit]");
  submitButton.disabled = true;
  try {
    const settings = await apiRequest("/api/admin/proxy", {
      method: "PUT",
      body: JSON.stringify({
        enabled: document.querySelector("#proxy-enabled").checked,
        address: document.querySelector("#proxy-address").value
      })
    });
    renderProxySettings(settings);
    showNotice("代理配置已保存。", false);
  } catch (error) {
    showNotice(error.message, true);
  } finally {
    submitButton.disabled = false;
  }
});

accountForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const cookieInput = document.querySelector("#account-cookie");
  const submitButton = accountForm.querySelector("button[type=submit]");
  submitButton.disabled = true;
  try {
    await apiRequest("/api/admin/accounts", {
      method: "POST",
      body: JSON.stringify({ cookie: cookieInput.value })
    });
    accountForm.reset();
    await loadAccounts();
    await loadModelCatalog();
    showNotice("账号 Cookie 已加密保存。", false);
  } catch (error) {
    cookieInput.value = "";
    if (error.accountSaved) {
      await loadAccounts();
      await loadModelCatalog();
      showNotice(language === "en"
        ? `Account saved, but its model list could not be queried. ${error.message}`
        : `账号已保存，但未能立即查询模型列表。${error.message}`, true);
    } else {
      showNotice(error.message, true);
    }
  } finally {
    submitButton.disabled = false;
  }
});

async function probeGeminiSession() {
  const button = document.querySelector("#gemini-probe-button");
  button.disabled = true;
  showProxyTestResult("正在通过已保存的代理逐一检查所有账号组…", false);
  try {
    const result = await apiRequest("/api/admin/gemini/probe", { method: "POST" });
    if (!result || !Array.isArray(result.groups) || !Number.isInteger(result.validAccountCount)) {
      throw new Error(language === "en"
        ? "The page and service versions do not match. Restart the service, then hard-refresh this page."
        : "页面与服务版本不匹配。请重启服务后强制刷新页面（Ctrl+F5）。");
    }

    const outcomes = language === "en"
      ? {
          session_ready: "Gemini page and session token are ready",
          page_loaded_no_session_token: "Page loaded, but no session token was found",
          redirected_away: "Redirected away; the Cookie may be invalid",
          http_redirect: "Gemini returned an HTTP redirect",
          http_error: "Gemini returned an HTTP error",
          account_not_found: "No more accounts in this group",
          request_error: "Request failed; group scan stopped"
        }
      : {
          session_ready: "Gemini 页面和会话令牌已就绪",
          page_loaded_no_session_token: "页面可访问，但未发现会话令牌",
          redirected_away: "请求被重定向到其他页面，Cookie 可能失效",
          http_redirect: "Gemini 返回了 HTTP 重定向",
          http_error: "Gemini 返回了 HTTP 错误",
          account_not_found: "组内没有更多账号",
          request_error: "请求失败，未能继续检查本组"
        };
    const summary = language === "en"
      ? `Valid accounts: ${result.validAccountCount} · Account groups: ${result.accountGroupCount} · Account-index checks: ${result.accountIndexProbeCount}`
      : `有效账号：${result.validAccountCount} 个 · 账号组：${result.accountGroupCount} 个 · 索引检查：${result.accountIndexProbeCount} 次`;
    const details = [summary];
    for (const group of result.groups) {
      details.push(language === "en"
        ? `${group.accountName}: ${group.validAccountCount} valid account(s)${group.scanCompleted ? "" : " (scan incomplete)"}`
        : `${group.accountName}：有效账号 ${group.validAccountCount} 个${group.scanCompleted ? "" : "（检查未完成）"}`);
      for (const account of group.accounts) {
        const outcome = outcomes[account.outcome] || account.outcome;
        details.push(language === "en"
          ? `  Index ${account.accountIndex}: ${outcome} · HTTP ${account.httpStatus ?? "n/a"} · host ${account.pageHost || "n/a"} · session token ${account.sessionTokenFound ? "found" : "not found"}${account.pageTitle ? ` · ${account.pageTitle}` : ""}`
          : `  索引 ${account.accountIndex}：${outcome} · HTTP ${account.httpStatus ?? "无"} · 主机 ${account.pageHost || "无"} · 会话令牌${account.sessionTokenFound ? "已发现" : "未发现"}${account.pageTitle ? ` · ${account.pageTitle}` : ""}`);
      }
    }
    showProxyTestResult(details.join("\n"), result.validAccountCount === 0 || result.groups.some(group => !group.scanCompleted));
  } catch (error) {
    showProxyTestResult(error.message, true);
  } finally {
    button.disabled = false;
  }
}

async function probeGeminiRpc() {
  const button = document.querySelector("#gemini-rpc-button");
  button.disabled = true;
  showProxyTestResult("正在通过 Gemini 网页协议发送一次固定探测消息…", false);
  let streamedText = "";
  try {
    const response = await fetch("/api/admin/gemini/probe-protocol/stream", {
      method: "POST",
      cache: "no-store",
      headers: { Accept: "text/event-stream" }
    });
    if (!response.ok || !response.body) {
      throw new Error(`请求失败（${response.status}）`);
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    let result = null;
    while (true) {
      const { value, done } = await reader.read();
      buffer += decoder.decode(value, { stream: !done });
      let separator;
      while ((separator = buffer.indexOf("\n\n")) >= 0) {
        const block = buffer.slice(0, separator);
        buffer = buffer.slice(separator + 2);
        let eventName = "message";
        const data = [];
        for (const line of block.split(/\r?\n/)) {
          if (line.startsWith("event:")) eventName = line.slice(6).trim();
          else if (line.startsWith("data:")) data.push(line.slice(5).trimStart());
        }
        if (data.length === 0) continue;
        const payload = JSON.parse(data.join("\n"));
        if (eventName === "upstream") {
          showProxyTestResult(`Gemini RPC HTTP ${payload.statusCode}，等待流式内容…`, false);
        } else if (eventName === "delta") {
          streamedText += payload.text || "";
          showProxyTestResult(`Gemini RPC HTTP 200 · 流式回复：${streamedText}`, false);
        } else if (eventName === "complete") {
          result = payload;
        } else if (eventName === "error") {
          throw new Error(payload.message || "Gemini 流式探测失败。");
        }
      }
      if (done) break;
    }

    if (!result) throw new Error("Gemini 流结束，但未收到完成事件。");
    const outcomes = {
      session_http_error: "Gemini 登录页请求失败",
      session_token_missing: "页面可访问，但未发现会话令牌",
      rpc_http_error: "Gemini RPC 返回 HTTP 错误",
      rpc_frame_parse_error: "RPC 已响应，但帧格式无法解析",
      rpc_json_parse_error: "RPC 帧不是预期 JSON 格式",
      rpc_response_shape_unrecognized: "RPC 已响应，但响应结构未匹配",
      quota_exceeded: "所有账号配额均不足",
      rpc_response_parsed: "Gemini RPC 调用和响应解析成功"
    };
    const details = [
      `账号：${result.accountName}`,
      outcomes[result.outcome] || result.outcome,
      `会话 HTTP ${result.sessionHttpStatus}`,
      result.rpcHttpStatus ? `RPC HTTP ${result.rpcHttpStatus}` : "",
      `会话令牌：${result.sessionTokenFound ? "已发现（内容未显示）" : "未发现"}`,
      `RPC 帧：${result.rpcFrameCount}`,
      result.responseShape ? `响应结构：${result.responseShape}` : "",
      streamedText ? `回复：${streamedText}` : result.responsePreview ? `回复：${result.responsePreview}` : ""
    ].filter(Boolean).join(" · ");
    showProxyTestResult(details, result.outcome !== "rpc_response_parsed");
  } catch (error) {
    showProxyTestResult(error.message, true);
  } finally {
    button.disabled = false;
  }
}

async function loadModelCatalog(refresh = false) {
  if (modelCatalogLoading) {
    modelCatalogRefreshRequested ||= refresh;
    return;
  }
  modelCatalogLoading = true;
  const catalogElement = document.querySelector("#model-catalog");
  try {
    const catalog = await apiRequest(refresh ? "/api/admin/models/refresh" : "/api/admin/models", {
      ...(refresh ? { method: "POST" } : {}),
      signal: AbortSignal.timeout(refresh ? 120_000 : 10_000)
    });
    renderModelCatalog(catalog);
  } catch (error) {
    const message = error.name === "TimeoutError" || error.name === "AbortError"
      ? (language === "en" ? "Timed out loading the model catalog." : "加载模型目录超时，请确认服务已启动后重试。")
      : error.message;
    document.querySelector("#model-summary").textContent = translateText(message);
    catalogElement.replaceChildren(emptyState(translateText(message)));
  } finally {
    modelCatalogLoading = false;
    if (modelCatalogRefreshRequested) {
      modelCatalogRefreshRequested = false;
      void loadModelCatalog(true);
    }
  }
}

function renderModelCatalog(catalog) {
  const catalogElement = document.querySelector("#model-catalog");
  const summary = document.querySelector("#model-summary");
  const accounts = catalog.accounts || [];
  const googleAccountCount = accounts.reduce((count, account) => count + account.googleAccounts.length, 0);
  const modelNames = new Set(accounts.flatMap(account => account.googleAccounts.flatMap(googleAccount => googleAccount.models.map(model => model.name))));
  const refreshedAt = catalog.refreshedAt
    ? new Date(catalog.refreshedAt).toLocaleString(language === "zh" ? "zh-CN" : "en-US")
    : (language === "en" ? "not yet" : "尚未刷新");
  summary.textContent = language === "en"
    ? `${accounts.length} account groups · ${googleAccountCount} Google accounts · ${modelNames.size} model names · Updated ${refreshedAt}`
    : `${accounts.length} 个账号组 · ${googleAccountCount} 个 Google 账号 · ${modelNames.size} 个模型名称 · 更新于 ${refreshedAt}`;

  if (accounts.length === 0) {
    catalogElement.replaceChildren(emptyState(language === "en" ? "No account groups have been added." : "还没有添加账号。"));
    return;
  }

  const fragment = document.createDocumentFragment();
  for (const account of accounts) {
    const accountSection = document.createElement("section");
    accountSection.className = "model-account";
    const accountHeading = document.createElement("h3");
    accountHeading.textContent = account.accountName;
    accountSection.append(accountHeading);

    if (account.googleAccounts.length === 0) {
      accountSection.append(emptyState(language === "en" ? "No model mappings have been discovered." : "尚未发现模型映射。"));
    }

    for (const googleAccount of account.googleAccounts) {
      const googleAccountSection = document.createElement("div");
      googleAccountSection.className = "google-account-models";
      const googleAccountHeading = document.createElement("h4");
      googleAccountHeading.textContent = language === "en" ? `Google account index ${googleAccount.accountIndex}` : `Google 账号索引 ${googleAccount.accountIndex}`;
      googleAccountSection.append(googleAccountHeading);

      const modelList = document.createElement("ul");
      modelList.className = "model-mapping-list";
      for (const model of googleAccount.models) {
        const item = document.createElement("li");
        item.className = "model-mapping-item";
        const name = document.createElement("span");
        name.className = "model-name";
        name.textContent = model.name;
        const id = document.createElement("code");
        id.className = "model-id";
        id.textContent = model.id;
        item.append(name, id);
        modelList.append(item);
      }
      googleAccountSection.append(modelList);
      accountSection.append(googleAccountSection);
    }
    fragment.append(accountSection);
  }
  catalogElement.replaceChildren(fragment);
}

async function loadModelList() {
  const button = document.querySelector("#model-list-button");
  button.disabled = true;
  showProxyTestResult("正在获取模型列表…", false);
  try {
    const result = await apiRequest("/v1/models");
    if (!Array.isArray(result.data)) {
      throw new Error("模型列表响应格式无效。");
    }

    const models = result.data.map(model => model.id).filter(Boolean);
    const details = models.length > 0
      ? `模型列表（${models.length} 个）：\n${models.join("\n")}`
      : "未发现可用模型。";
    showProxyTestResult(details, false);
  } catch (error) {
    showProxyTestResult(error.message, true);
  } finally {
    button.disabled = false;
  }
}

function showProxyTestResult(message, isError) {
  proxyTestOutput.textContent = translateText(message);
  proxyTestOutput.classList.toggle("error", isError);
}

async function loadProxySettings() {
  try {
    const settings = await apiRequest("/api/admin/proxy");
    renderProxySettings(settings);
  } catch (error) {
    proxyStatus.textContent = translateText(error.message);
  }
}

function renderProxySettings(settings) {
  document.querySelector("#proxy-enabled").checked = settings.enabled;
  document.querySelector("#proxy-address").value = settings.address || "";
  proxyStatus.textContent = translateText(settings.enabled ? "代理已启用" : "代理未启用");
}

async function loadAccounts() {
  if (accountsLoading) return;
  accountsLoading = true;
  let responseReceived = false;
  try {
    const accounts = await apiRequest("/api/admin/accounts", {
      signal: AbortSignal.timeout(10_000),
      onResponse: () => {
        responseReceived = true;
        setHeartbeatStatus(true);
      }
    });
    if (!Array.isArray(accounts)) {
      throw new Error("账号列表响应格式无效。");
    }

    accountCount.textContent = language === "en" ? english.loadingAccountCount(accounts.length) : `${accounts.length} 个账号组`;
    renderAccounts(accounts);
    showNotice("", false);
  } catch (error) {
    if (!responseReceived) {
      setHeartbeatStatus(false);
    }
    showNotice(error.message, true);
  } finally {
    accountsLoading = false;
  }
}

function setHeartbeatStatus(isOnline) {
  heartbeatStatus.textContent = language === "en"
    ? (isOnline ? english.heartbeatOnline : english.heartbeatOffline)
    : (isOnline ? "在线" : "离线");
  heartbeatStatus.classList.toggle("online", isOnline);
  heartbeatStatus.classList.toggle("offline", !isOnline);
}

async function apiRequest(path, options = {}) {
  const { onResponse, ...requestOptions } = options;
  const response = await fetch(path, {
    ...requestOptions,
    cache: "no-store",
    headers: {

      ...(options.body ? { "Content-Type": "application/json" } : {}),
      ...options.headers
    }
  });
  onResponse?.(response);
  if (!response.ok) {
    let message = translateText(`请求失败（${response.status}）`);
    let accountSaved = false;
    try {
      const payload = await response.json();
      message = payload.error || payload.title || payload.detail || message;
      accountSaved = payload.accountSaved === true;
    } catch {
      // Keep the status-based message for non-JSON responses.
    }
    const error = new Error(message);
    error.accountSaved = accountSaved;
    throw error;
  }
  return response.status === 204 ? null : response.json();
}

function renderAccounts(accounts) {
  if (accounts.length === 0) {
    accountList.replaceChildren(emptyState(translateText("还没有添加账号。")));
    return;
  }

  const fragment = document.createDocumentFragment();
  for (const account of accounts) {
    const row = document.createElement("article");
    row.className = "account-row";

    const details = document.createElement("div");
    details.className = "account-details";
    const name = document.createElement("h3");
    name.textContent = account.isActive
      ? `${account.name} · ${translateText("活跃账号")} · ${translateText("组内活跃账号：")}${account.activeAccountIndex}`
      : account.name;
    const meta = document.createElement("p");
    const refreshStatus = {
      updated: "已从 Gemini 响应更新 Cookie",
      checked: "会话检查正常，Gemini 未返回新 Cookie",
      failed: "最近一次自动检查未成功"
    }[account.lastCookieRefreshStatus] || "等待自动检查";
    const locale = language === "zh" ? "zh-CN" : "en-US";
    const lastRefresh = account.lastCookieRefreshAt
      ? ` · 最近检查于 ${new Date(account.lastCookieRefreshAt).toLocaleString(locale)}`
      : "";
    meta.textContent = translateText(`Cookie 已加密保存 · ${account.cookieLength} 个字符 · 添加于 ${new Date(account.createdAt).toLocaleString(locale)} · 自动续期：${refreshStatus}${lastRefresh}`);
    details.append(name, meta);

    const removeButton = document.createElement("button");
    removeButton.type = "button";
    removeButton.className = "button button-danger";
    removeButton.textContent = translateText("删除");
    removeButton.addEventListener("click", async () => {
      const confirmMessage = language === "en" ? `Delete account group “${account.name}”?` : `删除账号组“${account.name}”？`;
      if (!window.confirm(confirmMessage)) return;
      removeButton.disabled = true;
      try {
        await apiRequest(`/api/admin/accounts/${encodeURIComponent(account.id)}`, { method: "DELETE" });
        showNotice("账号已删除。", false);
        await loadAccounts();
        await loadModelCatalog();
      } catch (error) {
        showNotice(error.message, true);
        removeButton.disabled = false;
      }
    });

    row.append(details, removeButton);
    fragment.append(row);
  }
  accountList.replaceChildren(fragment);
}

function emptyState(message) {
  const element = document.createElement("div");
  element.className = "empty-state";
  element.textContent = message;
  return element;
}

function showNotice(message, isError) {
  notice.textContent = translateText(message);
  notice.hidden = !message;
  notice.classList.toggle("error", isError);
}


