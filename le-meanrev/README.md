# LE-MR: KNN-gated adaptive mean reversion

<img src="../assets/le-mr.svg" width="100%" alt="LE-MR: ladder entries at the Z1, Z2 and Z3 z-score zones, exits back at the mean, and a KNN entry gate voting with its 15 nearest neighbours.">

| | |
|---|---|
| **Status** | Parked: it works, but I'm not running it right now. Retrain and re-optimise before using it. |
| **Platform** | NinjaTrader 8 (NinjaScript, C#) |
| **Markets** | LE (live cattle) and FX futures (6E, 6S), each with its own parameter set |
| **Style** | Intraday mean reversion: 1-2-3 scale-in ladder, flat every day |
| **File** | [`LE_MeanReversion.cs`](LE_MeanReversion.cs) has training mode and chart visuals in one strategy (class `LE_MeanReversion_Visual`) |

## Backtest

| Profit factor | Sharpe | Max drawdown |
|:---:|:---:|:---:|
| ≈ 1.8 | ≈ 1.5 | ≈ 5% |

These numbers come from my **private tuned parameter set and privately trained KNN models**, neither of which is in this repo. The defaults in the code are a public starting point. If you train and tune it yourself, your results will be different. That's expected, and it's why the training and validation tutorial below exists.

---

## How it works

Every bar runs the same pipeline. Risk checks come first, then exits, and entries are considered last.

```mermaid
flowchart LR
    A[Bar close] --> B{Risk guards<br/>daily limit · overnight<br/>unrealized stop · wall clock}
    B -- tripped --> F[Flatten + cooldown]
    B -- ok --> C[Mean + z-score + zones]
    C --> D{In a trade?}
    D -- yes --> E[Exit engine<br/>priority stack]
    D -- no --> G{Valid setup?<br/>mean stable · no squeeze<br/>ADX / Hurst regime ok}
    G -- no --> H[Wait]
    G -- yes --> I{KNN gate<br/>conf ≥ threshold}
    I -- no --> H
    I -- yes --> J[Enter Z1 → add Z2 → add Z3]
```

### 1. The mean and the zones
- **True mean:** a blend of EMA21 and EMA34 of the typical price `(H+L+C)/3`. LE uses 60/40 and FX uses 50/50.
- **Z-score:** `(TP − mean₃₄) / σ₃₄`, measured over a rolling 34-bar window of the typical price.
- **Zones:**
  - Z1 from `|z| ≥ 1.2` (configurable)
  - Z2 from `|z| ≥ 2.0`
  - Z3 from `|z| ≥ 2.5`
  - `|z| ≥ 3.0` is a **hard block**: no entries, and anything open is flattened.
- **Adaptive bands:** the volatility ratio `ATR14 / SMA(ATR14, 20)` scales the bands, so they widen when volatility expands and tighten when it compresses.

### 2. Is it a valid mean reversion setup?
A setup must pass all of these:
- **Mean stable:** the slope of the true mean over 6 bars, normalised by ATR, must be under the slope threshold. A trending mean isn't a mean.
- **No squeeze:** band width must not be below 85% of its 20-bar average, because breakouts come out of squeezes.
- **Regime:** ADX14 must be at or below 30, and the Hurst exponent (R/S over 100 returns) at or below 0.55. Above that, the market is trending, not reverting.
- **Optional VWAP filter (LE):** no longs above the prior session VWAP.

### 3. Three KNN models
All three are brute-force k-nearest-neighbour models with z-normalised features, k = 15, stored as binary files:

| Model | Features | Label | Used for |
|---|---|---|---|
| **Zone** (7 features) | z, zone, band distance in ATRs, mean-stable, vol ratio, squeeze, direction | Did price close at least **half the gap to the mean within 20 bars**? | Confidence gate for the Z1 entry |
| **Ladder** (10 features) | zone features + bars in trade, ATR change since entry, z excess over 1.5 | same | Confidence gate for the Z2 and Z3 adds |
| **Exit** (5 features) | bars held, progress to the mean, current z, vol expanding, 5-bar momentum | Has the trade made more than 30% progress to the mean? | Stall probability, which triggers an early exit |

The gate works as follows:
- The model averages the labels of the 15 nearest neighbours.
- **Z1** enters only if confidence ≥ `KNN Z1 Min Confidence` (default 0.55).
- **Z2** needs ≥ 0.65 and **Z3** needs ≥ 0.70.
- Until a model has 30 samples it returns a neutral default that lets trades through. That's what makes the first training run possible.

### 4. The ladder
**Z1 → Z2 → Z3**, with 1, 2 and 3 contracts by default (or a custom ladder, or a multiplier).
- Each add needs price to push deeper into the next zone and the ladder model to agree.
- Entries are limit orders at the close.

### 5. Exits (first match wins)
1. **Mean take-profit** (optional): limit orders resting at the rolling or true mean, optionally ± a σ offset.
2. **3σ hard stop:** `|z| ≥ 3`, flatten everything.
3. **Session end:** flatten at the instrument's session end (Central Time).
4. **ATR emergency:** ATR more than 2× its value at entry, flatten. Above 1.5×, the KNN stall threshold is tightened instead.
5. **KNN stall:** the exit model says the reversion is stalling, so peel off the newest leg first (Z3, then Z2, then Z1).
6. **Time stop:** 8 bars on LE, 6 on FX. Also an early exit after 4 bars with negative progress.
7. **Volatility stop:** price moves 2.5 × ATR-at-entry against Z1.
8. **Scaled mean reversion exits:** Z3 exits back inside 2.0σ, Z2 inside 1.5σ, and Z1 at the mean (LE longs at −0.3σ). Limit exits that don't fill within 2 bars are resent as market orders.

### 6. Risk (prop-firm style, hard-coded)
- $1,000 daily loss limit, then done for the day.
- $950 per-position unrealized stop.
- Force-flat at 12:45 CT, with a maximum number of bars per session.
- **Never holds overnight:** a date change with a position open flattens immediately.

---

## Install

1. Copy `LE_MeanReversion.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open **New → NinjaScript Editor** and press **F5** to compile.
3. Create `C:\NinjaTrader8\Logs\` for the event log. The model folder `C:\NinjaTrader8\ML\LE_MR\` is created automatically.
4. Add **LE_MeanReversion_Visual** to an LE (or 6E/6S) chart, and set **Instrument** to `LE`, `SixE` or `SixS`.

The strategy was built on intraday minute bars. The session limits (`MaxSessionBars = 26`, force-flat at 12:45 CT) assume 10-minute bars on LE. Rescale them if you use another bar size.

**Files it writes:**

| File | What |
|---|---|
| `C:\NinjaTrader8\ML\LE_MR\knn_zone_<INST>.bin` | Zone model |
| `C:\NinjaTrader8\ML\LE_MR\knn_ladder_<INST>.bin` | Ladder model |
| `C:\NinjaTrader8\ML\LE_MR\knn_exit_<INST>.bin` | Exit model |
| `C:\NinjaTrader8\Logs\LE_MR_<INST>.csv` | Every entry, exit, flatten and stop, with z, zone and state |

The models are **loaded when the strategy starts and saved when it stops**. Keep that in mind for everything below.

---

## Tutorial: train → validate → tune → walk forward

### Step 0: Split your data
Split by **time**, never randomly. For example:

| Window | Use |
|---|---|
| Train | Oldest ~60–70%. The KNN learns here. |
| Validation (out of sample) | The rest. **Never** trained on and never tuned on. |

Reversion labels are resolved 20 bars after each event, so the online training itself has no look-ahead. Evaluating on the training window, though, is still in-sample and tells you nothing.

### Step 1: Train the models
1. **Delete** any existing `.bin` files for that instrument. Training *appends* to whatever it loads, so re-running a training pass on the same data duplicates samples and biases the model.
2. In the Strategy Analyzer, run a **backtest** (not an optimization) on the **train window** with **Enable KNN Learning = true**.
   - The models start empty, so the gates are open and the strategy trades its raw signals. Every valid deviation becomes a training sample.
3. When the run finishes, the `.bin` files are written.
4. Start the strategy again (any short run) and check the NinjaScript Output window:
   ```
   LE_MR: KNN models loaded. Zone=… Ladder=… Exit=…
   ```
   You need **at least 30** samples per model before a gate activates. In practice, aim for several hundred zone samples. If you have fewer, train on a longer window.
5. **Freeze the models:** copy the `.bin` files to a dated backup folder, e.g. `LE_MR\2026-11-train\`.

### Step 2: Validate the training (out of sample)
Set **Enable KNN Learning = false** for every run from here on.

1. **In-sample reference:** run the train window with the frozen models.
2. **Out-of-sample test:** run the validation window with the same frozen models.
3. **Ablation, which is the real test of the KNN:** run the validation window again with `KNN Z1 Min Confidence = 0.10` and `KNN Z2 Min Confidence = 0.10`. That effectively switches the gates off.
   - **Gated beats ungated** on profit factor and drawdown means the model is adding edge.
   - If the two are about the same, the KNN is just noise on top of the z-score rules: retrain on more data or revisit the features.
4. **Read the event log** (`LE_MR_<INST>.csv`) and count exit reasons:
   - **Healthy:** most exits are `MR_EXIT_*` / `MEAN_TP` (reverted to the mean).
   - **Warning:** many `HARD_3SIGMA`, `ATR_EMERGENCY`, `VOL_STOP` or `TIME_STOP_ADVERSE` exits mean the market isn't reverting the way the model learned. That's a regime problem, not a parameter problem.
5. **Suggested pass bar** (adjust to taste):

   | Check | Pass |
   |---|---|
   | OOS profit factor | ≥ 1.3 |
   | OOS Sharpe | ≥ 1.0 |
   | OOS max DD | ≤ 1.5 × in-sample max DD |
   | Gated vs ungated (OOS) | gated is better |
   | Trades in the OOS window | enough to mean something (≥ 50) |

### Step 3: Tune parameters (optional)
- Optimise **only with learning OFF**. Every optimization iteration loads and saves the model files, so learning during an optimization corrupts them.
- Back up the `.bin` files first.
- Optimise on the **train window** only, using the *Signal Tuning* group:
  - `Zone1 ZScore Threshold`
  - `Slope Threshold Override`
  - `KNN Z1/Z2 Min Confidence`
  - `ADX Block Threshold`
  - `Hurst Block Threshold`
  - `KNN Stall Threshold`
- Prefer **plateaus over peaks**: pick a value whose neighbours also do well.
- Then repeat **Step 2** with the tuned set. If the out-of-sample results fall apart, you've overfitted.

### Step 4: Walk forward
For each fold (e.g. train 12 months, test the next 3, roll forward by 3):
1. Delete the models.
2. Train on the fold's train window (Step 1).
3. Optionally tune (Step 3).
4. Test on the fold's next window (Step 2).
5. Record profit factor, Sharpe, max DD and the gated-vs-ungated delta.

**Stitched across folds, the out-of-sample segments are your honest backtest.** If most folds pass, retrain on the most recent window and you're ready for sim.

### Step 5: Before going live
- Run in **sim / paper** for a few weeks with learning **off**, and compare the fills and exit-reason mix to the backtest.
- Retrain on a schedule (e.g. monthly). Models don't forget anything on their own, so old regimes stay in them until you retrain from scratch.

---

## Parameters

| Group | Parameter | Default | What it does |
|---|---|---|---|
| Config | Instrument | `LE` | Picks the instrument parameter set (`LE`, `SixE`, `SixS`) |
| KNN Control | Enable KNN Learning | `false` | Collect training samples during the run |
| Signal Tuning | Zone1 ZScore Threshold | `1.2` | Where Z1 starts |
| | Slope Threshold Override | `0.20` | Max normalised slope of the mean |
| | KNN Z1 Min Confidence | `0.55` | Z1 entry gate |
| | KNN Z2 Min Confidence | `0.65` | Z2 add gate (Z3 is fixed at `0.70`) |
| | ADX Block Threshold | `30` | Block when ADX is above this |
| | Hurst Block Threshold | `0.55` | Block when Hurst is above this |
| | Disable Regime Filters | `false` | Turn off ADX/Hurst |
| | Enable VWAP Filter | `false` | LE only: no longs above prior VWAP |
| | KNN Stall Threshold | `0.65` | Exit model stall probability to bail |
| Take Profit | Use Priority Mean TP | `false` | Rest limit take-profits at the mean |
| | Mean TP Target | `RollingMean` | `RollingMean` or `TrueMean` |
| | Use StDev Take Profit | `false` | Take profit past the mean by σ |
| | StDev TP Sigma | `0.5` | That σ offset |
| Position Sizing | Position Multiplier | `1` | Scales the 1-2-3 ladder |
| | Use Custom Ladder / Z1–Z3 Qty | off / 1-2-3 | Custom ladder sizes |
| Direction Filter | Enable Long Only / Short Only | off | One side only |

Instrument sets (hard-coded in `MRParams`):

| | LE | 6E | 6S |
|---|---|---|---|
| EMA blend (fast/slow) | 0.6 / 0.4 | 0.5 / 0.5 | 0.5 / 0.5 |
| Time stop (bars) | 8 | 6 | 6 |
| Session end (CT) | 12:35 | 10:45 | 10:45 |
| Z3 / Z2 exit σ | 2.0 / 1.5 | 2.0 / 1.5 | 1.8 / 1.2 |

---

## Known limitations
- KNN is brute force. That's fine for thousands of samples, but slow with very large models.
- Models only grow, so retrain from scratch periodically instead of training on top.
- The Hurst estimate is a simple R/S on 100 returns, which is noisy and best treated as a coarse regime filter.
- Commission is modelled as $2.50 per side per contract in the internal daily P&L tracking.

## Changes vs. my private copy
- **Session-end exit timezone fix.** The exit engine compared local bar time against a Central Time session end. If your PC isn't on CT, that flattened trades right after entry. It now converts to CT like the entry guards do.

---

## Disclaimer
This code is for **educational and research purposes only**. It is **not financial advice** and not a recommendation to trade any instrument. Futures and FX trading carry a substantial risk of loss and aren't suitable for every investor. Past performance, backtested or live, does not guarantee future results, and backtests have well-known limitations: fills, slippage, latency and look-ahead. The software is provided "as is", without warranty of any kind (see [LICENSE](../LICENSE)). You are solely responsible for any use of it with real money.
