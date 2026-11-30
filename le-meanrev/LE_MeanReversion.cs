#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.Gui;
using NinjaTrader.NinjaScript.DrawingTools;
using System.Windows.Media;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    #region Enums
    public enum MRTradeState { IDLE, ZONE_1_LIVE, ZONE_2_LIVE, ZONE_3_LIVE, COOLDOWN, BLOCKED }
    public enum MRInstrument { LE, SixE, SixS }
    public enum MeanTPType { RollingMean, TrueMean }
    #endregion

    #region Instrument Parameters
    public class MRParams
    {
        public double EmaFastWeight, EmaSlowWeight;
        public double SlopeThreshold, SqueezeThreshold;
        public int TimeStopBars;
        public int SessionEndMinCT;
        public double Z3ExitSigma, Z2ExitSigma, Z1ExitLongSigma, Z1ExitShortSigma;
        public double PointValue, TickSize;

        // ─── FIX 3: SessionEndMinCT adjusted for bar-open vs bar-close offset ───
        public static MRParams ForLE() { return new MRParams {
            EmaFastWeight=0.6, EmaSlowWeight=0.4, SlopeThreshold=0.15, SqueezeThreshold=0.85,
            TimeStopBars=8, SessionEndMinCT=12*60+35,
            Z3ExitSigma=2.0, Z2ExitSigma=1.5, Z1ExitLongSigma=0.3, Z1ExitShortSigma=0.0,
            PointValue=400.0, TickSize=0.025
        };}
        public static MRParams ForSixE() { return new MRParams {
            EmaFastWeight=0.5, EmaSlowWeight=0.5, SlopeThreshold=0.10, SqueezeThreshold=0.85,
            TimeStopBars=6, SessionEndMinCT=10*60+45,
            Z3ExitSigma=2.0, Z2ExitSigma=1.5, Z1ExitLongSigma=0.0, Z1ExitShortSigma=0.0,
            PointValue=125000.0, TickSize=0.00005
        };}
        public static MRParams ForSixS() { return new MRParams {
            EmaFastWeight=0.5, EmaSlowWeight=0.5, SlopeThreshold=0.10, SqueezeThreshold=0.85,
            TimeStopBars=6, SessionEndMinCT=10*60+45,
            Z3ExitSigma=1.8, Z2ExitSigma=1.2, Z1ExitLongSigma=0.0, Z1ExitShortSigma=0.0,
            PointValue=125000.0, TickSize=0.0001
        };}
    }
    #endregion

    #region Ring Buffer
    public class MRRingBuffer
    {
        private readonly double[] _d;
        private int _h, _c;
        public int Cap { get; private set; }
        public int Count { get { return _c; } }
        public bool Full { get { return _c >= Cap; } }

        public MRRingBuffer(int cap) { Cap = cap; _d = new double[cap]; }

        public void Push(double v) { _d[_h] = v; _h = (_h+1)%Cap; if (_c < Cap) _c++; }

        public double this[int i] { get { return _d[(_h - _c + i + Cap) % Cap]; } }
        public double Newest { get { return this[_c-1]; } }
        public double Oldest { get { return this[0]; } }

        public double Mean()
        {
            if (_c == 0) return 0;
            double s = 0; for (int i = 0; i < _c; i++) s += this[i];
            return s / _c;
        }

        public double StdDev()
        {
            if (_c < 2) return 0;
            double m = Mean(), ss = 0;
            for (int i = 0; i < _c; i++) { double x = this[i]-m; ss += x*x; }
            return Math.Sqrt(ss / (_c-1));
        }

        public double HurstExponent()
        {
            if (_c < 10) return 0.5;
            double m = Mean();
            double[] cum = new double[_c];
            cum[0] = this[0] - m;
            for (int i = 1; i < _c; i++) cum[i] = cum[i-1] + (this[i] - m);
            double mx = cum[0], mn = cum[0];
            for (int i = 1; i < _c; i++) { if (cum[i]>mx) mx=cum[i]; if (cum[i]<mn) mn=cum[i]; }
            double S = StdDev();
            if (S < 1e-12) return 0.5;
            double RS = (mx-mn)/S;
            return RS < 1e-12 ? 0.5 : Math.Log(RS)/Math.Log(_c);
        }

        public void Clear() { _h=0; _c=0; }
    }
    #endregion

    #region Deviation Score
    public struct DeviationScore
    {
        public double ZScore;
        public int Zone;
        public double BandDistance;
        public bool MeanStable;
        public double VolRatio;
        public bool IsSqueeze;
        public int Direction;
        public bool IsValid;
    }
    #endregion

    #region KNN Sample & Model
    public struct KNNSample
    {
        public double[] Features;
        public double Label;
        public double BarsToRevert;
        public double MaxAdverse;
        public int Zone;
    }

    public struct PendingKNNEvent
    {
        public int BarIndex;
        public double[] Features;
        public double EntryPrice;
        public double MeanPrice;
        public int Zone;
        public int Direction;
    }

    public class KNNModel
    {
        private List<KNNSample> _samples = new List<KNNSample>();
        private int _k;
        private int _featureDim;
        private double[] _fMean, _fStd;
        private bool _normalized;
        public int SampleCount { get { return _samples.Count; } }

        public KNNModel(int k, int featureDim)
        {
            _k = k; _featureDim = featureDim;
            _fMean = new double[featureDim];
            _fStd = new double[featureDim];
            for (int i = 0; i < featureDim; i++) _fStd[i] = 1.0;
        }

        public void AddSample(double[] features, double label, double barsToRevert, double maxAdverse, int zone)
        {
            if (features.Length != _featureDim) return;
            _samples.Add(new KNNSample {
                Features = (double[])features.Clone(), Label = label,
                BarsToRevert = barsToRevert, MaxAdverse = maxAdverse, Zone = zone
            });
            _normalized = false;
        }

        private void UpdateNormalization()
        {
            if (_normalized || _samples.Count < 5) return;
            int n = _samples.Count;
            for (int f = 0; f < _featureDim; f++)
            {
                double sum = 0;
                for (int i = 0; i < n; i++) sum += _samples[i].Features[f];
                _fMean[f] = sum / n;
                double ss = 0;
                for (int i = 0; i < n; i++) { double d = _samples[i].Features[f]-_fMean[f]; ss += d*d; }
                _fStd[f] = Math.Sqrt(ss/n);
                if (_fStd[f] < 1e-10) _fStd[f] = 1.0;
            }
            _normalized = true;
        }

        private double Distance(double[] a, double[] b)
        {
            double s = 0;
            for (int i = 0; i < _featureDim; i++)
            {
                double na = (a[i]-_fMean[i])/_fStd[i];
                double nb = (b[i]-_fMean[i])/_fStd[i];
                double d = na - nb; s += d*d;
            }
            return s;
        }

        public double QueryConfidence(double[] features, int forZone)
        {
            if (_samples.Count < _k) return 0.5;
            UpdateNormalization();
            var dists = new List<KeyValuePair<double, int>>();
            for (int i = 0; i < _samples.Count; i++)
                dists.Add(new KeyValuePair<double, int>(Distance(features, _samples[i].Features), i));
            dists.Sort((a,b) => a.Key.CompareTo(b.Key));
            int kActual = Math.Min(_k, dists.Count);
            double reverted = 0, total = 0;
            for (int i = 0; i < kActual; i++)
            {
                int idx = dists[i].Value;
                if (_samples[idx].Zone == forZone || forZone == 0)
                { reverted += _samples[idx].Label; total++; }
            }
            if (total < 3)
            {
                reverted = 0; total = 0;
                for (int i = 0; i < kActual; i++)
                { reverted += _samples[dists[i].Value].Label; total++; }
            }
            return total > 0 ? reverted / total : 0.5;
        }

        public double QueryStallProbability(double[] features)
        {
            if (_samples.Count < _k) return 0.3;
            UpdateNormalization();
            var dists = new List<KeyValuePair<double, int>>();
            for (int i = 0; i < _samples.Count; i++)
                dists.Add(new KeyValuePair<double, int>(Distance(features, _samples[i].Features), i));
            dists.Sort((a,b) => a.Key.CompareTo(b.Key));
            int kActual = Math.Min(_k, dists.Count);
            double stalled = 0;
            for (int i = 0; i < kActual; i++)
                stalled += (1.0 - _samples[dists[i].Value].Label);
            return stalled / kActual;
        }

        public void SaveBinary(string path)
        {
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write(_samples.Count); w.Write(_featureDim); w.Write(_k);
                foreach (var s in _samples)
                {
                    for (int f = 0; f < _featureDim; f++) w.Write(s.Features[f]);
                    w.Write(s.Label); w.Write(s.BarsToRevert); w.Write(s.MaxAdverse); w.Write(s.Zone);
                }
            }
        }

        public void LoadBinary(string path)
        {
            if (!File.Exists(path)) return;
            _samples.Clear();
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                int n = r.ReadInt32(); int fd = r.ReadInt32(); _k = r.ReadInt32();
                _featureDim = fd;
                _fMean = new double[fd]; _fStd = new double[fd];
                for (int i = 0; i < fd; i++) _fStd[i] = 1.0;
                for (int i = 0; i < n; i++)
                {
                    var s = new KNNSample { Features = new double[fd] };
                    for (int f = 0; f < fd; f++) s.Features[f] = r.ReadDouble();
                    s.Label = r.ReadDouble(); s.BarsToRevert = r.ReadDouble();
                    s.MaxAdverse = r.ReadDouble(); s.Zone = r.ReadInt32();
                    _samples.Add(s);
                }
            }
            _normalized = false;
        }
    }
    #endregion

    #region Zone Entry Record
    public class ZoneEntryRecord
    {
        public int Zone;
        public int Quantity;
        public double EntryPrice;
        public int EntryBar;
        public double AtrAtEntry;
        public double ZScoreAtEntry;
        public bool Active;
        public string SignalName;
        // ─── FIX 1: Pending limit exit tracking ───
        public bool ExitPending = false;
        public string PendingExitReason = "";
        public int ExitPendingBar = -1;
    }
    #endregion

    #region Main Strategy
    public class LE_MeanReversion_Visual : Strategy
    {
        // ── Instrument config ──
        private MRParams _p;
        private MRInstrument _inst;

        // ── Indicators ──
        private ATR _atr14;
        private ADX _adx14;
        private SMA _smaAtr20;

        // ── Mean Reversion Core state ──
        private double _emaFast, _emaSlow, _trueMean;
        private bool _emaInit;
        private double _emaFastAlpha, _emaSlowAlpha;
        private MRRingBuffer _tpBuf34 = new MRRingBuffer(34);
        private MRRingBuffer _bwBuf20 = new MRRingBuffer(20);
        private MRRingBuffer _trueMeanBuf6 = new MRRingBuffer(6);
        private MRRingBuffer _retBuf50 = new MRRingBuffer(50);
        private MRRingBuffer _closeBuf20 = new MRRingBuffer(20);
        private double _zScore, _volRatio, _adaptiveMult;
        private double _rollingMean, _rollingStd;
        private double _upperBand1, _upperBand2, _upperBand3;
        private double _lowerBand1, _lowerBand2, _lowerBand3;
        private bool _meanStable, _isSqueeze;
        private int _currentZone;
        private int _signalDir;

        // ── Regime filter ──
        private MRRingBuffer _retBufHurst100 = new MRRingBuffer(100);

        // ── KNN Models ──
        private KNNModel _knnZone;
        private KNNModel _knnLadder;
        private KNNModel _knnExit;
        private List<PendingKNNEvent> _pendingEvents = new List<PendingKNNEvent>();
        private int _knnReversionLookback = 20;
        private int _knnMinSamples = 30;
        private string _modelDir = @"C:\NinjaTrader8\ML\LE_MR\";

        // ── Trade state ──
        private MRTradeState _tradeState = MRTradeState.IDLE;
        private ZoneEntryRecord _z1 = new ZoneEntryRecord();
        private ZoneEntryRecord _z2 = new ZoneEntryRecord();
        private ZoneEntryRecord _z3 = new ZoneEntryRecord();
        private double _frozenAtr;
        private int _cooldownBar;

        // ── Session VWAP ──
        private double _cumTPVol, _cumVol, _sessionVWAP, _priorVWAP;
        private DateTime _lastSessionDate = DateTime.MinValue;

        // ── Risk ──
        private double _dailyPnL;
        private bool _dailyLimitHit;
        private DateTime _lastRiskResetDate = DateTime.MinValue;
        private double _dailyLossLimit = 1000.0;
        private double _maxAccountRisk = 0.02;

        // ─── FIX 2: Time stop armed flag ───
        private bool _timeStopArmed = false;
        private int _timeStopArmedBar = -1;

        // ─── FIX 4: Variable cooldown duration ───
        private int _cooldownDuration = 3;

        // ─── FIX 5: Prop firm fields ───
        private double _maxUnrealizedLoss = 950.0;
        private bool _sessionForceExitFired = false;
        private TimeZoneInfo _ctZone;
        private bool _sessionOpenBarSet = false;
        private int _sessionOpenBar = 0;

        // ── Stagger exit ──
        private int _staggerZ2Bar = -1, _staggerZ1Bar = -1;
        private bool _staggerZ2Pending, _staggerZ1Pending;
        private string _staggerZ2Exit = "", _staggerZ1Exit = "";

        // ── Logging ──
        private StreamWriter _log;

        // ══════ VISUAL FIELDS ══════
        private Brush _bgZoneLive;
        private Brush _bgCooldown;
        private Brush _bgBlocked;
        private Brush _bgSqueeze;

        // ── Properties ──
        [NinjaScriptProperty]
        [Display(Name="Instrument", Order=1, GroupName="Config")]
        public MRInstrument InstrumentType { get; set; }

        // ── Hardcoded (not optimizable) ──
        private double AccountSize = 50000;
        private double DailyLossLimitDollars = 1000;
        private double MaxUnrealizedLoss = 950.0;
        private int MaxSessionBars = 26;
        private int ForceExitHourCT = 12;
        private int ForceExitMinuteCT = 45;
        private double KnnZ3MinConfidence = 0.70;

        // ── KNN Training Toggle ──
        [NinjaScriptProperty]
        [Display(Name="Enable KNN Learning", Order=1, GroupName="KNN Control")]
        public bool EnableKNNLearning { get; set; }

        // ─── Optimizable: Signal Tuning ───
        [NinjaScriptProperty]
        [Display(Name="Zone1 ZScore Threshold", Order=1, GroupName="Signal Tuning")]
        [Range(0.5, 3.0)]
        public double Zone1ZScoreThreshold { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Slope Threshold Override", Order=2, GroupName="Signal Tuning")]
        [Range(0.05, 0.50)]
        public double SlopeThresholdOverride { get; set; }

        [NinjaScriptProperty]
        [Display(Name="KNN Z1 Min Confidence", Order=3, GroupName="Signal Tuning")]
        [Range(0.10, 0.90)]
        public double KnnZ1MinConfidence { get; set; }

        [NinjaScriptProperty]
        [Display(Name="KNN Z2 Min Confidence", Order=4, GroupName="Signal Tuning")]
        [Range(0.10, 0.90)]
        public double KnnZ2MinConfidence { get; set; }

        [NinjaScriptProperty]
        [Display(Name="ADX Block Threshold", Order=5, GroupName="Signal Tuning")]
        [Range(10, 60)]
        public double AdxBlockThreshold { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Hurst Block Threshold", Order=7, GroupName="Signal Tuning")]
        [Range(0.30, 0.80)]
        public double HurstBlockThreshold { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Disable Regime Filters", Order=8, GroupName="Signal Tuning")]
        public bool DisableRegimeFilters { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable VWAP Filter", Order=9, GroupName="Signal Tuning")]
        public bool EnableVwapFilter { get; set; }

        [NinjaScriptProperty]
        [Display(Name="KNN Stall Threshold", Order=10, GroupName="Signal Tuning")]
        [Range(0.40, 0.95)]
        public double KnnStallThreshold { get; set; }

        // ── StDev Take Profit ──
        [NinjaScriptProperty]
        [Display(Name="Use StDev Take Profit", Order=1, GroupName="Take Profit")]
        public bool UseStDevTakeProfit { get; set; }

        [NinjaScriptProperty]
        [Display(Name="StDev TP Sigma", Order=2, GroupName="Take Profit")]
        [Range(0.20, 1.0)]
        public double StDevTakeProfitSigma { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Use Priority Mean TP", Order=3, GroupName="Take Profit")]
        public bool UsePriorityMeanTP { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Mean TP Target", Order=4, GroupName="Take Profit")]
        public MeanTPType MeanTPTarget { get; set; }

        // ── Position Sizing ──
        [NinjaScriptProperty]
        [Display(Name="Use Custom Ladder", Order=1, GroupName="Position Sizing")]
        public bool UseCustomLadder { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Position Multiplier", Order=2, GroupName="Position Sizing")]
        [Range(1, 10)]
        public int PositionMultiplier { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Custom Z1 Qty", Order=3, GroupName="Position Sizing")]
        [Range(1, 50)]
        public int CustomZ1Qty { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Custom Z2 Qty", Order=4, GroupName="Position Sizing")]
        [Range(1, 50)]
        public int CustomZ2Qty { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Custom Z3 Qty", Order=5, GroupName="Position Sizing")]
        [Range(1, 50)]
        public int CustomZ3Qty { get; set; }

        // ── Direction Filter ──
        [NinjaScriptProperty]
        [Display(Name="Enable Long Only", Order=1, GroupName="Direction Filter")]
        public bool EnableLongOnly { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable Short Only", Order=2, GroupName="Direction Filter")]
        public bool EnableShortOnly { get; set; }

        protected override void OnStateChange()
        {
            if (State == NinjaTrader.NinjaScript.State.SetDefaults)
            {
                Description = "KNN Adaptive BB Mean Reversion — LE / 6E / 6S [VISUAL]";
                Name = "LE_MeanReversion_Visual";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 3;
                EntryHandling = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = true;
                InstrumentType = MRInstrument.LE;
                // Optimizable defaults
                Zone1ZScoreThreshold = 1.2;
                SlopeThresholdOverride = 0.20;
                KnnZ1MinConfidence = 0.55;
                KnnZ2MinConfidence = 0.65;
                AdxBlockThreshold = 30.0;
                HurstBlockThreshold = 0.55;
                DisableRegimeFilters = false;
                KnnStallThreshold = 0.65;
                EnableVwapFilter = false;
                PositionMultiplier = 1;
                UseCustomLadder = false;
                CustomZ1Qty = 1;
                CustomZ2Qty = 2;
                CustomZ3Qty = 3;
                EnableLongOnly = false;
                EnableShortOnly = false;
                UseStDevTakeProfit = false;
                StDevTakeProfitSigma = 0.5;
                UsePriorityMeanTP = false;
                MeanTPTarget = MeanTPType.RollingMean;
            }
            else if (State == NinjaTrader.NinjaScript.State.Configure)
            {
                AddPlot(new Stroke(Brushes.DeepSkyBlue, 2), PlotStyle.Line, "TrueMean");
                AddPlot(new Stroke(Brushes.Gold, DashStyleHelper.Dash, 1), PlotStyle.Line, "UpperBand1");
                AddPlot(new Stroke(Brushes.Gold, DashStyleHelper.Dash, 1), PlotStyle.Line, "LowerBand1");
                AddPlot(new Stroke(Brushes.DarkOrange, 1), PlotStyle.Line, "UpperBand2");
                AddPlot(new Stroke(Brushes.DarkOrange, 1), PlotStyle.Line, "LowerBand2");
                AddPlot(new Stroke(Brushes.Crimson, 2), PlotStyle.Line, "UpperBand3");
                AddPlot(new Stroke(Brushes.Crimson, 2), PlotStyle.Line, "LowerBand3");
                AddPlot(new Stroke(Brushes.MediumOrchid, DashStyleHelper.Dash, 1), PlotStyle.Line, "VWAP");
                AddPlot(new Stroke(Brushes.LimeGreen, DashStyleHelper.DashDot, 2), PlotStyle.Line, "RollingMean");
            }
            else if (State == NinjaTrader.NinjaScript.State.DataLoaded)
            {
                _bgZoneLive  = new SolidColorBrush(Color.FromArgb(25, 0, 200, 100));  _bgZoneLive.Freeze();
                _bgCooldown  = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)); _bgCooldown.Freeze();
                _bgBlocked   = new SolidColorBrush(Color.FromArgb(30, 220, 0, 0));     _bgBlocked.Freeze();
                _bgSqueeze   = new SolidColorBrush(Color.FromArgb(25, 255, 255, 0));   _bgSqueeze.Freeze();
                _inst = InstrumentType;
                _p = _inst == MRInstrument.LE ? MRParams.ForLE()
                   : _inst == MRInstrument.SixS ? MRParams.ForSixS()
                   : MRParams.ForSixE();

                _atr14 = ATR(14);
                _adx14 = ADX(14);
                _smaAtr20 = SMA(_atr14, 20);

                _emaFastAlpha = 2.0 / (21 + 1);
                _emaSlowAlpha = 2.0 / (34 + 1);
                _emaInit = false;
                _dailyLossLimit = DailyLossLimitDollars;

                // ─── FIX 5: CT timezone + slope override ───
                _ctZone = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
                _p.SlopeThreshold = SlopeThresholdOverride;

                _knnZone   = new KNNModel(15, 7);
                _knnLadder = new KNNModel(15, 10);
                _knnExit   = new KNNModel(15, 5);

                try
                {
                    if (!Directory.Exists(_modelDir)) Directory.CreateDirectory(_modelDir);
                    string suffix = _inst.ToString();
                    if (File.Exists(_modelDir + "knn_zone_" + suffix + ".bin"))
                        _knnZone.LoadBinary(_modelDir + "knn_zone_" + suffix + ".bin");
                    if (File.Exists(_modelDir + "knn_ladder_" + suffix + ".bin"))
                        _knnLadder.LoadBinary(_modelDir + "knn_ladder_" + suffix + ".bin");
                    if (File.Exists(_modelDir + "knn_exit_" + suffix + ".bin"))
                        _knnExit.LoadBinary(_modelDir + "knn_exit_" + suffix + ".bin");
                    Print("LE_MR: KNN models loaded. Zone=" + _knnZone.SampleCount
                        + " Ladder=" + _knnLadder.SampleCount + " Exit=" + _knnExit.SampleCount);
                }
                catch (Exception ex) { Print("LE_MR: KNN load error: " + ex.Message); }

                try
                {
                    _log = new StreamWriter(@"C:\NinjaTrader8\Logs\LE_MR_" + _inst + ".csv", true);
                    _log.WriteLine("time,event,z,zone,state,dir,qty,price,detail");
                    _log.Flush();
                }
                catch { }
            }
            else if (State == NinjaTrader.NinjaScript.State.Terminated)
            {
                try
                {
                    string suffix = _inst.ToString();
                    if (_knnZone.SampleCount > 0) _knnZone.SaveBinary(_modelDir + "knn_zone_" + suffix + ".bin");
                    if (_knnLadder.SampleCount > 0) _knnLadder.SaveBinary(_modelDir + "knn_ladder_" + suffix + ".bin");
                    if (_knnExit.SampleCount > 0) _knnExit.SaveBinary(_modelDir + "knn_exit_" + suffix + ".bin");
                }
                catch { }
                if (_log != null) { _log.Close(); _log = null; }
            }
        }

        // ── Mean Reversion Core ──
        private DeviationScore ComputeDeviation(double high, double low, double close)
        {
            var ds = new DeviationScore { IsValid = false };
            double tp = (high + low + close) / 3.0;

            // Update EMAs
            if (!_emaInit) { _emaFast = tp; _emaSlow = tp; _emaInit = true; }
            else
            {
                _emaFast = _emaFastAlpha * tp + (1 - _emaFastAlpha) * _emaFast;
                _emaSlow = _emaSlowAlpha * tp + (1 - _emaSlowAlpha) * _emaSlow;
            }
            _trueMean = _emaFast * _p.EmaFastWeight + _emaSlow * _p.EmaSlowWeight;
            _trueMeanBuf6.Push(_trueMean);
            _tpBuf34.Push(tp);

            // Return prices for Hurst
            if (_closeBuf20.Count > 0)
            {
                double ret = close > 0 && _closeBuf20.Newest > 0
                    ? Math.Log(close / _closeBuf20.Newest) : 0;
                _retBufHurst100.Push(ret);
            }
            _closeBuf20.Push(close);

            if (!_tpBuf34.Full) return ds;
            if (CurrentBar < 40) return ds;

            double rollingStd = _tpBuf34.StdDev();
            double rollingMean = _tpBuf34.Mean();
            _rollingMean = rollingMean;
            _rollingStd = rollingStd;
            double atr14 = _atr14[0];
            double smaAtr20 = _smaAtr20[0];

            // Adaptive multiplier
            _volRatio = smaAtr20 > 1e-12 ? atr14 / smaAtr20 : 1.0;
            _adaptiveMult = 2.0 * _volRatio;

            // Bands
            _upperBand1 = _trueMean + 1.5 * _adaptiveMult * rollingStd;
            _upperBand2 = _trueMean + 2.0 * _adaptiveMult * rollingStd;
            _upperBand3 = _trueMean + 2.5 * _adaptiveMult * rollingStd;
            _lowerBand1 = _trueMean - 1.5 * _adaptiveMult * rollingStd;
            _lowerBand2 = _trueMean - 2.0 * _adaptiveMult * rollingStd;
            _lowerBand3 = _trueMean - 2.5 * _adaptiveMult * rollingStd;

            // Z-score
            _zScore = rollingStd > 1e-8 ? (tp - rollingMean) / rollingStd : 0;
            ds.ZScore = _zScore;

            // Zone classification
            double absZ = Math.Abs(_zScore);
            if (absZ >= 3.0)       ds.Zone = -1; // HARD_BLOCK
            else if (absZ >= 2.5)  ds.Zone = 3;
            else if (absZ >= 2.0)  ds.Zone = 2;
            // ─── FIX 5: configurable Z1 threshold ───
            else if (absZ >= Zone1ZScoreThreshold)  ds.Zone = 1;
            else                   ds.Zone = 0;  // NO_TRADE
            _currentZone = ds.Zone;

            // Direction
            ds.Direction = _zScore < 0 ? 1 : -1; // neg z = long, pos z = short
            _signalDir = ds.Direction;

            // Slope filter
            if (_trueMeanBuf6.Count >= 6)
            {
                double slope = (_trueMeanBuf6.Newest - _trueMeanBuf6.Oldest) / 5.0;
                double slopeNorm = atr14 > 1e-12 ? slope / atr14 : 0;
                _meanStable = Math.Abs(slopeNorm) <= _p.SlopeThreshold;
            }
            else _meanStable = true;
            ds.MeanStable = _meanStable;

            // Squeeze detection
            double bandWidth = (_upperBand2 - _lowerBand2) / (_trueMean > 0 ? _trueMean : 1.0);
            _bwBuf20.Push(bandWidth);
            if (_bwBuf20.Full)
            {
                double avgBW = _bwBuf20.Mean();
                _isSqueeze = bandWidth < avgBW * _p.SqueezeThreshold;
            }
            else _isSqueeze = false;
            ds.IsSqueeze = _isSqueeze;

            // Band distance in ATR units
            ds.BandDistance = atr14 > 1e-12 ? (tp - _trueMean) / atr14 : 0;
            ds.VolRatio = _volRatio;

            // Validity: mean must be stable, no squeeze, not HARD_BLOCK
            ds.IsValid = ds.MeanStable && !ds.IsSqueeze && ds.Zone > 0;
            return ds;
        }

        // ── Regime filter ──
        private bool PassesRegimeFilter()
        {
            if (DisableRegimeFilters) return true;
            // ─── FIX 5: configurable ADX threshold ───
            double adx = _adx14[0];
            if (adx > AdxBlockThreshold) return false;
            if (_retBufHurst100.Full)
            {
                double hurst = _retBufHurst100.HurstExponent();
                if (hurst > HurstBlockThreshold) return false;
            }
            return true;
        }

        // ── Build KNN feature vectors ──
        private double[] BuildZoneFeatures(DeviationScore ds)
        {
            return new double[] {
                ds.ZScore, ds.Zone, ds.BandDistance,
                ds.MeanStable ? 1.0 : 0.0, ds.VolRatio,
                ds.IsSqueeze ? 1.0 : 0.0, ds.Direction
            };
        }

        private double[] BuildLadderFeatures(DeviationScore ds, int barsInTrade, double volChange)
        {
            return new double[] {
                ds.ZScore, ds.Zone, ds.BandDistance,
                ds.MeanStable ? 1.0 : 0.0, ds.VolRatio,
                ds.IsSqueeze ? 1.0 : 0.0, ds.Direction,
                barsInTrade, volChange, Math.Abs(ds.ZScore) - 1.5
            };
        }

        private double[] BuildExitFeatures(int barsInTrade, double progressToMean,
            double currentZ, bool volExpanding, double momentum5)
        {
            return new double[] {
                barsInTrade, progressToMean, currentZ,
                volExpanding ? 1.0 : 0.0, momentum5
            };
        }

        // ── Session VWAP ──
        private void UpdateSessionVWAP(double tp, double vol, DateTime barTime)
        {
            if (barTime.Date != _lastSessionDate)
            {
                _priorVWAP = _cumVol > 0 ? _sessionVWAP : _trueMean;
                _cumTPVol = 0; _cumVol = 0;
                _lastSessionDate = barTime.Date;
            }
            _cumTPVol += tp * vol;
            _cumVol += vol;
            _sessionVWAP = _cumVol > 0 ? _cumTPVol / _cumVol : tp;
        }

        // ═══════════════════════════════════════════════════════════════
        //  ON BAR UPDATE — Main decision loop
        // ═══════════════════════════════════════════════════════════════
        protected override void OnBarUpdate()
        {
            // 1. BarsInProgress guard
            if (BarsInProgress != 0) return;
            // 2. CurrentBar guard
            if (CurrentBar < 50) return;

            DateTime barTime = Time[0];
            double close = Close[0], high = High[0], low = Low[0];
            double tp = (high + low + close) / 3.0;
            double vol = Volume[0];

            // 3. ─── Daily reset block ───
            if (barTime.Date != _lastRiskResetDate)
            {
                _dailyPnL = 0; _dailyLimitHit = false;
                _lastRiskResetDate = barTime.Date;
                // ─── FIX 2: reset time stop ───
                _timeStopArmed = false; _timeStopArmedBar = -1;
                // ─── FIX 5: reset prop firm flags ───
                _sessionForceExitFired = false;
                _sessionOpenBarSet = false;
            }

            // 4. Daily limit early return
            if (_dailyLimitHit) return;

            // 5. ─── FIX 3: DATE CHANGE OVERNIGHT KILL ───
            if (Position.MarketPosition != MarketPosition.Flat)
            {
                if (_z1.Active || _z2.Active || _z3.Active)
                {
                    int entryZoneBar = _z1.Active ? _z1.EntryBar
                                     : _z2.Active ? _z2.EntryBar
                                     : _z3.EntryBar;
                    int barsBack = CurrentBar - entryZoneBar;
                    if (barsBack >= 0 && barsBack < CurrentBar)
                    {
                        DateTime entryDate = Time[barsBack].Date;
                        if (barTime.Date > entryDate)
                        {
                            EmergencyFlatten("OVERNIGHT_KILL");
                            _tradeState = MRTradeState.COOLDOWN;
                            _cooldownBar = CurrentBar; _cooldownDuration = 1;
                            _timeStopArmed = false;
                            LogEvent("OVERNIGHT_KILL", "entryDate=" + entryDate.ToString("yyyy-MM-dd"), close);
                            return;
                        }
                    }
                }
            }

            // 6. ─── FIX 5: UNREALIZED P&L HARD STOP ───
            if (Position.MarketPosition != MarketPosition.Flat)
            {
                double unrealPnL = Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, close);
                if (unrealPnL < -MaxUnrealizedLoss)
                {
                    EmergencyFlatten("UNREALIZED_STOP");
                    _tradeState = MRTradeState.COOLDOWN;
                    _cooldownBar = CurrentBar; _cooldownDuration = 2;
                    _timeStopArmed = false;
                    LogEvent("PF_UNREALIZED_STOP", "loss=" + unrealPnL.ToString("F2"), close);
                    return;
                }
            }

            // 7. ─── FIX 5: CT time computation + session bar reset at pit open ───
            DateTime barCT = TimeZoneInfo.ConvertTime(barTime, TimeZoneInfo.Local, _ctZone);
            int ctMin = barCT.Hour * 60 + barCT.Minute;
            int pitOpenMin = (_inst == MRInstrument.LE) ? 510 : 480;
            if (!_sessionOpenBarSet && ctMin >= pitOpenMin)
            { _sessionOpenBar = CurrentBar; _sessionOpenBarSet = true; }

            // 8. ─── FIX 5: MAX SESSION BARS CHECK ───
            if (Position.MarketPosition != MarketPosition.Flat
                && _sessionOpenBarSet
                && CurrentBar - _sessionOpenBar >= MaxSessionBars)
            {
                EmergencyFlatten("PF_MAX_BARS");
                _sessionForceExitFired = true;
                _tradeState = MRTradeState.BLOCKED;
                LogEvent("PF_MAX_BARS", "bars=" + (CurrentBar - _sessionOpenBar), close);
                return;
            }

            // 9. ─── FIX 5: WALL CLOCK FORCE EXIT ───
            int forceMin = ForceExitHourCT * 60 + ForceExitMinuteCT;
            if (Position.MarketPosition != MarketPosition.Flat && ctMin >= forceMin)
            {
                EmergencyFlatten("PF_WALL_TIME");
                _sessionForceExitFired = true;
                _tradeState = MRTradeState.BLOCKED;
                LogEvent("PF_WALL_TIME", "ctMin=" + ctMin, close);
                return;
            }

            // 10. Session VWAP
            UpdateSessionVWAP(tp, vol, barTime);

            // 11. Mean Reversion Core
            DeviationScore ds = ComputeDeviation(high, low, close);

            // ══════ VISUAL ══════
            DrawVisuals(ds, close, ctMin, ForceExitHourCT * 60 + ForceExitMinuteCT);

            // 12. KNN training data: resolve pending events
            ResolvePendingKNNEvents(close);

            // 13. KNN training data: record new deviation events
            if (ds.IsValid && ds.Zone >= 1 && _tradeState == MRTradeState.IDLE)
            {
                _pendingEvents.Add(new PendingKNNEvent {
                    BarIndex = CurrentBar,
                    Features = BuildZoneFeatures(ds),
                    EntryPrice = close, MeanPrice = _trueMean,
                    Zone = ds.Zone, Direction = ds.Direction
                });
            }

            // 14. Process staggered exits + FIX 1 limit timeout
            ProcessStaggeredExits();
            CheckLimitExitTimeout(_z3);
            CheckLimitExitTimeout(_z2);
            CheckLimitExitTimeout(_z1);

            // 15. ═══ EXIT ENGINE (runs before entries) ═══
            if (_tradeState != MRTradeState.IDLE && _tradeState != MRTradeState.COOLDOWN
                && _tradeState != MRTradeState.BLOCKED)
            {
                RunExitEngine(ds, close, barTime);
            }

            // 16. ─── FIX 4: Cooldown check with variable duration ───
            if (_tradeState == MRTradeState.COOLDOWN)
            {
                if (CurrentBar > _cooldownBar + _cooldownDuration)
                    _tradeState = MRTradeState.IDLE;
                return;
            }

            // 17. BLOCKED check
            if (_tradeState == MRTradeState.BLOCKED) return;

            // 18. ═══ ENTRY ENGINE ═══
            if (!ds.IsValid) return;
            if (!PassesRegimeFilter()) return;
            if (ds.Zone <= 0) return;

            // Pre-entry checklist
            if (_dailyLimitHit) return;

            // 19. ─── FIX 5: session force exit guard ───
            if (_sessionForceExitFired) return;

            // 20. ─── FIX 5: CT time entry block guard ───
            if (ctMin >= forceMin) return;

            // 21. Existing session end entry guard
            if (ctMin >= _p.SessionEndMinCT - 30) return;

            // 22. ─── FIX 5: VWAP filter (wrapped in EnableVwapFilter) ───
            if (EnableVwapFilter && _inst == MRInstrument.LE)
            {
                if (ds.Direction == 1 && close > _priorVWAP && _priorVWAP > 0) return;
            }

            // ── Direction filter ──
            if (EnableLongOnly && ds.Direction != 1) return;
            if (EnableShortOnly && ds.Direction != -1) return;

            // 23. ── ZONE 1 ENTRY ──
            if (ds.Zone >= 1 && !_z1.Active && _tradeState == MRTradeState.IDLE)
            {
                // ─── FIX 5: configurable KNN confidence ───
                double conf = _knnZone.SampleCount >= _knnMinSamples
                    ? _knnZone.QueryConfidence(BuildZoneFeatures(ds), 1) : 0.65;
                if (conf >= KnnZ1MinConfidence)
                {
                    string sig = ds.Direction == 1 ? "Z1_L" : "Z1_S";
                    double limitP = close;
                    int qty1 = UseCustomLadder ? CustomZ1Qty : 1 * PositionMultiplier;
                    if (ds.Direction == 1)
                        EnterLongLimit(0, true, qty1, limitP, sig);
                    else
                        EnterShortLimit(0, true, qty1, limitP, sig);

                    _z1 = new ZoneEntryRecord { Zone=1, Quantity=qty1, EntryPrice=close,
                        EntryBar=CurrentBar, AtrAtEntry=_atr14[0], ZScoreAtEntry=_zScore,
                        Active=true, SignalName=sig };
                    _frozenAtr = _atr14[0];
                    _tradeState = MRTradeState.ZONE_1_LIVE;
                    // ─── FIX 2: reset time stop for new trade ───
                    _timeStopArmed = false; _timeStopArmedBar = -1;
                    LogEvent("ENTRY_Z1", sig, close);
                }
            }

            // ── ZONE 2 ENTRY (add to existing Z1) ──
            if (ds.Zone >= 2 && _z1.Active && !_z2.Active
                && _tradeState == MRTradeState.ZONE_1_LIVE)
            {
                int barsIn = CurrentBar - _z1.EntryBar;
                double volChg = _frozenAtr > 0 ? _atr14[0] / _frozenAtr : 1.0;
                // ─── FIX 5: configurable KNN confidence ───
                double conf = _knnLadder.SampleCount >= _knnMinSamples
                    ? _knnLadder.QueryConfidence(BuildLadderFeatures(ds, barsIn, volChg), 2) : 0.70;
                if (conf >= KnnZ2MinConfidence)
                {
                    string sig = ds.Direction == 1 ? "Z2_L" : "Z2_S";
                    int qty2 = UseCustomLadder ? CustomZ2Qty : 2 * PositionMultiplier;
                    if (ds.Direction == 1)
                        EnterLongLimit(0, true, qty2, close, sig);
                    else
                        EnterShortLimit(0, true, qty2, close, sig);

                    _z2 = new ZoneEntryRecord { Zone=2, Quantity=qty2, EntryPrice=close,
                        EntryBar=CurrentBar, AtrAtEntry=_atr14[0], ZScoreAtEntry=_zScore,
                        Active=true, SignalName=sig };
                    _tradeState = MRTradeState.ZONE_2_LIVE;
                    LogEvent("ENTRY_Z2", sig, close);
                }
            }

            // ── ZONE 3 ENTRY (add to existing Z1+Z2) ──
            if (ds.Zone >= 3 && _z2.Active && !_z3.Active
                && _tradeState == MRTradeState.ZONE_2_LIVE)
            {
                int barsIn = CurrentBar - _z1.EntryBar;
                double volChg = _frozenAtr > 0 ? _atr14[0] / _frozenAtr : 1.0;
                // ─── FIX 5: configurable KNN confidence ───
                double conf = _knnLadder.SampleCount >= _knnMinSamples
                    ? _knnLadder.QueryConfidence(BuildLadderFeatures(ds, barsIn, volChg), 3) : 0.75;
                if (conf >= KnnZ3MinConfidence)
                {
                    string sig = ds.Direction == 1 ? "Z3_L" : "Z3_S";
                    int qty3 = UseCustomLadder ? CustomZ3Qty : 3 * PositionMultiplier;
                    if (ds.Direction == 1)
                        EnterLongLimit(0, true, qty3, close, sig);
                    else
                        EnterShortLimit(0, true, qty3, close, sig);

                    _z3 = new ZoneEntryRecord { Zone=3, Quantity=qty3, EntryPrice=close,
                        EntryBar=CurrentBar, AtrAtEntry=_atr14[0], ZScoreAtEntry=_zScore,
                        Active=true, SignalName=sig };
                    _tradeState = MRTradeState.ZONE_3_LIVE;
                    LogEvent("ENTRY_Z3", sig, close);
                }
            }

            // 24. ── Update Mean TP limit orders (live intra-bar) ──
            UpdateMeanTPOrders();
        }

        // ═══════════════════════════════════════════════════════════════
        //  MEAN TP LIMIT ORDERS — live in market, fill intra-bar
        // ═══════════════════════════════════════════════════════════════
        private void UpdateMeanTPOrders()
        {
            if (!UsePriorityMeanTP || !_z1.Active) return;
            if (_rollingStd < 1e-12) return;

            double meanTarget = (MeanTPTarget == MeanTPType.TrueMean) ? _trueMean : _rollingMean;
            bool isLong = _z1.SignalName.EndsWith("_L");

            double tpPrice;
            if (UseStDevTakeProfit)
            {
                double offset = StDevTakeProfitSigma * _rollingStd;
                tpPrice = isLong ? meanTarget + offset : meanTarget - offset;
            }
            else
                tpPrice = meanTarget;

            tpPrice = Instrument.MasterInstrument.RoundToTickSize(tpPrice);

            if (isLong)
            {
                if (_z1.Active && !_z1.ExitPending)
                    ExitLongLimit(0, true, _z1.Quantity, tpPrice, "MEAN_TP_Z1", _z1.SignalName);
                if (_z2.Active && !_z2.ExitPending)
                    ExitLongLimit(0, true, _z2.Quantity, tpPrice, "MEAN_TP_Z2", _z2.SignalName);
                if (_z3.Active && !_z3.ExitPending)
                    ExitLongLimit(0, true, _z3.Quantity, tpPrice, "MEAN_TP_Z3", _z3.SignalName);
            }
            else
            {
                if (_z1.Active && !_z1.ExitPending)
                    ExitShortLimit(0, true, _z1.Quantity, tpPrice, "MEAN_TP_Z1", _z1.SignalName);
                if (_z2.Active && !_z2.ExitPending)
                    ExitShortLimit(0, true, _z2.Quantity, tpPrice, "MEAN_TP_Z2", _z2.SignalName);
                if (_z3.Active && !_z3.ExitPending)
                    ExitShortLimit(0, true, _z3.Quantity, tpPrice, "MEAN_TP_Z3", _z3.SignalName);
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  EXIT ENGINE — Three monitors run simultaneously
        // ═══════════════════════════════════════════════════════════════
        private void RunExitEngine(DeviationScore ds, double close, DateTime barTime)
        {
            double absZ = Math.Abs(_zScore);
            // Session-end check runs on Central Time, same as the entry guards.
            // (Bar timestamps are local; comparing them raw against SessionEndMinCT
            //  flattened every trade on the next bar when the PC clock is not on CT.)
            DateTime barTimeCT = TimeZoneInfo.ConvertTime(barTime, TimeZoneInfo.Local, _ctZone);
            int ct = barTimeCT.Hour * 60 + barTimeCT.Minute;
            int firstEntryBar = _z1.Active ? _z1.EntryBar : CurrentBar;
            int barsHeld = CurrentBar - firstEntryBar;
            double atrNow = _atr14[0];
            double atrExpansion = _frozenAtr > 0 ? atrNow / _frozenAtr : 1.0;
            bool isLong = _z1.Active && _z1.SignalName.EndsWith("_L");

            // ─── MEAN TP: if price touched the mean target, take profit instantly ───
            if (UsePriorityMeanTP && _z1.Active)
            {
                double meanTarget = (MeanTPTarget == MeanTPType.TrueMean) ? _trueMean : _rollingMean;
                if (UseStDevTakeProfit)
                {
                    double tpOffset = StDevTakeProfitSigma * _rollingStd;
                    if (isLong && close >= meanTarget + tpOffset)
                    { FlattenAll("MEAN_TP", true, 1); LogEvent("MEAN_TP", "long_stdev", close); return; }
                    if (!isLong && close <= meanTarget - tpOffset)
                    { FlattenAll("MEAN_TP", true, 1); LogEvent("MEAN_TP", "short_stdev", close); return; }
                }
                else
                {
                    if (isLong && close >= meanTarget)
                    { FlattenAll("MEAN_TP", true, 1); LogEvent("MEAN_TP", "long_mean", close); return; }
                    if (!isLong && close <= meanTarget)
                    { FlattenAll("MEAN_TP", true, 1); LogEvent("MEAN_TP", "short_mean", close); return; }
                }
            }

            // ─── PRIORITY 1: 3.0σ HARD STOP — SACRED RULE ───
            if (absZ >= 3.0)
            {
                FlattenAll("HARD_3SIGMA", true, 3);
                return;
            }

            // ─── PRIORITY 2: Session end hard stop ───
            if (ct >= _p.SessionEndMinCT)
            {
                FlattenAll("SESSION_END", true, 1);
                return;
            }

            // ─── PRIORITY 3: ATR expansion > 2.0x emergency ───
            if (atrExpansion > 2.0)
            {
                FlattenAll("ATR_EMERGENCY", true, 3);
                return;
            }

            // ─── PRIORITY 4: ATR expansion > 1.5x — tighten ───
            double knnStallThresh = KnnStallThreshold;
            if (atrExpansion > 1.5) knnStallThresh = KnnStallThreshold - 0.10;

            // ─── PRIORITY 5: KNN Exit Monitor (Instance 3) ───
            if (_knnExit.SampleCount >= _knnMinSamples)
            {
                double entryZ = _z1.Active ? _z1.ZScoreAtEntry : 0;
                double progress = Math.Abs(entryZ) > 0.01
                    ? (Math.Abs(entryZ) - absZ) / Math.Abs(entryZ) : 0;
                double roc5 = CurrentBar >= 5 ? Close[0] - Close[5] : 0;
                bool volExp = atrExpansion > 1.2;
                double[] ef = BuildExitFeatures(barsHeld, progress, _zScore, volExp, roc5);
                double stallP = _knnExit.QueryStallProbability(ef);

                if (stallP > knnStallThresh)
                {
                    if (_z3.Active)
                        ExitZone(_z3, "KNN_STALL_Z3", true);
                    else if (_z2.Active)
                        ExitZone(_z2, "KNN_STALL_Z2", true);
                    else if (_z1.Active)
                        ExitZone(_z1, "KNN_STALL_Z1", true);
                    return;
                }
            }

            // ─── FIX 2: PRIORITY 6 — TIME STOP (armed flag, market only) ───
            if (barsHeld >= _p.TimeStopBars && !_timeStopArmed)
            {
                _timeStopArmed = true;
                _timeStopArmedBar = CurrentBar;
                FlattenAll("TIME_STOP", true, 1);
                return;
            }
            if (_timeStopArmed) return;  // already fired, wait for fills

            // ─── FIX 2: Early adverse exit (4 bars, no progress) ───
            if (barsHeld >= 4)
            {
                double entryZ = _z1.Active ? _z1.ZScoreAtEntry : 0;
                double progress = Math.Abs(entryZ) > 0.01
                    ? (Math.Abs(entryZ) - absZ) / Math.Abs(entryZ) : 0;
                if (progress < 0.0 && !_timeStopArmed)
                {
                    _timeStopArmed = true;
                    _timeStopArmedBar = CurrentBar;
                    FlattenAll("TIME_STOP_ADVERSE", true, 1);
                    return;
                }
            }

            // ─── PRIORITY 7: Volatility stop (thesis invalidation) ───
            if (_z1.Active)
            {
                double volStopDist = _frozenAtr * 2.5;
                if (isLong && close < _z1.EntryPrice - volStopDist)
                { FlattenAll("VOL_STOP", true, 3); return; }
                if (!isLong && close > _z1.EntryPrice + volStopDist)
                { FlattenAll("VOL_STOP", true, 3); return; }
            }

            // ─── PRIORITY 8: Mean reversion scaled ladder exit ───
            double sigmaAdj = atrExpansion < 0.7 ? 0.2 : 0.0;

            if (_z3.Active)
            {
                double z3ExitSigma = _p.Z3ExitSigma - sigmaAdj;
                if (isLong && _zScore >= -z3ExitSigma)
                { ExitZone(_z3, "MR_EXIT_Z3", false); }
                else if (!isLong && _zScore <= z3ExitSigma)
                { ExitZone(_z3, "MR_EXIT_Z3", false); }
            }

            if (_z2.Active && !_z3.Active)
            {
                double z2ExitSigma = _p.Z2ExitSigma - sigmaAdj;
                if (isLong && _zScore >= -z2ExitSigma)
                { ExitZone(_z2, "MR_EXIT_Z2", false); }
                else if (!isLong && _zScore <= z2ExitSigma)
                { ExitZone(_z2, "MR_EXIT_Z2", false); }
            }

            if (_z1.Active && !_z2.Active && !_z3.Active)
            {
                if (UseStDevTakeProfit)
                {
                    // Exit past the mean by StDevTakeProfitSigma
                    if (isLong && _zScore >= StDevTakeProfitSigma)
                    { ExitZone(_z1, "MR_EXIT_Z1", false); _tradeState = MRTradeState.IDLE; }
                    else if (!isLong && _zScore <= -StDevTakeProfitSigma)
                    { ExitZone(_z1, "MR_EXIT_Z1", false); _tradeState = MRTradeState.IDLE; }
                }
                else
                {
                    double z1Exit = isLong ? _p.Z1ExitLongSigma : _p.Z1ExitShortSigma;
                    z1Exit = Math.Max(z1Exit - sigmaAdj, 0);
                    if (isLong && _zScore >= -z1Exit)
                    { ExitZone(_z1, "MR_EXIT_Z1", false); _tradeState = MRTradeState.IDLE; }
                    else if (!isLong && _zScore <= z1Exit)
                    { ExitZone(_z1, "MR_EXIT_Z1", false); _tradeState = MRTradeState.IDLE; }
                }
            }

            // ─── FIX 5: Collect KNN exit training data (wrapped) ───
            if (_z1.Active && EnableKNNLearning)
            {
                double entryZ = _z1.ZScoreAtEntry;
                double progress = Math.Abs(entryZ) > 0.01
                    ? (Math.Abs(entryZ) - absZ) / Math.Abs(entryZ) : 0;
                double roc5 = CurrentBar >= 5 ? Close[0] - Close[5] : 0;
                bool volExp = atrExpansion > 1.2;
                double[] ef = BuildExitFeatures(barsHeld, progress, _zScore, volExp, roc5);
                double label = progress > 0.3 ? 1.0 : 0.0;
                _knnExit.AddSample(ef, label, barsHeld, 0, _currentZone);
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  EXIT HELPERS
        // ═══════════════════════════════════════════════════════════════
        // ─── FIX 1: ExitZone split for market vs limit ───
        private void ExitZone(ZoneEntryRecord zone, string reason, bool useMarket)
        {
            if (!zone.Active) return;
            bool isLong = zone.SignalName.EndsWith("_L");
            if (useMarket)
            {
                // Market fills immediately — safe to deactivate
                if (isLong) ExitLong(0, zone.Quantity, reason, zone.SignalName);
                else        ExitShort(0, zone.Quantity, reason, zone.SignalName);
                zone.Active = false;
                zone.ExitPending = false;
                LogEvent(reason, zone.SignalName, Close[0]);
                // Update trade state
                if (!_z3.Active && !_z2.Active && !_z1.Active) _tradeState = MRTradeState.IDLE;
                else if (!_z3.Active && _z2.Active) _tradeState = MRTradeState.ZONE_2_LIVE;
                else if (!_z3.Active && !_z2.Active && _z1.Active) _tradeState = MRTradeState.ZONE_1_LIVE;
            }
            else
            {
                // Limit order — do NOT deactivate until fill confirmed
                double lim = Close[0];
                if (isLong) ExitLongLimit(0, true, zone.Quantity, lim, reason, zone.SignalName);
                else        ExitShortLimit(0, true, zone.Quantity, lim, reason, zone.SignalName);
                zone.ExitPending = true;
                zone.PendingExitReason = reason;
                zone.ExitPendingBar = CurrentBar;
                LogEvent(reason + "_LIMIT_SENT", zone.SignalName, Close[0]);
            }
        }

        // ─── FIX 4: FlattenAll with variable cooldown ───
        private void FlattenAll(string reason, bool market, int cooldownBars = 3)
        {
            if (_z3.Active) ExitZone(_z3, reason, market);
            if (_z2.Active) ExitZone(_z2, reason, market);
            if (_z1.Active) ExitZone(_z1, reason, market);
            _tradeState = MRTradeState.COOLDOWN;
            _cooldownBar = CurrentBar;
            _cooldownDuration = cooldownBars;
            LogEvent("FLATTEN", reason, Close[0]);
        }

        // ─── FIX 1/3/5: Emergency flatten — direct market, bypasses ExitZone ───
        private void EmergencyFlatten(string reason)
        {
            bool isLng = (_z1.Active && _z1.SignalName != null && _z1.SignalName.EndsWith("_L"))
                      || (_z2.Active && _z2.SignalName != null && _z2.SignalName.EndsWith("_L"))
                      || (_z3.Active && _z3.SignalName != null && _z3.SignalName.EndsWith("_L"));
            if (_z3.Active) {
                if (isLng) ExitLong(0, _z3.Quantity, reason, _z3.SignalName);
                else ExitShort(0, _z3.Quantity, reason, _z3.SignalName);
                _z3.Active = false; _z3.ExitPending = false;
            }
            if (_z2.Active) {
                if (isLng) ExitLong(0, _z2.Quantity, reason, _z2.SignalName);
                else ExitShort(0, _z2.Quantity, reason, _z2.SignalName);
                _z2.Active = false; _z2.ExitPending = false;
            }
            if (_z1.Active) {
                if (isLng) ExitLong(0, _z1.Quantity, reason, _z1.SignalName);
                else ExitShort(0, _z1.Quantity, reason, _z1.SignalName);
                _z1.Active = false; _z1.ExitPending = false;
            }
        }

        // ─── FIX 1: Limit exit timeout — resubmit as market after 2 bars ───
        private void CheckLimitExitTimeout(ZoneEntryRecord zone)
        {
            if (!zone.ExitPending || zone.ExitPendingBar < 0) return;
            if (CurrentBar - zone.ExitPendingBar >= 2)
            {
                bool isLong = zone.SignalName.EndsWith("_L");
                if (isLong) ExitLong(0, zone.Quantity, "LIMIT_TIMEOUT", zone.SignalName);
                else ExitShort(0, zone.Quantity, "LIMIT_TIMEOUT", zone.SignalName);
                zone.Active = false;
                zone.ExitPending = false;
                LogEvent("LIMIT_TIMEOUT_MARKET", zone.SignalName, Close[0]);
            }
        }

        private void StaggeredUnwind(string reason)
        {
            // Rule 3: Stagger exits minimum 1 bar apart
            if (_z3.Active)
            {
                ExitZone(_z3, reason + "_Z3", true);
                if (_z2.Active) { _staggerZ2Pending = true; _staggerZ2Bar = CurrentBar + 1;
                    _staggerZ2Exit = reason + "_Z2"; }
                if (_z1.Active) { _staggerZ1Pending = true; _staggerZ1Bar = CurrentBar + 2;
                    _staggerZ1Exit = reason + "_Z1"; }
            }
            else if (_z2.Active)
            {
                ExitZone(_z2, reason + "_Z2", true);
                if (_z1.Active) { _staggerZ1Pending = true; _staggerZ1Bar = CurrentBar + 1;
                    _staggerZ1Exit = reason + "_Z1"; }
            }
            else if (_z1.Active)
            {
                ExitZone(_z1, reason + "_Z1", true);
            }
        }

        private void ProcessStaggeredExits()
        {
            if (_staggerZ2Pending && CurrentBar >= _staggerZ2Bar && _z2.Active)
            {
                ExitZone(_z2, _staggerZ2Exit, true);
                _staggerZ2Pending = false;
            }
            if (_staggerZ1Pending && CurrentBar >= _staggerZ1Bar && _z1.Active)
            {
                ExitZone(_z1, _staggerZ1Exit, true);
                _staggerZ1Pending = false;
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  KNN TRAINING DATA COLLECTION
        // ═══════════════════════════════════════════════════════════════
        private void ResolvePendingKNNEvents(double currentClose)
        {
            for (int i = _pendingEvents.Count - 1; i >= 0; i--)
            {
                var ev = _pendingEvents[i];
                if (CurrentBar - ev.BarIndex >= _knnReversionLookback)
                {
                    // Did price revert to mean?
                    double distAtEntry = Math.Abs(ev.EntryPrice - ev.MeanPrice);
                    double distNow = Math.Abs(currentClose - ev.MeanPrice);
                    double label = distNow < distAtEntry * 0.5 ? 1.0 : 0.0;
                    double barsToRevert = CurrentBar - ev.BarIndex;

                    // Track max adverse excursion
                    double maxAdv = 0;
                    for (int b = 1; b <= Math.Min(_knnReversionLookback, CurrentBar); b++)
                    {
                        double adv = ev.Direction == 1
                            ? ev.EntryPrice - Low[b]
                            : High[b] - ev.EntryPrice;
                        if (adv > maxAdv) maxAdv = adv;
                    }

                    // ─── FIX 5: KNN learning gate ───
                    if (EnableKNNLearning)
                    {
                        _knnZone.AddSample(ev.Features, label, barsToRevert, maxAdv, ev.Zone);
                        double[] ladderF = new double[10];
                        Array.Copy(ev.Features, ladderF, 7);
                        ladderF[7] = 0; ladderF[8] = 1.0; ladderF[9] = Math.Abs(ev.Features[0]) - 1.5;
                        _knnLadder.AddSample(ladderF, label, barsToRevert, maxAdv, ev.Zone);
                    }

                    _pendingEvents.RemoveAt(i);
                }
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  EXECUTION UPDATE — Track fills and P&L
        // ═══════════════════════════════════════════════════════════════
        protected override void OnExecutionUpdate(Execution execution, string executionId,
            double price, int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order.OrderState != OrderState.Filled) return;
            string name = execution.Order.Name;

            // ─── FIX 5: Set stop loss on entry fills ───
            if (name == "Z1_L" || name == "Z1_S" || name == "Z2_L" || name == "Z2_S"
                || name == "Z3_L" || name == "Z3_S")
            {
                SetStopLoss(name, CalculationMode.Currency, MaxUnrealizedLoss, false);
            }

            // P&L tracking for exit fills
            if (name.StartsWith("MR_EXIT") || name.StartsWith("HARD") || name.StartsWith("SESSION")
                || name.StartsWith("ATR") || name.StartsWith("TIME") || name.StartsWith("VOL")
                || name.StartsWith("KNN") || name.StartsWith("FLATTEN")
                || name.StartsWith("OVERNIGHT") || name.StartsWith("UNREALIZED")
                || name.StartsWith("PF_") || name.StartsWith("LIMIT_TIMEOUT"))
            {
                double avgEntry = 0;
                if (name.Contains("Z3") && _z3.EntryPrice > 0) avgEntry = _z3.EntryPrice;
                else if (name.Contains("Z2") && _z2.EntryPrice > 0) avgEntry = _z2.EntryPrice;
                else if (name.Contains("Z1") && _z1.EntryPrice > 0) avgEntry = _z1.EntryPrice;
                else avgEntry = Position.AveragePrice;

                double pnl = execution.Order.IsLong
                    ? (price - avgEntry) * quantity * _p.PointValue
                    : (avgEntry - price) * quantity * _p.PointValue;
                pnl -= quantity * 2 * 2.50;

                _dailyPnL += pnl;
                if (_dailyPnL < -_dailyLossLimit)
                {
                    _dailyLimitHit = true;
                    FlattenAll("DAILY_LIMIT", true, 5);
                    Print("LE_MR: Daily loss limit hit: $" + _dailyPnL.ToString("F2"));
                }

                // ─── FIX 1: Confirm limit exit fills ───
                if (_z3.ExitPending && name.Contains("Z3"))
                { _z3.Active = false; _z3.ExitPending = false; }
                if (_z2.ExitPending && name.Contains("Z2"))
                { _z2.Active = false; _z2.ExitPending = false; }
                if (_z1.ExitPending && name.Contains("Z1"))
                { _z1.Active = false; _z1.ExitPending = false; }

                // Update trade state after limit fills
                if (!_z3.Active && !_z2.Active && !_z1.Active) _tradeState = MRTradeState.IDLE;
                else if (!_z3.Active && _z2.Active) _tradeState = MRTradeState.ZONE_2_LIVE;
                else if (!_z3.Active && !_z2.Active && _z1.Active) _tradeState = MRTradeState.ZONE_1_LIVE;
            }

            // Sync position state with actual fills
            if (Position.MarketPosition == MarketPosition.Flat)
            {
                _z1.Active = false; _z2.Active = false; _z3.Active = false;
                _z1.ExitPending = false; _z2.ExitPending = false; _z3.ExitPending = false;
                _tradeState = MRTradeState.IDLE;
                _staggerZ1Pending = false; _staggerZ2Pending = false;
                // ─── FIX 2: reset time stop on flat ───
                _timeStopArmed = false; _timeStopArmedBar = -1;
            }
        }

        // ═══════════════════════════════════════════════════════════════
        //  LOGGING
        // ═══════════════════════════════════════════════════════════════
        private void DrawVisuals(DeviationScore ds, double close, int ctMin, int forceMin)
        {
            if (_tpBuf34.Full && CurrentBar >= 40)
            {
                Values[0][0] = _trueMean;
                Values[1][0] = _upperBand1;
                Values[2][0] = _lowerBand1;
                Values[3][0] = _upperBand2;
                Values[4][0] = _lowerBand2;
                Values[5][0] = _upperBand3;
                Values[6][0] = _lowerBand3;
                Values[7][0] = _sessionVWAP;
                Values[8][0] = _rollingMean;
                if (CurrentBar % 5 == 0)
                {
                    Brush zBrush = Math.Abs(_zScore) >= 2.5 ? Brushes.Crimson
                                 : Math.Abs(_zScore) >= 2.0 ? Brushes.DarkOrange
                                 : Math.Abs(_zScore) >= Zone1ZScoreThreshold ? Brushes.Gold
                                 : Brushes.DimGray;
                    Draw.Text(this, "vZ" + CurrentBar, "z:" + _zScore.ToString("F1"),
                        0, Low[0] - _atr14[0] * 0.8, zBrush);
                }
            }
            if (_isSqueeze)
                BackBrushes[0] = _bgSqueeze;
            else if (_tradeState == MRTradeState.BLOCKED)
                BackBrushes[0] = _bgBlocked;
            else if (_tradeState == MRTradeState.COOLDOWN)
                BackBrushes[0] = _bgCooldown;
            else if (_tradeState != MRTradeState.IDLE)
                BackBrushes[0] = _bgZoneLive;
            else
                BackBrushes[0] = null;
            if (ds.IsValid && ds.Zone >= 1 && _tradeState == MRTradeState.IDLE
                && !_dailyLimitHit && !_sessionForceExitFired
                && ctMin < forceMin && ctMin < _p.SessionEndMinCT - 30)
            {
                bool dirOk = true;
                if (EnableLongOnly && ds.Direction != 1) dirOk = false;
                if (EnableShortOnly && ds.Direction != -1) dirOk = false;
                if (EnableVwapFilter && _inst == MRInstrument.LE
                    && ds.Direction == 1 && close > _priorVWAP && _priorVWAP > 0) dirOk = false;
                bool regimeOk = DisableRegimeFilters || _adx14[0] <= AdxBlockThreshold;
                if (regimeOk && !DisableRegimeFilters && _retBufHurst100.Full && _retBufHurst100.HurstExponent() > HurstBlockThreshold)
                    regimeOk = false;
                if (dirOk && regimeOk && !_z1.Active)
                {
                    double conf = _knnZone.SampleCount >= _knnMinSamples
                        ? _knnZone.QueryConfidence(BuildZoneFeatures(ds), 1) : 0.65;
                    double offset = _atr14[0] * 0.4;
                    if (conf >= KnnZ1MinConfidence)
                    {
                        if (ds.Direction == 1)
                        {
                            Draw.ArrowUp(this, "vE" + CurrentBar, true, 0, Low[0] - offset, Brushes.Lime);
                            Draw.Text(this, "vT" + CurrentBar, "Z" + ds.Zone + " LONG",
                                0, Low[0] - offset * 2, Brushes.Lime);
                        }
                        else
                        {
                            Draw.ArrowDown(this, "vE" + CurrentBar, true, 0, High[0] + offset, Brushes.OrangeRed);
                            Draw.Text(this, "vT" + CurrentBar, "Z" + ds.Zone + " SHORT",
                                0, High[0] + offset * 2, Brushes.OrangeRed);
                        }
                    }
                    else
                    {
                        double diamY = ds.Direction == 1 ? Low[0] - offset : High[0] + offset;
                        Draw.Diamond(this, "vD" + CurrentBar, true, 0, diamY, Brushes.Gold);
                        Draw.Text(this, "vC" + CurrentBar, "KNN:" + (conf * 100).ToString("F0") + "%",
                            0, ds.Direction == 1 ? Low[0] - offset * 2 : High[0] + offset * 2, Brushes.Gold);
                    }
                }
                else if (dirOk && !regimeOk && !_z1.Active)
                {
                    double markY = ds.Direction == 1 ? Low[0] - _atr14[0] * 0.4 : High[0] + _atr14[0] * 0.4;
                    Draw.Square(this, "vR" + CurrentBar, true, 0, markY, Brushes.DimGray);
                }
            }
            if (_z1.Active && !_timeStopArmed)
            {
                int barsHeld = CurrentBar - _z1.EntryBar;
                int barsToTS = _p.TimeStopBars - barsHeld;
                if (barsToTS > 0 && barsToTS <= 3)
                    Draw.Text(this, "vTS" + CurrentBar, "TS:" + barsToTS,
                        0, High[0] + _atr14[0] * 0.6, Brushes.Orange);
            }
            if (CurrentBar % 50 == 0 && _tpBuf34.Full)
            {
                Draw.Text(this, "lb3u" + CurrentBar, "Z3", 0, _upperBand3, Brushes.Crimson);
                Draw.Text(this, "lb3d" + CurrentBar, "Z3", 0, _lowerBand3, Brushes.Crimson);
                Draw.Text(this, "lb2u" + CurrentBar, "Z2", 0, _upperBand2, Brushes.DarkOrange);
                Draw.Text(this, "lb2d" + CurrentBar, "Z2", 0, _lowerBand2, Brushes.DarkOrange);
                Draw.Text(this, "lb1u" + CurrentBar, "Z1", 0, _upperBand1, Brushes.Gold);
                Draw.Text(this, "lb1d" + CurrentBar, "Z1", 0, _lowerBand1, Brushes.Gold);
            }
        }

        private void LogEvent(string evt, string detail, double price)
        {
            if (_log == null) return;
            try
            {
                _log.WriteLine(string.Format("{0},{1},{2:F4},{3},{4},{5},{6},{7:F4},{8}",
                    Time[0].ToString("yyyy-MM-dd HH:mm"), evt, _zScore, _currentZone,
                    _tradeState, _signalDir,
                    (_z1.Active?1:0)+(_z2.Active?2:0)+(_z3.Active?3:0),
                    price, detail));
                _log.Flush();
            }
            catch { }
        }

    }
    #endregion
}
