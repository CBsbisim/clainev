# 💎 Clainev 服务器 — 部署指南

## 收费模式
| 步骤 | 用户做什么 | 价格 |
|---|---|---|
| 1️⃣ 买 App | 在你的网页付款，拿到**激活码** + 下载链接 | **£1**（含约 50 次 AI 对话） |
| 2️⃣ 激活 | 打开 Clainev，粘贴激活码 | — |
| 3️⃣ 用完再充 | 点「＋ 充值」买点数包 | **£2.99**（约 600 次）/ **£6.99**（约 1,600 次） |

**原则：先收钱，后花钱。** 用户付款后才产生 API 费用，你不用垫钱。

🔑 **收费的是激活码，不是安装包。** 安装包被转发也没关系，没有激活码用不了 AI。

```
你的网页 /get ──£1──▶ Stripe ──webhook──▶ 服务器生成激活码 ──▶ /welcome 页面显示激活码 + 下载按钮
Clainev App ──激活码──▶ /v1/activate ──▶ 钱包（约 50 次）
Clainev App ──钱包──▶ 服务器 ──你的 API key──▶ Claude（按 token 扣点数）
Clainev App「＋ 充值」──▶ /buy ──£2.99/£6.99──▶ Stripe ──webhook──▶ 加点数
```

---

## 你需要注册的 🆓

| 服务 | 用途 | 费用 |
|---|---|---|
| Cloudflare | 放服务器和数据库 | 免费版：每天 10 万次请求 |
| Stripe | 收款 | 没有月费，按交易收手续费 |
| GitHub | 放安装包让用户下载（Releases） | 免费 |
| Claude Console | API key | 先充值后使用（上线前充一点就够） |

---

## 第 1 步：部署服务器 ☁️

在 `Clainev-Server` 文件夹里打开终端（需要先装 Node.js 18+）：

```bash
npm install
npx wrangler login                   # 浏览器里登录 Cloudflare
npx wrangler d1 create clainev       # 创建数据库，复制输出里的 database_id
```

把 `database_id` 粘贴到 `wrangler.toml` 的 `REPLACE_WITH_YOUR_D1_DATABASE_ID` 处，然后运行：

```bash
npm run db:init                      # 建表
npm run deploy                       # 部署 🎉
```

部署完会显示网址，比如 `https://clainev.你的名字.workers.dev`。在浏览器打开它，看到 **Clainev server OK** 就成功了 ✅

> 💡 **API key 可以晚点再设**。没设 key 的时候，购买、激活、充值流程都能正常测试，只是 AI 对话会报错（不扣点数）。准备上线时运行 `npx wrangler secret put ANTHROPIC_API_KEY` 就行。
>
> 🛡️ 记得在 Claude Console 给 API key 设一个**每月花费上限**。

---

## 第 2 步：Stripe 收款 💳

> 先在 **Test mode（测试模式）** 把整个流程跑通，再切到正式模式。

1. **注册 Stripe**，打开右上角的 **Test mode**。
2. **（推荐）开通 Managed Payments**：Stripe 作为 Merchant of Record，替你处理全球 VAT 和销售税，在标准手续费之外**每笔加收 3.5%**。资格要求和开通方法见 https://docs.stripe.com/payments/managed-payments （商品需要设置合格的税务代码）。
3. **创建 3 个商品**（Product catalog → Add product，都选一次性付款）：
   - **Clainev App**：£1
   - **入门包 Starter**：£2.99
   - **进阶包 Plus**：£6.99
4. **给每个商品创建 Payment Link**（Payment Links → New），每个链接记下两个值：
   - **链接**：`https://buy.stripe.com/xxxx`
   - **Payment Link ID**：`plink_xxxx`
5. ⭐ **App（£1）那个链接要额外设置**：在 *After payment* 里选 **Don't show confirmation page → redirect**，网址填：
   ```
   https://clainev.你的名字.workers.dev/welcome?session_id={CHECKOUT_SESSION_ID}
   ```
   `{CHECKOUT_SESSION_ID}` 要原样照抄，Stripe 会自动替换成这次订单的编号。用户付完款就会跳到显示激活码的页面。
6. **点数包的链接**：付款后的确认文字可以写 *“充值成功！回到 Clainev，点右上角 💎 刷新余额。”*
7. **填进 `wrangler.toml`**：
   - `APP`：填 £1 链接的 `link` 和 `payment_link_id`
   - `PACKS`：填两个点数包的链接和 ID
8. **创建 Webhook**：Developers → Webhooks → Add endpoint
   - URL：`https://clainev.你的名字.workers.dev/webhooks/stripe`
   - 事件：勾选 `checkout.session.completed` 和 `checkout.session.async_payment_succeeded`
   - 创建后复制 **Signing secret**（`whsec_...`），运行：
   ```bash
   npx wrangler secret put STRIPE_WEBHOOK_SECRET
   npm run deploy
   ```

---

## 第 3 步：放安装包 📦

1. 在 Windows 上把 App 打包成单个 exe：在 `Clainev` 文件夹里运行
   ```powershell
   dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
   ```
   生成的文件在 `bin\Release\net8.0-windows\win-x64\publish\`。把里面的 `Clainev.exe` 和 `Skins` 文件夹一起压缩成 zip（以后可以做成正式的安装程序）。
2. 在 GitHub 新建一个仓库 → **Releases** → 上传这个 zip。
3. 把下载地址填进 `wrangler.toml` 里 `APP` 的 `download_url`，然后运行 `npm run deploy`。

---

## 第 4 步：连上 App 🔗

打开 `Clainev/Services/Wallet.cs`，把服务器网址填进去：

```csharp
private const string DefaultServerUrl = "https://clainev.你的名字.workers.dev";
```

### 🧪 用测试卡完整走一遍
测试卡：`4242 4242 4242 4242`，有效期填任意未来日期，CVC 填任意 3 位数。

1. 浏览器打开 `https://clainev.你的名字.workers.dev/get`，点 **£1 获取 Clainev**，用测试卡付款
2. 跳到欢迎页，看到 **CLNV-XXXX-XXXX-XXXX** 激活码 ✅
3. 打开 Clainev，粘贴激活码，提示"激活成功，约 50 次" ✅
4. 让 AI 改一下桌面，💎 的数字变少 ✅（需要先设好 API key）
5. 点 **＋ 充值**，买 £2.99，回到 App 点 💎，显示约 600 多次 ✅

全部通过后，关掉 Test mode，在**正式模式**下重做第 2 步的第 3–8 步（正式模式的链接、ID 和 secret 都和测试模式不一样）。

📣 **宣传时分享 `/get` 这个网址就行**，比如放在 Instagram 主页链接里。

---

## 💰 收入估算（粗略，不是报价）

| 商品 | 售价 | 送的 API 额度 | 你的 API 成本 |
|---|---|---|---|
| Clainev App | £1 | 约 50 次（$0.05） | 约 £0.04 |
| Starter | £2.99 | 约 600 次（$0.60） | 约 £0.45 |
| Plus | £6.99 | 约 1,600 次（$1.60） | 约 £1.20 |

售价里还要扣增值税（英国 20%，已含在价格里）、Stripe 卡费，以及 Managed Payments 的 3.5%。⚠️ **£1 的订单受固定手续费影响最大**，到手可能只有一半多一点。它的作用主要是**筛选出真心想用的用户**，真正的利润来自点数包。

"约 50 次"是估算值：系统按实际 token 扣费，复杂的指令会用得多一点。上线后可以用下面的 SQL 看看真实成本，再调整 `wrangler.toml` 里 `APP` 的 `included_microusd`（50000 = 约 50 次）。

---

## 🛠️ 日常管理（SQL）

```bash
# 用户说激活码丢了 → 按邮箱查
npx wrangler d1 execute clainev --remote --command "SELECT code, created_at FROM licenses WHERE email = 'user@example.com'"

# 最近的订单（pack_id = 'app' 是 £1 的 App 订单）
npx wrangler d1 execute clainev --remote --command "SELECT * FROM orders ORDER BY created_at DESC LIMIT 20"

# 一共卖出多少份 App、激活了多少
npx wrangler d1 execute clainev --remote --command "SELECT COUNT(*) AS sold, COUNT(wallet_id) AS activated FROM licenses"

# 今天的 API 花费（美元）和每次调用的平均成本
npx wrangler d1 execute clainev --remote --command "SELECT SUM(cost)/1e6 AS usd_today, AVG(cost) AS avg_per_call FROM usage WHERE created_at > strftime('%s','now','start of day')"

# 手动补点数：500000 ≈ 500 次
npx wrangler d1 execute clainev --remote --command "UPDATE wallets SET balance = balance + 500000 WHERE id = 'w_xxx'"
```

⚠️ **退款**：在 Stripe 里退款**不会**自动扣回点数，要用上面最后一条 SQL 手动扣（把 `+` 改成 `-`）。

---

## 🔒 安全设计（已经做好）

- ✅ Claude API key 只放在服务器上，App 里没有
- ✅ **模型由服务器决定**（Haiku 5.5），用户没法换成更贵的模型
- ✅ 只允许调用 Clainev 的 9 个桌面工具，钱包不能被当成通用 Claude 接口用
- ✅ 不能免费创建钱包，必须有付过款的激活码
- ✅ 一个激活码对应一个钱包。换电脑时重新输入激活码，余额保留，旧电脑自动失效，所以分享激活码没有好处
- ✅ 激活码有 12 位随机字符，去掉了 0/O、1/I/L 这些容易看错的字符，猜不出来
- ✅ Webhook 校验 Stripe 签名，并且 5 分钟内有效，防伪造、防重放；同一订单重复通知不会重复发码或加点数
- ✅ 调用失败不扣费

## 🧪 本地测试（26 项）

```bash
cp .dev.vars.example .dev.vars
npm run db:init-local
node test/mock-claude.mjs &          # 模拟的 Claude API
npm run dev                          # 另开一个终端
node test/e2e.mjs
```

---

## ⚖️ 上线前别忘了
- 放上**服务条款**、**退款政策**和**隐私政策**页面（Stripe 会要求；隐私政策里要说明用户的指令会发给 Claude 处理）
- 这不是法律或税务建议，有疑问可以问学校的创业支持部门 🙌
