#!/usr/bin/env node
// Local HTTPS relay for the Translate README workflow.
//
// The upstream markdown-translator@v3 action calls the free translate.google.com endpoint through
// got, which has no proxy option. From GitHub-hosted runners that endpoint answers HTTP 429
// ("Sorry..."), while Google's clients5.google.com endpoint serves the same translations. The
// workflow points translate.google.com at 127.0.0.1 in /etc/hosts, and this relay answers the
// action's HTTPS calls with a throwaway certificate (trusted through NODE_EXTRA_CA_CERTS) using
// clients5.google.com, with MyMemory as a fallback.

import fs from "node:fs";
import https from "node:https";
import net from "node:net";
import tls from "node:tls";

const [certPath, keyPath] = process.argv.slice(2);
if (!certPath || !keyPath) {
  console.error("usage: translate-relay.mjs <cert.pem> <key.pem>");
  process.exit(2);
}

const PORT = Number(process.env.RELAY_PORT || 443);
const UPSTREAM_PROXY = process.env.UPSTREAM_PROXY || "";
const MAX_PARALLEL = Number(process.env.RELAY_MAX_PARALLEL || 6);

const cert = fs.readFileSync(certPath);
const key = fs.readFileSync(keyPath);

// ---------------------------------------------------------------------------
// Upstream HTTP over TLS, optionally through an HTTP CONNECT proxy (used only
// for local testing; GitHub-hosted runners reach clients5.google.com directly).

function openTunnel(host, port) {
  return new Promise((resolve, reject) => {
    if (!UPSTREAM_PROXY) {
      const socket = net.connect(port, host);
      socket.once("connect", () => resolve(socket));
      socket.once("error", reject);
      return;
    }
    const proxy = new URL(UPSTREAM_PROXY);
    const socket = net.connect(Number(proxy.port), proxy.hostname);
    let head = "";
    const onData = (chunk) => {
      head += chunk.toString("latin1");
      if (head.indexOf("\r\n\r\n") === -1) return;
      socket.removeListener("data", onData);
      const status = Number(head.split(" ")[1]);
      if (status !== 200) {
        socket.destroy();
        reject(new Error(`proxy CONNECT failed: ${status}`));
        return;
      }
      resolve(socket);
    };
    socket.once("connect", () => {
      socket.write(`CONNECT ${host}:${port} HTTP/1.1\r\nHost: ${host}:${port}\r\n\r\n`);
    });
    socket.on("data", onData);
    socket.once("error", reject);
  });
}

function decodeChunkedBuffer(buf) {
  const parts = [];
  let index = 0;
  while (index < buf.length) {
    const lineEnd = buf.indexOf("\r\n", index);
    if (lineEnd === -1) break;
    const size = parseInt(buf.subarray(index, lineEnd).toString("latin1").split(";")[0], 16);
    if (!size) break;
    const start = lineEnd + 2;
    parts.push(buf.subarray(start, start + size));
    index = start + size + 2;
  }
  return Buffer.concat(parts);
}

async function requestUpstreamText(host, path) {
  const socket = await openTunnel(host, 443);
  return new Promise((resolve, reject) => {
    const tlsSocket = tls.connect({ socket, servername: host }, () => {
      tlsSocket.write(
        `GET ${path} HTTP/1.1\r\n` +
          `Host: ${host}\r\n` +
          "User-Agent: Mozilla/5.0 (compatible; xlide-readme-translation-relay)\r\n" +
          "Accept: application/json, text/html\r\n" +
          "Accept-Encoding: identity\r\n" +
          "Connection: close\r\n\r\n",
      );
    });
    const chunks = [];
    tlsSocket.on("data", (chunk) => chunks.push(chunk));
    tlsSocket.once("error", reject);
    tlsSocket.on("end", () => {
      try {
        const buf = Buffer.concat(chunks);
        const sep = buf.indexOf("\r\n\r\n");
        if (sep === -1) throw new Error("malformed upstream response");
        const head = buf.subarray(0, sep).toString("latin1");
        let body = buf.subarray(sep + 4);
        if (/^transfer-encoding:\s*chunked/im.test(head)) body = decodeChunkedBuffer(body);
        resolve({ status: Number(head.split(" ")[1] || 0), body: body.toString("utf8") });
      } catch (error) {
        reject(error);
      }
    });
  });
}

async function requestUpstreamJson(host, path) {
  let lastError = null;
  for (let attempt = 1; attempt <= 6; attempt++) {
    try {
      const { status, body } = await requestUpstreamText(host, path);
      if (status === 200) return JSON.parse(body);
      lastError = new Error(`HTTP ${status} from ${host}`);
    } catch (error) {
      lastError = error;
    }
    await new Promise((resolve) => setTimeout(resolve, attempt * 1000));
  }
  throw lastError || new Error(`request to ${host} failed`);
}

// ---------------------------------------------------------------------------
// Translation through clients5.google.com, falling back to MyMemory.

function extractTranslated(value) {
  if (typeof value === "string") return value;
  if (!Array.isArray(value)) return "";
  let out = "";
  for (const item of value) {
    if (typeof item === "string") {
      out += item;
    } else if (Array.isArray(item)) {
      out += typeof item[0] === "string" ? item[0] : extractTranslated(item);
    }
  }
  return out;
}

const PRESERVED_WORDS =
  /^(?:xlide(?:_vbide|_vscode)?|rubberduck|windows|microsoft(?:\s+365)?|excel|word|powerpoint|access|github|git(?:\s+for\s+windows)?|vim|monaco|vbe|mit)$/i;

function shouldPreserve(core) {
  if (PRESERVED_WORDS.test(core)) return true;
  if (/^@[\w-]+$/.test(core)) return true;
  if (!/\s/.test(core) && /\//.test(core)) return true;
  if (/^[\w-]+\.(?:md|txt|json|ya?ml|png|svg|exe)$/i.test(core)) return true;
  return false;
}

async function translateCore(text, source, target) {
  const core = text.replace(/\s+/g, " ").trim();
  if (!core || !/[A-Za-z]/.test(core)) return core;
  if (shouldPreserve(core)) return core;

  const params = new URLSearchParams({
    client: "dict-chrome-ex",
    sl: source || "auto",
    tl: target,
    q: core,
  });
  try {
    const json = await requestUpstreamJson(
      "clients5.google.com",
      `/translate_a/t?${params.toString()}`,
    );
    const translated = extractTranslated(json);
    if (translated.trim()) return translated;
  } catch {
    // Fall through to the secondary provider.
  }

  const pair = `${!source || source === "auto" ? "en" : source}|${target}`;
  const fallbackParams = new URLSearchParams({ q: core, langpair: pair });
  const json = await requestUpstreamJson(
    "api.mymemory.translated.net",
    `/get?${fallbackParams.toString()}`,
  );
  const translated = json?.responseData?.translatedText;
  if (typeof translated === "string" && translated.trim() && !/MYMEMORY WARNING/i.test(translated)) {
    return translated;
  }
  throw new Error("no translation returned");
}

// ---------------------------------------------------------------------------
// Small concurrency limiter.

let active = 0;
const waiting = [];
function acquire() {
  if (active < MAX_PARALLEL) {
    active++;
    return Promise.resolve();
  }
  return new Promise((resolve) => waiting.push(resolve));
}
function release() {
  active--;
  const next = waiting.shift();
  if (next) {
    active++;
    next();
  }
}

async function translateWithSpacing(text, source, target) {
  await acquire();
  try {
    const match = /^(\s*)([\s\S]*?)(\s*)$/.exec(text);
    const [, lead, core, trail] = match;
    const translated = await translateCore(core, source, target);
    return lead + translated + trail;
  } finally {
    release();
  }
}

function singlePayload(translated, source) {
  const detected = !source || source === "auto" ? "en" : source;
  return JSON.stringify([
    [[translated, null, null, null, null]],
    null,
    detected,
    null,
    null,
    null,
    null,
    null,
    [[detected]],
  ]);
}

function sendJson(res, status, json) {
  return new Promise((resolve) => {
    res.writeHead(status, { "Content-Type": "application/json; charset=utf-8" });
    res.end(json, resolve);
  });
}

// ---------------------------------------------------------------------------
// HTTPS server that speaks translate.google.com's two request shapes.

function handleRequest(req, res) {
  const url = new URL(req.url, "https://translate.google.com");

  if (req.method === "GET" && (url.pathname === "/" || url.pathname === "")) {
    const hour = Math.floor(Date.now() / 3600000);
    const html = `<html><body><script>tkk:'${hour}.0'</script></body></html>`;
    res.writeHead(200, {
      "Content-Type": "text/html; charset=utf-8",
      "Content-Length": Buffer.byteLength(html),
    });
    res.end(html);
    return;
  }

  if (url.pathname === "/translate_a/single") {
    const chunks = [];
    req.on("data", (chunk) => chunks.push(chunk));
    req.on("end", async () => {
      try {
        let q = url.searchParams.get("q");
        if (q == null && chunks.length) {
          q = new URLSearchParams(Buffer.concat(chunks).toString("utf8")).get("q");
        }
        if (q == null) throw new Error("missing q parameter");
        const source = url.searchParams.get("sl") || "auto";
        const target = url.searchParams.get("tl") || "zh-CN";
        const translated = await translateWithSpacing(q, source, target);
        console.log(`[relay] translated ${q.length} chars`);
        await sendJson(res, 200, singlePayload(translated, source));
      } catch (error) {
        console.error(`[relay] translation failed: ${error.message}`);
        res.writeHead(500, { "Content-Type": "text/plain; charset=utf-8" });
        res.end(String(error.message));
      }
    });
    return;
  }

  console.error(`[relay] unexpected request ${req.method} ${url.pathname}`);
  res.writeHead(404, { "Content-Type": "text/plain; charset=utf-8" });
  res.end("not found");
}

const relay = https.createServer({ key, cert }, handleRequest);
relay.on("tlsClientError", () => {});
relay.on("clientError", () => {});
relay.listen(PORT, "127.0.0.1", () => {
  console.log(`[relay] listening on 127.0.0.1:${PORT}`);
});
