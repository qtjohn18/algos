# algos

Free, open-source trading algos I've built. Use them, read them, modify them. Some are alive and some are dead. Each folder has the full source, a write-up of how the strategy works, and how to train, validate or run it.

| Strategy | Market | Style | Status |
|---|---|---|---|
| [**LE-MR**](le-meanrev/) | LE · 6E · 6S futures | KNN-gated adaptive mean reversion, 1-2-3 ladder | 🟡 Parked: retrain-ready |
| [**FGBL-30S**](fgbl-30s/) | FGBL (Bund) vs FGBS / FGBX | Curve fair-value latent state: continuation vs fade, 30s | 🔴 Killed: edge decay |

<a href="le-meanrev/"><img src="assets/le-mr.svg" width="100%" alt="LE-MR panel"></a>

<a href="fgbl-30s/"><img src="assets/lifecycle.svg" width="100%" alt="Strategy lifecycle panel with the FGBL-30S kill"></a>

## Why publish a dead strategy?
Because killing strategies is part of the job. FGBL-30S worked until it didn't, and the write-up covers what it traded, why it stopped, and what I'd try if I were reviving it.

## Platform
Both strategies are NinjaTrader 8 NinjaScript (C#). Drop the `.cs` file into `Documents\NinjaTrader 8\bin\Custom\Strategies\` and compile with F5 in the NinjaScript Editor. Each folder's README has the details.

## Disclaimer
Everything here is for **educational and research purposes only**. It is **not financial advice** and not a recommendation to buy or sell anything. Trading futures and FX carries a substantial risk of loss. Backtested and past results do not guarantee future performance. The code is provided "as is", without warranty of any kind, under the [MIT License](LICENSE). If you run it with real money, that's your decision and your risk.
