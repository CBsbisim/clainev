// End-to-end test of the Clainev server running under `wrangler dev` (see README "本地测试").
// Needs in .dev.vars: STRIPE_WEBHOOK_SECRET=whsec_localtest, ANTHROPIC_URL=http://127.0.0.1:8799/v1/messages,
//   APP with payment_link_id "plink_app", PACKS with payment_link_id "plink_test" + link https://buy.stripe.com/test_abc
import crypto from "node:crypto";
import fs from "node:fs";

const BASE = "http://127.0.0.1:8787";
const WHSEC = "whsec_localtest";
let pass = 0, fail = 0;
const check = (name, cond, extra = "") => { cond ? pass++ : fail++; console.log(`${cond ? "✅" : "❌"} ${name}${extra ? "  — " + extra : ""}`); };

const tools = [{ name: "set_theme", description: "x", input_schema: { type: "object", properties: {} } }];
const msgBody = { model: "claude-opus-5-5", max_tokens: 99999, system: "You are Clainev", tools,
                  messages: [{ role: "user", content: "make it pink" }] };

async function webhook(payload, secret = WHSEC) {
  const raw = JSON.stringify(payload), t = Math.floor(Date.now() / 1000);
  const sig = crypto.createHmac("sha256", secret).update(`${t}.${raw}`).digest("hex");
  return fetch(`${BASE}/webhooks/stripe`, { method: "POST", headers: { "Stripe-Signature": `t=${t},v1=${sig}` }, body: raw });
}
const session = (id, link, extra = {}) => ({
  type: "checkout.session.completed",
  data: { object: { id, payment_link: link, payment_status: "paid", amount_total: 100, currency: "gbp",
                    customer_details: { email: "buyer@example.com" }, ...extra } },
});
const activate = code => fetch(`${BASE}/v1/activate`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ code }) });
const authOf = w => ({ Authorization: `Bearer ${w.id}.${w.secret}`, "content-type": "application/json" });
const balanceOf = async w => (await (await fetch(`${BASE}/v1/balance`, { headers: authOf(w) })).json()).balance_microusd;

// ---------- 1. old open wallet creation is gone
let r = await fetch(`${BASE}/v1/wallet`, { method: "POST" });
check("free wallet creation disabled", r.status === 404, String(r.status));

// ---------- 2. landing page
let html = await (await fetch(`${BASE}/get`)).text();
check("landing page shows £1 buy button", html.includes("https://buy.stripe.com/app_test") && html.includes("£1"));
check("landing page says ≈50 messages", html.includes("约 50 次"));

// ---------- 3. £1 purchase
const sid = "cs_test_app" + Date.now();
r = await fetch(`${BASE}/welcome?session_id=${sid}`);
html = await r.text();
check("welcome page waits for webhook", r.status === 200 && html.includes("正在确认付款") && html.includes('http-equiv="refresh"'));

r = await webhook(session(sid, "plink_app"), "whsec_attacker");
check("forged app webhook rejected", r.status === 400);

r = await webhook(session(sid, "plink_app"));
check("app webhook accepted", r.status === 200);
html = await (await fetch(`${BASE}/welcome?session_id=${sid}`)).text();
const code = (html.match(/CLNV-[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}/) || [])[0];
check("welcome page shows activation code", !!code, code);
check("welcome page has download button", html.includes("https://example.com/Clainev-Setup.exe"));

await webhook(session(sid, "plink_app"));
const html2 = await (await fetch(`${BASE}/welcome?session_id=${sid}`)).text();
check("retried webhook keeps the same code", html2.includes(code));

// ---------- 4. activation
r = await activate("CLNV-AAAA-BBBB-CCCC");
check("unknown code rejected", r.status === 404, String(r.status));
r = await activate("hello");
check("malformed code rejected", r.status === 400, String(r.status));

const sloppy = code.toLowerCase().replace(/-/g, " ");          // user types it messily
const w1 = await (await activate(sloppy)).json();
check("activation works with messy typing", /^w_[0-9a-f]{32}$/.test(w1.id) && !!w1.secret, sloppy);
check("app includes ≈50 messages", w1.balance_microusd === 50000 && w1.messages_left === 50, `${w1.balance_microusd} / ${w1.messages_left}`);

// ---------- 5. use it
r = await fetch(`${BASE}/v1/messages`, { method: "POST", headers: authOf(w1), body: JSON.stringify(msgBody) });
const up = JSON.parse(fs.readFileSync("./test/last-upstream.json", "utf8"));
check("AI call works after activation", r.status === 200);
check("server forces Haiku + 1024 cap", up.body.model === "claude-haiku-5-5" && up.body.max_tokens === 1024);
check("exact deduction (525)", (await balanceOf(w1)) === 50000 - 525, String(await balanceOf(w1)));

// ---------- 6. new PC: same code → same wallet, balance kept, old install locked out
const w2 = await (await activate(code)).json();
check("re-activation returns same wallet", w2.id === w1.id && w2.secret !== w1.secret);
check("balance kept on new PC", w2.balance_microusd === 50000 - 525, String(w2.balance_microusd));
r = await fetch(`${BASE}/v1/balance`, { headers: authOf(w1) });
check("old PC's secret stops working", r.status === 401, String(r.status));

// ---------- 7. top-up pack
r = await webhook(session("cs_test_pack1", "plink_test", { client_reference_id: w2.id, amount_total: 299 }));
check("£2.99 pack credits 600000", r.status === 200 && (await balanceOf(w2)) === 600000 + 50000 - 525, String(await balanceOf(w2)));
await webhook(session("cs_test_pack1", "plink_test", { client_reference_id: w2.id, amount_total: 299 }));
check("duplicate pack webhook ignored", (await balanceOf(w2)) === 600000 + 50000 - 525);

// ---------- 8. guards
r = await fetch(`${BASE}/v1/messages`, { method: "POST", headers: authOf(w2),
  body: JSON.stringify({ ...msgBody, tools: [{ name: "write_my_essay", input_schema: { type: "object" } }] }) });
check("foreign tools rejected", r.status === 400);
html = await (await fetch(`${BASE}/buy?wallet=${w2.id}`)).text();
check("buy page links pack with wallet id", html.includes(`https://buy.stripe.com/test_abc?client_reference_id=${w2.id}`) && !html.includes(w2.secret));
check("bad welcome link rejected", (await fetch(`${BASE}/welcome?session_id=<x>`)).status === 400);

// ---------- 9. running out → 402
const sid2 = "cs_test_app2" + Date.now();
await webhook(session(sid2, "plink_app"));
const code2 = (await (await fetch(`${BASE}/welcome?session_id=${sid2}`)).text()).match(/CLNV-[A-Z0-9-]{14}/)[0];
const w3 = await (await activate(code2)).json();
check("second buyer gets a different code + wallet", code2 !== code && w3.id !== w2.id);
for (let i = 0; i < 100 && (await balanceOf(w3)) > 0; i++)
  await fetch(`${BASE}/v1/messages`, { method: "POST", headers: authOf(w3), body: JSON.stringify(msgBody) });
r = await fetch(`${BASE}/v1/messages`, { method: "POST", headers: authOf(w3), body: JSON.stringify(msgBody) });
check("free messages used up → 402", r.status === 402, String(r.status));

console.log(`\n${pass} passed, ${fail} failed`);
process.exit(fail ? 1 : 0);
