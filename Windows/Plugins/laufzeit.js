// Umgebung für Plugins im Format von Nuvio. Gebaut wird daraus mit „bauen.sh“ die Datei plugin-laufzeit.js, dieselbe für Windows, Android und Apple.
//
// Ein Plugin sieht nur, was hier steht: fetch, Zeitgeber, console und die drei Bausteine cheerio, crypto-js und axios. An Dateien, die App oder die Anmeldung kommt es nicht.
// Die App stellt eine einzige Funktion bereit: __host(art, nummer, text). Antworten bringt sie mit __deliver(art, nummer, text) zurück.
import * as cheerio from "cheerio/lib/slim";
import CryptoJS from "crypto-js";

const world = globalThis, host = world.__host, waiting = new Map(), timers = new Map();
let counter = 0;
delete world.__host;

const say = (level) => (...parts) => host("log", 0, level + " " + parts.map((part) => typeof part === "string" ? part : part instanceof Error ? part.message : safe(part)).join(" ").slice(0, 2000));
const safe = (value) => { try { return JSON.stringify(value) ?? String(value); } catch { return String(value); } };
world.console = { log: say("log"), info: say("info"), warn: say("warn"), error: say("error"), debug: say("debug"), trace: () => {} };

// Zeitgeber

const later = (work, pause, parts, repeats) => {
  const id = ++counter;
  timers.set(id, { work: () => work(...parts), pause: Math.max(0, Number(pause) || 0), repeats });
  host("timer", id, String(timers.get(id).pause));
  return id;
};
world.setTimeout = (work, pause, ...parts) => later(work, pause, parts, false);
world.setInterval = (work, pause, ...parts) => later(work, Math.max(10, pause || 0), parts, true);
world.setImmediate = (work, ...parts) => later(work, 0, parts, false);
world.clearTimeout = world.clearInterval = world.clearImmediate = (id) => { timers.delete(id); };
if (!world.queueMicrotask) world.queueMicrotask = (work) => { Promise.resolve().then(work); };

// Texte und Bytes

const LETTERS = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
const encode64 = (bytes) => {
  let text = "";
  for (let place = 0; place < bytes.length; place += 3) {
    const part = (bytes[place] << 16) | ((bytes[place + 1] || 0) << 8) | (bytes[place + 2] || 0);
    text += LETTERS[part >> 18] + LETTERS[(part >> 12) & 63] + (place + 1 < bytes.length ? LETTERS[(part >> 6) & 63] : "=") + (place + 2 < bytes.length ? LETTERS[part & 63] : "=");
  }
  return text;
};
const decode64 = (text) => {
  text = String(text).replace(/[\s=]+/g, "").replace(/-/g, "+").replace(/_/g, "/");
  const bytes = new Uint8Array(Math.floor(text.length * 3 / 4));
  let store = 0, bits = 0, place = 0;
  for (const letter of text) {
    const value = LETTERS.indexOf(letter);
    if (value < 0) throw new Error("Ungültiges Base64");
    store = ((store << 6) | value) & 0xffffff;
    bits += 6;
    if (bits >= 8) bytes[place++] = (store >> (bits -= 8)) & 255;
  }
  return bytes;
};
const encodeText = (text) => {
  const bytes = [];
  for (const letter of String(text)) {
    const code = letter.codePointAt(0);
    if (code < 0x80) bytes.push(code);
    else if (code < 0x800) bytes.push(0xc0 | (code >> 6), 0x80 | (code & 63));
    else if (code < 0x10000) bytes.push(0xe0 | (code >> 12), 0x80 | ((code >> 6) & 63), 0x80 | (code & 63));
    else bytes.push(0xf0 | (code >> 18), 0x80 | ((code >> 12) & 63), 0x80 | ((code >> 6) & 63), 0x80 | (code & 63));
  }
  return Uint8Array.from(bytes);
};
const viewOf = (data) => data instanceof Uint8Array ? data : ArrayBuffer.isView(data) ? new Uint8Array(data.buffer, data.byteOffset, data.byteLength) : new Uint8Array(data || 0);
const decodeText = (data) => {
  const bytes = viewOf(data);
  let text = "";
  for (let place = 0; place < bytes.length;) {
    const first = bytes[place++];
    const more = first < 0x80 ? 0 : first >= 0xf0 ? 3 : first >= 0xe0 ? 2 : first >= 0xc0 ? 1 : -1;
    if (more < 0) { text += "\ufffd"; continue; }
    let code = more === 0 ? first : first & (0x3f >> more);
    for (let step = 0; step < more; step++) code = (code << 6) | ((bytes[place++] || 0) & 63);
    text += code > 0x10ffff ? "\ufffd" : String.fromCodePoint(code);
  }
  return text;
};
const latin = (bytes) => { let text = ""; for (const value of viewOf(bytes)) text += String.fromCharCode(value); return text; };
if (!world.btoa) world.btoa = (text) => encode64(Uint8Array.from(String(text), (letter) => letter.charCodeAt(0) & 255));
if (!world.atob) world.atob = (text) => latin(decode64(text));
if (!world.TextEncoder) world.TextEncoder = class { get encoding() { return "utf-8"; } encode(text = "") { return encodeText(text); } };
if (!world.TextDecoder) world.TextDecoder = class { constructor(kind = "utf-8") { this.encoding = kind.toLowerCase(); } decode(data) { return /^(latin1|iso-8859-1|ascii|windows-1252)$/.test(this.encoding) ? latin(data) : decodeText(data); } };

class SmallBuffer extends Uint8Array {
  static from(value, kind) {
    if (typeof value !== "string") return new SmallBuffer(Array.from(value instanceof ArrayBuffer ? new Uint8Array(value) : value));
    const bytes = kind === "base64" || kind === "base64url" ? decode64(value) : kind === "hex" ? (value.match(/../g) || []).map((pair) => parseInt(pair, 16))
      : kind === "binary" || kind === "latin1" ? Array.from(value, (letter) => letter.charCodeAt(0) & 255) : encodeText(value);
    return new SmallBuffer(Array.from(bytes));
  }
  static alloc(size) { return new SmallBuffer(size); }
  static isBuffer(value) { return value instanceof SmallBuffer; }
  static concat(list) { return new SmallBuffer(list.flatMap((part) => Array.from(part))); }
  toString(kind = "utf8") {
    return kind === "base64" ? encode64(this) : kind === "base64url" ? encode64(this).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "")
      : kind === "hex" ? Array.from(this, (value) => value.toString(16).padStart(2, "0")).join("") : kind === "binary" || kind === "latin1" ? latin(this) : decodeText(this);
  }
}
world.Buffer = SmallBuffer;

// Adressen

const plain = (text) => { try { return decodeURIComponent(text.replace(/\+/g, " ")); } catch { return text; } };
const coded = (text) => encodeURIComponent(text).replace(/%20/g, "+").replace(/[!'()~]/g, (letter) => "%" + letter.charCodeAt(0).toString(16).toUpperCase());
class SmallParams {
  constructor(from = "", changed) {
    this._changed = changed;
    this._list = typeof from === "string" ? from.replace(/^\?/, "").split("&").filter(Boolean).map((part) => { const place = part.indexOf("="); return place < 0 ? [plain(part), ""] : [plain(part.slice(0, place)), plain(part.slice(place + 1))]; })
      : Array.from(from && from[Symbol.iterator] ? from : Object.entries(from || {}), ([name, value]) => [String(name), String(value)]);
  }
  _tell() { if (this._changed) this._changed(this.toString()); }
  get(name) { const found = this._list.find((part) => part[0] === name); return found ? found[1] : null; }
  getAll(name) { return this._list.filter((part) => part[0] === name).map((part) => part[1]); }
  has(name) { return this._list.some((part) => part[0] === name); }
  append(name, value) { this._list.push([String(name), String(value)]); this._tell(); }
  delete(name) { this._list = this._list.filter((part) => part[0] !== name); this._tell(); }
  set(name, value) {
    const place = this._list.findIndex((part) => part[0] === name);
    this._list = this._list.filter((part, index) => part[0] !== name || index === place);
    if (place < 0) this._list.push([String(name), String(value)]); else this._list[this._list.findIndex((part) => part[0] === name)] = [String(name), String(value)];
    this._tell();
  }
  sort() { this._list.sort((one, other) => one[0] < other[0] ? -1 : one[0] > other[0] ? 1 : 0); this._tell(); }
  forEach(work) { this._list.forEach(([name, value]) => work(value, name, this)); }
  entries() { return this._list.map((part) => [...part])[Symbol.iterator](); }
  keys() { return this._list.map((part) => part[0])[Symbol.iterator](); }
  values() { return this._list.map((part) => part[1])[Symbol.iterator](); }
  [Symbol.iterator]() { return this.entries(); }
  toString() { return this._list.map(([name, value]) => coded(name) + "=" + coded(value)).join("&"); }
}
const PARTS = /^([a-z][a-z0-9+.-]*:)(?:\/\/(?:([^/?#@]*)@)?(\[[^\]]*\]|[^/?#:]*)(?::(\d*))?)?([^?#]*)(\?[^#]*)?(#.*)?$/i;
const PORTS = { "http:": "80", "https:": "443" };
const tidy = (path) => {
  const found = [], parts = path.split("/");
  parts.forEach((part, place) => {
    const isLast = place === parts.length - 1;
    if (part === "..") { if (found.length > 1) found.pop(); if (isLast) found.push(""); } else if (part === ".") { if (isLast) found.push(""); } else found.push(part);
  });
  return found.join("/") || "/";
};
class SmallURL {
  constructor(text, base) {
    text = String(text).trim();
    let found = PARTS.exec(text);
    if (!found || (!/^[a-z][a-z0-9+.-]*:/i.test(text))) {
      if (base === undefined) throw new TypeError("Invalid URL: " + text);
      const from = base instanceof SmallURL ? base : new SmallURL(base);
      const path = text.startsWith("//") ? from.protocol + text : text.startsWith("/") ? from.origin + text : text.startsWith("?") ? from.origin + from.pathname + text
        : text.startsWith("#") ? from.origin + from.pathname + from.search + text : text === "" ? from.origin + from.pathname + from.search : from.origin + from.pathname.replace(/[^/]*$/, "") + text;
      found = PARTS.exec(path);
      if (!found) throw new TypeError("Invalid URL: " + text);
    }
    this.protocol = found[1].toLowerCase();
    [this.username, this.password] = ((found[2] || "") + ":").split(":");
    this.hostname = (found[3] || "").toLowerCase();
    if (!this.hostname && PORTS[this.protocol]) throw new TypeError("Invalid URL: " + text);
    this.port = found[4] && found[4] !== PORTS[this.protocol] ? found[4] : "";
    const clean = (part) => part.replace(/[ "<>`{}]|[^\x21-\x7e]+/g, (letters) => encodeURIComponent(letters));
    this.pathname = clean(this.hostname ? tidy(found[5] || "/") : found[5]);
    this.hash = found[7] && found[7] !== "#" ? found[7] : "";
    this._setSearch(clean(found[6] || ""));
  }
  _setSearch(text) { this._search = text && text !== "?" ? (text.startsWith("?") ? text : "?" + text) : ""; this.searchParams = new SmallParams(this._search, (next) => { this._search = next ? "?" + next : ""; }); }
  get search() { return this._search; }
  set search(text) { this._setSearch(String(text)); }
  get host() { return this.hostname + (this.port ? ":" + this.port : ""); }
  set host(text) { [this.hostname, this.port = ""] = String(text).split(":"); }
  get origin() { return this.hostname ? this.protocol + "//" + this.host : "null"; }
  get href() { return this.protocol + (this.hostname ? "//" + (this.username ? this.username + (this.password ? ":" + this.password : "") + "@" : "") + this.host : "") + this.pathname + this.search + this.hash; }
  toString() { return this.href; }
  toJSON() { return this.href; }
  static canParse(text, base) { try { new SmallURL(text, base); return true; } catch { return false; } }
}
if (!world.URL) world.URL = SmallURL;
if (!world.URLSearchParams) world.URLSearchParams = SmallParams;

// Abbrechen

class SmallSignal {
  constructor() { this.aborted = false; this.reason = undefined; this._list = []; this.onabort = null; }
  addEventListener(_, work) { this._list.push(work); }
  removeEventListener(_, work) { this._list = this._list.filter((other) => other !== work); }
  throwIfAborted() { if (this.aborted) throw this.reason; }
  _stop(reason) {
    if (this.aborted) return;
    this.aborted = true;
    this.reason = reason || Object.assign(new Error("The operation was aborted."), { name: "AbortError" });
    if (this.onabort) this.onabort({ type: "abort" });
    this._list.forEach((work) => work({ type: "abort" }));
  }
  static timeout(pause) { const signal = new SmallSignal(); setTimeout(() => signal._stop(Object.assign(new Error("The operation timed out."), { name: "TimeoutError" })), pause); return signal; }
  static abort(reason) { const signal = new SmallSignal(); signal._stop(reason); return signal; }
}
world.AbortSignal = SmallSignal;
world.AbortController = class { constructor() { this.signal = new SmallSignal(); } abort(reason) { this.signal._stop(reason); } };

// Netz

class SmallHeaders {
  constructor(from) {
    this._map = new Map();
    if (from instanceof SmallHeaders) from._map.forEach((value, name) => this._map.set(name, value));
    else if (from) for (const [name, value] of Array.isArray(from) ? from : Object.entries(from)) if (value !== undefined && value !== null) this.append(name, Array.isArray(value) ? value.join(", ") : value);
  }
  get(name) { return this._map.get(String(name).toLowerCase()) ?? null; }
  has(name) { return this._map.has(String(name).toLowerCase()); }
  set(name, value) { this._map.set(String(name).toLowerCase(), String(value)); }
  append(name, value) { const known = this.get(name); this.set(name, known === null ? value : known + ", " + value); }
  delete(name) { this._map.delete(String(name).toLowerCase()); }
  forEach(work) { this._map.forEach((value, name) => work(value, name, this)); }
  getSetCookie() { return this._cookies || []; }
  entries() { return this._map.entries(); }
  keys() { return this._map.keys(); }
  values() { return this._map.values(); }
  [Symbol.iterator]() { return this._map.entries(); }
  raw() { return Object.fromEntries(Array.from(this._map, ([name, value]) => [name, [value]])); }
}
world.Headers = SmallHeaders;

class SmallForm { constructor() { this._list = []; } append(name, value) { this._list.push([String(name), String(value)]); } set(name, value) { this._list = this._list.filter((part) => part[0] !== name); this.append(name, value); } get(name) { return (this._list.find((part) => part[0] === name) || [null, null])[1]; } entries() { return this._list[Symbol.iterator](); } [Symbol.iterator]() { return this.entries(); } }
world.FormData = SmallForm;

class SmallResponse {
  constructor(body = "", answer = {}) {
    this._text = typeof body === "string" ? body : "";
    this._data = answer.data;
    this.status = answer.status ?? 200;
    this.statusText = answer.statusText || "";
    this.ok = this.status >= 200 && this.status < 300;
    this.url = answer.url || "";
    this.redirected = !!answer.redirected;
    this.headers = new SmallHeaders(answer.headers);
    this.headers._cookies = answer.cookies || [];
    this.bodyUsed = false;
    this.type = "basic";
  }
  _bytes() { return this._data !== undefined && this._data !== null ? decode64(this._data) : encodeText(this._text); }
  async text() { return this._text || !this._data ? this._text : decodeText(this._bytes()); }
  async json() { return JSON.parse((await this.text()).replace(/^\ufeff/, "")); }
  async arrayBuffer() { const bytes = this._bytes(); return bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength); }
  async bytes() { return this._bytes(); }
  clone() { return Object.assign(Object.create(SmallResponse.prototype), this); }
}
world.Response = SmallResponse;

world.fetch = (target, options = {}) => new Promise((resolve, reject) => {
  const from = target && typeof target === "object" && target.url && !(target instanceof world.URL) ? target : null;
  options = { ...(from || {}), ...options };
  const headers = new SmallHeaders(options.headers);
  let body = options.body;
  if (body instanceof world.URLSearchParams) {
    if (!headers.has("content-type")) headers.set("content-type", "application/x-www-form-urlencoded;charset=UTF-8");
    body = body.toString();
  } else if (body instanceof SmallForm) {
    const mark = "----pluuu" + Math.random().toString(36).slice(2);
    headers.set("content-type", "multipart/form-data; boundary=" + mark);
    body = body._list.map(([name, value]) => `--${mark}\r\nContent-Disposition: form-data; name="${name}"\r\n\r\n${value}\r\n`).join("") + `--${mark}--\r\n`;
  }
  const isText = typeof body === "string";
  const signal = options.signal;
  if (signal && signal.aborted) { reject(signal.reason); return; }
  const id = ++counter;
  waiting.set(id, { resolve, reject });
  if (signal && signal.addEventListener) signal.addEventListener("abort", () => { if (waiting.delete(id)) { host("stop", id, ""); reject(signal.reason); } });
  const list = {};
  headers.forEach((value, name) => { list[name] = value; });
  host("fetch", id, JSON.stringify({
    url: String(from ? from.url : target), method: String(options.method || "GET").toUpperCase(), headers: list, follows: options.redirect !== "manual" && options.redirect !== "error",
    text: isText ? body : undefined, data: body !== undefined && body !== null && !isText ? encode64(viewOf(body)) : undefined,
  }));
});

const failure = (message, config, response) => Object.assign(new Error(message), { name: "AxiosError", isAxiosError: true, config, response, code: response ? "ERR_BAD_RESPONSE" : "ERR_NETWORK" });
const makeAxios = (base = {}) => {
  const request = async (one, other) => {
    const config = typeof one === "string" ? { ...(other || {}), url: one } : { ...one };
    const all = { ...base, ...config, headers: { ...((base.headers && base.headers.common) || {}), ...base.headers, ...config.headers } };
    delete all.headers.common;
    let url = all.baseURL && !/^[a-z]+:\/\//i.test(all.url || "") ? all.baseURL.replace(/\/+$/, "") + "/" + String(all.url || "").replace(/^\/+/, "") : all.url;
    const extra = all.params instanceof world.URLSearchParams ? all.params : new world.URLSearchParams(Object.fromEntries(Object.entries(all.params || {}).filter(([, value]) => value !== undefined && value !== null)));
    if (String(extra)) url += (url.includes("?") ? "&" : "?") + extra;
    let body = all.data;
    const isPlain = body && typeof body === "object" && !(body instanceof world.URLSearchParams) && !(body instanceof SmallForm) && !ArrayBuffer.isView(body) && !(body instanceof ArrayBuffer);
    if (isPlain) { body = JSON.stringify(body); if (!Object.keys(all.headers).some((name) => name.toLowerCase() === "content-type")) all.headers["Content-Type"] = "application/json"; }
    let answer;
    try { answer = await fetch(url, { method: all.method || "GET", headers: all.headers, body, signal: all.signal || (all.timeout ? AbortSignal.timeout(all.timeout) : undefined), redirect: all.maxRedirects === 0 ? "manual" : "follow" }); }
    catch (error) { throw failure(error.message, all); }
    let data;
    if (all.responseType === "arraybuffer") data = await answer.arrayBuffer();
    else { data = await answer.text(); if (all.responseType !== "text") try { data = JSON.parse(data); } catch { /* bleibt Text */ } }
    const headers = {};
    answer.headers.forEach((value, name) => { headers[name] = value; });
    if (answer.headers.getSetCookie().length) headers["set-cookie"] = answer.headers.getSetCookie();
    const result = { data, status: answer.status, statusText: answer.statusText, headers, config: all, request: { responseURL: answer.url, res: { responseUrl: answer.url } } };
    const isFine = all.validateStatus === null ? true : all.validateStatus ? all.validateStatus(answer.status) : answer.ok;
    if (!isFine) throw failure("Request failed with status code " + answer.status, all, result);
    return result;
  };
  const axios = (one, other) => request(one, other);
  axios.request = request;
  for (const method of ["get", "delete", "head", "options"]) axios[method] = (url, config) => request({ ...config, url, method });
  for (const method of ["post", "put", "patch"]) axios[method] = (url, data, config) => request({ ...config, url, data, method });
  axios.create = (config) => makeAxios({ ...base, ...config });
  axios.defaults = base;
  axios.interceptors = { request: { use() {}, eject() {} }, response: { use() {}, eject() {} } };
  axios.isAxiosError = (error) => !!(error && error.isAxiosError);
  axios.default = axios;
  return axios;
};

// Bausteine

const axios = makeAxios({ headers: {} });
const open = Object.assign(Object.create(null), { cheerio, "crypto-js": CryptoJS, axios });
world.global = world.window = world.self = world;
world.navigator = world.navigator || { userAgent: "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36" };
world.process = { env: {}, platform: "pluuu", version: "", versions: {}, nextTick: (work, ...parts) => queueMicrotask(() => work(...parts)) };
const require = (name) => {
  name = String(name).replace(/^node:/, "");
  if (name.startsWith("cheerio")) return { ...cheerio, default: cheerio };
  if (name.startsWith("crypto-js")) { const part = name.split("/")[1]; return part && CryptoJS[{ aes: "AES", md5: "MD5", sha1: "SHA1", sha256: "SHA256" }[part]] || CryptoJS; }
  if (name === "buffer") return { Buffer: SmallBuffer };
  if (name === "node-fetch" || name === "cross-fetch") return Object.assign((...parts) => fetch(...parts), { default: fetch, Headers: SmallHeaders });
  if (name === "url") return { URL: world.URL, URLSearchParams: world.URLSearchParams };
  if (open[name]) return open[name];
  throw new Error(`Cannot find module '${name}'`);
};
world.require = require;
world.cheerio = cheerio;
world.CryptoJS = CryptoJS;
world.axios = axios;

// Ablauf

world.__deliver = (kind, id, text) => {
  if (kind === "timer") {
    const timer = timers.get(id);
    if (!timer) return;
    if (timer.repeats) host("timer", id, String(timer.pause)); else timers.delete(id);
    timer.work();
    return;
  }
  const open = waiting.get(id);
  if (!open) return;
  waiting.delete(id);
  if (kind === "fetch") { const answer = JSON.parse(text); open.resolve(new SmallResponse(answer.text ?? "", answer)); }
  else open.reject(Object.assign(new TypeError("Network request failed"), { cause: text }));
};

const textOf = (value) => typeof value === "string" ? value : typeof value === "number" ? String(value) : undefined;
world.__run = (code, ask) => {
  const { id, type, season, episode, plugin, settings } = JSON.parse(ask);
  const module = { exports: {} };
  world.SCRAPER_ID = plugin;
  world.SCRAPER_SETTINGS = settings || {};
  Promise.resolve().then(() => {
    // Manche Plugins geben die Funktion nicht ausdrücklich heraus.
    new Function("module", "exports", "require", code + "\n;if(typeof getStreams==='function'&&!module.exports.getStreams)module.exports.getStreams=getStreams;")(module, module.exports, require);
    const work = module.exports.getStreams || module.exports.default && module.exports.default.getStreams || world.getStreams;
    if (typeof work !== "function") throw new Error("getStreams fehlt");
    return work(id, type, season ?? null, episode ?? null);
  }).then((found) => host("done", 0, JSON.stringify((Array.isArray(found) ? found : found && found.streams || []).filter((entry) => entry && typeof entry === "object").slice(0, 200).map((entry) => ({
    name: textOf(entry.name), title: textOf(entry.title), description: textOf(entry.description), url: textOf(entry.url && entry.url.url || entry.url), quality: textOf(entry.quality), size: textOf(entry.size), infoHash: textOf(entry.infoHash),
    headers: Object.fromEntries(Object.entries(entry.headers || entry.behaviorHints && entry.behaviorHints.proxyHeaders && entry.behaviorHints.proxyHeaders.request || {}).map(([name, value]) => [name, String(value)])),
    subtitles: (Array.isArray(entry.subtitles) ? entry.subtitles : []).filter((text) => text && textOf(text.url)).slice(0, 20).map((text) => ({ url: text.url, lang: textOf(text.lang || text.language || text.label) })),
  })))), (error) => host("fail", 0, String(error && error.message || error)));
};
