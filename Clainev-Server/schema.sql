-- Clainev prepaid wallet database (Cloudflare D1 / SQLite)
-- Money is stored as integer micro-US-dollars of Claude API budget (1 USD = 1,000,000).

CREATE TABLE IF NOT EXISTS wallets (
  id          TEXT PRIMARY KEY,          -- public id, e.g. w_3f9a... (safe to put in payment links)
  secret_hash TEXT NOT NULL,             -- sha256 of the secret only the app knows
  balance     INTEGER NOT NULL DEFAULT 0,
  created_at  INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS orders (
  id           TEXT PRIMARY KEY,         -- Stripe Checkout Session id (makes webhooks idempotent)
  wallet_id    TEXT,
  pack_id      TEXT,
  credit       INTEGER NOT NULL,
  amount_total INTEGER,                  -- what the customer paid, in the smallest currency unit
  currency     TEXT,
  created_at   INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS usage (
  id                 INTEGER PRIMARY KEY AUTOINCREMENT,
  wallet_id          TEXT NOT NULL,
  input_tokens       INTEGER,
  output_tokens      INTEGER,
  cache_write_tokens INTEGER,
  cache_read_tokens  INTEGER,
  cost               INTEGER NOT NULL,
  created_at         INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS usage_wallet ON usage (wallet_id, created_at);

-- £1 app purchases → one activation code each
CREATE TABLE IF NOT EXISTS licenses (
  code         TEXT PRIMARY KEY,         -- e.g. CLNV-7KQ2-M9XA-P4TD
  session_id   TEXT UNIQUE NOT NULL,     -- Stripe Checkout Session id (makes webhooks idempotent)
  email        TEXT,                     -- buyer's email, for support ("I lost my code")
  wallet_id    TEXT,                     -- set on first activation
  created_at   INTEGER NOT NULL,
  activated_at INTEGER
);
