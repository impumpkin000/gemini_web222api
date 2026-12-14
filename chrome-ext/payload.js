async function readCookies(pageUrl) {
  const cookies = await chrome.cookies.getAll({ url: pageUrl });
  const cookiesByKey = new Map();
  for (const cookie of cookies) {
    const key = `${cookie.domain}\u001f${cookie.name}\u001f${cookie.path}`;
    cookiesByKey.set(key, cookie);
  }
  return [...cookiesByKey.values()];
}

async function readGoogleAccounts(errorMessage) {
  const response = await fetch(
    "https://accounts.google.com/AccountChooser?continue=https%3A%2F%2Fgemini.google.com%2F&hl=en",
    { credentials: "include", redirect: "follow" }
  );
  if (!response.ok) {
    throw new Error(errorMessage);
  }

  const accountPage = await response.text();
  const accounts = new Set();
  const attributePattern = /(?:^|\s)(?:data-email|email)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+))/gi;
  for (const tag of accountPage.matchAll(/<[^>]+>/g)) {
    for (const attribute of tag[0].matchAll(attributePattern)) {
      const email = (attribute[1] || attribute[2] || attribute[3] || "").trim();
      if (/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) {
        accounts.add(email);
      }
    }
  }

  if (accounts.size === 0) {
    throw new Error(errorMessage);
  }
  return [...accounts];
}

function formatCookies(cookies) {
  return Object.fromEntries(cookies.map((cookie) => [cookie.name, cookie.value]));
}

function bytesToBase64(bytes) {
  let binary = "";
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary);
}

function base64ToBytes(value) {
  return Uint8Array.from(atob(value), character => character.charCodeAt(0));
}

async function loadPublicKey() {
  const response = await fetch(chrome.runtime.getURL("key"));
  if (!response.ok) {
    throw new Error(`Unable to load extension public key (HTTP ${response.status}).`);
  }

  const pem = await response.text();
  const encodedKey = pem.replace(/-----BEGIN PUBLIC KEY-----|-----END PUBLIC KEY-----|\s/g, "");
  return crypto.subtle.importKey(
    "spki",
    base64ToBytes(encodedKey),
    { name: "RSA-OAEP", hash: "SHA-256" },
    false,
    ["encrypt"]
  );
}

async function encryptPayload(payload) {
  const publicKey = await loadPublicKey();
  const aesKey = await crypto.subtle.generateKey({ name: "AES-GCM", length: 256 }, true, ["encrypt"]);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const ciphertext = await crypto.subtle.encrypt(
    { name: "AES-GCM", iv },
    aesKey,
    new TextEncoder().encode(JSON.stringify(payload))
  );
  const encryptedKey = await crypto.subtle.encrypt(
    { name: "RSA-OAEP" },
    publicKey,
    await crypto.subtle.exportKey("raw", aesKey)
  );

  return {
    encryptedKey: bytesToBase64(new Uint8Array(encryptedKey)),
    iv: bytesToBase64(iv),
    ciphertext: bytesToBase64(new Uint8Array(ciphertext))
  };
}

async function createPayload(pageUrl, accountLookupError) {
  const cookies = formatCookies(await readCookies(pageUrl));
  const accounts = await readGoogleAccounts(accountLookupError);
  return { magic: "gemini_web222api", url: pageUrl, accounts, cookies };
}

globalThis.Payload = Object.freeze({
  create: createPayload,
  encrypt: encryptPayload
});
