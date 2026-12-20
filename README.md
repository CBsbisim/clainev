# CLAINEV

Restyle your Windows desktop from a sentence. You describe the look you want and an AI agent rebuilds the desktop through a fixed set of safe tools (Rainmeter widgets, wallpaper, icons), with one-click undo.

**Get CLAINEV:** https://clainev.clainevofficial.workers.dev/get
**Author:** [Ximin Chen](https://info.xmch.workers.dev/)

## What's in this repo

| Folder | What it is |
|---|---|
| [`Clainev/`](Clainev/) | The Windows app: C# / .NET 8 WPF, drives bundled Rainmeter skins |
| [`Clainev-Server/`](Clainev-Server/) | The backend: Cloudflare Worker + D1, prepaid wallets, per-token metering, Stripe webhooks, Claude API proxy |

Each folder has its own README with build, run and test instructions.

## How it fits together

- The app never holds an API key. It talks to the server with a wallet token issued from an activation code.
- The server forwards requests to the Claude Messages API with a whitelisted tool set, a fixed model and a token cap, and meters usage per wallet.
- Purchases go through Stripe Payment Links; a signed webhook credits the wallet exactly once.

## License

[GNU AGPL-3.0](LICENSE). You may use, study and modify this code. If you distribute a modified version, or run one as a network service, you must publish your source under the same license.

© 2026 Ximin Chen
