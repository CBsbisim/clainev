/**
 * Clainev prepaid server (Cloudflare Worker + D1)
 *
 *   GET  /get               → landing page: buy Clainev for £1
 *   GET  /welcome?session_id → after the £1 payment: activation code + download button
 *   POST /v1/activate       → app sends the activation code → gets its wallet (≈50 free messages)
 *   GET  /v1/balance        → current balance                            (wallet auth)
 *   POST /v1/messages       → Claude proxy; meters tokens, deducts credit (wallet auth)
 *   GET  /buy?wallet=w_...  → top-up page (£2.99 / £6.99 packs)
 *   POST /webhooks/stripe   → Stripe says a payment succeeded → issue code / add credit
 *
 * What people pay for is the ACTIVATION CODE, not the installer: a shared installer is useless without one.
 * The Claude API key lives only here (as a Worker secret). Users pay first, then spend.
 */

const ANTHROPIC_URL_DEFAULT = "https://api.anthropic.com/v1/messages";

// The only tools the desktop app is allowed to send — stops the wallet being used as a general Claude proxy.
const ALLOWED_TOOLS = new Set([
  "get_desktop_state", "set_theme", "show_widget", "move_widget", "set_dock_app",
  "set_wallpaper_color", "set_wallpaper_file", "set_desktop_icons", "reset_layout", "set_dock_autohide", "set_shortcuts",
]);

// Claude Haiku 5.5 list prices in USD per million tokens == micro-USD per token.
// (Long prompts over 100K tokens are billed at the higher tier.)
const PRICES = {
  normal: { input: 0.10, output: 0.50, cacheWrite: 0.125, cacheRead: 0.01 },
  long:   { input: 0.50, output: 2.50, cacheWrite: 0.625, cacheRead: 0.05 },
  longThreshold: 100_000,
};

const MAX_BODY_BYTES = 200_000;
const MAX_MESSAGES = 60;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    try {
      if (request.method === "GET" && url.pathname === "/get") return landingPage(env);
      if (request.method === "GET" && url.pathname === "/welcome") return await welcomePage(url, env);
      if (request.method === "POST" && url.pathname === "/v1/activate") return await activate(request, env);
      if (request.method === "GET" && url.pathname === "/v1/balance") return await getBalance(request, env);
      if (request.method === "POST" && url.pathname === "/v1/messages") return await proxyMessages(request, env);
      if (request.method === "POST" && url.pathname === "/webhooks/stripe") return await stripeWebhook(request, env);
      if (request.method === "GET" && url.pathname === "/buy") return buyPage(url, env);
      if (request.method === "GET" && url.pathname === "/") return new Response("CLAINEV server OK");
      return apiError(404, "not_found", "Not found");
    } catch (err) {
      console.error("Unhandled error", err && err.stack || err);
      return apiError(500, "server_error", "Server error, please try again.");
    }
  },
};

// ---------------------------------------------------------------- wallets

/**
 * Activation code → wallet.
 * First use: creates the wallet with the included credit.
 * Used again (new PC / reinstall): same wallet + balance, NEW secret — the old install stops working.
 */
async function activate(request, env) {
  let body;
  try { body = await request.json(); } catch { body = {}; }
  const code = normalizeCode(body.code);
  if (!code) return apiError(400, "invalid_code", "That activation code doesn't look right. It should look like CLNV-XXXX-XXXX-XXXX.");

  const license = await env.DB.prepare("SELECT code, wallet_id FROM licenses WHERE code = ?1").bind(code).first();
  if (!license) return apiError(404, "invalid_code", "Activation code not found. Please check it and try again.");

  const secret = base64url(randomBytes(32));
  const secretHash = await sha256Hex(secret);
  let walletId = license.wallet_id;

  if (!walletId) {
    const newId = "w_" + hex(randomBytes(16));
    // claim the code atomically — only one activation can attach the first wallet
    const claim = await env.DB.prepare(
      "UPDATE licenses SET wallet_id = ?1, activated_at = ?2 WHERE code = ?3 AND wallet_id IS NULL"
    ).bind(newId, now(), code).run();
    if (claim.meta?.changes === 1) {
      await env.DB.prepare("INSERT INTO wallets (id, secret_hash, balance, created_at) VALUES (?1, ?2, ?3, ?4)")
        .bind(newId, secretHash, appConfig(env).included_microusd, now()).run();
      walletId = newId;
    } else {
      walletId = (await env.DB.prepare("SELECT wallet_id FROM licenses WHERE code = ?1").bind(code).first()).wallet_id;
    }
  }

  if (walletId && !(await env.DB.prepare("SELECT 1 AS ok FROM wallets WHERE id = ?1").bind(walletId).first())) {
    return apiError(409, "try_again", "Still activating. Please try again in a few seconds.");
  }

  // (re)issue the secret: works for the first activation and for moving to a new PC
  await env.DB.prepare("UPDATE wallets SET secret_hash = ?1 WHERE id = ?2").bind(secretHash, walletId).run();
  const wallet = await env.DB.prepare("SELECT balance FROM wallets WHERE id = ?1").bind(walletId).first();
  return json({ id: walletId, secret, ...balanceInfo(wallet.balance, env) });
}

const CODE_ALPHABET = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I/L
function newActivationCode() {
  const bytes = randomBytes(12);
  const chars = [...bytes].map(b => CODE_ALPHABET[b % CODE_ALPHABET.length]).join("");
  return `CLNV-${chars.slice(0, 4)}-${chars.slice(4, 8)}-${chars.slice(8, 12)}`;
}
function normalizeCode(input) {
  if (typeof input !== "string") return null;
  const raw = input.toUpperCase().replace(/[^A-Z0-9]/g, "").replace(/^CLNV/, "");
  if (raw.length !== 12 || [...raw].some(c => !CODE_ALPHABET.includes(c))) return null;
  return `CLNV-${raw.slice(0, 4)}-${raw.slice(4, 8)}-${raw.slice(8, 12)}`;
}

function appConfig(env) {
  try {
    const a = JSON.parse(env.APP || "{}");
    return { price: "£1", included_microusd: 50000, ...a };
  } catch { console.error("APP is not valid JSON"); return { price: "£1", included_microusd: 50000 }; }
}

async function getBalance(request, env) {
  const wallet = await authenticate(request, env);
  if (!wallet) return apiError(401, "invalid_wallet", "Invalid wallet.");
  return json(balanceInfo(wallet.balance, env));
}

/** Authorization: Bearer <walletId>.<secret> */
async function authenticate(request, env) {
  const header = request.headers.get("Authorization") || "";
  const m = header.match(/^Bearer (w_[0-9a-f]{32})\.([A-Za-z0-9_-]{20,})$/);
  if (!m) return null;
  const row = await env.DB.prepare("SELECT id, secret_hash, balance FROM wallets WHERE id = ?1").bind(m[1]).first();
  if (!row) return null;
  return safeEqual(row.secret_hash, await sha256Hex(m[2])) ? row : null;
}

function balanceInfo(balance, env) {
  const avg = Math.max(1, toInt(env.AVG_MESSAGE_MICROUSD, 1000));
  return { balance_microusd: balance, messages_left: Math.max(0, Math.floor(balance / avg)) };
}

// ---------------------------------------------------------------- Claude proxy

async function proxyMessages(request, env) {
  const wallet = await authenticate(request, env);
  if (!wallet) return apiError(401, "invalid_wallet", "Invalid wallet.");
  if (wallet.balance <= 0) {
    return apiError(402, "insufficient_credit", "You're out of credit. Top up to keep going.", balanceHeaders(wallet.balance, env));
  }

  if (!env.ANTHROPIC_API_KEY) {
    return apiError(503, "service_unavailable", "CLAINEV's AI isn't switched on yet. Your credit hasn't been used. Please try again later.", balanceHeaders(wallet.balance, env));
  }

  const raw = await request.text();
  if (raw.length > MAX_BODY_BYTES) return apiError(413, "request_too_large", "Request too large.");

  let body;
  try { body = JSON.parse(raw); } catch { return apiError(400, "invalid_request_error", "Body must be JSON."); }

  // ---- validate what the app sent
  if (!Array.isArray(body.messages) || body.messages.length === 0 || body.messages.length > MAX_MESSAGES) {
    return apiError(400, "invalid_request_error", `messages must be an array of 1-${MAX_MESSAGES} items.`);
  }
  const tools = Array.isArray(body.tools) ? body.tools : [];
  if (tools.length === 0 || tools.some(t => !t || !ALLOWED_TOOLS.has(t.name))) {
    return apiError(400, "invalid_request_error", "Only Clainev desktop tools are allowed.");
  }

  // ---- build the real request: model + limits are decided by the server, not the client
  const systemText = typeof body.system === "string" ? body.system
    : Array.isArray(body.system) ? body.system.map(b => b && b.text || "").join("\n") : "";
  const upstreamBody = {
    model: env.MODEL || "claude-haiku-5-5",
    max_tokens: Math.min(toInt(body.max_tokens, 1024), toInt(env.MAX_TOKENS, 1024)),
    // tools + system are identical on every call → mark them for prompt caching
    system: systemText ? [{ type: "text", text: systemText, cache_control: { type: "ephemeral" } }] : undefined,
    tools,
    messages: body.messages,
  };

  const upstream = await fetch(env.ANTHROPIC_URL || ANTHROPIC_URL_DEFAULT, {
    method: "POST",
    headers: {
      "content-type": "application/json",
      "x-api-key": env.ANTHROPIC_API_KEY,
      "anthropic-version": "2023-06-01",
    },
    body: JSON.stringify(upstreamBody),
  });

  const text = await upstream.text();
  if (!upstream.ok) {
    // Failed calls are not charged. Never pass Claude's status codes through as-is: a 401 from Claude means
    // OUR API key is missing/wrong, which must not look like "your wallet is invalid" to the app.
    console.warn("Upstream error", upstream.status, text.slice(0, 500));
    const h = balanceHeaders(wallet.balance, env);
    if (upstream.status === 401 || upstream.status === 403)
      return apiError(503, "service_unavailable", "CLAINEV's AI is temporarily unavailable. Your credit hasn't been used. Please try again later.", h);
    if (upstream.status === 429 || upstream.status >= 500)
      return apiError(503, "service_busy", "CLAINEV's AI is busy right now. Your credit hasn't been used. Please try again in a moment.", h);
    let msg = "Something went wrong with that request. Your credit hasn't been used.";
    try { msg = JSON.parse(text)?.error?.message || msg; } catch {}
    return apiError(502, "upstream_error", msg, h);
  }

  let data;
  try { data = JSON.parse(text); } catch { return apiError(502, "upstream_error", "Bad response from Claude."); }

  // ---- meter & deduct
  const u = data.usage || {};
  const usage = {
    input: u.input_tokens || 0,
    output: u.output_tokens || 0,
    cacheWrite: u.cache_creation_input_tokens || 0,
    cacheRead: u.cache_read_input_tokens || 0,
  };
  const cost = costMicroUsd(usage);

  const [deducted] = await env.DB.batch([
    env.DB.prepare("UPDATE wallets SET balance = balance - ?1 WHERE id = ?2 RETURNING balance").bind(cost, wallet.id),
    env.DB.prepare(
      "INSERT INTO usage (wallet_id, input_tokens, output_tokens, cache_write_tokens, cache_read_tokens, cost, created_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)"
    ).bind(wallet.id, usage.input, usage.output, usage.cacheWrite, usage.cacheRead, cost, now()),
  ]);
  const newBalance = deducted.results?.[0]?.balance ?? wallet.balance - cost;

  return new Response(JSON.stringify(data), {
    status: 200,
    headers: { "content-type": "application/json", ...balanceHeaders(newBalance, env) },
  });
}

function costMicroUsd({ input, output, cacheWrite, cacheRead }) {
  const promptTokens = input + cacheWrite + cacheRead;
  const p = promptTokens > PRICES.longThreshold ? PRICES.long : PRICES.normal;
  const cost = input * p.input + output * p.output + cacheWrite * p.cacheWrite + cacheRead * p.cacheRead;
  return Math.max(1, Math.ceil(cost));
}

function balanceHeaders(balance, env) {
  const info = balanceInfo(balance, env);
  return {
    "X-Clainev-Balance": String(info.balance_microusd),
    "X-Clainev-Messages-Left": String(info.messages_left),
  };
}

// ---------------------------------------------------------------- Stripe

async function stripeWebhook(request, env) {
  const raw = await request.text();
  const ok = await verifyStripeSignature(raw, request.headers.get("Stripe-Signature"), env.STRIPE_WEBHOOK_SECRET);
  if (!ok) return json({ error: "bad signature" }, 400);

  const event = JSON.parse(raw);
  if (event.type !== "checkout.session.completed" && event.type !== "checkout.session.async_payment_succeeded") {
    return json({ received: true, ignored: event.type });
  }

  const session = event.data && event.data.object || {};
  if (session.payment_status !== "paid") return json({ received: true, pending: true });

  // ---- £1 app purchase → issue an activation code
  const app = appConfig(env);
  if (app.payment_link_id && session.payment_link === app.payment_link_id) {
    const code = newActivationCode();
    const email = session.customer_details?.email ?? session.customer_email ?? null;
    await env.DB.batch([
      // session_id is UNIQUE → a retried webhook can't create a second code
      env.DB.prepare("INSERT OR IGNORE INTO licenses (code, session_id, email, created_at) VALUES (?1, ?2, ?3, ?4)")
        .bind(code, session.id, email, now()),
      env.DB.prepare(
        "INSERT OR IGNORE INTO orders (id, wallet_id, pack_id, credit, amount_total, currency, created_at) VALUES (?1, NULL, 'app', ?2, ?3, ?4, ?5)"
      ).bind(session.id, app.included_microusd, session.amount_total ?? null, session.currency ?? null, now()),
    ]);
    console.log("App purchase", session.id);
    return json({ received: true });
  }

  // ---- credit pack top-up
  const walletId = session.client_reference_id;
  const pack = loadPacks(env).find(p => p.payment_link_id === session.payment_link);
  if (!pack) {
    console.error("Paid session with unknown payment link", session.id, session.payment_link);
    return json({ received: true, unknown_pack: true }); // 200 so Stripe doesn't retry forever; fix PACKS and credit manually
  }
  if (!walletId || !/^w_[0-9a-f]{32}$/.test(walletId)) {
    console.error("Paid session without a valid wallet id", session.id);
    await recordOrder(env, session, null, pack, 0);
    return json({ received: true, no_wallet: true });
  }

  // Credit + record in ONE transaction; the NOT EXISTS check makes retried webhooks harmless.
  const [credit] = await env.DB.batch([
    env.DB.prepare(
      "UPDATE wallets SET balance = balance + ?1 WHERE id = ?2 AND NOT EXISTS (SELECT 1 FROM orders WHERE id = ?3)"
    ).bind(pack.credit_microusd, walletId, session.id),
    orderInsert(env, session, walletId, pack, pack.credit_microusd),
  ]);

  console.log("Order", session.id, "wallet", walletId, "pack", pack.id, "credited", credit.meta?.changes === 1);
  return json({ received: true });
}

function orderInsert(env, session, walletId, pack, credit) {
  return env.DB.prepare(
    "INSERT OR IGNORE INTO orders (id, wallet_id, pack_id, credit, amount_total, currency, created_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)"
  ).bind(session.id, walletId, pack.id, credit, session.amount_total ?? null, session.currency ?? null, now());
}

function recordOrder(env, session, walletId, pack, credit) {
  return orderInsert(env, session, walletId, pack, credit).run();
}

/** Stripe-Signature: t=<timestamp>,v1=<hex hmac>[,v1=...]  — HMAC-SHA256 of "<t>.<raw body>". */
async function verifyStripeSignature(raw, header, secret) {
  if (!header || !secret) return false;
  const parts = header.split(",").map(s => s.trim().split("="));
  const t = parts.find(([k]) => k === "t")?.[1];
  const sigs = parts.filter(([k]) => k === "v1").map(([, v]) => v);
  if (!t || sigs.length === 0) return false;
  if (Math.abs(now() - Number(t)) > 300) return false; // 5-minute replay window

  const key = await crypto.subtle.importKey("raw", enc(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const expected = hex(new Uint8Array(await crypto.subtle.sign("HMAC", key, enc(`${t}.${raw}`))));
  return sigs.some(s => safeEqual(s, expected));
}

function loadPacks(env) {
  try { return JSON.parse(env.PACKS || "[]"); } catch { console.error("PACKS is not valid JSON"); return []; }
}

// ---------------------------------------------------------------- pages

const SPARK = `<svg width="18" height="18" viewBox="0 0 64 64" aria-hidden="true"><polygon points="32,0 36,28 64,32 36,36 32,64 28,36 0,32 28,28" fill="#E0207F"></polygon></svg>`;

/** Shared page shell in the CLAINEV editorial look: paper, handwriting, pink highlighter. */
function page(title, inner, extraHead = "") {
  return new Response(`<!DOCTYPE html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1"><title>${esc(title)}</title>${extraHead}
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:wght@500;600&family=Jost:wght@400;500&family=Shadows+Into+Light&display=swap" rel="stylesheet">
<style>
  *{box-sizing:border-box}
  body{margin:0;min-height:100vh;background:#F3F1EC;color:#111114;font-family:Jost,"Segoe UI",sans-serif;
       display:flex;flex-direction:column}
  header{padding:28px 40px;display:flex;align-items:center;gap:10px}
  .mark{font-family:"Cormorant Garamond",Georgia,serif;font-weight:600;font-size:20px;letter-spacing:6px}
  main{flex:1;display:flex;align-items:center;justify-content:center;padding:24px 24px 64px}
  .wrap{width:100%;max-width:640px}
  .eyebrow{margin:0 0 6px;font-size:14px;font-weight:500;letter-spacing:5px;text-transform:uppercase;color:#2A2A2E}
  h1{margin:0 0 44px;font-family:"Shadows Into Light",cursive;font-weight:400;font-size:clamp(64px,12vw,112px);line-height:1.15}
  .hl{position:relative;display:inline-block;padding:0 6px}
  .hl::before{content:"";position:absolute;left:-4%;right:-4%;bottom:18%;height:30%;background:#E0207F;opacity:.85;
              border-radius:6px;transform:rotate(-2deg);z-index:0}
  .hl span{position:relative;z-index:1}
  p{margin:0 0 24px;line-height:1.7;color:#3A3A40;font-size:16px}
  .btn{display:inline-block;padding:15px 30px;border-radius:999px;background:#111114;color:#F3F1EC;text-decoration:none;
       font-size:16px;font-weight:500;letter-spacing:1px;transition:background .15s}
  .btn:hover{background:#E0207F}
  .grid{display:flex;gap:16px;flex-wrap:wrap}
  .card{flex:1 1 220px;display:block;padding:24px;border:1.5px solid #111114;border-radius:18px;background:#FBFAF7;
        color:#111114;text-decoration:none;transition:transform .15s,box-shadow .15s}
  .card:hover{transform:translateY(-2px);box-shadow:6px 6px 0 #E0207F}
  .name{font-size:13px;font-weight:500;letter-spacing:4px;text-transform:uppercase}
  .price{font-family:"Cormorant Garamond",Georgia,serif;font-weight:600;font-size:44px;margin:6px 0 2px}
  .blurb{font-size:14px;color:#55555C}
  .code{font-family:Consolas,"Courier New",monospace;font-size:clamp(22px,5vw,30px);letter-spacing:3px;padding:20px 24px;
        margin:4px 0 26px;border-radius:16px;background:#FBFAF7;border:2px dashed #E0207F;text-align:center;user-select:all}
  ol{padding-left:22px;margin:26px 0;line-height:2;color:#3A3A40}
  small{display:block;margin-top:26px;color:#77777E;font-size:13px;line-height:1.6}
  footer{padding:20px 40px;font-size:12px;letter-spacing:3px;color:#8A8A90;text-transform:uppercase}
</style></head><body>
<header>${SPARK}<span class="mark">CLAINEV</span></header>
<main><div class="wrap">${inner}</div></main>
<footer>Your desktop, just by asking</footer>
</body></html>`,
    { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store" } });
}

const hand = word => `<h1><span class="hl"><span>${word}</span></span></h1>`;

/** /get — what you share on Instagram / your website. */
function landingPage(env) {
  const app = appConfig(env);
  const n = Math.round(app.included_microusd / Math.max(1, toInt(env.AVG_MESSAGE_MICROUSD, 1000)));
  const buy = app.link ? `<a class="btn" href="${esc(app.link)}">Get CLAINEV · ${esc(app.price)}</a>` : "<p>Coming soon.</p>";
  return page("CLAINEV — your desktop, just by asking", `
    <p class="eyebrow">Your desktop, just by</p>
    ${hand("asking.")}
    <p>Restyle your Windows desktop in one sentence: a new look, new wallpaper,
       widgets exactly where you want them. Just say it.</p>
    ${buy}
    <small>One-time ${esc(app.price)} · includes about ${n} AI conversations · top up anytime<br>
       Payments handled securely by Stripe · For Windows 10 / 11</small>`);
}

/** /welcome — Stripe redirects here after the £1 payment. */
async function welcomePage(url, env) {
  const sid = url.searchParams.get("session_id") || "";
  if (!/^cs_[A-Za-z0-9_]{10,255}$/.test(sid)) return new Response("Invalid link.", { status: 400 });

  const lic = await env.DB.prepare("SELECT code FROM licenses WHERE session_id = ?1").bind(sid).first();
  if (!lic) {
    // the webhook can arrive a few seconds after the redirect
    return page("Confirming your payment…", `
      <p class="eyebrow">One moment</p>
      ${hand("confirming…")}
      <p>Confirming your payment. This usually takes a few seconds, and the page refreshes by itself.</p>`,
      `<meta http-equiv="refresh" content="3">`);
  }

  const app = appConfig(env);
  const download = app.download_url ? `<a class="btn" href="${esc(app.download_url)}">Download CLAINEV</a>` : "";
  return page("Welcome to CLAINEV", `
    <p class="eyebrow">Welcome to CLAINEV</p>
    ${hand("you're in.")}
    <p>Here's your activation code. <b>Screenshot it or copy it somewhere safe:</b></p>
    <div class="code">${esc(lic.code)}</div>
    ${download}
    <ol>
      <li>Download and install CLAINEV (it needs Rainmeter too)</li>
      <li>Open CLAINEV and paste your activation code into the chat</li>
      <li>Tell it the desktop you want ✨</li>
    </ol>
    <small>New PC? Enter the same code again. Your balance moves with you, and the old PC is signed out.</small>`);
}

// ---------------------------------------------------------------- top-up page

function buyPage(url, env) {
  const wallet = url.searchParams.get("wallet") || "";
  if (!/^w_[0-9a-f]{32}$/.test(wallet)) return new Response("Invalid wallet link.", { status: 400 });

  const cards = loadPacks(env).map(p => {
    const href = `${p.link}?client_reference_id=${encodeURIComponent(wallet)}`;
    return `<a class="card" href="${esc(href)}">
      <div class="name">${esc(p.name)}</div>
      <div class="price">${esc(p.price)}</div>
      <div class="blurb">${esc(p.blurb || "")}</div>
    </a>`;
  }).join("");

  return page("CLAINEV — top up", `
    <p class="eyebrow">Top up</p>
    ${hand("keep asking.")}
    <p>Pick a pack. Once you've paid, go back to CLAINEV and click your balance at the top to refresh it.</p>
    <div class="grid">${cards || "<p>No packs available right now.</p>"}</div>
    <small>Payments handled securely by Stripe · Credits never expire</small>`);
}

// ---------------------------------------------------------------- helpers

function json(obj, status = 200, headers = {}) {
  return new Response(JSON.stringify(obj), { status, headers: { "content-type": "application/json", ...headers } });
}

/** Errors in the same shape as the Claude API, so the app can show error.message. */
function apiError(status, type, message, headers = {}) {
  return json({ type: "error", error: { type, message } }, status, headers);
}

const enc = s => new TextEncoder().encode(s);
const now = () => Math.floor(Date.now() / 1000);
const toInt = (v, d) => { const n = parseInt(v, 10); return Number.isFinite(n) ? n : d; };
const randomBytes = n => crypto.getRandomValues(new Uint8Array(n));
const hex = bytes => [...bytes].map(b => b.toString(16).padStart(2, "0")).join("");
const base64url = bytes => btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

async function sha256Hex(s) {
  return hex(new Uint8Array(await crypto.subtle.digest("SHA-256", enc(s))));
}

function safeEqual(a, b) {
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}
