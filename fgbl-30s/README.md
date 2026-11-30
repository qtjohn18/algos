# FGBL-30S: Bund latent-state strategy (killed)

<img src="../assets/lifecycle.svg" width="100%" alt="Strategy lifecycle: the FGBL 30-second strategy being killed after its rolling Sharpe decays below zero across walk-forward folds.">

| | |
|---|---|
| **Status** | ✖ **Killed: edge decay.** Kept public so you can read the logic, modify it or try to revive it. |
| **Platform** | NinjaTrader 8 (NinjaScript, C#) |
| **Market** | FGBL (Euro-Bund), with FGBS (Schatz) and FGBX (Buxl) as reference series |
| **Bars** | 30-second, no level-2 data needed |
| **File** | [`FGBLexecution30s.cs`](FGBLexecution30s.cs) (class `FGBSFGBX30SMechanicalLatentStateStrategy`) |

## The idea

The Bund sits in the middle of the German curve, so a good part of its short-term move should be explained by the Schatz (short end) and the Buxl (long end):

```
fair_return(FGBL) = β_S · r(FGBS) + β_X · r(FGBX)        (β_S = 0.20, β_X = 0.32)
residual          = r(FGBL) − fair_return                 (converted to ticks)
```

Every 30-second bar, the strategy decides which of two **latent states** the Bund is in:

| State | When | Trade |
|---|---|---|
| **Continuation** | The curve's fair move is strong (`|fair z| ≥ 1.25` on a 120s trend horizon), all 3 contracts agree on direction (alignment ≥ 0.67, so 2 of 3 isn't enough), the Bund pulled back 20–66% of its 20-bar impulse, and the residual isn't already stretched against the move | Limit entry at the pullback, **5-tick target / 4-tick stop**, 180s time stop |
| **Fade** | The Bund moved without the curve: residual `|z| ≥ 2` and ≥ 4 ticks, while the fair move and its confirmation are weak and the residual has started to turn | Fade back toward fair value, with target and stop as fractions of the residual (2–8 / 3–10 ticks), 120s time stop |

The two states are scored separately:
- **Continuation score:** fair-move z, alignment, pullback quality and slope, minus a penalty for an extended residual.
- **Fade score:** residual z, residual size, compression and weak confirmation, minus a penalty for the fair move.

A trade needs its score above the threshold **and** a 0.25 lead over the other state. If neither clearly wins, nothing is traded.

An open position is closed early if the model invalidates it. For example:
- A continuation trade exits when price crosses back through fair value, or the curves stop agreeing.
- A fade trade exits when the fair move takes over.

## Risk and execution
- One position at a time, limit entries by default, with a 45s entry timeout. A pending entry is cancelled if its signal disappears before it fills.
- Max 12 trades a day. After 3 consecutive losses there's a 10-minute cooldown; after 5, it stops for the day.
- Optional daily loss soft stop and daily profit lock.
- `ManualNewsBlock` switch for real-time trading only; it's ignored in backtests so the logs stay clean.
- Exits 5 minutes before the session close.

## Research mode
- Set `TradeMode = LogOnly` and `EnableCsvLogging = true`. It evaluates every bar without trading.
- It writes `signals.csv`, `states.csv`, `trades.csv`, `attribution_summary.csv` and `config_used_*.txt` into a run folder under `OutputRootFolder`. The default is `C:\NinjaTrader8\Logs\FGBL30s`.
- The attribution file splits P&L by continuation vs fade and long vs short. That's the first place to look if you want to see where an edge lives or dies.

## Setup
1. Copy `FGBLexecution30s.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\` and compile (F5 in the NinjaScript Editor).
2. Apply it to an **FGBL 30-second** chart. You'll need Eurex data for FGBL, FGBS and FGBX.
3. **Update the reference contracts at every roll.** They're constants at the top of the file:
   ```csharp
   private const string FgbsReferenceInstrumentName = "FGBS 09-26";
   private const string FgbxReferenceInstrumentName = "FGBX 09-26";
   ```
   The file still points at the 09-26 contracts it last traded.

## Why it was killed
The edge decayed. The relationship it traded, the Bund lagging or overshooting the Schatz/Buxl fair move at a 30-second horizon, faded until it no longer paid for costs. Instead of re-fitting it until it looked good again, I killed it. The rule is simple: a strategy whose edge is gone gets shut off, not hoped on.

## If you want to try to revive it
- **Make the betas adaptive.** β_S and β_X are static; a rolling regression or a Kalman filter would track the curve as it changes.
- **Add microstructure.** It's purely bar-based. Order book imbalance or trade flow on the Bund could separate real moves from noise.
- **Change the horizons.** Try 15s or 60s bars, or other confirm/trend horizons. Crowded horizons decay first.
- **Filter regimes.** Treat ECB, auction and data-release windows separately, or skip them.
- **Model costs honestly.** At 4–5 tick targets, one tick of slippage per side is a large share of the edge.

---

## Disclaimer
This code is for **educational and research purposes only**. It is **not financial advice** and not a recommendation to trade any instrument. This strategy was retired because its edge decayed: **do not run it live as is.** Futures trading carries a substantial risk of loss. Past performance does not guarantee future results, and backtests have well-known limitations. The software is provided "as is", without warranty of any kind (see [LICENSE](../LICENSE)).
