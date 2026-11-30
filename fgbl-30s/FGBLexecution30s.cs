using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum FGBSFGBX30SMechanicalLatentTradeMode
    {
        LogOnly,
        ContinuationOnly,
        FadeOnly,
        CombinedContinuationPriority
    }

    public enum FGBSFGBX30SMechanicalLatentEntryOrderType
    {
        LimitOnly,
        MarketableLimit,
        Market
    }

    public enum FGBSFGBX30SMechanicalLatentState
    {
        NoTrade,
        LongContinuation,
        ShortContinuation,
        LongFade,
        ShortFade
    }

    public class FGBSFGBX30SMechanicalLatentStateStrategy : Strategy
    {
        // Update these three symbols at rollover. Keeping them constant avoids NinjaTrader
        // AddDataSeries loading issues caused by arbitrary runtime instrument names.
        private const string RequiredPrimaryMasterInstrument = "FGBL";
        private const string FgbsReferenceInstrumentName = "FGBS 09-26";
        private const string FgbxReferenceInstrumentName = "FGBX 09-26";
        private const string SizingCodeVersion = "FGBSFGBX30SMLS_20260731_FGBL_v1";

        private const int BipFgbl = 0;
        private const int BipFgbs = 1;
        private const int BipFgbx = 2;
        private const double DefaultFgblTickSize = 0.01;
        private const double DefaultFgblTickValue = 10.00;
        private const double Epsilon = 0.000000001;
        private const int ResidualSlopeWindow = 5;
        private const bool ApplyManualNewsBlockHistorically = false;
        private const bool UseNativeBracketOrders = false;
        private const int MaxPositionContracts = 20;

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        #region Parameters

        [NinjaScriptProperty]
        [Display(Name = "TradeMode", GroupName = "01. Mode", Order = 0)]
        public FGBSFGBX30SMechanicalLatentTradeMode TradeMode { get; set; }

        [Display(Name = "EntryOrderType", GroupName = "01. Mode", Order = 1)]
        private FGBSFGBX30SMechanicalLatentEntryOrderType EntryOrderType { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "TradingEnabled", GroupName = "01. Mode", Order = 2)]
        public bool TradingEnabled { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "ManualNewsBlock", GroupName = "01. Mode", Order = 3)]
        public bool ManualNewsBlock { get; set; }

        [Display(Name = "EnforceFgblPrimary", GroupName = "01. Mode", Order = 4)]
        private bool EnforceFgblPrimary { get; set; }

        [NinjaScriptProperty]
        [Range(1, 3600)]
        [Display(Name = "SignalBarsSeconds", GroupName = "02. Horizons", Order = 0)]
        public int SignalBarsSeconds { get; set; }

        [Range(1, 3600)]
        [Display(Name = "ConfirmHorizonSeconds", GroupName = "02. Horizons", Order = 1)]
        private int ConfirmHorizonSeconds { get; set; }

        [Range(1, 7200)]
        [Display(Name = "TrendHorizonSeconds", GroupName = "02. Horizons", Order = 2)]
        private int TrendHorizonSeconds { get; set; }

        [Range(10, 5000)]
        [Display(Name = "ZLookbackBars", GroupName = "02. Horizons", Order = 3)]
        private int ZLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 2.0)]
        [Display(Name = "BetaFGBS", GroupName = "03. Latent Model", Order = 0)]
        public double BetaFGBS { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 2.0)]
        [Display(Name = "BetaFGBX", GroupName = "03. Latent Model", Order = 1)]
        public double BetaFGBX { get; set; }

        [Range(0.0, 0.01)]
        [Display(Name = "MinRollingStd", GroupName = "03. Latent Model", Order = 2)]
        private double MinRollingStd { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 10.0)]
        [Display(Name = "FairMoveZThreshold", GroupName = "04. Continuation", Order = 0)]
        public double FairMoveZThreshold { get; set; }

        [Range(0.0, 1.0)]
        [Display(Name = "AlignmentScoreThreshold", GroupName = "04. Continuation", Order = 1)]
        private double AlignmentScoreThreshold { get; set; }

        [Range(0.0, 1.0)]
        [Display(Name = "MinContinuationConfirmationScore", GroupName = "04. Continuation", Order = 2)]
        private double MinContinuationConfirmationScore { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1.0)]
        [Display(Name = "PullbackMinPct", GroupName = "04. Continuation", Order = 3)]
        public double PullbackMinPct { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1.0)]
        [Display(Name = "PullbackMaxPct", GroupName = "04. Continuation", Order = 4)]
        public double PullbackMaxPct { get; set; }

        [Range(1, 100)]
        [Display(Name = "MinImpulseTicks", GroupName = "04. Continuation", Order = 5)]
        private int MinImpulseTicks { get; set; }

        [Range(2, 200)]
        [Display(Name = "ImpulseLookbackBars", GroupName = "04. Continuation", Order = 6)]
        private int ImpulseLookbackBars { get; set; }

        [Range(0, 100)]
        [Display(Name = "MaxResidualAgainstContinuationTicks", GroupName = "04. Continuation", Order = 7)]
        private int MaxResidualAgainstContinuationTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "ContinuationTargetTicks", GroupName = "04. Continuation", Order = 8)]
        public int ContinuationTargetTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "ContinuationStopTicks", GroupName = "04. Continuation", Order = 9)]
        public int ContinuationStopTicks { get; set; }

        [Range(1, 3600)]
        [Display(Name = "ContinuationTimeStopSeconds", GroupName = "04. Continuation", Order = 10)]
        private int ContinuationTimeStopSeconds { get; set; }

        [Range(0, 20)]
        [Display(Name = "ContinuationEntryOffsetTicks", GroupName = "04. Continuation", Order = 11)]
        private int ContinuationEntryOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "ResidualFadeTicks", GroupName = "05. Fade", Order = 0)]
        public int ResidualFadeTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 10.0)]
        [Display(Name = "ResidualZThreshold", GroupName = "05. Fade", Order = 1)]
        public double ResidualZThreshold { get; set; }

        [Range(0.0, 5.0)]
        [Display(Name = "FadeMaxFairMoveZ", GroupName = "05. Fade", Order = 2)]
        private double FadeMaxFairMoveZ { get; set; }

        [Range(0.0, 5.0)]
        [Display(Name = "MaxConfirmationScore", GroupName = "05. Fade", Order = 3)]
        private double MaxConfirmationScore { get; set; }

        [Range(0.0, 2.0)]
        [Display(Name = "FadeTargetFraction", GroupName = "05. Fade", Order = 4)]
        private double FadeTargetFraction { get; set; }

        [Range(0.0, 2.0)]
        [Display(Name = "FadeStopFraction", GroupName = "05. Fade", Order = 5)]
        private double FadeStopFraction { get; set; }

        [Range(1, 200)]
        [Display(Name = "FadeMinTargetTicks", GroupName = "05. Fade", Order = 6)]
        private int FadeMinTargetTicks { get; set; }

        [Range(1, 200)]
        [Display(Name = "FadeMaxTargetTicks", GroupName = "05. Fade", Order = 7)]
        private int FadeMaxTargetTicks { get; set; }

        [Range(1, 200)]
        [Display(Name = "FadeMinStopTicks", GroupName = "05. Fade", Order = 8)]
        private int FadeMinStopTicks { get; set; }

        [Range(1, 200)]
        [Display(Name = "FadeMaxStopTicks", GroupName = "05. Fade", Order = 9)]
        private int FadeMaxStopTicks { get; set; }

        [Range(1, 3600)]
        [Display(Name = "FadeTimeStopSeconds", GroupName = "05. Fade", Order = 10)]
        private int FadeTimeStopSeconds { get; set; }

        [Range(0, 20)]
        [Display(Name = "FadeEntryOffsetTicks", GroupName = "05. Fade", Order = 11)]
        private int FadeEntryOffsetTicks { get; set; }

        [Range(0.0, 20.0)]
        [Display(Name = "ContinuationScoreThreshold", GroupName = "06. Selector", Order = 0)]
        private double ContinuationScoreThreshold { get; set; }

        [Range(0.0, 20.0)]
        [Display(Name = "FadeScoreThreshold", GroupName = "06. Selector", Order = 1)]
        private double FadeScoreThreshold { get; set; }

        [Range(0.0, 20.0)]
        [Display(Name = "DominanceMargin", GroupName = "06. Selector", Order = 2)]
        private double DominanceMargin { get; set; }

        [Range(0.0, 1.0)]
        [Display(Name = "AlignmentBreakThreshold", GroupName = "06. Selector", Order = 3)]
        private double AlignmentBreakThreshold { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "ContinuationFairZWeight", GroupName = "06. Selector", Order = 4)]
        private double ContinuationFairZWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "ContinuationAlignmentWeight", GroupName = "06. Selector", Order = 5)]
        private double ContinuationAlignmentWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "ContinuationPullbackWeight", GroupName = "06. Selector", Order = 6)]
        private double ContinuationPullbackWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "ContinuationSlopeWeight", GroupName = "06. Selector", Order = 7)]
        private double ContinuationSlopeWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "ContinuationResidualPenaltyWeight", GroupName = "06. Selector", Order = 8)]
        private double ContinuationResidualPenaltyWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "FadeResidualZWeight", GroupName = "06. Selector", Order = 9)]
        private double FadeResidualZWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "FadeResidualTicksWeight", GroupName = "06. Selector", Order = 10)]
        private double FadeResidualTicksWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "FadeCompressionWeight", GroupName = "06. Selector", Order = 11)]
        private double FadeCompressionWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "FadeWeakConfirmationWeight", GroupName = "06. Selector", Order = 12)]
        private double FadeWeakConfirmationWeight { get; set; }

        [Range(0.0, 10.0)]
        [Display(Name = "FadeFairMovePenaltyWeight", GroupName = "06. Selector", Order = 13)]
        private double FadeFairMovePenaltyWeight { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Contracts", GroupName = "07. Risk", Order = 0)]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "MaxTradesPerDay", GroupName = "07. Risk", Order = 2)]
        public int MaxTradesPerDay { get; set; }

        [Range(1, 100)]
        [Display(Name = "MaxConsecutiveLosses", GroupName = "07. Risk", Order = 3)]
        private int MaxConsecutiveLosses { get; set; }

        [Range(1, 100)]
        [Display(Name = "CooldownAfterLosses", GroupName = "07. Risk", Order = 4)]
        private int CooldownAfterLosses { get; set; }

        [Range(1, 1440)]
        [Display(Name = "CooldownMinutes", GroupName = "07. Risk", Order = 5)]
        private int CooldownMinutes { get; set; }

        [Range(0.0, 1000000.0)]
        [Display(Name = "DailyLossSoftStopDollars", GroupName = "07. Risk", Order = 6)]
        private double DailyLossSoftStopDollars { get; set; }

        [Range(0.0, 1000000.0)]
        [Display(Name = "DailyProfitLockDollars", GroupName = "07. Risk", Order = 7)]
        private double DailyProfitLockDollars { get; set; }

        [Display(Name = "NoOvernight", GroupName = "07. Risk", Order = 8)]
        private bool NoOvernight { get; set; }

        [Range(1, 120)]
        [Display(Name = "ExitBeforeSessionCloseMinutes", GroupName = "07. Risk", Order = 9)]
        private int ExitBeforeSessionCloseMinutes { get; set; }

        [Range(0.01, 10.0)]
        [Display(Name = "FgblTickValueDollars", GroupName = "07. Risk", Order = 10)]
        private double FgblTickValueDollars { get; set; }

        [Range(1, 300)]
        [Display(Name = "EntryTimeoutSeconds", GroupName = "08. Execution", Order = 0)]
        private int EntryTimeoutSeconds { get; set; }

        [Range(0, 20)]
        [Display(Name = "MarketableLimitOffsetTicks", GroupName = "08. Execution", Order = 1)]
        private int MarketableLimitOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "TradingSessionStart (HHmmss)", GroupName = "09. Session", Order = 0)]
        public int TradingSessionStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "TradingSessionEnd (HHmmss)", GroupName = "09. Session", Order = 1)]
        public int TradingSessionEnd { get; set; }

        [Range(0, 235959)]
        [Display(Name = "SessionCloseTime", GroupName = "09. Session", Order = 2)]
        private int SessionCloseTime { get; set; }

        [Display(Name = "EnableCsvLogging", GroupName = "10. Logging", Order = 0)]
        private bool EnableCsvLogging { get; set; }

        [Display(Name = "OutputRootFolder", GroupName = "10. Logging", Order = 1)]
        private string OutputRootFolder { get; set; }

        [Display(Name = "OutputRunTag", GroupName = "10. Logging", Order = 2)]
        private string OutputRunTag { get; set; }

        #endregion

        #region Fields

        private RollingWindowStats fairMoveStats;
        private RollingWindowStats residualStats;
        private RollingWindowStats fgblReturnStats;
        private RollingWindowStats fgbsReturnStats;
        private RollingWindowStats fgbxReturnStats;
        private Queue<double> residualSlopeBuffer;

        private Order entryOrder;
        private TradeCandidate pendingCandidate;
        private string pendingSignalName;
        private int pendingEntryBar;
        private DateTime pendingEntryTime;

        private bool activeTrade;
        private bool exitSubmitted;
        private string pendingExitReason;
        private string activeEntrySignal;
        private FGBSFGBX30SMechanicalLatentState activeState;
        private int activeDirection;
        private int activeRequestedQuantity;
        private int activeQuantity;
        private double activeEntryValue;
        private int activeEntryFillCount;
        private int activeExitQuantity;
        private double activeExitValue;
        private int activeExitFillCount;
        private int activeEntryBar;
        private DateTime activeEntryTime;
        private double activeEntryPrice;
        private double activeEntryResidualTicks;
        private int activeTargetTicks;
        private int activeStopTicks;
        private int activeTimeStopSeconds;
        private double activeHighSinceEntry;
        private double activeLowSinceEntry;
        private double activeMfeTicks;
        private double activeMaeTicks;

        private DateTime currentSessionDate;
        private int tradesToday;
        private int consecutiveLosses;
        private bool maxConsecutiveLossStopHit;
        private double dailyPnl;
        private DateTime cooldownUntil;

        private bool printedPrimaryWarning;
        private bool printedPrimaryInstrumentWarning;
        private bool printedReferenceDataWarning;
        private bool printedHistoricalNewsBlockWarning;
        private bool loggingFailed;

        private StreamWriter signalsWriter;
        private StreamWriter statesWriter;
        private StreamWriter tradesWriter;
        private StreamWriter attributionWriter;
        private string runFolder;

        private int continuationTrades;
        private int fadeTrades;
        private int longContinuationTrades;
        private int shortContinuationTrades;
        private int longFadeTrades;
        private int shortFadeTrades;
        private double continuationDollars;
        private double fadeDollars;
        private double longContinuationDollars;
        private double shortContinuationDollars;
        private double longFadeDollars;
        private double shortFadeDollars;

        #endregion

        #region NinjaScript Lifecycle

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "FGBSFGBX30SMechanicalLatentStateStrategy";
                Description = "No-Level-2 30-second FGBL latent-state strategy using FGBS and FGBX reference bars.";

                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 300;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                TraceOrders = false;
                IsInstantiatedOnEachOptimizationIteration = true;

                TradeMode = FGBSFGBX30SMechanicalLatentTradeMode.CombinedContinuationPriority;
                EntryOrderType = FGBSFGBX30SMechanicalLatentEntryOrderType.LimitOnly;
                TradingEnabled = true;
                ManualNewsBlock = false;
                EnforceFgblPrimary = true;

                SignalBarsSeconds = 30;
                ConfirmHorizonSeconds = 60;
                TrendHorizonSeconds = 120;
                ZLookbackBars = 120;

                BetaFGBS = 0.20;
                BetaFGBX = 0.32;
                MinRollingStd = 0.00000001;

                FairMoveZThreshold = 1.25;
                AlignmentScoreThreshold = 0.67;
                MinContinuationConfirmationScore = 0.25;
                PullbackMinPct = 0.20;
                PullbackMaxPct = 0.66;
                MinImpulseTicks = 3;
                ImpulseLookbackBars = 20;
                MaxResidualAgainstContinuationTicks = 8;
                ContinuationTargetTicks = 5;
                ContinuationStopTicks = 4;
                ContinuationTimeStopSeconds = 180;
                ContinuationEntryOffsetTicks = 1;

                ResidualFadeTicks = 4;
                ResidualZThreshold = 2.0;
                FadeMaxFairMoveZ = 1.0;
                MaxConfirmationScore = 0.50;
                FadeTargetFraction = 0.50;
                FadeStopFraction = 0.75;
                FadeMinTargetTicks = 2;
                FadeMaxTargetTicks = 8;
                FadeMinStopTicks = 3;
                FadeMaxStopTicks = 10;
                FadeTimeStopSeconds = 120;
                FadeEntryOffsetTicks = 1;

                ContinuationScoreThreshold = 2.0;
                FadeScoreThreshold = 2.25;
                DominanceMargin = 0.25;
                AlignmentBreakThreshold = 0.34;
                ContinuationFairZWeight = 1.0;
                ContinuationAlignmentWeight = 1.0;
                ContinuationPullbackWeight = 1.0;
                ContinuationSlopeWeight = 0.50;
                ContinuationResidualPenaltyWeight = 0.50;
                FadeResidualZWeight = 1.0;
                FadeResidualTicksWeight = 0.25;
                FadeCompressionWeight = 1.0;
                FadeWeakConfirmationWeight = 1.0;
                FadeFairMovePenaltyWeight = 0.50;

                Contracts = 1;
                MaxTradesPerDay = 12;
                MaxConsecutiveLosses = 5;
                CooldownAfterLosses = 3;
                CooldownMinutes = 10;
                DailyLossSoftStopDollars = 0.0;
                DailyProfitLockDollars = 0.0;
                NoOvernight = false;
                ExitBeforeSessionCloseMinutes = 5;
                FgblTickValueDollars = DefaultFgblTickValue;

                EntryTimeoutSeconds = 45;
                MarketableLimitOffsetTicks = 1;

                // Session inputs use the timestamps configured in NinjaTrader.
                // Equal start/end values mean all available market hours (the default).
                TradingSessionStart = 000000;
                TradingSessionEnd = 000000;
                SessionCloseTime = 220000;

                EnableCsvLogging = false;
                OutputRootFolder = @"C:\NinjaTrader8\Logs\FGBL30s";
                OutputRunTag = string.Empty;

                BarsRequiredToTrade = 50;
            }
            else if (State == State.Configure)
            {
                BarsRequiredToTrade = Math.Max(50, Math.Max(ImpulseLookbackBars, HorizonBars(TrendHorizonSeconds)) + 5);

                AddDataSeries(FgbsReferenceInstrumentName, BarsPeriodType.Second, SignalBarsSeconds);
                AddDataSeries(FgbxReferenceInstrumentName, BarsPeriodType.Second, SignalBarsSeconds);
            }
            else if (State == State.DataLoaded)
            {
                ResetModelState();
                InitializeLogging();
                Print(Name + " loaded. SizingVersion=" + SizingCodeVersion
                    + ", Contracts=" + Contracts
                    + ", EffectiveEntryQuantity=" + GetEntryQuantity());
            }
            else if (State == State.Terminated)
            {
                WriteAttributionSummary();
                CloseLogging();
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != BipFgbl)
                return;

            ResetDailyIfNeeded();
            ReconcileFlatPositionState();
            WarnIfPrimarySetupLooksWrong();
            WarnIfHistoricalNewsBlockIgnored();

            LatentSnapshot snapshot;
            string snapshotReason;
            bool hasSnapshot = TryBuildSnapshot(out snapshot, out snapshotReason);

            if (!hasSnapshot)
            {
                if (!printedReferenceDataWarning && CurrentBar > BarsRequiredToTrade + ZLookbackBars)
                {
                    printedReferenceDataWarning = true;
                    Print("FGBSFGBX30SMechanicalLatentStateStrategy has no model snapshot yet: " + snapshotReason
                        + ". FGBL bars=" + CurrentBars[BipFgbl]
                        + ", FGBS bars=" + CurrentBars[BipFgbs]
                        + ", FGBX bars=" + CurrentBars[BipFgbx]
                        + ". Check FGBS/FGBX contract constants and historical data.");
                }

                ManageOpenPositionWithoutModel();
                return;
            }

            TradeCandidate modelCandidate = SelectCandidate(snapshot);
            ManagePendingEntry(snapshot);
            ManageOpenPosition(snapshot);

            string hardFilterReason;
            bool canSubmit = CanSubmitNewEntry(modelCandidate, out hardFilterReason);
            FGBSFGBX30SMechanicalLatentState selectedState = canSubmit ? modelCandidate.State : FGBSFGBX30SMechanicalLatentState.NoTrade;
            string reason = canSubmit ? modelCandidate.Reason : CombineReasons(modelCandidate.Reason, hardFilterReason);

            LogSignal(snapshot, modelCandidate, selectedState, reason);
            LogState(snapshot, modelCandidate, selectedState, reason);

            if (canSubmit)
                SubmitEntry(modelCandidate);

        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order == null || string.IsNullOrEmpty(pendingSignalName) || order.Name != pendingSignalName)
                return;

            if (orderState == OrderState.Accepted || orderState == OrderState.Working || orderState == OrderState.PartFilled)
            {
                entryOrder = order;
                return;
            }

            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
                ClearPendingEntry();
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null)
                return;

            Order order = execution.Order;

            if ((!string.IsNullOrEmpty(pendingSignalName) && order.Name == pendingSignalName)
                || (activeTrade && !string.IsNullOrEmpty(activeEntrySignal) && order.Name == activeEntrySignal))
            {
                RegisterEntryFill(price, quantity, time, order.OrderState);
                return;
            }

            if (!activeTrade)
                return;

            bool exitAction = order.OrderAction == OrderAction.Sell || order.OrderAction == OrderAction.BuyToCover;
            if (exitAction)
                RegisterExitFill(price, quantity, time, ResolveExitReason(order), marketPosition);
        }

        #endregion

        #region Model Evaluation

        private bool TryBuildSnapshot(out LatentSnapshot snapshot, out string reason)
        {
            snapshot = new LatentSnapshot();
            reason = string.Empty;

            int confirmBars = HorizonBars(ConfirmHorizonSeconds);
            int trendBars = HorizonBars(TrendHorizonSeconds);
            int minBars = Math.Max(Math.Max(confirmBars, trendBars), Math.Max(ImpulseLookbackBars, 2));

            if (CurrentBars[BipFgbl] < minBars || CurrentBars[BipFgbs] < minBars || CurrentBars[BipFgbx] < minBars)
            {
                reason = "WaitingForBars";
                return false;
            }

            double fgblPrice = Closes[BipFgbl][0];
            double fgbsPrice = Closes[BipFgbs][0];
            double fgbxPrice = Closes[BipFgbx][0];

            if (fgblPrice <= 0.0 || fgbsPrice <= 0.0 || fgbxPrice <= 0.0)
            {
                reason = "BadPrice";
                return false;
            }

            double rFgbl = LogReturn(BipFgbl, confirmBars);
            double rFgbs = LogReturn(BipFgbs, confirmBars);
            double rFgbx = LogReturn(BipFgbx, confirmBars);
            double trendFgbl = LogReturn(BipFgbl, trendBars);
            double trendFgbs = LogReturn(BipFgbs, trendBars);
            double trendFgbx = LogReturn(BipFgbx, trendBars);

            double fairReturn = BetaFGBS * rFgbs + BetaFGBX * rFgbx;
            double trendFairReturn = BetaFGBS * trendFgbs + BetaFGBX * trendFgbx;
            double residualReturn = rFgbl - fairReturn;
            double tickSize = EffectiveTickSize();
            double residualTicks = residualReturn * fgblPrice / tickSize;
            double yHat = fgblPrice - residualTicks * tickSize;
            double fairMoveTicks = fairReturn * fgblPrice / tickSize;
            double trendFairMoveTicks = trendFairReturn * fgblPrice / tickSize;
            double fgblMoveTicks = rFgbl * fgblPrice / tickSize;
            double trendFgblMoveTicks = trendFgbl * fgblPrice / tickSize;

            fairMoveStats.Add(trendFairReturn);
            residualStats.Add(residualReturn);
            fgblReturnStats.Add(rFgbl);
            fgbsReturnStats.Add(rFgbs);
            fgbxReturnStats.Add(rFgbx);

            if (fairMoveStats.Count < ZLookbackBars || residualStats.Count < ZLookbackBars)
            {
                reason = "WarmingZScores";
                return false;
            }

            double fairZ;
            double residualZ;
            double fgblZ;
            double fgbsZ;
            double fgbxZ;
            if (!fairMoveStats.TryZScore(trendFairReturn, MinRollingStd, out fairZ)
                || !residualStats.TryZScore(residualReturn, MinRollingStd, out residualZ)
                || !fgblReturnStats.TryZScore(rFgbl, MinRollingStd, out fgblZ)
                || !fgbsReturnStats.TryZScore(rFgbs, MinRollingStd, out fgbsZ)
                || !fgbxReturnStats.TryZScore(rFgbx, MinRollingStd, out fgbxZ))
            {
                reason = "RollingStdTooSmall";
                return false;
            }

            snapshot.Timestamp = Time[0];
            snapshot.FgblPrice = fgblPrice;
            snapshot.FgbsPrice = fgbsPrice;
            snapshot.FgbxPrice = fgbxPrice;
            snapshot.RFgbl = rFgbl;
            snapshot.RFgbs = rFgbs;
            snapshot.RFgbx = rFgbx;
            snapshot.FairReturn = fairReturn;
            snapshot.TrendFairReturn = trendFairReturn;
            snapshot.ResidualReturn = residualReturn;
            snapshot.ResidualTicks = residualTicks;
            snapshot.ResidualZ = residualZ;
            snapshot.YHat = yHat;
            snapshot.FairMoveZ = fairZ;
            snapshot.FgblReturnZ = fgblZ;
            snapshot.FgbsReturnZ = fgbsZ;
            snapshot.FgbxReturnZ = fgbxZ;
            snapshot.FairMoveTicks = fairMoveTicks;
            snapshot.TrendFairMoveTicks = trendFairMoveTicks;
            snapshot.FgblMoveTicks = fgblMoveTicks;
            snapshot.ConfirmationScore = Math.Abs(trendFairMoveTicks) / Math.Max(Math.Abs(trendFgblMoveTicks), Epsilon);
            snapshot.AlignmentScore = AlignmentScore(Math.Sign(trendFairReturn), trendFgbl, trendFgbs, trendFgbx);
            UpdateResidualSlope(snapshot, residualTicks);

            PullbackInfo longPullback;
            PullbackInfo shortPullback;
            snapshot.HasLongPullback = TryGetPullbackInfo(true, out longPullback);
            snapshot.HasShortPullback = TryGetPullbackInfo(false, out shortPullback);
            snapshot.LongPullbackPct = longPullback.PullbackPct;
            snapshot.ShortPullbackPct = shortPullback.PullbackPct;
            snapshot.LongPullbackQuality = longPullback.Quality;
            snapshot.ShortPullbackQuality = shortPullback.Quality;
            snapshot.ImpulseHigh = longPullback.ImpulseHigh;
            snapshot.ImpulseLow = longPullback.ImpulseLow;
            snapshot.ImpulseTicks = Math.Max(longPullback.ImpulseTicks, shortPullback.ImpulseTicks);

            return true;
        }

        private TradeCandidate SelectCandidate(LatentSnapshot snapshot)
        {
            TradeCandidate longContinuation = BuildContinuationCandidate(snapshot, true);
            TradeCandidate shortContinuation = BuildContinuationCandidate(snapshot, false);
            TradeCandidate longFade = BuildFadeCandidate(snapshot, true);
            TradeCandidate shortFade = BuildFadeCandidate(snapshot, false);

            snapshot.LongContinuationScore = longContinuation.Score;
            snapshot.ShortContinuationScore = shortContinuation.Score;
            snapshot.LongFadeScore = longFade.Score;
            snapshot.ShortFadeScore = shortFade.Score;

            TradeCandidate bestContinuation = BestValid(longContinuation, shortContinuation);
            TradeCandidate bestFade = BestValid(longFade, shortFade);

            snapshot.BestContinuationScore = bestContinuation.Score;
            snapshot.BestFadeScore = bestFade.Score;
            snapshot.BestContinuationState = bestContinuation.State;
            snapshot.BestFadeState = bestFade.State;

            FGBSFGBX30SMechanicalLatentTradeMode effectiveMode = TradeMode == FGBSFGBX30SMechanicalLatentTradeMode.LogOnly
                ? FGBSFGBX30SMechanicalLatentTradeMode.CombinedContinuationPriority
                : TradeMode;

            if (effectiveMode == FGBSFGBX30SMechanicalLatentTradeMode.ContinuationOnly)
            {
                if (bestContinuation.IsValid && bestContinuation.Score >= ContinuationScoreThreshold)
                    return bestContinuation.WithReason("ContinuationOnly");

                return TradeCandidate.NoTrade("NoValidContinuation");
            }

            if (effectiveMode == FGBSFGBX30SMechanicalLatentTradeMode.FadeOnly)
            {
                if (bestFade.IsValid && bestFade.Score >= FadeScoreThreshold)
                    return bestFade.WithReason("FadeOnly");

                return TradeCandidate.NoTrade("NoValidFade");
            }

            if (bestContinuation.IsValid
                && bestContinuation.Score >= ContinuationScoreThreshold
                && bestContinuation.Score >= bestFade.Score + DominanceMargin)
            {
                return bestContinuation.WithReason("ContinuationDominates");
            }

            if (bestFade.IsValid
                && bestFade.Score >= FadeScoreThreshold
                && bestFade.Score >= bestContinuation.Score + DominanceMargin)
            {
                return bestFade.WithReason("FadeDominates");
            }

            if (bestContinuation.IsValid || bestFade.IsValid)
                return TradeCandidate.NoTrade("ConflictOrInsufficientDominance");

            return TradeCandidate.NoTrade("NoState");
        }

        private TradeCandidate BuildContinuationCandidate(LatentSnapshot snapshot, bool isLong)
        {
            PullbackInfo pullback;
            bool hasPullback = TryGetPullbackInfo(isLong, out pullback);
            double pullbackQuality = hasPullback ? pullback.Quality : 0.0;
            double residualExtension = isLong ? Math.Max(0.0, snapshot.ResidualTicks) : Math.Max(0.0, -snapshot.ResidualTicks);
            double residualPenalty = MaxResidualAgainstContinuationTicks <= 0
                ? 0.0
                : Clamp(residualExtension / Math.Max(MaxResidualAgainstContinuationTicks, 1), 0.0, 2.0);
            double slopeStrength = Clamp(Math.Abs(snapshot.TrendFairMoveTicks) / Math.Max(MinImpulseTicks, 1), 0.0, 2.0);

            double score =
                ContinuationFairZWeight * Math.Abs(snapshot.FairMoveZ)
                + ContinuationAlignmentWeight * snapshot.AlignmentScore
                + ContinuationPullbackWeight * pullbackQuality
                + ContinuationSlopeWeight * slopeStrength
                - ContinuationResidualPenaltyWeight * residualPenalty;

            bool fairDirection = isLong ? snapshot.FairMoveZ >= FairMoveZThreshold : snapshot.FairMoveZ <= -FairMoveZThreshold;
            bool trendDirection = isLong ? snapshot.TrendFairReturn > 0.0 : snapshot.TrendFairReturn < 0.0;
            double yHatTolerance = 6.0 * EffectiveTickSize();
            bool yHatSide = isLong ? snapshot.FgblPrice >= snapshot.YHat - yHatTolerance : snapshot.FgblPrice <= snapshot.YHat + yHatTolerance;
            bool residualNotExtreme = isLong
                ? snapshot.ResidualTicks <= MaxResidualAgainstContinuationTicks
                : snapshot.ResidualTicks >= -MaxResidualAgainstContinuationTicks;
            bool confirmationOk = snapshot.ConfirmationScore >= MinContinuationConfirmationScore
                || Math.Abs(snapshot.FairMoveZ) >= FairMoveZThreshold + 0.50;

            bool valid = fairDirection
                && trendDirection
                && snapshot.AlignmentScore >= AlignmentScoreThreshold
                && hasPullback
                && pullback.IsValid
                && yHatSide
                && residualNotExtreme
                && confirmationOk;

            int direction = isLong ? 1 : -1;
            FGBSFGBX30SMechanicalLatentState state = isLong
                ? FGBSFGBX30SMechanicalLatentState.LongContinuation
                : FGBSFGBX30SMechanicalLatentState.ShortContinuation;

            double limitPrice = BuildContinuationLimitPrice(snapshot, pullback, isLong);
            return new TradeCandidate
            {
                IsValid = valid,
                State = state,
                Direction = direction,
                LimitPrice = limitPrice,
                TargetTicks = ContinuationTargetTicks,
                StopTicks = ContinuationStopTicks,
                TimeStopSeconds = ContinuationTimeStopSeconds,
                Score = score,
                ContinuationScore = score,
                FadeScore = 0.0,
                PullbackPct = pullback.PullbackPct,
                EntryResidualTicks = snapshot.ResidualTicks,
                Reason = valid ? "ContinuationCandidate" : "ContinuationFiltersFailed"
            };
        }

        private TradeCandidate BuildFadeCandidate(LatentSnapshot snapshot, bool isLong)
        {
            double residualAbs = Math.Abs(snapshot.ResidualTicks);
            double compression = 0.0;
            if (snapshot.HasPreviousResidual && residualAbs > Epsilon)
                compression = Clamp(Math.Abs(snapshot.ResidualDeltaTicks) / residualAbs, 0.0, 1.0);

            double weakConfirmation = MaxConfirmationScore <= 0.0
                ? 0.0
                : Clamp(1.0 - snapshot.ConfirmationScore / MaxConfirmationScore, 0.0, 1.0);
            double score =
                FadeResidualZWeight * Math.Abs(snapshot.ResidualZ)
                + FadeResidualTicksWeight * (residualAbs / Math.Max(ResidualFadeTicks, 1))
                + FadeCompressionWeight * compression
                + FadeWeakConfirmationWeight * weakConfirmation
                - FadeFairMovePenaltyWeight * Math.Abs(snapshot.FairMoveZ);

            bool residualExtreme = isLong
                ? snapshot.ResidualTicks <= -ResidualFadeTicks && snapshot.ResidualZ <= -ResidualZThreshold
                : snapshot.ResidualTicks >= ResidualFadeTicks && snapshot.ResidualZ >= ResidualZThreshold;
            bool fairWeak = Math.Abs(snapshot.FairMoveZ) <= FadeMaxFairMoveZ;
            bool confirmationWeak = snapshot.ConfirmationScore <= MaxConfirmationScore;
            bool slopeTurns = snapshot.HasPreviousResidual
                && (isLong ? snapshot.ResidualDeltaTicks > 0.0 : snapshot.ResidualDeltaTicks < 0.0);
            bool yHatSide = isLong ? snapshot.FgblPrice < snapshot.YHat : snapshot.FgblPrice > snapshot.YHat;

            bool valid = residualExtreme
                && fairWeak
                && confirmationWeak
                && slopeTurns
                && yHatSide;

            int targetTicks = (int)Math.Round(Clamp(FadeTargetFraction * residualAbs, FadeMinTargetTicks, FadeMaxTargetTicks));
            int stopTicks = (int)Math.Round(Clamp(FadeStopFraction * residualAbs, FadeMinStopTicks, FadeMaxStopTicks));

            int direction = isLong ? 1 : -1;
            FGBSFGBX30SMechanicalLatentState state = isLong
                ? FGBSFGBX30SMechanicalLatentState.LongFade
                : FGBSFGBX30SMechanicalLatentState.ShortFade;

            return new TradeCandidate
            {
                IsValid = valid,
                State = state,
                Direction = direction,
                LimitPrice = BuildFadeLimitPrice(snapshot, isLong),
                TargetTicks = Math.Max(1, targetTicks),
                StopTicks = Math.Max(1, stopTicks),
                TimeStopSeconds = FadeTimeStopSeconds,
                Score = score,
                ContinuationScore = 0.0,
                FadeScore = score,
                PullbackPct = 0.0,
                EntryResidualTicks = snapshot.ResidualTicks,
                Reason = valid ? "FadeCandidate" : "FadeFiltersFailed"
            };
        }

        #endregion

        #region Entry And Exit Management

        private bool CanSubmitNewEntry(TradeCandidate candidate, out string reason)
        {
            reason = string.Empty;

            if (candidate == null || candidate.State == FGBSFGBX30SMechanicalLatentState.NoTrade || !candidate.IsValid)
            {
                reason = candidate == null ? "NoCandidate" : candidate.Reason;
                return false;
            }

            if (TradeMode == FGBSFGBX30SMechanicalLatentTradeMode.LogOnly)
            {
                reason = "LogOnly";
                return false;
            }

            if (!TradingEnabled)
            {
                reason = "TradingDisabled";
                return false;
            }

            if (IsManualNewsBlockActive())
            {
                reason = "ManualNewsBlock";
                return false;
            }

            if (!IsPrimaryFgbl())
            {
                reason = "PrimaryInstrumentIsNotFGBL";
                return false;
            }

            if (!IsEntryTimeAllowed(ToTime(Time[0])))
            {
                reason = "OutsideEntryWindow";
                return false;
            }

            if (NoOvernight && IsExitBeforeCloseTime(ToTime(Time[0])))
            {
                reason = "ExitBeforeCloseWindow";
                return false;
            }

            if (Position.MarketPosition != MarketPosition.Flat || activeTrade)
            {
                reason = Position.MarketPosition != MarketPosition.Flat ? "PositionOpen" : "ActiveTradeStateOpen";
                return false;
            }

            if (entryOrder != null || pendingCandidate != null)
            {
                reason = "EntryOrderPending";
                return false;
            }

            if (tradesToday >= MaxTradesPerDay)
            {
                reason = "MaxTradesPerDay";
                return false;
            }

            if (maxConsecutiveLossStopHit || consecutiveLosses >= MaxConsecutiveLosses)
            {
                reason = "MaxConsecutiveLosses";
                return false;
            }

            if (cooldownUntil != DateTime.MinValue && Time[0] < cooldownUntil)
            {
                reason = "Cooldown";
                return false;
            }

            if (DailyLossSoftStopDollars > 0.0 && dailyPnl <= -DailyLossSoftStopDollars)
            {
                reason = "DailyLossSoftStop";
                return false;
            }

            if (DailyProfitLockDollars > 0.0 && dailyPnl >= DailyProfitLockDollars)
            {
                reason = "DailyProfitLock";
                return false;
            }

            if (Contracts <= 0 || MaxPositionContracts <= 0)
            {
                reason = "InvalidQuantity";
                return false;
            }

            return true;
        }

        private void SubmitEntry(TradeCandidate candidate)
        {
            int quantity = GetEntryQuantity();
            if (quantity <= 0)
                return;

            string signalName = BuildSignalName(candidate);
            double limitPrice = RoundToTick(candidate.LimitPrice);

            if (UseNativeBracketOrders)
            {
                SetProfitTarget(signalName, CalculationMode.Ticks, candidate.TargetTicks);
                SetStopLoss(signalName, CalculationMode.Ticks, candidate.StopTicks, false);
            }

            pendingCandidate = candidate.Clone();
            pendingSignalName = signalName;
            pendingEntryBar = CurrentBar;
            pendingEntryTime = Time[0];

            if (EntryOrderType == FGBSFGBX30SMechanicalLatentEntryOrderType.Market)
            {
                if (candidate.Direction > 0)
                    EnterLong(BipFgbl, quantity, signalName);
                else
                    EnterShort(BipFgbl, quantity, signalName);
                return;
            }

            if (EntryOrderType == FGBSFGBX30SMechanicalLatentEntryOrderType.MarketableLimit)
                limitPrice = candidate.Direction > 0
                    ? RoundToTick(Closes[BipFgbl][0] + MarketableLimitOffsetTicks * EffectiveTickSize())
                    : RoundToTick(Closes[BipFgbl][0] - MarketableLimitOffsetTicks * EffectiveTickSize());

            if (candidate.Direction > 0)
                EnterLongLimit(BipFgbl, true, quantity, limitPrice, signalName);
            else
                EnterShortLimit(BipFgbl, true, quantity, limitPrice, signalName);
        }

        private int GetEntryQuantity()
        {
            return Math.Max(1, Math.Min(Contracts, MaxPositionContracts));
        }

        private void ManagePendingEntry(LatentSnapshot snapshot)
        {
            if (pendingCandidate == null)
                return;

            int timeoutBars = Math.Max(1, HorizonBars(EntryTimeoutSeconds));
            if (CurrentBar - pendingEntryBar >= timeoutBars)
            {
                CancelPendingEntry("EntryTimeout");
                return;
            }

            if (IsPendingSignalInvalid(snapshot))
            {
                CancelPendingEntry("SignalInvalidatedBeforeFill");
                return;
            }

            double targetMove = pendingCandidate.TargetTicks * EffectiveTickSize() * 0.75;
            if (pendingCandidate.Direction > 0 && Highs[BipFgbl][0] >= pendingCandidate.LimitPrice + targetMove)
                CancelPendingEntry("MovedTooCloseToTarget");
            else if (pendingCandidate.Direction < 0 && Lows[BipFgbl][0] <= pendingCandidate.LimitPrice - targetMove)
                CancelPendingEntry("MovedTooCloseToTarget");
        }

        private bool IsPendingSignalInvalid(LatentSnapshot snapshot)
        {
            if (pendingCandidate == null)
                return false;

            if (pendingCandidate.State == FGBSFGBX30SMechanicalLatentState.LongContinuation)
                return snapshot.FgblPrice <= snapshot.YHat || snapshot.TrendFairReturn <= 0.0 || snapshot.AlignmentScore < AlignmentBreakThreshold;

            if (pendingCandidate.State == FGBSFGBX30SMechanicalLatentState.ShortContinuation)
                return snapshot.FgblPrice >= snapshot.YHat || snapshot.TrendFairReturn >= 0.0 || snapshot.AlignmentScore < AlignmentBreakThreshold;

            if (pendingCandidate.State == FGBSFGBX30SMechanicalLatentState.LongFade)
                return snapshot.ResidualTicks > -FadeMinTargetTicks || snapshot.ResidualDeltaTicks < 0.0;

            if (pendingCandidate.State == FGBSFGBX30SMechanicalLatentState.ShortFade)
                return snapshot.ResidualTicks < FadeMinTargetTicks || snapshot.ResidualDeltaTicks > 0.0;

            return false;
        }

        private void CancelPendingEntry(string reason)
        {
            if (entryOrder != null
                && entryOrder.OrderState != OrderState.Filled
                && entryOrder.OrderState != OrderState.Cancelled
                && entryOrder.OrderState != OrderState.Rejected)
            {
                CancelOrder(entryOrder);
            }

            ClearPendingEntry();
        }

        private void ClearPendingEntry()
        {
            entryOrder = null;
            pendingCandidate = null;
            pendingSignalName = null;
            pendingEntryBar = 0;
            pendingEntryTime = DateTime.MinValue;
        }

        private void ManageOpenPosition(LatentSnapshot snapshot)
        {
            if (Position.MarketPosition == MarketPosition.Flat)
                return;

            RecoverUntrackedPositionIfNeeded();
            UpdateOpenTradeExcursions();

            if (!activeTrade || exitSubmitted)
                return;

            if (TrySubmitManualPriceExit())
                return;

            int t = ToTime(Time[0]);
            if (NoOvernight && IsExitBeforeCloseTime(t))
            {
                ExitActivePosition("SessionCloseExit");
                return;
            }

            if (activeTimeStopSeconds > 0 && Time[0] >= activeEntryTime.AddSeconds(activeTimeStopSeconds))
            {
                ExitActivePosition("TimeStop");
                return;
            }

            if (IsModelInvalidated(snapshot))
                ExitActivePosition("Invalidation");
        }

        private void ReconcileFlatPositionState()
        {
            if (Position.MarketPosition != MarketPosition.Flat || !activeTrade)
                return;

            Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: internal active trade state was still set after NinjaTrader position became flat. Resetting internal state to avoid blocking future entries.");
            ResetActiveTrade();
        }
        private void RecoverUntrackedPositionIfNeeded()
        {
            if (activeTrade || Position.MarketPosition == MarketPosition.Flat)
                return;

            if (pendingCandidate != null)
            {
                Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: recovered active trade state from open NinjaTrader position after missing entry execution callback. Signal=" + pendingSignalName);
                RegisterEntryFill(Position.AveragePrice, Math.Max(1, Position.Quantity), Time[0], OrderState.Filled);
                return;
            }

            Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: flattening untracked open position to avoid blocking future entries. Position=" + Position.MarketPosition + " qty=" + Position.Quantity);
            int quantity = Math.Max(1, Position.Quantity);
            if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong(quantity, "FGBSFGBX30SMLS_UntrackedExit", string.Empty);
            else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort(quantity, "FGBSFGBX30SMLS_UntrackedExit", string.Empty);
        }
        private void ManageOpenPositionWithoutModel()
        {
            if (Position.MarketPosition == MarketPosition.Flat)
                return;

            RecoverUntrackedPositionIfNeeded();
            UpdateOpenTradeExcursions();

            if (!activeTrade || exitSubmitted)
                return;

            if (NoOvernight && IsExitBeforeCloseTime(ToTime(Time[0])))
                ExitActivePosition("SessionCloseExit");
        }

        private bool TrySubmitManualPriceExit()
        {
            if (UseNativeBracketOrders || CurrentBar <= activeEntryBar)
                return false;

            double tickSize = EffectiveTickSize();
            double close = Closes[BipFgbl][0];
            double targetPrice = activeEntryPrice + activeDirection * activeTargetTicks * tickSize;
            double stopPrice = activeEntryPrice - activeDirection * activeStopTicks * tickSize;

            if (activeDirection > 0)
            {
                if (close <= stopPrice)
                {
                    ExitActivePosition("StopLoss");
                    return true;
                }

                if (close >= targetPrice)
                {
                    ExitActivePosition("ProfitTarget");
                    return true;
                }
            }
            else if (activeDirection < 0)
            {
                if (close >= stopPrice)
                {
                    ExitActivePosition("StopLoss");
                    return true;
                }

                if (close <= targetPrice)
                {
                    ExitActivePosition("ProfitTarget");
                    return true;
                }
            }

            return false;
        }
        private bool IsModelInvalidated(LatentSnapshot snapshot)
        {
            if (activeState == FGBSFGBX30SMechanicalLatentState.LongContinuation)
                return snapshot.FgblPrice <= snapshot.YHat
                    || snapshot.TrendFairReturn < 0.0
                    || snapshot.AlignmentScore < AlignmentBreakThreshold;

            if (activeState == FGBSFGBX30SMechanicalLatentState.ShortContinuation)
                return snapshot.FgblPrice >= snapshot.YHat
                    || snapshot.TrendFairReturn > 0.0
                    || snapshot.AlignmentScore < AlignmentBreakThreshold;

            if (activeState == FGBSFGBX30SMechanicalLatentState.ShortFade)
                return snapshot.FairMoveZ >= FairMoveZThreshold
                    || (snapshot.BestContinuationState == FGBSFGBX30SMechanicalLatentState.LongContinuation
                        && snapshot.BestContinuationScore >= ContinuationScoreThreshold + DominanceMargin)
                    || snapshot.ResidualTicks >= activeEntryResidualTicks + activeStopTicks;

            if (activeState == FGBSFGBX30SMechanicalLatentState.LongFade)
                return snapshot.FairMoveZ <= -FairMoveZThreshold
                    || (snapshot.BestContinuationState == FGBSFGBX30SMechanicalLatentState.ShortContinuation
                        && snapshot.BestContinuationScore >= ContinuationScoreThreshold + DominanceMargin)
                    || snapshot.ResidualTicks <= activeEntryResidualTicks - activeStopTicks;

            return false;
        }

        private void ExitActivePosition(string reason)
        {
            if (!activeTrade || Position.MarketPosition == MarketPosition.Flat)
                return;

            pendingExitReason = reason;
            exitSubmitted = true;
            int quantity = Math.Max(1, Position.Quantity);
            string exitSignal = "FGBSFGBX30SMLS_" + reason;

            if (activeDirection > 0)
                ExitLong(quantity, exitSignal, activeEntrySignal);
            else
                ExitShort(quantity, exitSignal, activeEntrySignal);
        }

        private void RegisterEntryFill(double price, int quantity, DateTime time, OrderState orderState)
        {
            if (pendingCandidate == null && !activeTrade)
                return;

            int fillQuantity = Math.Max(0, quantity);
            if (fillQuantity <= 0)
                return;

            if (!activeTrade)
            {
                activeTrade = true;
                exitSubmitted = false;
                pendingExitReason = null;
                activeEntrySignal = pendingSignalName;
                activeState = pendingCandidate.State;
                activeDirection = pendingCandidate.Direction;
                activeRequestedQuantity = GetEntryQuantity();
                activeQuantity = 0;
                activeEntryValue = 0.0;
                activeEntryFillCount = 0;
                activeExitQuantity = 0;
                activeExitValue = 0.0;
                activeExitFillCount = 0;
                activeEntryTime = time;
                activeEntryBar = CurrentBar;
                activeEntryResidualTicks = pendingCandidate.EntryResidualTicks;
                activeTargetTicks = pendingCandidate.TargetTicks;
                activeStopTicks = pendingCandidate.StopTicks;
                activeTimeStopSeconds = pendingCandidate.TimeStopSeconds;
                activeHighSinceEntry = price;
                activeLowSinceEntry = price;
                activeMfeTicks = 0.0;
                activeMaeTicks = 0.0;
                tradesToday++;
            }

            activeEntryValue += price * fillQuantity;
            activeQuantity += fillQuantity;
            activeEntryFillCount++;
            activeEntryPrice = activeEntryValue / Math.Max(1, activeQuantity);

            if (price > activeHighSinceEntry)
                activeHighSinceEntry = price;
            if (price < activeLowSinceEntry)
                activeLowSinceEntry = price;

            if (orderState == OrderState.Filled)
                ClearPendingEntry();
        }

        private void RegisterExitFill(double price, int quantity, DateTime time, string exitReason, MarketPosition marketPosition)
        {
            int fillQuantity = Math.Max(0, quantity);
            if (fillQuantity <= 0)
                return;

            activeExitValue += price * fillQuantity;
            activeExitQuantity += fillQuantity;
            activeExitFillCount++;

            if (marketPosition != MarketPosition.Flat && Position.MarketPosition != MarketPosition.Flat)
                return;

            double averageExitPrice = activeExitValue / Math.Max(1, activeExitQuantity);
            double tickSize = EffectiveTickSize();
            double resultTicks = activeDirection > 0
                ? (averageExitPrice - activeEntryPrice) / tickSize
                : (activeEntryPrice - averageExitPrice) / tickSize;
            int resultQuantity = Math.Max(1, activeExitQuantity);
            double resultDollars = resultTicks * FgblTickValueDollars * resultQuantity;
            int barsHeld = Math.Max(0, CurrentBar - activeEntryBar);

            dailyPnl += resultDollars;
            if (resultDollars < 0.0)
            {
                consecutiveLosses++;
                if (consecutiveLosses >= CooldownAfterLosses)
                    cooldownUntil = time.AddMinutes(CooldownMinutes);
                if (consecutiveLosses >= MaxConsecutiveLosses)
                    maxConsecutiveLossStopHit = true;
            }
            else if (resultDollars > 0.0)
            {
                consecutiveLosses = 0;
                cooldownUntil = DateTime.MinValue;
            }

            LogTrade(time, averageExitPrice, resultTicks, resultDollars, exitReason, barsHeld, resultQuantity);
            UpdateAttribution(resultDollars);
            ResetActiveTrade();
        }

        private void UpdateOpenTradeExcursions()
        {
            if (!activeTrade)
                return;

            activeHighSinceEntry = Math.Max(activeHighSinceEntry, Highs[BipFgbl][0]);
            activeLowSinceEntry = Math.Min(activeLowSinceEntry, Lows[BipFgbl][0]);
            double tickSize = EffectiveTickSize();

            if (activeDirection > 0)
            {
                activeMfeTicks = Math.Max(activeMfeTicks, (activeHighSinceEntry - activeEntryPrice) / tickSize);
                activeMaeTicks = Math.Min(activeMaeTicks, (activeLowSinceEntry - activeEntryPrice) / tickSize);
            }
            else
            {
                activeMfeTicks = Math.Max(activeMfeTicks, (activeEntryPrice - activeLowSinceEntry) / tickSize);
                activeMaeTicks = Math.Min(activeMaeTicks, (activeEntryPrice - activeHighSinceEntry) / tickSize);
            }
        }

        private void ResetActiveTrade()
        {
            activeTrade = false;
            exitSubmitted = false;
            pendingExitReason = null;
            activeEntrySignal = null;
            activeState = FGBSFGBX30SMechanicalLatentState.NoTrade;
            activeDirection = 0;
            activeRequestedQuantity = 0;
            activeQuantity = 0;
            activeEntryValue = 0.0;
            activeEntryFillCount = 0;
            activeExitQuantity = 0;
            activeExitValue = 0.0;
            activeExitFillCount = 0;
            activeEntryBar = 0;
            activeEntryTime = DateTime.MinValue;
            activeEntryPrice = 0.0;
            activeEntryResidualTicks = 0.0;
            activeTargetTicks = 0;
            activeStopTicks = 0;
            activeTimeStopSeconds = 0;
            activeHighSinceEntry = 0.0;
            activeLowSinceEntry = 0.0;
            activeMfeTicks = 0.0;
            activeMaeTicks = 0.0;
        }

        #endregion

        #region Logging

        private void InitializeLogging()
        {
            if (!EnableCsvLogging || loggingFailed)
                return;

            try
            {
                string instrumentName = Instrument == null ? "UnknownInstrument" : Instrument.FullName;
                string tag = string.IsNullOrWhiteSpace(OutputRunTag) ? Guid.NewGuid().ToString("N").Substring(0, 8) : OutputRunTag;
                string folderName = SafeFileName(Name + "_" + instrumentName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Invariant) + "_" + tag);
                runFolder = Path.Combine(OutputRootFolder, folderName);
                Directory.CreateDirectory(runFolder);

                signalsWriter = NewWriter(Path.Combine(runFolder, "signals.csv"));
                statesWriter = NewWriter(Path.Combine(runFolder, "states.csv"));
                tradesWriter = NewWriter(Path.Combine(runFolder, "trades.csv"));
                attributionWriter = NewWriter(Path.Combine(runFolder, "attribution_summary.csv"));

                signalsWriter.WriteLine("timestamp,trade_mode,state,direction,fgbl_price,fgbs_price,fgbx_price,r_fgbl,r_fgbs,r_fgbx,fair_r_fgbl,residual_r,residual_ticks,residual_z,y_hat,fair_move_z,alignment_score,confirmation_score,pullback_pct,continuation_score,fade_score,selected_state,reason,trading_enabled,manual_news_block,manual_news_block_active,position_market_position,position_quantity,active_trade,entry_order_state");
                statesWriter.WriteLine("timestamp,model_state,selected_state,best_continuation_state,best_fade_state,long_continuation_score,short_continuation_score,long_fade_score,short_fade_score,best_continuation_score,best_fade_score,daily_pnl,trades_today,consecutive_losses,cooldown_until,reason");
                tradesWriter.WriteLine("entry_time,exit_time,state_type,direction,requested_quantity,filled_quantity,entry_fill_count,exit_fill_count,entry_price,exit_price,target_ticks,stop_ticks,time_stop_seconds,result_ticks,result_dollars,mfe_ticks,mae_ticks,exit_reason,bars_held,session_tag");

                WriteConfigUsed();
            }
            catch (Exception ex)
            {
                loggingFailed = true;
                Print("FGBSFGBX30SMechanicalLatentStateStrategy logging disabled: " + ex.Message);
                CloseLogging();
            }
        }

        private StreamWriter NewWriter(string path)
        {
            StreamWriter writer = new StreamWriter(path, false, Encoding.UTF8);
            writer.AutoFlush = true;
            return writer;
        }

        private void LogSignal(LatentSnapshot snapshot, TradeCandidate candidate, FGBSFGBX30SMechanicalLatentState selectedState, string reason)
        {
            if (signalsWriter == null)
                return;

            double continuationScore = candidate == null ? 0.0 : snapshot.BestContinuationScore;
            double fadeScore = candidate == null ? 0.0 : snapshot.BestFadeScore;
            double pullbackPct = candidate == null ? 0.0 : candidate.PullbackPct;
            string direction = candidate == null || candidate.Direction == 0 ? "None" : candidate.Direction > 0 ? "Long" : "Short";
            FGBSFGBX30SMechanicalLatentState modelState = candidate == null ? FGBSFGBX30SMechanicalLatentState.NoTrade : candidate.State;

            signalsWriter.WriteLine(Csv(
                FormatTime(snapshot.Timestamp),
                TradeMode,
                modelState,
                direction,
                snapshot.FgblPrice,
                snapshot.FgbsPrice,
                snapshot.FgbxPrice,
                snapshot.RFgbl,
                snapshot.RFgbs,
                snapshot.RFgbx,
                snapshot.FairReturn,
                snapshot.ResidualReturn,
                snapshot.ResidualTicks,
                snapshot.ResidualZ,
                snapshot.YHat,
                snapshot.FairMoveZ,
                snapshot.AlignmentScore,
                snapshot.ConfirmationScore,
                pullbackPct,
                continuationScore,
                fadeScore,
                selectedState,
                reason,
                TradingEnabled,
                ManualNewsBlock,
                IsManualNewsBlockActive(),
                Position.MarketPosition,
                Position.Quantity,
                activeTrade,
                entryOrder == null ? string.Empty : entryOrder.OrderState.ToString()));
        }

        private void LogState(LatentSnapshot snapshot, TradeCandidate candidate, FGBSFGBX30SMechanicalLatentState selectedState, string reason)
        {
            if (statesWriter == null)
                return;

            FGBSFGBX30SMechanicalLatentState modelState = candidate == null ? FGBSFGBX30SMechanicalLatentState.NoTrade : candidate.State;
            statesWriter.WriteLine(Csv(
                FormatTime(snapshot.Timestamp),
                modelState,
                selectedState,
                snapshot.BestContinuationState,
                snapshot.BestFadeState,
                snapshot.LongContinuationScore,
                snapshot.ShortContinuationScore,
                snapshot.LongFadeScore,
                snapshot.ShortFadeScore,
                snapshot.BestContinuationScore,
                snapshot.BestFadeScore,
                dailyPnl,
                tradesToday,
                consecutiveLosses,
                cooldownUntil == DateTime.MinValue ? string.Empty : FormatTime(cooldownUntil),
                reason));
        }

        private void LogTrade(DateTime exitTime, double exitPrice, double resultTicks, double resultDollars, string exitReason, int barsHeld, int quantity)
        {
            if (tradesWriter == null)
                return;

            tradesWriter.WriteLine(Csv(
                FormatTime(activeEntryTime),
                FormatTime(exitTime),
                StateType(activeState),
                activeDirection > 0 ? "Long" : "Short",
                activeRequestedQuantity,
                quantity,
                activeEntryFillCount,
                activeExitFillCount,
                activeEntryPrice,
                exitPrice,
                activeTargetTicks,
                activeStopTicks,
                activeTimeStopSeconds,
                resultTicks,
                resultDollars,
                activeMfeTicks,
                activeMaeTicks,
                exitReason,
                barsHeld,
                SessionTag(activeEntryTime)));
        }

        private void WriteConfigUsed()
        {
            if (string.IsNullOrEmpty(runFolder))
                return;

            string path = Path.Combine(runFolder, "config_used_" + DateTime.Now.ToString("yyyy-MM-dd", Invariant) + ".txt");
            using (StreamWriter writer = new StreamWriter(path, false, Encoding.UTF8))
            {
                writer.WriteLine("Strategy=" + Name);
                writer.WriteLine("SizingCodeVersion=" + SizingCodeVersion);
                writer.WriteLine("PrimaryInstrument=" + (Instrument == null ? string.Empty : Instrument.FullName));
                writer.WriteLine("FgbsReferenceInstrument=" + FgbsReferenceInstrumentName);
                writer.WriteLine("FgbxReferenceInstrument=" + FgbxReferenceInstrumentName);
                WriteConfigLine(writer, "TradeMode", TradeMode);
                WriteConfigLine(writer, "EntryOrderType", EntryOrderType);
                WriteConfigLine(writer, "UseNativeBracketOrders", UseNativeBracketOrders);
                WriteConfigLine(writer, "TradingEnabled", TradingEnabled);
                WriteConfigLine(writer, "ManualNewsBlock", ManualNewsBlock);
                WriteConfigLine(writer, "ApplyManualNewsBlockHistorically", ApplyManualNewsBlockHistorically);
                WriteConfigLine(writer, "SignalBarsSeconds", SignalBarsSeconds);
                WriteConfigLine(writer, "ConfirmHorizonSeconds", ConfirmHorizonSeconds);
                WriteConfigLine(writer, "TrendHorizonSeconds", TrendHorizonSeconds);
                WriteConfigLine(writer, "ZLookbackBars", ZLookbackBars);
                WriteConfigLine(writer, "BetaFGBS", BetaFGBS);
                WriteConfigLine(writer, "BetaFGBX", BetaFGBX);
                WriteConfigLine(writer, "FairMoveZThreshold", FairMoveZThreshold);
                WriteConfigLine(writer, "AlignmentScoreThreshold", AlignmentScoreThreshold);
                WriteConfigLine(writer, "PullbackMinPct", PullbackMinPct);
                WriteConfigLine(writer, "PullbackMaxPct", PullbackMaxPct);
                WriteConfigLine(writer, "MinImpulseTicks", MinImpulseTicks);
                WriteConfigLine(writer, "MaxResidualAgainstContinuationTicks", MaxResidualAgainstContinuationTicks);
                WriteConfigLine(writer, "ContinuationTargetTicks", ContinuationTargetTicks);
                WriteConfigLine(writer, "ContinuationStopTicks", ContinuationStopTicks);
                WriteConfigLine(writer, "ContinuationTimeStopSeconds", ContinuationTimeStopSeconds);
                WriteConfigLine(writer, "ResidualFadeTicks", ResidualFadeTicks);
                WriteConfigLine(writer, "ResidualZThreshold", ResidualZThreshold);
                WriteConfigLine(writer, "MaxConfirmationScore", MaxConfirmationScore);
                WriteConfigLine(writer, "FadeTargetFraction", FadeTargetFraction);
                WriteConfigLine(writer, "FadeStopFraction", FadeStopFraction);
                WriteConfigLine(writer, "ContinuationScoreThreshold", ContinuationScoreThreshold);
                WriteConfigLine(writer, "FadeScoreThreshold", FadeScoreThreshold);
                WriteConfigLine(writer, "DominanceMargin", DominanceMargin);
                WriteConfigLine(writer, "Contracts", Contracts);
                WriteConfigLine(writer, "EffectiveEntryQuantity", GetEntryQuantity());
                WriteConfigLine(writer, "MaxPositionContracts", MaxPositionContracts);
                WriteConfigLine(writer, "FillAccounting", "PartialFillsAggregatedByVWAP");
                WriteConfigLine(writer, "MaxTradesPerDay", MaxTradesPerDay);
                WriteConfigLine(writer, "MaxConsecutiveLosses", MaxConsecutiveLosses);
                WriteConfigLine(writer, "CooldownAfterLosses", CooldownAfterLosses);
                WriteConfigLine(writer, "CooldownMinutes", CooldownMinutes);
                WriteConfigLine(writer, "DailyLossSoftStopDollars", DailyLossSoftStopDollars);
                WriteConfigLine(writer, "DailyProfitLockDollars", DailyProfitLockDollars);
                WriteConfigLine(writer, "NoOvernight", NoOvernight);
                WriteConfigLine(writer, "TradingSessionStart", TradingSessionStart);
                WriteConfigLine(writer, "TradingSessionEnd", TradingSessionEnd);
                WriteConfigLine(writer, "SessionCloseTime", SessionCloseTime);
                WriteConfigLine(writer, "OutputRootFolder", OutputRootFolder);
            }
        }

        private void WriteAttributionSummary()
        {
            if (attributionWriter == null)
                return;

            attributionWriter.WriteLine("bucket,trades,result_dollars");
            attributionWriter.WriteLine(Csv("continuation", continuationTrades, continuationDollars));
            attributionWriter.WriteLine(Csv("fade", fadeTrades, fadeDollars));
            attributionWriter.WriteLine(Csv("long_continuation", longContinuationTrades, longContinuationDollars));
            attributionWriter.WriteLine(Csv("short_continuation", shortContinuationTrades, shortContinuationDollars));
            attributionWriter.WriteLine(Csv("long_fade", longFadeTrades, longFadeDollars));
            attributionWriter.WriteLine(Csv("short_fade", shortFadeTrades, shortFadeDollars));
        }

        private void CloseLogging()
        {
            CloseWriter(ref signalsWriter);
            CloseWriter(ref statesWriter);
            CloseWriter(ref tradesWriter);
            CloseWriter(ref attributionWriter);
        }

        private void CloseWriter(ref StreamWriter writer)
        {
            if (writer == null)
                return;

            writer.Flush();
            writer.Dispose();
            writer = null;
        }

        #endregion

        #region Helpers

        private void ResetModelState()
        {
            fairMoveStats = new RollingWindowStats(ZLookbackBars);
            residualStats = new RollingWindowStats(ZLookbackBars);
            fgblReturnStats = new RollingWindowStats(ZLookbackBars);
            fgbsReturnStats = new RollingWindowStats(ZLookbackBars);
            fgbxReturnStats = new RollingWindowStats(ZLookbackBars);
            residualSlopeBuffer = new Queue<double>();

            ClearPendingEntry();
            ResetActiveTrade();
            currentSessionDate = DateTime.MinValue;
            cooldownUntil = DateTime.MinValue;
            printedPrimaryWarning = false;
            printedPrimaryInstrumentWarning = false;
            printedReferenceDataWarning = false;
            printedHistoricalNewsBlockWarning = false;
            loggingFailed = false;
        }

        private void ResetDailyIfNeeded()
        {
            if (currentSessionDate == Time[0].Date)
                return;

            currentSessionDate = Time[0].Date;
            tradesToday = 0;
            consecutiveLosses = 0;
            maxConsecutiveLossStopHit = false;
            dailyPnl = 0.0;
            cooldownUntil = DateTime.MinValue;
            if (residualSlopeBuffer != null)
                residualSlopeBuffer.Clear();
        }

        private bool IsManualNewsBlockActive()
        {
            return ManualNewsBlock && (ApplyManualNewsBlockHistorically || State != State.Historical);
        }

        private void WarnIfHistoricalNewsBlockIgnored()
        {
            if (printedHistoricalNewsBlockWarning || !ManualNewsBlock || ApplyManualNewsBlockHistorically || State != State.Historical)
                return;

            printedHistoricalNewsBlockWarning = true;
            Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: ManualNewsBlock is true but is ignored during historical Strategy Analyzer runs. It will block realtime entries only. Set ManualNewsBlock=false for clean backtest logs.");
        }
        private void WarnIfPrimarySetupLooksWrong()
        {
            if (!printedPrimaryWarning
                && (BarsPeriod.BarsPeriodType != BarsPeriodType.Second || BarsPeriod.Value != SignalBarsSeconds))
            {
                printedPrimaryWarning = true;
                Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: primary series should normally be FGBL "
                    + SignalBarsSeconds + "-second bars for Mode A. Current primary is "
                    + BarsPeriod.BarsPeriodType + " " + BarsPeriod.Value + ".");
            }

            if (!printedPrimaryInstrumentWarning && EnforceFgblPrimary && !IsPrimaryFgbl())
            {
                printedPrimaryInstrumentWarning = true;
                Print("FGBSFGBX30SMechanicalLatentStateStrategy warning: primary instrument is not FGBL. New entries are blocked.");
            }
        }

        private int HorizonBars(int seconds)
        {
            return Math.Max(1, (int)Math.Ceiling((double)Math.Max(1, seconds) / Math.Max(1, SignalBarsSeconds)));
        }

        private double LogReturn(int bip, int barsBack)
        {
            double current = Closes[bip][0];
            double prior = Closes[bip][barsBack];
            if (current <= 0.0 || prior <= 0.0)
                return 0.0;

            return Math.Log(current / prior);
        }

        private void UpdateResidualSlope(LatentSnapshot snapshot, double residualTicks)
        {
            if (residualSlopeBuffer == null)
                residualSlopeBuffer = new Queue<double>();

            residualSlopeBuffer.Enqueue(residualTicks);
            while (residualSlopeBuffer.Count > ResidualSlopeWindow)
                residualSlopeBuffer.Dequeue();

            if (residualSlopeBuffer.Count >= ResidualSlopeWindow)
            {
                snapshot.ResidualDeltaTicks = residualTicks - PeekQueue(residualSlopeBuffer);
                snapshot.HasPreviousResidual = true;
            }
            else
            {
                snapshot.ResidualDeltaTicks = 0.0;
                snapshot.HasPreviousResidual = false;
            }
        }

        private double PeekQueue(Queue<double> queue)
        {
            foreach (double value in queue)
                return value;
            return 0.0;
        }
        private bool TryGetPullbackInfo(bool isLong, out PullbackInfo info)
        {
            info = new PullbackInfo();
            int lookback = Math.Max(2, ImpulseLookbackBars);
            if (CurrentBars[BipFgbl] < lookback)
                return false;

            double high = Highs[BipFgbl][0];
            double low = Lows[BipFgbl][0];
            for (int i = 1; i < lookback; i++)
            {
                high = Math.Max(high, Highs[BipFgbl][i]);
                low = Math.Min(low, Lows[BipFgbl][i]);
            }

            double tickSize = EffectiveTickSize();
            double impulseTicks = Math.Max(0.0, (high - low) / tickSize);
            double pullbackTicks = isLong
                ? (high - Closes[BipFgbl][0]) / tickSize
                : (Closes[BipFgbl][0] - low) / tickSize;
            double pullbackPct = impulseTicks <= Epsilon ? 0.0 : pullbackTicks / impulseTicks;
            bool valid = impulseTicks >= MinImpulseTicks
                && pullbackPct >= PullbackMinPct
                && pullbackPct <= PullbackMaxPct;
            double mid = (PullbackMinPct + PullbackMaxPct) / 2.0;
            double halfWidth = Math.Max((PullbackMaxPct - PullbackMinPct) / 2.0, Epsilon);
            double quality = valid ? Clamp(1.0 - Math.Abs(pullbackPct - mid) / halfWidth, 0.0, 1.0) : 0.0;

            info.ImpulseHigh = high;
            info.ImpulseLow = low;
            info.ImpulseTicks = impulseTicks;
            info.PullbackTicks = pullbackTicks;
            info.PullbackPct = pullbackPct;
            info.Quality = quality;
            info.IsValid = valid;
            return true;
        }

        private double BuildContinuationLimitPrice(LatentSnapshot snapshot, PullbackInfo pullback, bool isLong)
        {
            double tickSize = EffectiveTickSize();
            double desiredPullbackPct = (PullbackMinPct + PullbackMaxPct) / 2.0;
            double desiredPrice;
            double yHatOffset = ContinuationEntryOffsetTicks * tickSize;

            if (isLong)
            {
                desiredPrice = pullback.ImpulseHigh - desiredPullbackPct * pullback.ImpulseTicks * tickSize;
                double floor = snapshot.YHat + yHatOffset;
                return RoundToTick(Math.Min(snapshot.FgblPrice, Math.Max(desiredPrice, floor)));
            }

            desiredPrice = pullback.ImpulseLow + desiredPullbackPct * pullback.ImpulseTicks * tickSize;
            double ceiling = snapshot.YHat - yHatOffset;
            return RoundToTick(Math.Max(snapshot.FgblPrice, Math.Min(desiredPrice, ceiling)));
        }

        private double BuildFadeLimitPrice(LatentSnapshot snapshot, bool isLong)
        {
            double offset = FadeEntryOffsetTicks * EffectiveTickSize();
            return RoundToTick(isLong ? snapshot.FgblPrice - offset : snapshot.FgblPrice + offset);
        }

        private double AlignmentScore(int fairDirection, double rFgbl, double rFgbs, double rFgbx)
        {
            if (fairDirection == 0)
                return 0.0;

            int count = 0;
            if (Math.Sign(rFgbl) == fairDirection)
                count++;
            if (Math.Sign(rFgbs) == fairDirection)
                count++;
            if (Math.Sign(rFgbx) == fairDirection)
                count++;

            return count / 3.0;
        }

        private TradeCandidate BestValid(TradeCandidate first, TradeCandidate second)
        {
            bool firstValid = first != null && first.IsValid;
            bool secondValid = second != null && second.IsValid;

            if (firstValid && secondValid)
                return first.Score >= second.Score ? first : second;
            if (firstValid)
                return first;
            if (secondValid)
                return second;

            double bestScore = Math.Max(first == null ? 0.0 : first.Score, second == null ? 0.0 : second.Score);
            TradeCandidate noTrade = TradeCandidate.NoTrade("NoValidCandidate");
            noTrade.Score = bestScore;
            return noTrade;
        }

        private bool IsEntryTimeAllowed(int t)
        {
            if (TradingSessionStart == TradingSessionEnd)
                return true;

            return IsTimeInWindow(t, TradingSessionStart, TradingSessionEnd);
        }

        private bool IsTimeInWindow(int t, int start, int end)
        {
            if (start == end)
                return false;
            if (start < end)
                return t >= start && t < end;
            return t >= start || t < end;
        }

        private bool IsExitBeforeCloseTime(int t)
        {
            int exitTime = AddMinutesToTime(SessionCloseTime, -ExitBeforeSessionCloseMinutes);
            return t >= exitTime || t >= SessionCloseTime;
        }

        private int AddMinutesToTime(int hhmmss, int minutesToAdd)
        {
            int hours = hhmmss / 10000;
            int minutes = (hhmmss / 100) % 100;
            int seconds = hhmmss % 100;
            DateTime value = Time[0].Date
                .AddHours(hours)
                .AddMinutes(minutes)
                .AddSeconds(seconds)
                .AddMinutes(minutesToAdd);
            return ToTime(value);
        }

        private bool IsPrimaryFgbl()
        {
            if (!EnforceFgblPrimary || Instrument == null || Instrument.MasterInstrument == null)
                return true;

            return string.Equals(Instrument.MasterInstrument.Name, RequiredPrimaryMasterInstrument, StringComparison.OrdinalIgnoreCase);
        }

        private double EffectiveTickSize()
        {
            return TickSize > 0.0 ? TickSize : DefaultFgblTickSize;
        }

        private double RoundToTick(double price)
        {
            if (Instrument != null && Instrument.MasterInstrument != null)
                return Instrument.MasterInstrument.RoundToTickSize(price);

            double tickSize = EffectiveTickSize();
            return Math.Round(price / tickSize) * tickSize;
        }

        private string BuildSignalName(TradeCandidate candidate)
        {
            string stem = candidate.State == FGBSFGBX30SMechanicalLatentState.LongContinuation ? "CONT_L"
                : candidate.State == FGBSFGBX30SMechanicalLatentState.ShortContinuation ? "CONT_S"
                : candidate.State == FGBSFGBX30SMechanicalLatentState.LongFade ? "FADE_L"
                : candidate.State == FGBSFGBX30SMechanicalLatentState.ShortFade ? "FADE_S"
                : "NONE";
            return "FGBSFGBX30SMLS_" + stem + "_" + CurrentBar;
        }

        private string ResolveExitReason(Order order)
        {
            if (!string.IsNullOrEmpty(pendingExitReason))
                return pendingExitReason;

            string name = order == null || order.Name == null ? string.Empty : order.Name;
            if (name.IndexOf("profit", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("target", StringComparison.OrdinalIgnoreCase) >= 0)
                return "ProfitTarget";
            if (name.IndexOf("stop", StringComparison.OrdinalIgnoreCase) >= 0)
                return "StopLoss";

            return string.IsNullOrEmpty(name) ? "Exit" : name;
        }

        private void UpdateAttribution(double resultDollars)
        {
            if (activeState == FGBSFGBX30SMechanicalLatentState.LongContinuation || activeState == FGBSFGBX30SMechanicalLatentState.ShortContinuation)
            {
                continuationTrades++;
                continuationDollars += resultDollars;

                if (activeState == FGBSFGBX30SMechanicalLatentState.LongContinuation)
                {
                    longContinuationTrades++;
                    longContinuationDollars += resultDollars;
                }
                else
                {
                    shortContinuationTrades++;
                    shortContinuationDollars += resultDollars;
                }
            }
            else if (activeState == FGBSFGBX30SMechanicalLatentState.LongFade || activeState == FGBSFGBX30SMechanicalLatentState.ShortFade)
            {
                fadeTrades++;
                fadeDollars += resultDollars;

                if (activeState == FGBSFGBX30SMechanicalLatentState.LongFade)
                {
                    longFadeTrades++;
                    longFadeDollars += resultDollars;
                }
                else
                {
                    shortFadeTrades++;
                    shortFadeDollars += resultDollars;
                }
            }
        }

        private string StateType(FGBSFGBX30SMechanicalLatentState state)
        {
            if (state == FGBSFGBX30SMechanicalLatentState.LongContinuation || state == FGBSFGBX30SMechanicalLatentState.ShortContinuation)
                return "Continuation";
            if (state == FGBSFGBX30SMechanicalLatentState.LongFade || state == FGBSFGBX30SMechanicalLatentState.ShortFade)
                return "Fade";
            return "None";
        }

        private string SessionTag(DateTime time)
        {
            int t = ToTime(time);
            if (TradingSessionStart == TradingSessionEnd)
                return "AllHours";
            if (IsTimeInWindow(t, TradingSessionStart, TradingSessionEnd))
                return "TradingWindow";
            return "OutsideWindow";
        }

        private string CombineReasons(string first, string second)
        {
            if (string.IsNullOrEmpty(first))
                return second ?? string.Empty;
            if (string.IsNullOrEmpty(second))
                return first;
            return first + "|" + second;
        }

        private double Clamp(double value, double min, double max)
        {
            if (value < min)
                return min;
            if (value > max)
                return max;
            return value;
        }

        private string FormatTime(DateTime value)
        {
            return value.ToString("yyyy-MM-dd HH:mm:ss.fff", Invariant);
        }

        private void WriteConfigLine(StreamWriter writer, string name, object value)
        {
            writer.WriteLine(name + "=" + Convert.ToString(value, Invariant));
        }

        private string Csv(params object[] values)
        {
            string[] fields = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
                fields[i] = CsvField(values[i]);
            return string.Join(",", fields);
        }

        private string CsvField(object value)
        {
            if (value == null)
                return string.Empty;

            string text;
            if (value is DateTime)
                text = FormatTime((DateTime)value);
            else if (value is double)
                text = ((double)value).ToString("0.##########", Invariant);
            else if (value is float)
                text = ((float)value).ToString("0.##########", Invariant);
            else if (value is decimal)
                text = ((decimal)value).ToString(Invariant);
            else if (value is IFormattable)
                text = ((IFormattable)value).ToString(null, Invariant);
            else
                text = value.ToString();

            if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
                return text;

            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private string SafeFileName(string value)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                value = value.Replace(c, '_');
            return value.Replace(' ', '_');
        }

        #endregion

        #region Nested Types

        private class RollingWindowStats
        {
            private readonly int capacity;
            private readonly Queue<double> values;

            public RollingWindowStats(int capacity)
            {
                this.capacity = Math.Max(2, capacity);
                values = new Queue<double>(this.capacity);
            }

            public int Count
            {
                get { return values.Count; }
            }

            public void Add(double value)
            {
                values.Enqueue(value);
                while (values.Count > capacity)
                    values.Dequeue();
            }

            public bool TryZScore(double value, double minStd, out double zScore)
            {
                zScore = 0.0;
                if (values.Count < 2)
                    return false;

                double mean = 0.0;
                foreach (double v in values)
                    mean += v;
                mean /= values.Count;

                double sumSquares = 0.0;
                foreach (double v in values)
                {
                    double delta = v - mean;
                    sumSquares += delta * delta;
                }

                double std = Math.Sqrt(sumSquares / Math.Max(values.Count - 1, 1));
                if (std < minStd)
                    return false;

                zScore = (value - mean) / std;
                return true;
            }
        }

        private struct PullbackInfo        {
            public double ImpulseHigh;
            public double ImpulseLow;
            public double ImpulseTicks;
            public double PullbackTicks;
            public double PullbackPct;
            public double Quality;
            public bool IsValid;
        }

        private class LatentSnapshot
        {
            public DateTime Timestamp;
            public double FgblPrice;
            public double FgbsPrice;
            public double FgbxPrice;
            public double RFgbl;
            public double RFgbs;
            public double RFgbx;
            public double FairReturn;
            public double TrendFairReturn;
            public double ResidualReturn;
            public double ResidualTicks;
            public double ResidualZ;
            public double YHat;
            public double FairMoveZ;
            public double FgblReturnZ;
            public double FgbsReturnZ;
            public double FgbxReturnZ;
            public double FairMoveTicks;
            public double TrendFairMoveTicks;
            public double FgblMoveTicks;
            public double AlignmentScore;
            public double ConfirmationScore;
            public double ResidualDeltaTicks;
            public bool HasPreviousResidual;
            public bool HasLongPullback;
            public bool HasShortPullback;
            public double LongPullbackPct;
            public double ShortPullbackPct;
            public double LongPullbackQuality;
            public double ShortPullbackQuality;
            public double ImpulseHigh;
            public double ImpulseLow;
            public double ImpulseTicks;
            public double LongContinuationScore;
            public double ShortContinuationScore;
            public double LongFadeScore;
            public double ShortFadeScore;
            public double BestContinuationScore;
            public double BestFadeScore;
            public FGBSFGBX30SMechanicalLatentState BestContinuationState;
            public FGBSFGBX30SMechanicalLatentState BestFadeState;
        }

        private class TradeCandidate
        {
            public bool IsValid;
            public FGBSFGBX30SMechanicalLatentState State;
            public int Direction;
            public double LimitPrice;
            public int TargetTicks;
            public int StopTicks;
            public int TimeStopSeconds;
            public double Score;
            public double ContinuationScore;
            public double FadeScore;
            public double PullbackPct;
            public double EntryResidualTicks;
            public string Reason;

            public static TradeCandidate NoTrade(string reason)
            {
                return new TradeCandidate
                {
                    IsValid = false,
                    State = FGBSFGBX30SMechanicalLatentState.NoTrade,
                    Direction = 0,
                    LimitPrice = 0.0,
                    TargetTicks = 0,
                    StopTicks = 0,
                    TimeStopSeconds = 0,
                    Score = 0.0,
                    ContinuationScore = 0.0,
                    FadeScore = 0.0,
                    PullbackPct = 0.0,
                    EntryResidualTicks = 0.0,
                    Reason = reason
                };
            }

            public TradeCandidate WithReason(string reason)
            {
                TradeCandidate clone = Clone();
                clone.Reason = string.IsNullOrEmpty(clone.Reason) ? reason : clone.Reason + "|" + reason;
                return clone;
            }

            public TradeCandidate Clone()
            {
                return (TradeCandidate)MemberwiseClone();
            }
        }

        #endregion
    }
}
