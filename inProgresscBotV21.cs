using System;
using System.Collections.Generic;
using System.IO;
using cAlgo.API;
using cAlgo.API.Internals;
using cAlgo.API.Collections;


namespace cAlgo.Robots;

[Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.FullAccess)]
public partial class HTFIRLtoERLTradeStrategyDetectorEngine : Robot
{
    private const string DataRootPath =
        @"D:\cTrader Data - (Local Storage)";

    private const string BotDataFolderName =
        "HTF IRL to ERL Trade Strategy Detector Engine Data - (Local Storage)";

    private string BotDataPath =>
        Path.Combine(DataRootPath, BotDataFolderName);

    private string FvgRegistryFilePath =>
        Path.Combine(BotDataPath, "fvg_registry.txt");

    private string FvgCheckpointFilePath =>
        Path.Combine(BotDataPath, "fvg_checkpoints.txt");

    private string TradeEntryFilePath =>
        Path.Combine(BotDataPath, "trade_entry_signals.txt");

    private string APlusTradeEntryFilePath =>
        Path.Combine(BotDataPath, "a_plus_trade_entry_signals.txt");
        
    private string PossibleCandidateFilePath =>
        Path.Combine(BotDataPath, "possible_candidate_signals.txt");

    // Stage 6: Persistent Email Queue Files.
    private string FvgEmailQueueFilePath =>
        Path.Combine(BotDataPath, "fvg_email_queue.txt");

    private string TradeEntryEmailQueueFilePath =>
        Path.Combine(BotDataPath, "trade_entry_email_queue.txt");

    private string APlusTradeEntryEmailQueueFilePath =>
        Path.Combine(BotDataPath, "a_plus_trade_entry_email_queue.txt");

    // cBot Data Storage Recovery Controls
    // Stage 5: Storage Recovery State.
    private bool _storageRecoveryFailed;
    private static readonly object _storageWriteLock = new object();
    private bool _isStopping;
    private bool _storageWriteFailed;
    private bool _recoverySignalRebuildPending;

    private bool _recoveryRegistrySavePending;
    private bool _recoveryBatchSignalRebuildPending;

    
    [Parameter("Watchlists (comma separated)", DefaultValue = "Famous FTMO Assets - (USD-Based Forex), Famous FTMO Assets - (Crosses Forex), Famous FTMO Assets - (Stocks Indices), Famous FTMO Assets - (Metals and Others)", Group = "Selected Watchlists")]
    public string WatchlistsInputs { get; set; }

    [Parameter("Email Sender", DefaultValue = "capricorntrades@gmail.com", Group = "User Email for Email Alerts")]
    public string EmailSender { get; set; }

    [Parameter("Email Receiver", DefaultValue = "capricorntrades@gmail.com", Group = "User Email for Email Alerts")]
    public string EmailReceiver { get; set; }

    [Parameter("Enable FVG Email Alerts", DefaultValue = true, Group = "FVG Email Alerts")]
    public bool EnableFvgEmailAlerts { get; set; }

    [Parameter("Enable Trade Entry Email Alerts", DefaultValue = true, Group = "Trade Entry Email Alerts")]
    public bool EnableTradeEntryEmailAlerts { get; set; }

    [Parameter("Enable A+ Trade Entry Email Alerts", DefaultValue = true, Group = "A+ High-Probable Trade Entry Email Alerts")]
    public bool EnableAPlusTradeEntryEmailAlerts { get; set; }

    [Parameter("Enable HTF FVG Price Alerts", DefaultValue = true, Group = "HTF FVG Price Alerts")]
    public bool EnableFvgPriceAlerts { get; set; }

    [Parameter("Enable Reconciliation", DefaultValue = true, Group = "FVG Reconciliation")]
    public bool EnableReconciliation { get; set; }

    [Parameter("Reconciliation Minutes", DefaultValue = 5, Group = "FVG Reconciliation")]
    public int ReconciliationMinutes { get; set; }

    [Parameter("Market Structure Pivot Length", DefaultValue = 2, MinValue = 1, Group = "Market Structure Detection")]
    public int MarketStructureLength { get; set; }

    private string emailBodyFooter = $"\n\n\n━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                                     $"   ℹ️  This email is sent by HTF IRL to ERL Trade Strategy Detector Engine - a custom cBot from cTrader.\n" + 
                                     $"━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n";

    
    public enum FvgDirection
    {
        Bullish,
        Bearish
    }

    public enum FvgLifecycleState
    {
        Active,
        Mitigated
    }

    public sealed class FvgFormation
    {
        public string SymbolName { get; init; }
        public TimeFrame TimeFrame { get; init; }
        public FvgDirection Direction { get; init; }

        // C1, C2 and C3 open times
        public DateTime FirstCandleOpenTime { get; init; }
        public DateTime MiddleCandleOpenTime { get; init; }
        public DateTime ThirdCandleOpenTime { get; init; }

        // C1, C2 and C3 close times
        public DateTime FirstCandleCloseTime { get; init; }
        public DateTime MiddleCandleCloseTime { get; init; }
        public DateTime ThirdCandleCloseTime { get; init; }

        // FVG boundaries
        public double LowerPrice { get; init; }
        public double UpperPrice { get; init; }
        public double ConsequentEncroachment =>
            (LowerPrice + UpperPrice) / 2.0;

        // C1/C3 prices useful for the dashboard later
        public double FirstCandleHigh { get; init; }
        public double FirstCandleLow { get; init; }
        public double ThirdCandleHigh { get; init; }
        public double ThirdCandleLow { get; init; }

        public string Key =>
            $"{SymbolName}|{TimeFrame.Name}|" +
            $"{ThirdCandleOpenTime.ToUniversalTime():O}|{Direction}";
    }

    public sealed class FvgRecord
    {
        public FvgFormation Formation { get; init; }

        public DateTime DetectedTime { get; init; }

        public bool IsActive { get; set; } = true;

        public FvgLifecycleState State { get; set; } =
            FvgLifecycleState.Active;

        public double ConsequentEncroachment =>
            (Formation.LowerPrice + Formation.UpperPrice) / 2.0;

        public DateTime? MitigationTime { get; set; }

        public double? MitigationPrice { get; set; }

        public string Key => Formation.Key;

        public bool PriceAlertTriggered { get; set; }

        public DateTime? PriceAlertTriggeredTime { get; set; }

        public long? PriceAlertId { get; set; }

        public double? TradeEntryTpTarget { get; set; }

        public bool TradeEntryTpTargetFrozen { get; set; }

        public bool TradeEntryTpTargetSwept { get; set; }

        public DateTime? TradeEntryTpTargetSweptTime { get; set; }

        // Independent historical Price Alert Recovery state.
        public DateTime? RecoveryConfirmationTime { get; set; }

        public DateTime? RecoveryScanCursor { get; set; }

        public double? RecoveryTradeEntryTpTarget { get; set; }

        public bool RecoveryTradeEntryTpTargetFrozen { get; set; }

        public bool RecoveryTradeEntryTpTargetSwept { get; set; }

        public DateTime? RecoveryTradeEntryTpTargetSweptTime { get; set; }
    }

    private readonly Dictionary<string, Bars> _barsBySeries =
        new Dictionary<string, Bars>();

    private readonly HashSet<string>
        _recoveryHistoryLoadsInProgress =
            new HashSet<string>();

    private readonly HashSet<string>
        _recoveryHistoryLoadsExhausted =
            new HashSet<string>();

    // Independent Market Structure state for every symbol/timeframe.
    private readonly Dictionary<string, MarketStructureBias>
        _marketStructureBySeries =
            new Dictionary<string, MarketStructureBias>();

    private sealed class MarketStructureBias
    {
        private readonly Bars _bars;
        private readonly int _length;

        private int _lastProcessedIndex = -1;

        private double _pivotHigh = double.NaN;
        private double _pivotLow = double.NaN;

        private double _previousPivotHigh = double.NaN;
        private double _previousPivotLow = double.NaN;

        private readonly List<DateTime> _processedBarTimes =
            new List<DateTime>();

        private readonly List<bool> _biasHistory =
            new List<bool>();

        private readonly List<DateTime?> _chochTimeHistory =
            new List<DateTime?>();

        private readonly List<bool?> _chochDirectionHistory =
            new List<bool?>();

        // The indicator starts bearish until a bullish CHoCH occurs.
        private bool _direction = false;

        public bool IsBullish => _direction;

        public DateTime? LastBullishChochTime { get; private set; }

        public DateTime? LastBearishChochTime { get; private set; }

        public DateTime? LastChochTime { get; private set; }

        public bool? LastChochWasBullish { get; private set; }

        public int LastProcessedIndex => _lastProcessedIndex;

        public void AdjustForLoadedHistory(int addedBars)
        {
            if (addedBars > 0 && _lastProcessedIndex >= 0)
                _lastProcessedIndex += addedBars;
        }

        // Class Constructor
        public MarketStructureBias(Bars bars, int length)
        {
            _bars = bars;
            _length = Math.Max(1, length);
        }

        private DateTime GetBarCloseTime(DateTime openTime)
        {
            if (_bars.TimeFrame == TimeFrame.Hour4)
                return openTime.AddHours(4);

            if (_bars.TimeFrame == TimeFrame.Daily)
                return openTime.AddDays(1);

            if (_bars.TimeFrame == TimeFrame.Weekly)
                return openTime.AddDays(7);

            if (_bars.TimeFrame == TimeFrame.Monthly)
                return openTime.AddMonths(1);

            throw new InvalidOperationException(
                $"Unsupported Market Structure timeframe: {_bars.TimeFrame.Name}");
        }

        // Used during startup and reconciliation.
        // The caller supplies the last confirmed closed-bar index.
        public void ProcessClosedBarsThrough(int lastClosedIndex)
        {
            if (_bars == null || _bars.Count == 0)
                return;

            int safeLastIndex =
                Math.Min(lastClosedIndex, _bars.Count - 1);

            for (int i = _lastProcessedIndex + 1;
                 i <= safeLastIndex;
                 i++)
            {
                ProcessBar(i);
                _lastProcessedIndex = i;
            }
        }

        private void ProcessBar(int index)
        {
            // Preserve the previous pivot values before updating.
            _previousPivotHigh = _pivotHigh;
            _previousPivotLow = _pivotLow;

            int candidateIndex = index - _length;

            if (candidateIndex >= _length)
            {
                double candidateHigh =
                    _bars.HighPrices[candidateIndex];

                bool validHigh = true;

                // Left-side pivot-high validation.
                for (int i = candidateIndex - _length;
                     i < candidateIndex;
                     i++)
                {
                    if (_bars.HighPrices[i] > candidateHigh)
                    {
                        validHigh = false;
                        break;
                    }
                }

                // Right-side pivot-high validation.
                if (validHigh)
                {
                    for (int i = candidateIndex + 1;
                         i <= index;
                         i++)
                    {
                        if (_bars.HighPrices[i] >= candidateHigh)
                        {
                            validHigh = false;
                            break;
                        }
                    }
                }

                if (validHigh)
                    _pivotHigh = candidateHigh;


                double candidateLow =
                    _bars.LowPrices[candidateIndex];

                bool validLow = true;

                // Left-side pivot-low validation.
                for (int i = candidateIndex - _length;
                     i < candidateIndex;
                     i++)
                {
                    if (_bars.LowPrices[i] < candidateLow)
                    {
                        validLow = false;
                        break;
                    }
                }

                // Right-side pivot-low validation.
                if (validLow)
                {
                    for (int i = candidateIndex + 1;
                         i <= index;
                         i++)
                    {
                        if (_bars.LowPrices[i] <= candidateLow)
                        {
                            validLow = false;
                            break;
                        }
                    }
                }

                if (validLow)
                    _pivotLow = candidateLow;
            }

            DateTime barCloseTime = GetBarCloseTime(_bars.OpenTimes[index]);

            // The first bar cannot produce a crossover,
            // but its initial bearish state must still be recorded.
            if (index == 0)
            {
                _processedBarTimes.Add(barCloseTime);

                _biasHistory.Add(_direction);

                _chochTimeHistory.Add(LastChochTime);

                _chochDirectionHistory.Add(LastChochWasBullish);

                return;
            }

            double close = _bars.ClosePrices[index];
            double previousClose = _bars.ClosePrices[index - 1];

            // Bullish CHoCH.
            if (!_direction &&
                !double.IsNaN(_pivotHigh) &&
                !double.IsNaN(_previousPivotHigh) &&
                close > _pivotHigh &&
                previousClose <= _previousPivotHigh)
            {
                _direction = true;

                LastBullishChochTime = barCloseTime;

                LastChochTime = barCloseTime;

                LastChochWasBullish = true;
            }
            // Bearish CHoCH.
            else if (_direction &&
                     !double.IsNaN(_pivotLow) &&
                     !double.IsNaN(_previousPivotLow) &&
                     close < _pivotLow &&
                     previousClose >= _previousPivotLow)
            {
                _direction = false;

                LastBearishChochTime = barCloseTime;

                LastChochTime = barCloseTime;

                LastChochWasBullish = false;
            }

            _processedBarTimes.Add(barCloseTime);

            _biasHistory.Add(_direction);

            _chochTimeHistory.Add(LastChochTime);

            _chochDirectionHistory.Add(LastChochWasBullish);
        }
        
        public bool TryGetStateAt(
            DateTime time,
            out bool isBullish,
            out DateTime? lastChochTime,
            out bool? lastChochWasBullish)
        {
            isBullish = false;
            lastChochTime = null;
            lastChochWasBullish = null;

            int foundIndex = -1;
            int low = 0;
            int high = _processedBarTimes.Count - 1;

            while (low <= high)
            {
                int mid = low + ((high - low) / 2);

                if (_processedBarTimes[mid] <= time)
                {
                    foundIndex = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            if (foundIndex < 0)
                return false;

            isBullish = _biasHistory[foundIndex];
            lastChochTime = _chochTimeHistory[foundIndex];
            lastChochWasBullish =
                _chochDirectionHistory[foundIndex];

            return true;
        }

    }

    private bool IsLtfMarketStructureEligible(
        FvgFormation ltfFvg)
    {
        if (ltfFvg == null)
            return false;

        if (ltfFvg.TimeFrame != TimeFrame.Daily &&
            ltfFvg.TimeFrame != TimeFrame.Hour4)
        {
            return false;
        }

        if (!TryGetMarketStructureState(
                ltfFvg.SymbolName,
                ltfFvg.TimeFrame,
                out MarketStructureBias state))
        {
            return false;
        }

        bool intendedBullish =
            ltfFvg.Direction == FvgDirection.Bullish;

        // Current LTF Market Structure bias must match the FVG direction
        if (state.IsBullish != intendedBullish)
            return false;

        if (!state.LastChochTime.HasValue ||
            !state.LastChochWasBullish.HasValue)
        {
            return false;
        }

        // The latest CHoCH must be in the intended direction
        if (state.LastChochWasBullish.Value != intendedBullish)
            return false;

        return true;
    }

    private DateTime GetTradeEntryTriggerTime(
        FvgFormation ltfFvg)
    {
        DateTime ltfCloseUtc =
            ltfFvg.ThirdCandleCloseTime.ToUniversalTime();

        if (TryGetMarketStructureState(
                ltfFvg.SymbolName,
                ltfFvg.TimeFrame,
                out MarketStructureBias state) &&
            state.LastChochTime.HasValue)
        {
            DateTime chochUtc =
                state.LastChochTime.Value.ToUniversalTime();

            if (chochUtc > ltfCloseUtc)
                return state.LastChochTime.Value;
        }

        return ltfFvg.ThirdCandleCloseTime;
    }

    public sealed class TradeEntrySignal
    {
        public string LtfFvgKey { get; init; }

        public string HtfFvgKey { get; init; }

        public DateTime TriggerTime { get; init; }

        // One TE per associated HTF FVG.
        public string Key => HtfFvgKey;
    }

    private readonly Dictionary<string, TradeEntrySignal>
        _tradeEntrySignals = new Dictionary<string, TradeEntrySignal>();

    public sealed class APlusTradeEntrySignal
    {
        public string LtfFvgKey { get; init; }
        public string HtfFvgKey { get; init; }
        public DateTime TriggerTime { get; init; }

        public string Key => HtfFvgKey;
    }

    private readonly Dictionary<string, APlusTradeEntrySignal>
        _aPlusTradeEntrySignals =
            new Dictionary<string, APlusTradeEntrySignal>();


    public sealed class PossibleCandidateSignal
    {
        public string LtfFvgKey { get; init; }

        public string HtfFvgKey { get; init; }

        public DateTime TriggerTime { get; init; }

        // One Possible Candidate per associated HTF FVG.
        public string Key => HtfFvgKey;
    }

    private readonly Dictionary<string, PossibleCandidateSignal>
    _possibleCandidateSignals =
        new Dictionary<string, PossibleCandidateSignal>();


    private readonly Dictionary<string, Button>
        _dashboardTradeEntryButtons =
            new Dictionary<string, Button>();

    private readonly Dictionary<string, Button>
        _dashboardPossibleCandidateButtons =
            new Dictionary<string, Button>();

    private readonly Dictionary<string, Button>
        _dashboardAPlusTradeEntryButtons =
            new Dictionary<string, Button>();

    private Window _tradeEntryDetailWindow;
    private TextBlock _tradeEntryDetailText;

    private Window _aPlusTradeEntryDetailWindow;
    private TextBlock _aPlusTradeEntryDetailText;

    private Window _possibleCandidateDetailWindow;
    private TextBlock _possibleCandidateDetailText;

    // -------------------------------------------------
    // COLLECTIVE TRADE ENTRY ALERT WINDOW
    // -------------------------------------------------

    private Window _tradeEntryAlertWindow;
    private TextBlock _tradeEntryAlertText;

    private Window _aPlusTradeEntryAlertWindow;
    private TextBlock _aPlusTradeEntryAlertText;

    private readonly Dictionary<string, TextBlock>
        _dashboardTradeEntryTpTexts =
            new Dictionary<string, TextBlock>();

    private static readonly TimeSpan DashboardErlSweptDuration =
        TimeSpan.FromHours(4);

    private readonly Dictionary<string, FvgRecord> _fvgRegistry =
        new Dictionary<string, FvgRecord>();

    // Performance index: all FVG records grouped by Symbol + TimeFrame.
    // The main _fvgRegistry remains the authoritative source.
    private readonly Dictionary<string, List<FvgRecord>>
        _fvgRecordsBySeries =
            new Dictionary<string, List<FvgRecord>>();

    // Maps each cTrader Price Alert ID to the FVG keys that own it.
    private readonly Dictionary<long, HashSet<string>>
        _fvgKeysByPriceAlertId =
            new Dictionary<long, HashSet<string>>();

    private readonly HashSet<string> _alertedFvgKeys =
        new HashSet<string>();

    private readonly Queue<string> _pendingPriceAlertFvgKeys =
        new Queue<string>();

    private readonly HashSet<string> _queuedPriceAlertFvgKeys =
        new HashSet<string>();
        
    private bool _fvgRegistrySavePending;

    // Batch registry writes during historical reconciliation only.
    private bool _isFvgRegistryBatching;
    private bool _fvgRegistryBatchSavePending;

    private const int PriceAlertsPerTimerCycle = 5;

    private readonly Dictionary<string, DateTime> _lastProcessedBarTimes =
        new Dictionary<string, DateTime>();

    // -------------------------------------------------
    // STAGE 65 DASHBOARD UI
    // -------------------------------------------------

    private StackPanel _fvgDashboard;

    private Grid _dashboardGrid;

    // Compact chart processing loader.
    private StackPanel _processingLoader;
    private ProgressBar _processingLoaderBar;
    private TextBlock _processingLoaderMessage;
    private TextBlock _processingLoaderStatus;


    private List<string> _dashboardWatchlistSymbols =
        new List<string>();

    private enum DashboardSortColumn
    {
        Symbol,
        Spread,

        // =========== Position Trading =========== 
        HTF_IRL_FVG_M1,
        HTF_IRL_FVG_Triggered_Alert_M1,
        HTF_Swing_ERL_TP_Target_M1,
        Bias_Alignment_M1_W1,
        Trapped_Orderflow_M1_W1,
        LTF_Trade_Entry_D1,
        LTF_Possible_Candidate_D1,
        LTF_APlus_High_Probable_Trade_Entry_D1,

        // =========== Swing Trading =========== 
        HTF_IRL_FVG_W1,
        HTF_IRL_FVG_Triggered_Alert_W1,
        HTF_Swing_ERL_TP_Target_W1,
        Bias_Alignment_W1_D1,
        Trapped_Orderflow_W1_D1,
        LTF_IRL_FVG_4H,
        LTF_Trade_Entry_4H,
        LTF_Possible_Candidate_4H,
        LTF_APlus_High_Probable_Trade_Entry_4H,

        // =========== Short-Term Swing Trading =========== 
        HTF_IRL_FVG_D1,
        HTF_IRL_FVG_Triggered_Alert_D1,
        HTF_Swing_ERL_TP_Target_D1,
        Bias_Alignment_D1_4H,
        Trapped_Orderflow_D1_4H,              
        LTF_Trade_Entry_4H_SS,
        LTF_Possible_Candidate_4H_SS,
        LTF_APlus_High_Probable_Trade_Entry_4H_SS,
    }

    private DashboardSortColumn _dashboardSortColumn =
        DashboardSortColumn.Symbol;

    private readonly Dictionary<string, TextBlock> _dashboardCells =
        new Dictionary<string, TextBlock>();

    private readonly Dictionary<string, Button> _dashboardFvgButtons =
        new Dictionary<string, Button>();

    // Main FVG direction text inside each Dashboard cell.
    private readonly Dictionary<string, TextBlock> _dashboardFvgMainTexts =
        new Dictionary<string, TextBlock>();

    // Small age/subtext shown at the bottom-right of each Dashboard cell.
    private readonly Dictionary<string, TextBlock> _dashboardFvgAgeTexts =
        new Dictionary<string, TextBlock>();

    // Latest triggered HTF alert for each Symbol + TimeFrame.
    private readonly Dictionary<string, FvgRecord>
        _latestTriggeredPriceAlertBySymbolAndTimeFrame =
            new Dictionary<string, FvgRecord>();

    // Dashboard alert cells keyed by Symbol + TimeFrame.
    private readonly Dictionary<string, TextBlock>
        _dashboardPriceAlertTexts =
            new Dictionary<string, TextBlock>();

    private string GetPriceAlertDashboardKey(
        string symbolName,
        TimeFrame timeFrame)
    {
        return $"{symbolName}|{timeFrame.Name}";
    }

    private readonly Dictionary<string, TextBlock>
        _dashboardSpreadTexts =
            new Dictionary<string, TextBlock>();

    private readonly Dictionary<string, Symbol>
        _dashboardSymbolCache =
            new Dictionary<string, Symbol>();

    private readonly Dictionary<string, TextBlock>
        _dashboardBiasAlignmentTexts =
            new Dictionary<string, TextBlock>();

    private readonly Dictionary<string, Button>
        _dashboardTrappedOrderflowTexts =
            new Dictionary<string, Button>();

    private Window _trappedOrderflowDetailWindow;
    private TextBlock _trappedOrderflowDetailText;
    private string _trappedOrderflowDetailSymbol;
    private TimeFrame _trappedOrderflowDetailTimeFrame;

    private sealed class TrappedOrderflowCacheEntry
    {
        public long DataVersion { get; set; }

        public bool HasValidPrimary { get; set; }

        public bool HasOpposingOverlap { get; set; }

        public string DisplayText { get; set; }
    }

    private readonly Dictionary<string, TrappedOrderflowCacheEntry>
        _trappedOrderflowCache =
            new Dictionary<string, TrappedOrderflowCacheEntry>();

    private long _trappedOrderflowDataVersion;

    // One Border per complete symbol row.
    private readonly Dictionary<string, Border> _dashboardRowBorders =
        new Dictionary<string, Border>();

    // Stores the actual FVG identity currently represented by each cell.
    // This is deliberately NOT just Bullish/Bearish/—.
    private readonly Dictionary<string, string> _dashboardPreviousFvgKeys =
        new Dictionary<string, string>();

    // Cells currently flashing because their FVG state/identity changed.
    private readonly Dictionary<string, DateTime> _dashboardCellFlashUntil =
        new Dictionary<string, DateTime>();

    private readonly Dictionary<string, bool> _dashboardCellFlashState =
        new Dictionary<string, bool>();

    private readonly Dictionary<string, Button> _dashboardSymbolButtons =
        new Dictionary<string, Button>();

    private const int DashboardCellFlashMilliseconds = 20000;

    private string _selectedDashboardSymbol;

    private TextBlock _dashboardTitle;
    private TextBlock _dashboardSubtitle;

    private Window _fvgInformationWindow;

    // -------------------------------------------------
    // COLLECTIVE FVG ALERT WINDOW
    // -------------------------------------------------

    private Window _fvgAlertWindow;

    private StackPanel _fvgAlertContent;

    private TextBlock _monthlyFvgAlertsText;
    private TextBlock _weeklyFvgAlertsText;
    private TextBlock _dailyFvgAlertsText;
    private TextBlock _fourHourFvgAlertsText;

    private readonly List<string> _pendingMonthlyFvgAlerts =
        new List<string>();

    private readonly List<string> _pendingWeeklyFvgAlerts =
        new List<string>();

    private readonly List<string> _pendingDailyFvgAlerts =
        new List<string>();

    private readonly List<string> _pendingFourHourFvgAlerts =
        new List<string>();


    private DateTime _lastDashboardUpdateTime =
        DateTime.MinValue;

    private const int DashboardUpdateIntervalSeconds = 120;

    // Spread is informational only.
    // Refresh it once every 15 seconds.
    private DateTime _lastDashboardSpreadUpdateTime =
        DateTime.MinValue;

    private int _dashboardSpreadUpdateIndex = 0;    
    private const int DashboardSpreadBatchSize = 5;

    private const int DashboardSpreadUpdateIntervalSeconds = 120;

    // -------------------------------------------------
    // STAGE 6: PERSISTENT EMAIL QUEUE RECORDS
    // -------------------------------------------------

    private enum EmailQueueStatus
    {
        Pending,
        Sending,
        Submitted,
        Failed,
        Cancelled,
        NeedsReview
    }

    private sealed class EmailQueueRecord
    {
        public string Key { get; set; }

        public EmailQueueStatus Status { get; set; }

        public int Attempts { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime UpdatedUtc { get; set; }

        // Base64-encoded email item data.
        // FVG and Trade Entry payloads will be decoded separately.
        public string Payload { get; set; }
    }

    // -------------------------------------------------
    // FVG EMAIL QUEUE STATE
    // -------------------------------------------------

    private readonly Queue<FvgFormation> _fvgEmailQueue =
        new Queue<FvgFormation>();

    private readonly Dictionary<string, EmailQueueRecord>
        _fvgEmailQueueRecords =
            new Dictionary<string, EmailQueueRecord>();

    // Prevent duplicate FVGs from entering the queue.
    private readonly HashSet<string> _queuedFvgEmailKeys =
        new HashSet<string>();

    // FVGs for which SendEmail() was accepted by the API
    // without throwing an exception.
    private readonly HashSet<string> _submittedFvgEmailKeys =
        new HashSet<string>();

    // FVGs for which SendEmail() threw an exception.
    // These remain retryable.
    private readonly HashSet<string> _failedFvgEmailKeys =
        new HashSet<string>();

    // Number of SendEmail() attempts made during this cBot session.
    private int _emailAttemptCount;

    // Number of successful API submissions.
    private int _emailSubmittedCount;

    // Number of synchronous SendEmail() failures.
    private int _emailFailedAttemptCount;

    // Maximum number of retries after a synchronous failure.
    private const int MaxEmailAttempts = 3;

    // How often the queue attempts another email.
    private const int EmailSendIntervalSeconds = 30;

    private DateTime _lastReconciliationTime = DateTime.MinValue;

    private DateTime _lastTradeEntryValidityCheck =
        DateTime.MinValue;

    private DateTime _lastPossibleCandidateValidityCheck =
        DateTime.MinValue;

    private static readonly TimeSpan TradeEntryValidityCheckInterval =
        TimeSpan.FromMinutes(1);

    private DateTime _lastEmailSendTime = DateTime.MinValue;

    private bool _startupCompleted;

    private bool _startupReconciliationInProgress;

    private int _totalFvgEmailsQueued;

    private int _lastLoggedPendingCount = -1;

    private bool _queueCompletionLogged;

    private readonly Dictionary<string, int> _emailAttemptsByFvg =
        new Dictionary<string, int>();

    private DateTime _lastRegistryStatusTime = DateTime.MinValue;

    private const int RegistryStatusIntervalMinutes = 30;

    private bool _fvgLifecycleRebuiltAfterStartup;

    // -------------------------------------------------
    // TRADE ENTRY EMAIL QUEUE STATE
    // -------------------------------------------------

    private readonly Queue<TradeEntrySignal>
        _tradeEntryEmailQueue =
            new Queue<TradeEntrySignal>();

    private readonly Dictionary<string, EmailQueueRecord>
        _tradeEntryEmailQueueRecords =
            new Dictionary<string, EmailQueueRecord>();

    private readonly HashSet<string>
        _queuedTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly HashSet<string>
        _submittedTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly HashSet<string>
        _failedTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly Dictionary<string, int>
        _tradeEntryEmailAttempts =
            new Dictionary<string, int>();

    private int _tradeEntryEmailAttemptCount;
    private int _tradeEntryEmailSubmittedCount;
    private int _tradeEntryEmailFailedAttemptCount;
    private int _totalTradeEntryEmailsQueued;

    private int _lastLoggedPendingTradeEntryEmailCount = -1;

    private bool _tradeEntryEmailQueueCompletionLogged;

    private DateTime _lastTradeEntryEmailSendTime =
        DateTime.MinValue;

    private const int MaxTradeEntryEmailAttempts = 3;

    private const int TradeEntryEmailSendIntervalSeconds = 30;



    // A+ HIGH-PROBABLE TRADE ENTRY EMAIL QUEUE STATE

    private readonly Queue<APlusTradeEntrySignal>
        _aPlusTradeEntryEmailQueue =
            new Queue<APlusTradeEntrySignal>();

    private readonly Dictionary<string, EmailQueueRecord>
        _aPlusTradeEntryEmailQueueRecords =
            new Dictionary<string, EmailQueueRecord>();

    private readonly HashSet<string>
        _queuedAPlusTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly HashSet<string>
        _submittedAPlusTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly HashSet<string>
        _failedAPlusTradeEntryEmailKeys =
            new HashSet<string>();

    private readonly Dictionary<string, int>
        _aPlusTradeEntryEmailAttempts =
            new Dictionary<string, int>();

    private int _aPlusTradeEntryEmailAttemptCount;
    private int _aPlusTradeEntryEmailSubmittedCount;
    private int _aPlusTradeEntryEmailFailedAttemptCount;
    private int _totalAPlusTradeEntryEmailsQueued;

    private int _lastLoggedPendingAPlusTradeEntryEmailCount = -1;

    private DateTime _lastAPlusTradeEntryEmailSendTime =
        DateTime.MinValue;

    private const int MaxAPlusTradeEntryEmailAttempts = 3;

    private const int APlusTradeEntryEmailSendIntervalSeconds = 30;

    // -------------------------------------------------
    // STARTUP HISTORICAL REBUILD LIMITS
    // -------------------------------------------------

    private const int StartupMonthlyBars = 120; // ~10 years
    private const int StartupWeeklyBars = 156;  // ~3 years
    private const int StartupDailyBars = 365;   // ~1 year
    private const int StartupHour4Bars = 540;   // ~90 days
    // private const int StartupHour1Bars = 2160;  // ~90 days



    protected override void OnStart()
    {
        Print("Custom FVG Detector Engine starting...");

        try
        {
            Directory.CreateDirectory(BotDataPath);
        }
        catch (Exception ex)
        {
            Print(
                $"FVG STORAGE FATAL | " +
                $"Path={BotDataPath} | " +
                $"Error={ex.Message}");

            Stop();
            return;
        }

        LoadFvgSeries();

        Print($"FVG: Loaded {_barsBySeries.Count} symbol/timeframe series.");

        Bars timeAuditBars = null;

        foreach (Bars candidate in _barsBySeries.Values)
        {
            if (candidate != null && candidate.Count > 0)
            {
                timeAuditBars = candidate;
                break;
            }
        }

        string barsOpenTimeKind = "Unavailable";

        if (timeAuditBars != null)
        {
            barsOpenTimeKind =
                timeAuditBars.OpenTimes[
                    timeAuditBars.Count - 1].Kind.ToString();
        }

        Print(
            "TIMEZONE AUDIT | " +
            "AlgoTimeZone=" + TimeZone.DisplayName + " | " +
            "Server.Time.Kind=" + Server.Time.Kind + " | " +
            "Server.TimeInUtc.Kind=" + Server.TimeInUtc.Kind + " | " +
            "Bars.OpenTimes.Kind=" + barsOpenTimeKind);

        InitializeMarketStructureEngines();

        LoadFvgRegistry();

        if (_storageRecoveryFailed)
        {
            Print(
                "STARTUP ABORTED | " +
                "FVG registry could not be safely recovered.");

            Stop();
            return;
        }

        // Recalculate all saved HTF targets using confirmed-closed wicks.
        InitializeMissingTradeEntryTpTargets();

        // Reconstruct LTF sweeps using the corrected target prices.
        RebuildHtfErlTargetSweepsFromLtfHistory();

        LoadTradeEntrySignals();

        LoadAPlusTradeEntrySignals();

        LoadPossibleCandidateSignals();

        if (_storageRecoveryFailed)
        {
            Print(
                "STARTUP ABORTED | " +
                "Trade Entry data could not be safely recovered.");

            Stop();
            return;
        }

        // Stage 6: Restore persistent email queue state.
        // This must happen before normal startup processing begins.
        LoadPersistentEmailQueues();

        EnsurePersistentEmailQueueFilesExist();

        if (_storageRecoveryFailed || _storageWriteFailed)
        {
            Print(
                "STARTUP ABORTED | " +
                "Persistent email queues could not be safely recovered.");

            Stop();
            return;
        }

        RemoveInvalidFvgRecordsFromRegistry();

        // Build the in-memory FVG lookup index after
        // registry loading and initial invalid-record cleanup.
        RebuildFvgRecordSeriesIndex();
        RebuildPriceAlertOwnershipIndex();

        RebuildLatestTriggeredPriceAlertCache();

        ProcessRecoveryForAllLoadedLtfBars();
        StartRecoveryHistoryLoading();


        EnsureFvgRegistryFileExists();

        LoadFvgCheckpoints();

        if (_storageRecoveryFailed)
        {
            Print(
                "STARTUP ABORTED | " +
                "FVG checkpoints could not be safely recovered.");

            Stop();
            return;
        }

        bool registryRecoveryRequired =
            _fvgRegistry.Count == 0 &&
            System.IO.File.Exists(FvgRegistryFilePath) &&
            new FileInfo(FvgRegistryFilePath).Length == 0;

        if (registryRecoveryRequired)
        {
            Print(
                $"FVG REGISTRY RECOVERY REQUIRED | " +
                $"Reason=Registry file is empty but checkpoints exist | " +
                $"Clearing checkpoints so historical FVG reconstruction can run.");

            _lastProcessedBarTimes.Clear();
        }

        InitializeMissingFvgCheckpoints();

        InitializeFvgDashboard();

        // Reconstruct both signal collections from the
        // current registry and corrected HTF target state.
        RebuildTradeEntrySignalsAfterLifecycleRevalidation();

        RebuildPossibleCandidateSignalsFromRegistry();


        _startupReconciliationInProgress = true;

        PriceAlerts.Triggered += OnFvgPriceAlertTriggered;

        Print(
            "FVG STARTUP RECONCILIATION MODE | " +
            "Recovered/missed candles will be registered without email alerts.");

        if (EnableReconciliation ||
            EnableFvgEmailAlerts ||
            EnableTradeEntryEmailAlerts ||
            EnableAPlusTradeEntryEmailAlerts ||
            EnableFvgPriceAlerts)
        {
            Timer.Start(1);

            Print("FVG / TRADE ENTRY: Stage 2 timer started.");
        }

        if (_storageWriteFailed)
        {
            Print(
                "STARTUP ABORTED | " +
                "One or more required storage writes failed.");

            Stop();
            return;
        }

        _startupCompleted = true;

        // Subscribe only after persistent registry and checkpoints
        // have been loaded and startup state has been initialized.
        foreach (Bars bars in _barsBySeries.Values)
        {
            if (bars == null)
                continue;

            bars.BarClosed += OnFvgBarsBarClosed;
            bars.HistoryLoaded += OnFvgBarsHistoryLoaded;
        }

        if (_recoverySignalRebuildPending)
        {
            _recoverySignalRebuildPending = false;

            RebuildTradeEntrySignalsAfterLifecycleRevalidation();
            RebuildPossibleCandidateSignalsFromRegistry();
        }

        RefreshRecoveryProcessingLoader();

        Print("FVG: Startup initialization completed.");

        Print(
            $"FVG EMAIL QUEUE READY | " +
            $"Total={_totalFvgEmailsQueued} | " +
            $"Submitted={_emailSubmittedCount} | " +
            $"Pending={_fvgEmailQueue.Count} | " +
            $"NeedsReview={_emailFailedAttemptCount}");

        Print(
            $"TRADE ENTRY EMAIL QUEUE READY | " +
            $"Total={_totalTradeEntryEmailsQueued} | " +
            $"Submitted={_tradeEntryEmailSubmittedCount} | " +
            $"Pending={_tradeEntryEmailQueue.Count} | " +
            $"NeedsReview={_tradeEntryEmailFailedAttemptCount}");

        Print(
            $"A+ TRADE ENTRY EMAIL QUEUE READY | " +
            $"Total={_totalAPlusTradeEntryEmailsQueued} | " +
            $"Submitted={_aPlusTradeEntryEmailSubmittedCount} | " +
            $"Pending={_aPlusTradeEntryEmailQueue.Count} | " +
            $"NeedsReview={_aPlusTradeEntryEmailFailedAttemptCount}");

        Print(
            $"FVG ENGINE READY | " +
            $"Series={_barsBySeries.Count} | " +
            $"Reconciliation={(EnableReconciliation ? "ON" : "OFF")} | " +
            $"EmailAlerts={(EnableFvgEmailAlerts ? "ON" : "OFF")} | " +
            $"PriceAlerts={(EnableFvgPriceAlerts ? "ON" : "OFF")}");
    }

    private void OnFvgPriceAlertTriggered(
        PriceAlertTriggeredEventArgs args)
    {
        if (_isStopping ||
            !EnableFvgPriceAlerts ||
            args == null ||
            args.PriceAlert == null)
        {
            return;
        }

        PriceAlert triggeredAlert =
            args.PriceAlert;

        FvgRecord triggeredRecord = null;

        if (_fvgKeysByPriceAlertId.TryGetValue(
                triggeredAlert.Id,
                out HashSet<string> ownerKeys))
        {
            foreach (string ownerKey in ownerKeys)
            {
                if (!_fvgRegistry.TryGetValue(
                        ownerKey,
                        out FvgRecord record))
                {
                    continue;
                }

                if (record == null ||
                    record.Formation == null ||
                    !record.IsActive ||
                    record.State != FvgLifecycleState.Active)
                {
                    continue;
                }

                triggeredRecord = record;
                break;
            }
        }

        if (triggeredRecord == null)
        {
            Print(
                $"FVG PRICE ALERT TRIGGER IGNORED | " +
                $"Reason=No registered FVG owns PriceAlertId | " +
                $"PriceAlertId={triggeredAlert.Id}");

            return;
        }

        FvgFormation fvg =
            triggeredRecord.Formation;

        if (!triggeredRecord.PriceAlertTriggeredTime.HasValue)
        {
            triggeredRecord.PriceAlertTriggeredTime =
                Server.Time;
        }

        triggeredRecord.PriceAlertTriggered = true;

        // If an older registry record has no target,
        // reconstruct it using only HTF candles confirmed
        // closed by the actual alert trigger time.
        if (!triggeredRecord.TradeEntryTpTarget.HasValue)
        {
            triggeredRecord.TradeEntryTpTarget =
                CalculateTradeEntryTpTarget(
                    fvg,
                    triggeredRecord.PriceAlertTriggeredTime);
        }

        // Freeze this individual FVG's target.
        triggeredRecord.TradeEntryTpTargetFrozen =
            triggeredRecord.TradeEntryTpTarget.HasValue;

        InvalidateTrappedOrderflowCache();

        string dashboardKey =
            GetPriceAlertDashboardKey(
                fvg.SymbolName,
                fvg.TimeFrame);

        if (!_latestTriggeredPriceAlertBySymbolAndTimeFrame.TryGetValue(
                dashboardKey,
                out FvgRecord existingRecord) ||
            !existingRecord.PriceAlertTriggeredTime.HasValue ||
            triggeredRecord.PriceAlertTriggeredTime.Value >
            existingRecord.PriceAlertTriggeredTime.Value)
        {
            _latestTriggeredPriceAlertBySymbolAndTimeFrame[
                dashboardKey] =
                triggeredRecord;
        }

        SaveFvgRegistry();

        // Refresh the Dashboard Immediately When a Deeper HTF FVG Is Tapped
        // so that when price taps through the upper FVG into the deeper FVG of the same Order Block leg, 
        // all Dashboard cells (IRL FVG, Trigger Alert, ERL TP Target, Trapped Orderflow, PC, TE, and A+) 
        // immediately switch to the deeper tapped FVG without waiting 120 seconds for the next timer refresh.
        UpdateFvgDashboard();


        if (!_storageWriteFailed)
        {
            // The authentic target now takes priority over recovery.
            // Revalidate existing Trade Entries immediately.
            RebuildTradeEntrySignalsAfterLifecycleRevalidation();

            // Preserve the existing Possible Candidate rules.
            RebuildPossibleCandidateSignalsFromRegistry();
        }

        if (_dashboardPriceAlertTexts.TryGetValue(
            dashboardKey,
            out TextBlock priceAlertText))
        {
            priceAlertText.Text =
                GetTriggeredPriceAlertDashboardText(
                    triggeredRecord);

            priceAlertText.ForegroundColor = triggeredRecord.Formation.Direction == FvgDirection.Bullish
                ? Color.FromHex("#089981")
                : Color.FromHex("#F23645");
                // Color.White;
        }

        DrawTriggeredFvgPriceLevel(
            fvg,
            triggeredAlert.Price);

        Print(
            $"FVG PRICE ALERT TRIGGERED | " +
            $"Symbol={fvg.SymbolName} | " +
            $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"Direction={GetDirectionLabel(fvg.Direction)} | " +
            $"FVG={fvg.Key} | " +
            $"Price={triggeredAlert.Price} | " +
            $"PriceAlertId={triggeredAlert.Id}");
    }
        
    private double? CalculateTradeEntryTpTarget(
        FvgFormation fvg,
        DateTime? upToTime = null)
    {
        if (fvg == null)
            return null;

        string seriesKey =
            GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(
                seriesKey,
                out Bars bars) ||
            bars == null ||
            bars.Count < 3)
        {
            return null;
        }

        // int lastClosedIndex = bars.Count - 2;
        int lastClosedIndex = bars.Count - 1;
        DateTime nowUtc = Server.Time.ToUniversalTime();

        DateTime c2OpenUtc =
            fvg.MiddleCandleOpenTime.ToUniversalTime();

        DateTime c3OpenUtc =
            fvg.ThirdCandleOpenTime.ToUniversalTime();

        DateTime? cutoffUtc =
            upToTime.HasValue
                ? upToTime.Value.ToUniversalTime()
                : (DateTime?)null;

        int c2Index = -1;
        int c3Index = -1;

        // Locate the exact C2 and C3 candles.
        for (int i = 0; i <= lastClosedIndex; i++)
        {
            DateTime candleOpenUtc =
                bars.OpenTimes[i].ToUniversalTime();

            if (candleOpenUtc == c2OpenUtc)
                c2Index = i;

            if (candleOpenUtc == c3OpenUtc)
                c3Index = i;

            if (c2Index >= 0 && c3Index >= 0)
                break;
        }

        // Both formation candles must be available and closed.
        if (c2Index < 0 ||
            c3Index < 0 ||
            c2Index >= c3Index ||
            c3Index > lastClosedIndex)
        {
            return null;
        }

        DateTime c3CloseUtc =
            GetCandleCloseTime(
                bars.OpenTimes[c3Index],
                fvg.TimeFrame).ToUniversalTime();

        // Never use a candle that has not closed yet, or that closed after cutoffUtc.
        // A historical target cannot use information
        // that was not available at its cutoff time.
        if (c3CloseUtc > nowUtc ||
            (cutoffUtc.HasValue && c3CloseUtc > cutoffUtc.Value))
        {
            return null;
        }

        double extreme =
            fvg.Direction == FvgDirection.Bullish
                ? double.MinValue
                : double.MaxValue;

        bool found = false;

        // Start with C2 and C3, then include every
        // subsequently completed HTF candle.
        for (int i = c2Index; i <= lastClosedIndex; i++)
        {
            DateTime candleCloseUtc =
                GetCandleCloseTime(
                    bars.OpenTimes[i],
                    fvg.TimeFrame).ToUniversalTime();

            if (candleCloseUtc > nowUtc)
                continue;

            if (cutoffUtc.HasValue && candleCloseUtc > cutoffUtc.Value)
            {
                continue;
            }

            double candidate =
                fvg.Direction == FvgDirection.Bullish
                    ? bars.HighPrices[i]
                    : bars.LowPrices[i];

            if (!found ||
                (fvg.Direction == FvgDirection.Bullish &&
                 candidate > extreme) ||
                (fvg.Direction == FvgDirection.Bearish &&
                 candidate < extreme))
            {
                extreme = candidate;
                found = true;
            }
        }

        return found ? extreme : (double?)null;
    }

    private double? CalculateTrappedOrderflowBodyExtreme(
        FvgFormation fvg,
        DateTime? upToTime = null)
    {
        if (fvg == null)
            return null;

        string seriesKey =
            GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(
                seriesKey,
                out Bars bars) ||
            bars == null ||
            bars.Count < 3)
        {
            return null;
        }

        // int lastClosedIndex = bars.Count - 2;
        int lastClosedIndex = bars.Count - 1;
        DateTime nowUtc = Server.Time.ToUniversalTime();

        DateTime c2OpenUtc =
            fvg.MiddleCandleOpenTime.ToUniversalTime();

        DateTime c3OpenUtc =
            fvg.ThirdCandleOpenTime.ToUniversalTime();

        DateTime? cutoffUtc =
            upToTime.HasValue
                ? upToTime.Value.ToUniversalTime()
                : (DateTime?)null;

        int c2Index = -1;
        int c3Index = -1;

        for (int i = 0; i <= lastClosedIndex; i++)
        {
            DateTime candleOpenUtc =
                bars.OpenTimes[i].ToUniversalTime();

            if (candleOpenUtc == c2OpenUtc)
                c2Index = i;

            if (candleOpenUtc == c3OpenUtc)
                c3Index = i;

            if (c2Index >= 0 && c3Index >= 0)
                break;
        }

        if (c2Index < 0 ||
            c3Index < 0 ||
            c2Index >= c3Index ||
            c3Index > lastClosedIndex)
        {
            return null;
        }

        DateTime c3CloseUtc =
            GetCandleCloseTime(
                bars.OpenTimes[c3Index],
                fvg.TimeFrame).ToUniversalTime();

        if ((cutoffUtc.HasValue && c3CloseUtc > cutoffUtc.Value) ||
            c3CloseUtc > nowUtc)
        {
            return null;
        }

        double extreme =
            fvg.Direction == FvgDirection.Bullish
                ? double.MinValue
                : double.MaxValue;

        bool found = false;

        for (int i = c2Index; i <= lastClosedIndex; i++)
        {
            DateTime candleCloseUtc =
                GetCandleCloseTime(
                    bars.OpenTimes[i],
                    fvg.TimeFrame).ToUniversalTime();

            if (candleCloseUtc > nowUtc)
                continue;

            if (cutoffUtc.HasValue && candleCloseUtc > cutoffUtc.Value)
            {
                continue;
            }

            double candleBodyExtreme =
                fvg.Direction == FvgDirection.Bullish
                    ? Math.Max(
                        bars.OpenPrices[i],
                        bars.ClosePrices[i])
                    : Math.Min(
                        bars.OpenPrices[i],
                        bars.ClosePrices[i]);

            if (!found ||
                (fvg.Direction == FvgDirection.Bullish &&
                 candleBodyExtreme > extreme) ||
                (fvg.Direction == FvgDirection.Bearish &&
                 candleBodyExtreme < extreme))
            {
                extreme = candleBodyExtreme;
                found = true;
            }
        }

        return found ? extreme : (double?)null;
    }
   
    private bool UpdateHtfSwingErlTarget(
        FvgRecord record,
        int closedCandleIndex)
    {
        if (record == null ||
            record.Formation == null ||
            !record.IsActive ||
            record.State != FvgLifecycleState.Active ||
            record.PriceAlertTriggered ||
            record.TradeEntryTpTargetFrozen ||
            record.RecoveryConfirmationTime.HasValue ||
            record.RecoveryTradeEntryTpTargetFrozen)
        {
            return false;
        }

        FvgFormation fvg = record.Formation;

        if (fvg.TimeFrame != TimeFrame.Monthly &&
            fvg.TimeFrame != TimeFrame.Weekly &&
            fvg.TimeFrame != TimeFrame.Daily)
        {
            return false;
        }

        string seriesKey =
            GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(
                seriesKey,
                out Bars bars) ||
            bars == null ||
            closedCandleIndex < 0 ||
            closedCandleIndex >= bars.Count - 1)
        {
            return false;
        }

        DateTime candleOpen =
            bars.OpenTimes[closedCandleIndex];

        // Only candles after C3 can extend the target.
        if (candleOpen.ToUniversalTime() <=
            fvg.ThirdCandleOpenTime.ToUniversalTime())
        {
            return false;
        }

        // Refresh the independent Trapped Orderflow body extreme
        // whenever another eligible HTF candle has confirmed closed.
        InvalidateTrappedOrderflowCache();

        DateTime candleClose =
            GetCandleCloseTime(candleOpen, fvg.TimeFrame);

        // If the initial C2/C3 target is still unavailable,
        // retry reconstruction through this completed candle.
        if (!record.TradeEntryTpTarget.HasValue)
        {
            double? reconstructedTarget =
                CalculateTradeEntryTpTarget(
                    fvg,
                    candleClose);

            if (!reconstructedTarget.HasValue)
                return false;

            record.TradeEntryTpTarget =
                reconstructedTarget.Value;

            InvalidateTrappedOrderflowCache();
            return true;
        }

        // Extend only when a more extreme HTF wick appears.
        double candleExtreme =
            fvg.Direction == FvgDirection.Bullish
                ? bars.HighPrices[closedCandleIndex]
                : bars.LowPrices[closedCandleIndex];

        bool newExtreme =
            (fvg.Direction == FvgDirection.Bullish &&
             candleExtreme > record.TradeEntryTpTarget.Value) ||
            (fvg.Direction == FvgDirection.Bearish &&
             candleExtreme < record.TradeEntryTpTarget.Value);

        if (!newExtreme)
            return false;

        record.TradeEntryTpTarget =
            candleExtreme;

        InvalidateTrappedOrderflowCache();

        return true;
    }

    private bool TryGetAssociatedLtfTimeFrame(
        TimeFrame htfTimeFrame,
        out TimeFrame ltfTimeFrame)
    {
        if (htfTimeFrame == TimeFrame.Monthly)
        {
            ltfTimeFrame = TimeFrame.Daily;
            return true;
        }

        if (htfTimeFrame == TimeFrame.Weekly)
        {
            ltfTimeFrame = TimeFrame.Hour4;
            return true;
        }

        if (htfTimeFrame == TimeFrame.Daily)
        {
            ltfTimeFrame = TimeFrame.Hour4;
            return true;
        }

        ltfTimeFrame = TimeFrame.Daily;
        return false;
    }

    private bool UpdateHtfErlTargetSweepFromLtfCandle(
        FvgRecord record,
        Bars ltfBars,
        int closedCandleIndex)
    {
        if (record == null ||
            record.Formation == null ||
            ltfBars == null ||
            !record.PriceAlertTriggered ||
            !record.PriceAlertTriggeredTime.HasValue ||
            !record.TradeEntryTpTargetFrozen ||
            !record.TradeEntryTpTarget.HasValue ||
            record.TradeEntryTpTargetSwept)
        {
            return false;
        }

        FvgFormation htfFvg =
            record.Formation;

        if (!TryGetAssociatedLtfTimeFrame(
                htfFvg.TimeFrame,
                out TimeFrame requiredLtfTimeFrame))
        {
            return false;
        }

        if (ltfBars.TimeFrame != requiredLtfTimeFrame ||
            !string.Equals(
                ltfBars.SymbolName,
                htfFvg.SymbolName,
                StringComparison.Ordinal))
        {
            return false;
        }

        if (closedCandleIndex < 0 ||
            closedCandleIndex >= ltfBars.Count)
        {
            return false;
        }

        DateTime ltfCandleOpen =
            ltfBars.OpenTimes[closedCandleIndex];

        // Exclude the LTF candle that was already forming
        // when the HTF price alert triggered.
        if (ltfCandleOpen.ToUniversalTime() <=
            record.PriceAlertTriggeredTime.Value.ToUniversalTime())
        {
            return false;
        }

        double target =
            record.TradeEntryTpTarget.Value;

        bool swept =
            htfFvg.Direction == FvgDirection.Bullish
                ? ltfBars.HighPrices[closedCandleIndex] >= target
                : ltfBars.LowPrices[closedCandleIndex] <= target;

        if (!swept)
            return false;

        // Permanently record the sweep for this individual HTF FVG.
        record.TradeEntryTpTargetSwept = true;

        record.TradeEntryTpTargetSweptTime =
            GetCandleCloseTime(
                ltfCandleOpen,
                ltfBars.TimeFrame);

        Print(
            $"HTF SWING ERL SWEPT BY LTF | " +
            $"Symbol={htfFvg.SymbolName} | " +
            $"HTF={htfFvg.TimeFrame.Name} | " +
            $"LTF={ltfBars.TimeFrame.Name} | " +
            $"Direction={htfFvg.Direction} | " +
            $"Target={target} | " +
            $"HTF FVG={htfFvg.Key} | " +
            $"LTF Candle={ltfCandleOpen:yyyy-MM-dd HH:mm:ss} | " +
            $"SweptTime={record.TradeEntryTpTargetSweptTime:yyyy-MM-dd HH:mm:ss}");

        return true;
    }

    private bool ProcessHtfErlTargetSweepsForClosedLtfCandle(
        Bars ltfBars,
        int closedCandleIndex)
    {
        if (ltfBars == null)
            return false;

        TimeFrame[] candidateHtfs = GetMappedHtfTimeFrames(ltfBars.TimeFrame);
        
        if (candidateHtfs.Length == 0)
            return false;

        bool registryChanged = false;

        foreach (TimeFrame requiredHtfTimeFrame in candidateHtfs)
        {
            string htfSeriesKey =
                GetSeriesKey(
                    ltfBars.SymbolName,
                    requiredHtfTimeFrame);

            if (!_fvgRecordsBySeries.TryGetValue(
                    htfSeriesKey,
                    out List<FvgRecord> records))
            {
                continue;
            }

            foreach (FvgRecord record in records)
            {
                if (record == null ||
                    record.Formation == null)
                {
                    continue;
                }

                if (UpdateHtfErlTargetSweepFromLtfCandle(
                        record,
                        ltfBars,
                        closedCandleIndex))
                {
                    registryChanged = true;
                }
            }
        }

        return registryChanged;
    }

    private void RebuildHtfErlTargetSweepsFromLtfHistory()
    {
        bool registryChanged = false;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null ||
                !record.PriceAlertTriggered ||
                !record.PriceAlertTriggeredTime.HasValue ||
                !record.TradeEntryTpTargetFrozen ||
                !record.TradeEntryTpTarget.HasValue ||
                record.TradeEntryTpTargetSwept)
            {
                continue;
            }

            FvgFormation htfFvg =
                record.Formation;

            if (!TryGetAssociatedLtfTimeFrame(
                    htfFvg.TimeFrame,
                    out TimeFrame ltfTimeFrame))
            {
                continue;
            }

            string ltfSeriesKey =
                GetSeriesKey(
                    htfFvg.SymbolName,
                    ltfTimeFrame);

            if (!_barsBySeries.TryGetValue(
                    ltfSeriesKey,
                    out Bars ltfBars) ||
                ltfBars == null ||
                ltfBars.Count < 2)
            {
                continue;
            }

            // In a normal Bars collection, Count - 1
            // may be the currently forming candle.
            int lastClosedIndex =
                ltfBars.Count - 2;

            for (int i = 0; i <= lastClosedIndex; i++)
            {
                if (UpdateHtfErlTargetSweepFromLtfCandle(
                        record,
                        ltfBars,
                        i))
                {
                    registryChanged = true;
                    break;
                }
            }
        }

        if (registryChanged)
            SaveFvgRegistry();

        Print(
            $"HTF ERL LTF SWEEP RECONSTRUCTION COMPLETE | " +
            $"RegistryChanged={registryChanged}");
    }

    private bool IsTradeEntryTpTargetStillValid(
        FvgRecord record,
        DateTime ltfTriggerTime)
    {
        if (record == null ||
            record.Formation == null ||
            !record.IsActive ||
            record.State != FvgLifecycleState.Active ||
            !record.PriceAlertTriggered ||
            !record.TradeEntryTpTargetFrozen ||
            !record.TradeEntryTpTarget.HasValue)
        {
            return false;
        }

        if (record.TradeEntryTpTargetSwept)
        {
            if (!record.TradeEntryTpTargetSweptTime.HasValue)
                return false;

            if (record.TradeEntryTpTargetSweptTime.Value.ToUniversalTime() <=
                ltfTriggerTime.ToUniversalTime())
            {
                return false;
            }
        }

        return true;
    }

    private bool IsHtfConfirmationTargetValidForLtf(
        FvgRecord record,
        DateTime ltfTriggerTime,
        bool isPossibleCandidate)
    {
        if (record == null ||
            record.Formation == null ||
            !record.IsActive ||
            record.State != FvgLifecycleState.Active)
        {
            return false;
        }

        // Authentic trigger/target takes priority when fully available.
        bool hasAuthenticTarget =
            record.PriceAlertTriggered &&
            record.TradeEntryTpTargetFrozen &&
            record.TradeEntryTpTarget.HasValue;

        if (hasAuthenticTarget)
        {

            if (isPossibleCandidate &&
                (record.TradeEntryTpTargetSwept ||
                 record.TradeEntryTpTargetSweptTime.HasValue))
            {
                return false;
            }

            // Possible Candidates deliberately do not require
            // PriceAlertTriggeredTime.
            return IsTradeEntryTpTargetStillValid(
                record,
                ltfTriggerTime);
        }

        // Otherwise use the independent recovered confirmation/target.
        if (!record.RecoveryConfirmationTime.HasValue ||
            !record.RecoveryTradeEntryTpTargetFrozen ||
            !record.RecoveryTradeEntryTpTarget.HasValue)
        {
            return false;
        }

        // An LTF FVG formed at or before recovery confirmation
        // cannot qualify.
        if (ltfTriggerTime.ToUniversalTime() <=
            record.RecoveryConfirmationTime.Value.ToUniversalTime())
        {
            return false;
        }

        // Possible Candidates are invalid after any recovered target sweep.
        if (isPossibleCandidate &&
            (record.RecoveryTradeEntryTpTargetSwept ||
             record.RecoveryTradeEntryTpTargetSweptTime.HasValue))
        {
            return false;
        }

        // For Trade Entry, a sweep before or at the LTF trigger
        // invalidates the target. A later sweep is handled by
        // the currently-actionable check.
        if (!isPossibleCandidate &&
            record.RecoveryTradeEntryTpTargetSwept)
        {
            if (!record.RecoveryTradeEntryTpTargetSweptTime.HasValue ||
                record.RecoveryTradeEntryTpTargetSweptTime.Value.ToUniversalTime() <=
                ltfTriggerTime.ToUniversalTime())
            {
                return false;
            }
        }

        return true;
    }

    private void DrawTriggeredFvgPriceLevel(
        FvgFormation fvg,
        double triggeredPrice)
    {
        if (fvg == null)
            return;

        // A normal cBot can draw only on the chart
        // on which this cBot instance is running.
        if (!string.Equals(
                Chart.SymbolName,
                fvg.SymbolName,
                StringComparison.Ordinal) ||
            Chart.TimeFrame != fvg.TimeFrame)
        {
            Print(
                $"FVG TRIGGER LINE SKIPPED | " +
                $"Target={fvg.SymbolName} " +
                $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"CurrentChart={Chart.SymbolName} " +
                $"{GetTimeframeLabel(Chart.TimeFrame)} | " +
                $"Reason=Target chart is not the cBot chart.");

            return;
        }

        Symbol symbol =
            Symbols.GetSymbol(fvg.SymbolName);

        if (symbol == null)
            return;

        double precisePrice =
            Math.Round(
                triggeredPrice,
                symbol.Digits);

        string priceKey =
            precisePrice.ToString(
                $"F{symbol.Digits}",
                System.Globalization.CultureInfo.InvariantCulture);

        // One line per Symbol + TimeFrame + exact Price.
        //
        // Therefore:
        // Monthly EURUSD 1.14020
        // Weekly  EURUSD 1.14020
        //
        // are separate lines because their timeframes differ.
        //
        // But two alerts that resolve to the exact same
        // Symbol + TimeFrame + Price share one line.
        string lineName =
            $"FVG_TRIGGER_LEVEL|{fvg.SymbolName}|{fvg.TimeFrame.Name}|{priceKey}";

        string textName =
            $"{lineName}|LABEL";

        ChartObject existingLine =
            Chart.FindObject(lineName);

        ChartHorizontalLine horizontalLine;

        if (existingLine is ChartHorizontalLine existingHorizontalLine)
        {
            horizontalLine =
                existingHorizontalLine;
        }
        else
        {
            horizontalLine =
                Chart.DrawHorizontalLine(
                    lineName,
                    precisePrice,
                    Color.Yellow,
                    3,
                    LineStyle.Solid);

            // Keep the line on the chart after the cBot stops
            // so you can manually remove it later.
            horizontalLine.IsInteractive = true;
            horizontalLine.IsLocked = true;
        }

        horizontalLine.Y =
            precisePrice;

        horizontalLine.Color =
            Color.Yellow;

        horizontalLine.Thickness =
            3;

        horizontalLine.LineStyle =
            LineStyle.Solid;

        // -------------------------------------------------
        // Price Alert label
        // -------------------------------------------------

        ChartObject existingText =
            Chart.FindObject(textName);

        ChartText label;

        if (existingText is ChartText existingChartText)
        {
            label =
                existingChartText;
        }
        else
        {
            int labelBarIndex =
                Math.Max(
                    0,
                    Chart.LastVisibleBarIndex - 1);

            label =
                Chart.DrawText(
                    textName,
                    "🔔 Price Alert",
                    labelBarIndex,
                    precisePrice,
                    Color.Yellow);

            label.IsInteractive = true;
            label.IsLocked = true;
        }

        label.Text =
            "🔔 Price Alert";

        label.Y =
            precisePrice;

        label.Color =
            Color.Yellow;

        label.FontSize =
            13;

        label.IsBold =
            true;

        label.HorizontalAlignment =
            HorizontalAlignment.Right;

        label.VerticalAlignment =
            VerticalAlignment.Center;

        // Small visual gap from the extreme right edge.
        label.Time =
            Chart.Bars.OpenTimes[
                Math.Max(
                    0,
                    Chart.LastVisibleBarIndex - 1)];

        Print(
            $"FVG TRIGGER LEVEL DRAWN | " +
            $"Symbol={fvg.SymbolName} | " +
            $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"Price={priceKey} | " +
            $"LineName={lineName}");
    }

    protected override void OnTick()
    {
        // Intentionally empty.
        //
        // FVG logic must never use the live candle/tick.
        // FVG formation and mitigation are processed only
        // from closed candles.
    }

    protected override void OnTimer()
    {
        if (_isStopping || !_startupCompleted)
            return;

        DateTime timerStartedUtc = DateTime.UtcNow;

        // -------------------------------------------------
        // 1. Reconciliation safety mechanism
        // -------------------------------------------------

        if (EnableReconciliation)
        {
            if (Server.Time - _lastReconciliationTime >=
                TimeSpan.FromMinutes(Math.Max(1, ReconciliationMinutes)))
            {
                _lastReconciliationTime = Server.Time;


                var sectionWatch2 = System.Diagnostics.Stopwatch.StartNew();

                ReconcileClosedBars();

                LogSlowTimerSection("Reconciliation", sectionWatch2);
                
            }
        }

        // -------------------------------------------------
        // 2. FVG registry status
        // -------------------------------------------------

        var sectionWatch3 = System.Diagnostics.Stopwatch.StartNew();

        ProcessFvgRegistryStatus();

        LogSlowTimerSection("RegistryStatus", sectionWatch3);

        // -------------------------------------------------
        // 3. Stage 65 dashboard
        // -------------------------------------------------



        var sectionWatch4 = System.Diagnostics.Stopwatch.StartNew();

        ProcessFvgDashboard();

        LogSlowTimerSection("Dashboard", sectionWatch4);




        var sectionWatch5 = System.Diagnostics.Stopwatch.StartNew();

        if (Server.Time - _lastDashboardSpreadUpdateTime >=
            TimeSpan.FromSeconds(
                DashboardSpreadUpdateIntervalSeconds))
        {
            _lastDashboardSpreadUpdateTime = Server.Time;

            UpdateDashboardSpreadValues();
        }

        LogSlowTimerSection("SpreadUpdate", sectionWatch5);




        var sectionWatch6 = System.Diagnostics.Stopwatch.StartNew();

        ProcessScheduledTradeEntryValidityChecks();

        LogSlowTimerSection("TradeEntryChecks", sectionWatch6);

        

        var sectionWatch7 = System.Diagnostics.Stopwatch.StartNew();

        ProcessScheduledPossibleCandidateValidityChecks();

        LogSlowTimerSection("CandidateChecks", sectionWatch7);



        // Remove expired cell flashes.
        ProcessDashboardCellFlashes();

        // -------------------------------------------------
        // 4. Incremental FVG price-alert creation
        // -------------------------------------------------

        DateTime priceAlertStartUtc = DateTime.UtcNow;
        int pendingAlertsBefore = _pendingPriceAlertFvgKeys.Count;


        var sectionWatch8 = System.Diagnostics.Stopwatch.StartNew();

        ProcessQueuedPriceAlerts();

        LogSlowTimerSection("PriceAlertQueue", sectionWatch8);

        

        double priceAlertDuration =
            (DateTime.UtcNow - priceAlertStartUtc).TotalSeconds;

        if (priceAlertDuration >= 0.5)
        {
            Print(
                $"SLOW PRICE ALERT QUEUE | " +
                $"Duration={priceAlertDuration:F2}s | " +
                $"PendingBefore={pendingAlertsBefore} | " +
                $"PendingAfter={_pendingPriceAlertFvgKeys.Count}");
        }

        // -------------------------------------------------
        // 5. Sequential FVG email queue
        // -------------------------------------------------

        
        var sectionWatch9 = System.Diagnostics.Stopwatch.StartNew();

        ProcessFvgEmailQueue();

        LogSlowTimerSection("FvgEmailQueue", sectionWatch9);

        // -------------------------------------------------
        // 6. Sequential Trade Entry email queue
        // -------------------------------------------------

        
        var sectionWatch10 = System.Diagnostics.Stopwatch.StartNew();

        ProcessTradeEntryEmailQueue();

        LogSlowTimerSection("TradeEntryEmailQueue", sectionWatch10);



        var sectionWatch11 = System.Diagnostics.Stopwatch.StartNew();

        ProcessAPlusTradeEntryEmailQueue();

        LogSlowTimerSection("APlusTradeEntryEmailQueue", sectionWatch11);



        TimeSpan timerDuration =
            DateTime.UtcNow - timerStartedUtc;

        if (timerDuration >= TimeSpan.FromSeconds(2))
        {
            Print(
                $"SLOW TIMER CALLBACK | " +
                $"Duration={timerDuration.TotalSeconds:F2}s");
        }
    }

    private int GetStartupHistoricalBars(TimeFrame timeFrame)
    {
        if (timeFrame == TimeFrame.Monthly)
            return StartupMonthlyBars;

        if (timeFrame == TimeFrame.Weekly)
            return StartupWeeklyBars;

        if (timeFrame == TimeFrame.Daily)
            return StartupDailyBars;

        if (timeFrame == TimeFrame.Hour4)
            return StartupHour4Bars;

        return 0;
    }

    private void ReconcileClosedBars()
    {
        bool anyClosedBarsProcessed = false;

        _isFvgRegistryBatching = true;

        try
        {
            foreach (KeyValuePair<string, Bars> series
                     in _barsBySeries)
            {
                Bars bars = series.Value;

                try
                {
                    if (bars == null || bars.Count < 3)
                        continue;

                    int lastClosedIndex =
                        GetReconciliationClosedBarIndex(bars);

                    if (lastClosedIndex < 2 ||
                        lastClosedIndex >= bars.Count)
                    {
                        continue;
                    }

                    // Recover any Market Structure bars missed while the
                    // cBot was stopped or a BarClosed event was not processed.
                    if (_marketStructureBySeries.TryGetValue(
                            series.Key,
                            out MarketStructureBias marketStructure))
                    {
                        marketStructure.ProcessClosedBarsThrough(
                            lastClosedIndex);
                    }

                    string seriesKey = series.Key;

                    bool isHistoricalRebuild =
                        !_lastProcessedBarTimes.ContainsKey(seriesKey);

                    int startIndex;

                    if (isHistoricalRebuild)
                    {
                        int startupLookback =
                            GetStartupHistoricalBars(bars.TimeFrame);

                        startIndex =
                            Math.Max(
                                2,
                                lastClosedIndex - startupLookback + 1);

                        Print(
                            $"FVG HISTORICAL REBUILD START | " +
                            $"{bars.SymbolName} | " +
                            $"{GetTimeframeLabel(bars.TimeFrame)} | " +
                            $"LookbackBars={startupLookback} | " +
                            $"ScanningFrom={bars.OpenTimes[startIndex]:yyyy-MM-dd HH:mm:ss} | " +
                            $"ScanningTo={bars.OpenTimes[lastClosedIndex]:yyyy-MM-dd HH:mm:ss}");
                    }
                    else
                    {
                        startIndex = lastClosedIndex + 1;

                        if (_lastProcessedBarTimes.TryGetValue(
                                seriesKey,
                                out DateTime lastProcessedTime))
                        {
                            for (int i = 2; i <= lastClosedIndex; i++)
                            {
                                if (bars.OpenTimes[i] > lastProcessedTime)
                                {
                                    startIndex = i;
                                    break;
                                }
                            }
                        }
                    }

                    for (int thirdCandleIndex = startIndex;
                         thirdCandleIndex <= lastClosedIndex;
                         thirdCandleIndex++)
                    {
                        DateTime closedCandleTime = bars.OpenTimes[thirdCandleIndex];

                        // ---------------------------------------------
                        // Reconstruct HTF target updates from closed HTF candles.
                        // ---------------------------------------------

                        bool targetStateChanged = false;

                        if (bars.TimeFrame == TimeFrame.Monthly ||
                            bars.TimeFrame == TimeFrame.Weekly ||
                            bars.TimeFrame == TimeFrame.Daily)
                        {
                            string htfSeriesKey =
                                GetSeriesKey(
                                    bars.SymbolName,
                                    bars.TimeFrame);

                            if (_fvgRecordsBySeries.TryGetValue(
                                    htfSeriesKey,
                                    out List<FvgRecord> htfRecords))
                            {
                                foreach (FvgRecord record in htfRecords)
                                {
                                    if (record?.Formation == null ||
                                        !string.Equals(
                                            record.Formation.SymbolName,
                                            bars.SymbolName,
                                            StringComparison.Ordinal) ||
                                        record.Formation.TimeFrame != bars.TimeFrame)
                                    {
                                        continue;
                                    }

                                    if (UpdateHtfSwingErlTarget(
                                            record,
                                            thirdCandleIndex))
                                    {
                                        targetStateChanged = true;
                                    }
                                }
                            }
                        }

                        // ---------------------------------------------
                        // Reconstruct frozen HTF target sweeps from closed LTF candles.
                        // ---------------------------------------------

                        if (bars.TimeFrame == TimeFrame.Daily ||
                            bars.TimeFrame == TimeFrame.Hour4)
                        {
                            if (ProcessHtfErlTargetSweepsForClosedLtfCandle(
                                    bars,
                                    thirdCandleIndex))
                            {
                                targetStateChanged = true;
                            }
                        }

                        if (targetStateChanged)
                            SaveFvgRegistry();

                        // FVG Detection
                        if (TryDetectFvg(
                            bars,
                            thirdCandleIndex,
                            out FvgFormation fvg))
                        {
                            Print(
                                $"FVG RECONCILIATION FOUND | " +
                                $"{fvg.SymbolName} | " +
                                $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
                                $"{GetDirectionLabel(fvg.Direction)} | " +
                                $"C3={fvg.ThirdCandleOpenTime:yyyy-MM-dd HH:mm:ss}");

                            ProcessNewFvg(fvg, true);

                            if (bars.TimeFrame == TimeFrame.Daily ||
                                bars.TimeFrame == TimeFrame.Hour4)
                            {
                                DetectTradeEntryForNewLtfFvg(fvg, false);
                                DetectPossibleCandidateForNewLtfFvg(fvg);
                            }
                        }

                        UpdateFvgMitigationForClosedBar(
                            bars,
                            thirdCandleIndex);

                        _lastProcessedBarTimes[seriesKey] =
                            closedCandleTime;

                        anyClosedBarsProcessed = true;
                    }

                }
                catch (Exception ex)
                {
                    Print(
                        $"FVG RECONCILIATION ERROR | " +
                        $"{bars?.SymbolName} | " +
                        $"{bars?.TimeFrame?.Name} | " +
                        $"{ex.Message}");
                }
            }
        }
        finally
        {
            _isFvgRegistryBatching = false;

            if (_fvgRegistryBatchSavePending)
            {
                _fvgRegistryBatchSavePending = false;

                if (!_storageWriteFailed)
                {
                    Print(
                        $"FVG HISTORICAL REGISTRY BATCH FLUSH | " +
                        $"Records={_fvgRegistry.Count}");

                    SaveFvgRegistry();
                }
            }
        }

        // Save the complete checkpoint collection once after
        // all symbol/timeframe series have been reconciled.
        if (anyClosedBarsProcessed &&
            !_storageWriteFailed)
        {
            SaveFvgCheckpoints();
        }

        // Recheck saved FVG records after closed-bar reconciliation.
        // This allows previously unconfirmed C3 records to be
        // validated once their candles are confirmed closed.
        bool invalidRecordsRemoved =
            RemoveInvalidFvgRecordsFromRegistry();

        _startupReconciliationInProgress = false;

        // Track whether initial lifecycle recovery was performed.
        bool lifecycleRevalidationPerformed = false;

        // Recalculate previously saved FVG states using
        // the corrected violation-boundary definition.
        if (!_fvgLifecycleRebuiltAfterStartup)
        {
            RevalidateFvgRegistryFromHistory();

            StartHourlyLifecycleHistoryLoading();

            // Reconstruct any LTF sweeps that occurred
            // while the cBot was stopped.
            RebuildHtfErlTargetSweepsFromLtfHistory();

            _fvgLifecycleRebuiltAfterStartup = true;

            lifecycleRevalidationPerformed = true;
        }

        // Rebuild Trade Entry signals only when relevant
        // underlying data or lifecycle state may have changed.
        if (anyClosedBarsProcessed ||
            invalidRecordsRemoved ||
            lifecycleRevalidationPerformed)
        {
            RebuildTradeEntrySignalsAfterLifecycleRevalidation(
                allowWindow: _startupCompleted,
                allowEmail: _startupCompleted);

            RebuildPossibleCandidateSignalsFromRegistry();
        }
        

        // Queue price alerts only after FVG states
        // have been recalculated.
        QueuePriceAlertsForActiveFvgs();

        // Reconciliation may have discovered additional historical
        // HTF FVGs. Start their recovery without waiting for another
        // LTF candle-close event.
        if (anyClosedBarsProcessed ||
            invalidRecordsRemoved ||
            lifecycleRevalidationPerformed)
        {
            ProcessRecoveryForAllLoadedLtfBars();
            StartRecoveryHistoryLoading();
        }

        LogFvgPriceAlertAudit();
    }

    private int GetReconciliationClosedBarIndex(Bars bars)
    {
        if (bars == null || bars.Count < 3)
            return -1;

        // Reconciliation runs outside the BarClosed event.
        // Therefore the final Bars element may be the currently
        // forming candle.
        //
        // Always use the previous element as the closed-bar
        // candidate. This also prevents weekend/startup scans
        // from treating the newly opened Sunday/Monday bar as
        // closed.
        return bars.Count - 2;
    }

    protected override void OnStop()
    {
        _isStopping = true;

        Timer.Stop();

        PriceAlerts.Triggered -= OnFvgPriceAlertTriggered;

        foreach (Bars bars in _barsBySeries.Values)
        {
            if (bars == null)
                continue;

            bars.BarClosed -= OnFvgBarsBarClosed;
            bars.HistoryLoaded -= OnFvgBarsHistoryLoaded;
        }

        System.Diagnostics.Stopwatch shutdownWatch =
            System.Diagnostics.Stopwatch.StartNew();

        Print(
            $"SHUTDOWN DIAGNOSTIC | Phase=OnStop ENTER | " +
            $"Time={DateTime.UtcNow:O}");

        Print(
            $"SHUTDOWN DIAGNOSTIC | " +
            $"Phase=WINDOW CLEANUP START | " +
            $"Elapsed={shutdownWatch.Elapsed}");

            
        if (_fvgInformationWindow != null)
        {
            try
            {
                _fvgInformationWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _fvgInformationWindow = null;
        }

        if (_storageRecoveryFailed)
        {
            Print(
                "SHUTDOWN SAVE SKIPPED | " +
                "Reason=Startup data recovery failed. " +
                "Existing files will be preserved.");
        }
        else
        {
            if (_fvgRegistry.Count > 0)
            {
                Print(
                    $"SHUTDOWN DIAGNOSTIC | " +
                    $"Phase=FVG REGISTRY SAVE START | " +
                    $"Elapsed={shutdownWatch.Elapsed}");

                SaveFvgRegistry();

                Print(
                    $"SHUTDOWN DIAGNOSTIC | " +
                    $"Phase=FVG REGISTRY SAVE END | " +
                    $"Elapsed={shutdownWatch.Elapsed}");
            }
            else
            {
                Print(
                    "FVG REGISTRY SAVE SKIPPED | " +
                    "Reason=Registry is empty during shutdown.");
            }


            if (!_storageWriteFailed &&
                _lastProcessedBarTimes.Count > 0)
            {
                Print(
                    $"SHUTDOWN DIAGNOSTIC | " +
                    $"Phase=FVG CHECKPOINT SAVE START | " +
                    $"Series={_lastProcessedBarTimes.Count} | " +
                    $"Elapsed={shutdownWatch.Elapsed}");

                SaveFvgCheckpoints();

                Print(
                    $"SHUTDOWN DIAGNOSTIC | " +
                    $"Phase=FVG CHECKPOINT SAVE END | " +
                    $"Elapsed={shutdownWatch.Elapsed}");
            }


            Print(
                $"SHUTDOWN DIAGNOSTIC | " +
                $"Phase=TRADE ENTRY SAVE START | " +
                $"Elapsed={shutdownWatch.Elapsed}");

            SaveTradeEntrySignals();

            SaveAPlusTradeEntrySignals();

            SavePossibleCandidateSignals();

            Print(
                $"SHUTDOWN DIAGNOSTIC | " +
                $"Phase=TRADE ENTRY SAVE END | " +
                $"Elapsed={shutdownWatch.Elapsed}");
        }

        _barsBySeries.Clear();
        _marketStructureBySeries.Clear();

        _fvgEmailQueue.Clear();
        _queuedFvgEmailKeys.Clear();

        _tradeEntryEmailQueue.Clear();
        _queuedTradeEntryEmailKeys.Clear();
        _failedTradeEntryEmailKeys.Clear();
        _tradeEntryEmailAttempts.Clear();

        _fvgRegistry.Clear();

        _fvgRecordsBySeries.Clear();
        _fvgKeysByPriceAlertId.Clear();

        _dashboardSpreadTexts.Clear();
        _dashboardSymbolCache.Clear();
        _dashboardBiasAlignmentTexts.Clear();
        _dashboardTrappedOrderflowTexts.Clear();

        if (_fvgAlertWindow != null)
        {
            try
            {
                _fvgAlertWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _fvgAlertWindow = null;
        }

        if (_tradeEntryDetailWindow != null)
        {
            try
            {
                _tradeEntryDetailWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _tradeEntryDetailWindow = null;
        }

        _tradeEntryDetailText = null;

        if (_trappedOrderflowDetailWindow != null)
        {
            try
            {
                _trappedOrderflowDetailWindow.Close();
            }
            catch
            {
                // Ignore errors during shutdown.
            }

            _trappedOrderflowDetailWindow = null;
        }

        _trappedOrderflowDetailText = null;
        _trappedOrderflowDetailSymbol = null;

        if (_possibleCandidateDetailWindow != null)
        {
            try
            {
                _possibleCandidateDetailWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _possibleCandidateDetailWindow = null;
        }

        _possibleCandidateDetailText = null;


        if (_tradeEntryAlertWindow != null)
        {
            try
            {
                _tradeEntryAlertWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _tradeEntryAlertWindow = null;
        }

        Print(
            $"SHUTDOWN DIAGNOSTIC | " +
            $"Phase=WINDOW CLEANUP END | " +
            $"Elapsed={shutdownWatch.Elapsed}");

        _tradeEntryAlertText = null;

        if (_aPlusTradeEntryAlertWindow != null)
        {
            try
            {
                _aPlusTradeEntryAlertWindow.Close();
            }
            catch
            {
                // Ignore window-close errors during shutdown.
            }

            _aPlusTradeEntryAlertWindow = null;
        }

        _aPlusTradeEntryAlertText = null;

        _dashboardTradeEntryButtons.Clear();
        _dashboardPossibleCandidateButtons.Clear();
        _dashboardAPlusTradeEntryButtons.Clear();

        _pendingMonthlyFvgAlerts.Clear();
        _pendingWeeklyFvgAlerts.Clear();
        _pendingDailyFvgAlerts.Clear();
        _pendingFourHourFvgAlerts.Clear();

        _fvgAlertContent = null;

        _monthlyFvgAlertsText = null;
        _weeklyFvgAlertsText = null;
        _dailyFvgAlertsText = null;
        _fourHourFvgAlertsText = null;

        _dashboardRowBorders.Clear();
        _dashboardSymbolButtons.Clear();
        _dashboardFvgButtons.Clear();
        _dashboardFvgMainTexts.Clear();
        _dashboardFvgAgeTexts.Clear();
        _dashboardCells.Clear();
        _dashboardPriceAlertTexts.Clear();
        _latestTriggeredPriceAlertBySymbolAndTimeFrame.Clear();
        _dashboardPreviousFvgKeys.Clear();
        _dashboardCellFlashUntil.Clear();
        _dashboardCellFlashState.Clear();

        _dashboardGrid = null;
        _dashboardWatchlistSymbols.Clear();

        _selectedDashboardSymbol = null;

        Print(
            $"Custom FVG Detector Engine stopped. " +
            $"FVG alerts generated this session: {_alertedFvgKeys.Count}");

        Print(
            $"SHUTDOWN DIAGNOSTIC | " +
            $"Phase=OnStop EXIT | " +
            $"Elapsed={shutdownWatch.Elapsed}");
    }

    private string GetStorageBackupPath(string filePath)
    {
        return filePath + ".bak";
    }

    private bool IsStorageDateValid(string value)
    {
        return DateTime.TryParse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind,
            out _);
    }

    private bool IsStorageDoubleValid(string value)
    {
        return double.TryParse(
            value,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out _);
    }

    // Validate the complete FVG registry before accepting a file.
    private bool IsValidFvgRegistryLines(string[] lines)
    {
        HashSet<string> recordKeys = new HashSet<string>();

        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] p = line.Split('|');

            if (p.Length != 20 &&
                p.Length != 22 &&
                p.Length != 23 &&
                p.Length != 24 &&
                p.Length != 25 &&
                p.Length != 26 &&
                p.Length != 27 &&
                p.Length != 28 &&
                p.Length != 29 &&
                p.Length != 30 &&
                p.Length != 31 &&
                p.Length != 32 &&
                p.Length != 33)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(p[0]) ||
                string.IsNullOrWhiteSpace(p[1]) ||
                !Enum.TryParse<FvgDirection>(p[2], out _) ||
                !Enum.TryParse<FvgLifecycleState>(p[16], out _) ||
                !bool.TryParse(p[17], out _))
            {
                return false;
            }

            try
            {
                TimeFrame.Parse(p[1]);
            }
            catch
            {
                return false;
            }

            for (int i = 3; i <= 8; i++)
            {
                if (!IsStorageDateValid(p[i]))
                    return false;
            }

            DateTimeOffset thirdCandleTime;

            if (!DateTimeOffset.TryParse(
                    p[5],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out thirdCandleTime))
            {
                return false;
            }

            string recordKey =
                $"{p[0]}|{TimeFrame.Parse(p[1]).Name}|" +
                $"{thirdCandleTime.UtcDateTime:O}|{p[2]}";

            if (!recordKeys.Add(recordKey))
                return false;

            if (!IsStorageDoubleValid(p[9]) ||
                !IsStorageDoubleValid(p[10]) ||
                !IsStorageDoubleValid(p[11]) ||
                !IsStorageDoubleValid(p[12]) ||
                !IsStorageDoubleValid(p[13]) ||
                !IsStorageDoubleValid(p[14]) ||
                !IsStorageDateValid(p[15]))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(p[18]) &&
                !IsStorageDateValid(p[18]))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(p[19]) &&
                !IsStorageDoubleValid(p[19]))
            {
                return false;
            }

            if (p.Length >= 22 &&
                !bool.TryParse(p[20], out _))
            {
                return false;
            }

            if (p.Length >= 22 &&
                !string.IsNullOrWhiteSpace(p[21]) &&
                !IsStorageDateValid(p[21]))
            {
                return false;
            }

            if (p.Length >= 23 &&
                !string.IsNullOrWhiteSpace(p[22]) &&
                !long.TryParse(p[22], out _))
            {
                return false;
            }

            if (p.Length >= 24 &&
                !string.IsNullOrWhiteSpace(p[23]) &&
                !IsStorageDoubleValid(p[23]))
            {
                return false;
            }

            if (p.Length >= 25 &&
                !bool.TryParse(p[24], out _))
            {
                return false;
            }

            if (p.Length >= 26 &&
                !bool.TryParse(p[25], out _))
            {
                return false;
            }

            if (p.Length >= 27 &&
                !string.IsNullOrWhiteSpace(p[26]) &&
                !IsStorageDateValid(p[26]))
            {
                return false;
            }

            if (p.Length >= 28 &&
                !string.IsNullOrWhiteSpace(p[27]) &&
                !IsStorageDateValid(p[27]))
            {
                return false;
            }

            if (p.Length >= 29 &&
                !string.IsNullOrWhiteSpace(p[28]) &&
                !IsStorageDateValid(p[28]))
            {
                return false;
            }

            if (p.Length >= 30 &&
                !string.IsNullOrWhiteSpace(p[29]) &&
                !IsStorageDoubleValid(p[29]))
            {
                return false;
            }

            if (p.Length >= 31 &&
                !bool.TryParse(p[30], out _))
            {
                return false;
            }

            if (p.Length >= 32 &&
                !bool.TryParse(p[31], out _))
            {
                return false;
            }

            if (p.Length >= 33 &&
                !string.IsNullOrWhiteSpace(p[32]) &&
                !IsStorageDateValid(p[32]))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidCheckpointLines(string[] lines)
    {
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] p = line.Split('|');

            if (p.Length < 3 ||
                string.IsNullOrWhiteSpace(p[0]) ||
                string.IsNullOrWhiteSpace(p[1]) ||
                !IsStorageDateValid(p[2]))
            {
                return false;
            }

            try
            {
                TimeFrame.Parse(p[1]);
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidTradeEntryLines(string[] lines)
    {
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] p = line.Split('|');

            if (p.Length != 3 ||
                !IsStorageDateValid(p[2]))
            {
                return false;
            }

            try
            {
                string ltfKey =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(p[0]));

                string htfKey =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(p[1]));

                if (string.IsNullOrWhiteSpace(ltfKey) ||
                    string.IsNullOrWhiteSpace(htfKey))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidAPlusTradeEntryLines(string[] lines)
    {
        return IsValidTradeEntryLines(lines);
    }

    private bool IsValidPossibleCandidateLines(string[] lines)
    {
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('|');

            if (parts.Length != 3 ||
                !IsStorageDateValid(parts[2]))
            {
                return false;
            }

            try
            {
                string ltfKey =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[0]));

                string htfKey =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[1]));

                if (string.IsNullOrWhiteSpace(ltfKey) ||
                    string.IsNullOrWhiteSpace(htfKey))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidEmailQueueLines(string[] lines)
    {
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('|');

            if (parts.Length != 6)
                return false;

            try
            {
                string key =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[0]));

                string payload =
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[5]));

                if (string.IsNullOrWhiteSpace(key) ||
                    string.IsNullOrWhiteSpace(payload))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            if (!Enum.TryParse<EmailQueueStatus>(
                    parts[1], false, out _))
            {
                return false;
            }

            if (!int.TryParse(
                    parts[2],
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int attempts) ||
                attempts < 0)
            {
                return false;
            }

            if (!IsStorageDateValid(parts[3]) ||
                !IsStorageDateValid(parts[4]))
            {
                return false;
            }
        }

        return true;
    }

    private void SaveStorageLinesAtomically(
        string filePath,
        List<string> lines,
        Func<string[], bool> validator,
        string description)
    {
        lock (_storageWriteLock)
        {
            SaveStorageLinesAtomicallyCore(
                filePath,
                lines,
                validator,
                description);
        }
    }

    // Write a complete new file without overwriting the previous
    // valid file until the new file has been flushed and verified.
    private void SaveStorageLinesAtomicallyCore(
        string filePath,
        List<string> lines,
        Func<string[], bool> validator,
        string description)
    {
        Directory.CreateDirectory(BotDataPath);

        string temporaryPath = filePath + ".tmp";
        string backupPath = GetStorageBackupPath(filePath);

        try
        {
            // Validate the data before writing it.
            string[] expectedLines = lines.ToArray();

            if (!validator(expectedLines))
            {
                throw new InvalidDataException(
                    $"{description}: Generated data failed validation.");
            }

            // Write to a separate temporary file.
            using (FileStream stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                using (StreamWriter writer = new StreamWriter(
                    stream,
                    new System.Text.UTF8Encoding(false),
                    4096,
                    true))
                {
                    foreach (string line in lines)
                        writer.WriteLine(line);

                    writer.Flush();
                }

                // Request that the operating system flushes
                // the file contents to the storage device.
                stream.Flush(true);
            }

            // Read back and validate the completed temporary file.
            string[] writtenLines =
                System.IO.File.ReadAllLines(temporaryPath);

            bool contentsMatch =
                writtenLines.Length == expectedLines.Length;

            if (contentsMatch)
            {
                for (int i = 0; i < expectedLines.Length; i++)
                {
                    if (!string.Equals(
                            writtenLines[i],
                            expectedLines[i],
                            StringComparison.Ordinal))
                    {
                        contentsMatch = false;
                        break;
                    }
                }
            }

            if (!contentsMatch ||
                !validator(writtenLines))
            {
                throw new InvalidDataException(
                    $"{description}: Temporary file verification failed.");
            }

            // Replace the main file while preserving its previous
            // version as a backup.
            if (System.IO.File.Exists(filePath))
            {
                System.IO.File.Replace(
                    temporaryPath,
                    filePath,
                    backupPath);
            }
            else
            {
                System.IO.File.Move(
                    temporaryPath,
                    filePath);
            }

            Print(
                $"STORAGE SAVE SUCCESS | " +
                $"File={description} | " +
                $"Records={writtenLines.Length} | " +
                $"Backup={System.IO.File.Exists(backupPath)}");
        }
        finally
        {
            // A leftover temporary file is never treated as
            // the authoritative database.
            if (System.IO.File.Exists(temporaryPath))
            {
                try
                {
                    System.IO.File.Delete(temporaryPath);
                }
                catch
                {
                    Print(
                        $"STORAGE TEMP CLEANUP WARNING | " +
                        $"File={temporaryPath}");
                }
            }
        }
    }

    private bool SaveEmailQueueRecords(
        string filePath,
        Dictionary<string, EmailQueueRecord> records,
        string description)
    {
        try
        {
            List<string> lines = new List<string>();

            foreach (EmailQueueRecord record in records.Values)
            {
                if (record == null ||
                    string.IsNullOrWhiteSpace(record.Key) ||
                    string.IsNullOrWhiteSpace(record.Payload))
                {
                    throw new InvalidDataException(
                        $"{description}: Invalid email queue record.");
                }

                string encodedKey =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            record.Key));

                string encodedPayload =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            record.Payload));

                string line = string.Join("|",
                    encodedKey,
                    record.Status.ToString(),
                    record.Attempts.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    record.CreatedUtc.ToUniversalTime().ToString("O"),
                    record.UpdatedUtc.ToUniversalTime().ToString("O"),
                    encodedPayload);

                lines.Add(line);
            }

            SaveStorageLinesAtomically(
                filePath,
                lines,
                IsValidEmailQueueLines,
                description);

            Print(
                $"EMAIL QUEUE STORAGE SAVED | " +
                $"File={description} | " +
                $"Records={records.Count}");

            return true;
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure(description, ex);
            return false;
        }
    }

    private bool SaveFvgEmailQueueRecords()
    {
        return SaveEmailQueueRecords(
            FvgEmailQueueFilePath,
            _fvgEmailQueueRecords,
            "FVG Email Queue");
    }

    private bool SaveTradeEntryEmailQueueRecords()
    {
        return SaveEmailQueueRecords(
            TradeEntryEmailQueueFilePath,
            _tradeEntryEmailQueueRecords,
            "Trade Entry Email Queue");
    }

    private bool SaveAPlusTradeEntryEmailQueueRecords()
    {
        return SaveEmailQueueRecords(
            APlusTradeEntryEmailQueueFilePath,
            _aPlusTradeEntryEmailQueueRecords,
            "A+ Trade Entry Email Queue");
    }

    private string EncodeEmailPayloadField(string value)
    {
        return Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes(value ?? ""));
    }

    private string DecodeEmailPayloadField(string value)
    {
        return System.Text.Encoding.UTF8.GetString(
            Convert.FromBase64String(value));
    }

    private string SerializeFvgEmailPayload(FvgFormation fvg)
    {
        string[] fields =
        {
            fvg.SymbolName,
            fvg.TimeFrame.Name,
            fvg.Direction.ToString(),
            fvg.FirstCandleOpenTime.ToUniversalTime().ToString("O"),
            fvg.MiddleCandleOpenTime.ToUniversalTime().ToString("O"),
            fvg.ThirdCandleOpenTime.ToUniversalTime().ToString("O"),
            fvg.FirstCandleCloseTime.ToUniversalTime().ToString("O"),
            fvg.MiddleCandleCloseTime.ToUniversalTime().ToString("O"),
            fvg.ThirdCandleCloseTime.ToUniversalTime().ToString("O"),
            fvg.LowerPrice.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture),
            fvg.UpperPrice.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture),
            fvg.FirstCandleHigh.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture),
            fvg.FirstCandleLow.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture),
            fvg.ThirdCandleHigh.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture),
            fvg.ThirdCandleLow.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture)
        };

        for (int i = 0; i < fields.Length; i++)
            fields[i] = EncodeEmailPayloadField(fields[i]);

        return string.Join("|", fields);
    }

    private FvgFormation DeserializeFvgEmailPayload(string payload)
    {
        string[] fields = payload.Split('|');

        if (fields.Length != 15)
            throw new InvalidDataException(
                "Invalid FVG email payload field count.");

        for (int i = 0; i < fields.Length; i++)
            fields[i] = DecodeEmailPayloadField(fields[i]);

        var culture =
            System.Globalization.CultureInfo.InvariantCulture;

        return new FvgFormation
        {
            SymbolName = fields[0],
            TimeFrame = TimeFrame.Parse(fields[1]),
            Direction = Enum.Parse<FvgDirection>(fields[2]),
            FirstCandleOpenTime = DateTime.Parse(fields[3], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            MiddleCandleOpenTime = DateTime.Parse(fields[4], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            ThirdCandleOpenTime = DateTime.Parse(fields[5], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            FirstCandleCloseTime = DateTime.Parse(fields[6], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            MiddleCandleCloseTime = DateTime.Parse(fields[7], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            ThirdCandleCloseTime = DateTime.Parse(fields[8], culture,
                System.Globalization.DateTimeStyles.RoundtripKind),
            LowerPrice = double.Parse(fields[9], culture),
            UpperPrice = double.Parse(fields[10], culture),
            FirstCandleHigh = double.Parse(fields[11], culture),
            FirstCandleLow = double.Parse(fields[12], culture),
            ThirdCandleHigh = double.Parse(fields[13], culture),
            ThirdCandleLow = double.Parse(fields[14], culture)
        };
    }

    private string SerializeTradeEntryEmailPayload(
        TradeEntrySignal signal)
    {
        string[] fields =
        {
            signal.LtfFvgKey,
            signal.HtfFvgKey,
            signal.TriggerTime.ToUniversalTime().ToString("O")
        };

        for (int i = 0; i < fields.Length; i++)
            fields[i] = EncodeEmailPayloadField(fields[i]);

        return string.Join("|", fields);
    }

    private TradeEntrySignal DeserializeTradeEntryEmailPayload(
        string payload)
    {
        string[] fields = payload.Split('|');

        if (fields.Length != 3)
            throw new InvalidDataException(
                "Invalid Trade Entry email payload field count.");

        for (int i = 0; i < fields.Length; i++)
            fields[i] = DecodeEmailPayloadField(fields[i]);

        return new TradeEntrySignal
        {
            LtfFvgKey = fields[0],
            HtfFvgKey = fields[1],
            TriggerTime = DateTime.Parse(
                fields[2],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind)
        };
    }

    private string SerializeAPlusTradeEntryEmailPayload(
        APlusTradeEntrySignal signal)
    {
        string[] fields =
        {
            signal.LtfFvgKey,
            signal.HtfFvgKey,
            signal.TriggerTime.ToUniversalTime().ToString("O")
        };

        for (int i = 0; i < fields.Length; i++)
            fields[i] = EncodeEmailPayloadField(fields[i]);

        return string.Join("|", fields);
    }

    private APlusTradeEntrySignal DeserializeAPlusTradeEntryEmailPayload(
        string payload)
    {
        string[] fields = payload.Split('|');

        if (fields.Length != 3)
            throw new InvalidDataException(
                "Invalid A+ Trade Entry email payload field count.");

        for (int i = 0; i < fields.Length; i++)
            fields[i] = DecodeEmailPayloadField(fields[i]);

        return new APlusTradeEntrySignal
        {
            LtfFvgKey = fields[0],
            HtfFvgKey = fields[1],
            TriggerTime = DateTime.Parse(
                fields[2],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind)
        };
    }

    private void LoadEmailQueueRecords(
        string filePath,
        Dictionary<string, EmailQueueRecord> records,
        string description)
    {
        string[] lines = ReadStorageLinesWithBackup(
            filePath,
            IsValidEmailQueueLines,
            description);

        records.Clear();

        bool recoveredInterruptedSend = false;

        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('|');

            string key = DecodeEmailPayloadField(parts[0]);
            string payload = DecodeEmailPayloadField(parts[5]);

            EmailQueueRecord record = new EmailQueueRecord
            {
                Key = key,
                Status = Enum.Parse<EmailQueueStatus>(parts[1]),
                Attempts = int.Parse(
                    parts[2],
                    System.Globalization.CultureInfo.InvariantCulture),
                CreatedUtc = DateTime.Parse(
                    parts[3],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind),
                UpdatedUtc = DateTime.Parse(
                    parts[4],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind),
                Payload = payload
            };

            if (records.ContainsKey(key))
            {
                throw new InvalidDataException(
                    $"{description}: Duplicate email key: {key}");
            }

            // An interrupted send may already have reached the
            // recipient's mail system. Never automatically resend it.
            if (record.Status == EmailQueueStatus.Sending)
            {
                record.Status = EmailQueueStatus.NeedsReview;
                record.UpdatedUtc = DateTime.UtcNow;
                recoveredInterruptedSend = true;

                Print(
                    $"EMAIL RECOVERY | " +
                    $"Status=NeedsReview | " +
                    $"File={description} | Key={key}");
            }

            records.Add(key, record);
        }

        // Persist the recovery decision before allowing normal operation.
        if (recoveredInterruptedSend)
        {
            bool saved;

            if (description == "FVG Email Queue")
                saved = SaveFvgEmailQueueRecords();
            else if (description == "Trade Entry Email Queue")
                saved = SaveTradeEntryEmailQueueRecords();
            else
                saved = SaveAPlusTradeEntryEmailQueueRecords();

            if (!saved)
            {
                throw new InvalidDataException(
                    $"{description}: Could not save interrupted-send recovery.");
            }
        }

        Print(
            $"EMAIL QUEUE LOADED | " +
            $"File={description} | Records={records.Count}");
    }

    private void LoadPersistentEmailQueues()
    {
        try
        {
            LoadEmailQueueRecords(
                FvgEmailQueueFilePath,
                _fvgEmailQueueRecords,
                "FVG Email Queue");

            LoadEmailQueueRecords(
                TradeEntryEmailQueueFilePath,
                _tradeEntryEmailQueueRecords,
                "Trade Entry Email Queue");

            LoadEmailQueueRecords(
                APlusTradeEntryEmailQueueFilePath,
                _aPlusTradeEntryEmailQueueRecords,
                "A+ Trade Entry Email Queue");

            // Restore FVG queue records in their original creation order.
            List<EmailQueueRecord> fvgPending =
                new List<EmailQueueRecord>();

            foreach (EmailQueueRecord record
                     in _fvgEmailQueueRecords.Values)
            {
                if (record.Status == EmailQueueStatus.Pending)
                    fvgPending.Add(record);

                if (record.Status == EmailQueueStatus.Submitted)
                    _submittedFvgEmailKeys.Add(record.Key);
            }

            fvgPending.Sort((a, b) =>
                a.CreatedUtc.CompareTo(b.CreatedUtc));

            foreach (EmailQueueRecord record in fvgPending)
            {
                FvgFormation fvg =
                    DeserializeFvgEmailPayload(record.Payload);

                if (fvg.Key != record.Key)
                {
                    throw new InvalidDataException(
                        "Restored FVG email key does not match its payload.");
                }

                _fvgEmailQueue.Enqueue(fvg);
                _queuedFvgEmailKeys.Add(record.Key);
                _emailAttemptsByFvg[record.Key] = record.Attempts;
            }

            _totalFvgEmailsQueued = _fvgEmailQueue.Count;

            // Rebuild FVG email statistics from persistent records.
            _emailAttemptCount = 0;
            _emailSubmittedCount = 0;
            _emailFailedAttemptCount = 0;
            _totalFvgEmailsQueued = _fvgEmailQueueRecords.Count;

            foreach (EmailQueueRecord record in _fvgEmailQueueRecords.Values)
            {
                _emailAttemptCount += record.Attempts;

                if (record.Status == EmailQueueStatus.Submitted)
                    _emailSubmittedCount++;

                if (record.Status == EmailQueueStatus.Failed ||
                    record.Status == EmailQueueStatus.NeedsReview)
                {
                    _emailFailedAttemptCount++;
                }
            }

            _lastLoggedPendingCount = _fvgEmailQueue.Count;


            // Restore Trade Entry queue records in their original order.
            List<EmailQueueRecord> tradeEntryPending =
                new List<EmailQueueRecord>();

            foreach (EmailQueueRecord record
                     in _tradeEntryEmailQueueRecords.Values)
            {
                if (record.Status == EmailQueueStatus.Pending)
                    tradeEntryPending.Add(record);

                if (record.Status == EmailQueueStatus.Submitted)
                    _submittedTradeEntryEmailKeys.Add(record.Key);
            }

            tradeEntryPending.Sort((a, b) =>
                a.CreatedUtc.CompareTo(b.CreatedUtc));

            foreach (EmailQueueRecord record in tradeEntryPending)
            {
                TradeEntrySignal signal =
                    DeserializeTradeEntryEmailPayload(record.Payload);

                if (signal.Key != record.Key)
                {
                    throw new InvalidDataException(
                        "Restored Trade Entry email key does not match its payload.");
                }

                _tradeEntryEmailQueue.Enqueue(signal);
                _queuedTradeEntryEmailKeys.Add(record.Key);
                _tradeEntryEmailAttempts[record.Key] =
                    record.Attempts;
            }

            _totalTradeEntryEmailsQueued =
                _tradeEntryEmailQueue.Count;

            // Rebuild Trade Entry email statistics from persistent records.
            _tradeEntryEmailAttemptCount = 0;
            _tradeEntryEmailSubmittedCount = 0;
            _tradeEntryEmailFailedAttemptCount = 0;

            _totalTradeEntryEmailsQueued =
                _tradeEntryEmailQueueRecords.Count;

            foreach (EmailQueueRecord record
                     in _tradeEntryEmailQueueRecords.Values)
            {
                _tradeEntryEmailAttemptCount += record.Attempts;

                if (record.Status == EmailQueueStatus.Submitted)
                    _tradeEntryEmailSubmittedCount++;

                if (record.Status == EmailQueueStatus.Failed ||
                    record.Status == EmailQueueStatus.NeedsReview)
                {
                    _tradeEntryEmailFailedAttemptCount++;
                }
            }

            _lastLoggedPendingTradeEntryEmailCount =
                _tradeEntryEmailQueue.Count;


            Print(
                $"PERSISTENT EMAIL QUEUES RESTORED | " +
                $"FVG Pending={_fvgEmailQueue.Count} | " +
                $"FVG Submitted={_submittedFvgEmailKeys.Count} | " +
                $"Trade Entry Pending={_tradeEntryEmailQueue.Count} | " +
                $"Trade Entry Submitted={_submittedTradeEntryEmailKeys.Count}");
                

            // Restore A+ Trade Entry email queue in creation order.
            List<EmailQueueRecord> aPlusPending =
                new List<EmailQueueRecord>();

            foreach (EmailQueueRecord record
                     in _aPlusTradeEntryEmailQueueRecords.Values)
            {
                if (record.Status == EmailQueueStatus.Pending)
                    aPlusPending.Add(record);

                if (record.Status == EmailQueueStatus.Submitted)
                    _submittedAPlusTradeEntryEmailKeys.Add(record.Key);
            }

            aPlusPending.Sort((a, b) =>
                a.CreatedUtc.CompareTo(b.CreatedUtc));

            foreach (EmailQueueRecord record in aPlusPending)
            {
                APlusTradeEntrySignal signal =
                    DeserializeAPlusTradeEntryEmailPayload(record.Payload);

                if (signal.Key != record.Key)
                    throw new InvalidDataException(
                        "Restored A+ Trade Entry email key does not match its payload.");

                _aPlusTradeEntryEmailQueue.Enqueue(signal);
                _queuedAPlusTradeEntryEmailKeys.Add(record.Key);
                _aPlusTradeEntryEmailAttempts[record.Key] = record.Attempts;
            }

            _aPlusTradeEntryEmailAttemptCount = 0;
            _aPlusTradeEntryEmailSubmittedCount = 0;
            _aPlusTradeEntryEmailFailedAttemptCount = 0;

            _totalAPlusTradeEntryEmailsQueued =
                _aPlusTradeEntryEmailQueueRecords.Count;

            foreach (EmailQueueRecord record
                     in _aPlusTradeEntryEmailQueueRecords.Values)
            {
                _aPlusTradeEntryEmailAttemptCount += record.Attempts;

                if (record.Status == EmailQueueStatus.Submitted)
                    _aPlusTradeEntryEmailSubmittedCount++;

                if (record.Status == EmailQueueStatus.Failed ||
                    record.Status == EmailQueueStatus.NeedsReview)
                {
                    _aPlusTradeEntryEmailFailedAttemptCount++;
                }
            }

            _lastLoggedPendingAPlusTradeEntryEmailCount =
                _aPlusTradeEntryEmailQueue.Count;
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                "EMAIL QUEUE RECOVERY FAILED | " +
                $"Error={ex}");
        }
    }

    private void EnsurePersistentEmailQueueFilesExist()
    {
        try
        {
            Directory.CreateDirectory(BotDataPath);

            if (!System.IO.File.Exists(FvgEmailQueueFilePath))
            {
                if (!SaveFvgEmailQueueRecords())
                    return;

                Print(
                    $"FVG EMAIL QUEUE FILE CREATED | " +
                    $"Path={FvgEmailQueueFilePath}");
            }

            if (!System.IO.File.Exists(TradeEntryEmailQueueFilePath))
            {
                if (!SaveTradeEntryEmailQueueRecords())
                    return;

                Print(
                    $"TRADE ENTRY EMAIL QUEUE FILE CREATED | " +
                    $"Path={TradeEntryEmailQueueFilePath}");
            }

            if (!System.IO.File.Exists(APlusTradeEntryEmailQueueFilePath))
            {
                if (!SaveAPlusTradeEntryEmailQueueRecords())
                    return;

                Print(
                    $"A+ TRADE ENTRY EMAIL QUEUE FILE CREATED | " +
                    $"Path={APlusTradeEntryEmailQueueFilePath}");
            }
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure(
                "Persistent Email Queue Initialisation",
                ex);
        }
    }

    // Load the main file if valid. Otherwise, attempt recovery
    // from the last valid backup.
    private string[] ReadStorageLinesWithBackup(
        string filePath,
        Func<string[], bool> validator,
        string description)
    {
        string backupPath =
            GetStorageBackupPath(filePath);

        bool mainExists = System.IO.File.Exists(filePath);
        bool backupExists = System.IO.File.Exists(backupPath);

        if (!mainExists && !backupExists)
            return Array.Empty<string>();

        if (mainExists)
        {
            try
            {
                string[] mainLines =
                    System.IO.File.ReadAllLines(filePath);

                bool mainContainsNoRecords =
                    !Array.Exists(
                        mainLines,
                        line => !string.IsNullOrWhiteSpace(line));

                bool mainIsUnexpectedlyEmpty =
                    mainContainsNoRecords &&
                    backupExists &&
                    new FileInfo(backupPath).Length > 0;

                if (validator(mainLines) &&
                    !mainIsUnexpectedlyEmpty)
                {
                    return mainLines;
                }

                if (mainIsUnexpectedlyEmpty)
                {
                    Print(
                        $"STORAGE EMPTY MAIN FILE DETECTED | " +
                        $"File={description} | " +
                        "Checking the previous backup.");
                }

                Print(
                    $"STORAGE MAIN FILE INVALID | " +
                    $"File={description}");
            }
            catch (Exception ex)
            {
                Print(
                    $"STORAGE MAIN FILE READ ERROR | " +
                    $"File={description} | " +
                    $"Error={ex.Message}");
            }
        }

        if (backupExists)
        {
            try
            {
                string[] backupLines =
                    System.IO.File.ReadAllLines(backupPath);

                if (!validator(backupLines))
                {
                    throw new InvalidDataException(
                        "Backup file also failed validation.");
                }

                // Restore the backup while preserving the damaged
                // main file under a separate recovery filename.
                string restoreTemp = filePath + ".restore.tmp";

                string damagedPath =
                    filePath + ".corrupt." +
                    DateTime.UtcNow.Ticks;

                System.IO.File.Copy(
                    backupPath,
                    restoreTemp,
                    true);

                if (System.IO.File.Exists(filePath))
                {
                    System.IO.File.Replace(
                        restoreTemp,
                        filePath,
                        damagedPath);
                }
                else
                {
                    System.IO.File.Move(
                        restoreTemp,
                        filePath);
                }

                Print(
                    $"STORAGE BACKUP RECOVERED | " +
                    $"File={description} | " +
                    $"Records={backupLines.Length} | " +
                    $"DamagedFilePreserved={mainExists}");

                return backupLines;
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(
                    $"{description}: Backup recovery failed.",
                    ex);
            }
        }

        throw new InvalidDataException(
            $"{description}: Main file is invalid and no backup exists.");
    }

    // Stop rather than continue operating with unpersisted state.
    private void HandleStorageWriteFailure(
        string description,
        Exception ex)
    {
        bool failureAlreadyHandled =
            _storageWriteFailed;

        _storageWriteFailed = true;

        Print(
            $"STORAGE WRITE FAILURE - CRITICAL | " +
            $"File={description} | " +
            $"Error={ex}");

        if (_startupCompleted && !failureAlreadyHandled)
            Stop();
    }

    private void EnsureFvgRegistryFileExists()
    {
        try
        {
            Directory.CreateDirectory(BotDataPath);

            if (!System.IO.File.Exists(FvgRegistryFilePath))
            {
                SaveStorageLinesAtomically(
                    FvgRegistryFilePath,
                    new List<string>(),
                    IsValidFvgRegistryLines,
                    "FVG Registry");

                Print(
                    $"FVG REGISTRY FILE CREATED | " +
                    $"Path={FvgRegistryFilePath} | " +
                    $"Records={_fvgRegistry.Count}");
            }
            else
            {
                Print(
                    $"FVG REGISTRY FILE EXISTS | " +
                    $"Path={FvgRegistryFilePath} | " +
                    $"Bytes={new FileInfo(FvgRegistryFilePath).Length}");
            }
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure("fvg_registry.txt", ex);
        }
    }
        
    private bool IsFvgRegistrySnapshotSafeToSave(
        List<string> newLines,
        HashSet<string> allowedRemovedKeys,
        out int missingRecords)
    {
        missingRecords = 0;

        HashSet<string> newKeys = new HashSet<string>();

        foreach (string line in newLines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('|');

            if (parts.Length < 6)
            {
                missingRecords = -1;
                return false;
            }

            DateTime thirdCandleTime =
                ParseRegistryUtcTime(parts[5]);

            string key =
                $"{parts[0]}|{TimeFrame.Parse(parts[1]).Name}|" +
                $"{thirdCandleTime.ToUniversalTime():O}|{parts[2]}";

            newKeys.Add(key);
        }

        // Select exactly one authoritative snapshot:
        // valid main file, or backup recovery if main is invalid.
        string[] existingLines =
            ReadStorageLinesWithBackup(
                FvgRegistryFilePath,
                IsValidFvgRegistryLines,
                "FVG Registry");

        foreach (string line in existingLines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] parts = line.Split('|');

            if (parts.Length < 6)
            {
                missingRecords = -1;
                return false;
            }

            DateTime thirdCandleTime =
                ParseRegistryUtcTime(parts[5]);

            string key =
                $"{parts[0]}|{TimeFrame.Parse(parts[1]).Name}|" +
                $"{thirdCandleTime.ToUniversalTime():O}|{parts[2]}";

            if (!newKeys.Contains(key) &&
                (allowedRemovedKeys == null ||
                 !allowedRemovedKeys.Contains(key)))
            {
                missingRecords++;
            }
        }

        return missingRecords == 0;
    }

    private void SaveFvgRegistry(
        HashSet<string> allowedRemovedKeys = null)
    {
        if (_isFvgRegistryBatching &&
            allowedRemovedKeys == null)
        {
            _fvgRegistryBatchSavePending = true;
            return;
        }

        try
        {
            Directory.CreateDirectory(BotDataPath);

            if (_fvgRegistry.Count == 0)
            {
                string existingDataPath =
                    System.IO.File.Exists(FvgRegistryFilePath)
                        ? FvgRegistryFilePath
                        : GetStorageBackupPath(FvgRegistryFilePath);

                if (System.IO.File.Exists(existingDataPath))
                {
                    long existingFileSize =
                        new FileInfo(existingDataPath).Length;

                    if (existingFileSize > 0)
                    {
                        Print(
                            $"FVG REGISTRY SAVE SKIPPED | " +
                            $"Reason=Registry is empty but existing main/backup file contains data | " +
                            $"Records=0 | " +
                            $"ExistingFile={existingDataPath} | " +
                            $"ExistingBytes={existingFileSize}");

                        HandleStorageWriteFailure(
                            "fvg_registry.txt",
                            new InvalidDataException(
                                "Registry is empty while an existing registry file contains data."));

                        return;
                    }
                }
            }

            List<string> lines = new List<string>();

            foreach (FvgRecord record in _fvgRegistry.Values)
            {
                if (record == null || record.Formation == null)
                    continue;

                FvgFormation fvg = record.Formation;

                string line =
                    string.Join("|",
                        fvg.SymbolName,
                        fvg.TimeFrame.Name,
                        fvg.Direction,
                        fvg.FirstCandleOpenTime.ToString("O"),
                        fvg.MiddleCandleOpenTime.ToString("O"),
                        fvg.ThirdCandleOpenTime.ToString("O"),
                        fvg.FirstCandleCloseTime.ToString("O"),
                        fvg.MiddleCandleCloseTime.ToString("O"),
                        fvg.ThirdCandleCloseTime.ToString("O"),
                        fvg.LowerPrice.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        fvg.UpperPrice.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        fvg.FirstCandleHigh.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        fvg.FirstCandleLow.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        fvg.ThirdCandleHigh.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        fvg.ThirdCandleLow.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        record.DetectedTime.ToString("O"),
                        record.State,
                        record.IsActive,
                        record.MitigationTime?.ToString("O") ?? "",
                        record.MitigationPrice?.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) ?? "",
                        record.PriceAlertTriggered,
                        record.PriceAlertTriggeredTime?.ToString("O") ?? "",
                        record.PriceAlertId?.ToString() ?? "",
                        record.TradeEntryTpTarget?.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) ?? "",
                        record.TradeEntryTpTargetFrozen,
                        record.TradeEntryTpTargetSwept,
                        record.TradeEntryTpTargetSweptTime?.ToString("O") ?? string.Empty,
                        record.RecoveryConfirmationTime?.ToString("O") ?? string.Empty,
                        record.RecoveryScanCursor?.ToString("O") ?? string.Empty,
                        record.RecoveryTradeEntryTpTarget?.ToString(
                            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                        record.RecoveryTradeEntryTpTargetFrozen,
                        record.RecoveryTradeEntryTpTargetSwept,
                        record.RecoveryTradeEntryTpTargetSweptTime?.ToString("O") ?? string.Empty);

                lines.Add(line);
            }

            if (!IsFvgRegistrySnapshotSafeToSave(
                lines,
                allowedRemovedKeys,
                out int missingRecords))
            {
                Print(
                    $"FVG REGISTRY SAVE BLOCKED | " +
                    $"Reason=ExistingRecordsMissingFromSnapshot | " +
                    $"MissingRecords={missingRecords} | " +
                    $"CurrentRecords={lines.Count}");

                HandleStorageWriteFailure(
                    "fvg_registry.txt",
                    new InvalidDataException(
                        $"Registry snapshot rejected. MissingRecords={missingRecords}."));

                return;
            }

            SaveStorageLinesAtomically(
                FvgRegistryFilePath,
                lines,
                IsValidFvgRegistryLines,
                "FVG Registry");

            bool exists =
                System.IO.File.Exists(FvgRegistryFilePath);

            long length = exists
                ? new FileInfo(FvgRegistryFilePath).Length
                : -1;

            Print(
                $"FVG REGISTRY SAVED | " +
                $"Path={FvgRegistryFilePath} | " +
                $"Records={_fvgRegistry.Count} | " +
                $"FileExists={exists} | " +
                $"Bytes={length}");
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure("fvg_registry.txt", ex);
        }
    }

    private static DateTime ParseRegistryUtcTime(string value)
    {
        return DateTimeOffset.Parse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal |
            System.Globalization.DateTimeStyles.AdjustToUniversal
        ).UtcDateTime;
    }

    private void LoadFvgRegistry()
    {
        try
        {
            if (!System.IO.File.Exists(FvgRegistryFilePath) &&
                !System.IO.File.Exists(GetStorageBackupPath(FvgRegistryFilePath)))
            {
                Print(
                    "FVG REGISTRY LOAD | " +
                    "No existing registry or backup found.");

                return;
            }

            string[] lines =
                ReadStorageLinesWithBackup(
                    FvgRegistryFilePath,
                    IsValidFvgRegistryLines,
                    "FVG Registry");


            int loaded = 0;
            int skipped = 0;

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] parts = line.Split('|');

                if (parts.Length != 20 &&
                    parts.Length != 22 &&
                    parts.Length != 23 &&
                    parts.Length != 24 &&
                    parts.Length != 25 &&
                    parts.Length != 26 &&
                    parts.Length != 27 &&
                    parts.Length != 28 &&
                    parts.Length != 29 &&
                    parts.Length != 30 &&
                    parts.Length != 31 &&
                    parts.Length != 32 &&
                    parts.Length != 33)
                {
                    skipped++;

                    Print(
                        $"FVG REGISTRY RECORD SKIPPED | " +
                        $"Reason=InvalidFieldCount | " +
                        $"Fields={parts.Length} | " +
                        $"Expected=20 or 22 through 33");

                    continue;
                }

                string symbolName = parts[0];
                string timeframeName = parts[1];
                string directionText = parts[2];

                if (string.IsNullOrWhiteSpace(symbolName) ||
                    string.IsNullOrWhiteSpace(timeframeName) ||
                    string.IsNullOrWhiteSpace(directionText))
                {
                    skipped++;

                    Print(
                        $"FVG REGISTRY RECORD SKIPPED | " +
                        $"Reason=MissingIdentityFields");

                    continue;
                }

                try
                {
                    FvgDirection direction =
                        Enum.Parse<FvgDirection>(
                            parts[2]);

                    DateTime firstCandleOpenTime =
                        ParseRegistryUtcTime(parts[3]);

                    DateTime middleCandleOpenTime =
                        ParseRegistryUtcTime(parts[4]);

                    DateTime thirdCandleOpenTime =
                        ParseRegistryUtcTime(parts[5]);

                    DateTime firstCandleCloseTime =
                        parts.Length >= 20
                            ? ParseRegistryUtcTime(parts[6])
                            : GetCandleCloseTime(
                                firstCandleOpenTime,
                                TimeFrame.Parse(parts[1]));

                    DateTime middleCandleCloseTime =
                        parts.Length >= 20
                            ? ParseRegistryUtcTime(parts[7])
                            : GetCandleCloseTime(
                                middleCandleOpenTime,
                                TimeFrame.Parse(parts[1]));

                    DateTime thirdCandleCloseTime =
                        parts.Length >= 20
                            ? ParseRegistryUtcTime(parts[8])
                            : GetCandleCloseTime(
                                thirdCandleOpenTime,
                                TimeFrame.Parse(parts[1]));

                    double lowerPrice =
                        double.Parse(
                            parts[9],
                            System.Globalization.CultureInfo.InvariantCulture);

                    double upperPrice =
                        double.Parse(
                            parts[10],
                            System.Globalization.CultureInfo.InvariantCulture);

                    double firstCandleHigh =
                        double.Parse(
                            parts[11],
                            System.Globalization.CultureInfo.InvariantCulture);

                    double firstCandleLow =
                        double.Parse(
                            parts[12],
                            System.Globalization.CultureInfo.InvariantCulture);

                    double thirdCandleHigh =
                        double.Parse(
                            parts[13],
                            System.Globalization.CultureInfo.InvariantCulture);

                    double thirdCandleLow =
                        double.Parse(
                            parts[14],
                            System.Globalization.CultureInfo.InvariantCulture);

                    DateTime detectedTime =
                        ParseRegistryUtcTime(parts[15]);

                    FvgLifecycleState state =
                        Enum.Parse<FvgLifecycleState>(
                            parts[16]);

                    bool isActive =
                        bool.Parse(parts[17]);

                    DateTime? mitigationTime = null;

                    if (!string.IsNullOrWhiteSpace(parts[18]))
                    {
                        mitigationTime =
                            ParseRegistryUtcTime(parts[18]);
                    }

                    double? mitigationPrice = null;

                    if (!string.IsNullOrWhiteSpace(parts[19]))
                    {
                        mitigationPrice =
                            double.Parse(
                                parts[19],
                                System.Globalization.CultureInfo.InvariantCulture);
                    }

                    bool priceAlertTriggered = false;

                    DateTime? priceAlertTriggeredTime = null;

                    long? priceAlertId = null;

                    if (parts.Length >= 22)
                    {
                        priceAlertTriggered = bool.Parse(parts[20]);

                        if (!string.IsNullOrWhiteSpace(parts[21]))
                        {
                            priceAlertTriggeredTime = ParseRegistryUtcTime(parts[21]);
                        }
                    }

                    if (parts.Length >= 23 &&
                        !string.IsNullOrWhiteSpace(parts[22]))
                    {
                        priceAlertId = long.Parse(parts[22]);
                    }

                    double? tradeEntryTpTarget = null;

                    if (parts.Length >= 24 &&
                        !string.IsNullOrWhiteSpace(parts[23]))
                    {
                        tradeEntryTpTarget =
                            double.Parse(
                                parts[23],
                                System.Globalization.CultureInfo.InvariantCulture);
                    }

                    bool tradeEntryTpTargetFrozen =
                        parts.Length >= 25 &&
                        bool.Parse(parts[24]);

                    bool tradeEntryTpTargetSwept =
                        parts.Length >= 26 &&
                        bool.Parse(parts[25]);

                    DateTime? tradeEntryTpTargetSweptTime = null;

                    if (parts.Length >= 27 &&
                        !string.IsNullOrWhiteSpace(parts[26]))
                    {
                        tradeEntryTpTargetSweptTime =
                            ParseRegistryUtcTime(parts[26]);
                    }

                    DateTime? recoveryConfirmationTime = null;

                    if (parts.Length >= 28 &&
                        !string.IsNullOrWhiteSpace(parts[27]))
                    {
                        recoveryConfirmationTime =
                            ParseRegistryUtcTime(parts[27]);
                    }

                    DateTime? recoveryScanCursor = null;

                    if (parts.Length >= 29 &&
                        !string.IsNullOrWhiteSpace(parts[28]))
                    {
                        recoveryScanCursor =
                            ParseRegistryUtcTime(parts[28]);
                    }

                    double? recoveryTradeEntryTpTarget = null;

                    if (parts.Length >= 30 &&
                        !string.IsNullOrWhiteSpace(parts[29]))
                    {
                        recoveryTradeEntryTpTarget =
                            double.Parse(
                                parts[29],
                                System.Globalization.CultureInfo.InvariantCulture);
                    }

                    bool recoveryTradeEntryTpTargetFrozen =
                        parts.Length >= 31 &&
                        bool.Parse(parts[30]);

                    bool recoveryTradeEntryTpTargetSwept =
                        parts.Length >= 32 &&
                        bool.Parse(parts[31]);

                    DateTime? recoveryTradeEntryTpTargetSweptTime = null;

                    if (parts.Length >= 33 &&
                        !string.IsNullOrWhiteSpace(parts[32]))
                    {
                        recoveryTradeEntryTpTargetSweptTime =
                            ParseRegistryUtcTime(parts[32]);
                    }


                    FvgFormation formation =
                        new FvgFormation
                        {
                            SymbolName = parts[0],
                            TimeFrame = TimeFrame.Parse(parts[1]),
                            Direction = direction,

                            FirstCandleOpenTime =
                                firstCandleOpenTime,

                            MiddleCandleOpenTime =
                                middleCandleOpenTime,

                            ThirdCandleOpenTime =
                                thirdCandleOpenTime,

                            FirstCandleCloseTime =
                                firstCandleCloseTime,

                            MiddleCandleCloseTime =
                                middleCandleCloseTime,

                            ThirdCandleCloseTime =
                                thirdCandleCloseTime,

                            LowerPrice =
                                lowerPrice,

                            UpperPrice =
                                upperPrice,

                            FirstCandleHigh =
                                firstCandleHigh,

                            FirstCandleLow =
                                firstCandleLow,

                            ThirdCandleHigh =
                                thirdCandleHigh,

                            ThirdCandleLow =
                                thirdCandleLow
                        };

                    FvgRecord record =
                        new FvgRecord
                        {
                            Formation = formation,
                            DetectedTime = detectedTime,
                            State = state,
                            IsActive = isActive,
                            MitigationTime = mitigationTime,
                            MitigationPrice = mitigationPrice,
                            PriceAlertTriggered = priceAlertTriggered,
                            PriceAlertTriggeredTime = priceAlertTriggeredTime,
                            PriceAlertId = priceAlertId,
                            TradeEntryTpTarget = tradeEntryTpTarget,
                            TradeEntryTpTargetFrozen = tradeEntryTpTargetFrozen,
                            TradeEntryTpTargetSwept = tradeEntryTpTargetSwept,
                            TradeEntryTpTargetSweptTime = tradeEntryTpTargetSweptTime,

                            RecoveryConfirmationTime = recoveryConfirmationTime,
                            RecoveryScanCursor = recoveryScanCursor,
                            RecoveryTradeEntryTpTarget = recoveryTradeEntryTpTarget,
                            RecoveryTradeEntryTpTargetFrozen = recoveryTradeEntryTpTargetFrozen,
                            RecoveryTradeEntryTpTargetSwept = recoveryTradeEntryTpTargetSwept,
                            RecoveryTradeEntryTpTargetSweptTime = recoveryTradeEntryTpTargetSweptTime
                        };

                    if (_fvgRegistry.ContainsKey(record.Key))
                    {
                        skipped++;

                        Print(
                            $"FVG REGISTRY RECORD SKIPPED | " +
                            $"Reason=DuplicateNormalizedFvgKey | " +
                            $"Key={record.Key}");

                        continue;
                    }

                    _fvgRegistry.Add(record.Key, record);

                    loaded++;
                }
                catch
                {
                    skipped++;
                }
            }

            if (skipped > 0)
            {
                _fvgRegistry.Clear();
                _storageRecoveryFailed = true;

                Print(
                    $"FVG REGISTRY LOAD ABORTED | " +
                    $"Loaded={loaded} | " +
                    $"Skipped={skipped} | " +
                    "Reason=OneOrMoreRecordsCouldNotBeLoaded");

                return;
            }

            Print(
                $"FVG REGISTRY LOADED | " +
                $"Records={loaded} | " +
                $"Skipped={skipped}");
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                $"FVG REGISTRY RECOVERY FAILED | " +
                $"Path={FvgRegistryFilePath} | " +
                $"Error={ex}");
        }
    }

    private void LoadFvgCheckpoints()
    {
        try
        {
            _lastProcessedBarTimes.Clear();

            if (!System.IO.File.Exists(FvgCheckpointFilePath) &&
                !System.IO.File.Exists(GetStorageBackupPath(FvgCheckpointFilePath)))
            {
                Print(
                    "FVG CHECKPOINT LOAD | " +
                    "No existing checkpoint or backup found.");

                return;
            }

            string[] lines =
                ReadStorageLinesWithBackup(
                    FvgCheckpointFilePath,
                    IsValidCheckpointLines,
                    "FVG Checkpoints");
                    

            int loaded = 0;
            int skipped = 0;

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] parts = line.Split('|');

                if (parts.Length < 3)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    string symbolName = parts[0];
                    TimeFrame timeFrame = TimeFrame.Parse(parts[1]);

                    DateTime lastProcessedTime =
                        ParseRegistryUtcTime(parts[2]);

                    string seriesKey =
                        GetSeriesKey(symbolName, timeFrame);

                    _lastProcessedBarTimes[seriesKey] =
                        lastProcessedTime;

                    loaded++;
                }
                catch
                {
                    skipped++;
                }
            }

            Print(
                $"FVG CHECKPOINTS LOADED | " +
                $"Loaded={loaded} | " +
                $"Skipped={skipped}");
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                $"FVG CHECKPOINT RECOVERY FAILED | " +
                $"Path={FvgCheckpointFilePath} | " +
                $"Error={ex}");
        }
    }

    private void SaveFvgCheckpoints()
    {
        try
        {
            Directory.CreateDirectory(BotDataPath);

            List<string> lines = new List<string>();

            foreach (KeyValuePair<string, DateTime> checkpoint
                     in _lastProcessedBarTimes)
            {
                string[] seriesParts =
                    checkpoint.Key.Split('|');

                if (seriesParts.Length < 2)
                    continue;

                lines.Add(
                    string.Join("|",
                        seriesParts[0],
                        seriesParts[1],
                        checkpoint.Value.ToString("O")));
            }

            SaveStorageLinesAtomically(
                FvgCheckpointFilePath,
                lines,
                IsValidCheckpointLines,
                "FVG Checkpoints");

            Print(
                $"FVG CHECKPOINTS SAVED | " +
                $"Series={_lastProcessedBarTimes.Count} | " +
                $"Path={FvgCheckpointFilePath}");
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure("fvg_checkpoints.txt", ex);
        }
    }

    private void InitializeMissingFvgCheckpoints()
    {
        foreach (KeyValuePair<string, Bars> series
                 in _barsBySeries)
        {
            Bars bars = series.Value;

            if (bars == null || bars.Count < 3)
                continue;

            if (_lastProcessedBarTimes.ContainsKey(series.Key))
                continue;

            Print(
                $"FVG CHECKPOINT MISSING | " +
                $"{bars.SymbolName} | " +
                $"{GetTimeframeLabel(bars.TimeFrame)} | " +
                $"Historical reconciliation will start from earliest available closed candle.");
        }
    }

    private DateTime GetCandleCloseTime(
        DateTime openTime,
        TimeFrame timeFrame)
    {
        if (timeFrame == TimeFrame.Hour4)
            return openTime.AddHours(4);

        if (timeFrame == TimeFrame.Daily)
            return openTime.AddDays(1);

        if (timeFrame == TimeFrame.Weekly)
            return openTime.AddDays(7);

        if (timeFrame == TimeFrame.Monthly)
            return openTime.AddMonths(1);

        throw new InvalidOperationException(
            $"Unsupported FVG timeframe for close-time calculation: {timeFrame.Name}");
    }

    private bool HasRecoveryHistoryCoverage(
        FvgFormation fvg,
        Bars ltfBars,
        DateTime recoveryStartTime)
    {
        if (fvg == null || ltfBars == null ||
            ltfBars.Count < 2)
            return false;

        // LTF history must reach the recovery starting point.
        if (ltfBars.OpenTimes[0].ToUniversalTime() >
            recoveryStartTime.ToUniversalTime())
            return false;

        string htfKey =
            GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(
                htfKey, out Bars htfBars) ||
            htfBars == null ||
            htfBars.Count < 2)
            return false;

        // HTF history must reach the original C3.
        if (htfBars.OpenTimes[0].ToUniversalTime() >
            fvg.ThirdCandleOpenTime.ToUniversalTime())
            return false;

        return true;
    }

    private bool IsRecoveryBoundaryTouched(
        FvgFormation htfFvg,
        Bars ltfBars,
        int ltfIndex)
    {
        if (htfFvg == null ||
            ltfBars == null ||
            ltfIndex < 0 ||
            ltfIndex >= ltfBars.Count)
        {
            return false;
        }

        DateTime ltfOpenTime =
            ltfBars.OpenTimes[ltfIndex].ToUniversalTime();

        DateTime htfConfirmationTime =
            htfFvg.ThirdCandleCloseTime.ToUniversalTime();

        // Never use an LTF candle that opened before HTF C3 closed.
        if (ltfOpenTime < htfConfirmationTime)
            return false;

        if (htfFvg.Direction == FvgDirection.Bullish)
        {
            // Bullish recovery: retracement to the upper boundary.
            return ltfBars.LowPrices[ltfIndex] <=
                   htfFvg.UpperPrice;
        }

        // Bearish recovery: retracement to the lower boundary.
        return ltfBars.HighPrices[ltfIndex] >=
               htfFvg.LowerPrice;
    }


    private bool SyncHistoricalPriceAlertFromRecovery(
        FvgRecord record)
    {
        if (record == null ||
            record.Formation == null ||
            !record.RecoveryConfirmationTime.HasValue ||
            record.PriceAlertTriggered)
        {
            return false;
        }

        FvgFormation fvg = record.Formation;

        DateTime historicalTriggerTime =
            record.RecoveryConfirmationTime.Value;

        record.PriceAlertTriggeredTime =
            historicalTriggerTime;

        record.PriceAlertTriggered = true;

        // Keep the actual Price Alert target separate
        // from the independent Recovery target.
        if (!record.TradeEntryTpTarget.HasValue)
        {
            record.TradeEntryTpTarget =
                CalculateTradeEntryTpTarget(
                    fvg,
                    historicalTriggerTime);
        }

        record.TradeEntryTpTargetFrozen =
            record.TradeEntryTpTarget.HasValue;

        // Remove the platform alert if this FVG owns it
        // exclusively. Do not remove another FVG's alert.
        if (record.PriceAlertId.HasValue)
        {
            long alertId = record.PriceAlertId.Value;

            if (!IsPriceAlertIdOwnedByAnotherFvg(
                    alertId,
                    record.Key))
            {
                PriceAlert alert =
                    PriceAlerts.Find(alertId);

                if (alert != null)
                {
                    bool removed =
                        PriceAlerts.Remove(alert);

                    Print(
                        $"HISTORICAL PRICE ALERT CLEANUP | " +
                        $"FVG={record.Key} | " +
                        $"AlertId={alertId} | " +
                        $"Removed={removed}");
                }
            }

            SetFvgPriceAlertId(record, null);
        }

        InvalidateTrappedOrderflowCache();

        string dashboardKey =
            GetPriceAlertDashboardKey(
                fvg.SymbolName,
                fvg.TimeFrame);

        if (!_latestTriggeredPriceAlertBySymbolAndTimeFrame.TryGetValue(
                dashboardKey,
                out FvgRecord existingRecord) ||
            !existingRecord.PriceAlertTriggeredTime.HasValue ||
            historicalTriggerTime >
            existingRecord.PriceAlertTriggeredTime.Value)
        {
            _latestTriggeredPriceAlertBySymbolAndTimeFrame[
                dashboardKey] = record;
        }

        Print(
            $"FVG HISTORICAL PRICE ALERT RECOVERED | " +
            $"Symbol={fvg.SymbolName} | " +
            $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"Direction={GetDirectionLabel(fvg.Direction)} | " +
            $"FVG={fvg.Key} | " +
            $"TriggerTime={historicalTriggerTime:O} | " +
            $"TradeEntryTarget={record.TradeEntryTpTarget}");

        return true;
    }


    private bool ProcessRecoveryForLtfBars(
        Bars ltfBars,
        int lastClosedIndex,
        bool deferPersistence = false)
    {
        if (ltfBars == null ||
            lastClosedIndex < 0 ||
            lastClosedIndex >= ltfBars.Count)
            return false;

        // Replace the if/else block at the top of ProcessRecoveryForLtfBars with:
        TimeFrame[] candidateHtfs = GetMappedHtfTimeFrames(ltfBars.TimeFrame);

        if (candidateHtfs.Length == 0)
            return false;

        bool changed = false;
        bool signalStateChanged = false;

        foreach (TimeFrame htfTimeFrame in candidateHtfs)
        {
            string htfKey = GetSeriesKey(ltfBars.SymbolName, htfTimeFrame);

            if (!_fvgRecordsBySeries.TryGetValue(htfKey, out List<FvgRecord> records))
                continue;

            // Keep your existing foreach (FvgRecord record in records) loop inside here
            foreach (FvgRecord record in records)
            {
                if (record?.Formation == null ||
                    !record.IsActive ||
                    record.State != FvgLifecycleState.Active)
                {
                    continue;
                }

                            
                FvgFormation fvg = record.Formation;

                // Restore Price Alert state from an already-persisted
                // historical recovery confirmation.
                if (SyncHistoricalPriceAlertFromRecovery(record))
                {
                    changed = true;
                    signalStateChanged = true;
                }

                // Preserve the first recovered target sweep permanently.
                if (record.RecoveryTradeEntryTpTargetSwept)
                    continue;


                DateTime recoveryStartTime =
                    record.RecoveryConfirmationTime ??
                    fvg.ThirdCandleCloseTime;

                if (!HasRecoveryHistoryCoverage(
                        fvg,
                        ltfBars,
                        recoveryStartTime))
                {
                    continue;
                }

                int firstIndex = 0;

                if (record.RecoveryScanCursor.HasValue)
                {
                    int low = 0;
                    int high = lastClosedIndex + 1;

                    while (low < high)
                    {
                        int mid = low + (high - low) / 2;

                        DateTime midClose = GetCandleCloseTime(
                            ltfBars.OpenTimes[mid],
                            ltfBars.TimeFrame);

                        if (midClose.ToUniversalTime() <=
                            record.RecoveryScanCursor.Value.ToUniversalTime())
                        {
                            low = mid + 1;
                        }
                        else
                        {
                            high = mid;
                        }
                    }

                    firstIndex = low;
                }
                else
                {
                    // On the first scan, skip all LTF candles
                    // that opened before the HTF C3 close.
                    DateTime recoveryStartUtc =
                        fvg.ThirdCandleCloseTime.ToUniversalTime();

                    int low = 0;
                    int high = lastClosedIndex + 1;

                    while (low < high)
                    {
                        int mid = low + (high - low) / 2;

                        if (ltfBars.OpenTimes[mid].ToUniversalTime() <
                            recoveryStartUtc)
                        {
                            low = mid + 1;
                        }
                        else
                        {
                            high = mid;
                        }
                    }

                    firstIndex = low;
                }

                for (int i = firstIndex; i <= lastClosedIndex; i++)
                {
                    DateTime candleOpen = ltfBars.OpenTimes[i];
                    DateTime candleClose =
                        GetCandleCloseTime(candleOpen, ltfBars.TimeFrame);

                    if (record.RecoveryScanCursor.HasValue &&
                        candleClose.ToUniversalTime() <=
                        record.RecoveryScanCursor.Value.ToUniversalTime())
                        continue;

                    // A recovery confirmation candle cannot also sweep its target.
                    if (record.RecoveryConfirmationTime.HasValue &&
                        candleClose.ToUniversalTime() <=
                        record.RecoveryConfirmationTime.Value.ToUniversalTime())
                    {
                        continue;
                    }

                    // Stage A: Find the first recovery boundary touch.
                    if (!record.RecoveryConfirmationTime.HasValue)
                    {
                        if (candleOpen.ToUniversalTime() <
                            fvg.ThirdCandleCloseTime.ToUniversalTime())
                            continue;

                        if (!IsRecoveryBoundaryTouched(fvg, ltfBars, i))
                        {
                            record.RecoveryScanCursor = candleClose;
                            changed = true;
                            continue;
                        }

                        
                        DateTime confirmationTime = candleClose;

                        // Record the genuine historical boundary tap first.
                        // Target reconstruction must not prevent Price Alert recovery.
                        record.RecoveryConfirmationTime = confirmationTime;
                        record.RecoveryScanCursor = confirmationTime;

                        changed = true;
                        signalStateChanged = true;

                        // Restore the normal Price Alert state independently.
                        if (SyncHistoricalPriceAlertFromRecovery(record))
                        {
                            changed = true;
                            signalStateChanged = true;
                        }

                        // Calculate the separate Recovery target if possible.
                        // If unavailable, Stage B will retry it on a later scan.
                        double? recoveredTarget =
                            CalculateTradeEntryTpTarget(
                                fvg,
                                confirmationTime);

                        if (recoveredTarget.HasValue)
                        {
                            record.RecoveryTradeEntryTpTarget =
                                recoveredTarget.Value;

                            record.RecoveryTradeEntryTpTargetFrozen = true;
                        }

                        continue;

                    }

                    // Stage B: Monitor only candles after confirmation.
                    if (!record.RecoveryTradeEntryTpTarget.HasValue)
                    {
                        double? recoveredTarget =
                            CalculateTradeEntryTpTarget(
                                fvg,
                                record.RecoveryConfirmationTime);

                        if (!recoveredTarget.HasValue)
                            break;

                        record.RecoveryTradeEntryTpTarget =
                            recoveredTarget.Value;

                        record.RecoveryTradeEntryTpTargetFrozen = true;
                        changed = true;
                        signalStateChanged = true;
                    }

                    if (!record.RecoveryTradeEntryTpTargetFrozen)
                        break;

                    double target =
                        record.RecoveryTradeEntryTpTarget.Value;

                    bool swept =
                        fvg.Direction == FvgDirection.Bullish
                            ? ltfBars.HighPrices[i] >= target
                            : ltfBars.LowPrices[i] <= target;

                    record.RecoveryScanCursor = candleClose;
                    changed = true;

                    if (swept)
                    {
                        record.RecoveryTradeEntryTpTargetSwept = true;
                        record.RecoveryTradeEntryTpTargetSweptTime = candleClose;

                        signalStateChanged = true;

                        break;
                    }
                }
            }
        }

        if (changed)
        {
            if (deferPersistence)
            {
                _recoveryRegistrySavePending = true;
            }
            else
            {
                SaveFvgRegistry();

                // Never rebuild signals from recovery state
                // that could not be persisted.
                if (_storageWriteFailed)
                    return changed;
            }
        }

        if (signalStateChanged)
        {
            if (deferPersistence)
            {
                _recoveryBatchSignalRebuildPending = true;
            }
            else if (_startupCompleted)
            {
                RebuildTradeEntrySignalsAfterLifecycleRevalidation();
                RebuildPossibleCandidateSignalsFromRegistry();
            }
            else
            {
                _recoverySignalRebuildPending = true;
            }
        }

        return changed;
    }


    private void ProcessRecoveryForAllLoadedLtfBars()
    {
        foreach (Bars bars in _barsBySeries.Values)
        {
            if (bars == null || bars.Count < 2)
                continue;

            if (bars.TimeFrame != TimeFrame.Daily &&
                bars.TimeFrame != TimeFrame.Hour4)
                continue;

            ProcessRecoveryForLtfBars(
                bars,
                bars.Count - 2,
                true);
        }

        // Persist all recovery changes together.
        if (!_recoveryRegistrySavePending)
            return;

        SaveFvgRegistry();

        // Do not rebuild signals unless persistence succeeded.
        if (_storageWriteFailed)
            return;

        _recoveryRegistrySavePending = false;

        if (_recoveryBatchSignalRebuildPending)
        {
            _recoveryBatchSignalRebuildPending = false;

            if (_startupCompleted)
            {
                RebuildTradeEntrySignalsAfterLifecycleRevalidation();
                RebuildPossibleCandidateSignalsFromRegistry();
            }
            else
            {
                _recoverySignalRebuildPending = true;
            }
        }
    }


    private void ProcessRecoveryForChangedHistory(Bars changedBars)
    {
        if (changedBars == null || changedBars.Count < 2)
            return;

        string symbolName = changedBars.SymbolName;

        TimeFrame[] affectedLtfTimeFrames;

        if (changedBars.TimeFrame == TimeFrame.Monthly)
            affectedLtfTimeFrames = new[] { TimeFrame.Daily };
        else if (changedBars.TimeFrame == TimeFrame.Weekly)
            affectedLtfTimeFrames = new[] { TimeFrame.Hour4 };
        else if (changedBars.TimeFrame == TimeFrame.Daily)
            affectedLtfTimeFrames = new[]
            {
                TimeFrame.Daily,
                TimeFrame.Hour4
            };
        else if (changedBars.TimeFrame == TimeFrame.Hour4)
            affectedLtfTimeFrames = new[] { TimeFrame.Hour4 };
        else
            return;

        foreach (TimeFrame ltfTimeFrame in affectedLtfTimeFrames)
        {
            string seriesKey =
                GetSeriesKey(symbolName, ltfTimeFrame);

            if (!_barsBySeries.TryGetValue(
                    seriesKey,
                    out Bars ltfBars) ||
                ltfBars == null ||
                ltfBars.Count < 2)
            {
                continue;
            }

            ProcessRecoveryForLtfBars(
                ltfBars,
                ltfBars.Count - 2,
                true);
        }

        if (_recoveryRegistrySavePending)
        {
            SaveFvgRegistry();

            if (_storageWriteFailed)
                return;

            _recoveryRegistrySavePending = false;
        }

        if (_recoveryBatchSignalRebuildPending)
        {
            _recoveryBatchSignalRebuildPending = false;
            _recoverySignalRebuildPending = true;
        }
    }

    private void FlushRecoverySignalRebuildIfReady()
    {
        if (_isStopping ||
            !_startupCompleted ||
            _storageWriteFailed ||
            _recoveryHistoryLoadsInProgress.Count > 0)
        {
            return;
        }

        if (!_recoverySignalRebuildPending &&
            !_recoveryBatchSignalRebuildPending)
        {
            return;
        }

        _recoverySignalRebuildPending = false;
        _recoveryBatchSignalRebuildPending = false;

        RebuildTradeEntrySignalsAfterLifecycleRevalidation();
        RebuildPossibleCandidateSignalsFromRegistry();

        Print(
            "RECOVERY SIGNAL REBUILD COMPLETE | " +
            "Reason=Historical loading sequence completed");
    }

    private void StartHourlyLifecycleHistoryLoading()
    {
        if (_isStopping ||
            _recoveryHistoryLoadsInProgress.Count > 0)
        {
            return;
        }

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record?.Formation == null)
                continue;

            FvgFormation fvg = record.Formation;

            // Focus 2: repair incomplete Hourly FVG lifecycle history.
            if (fvg.TimeFrame != TimeFrame.Hour4)
                continue;

            string seriesKey =
                GetSeriesKey(
                    fvg.SymbolName,
                    fvg.TimeFrame);

            if (!_barsBySeries.TryGetValue(
                    seriesKey,
                    out Bars bars) ||
                bars == null ||
                bars.Count < 2)
            {
                continue;
            }

            if (bars.OpenTimes[0].ToUniversalTime() >
                fvg.ThirdCandleOpenTime.ToUniversalTime())
            {
                RequestRecoveryHistoryLoad(bars);
                return;
            }
        }
    }
        
    private void StartRecoveryHistoryLoading()
    {
        // if cBot is Stopping / Shutting Down
        if (_isStopping)
            return;

        if (_recoveryHistoryLoadsInProgress.Count > 0)
            return;

        foreach (Bars ltfBars in _barsBySeries.Values)
        {
            if (ltfBars == null || ltfBars.Count < 2)
                continue;

            // Inside foreach (Bars ltfBars in _barsBySeries.Values):
            TimeFrame[] candidateHtfs = GetMappedHtfTimeFrames(ltfBars.TimeFrame);
            
            if (candidateHtfs.Length == 0)
                continue;

            foreach (TimeFrame htfTimeFrame in candidateHtfs)
            {
                string htfKey = GetSeriesKey(ltfBars.SymbolName, htfTimeFrame);

                if (!_fvgRecordsBySeries.TryGetValue(htfKey, out List<FvgRecord> records))
                    continue;

                // Keep your existing Bars barsToLoad check inside here
                Bars barsToLoad = null;

                foreach (FvgRecord record in records)
                {
                    if (record?.Formation == null ||
                        !record.IsActive ||
                        record.State != FvgLifecycleState.Active ||
                        record.RecoveryTradeEntryTpTargetSwept)
                    {
                        continue;
                    }

                    FvgFormation fvg = record.Formation;

                    DateTime ltfStart =
                        record.RecoveryConfirmationTime ??
                        fvg.ThirdCandleCloseTime;

                    // Load older LTF history if required.
                    if (ltfBars.OpenTimes[0].ToUniversalTime() >
                        ltfStart.ToUniversalTime())
                    {
                        barsToLoad = ltfBars;
                        break;
                    }

                    // Load older HTF history required for target calculation.
                    if (!_barsBySeries.TryGetValue(
                            htfKey, out Bars htfBars) ||
                        htfBars == null ||
                        htfBars.Count < 2)
                        continue;

                    if (htfBars.OpenTimes[0].ToUniversalTime() >
                        fvg.ThirdCandleOpenTime.ToUniversalTime())
                    {
                        barsToLoad = htfBars;
                        break;
                    }
                }

                if (barsToLoad != null)
                {
                    RequestRecoveryHistoryLoad(barsToLoad);
                    return;
                }
            }
        }
    }

    private void RequestRecoveryHistoryLoad(Bars bars)
    {
        // if cBot is Stopping / Shutting Down
        if (_isStopping)
            return;

        if (bars == null)
            return;

        string key =
            GetSeriesKey(bars.SymbolName, bars.TimeFrame);

        if (_recoveryHistoryLoadsInProgress.Contains(key) ||
            _recoveryHistoryLoadsExhausted.Contains(key))
            return;

        _recoveryHistoryLoadsInProgress.Add(key);

        SetProcessingLoader("Loading Historical Data...");

        try
        {
            bars.LoadMoreHistoryAsync(
                OnRecoveryHistoryLoadCompleted);
        }
        catch (Exception ex)
        {
            _recoveryHistoryLoadsInProgress.Remove(key);
            _recoveryHistoryLoadsExhausted.Add(key);

            Print(
                $"RECOVERY HISTORY LOAD FAILED | " +
                $"Series={key} | Error={ex.Message}");

            RefreshRecoveryProcessingLoader();
        }
    }

    private void OnRecoveryHistoryLoadCompleted(
        BarsHistoryLoadedEventArgs args)
    {
        // if cBot is Stopping / Shutting Down
        if (_isStopping)
            return;

        if (args?.Bars == null)
            return;

        string key =
            GetSeriesKey(
                args.Bars.SymbolName,
                args.Bars.TimeFrame);

        _recoveryHistoryLoadsInProgress.Remove(key);

        if (args.Count <= 0)
        {
            _recoveryHistoryLoadsExhausted.Add(key);

            Print(
                $"RECOVERY HISTORY LIMIT REACHED | " +
                $"Series={key} | " +
                $"Earliest={args.Bars.OpenTimes[0]:O}");

            StartRecoveryHistoryLoading();
            StartHourlyLifecycleHistoryLoading();

            FlushRecoverySignalRebuildIfReady();

            RefreshRecoveryProcessingLoader();

            return;
        }

        Print(
            $"RECOVERY HISTORY EXTENDED | " +
            $"Series={key} | " +
            $"Added={args.Count} | " +
            $"Total={args.Bars.Count}");

        // Recheck all recovery pairs because the loaded series
        // may be either an LTF series or an HTF target series.
        System.Diagnostics.Stopwatch recoveryStopwatch =
        System.Diagnostics.Stopwatch.StartNew();

        ProcessRecoveryForChangedHistory(args.Bars);

        // Hourly lifecycle revalidation is already performed
        // by OnFvgBarsHistoryLoaded for these same Bars.
        // Keep the signal rebuild request, but do not scan twice.
        if (args.Bars.TimeFrame == TimeFrame.Hour4 &&
            !_storageWriteFailed)
        {
            _recoverySignalRebuildPending = true;
        }

        recoveryStopwatch.Stop();

        Print(
            $"RECOVERY HISTORY SCAN PERFORMANCE | " +
            $"Series={key} | " +
            $"Duration={recoveryStopwatch.ElapsedMilliseconds}ms");

        StartRecoveryHistoryLoading();
        StartHourlyLifecycleHistoryLoading();

        FlushRecoverySignalRebuildIfReady();

        RefreshRecoveryProcessingLoader();
    }

    /* private bool IsSessionOpeningGapOnly(
        Bars bars,
        int c1,
        int c2,
        int c3,
        FvgDirection direction)
    {
        if (bars == null ||
            c1 < 0 ||
            c2 < 0 ||
            c3 < 0 ||
            c3 >= bars.Count)
        {
            return false;
        }

        // Apply this filter to the HTF price-alert timeframes.
        if (bars.TimeFrame != TimeFrame.Monthly &&
            bars.TimeFrame != TimeFrame.Weekly &&
            bars.TimeFrame != TimeFrame.Daily)
        {
            return false;
        }

        double c1Close = bars.ClosePrices[c1];
        double c2Open = bars.OpenPrices[c2];

        double c3High = bars.HighPrices[c3];
        double c3Low = bars.LowPrices[c3];

        if (direction == FvgDirection.Bullish)
        {
            // The opening jump must cover the ENTIRE
            // C1-high to C3-low FVG zone.
            return c1Close <= bars.HighPrices[c1] &&
                   c2Open >= c3Low;
        }

        // The opening jump must cover the ENTIRE
        // C3-high to C1-low FVG zone.
        return c2Open <= c3High &&
               c1Close >= bars.LowPrices[c1];
    }

    private bool IsSessionOpeningGapOnly(
        FvgFormation fvg)
    {
        if (fvg == null ||
            (fvg.TimeFrame != TimeFrame.Monthly &&
             fvg.TimeFrame != TimeFrame.Weekly &&
             fvg.TimeFrame != TimeFrame.Daily))
        {
            return false;
        }

        string seriesKey =
            GetSeriesKey(
                fvg.SymbolName,
                fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(
                seriesKey,
                out Bars bars) ||
            bars == null)
        {
            return false;
        }

        int c1 = -1;
        int c2 = -1;
        int c3 = -1;

        for (int i = 0; i < bars.Count; i++)
        {
            if (bars.OpenTimes[i] == fvg.FirstCandleOpenTime)
                c1 = i;

            if (bars.OpenTimes[i] == fvg.MiddleCandleOpenTime)
                c2 = i;

            if (bars.OpenTimes[i] == fvg.ThirdCandleOpenTime)
                c3 = i;
        }

        if (c1 < 0 || c2 < 0 || c3 < 0)
            return false;

        return IsSessionOpeningGapOnly(
            bars,
            c1,
            c2,
            c3,
            fvg.Direction);
    } */

    private bool TryDetectFvg(
        Bars bars,
        int thirdCandleIndex,
        out FvgFormation fvg,
        bool barsEndWithClosedCandle = false)
    {

        fvg = null;

        if (bars == null || bars.Count < 3)
            return false;

        // Normal Bars collection:
        // Count - 1 may be live, so the last confirmed bar is Count - 2.
        //
        // BarClosed event collection:
        // The live bar is omitted, so the final element is confirmed closed.
        int lastConfirmedClosedIndex =
            bars.Count - (barsEndWithClosedCandle ? 1 : 2);

        if (thirdCandleIndex < 2 ||
            thirdCandleIndex > lastConfirmedClosedIndex)
        {
            return false;
        }

        int c1 = thirdCandleIndex - 2;
        int c2 = thirdCandleIndex - 1;
        int c3 = thirdCandleIndex;

        double c1High = bars.HighPrices[c1];
        double c1Low = bars.LowPrices[c1];

        double c3High = bars.HighPrices[c3];
        double c3Low = bars.LowPrices[c3];

        DateTime c1Time = bars.OpenTimes[c1];
        DateTime c2Time = bars.OpenTimes[c2];
        DateTime c3Time = bars.OpenTimes[c3];

        DateTime c1CloseTime =
            GetCandleCloseTime(c1Time, bars.TimeFrame);

        DateTime c2CloseTime =
            GetCandleCloseTime(c2Time, bars.TimeFrame);

        DateTime c3CloseTime =
            GetCandleCloseTime(c3Time, bars.TimeFrame);

        // C1, C2 and C3 must all be confirmed closed candles.
        // Never register an FVG using a still-forming C3.
        if (c3CloseTime.ToUniversalTime() > Server.Time.ToUniversalTime())
        {
            return false;
        } 

        // ICT-style three-candle Bullish FVG 🔼🟩:
        // Low of C3 candle is Above High of C1 candle.
        if (c3Low > c1High)
        {
            /* if (IsSessionOpeningGapOnly(
                    bars,
                    c1,
                    c2,
                    c3,
                    FvgDirection.Bullish))
            {
                Print(
                    $"FVG REJECTED | Session opening jump covers entire bullish FVG | " +
                    $"Symbol={bars.SymbolName} | " +
                    $"Timeframe={bars.TimeFrame.Name} | " +
                    $"C1Close={bars.ClosePrices[c1]} | " +
                    $"C2Open={bars.OpenPrices[c2]} | " +
                    $"FVG={c1High} - {c3Low}");

                return false;
            } */
            
            fvg = new FvgFormation
            {
                SymbolName = bars.SymbolName,
                TimeFrame = bars.TimeFrame,
                Direction = FvgDirection.Bullish,

                FirstCandleOpenTime = c1Time,
                MiddleCandleOpenTime = c2Time,
                ThirdCandleOpenTime = c3Time,

                FirstCandleCloseTime = c1CloseTime,
                MiddleCandleCloseTime = c2CloseTime,
                ThirdCandleCloseTime = c3CloseTime,

                LowerPrice = c1High,
                UpperPrice = c3Low,

                FirstCandleHigh = c1High,
                FirstCandleLow = c1Low,

                ThirdCandleHigh = c3High,
                ThirdCandleLow = c3Low
            };

            return true;
        }

        // ICT-style three-candle Bearish FVG 🔽🟥:
        // High of C3 candle is Below Low of C1 candle.
        if (c3High < c1Low)
        {
            /* if (IsSessionOpeningGapOnly(
                    bars,
                    c1,
                    c2,
                    c3,
                    FvgDirection.Bearish))
            {
                Print(
                    $"FVG REJECTED | Session opening jump covers entire bearish FVG | " +
                    $"Symbol={bars.SymbolName} | " +
                    $"Timeframe={bars.TimeFrame.Name} | " +
                    $"C1Close={bars.ClosePrices[c1]} | " +
                    $"C2Open={bars.OpenPrices[c2]} | " +
                    $"FVG={c3High} - {c1Low}");

                return false;
            } */
            
            fvg = new FvgFormation
            {
                SymbolName = bars.SymbolName,
                TimeFrame = bars.TimeFrame,
                Direction = FvgDirection.Bearish,

                FirstCandleOpenTime = c1Time,
                MiddleCandleOpenTime = c2Time,
                ThirdCandleOpenTime = c3Time,

                FirstCandleCloseTime = c1CloseTime,
                MiddleCandleCloseTime = c2CloseTime,
                ThirdCandleCloseTime = c3CloseTime,

                LowerPrice = c3High,
                UpperPrice = c1Low,

                FirstCandleHigh = c1High,
                FirstCandleLow = c1Low,

                ThirdCandleHigh = c3High,
                ThirdCandleLow = c3Low
            };

            return true;
        }

        return false;
    }

    
    private bool IsConfirmedClosedFvg(FvgFormation fvg)
    {
        if (fvg == null)
            return false;

        // A previously registered FVG was created by this cBot
        // only after its C3 was confirmed closed.
        //
        // Preserve that saved confirmation if its historical
        // candles are outside the currently loaded history window.
        bool isPersistedConfirmedFvg =
            _fvgRegistry.TryGetValue(
                fvg.Key,
                out FvgRecord savedRecord) &&
            savedRecord != null &&
            savedRecord.Formation != null &&
            savedRecord.Formation.Key == fvg.Key &&
            savedRecord.Formation.ThirdCandleCloseTime <= Server.Time;

        string seriesKey =
            GetSeriesKey(
                fvg.SymbolName,
                fvg.TimeFrame);

        // If history is unavailable or insufficient, retain
        // an already registered FVG whose recorded C3 close
        // time is in the past.
        if (!_barsBySeries.TryGetValue(
                seriesKey,
                out Bars bars) ||
            bars == null ||
            bars.Count < 3)
        {
            return isPersistedConfirmedFvg;
        }

        int c3Index = -1;

        for (int i = 0; i < bars.Count; i++)
        {
            if (bars.OpenTimes[i] == fvg.ThirdCandleOpenTime)
            {
                c3Index = i;
                break;
            }
        }

        // C3 is outside the loaded history, or the available
        // history does not contain C1 and C2.
        //
        // Do not discard an already registered FVG merely
        // because its original candles are not currently loaded.
        if (c3Index < 0 || c3Index < 2)
            return isPersistedConfirmedFvg;

                
        int lastClosedIndex =
            GetReconciliationClosedBarIndex(bars);

        // A registered FVG was originally saved by the BarClosed
        // event, where Count - 1 is the candle that just closed.
        // If that exact persisted C3 is still the final Bars element,
        // verify it using the BarClosed collection layout.
        bool persistedC3IsFinalClosedBar =
            isPersistedConfirmedFvg &&
            c3Index == bars.Count - 1;

        // Unregistered candles must continue to follow the
        // normal historical closed-bar boundary.
        if (c3Index > lastClosedIndex &&
            !persistedC3IsFinalClosedBar)
        {
            return false;
        }

        // Independently recalculate the FVG from its three candles.
        // Use the BarClosed layout only for the exact persisted C3
        // whose saved close time confirms that it has already closed.
        if (!TryDetectFvg(
                bars,
                c3Index,
                out FvgFormation verifiedFvg,
                persistedC3IsFinalClosedBar))
        {
            return false;
        }

        if (verifiedFvg == null ||
            verifiedFvg.Key != fvg.Key)
        {
            return false;
        }

        // Retain the future-close-time protection.
        if (verifiedFvg.ThirdCandleCloseTime > Server.Time)
            return false;

        return true;
    }

    private bool RemoveInvalidFvgRecordsFromRegistry()
    {
        List<string> invalidKeys = new List<string>();

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null || record.Formation == null)
                continue;

            FvgFormation fvg = record.Formation;

            string seriesKey =
                GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

            if (!_barsBySeries.TryGetValue(
                    seriesKey,
                    out Bars bars) ||
                bars == null)
            {
                continue;
            }

            int c3Index = -1;

            for (int i = 0; i < bars.Count; i++)
            {
                if (bars.OpenTimes[i] == fvg.ThirdCandleOpenTime)
                {
                    c3Index = i;
                    break;
                }
            }

            // Do not delete records when their historical
            // candle is unavailable or is not confirmed closed.
            int lastClosedIndex =
                GetReconciliationClosedBarIndex(bars);

            if (c3Index < 2 ||
                c3Index > lastClosedIndex)
            {
                continue;
            }

            bool valid =
                TryDetectFvg(
                    bars,
                    c3Index,
                    out FvgFormation verifiedFvg);

            if (valid &&
                verifiedFvg != null &&
                verifiedFvg.Key == record.Key)
            {
                continue;
            }

            invalidKeys.Add(record.Key);
        }

        foreach (string key in invalidKeys)
        {
            if (!_fvgRegistry.TryGetValue(
                    key,
                    out FvgRecord record))
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            // Remove the exact associated cTrader price alert.
            if (record.PriceAlertId.HasValue)
            {
                PriceAlert alert =
                    PriceAlerts.Find(record.PriceAlertId.Value);

                if (alert != null)
                {
                    bool removed = PriceAlerts.Remove(alert);

                    Print(
                        $"INVALID FVG PRICE ALERT REMOVAL | " +
                        $"FVG={key} | " +
                        $"AlertId={alert.Id} | " +
                        $"Removed={removed}");
                }
            }

            // Remove the record from the performance index
            // before removing it from the authoritative registry.
            RemoveFvgRecordFromSeriesIndex(record);
            RemovePriceAlertOwnership(record);

            _fvgRegistry.Remove(key);

            // Remove any saved Trade Entry using this
            // invalid FVG as either its HTF or LTF.
            List<string> invalidTradeEntryKeys =
                new List<string>();

            foreach (TradeEntrySignal signal in
                     _tradeEntrySignals.Values)
            {
                if (signal.LtfFvgKey == key ||
                    signal.HtfFvgKey == key)
                {
                    invalidTradeEntryKeys.Add(signal.Key);
                }
            }

            foreach (string tradeEntryKey in invalidTradeEntryKeys)
                _tradeEntrySignals.Remove(tradeEntryKey);

            Print(
                $"INVALID FVG REMOVED | " +
                $"Symbol={fvg.SymbolName} | " +
                $"Timeframe={fvg.TimeFrame.Name} | " +
                $"Direction={fvg.Direction} | " +
                $"FVG={key}");
        }

        if (invalidKeys.Count > 0)
        {
            SaveFvgRegistry(
                new HashSet<string>(invalidKeys));

            SaveTradeEntrySignals();

            Print(
                $"INVALID FVG CLEANUP COMPLETE | " +
                $"Removed={invalidKeys.Count} | " +
                $"Remaining={_fvgRegistry.Count}");
        }

        return invalidKeys.Count > 0;
    }

    private string GetSeriesKey(string symbolName, TimeFrame timeFrame)
    {
        return $"{symbolName}|{timeFrame.Name}";
    }

    private void InvalidateTrappedOrderflowCache()
    {
        unchecked
        {
            _trappedOrderflowDataVersion++;
        }
    }

    private void AddFvgRecordToSeriesIndex(FvgRecord record)
    {
        if (record == null ||
            record.Formation == null)
        {
            return;
        }

        string seriesKey =
            GetSeriesKey(
                record.Formation.SymbolName,
                record.Formation.TimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            records = new List<FvgRecord>();

            _fvgRecordsBySeries.Add(
                seriesKey,
                records);
        }

        records.Add(record);
    }

    private void RemoveFvgRecordFromSeriesIndex(FvgRecord record)
    {
        if (record == null ||
            record.Formation == null)
        {
            return;
        }

        string seriesKey =
            GetSeriesKey(
                record.Formation.SymbolName,
                record.Formation.TimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            return;
        }

        records.Remove(record);

        if (records.Count == 0)
        {
            _fvgRecordsBySeries.Remove(seriesKey);
        }
    }

    private void AddPriceAlertOwnership(FvgRecord record)
    {
        if (record == null ||
            !record.PriceAlertId.HasValue)
        {
            return;
        }

        long alertId = record.PriceAlertId.Value;

        if (!_fvgKeysByPriceAlertId.TryGetValue(
                alertId,
                out HashSet<string> keys))
        {
            keys = new HashSet<string>();
            _fvgKeysByPriceAlertId.Add(alertId, keys);
        }

        keys.Add(record.Key);
    }

    private void RemovePriceAlertOwnership(FvgRecord record)
    {
        if (record == null ||
            !record.PriceAlertId.HasValue)
        {
            return;
        }

        long alertId = record.PriceAlertId.Value;

        if (!_fvgKeysByPriceAlertId.TryGetValue(
                alertId,
                out HashSet<string> keys))
        {
            return;
        }

        keys.Remove(record.Key);

        if (keys.Count == 0)
            _fvgKeysByPriceAlertId.Remove(alertId);
    }

    private void SetFvgPriceAlertId(
        FvgRecord record,
        long? priceAlertId)
    {
        if (record == null)
            return;

        RemovePriceAlertOwnership(record);

        record.PriceAlertId = priceAlertId;

        AddPriceAlertOwnership(record);
    }

    private void RebuildPriceAlertOwnershipIndex()
    {
        _fvgKeysByPriceAlertId.Clear();

        foreach (FvgRecord record in _fvgRegistry.Values)
            AddPriceAlertOwnership(record);

        Print(
            $"FVG PRICE ALERT OWNERSHIP INDEX REBUILT | " +
            $"AlertIds={_fvgKeysByPriceAlertId.Count}");
    }

    private void RebuildFvgRecordSeriesIndex()
    {
        _fvgRecordsBySeries.Clear();

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            AddFvgRecordToSeriesIndex(record);
        }

        Print(
            $"FVG SERIES INDEX REBUILT | " +
            $"Series={_fvgRecordsBySeries.Count} | " +
            $"Records={_fvgRegistry.Count}");
    }

    private bool TryGetMarketStructureState(
        string symbolName,
        TimeFrame timeFrame,
        out MarketStructureBias state)
    {
        return _marketStructureBySeries.TryGetValue(
            GetSeriesKey(symbolName, timeFrame),
            out state);
    }

    private bool TryGetMarketStructureAlignment(
        string symbolName,
        TimeFrame firstTimeFrame,
        TimeFrame secondTimeFrame,
        out bool isAligned,
        out string biasAlignmentTrend)
    {
        isAligned = false;
        biasAlignmentTrend = "N/A";

        if (!TryGetMarketStructureState(
                symbolName,
                firstTimeFrame,
                out MarketStructureBias firstState))
        {
            return false;
        }

        if (!TryGetMarketStructureState(
                symbolName,
                secondTimeFrame,
                out MarketStructureBias secondState))
        {
            return false;
        }

        isAligned =
            firstState.IsBullish == secondState.IsBullish;

        if(firstState.IsBullish == secondState.IsBullish &&
            firstState.IsBullish == true && secondState.IsBullish == true)
        {
            biasAlignmentTrend = "Bullish";
        }
        else if(firstState.IsBullish == secondState.IsBullish &&
            firstState.IsBullish == false && secondState.IsBullish == false)
        {
            biasAlignmentTrend = "Bearish";
        }
        else if(firstState.IsBullish != secondState.IsBullish)
        {
            biasAlignmentTrend = "N/A";
        }

        return true;
    }

    private static readonly TimeFrame[] FvgTimeFrames =
    {
        TimeFrame.Monthly,
        TimeFrame.Weekly,
        TimeFrame.Daily,
        TimeFrame.Hour4
    };
    
    private void LoadFvgSeries() 
    { 
        _barsBySeries.Clear(); 
        
        foreach (string watchlistName in WatchlistsInputs.Split(',')) 
        { 
            string requestedName = watchlistName.Trim(); 
            
            if (string.IsNullOrWhiteSpace(requestedName)) 
                continue; 
                
            Watchlist watchlist = null; 
            
            foreach (var candidate in Watchlists) 
            { 
                if (string.Equals( 
                    candidate.Name, 
                    requestedName, 
                    StringComparison.Ordinal)) 
                { 
                        watchlist = candidate; 
                        break; 
                } 
            } 
            
            if (watchlist == null) 
            { 
                Print($"FVG: Watchlist not found: {requestedName}"); 
                continue; 
            } 
            
            foreach (string symbolName in watchlist.SymbolNames) 
            { 
                if (!Symbols.Exists(symbolName)) 
                { 
                    Print($"FVG: Symbol does not exist: {symbolName}"); 
                    continue; 
                } 
                
                foreach (TimeFrame timeFrame in FvgTimeFrames) 
                { 
                    try 
                    { 
                        Bars bars = MarketData.GetBars( 
                            timeFrame, 
                            symbolName); 
                            
                        if (bars == null) 
                        { 
                            Print( $"FVG: Bars unavailable: {symbolName} {timeFrame.Name}"); 
                            continue; 
                        } 
                        
                        /*// Subscribe to this specific symbol + timeframe. 
                        bars.BarClosed += OnFvgBarsBarClosed; 

                        bars.HistoryLoaded += OnFvgBarsHistoryLoaded; */
                        
                        string key = GetSeriesKey(symbolName, timeFrame); 
                        
                        _barsBySeries[key] = bars; 

                    } 
                    catch (Exception ex) 
                    { 
                        Print( $"FVG: Failed loading {symbolName} {timeFrame.Name}: {ex.Message}"); 
                    } 
                } 
            } 
        } 
    }
   
    private void OnFvgBarsHistoryLoaded(
        BarsHistoryLoadedEventArgs args)
    {
        // if cBot is Stopping / Shutting Down
        if (_isStopping)
            return;

        if (args?.Bars == null || args.Count <= 0)
            return;

        SetProcessingLoader("Rebuilding Market Structure...");

        System.Diagnostics.Stopwatch rebuildStopwatch =
        System.Diagnostics.Stopwatch.StartNew();

        string key = GetSeriesKey(
            args.Bars.SymbolName,
            args.Bars.TimeFrame);

        // Rebuild the complete engine because older history
        // changes every existing bar index.
        MarketStructureBias engine =
            new MarketStructureBias(
                args.Bars,
                MarketStructureLength);

        engine.ProcessClosedBarsThrough(
            args.Bars.Count - 2);

        rebuildStopwatch.Stop();

        _marketStructureBySeries[key] = engine;

        if (args.Bars.TimeFrame == TimeFrame.Hour4 &&
            !_storageWriteFailed)
        {
            RevalidateFvgRegistryFromHistory(
                TimeFrame.Hour4,
                args.Bars.SymbolName);
        }


        if (_startupCompleted && !_storageWriteFailed)
        {
            _recoverySignalRebuildPending = true;
            FlushRecoverySignalRebuildIfReady();
        }


        Print(
            $"MARKET STRUCTURE REBUILT AFTER HISTORY LOAD | " +
            $"Symbol={args.Bars.SymbolName} | " +
            $"TimeFrame={args.Bars.TimeFrame.Name} | " +
            $"Added={args.Count} | " +
            $"Duration={rebuildStopwatch.ElapsedMilliseconds}ms | " +
            $"ProcessedBars={engine.LastProcessedIndex + 1}");
    }

    private void InitializeMarketStructureEngines()
    {
        _marketStructureBySeries.Clear();

        foreach (KeyValuePair<string, Bars> item in _barsBySeries)
        {
            Bars bars = item.Value;

            if (bars == null || bars.Count < 3)
                continue;

            MarketStructureBias engine =
                new MarketStructureBias(
                    bars,
                    MarketStructureLength);

            // Match the indicator: process completed bars only.
            // In a normal Bars collection, Count - 1 may be forming.
            engine.ProcessClosedBarsThrough(bars.Count - 2);

            _marketStructureBySeries[item.Key] = engine;

            Print(
                $"MARKET STRUCTURE INITIALIZED | " +
                $"Symbol={bars.SymbolName} | " +
                $"Timeframe={bars.TimeFrame.Name} | " +
                $"ProcessedBars={engine.LastProcessedIndex + 1} | " +
                $"Bias={(engine.IsBullish ? "Bullish" : "Bearish")} | " +
                $"LastCHoCH={engine.LastChochTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "None"}");
        }
    }
    
    private void OnFvgBarsBarClosed(BarClosedEventArgs args)
    {
        // if cBot is Stopping / Shutting Down
        if (_isStopping)
            return;

        Bars bars = args?.Bars;

        if (bars == null || bars.Count < 3)
            return;

        // In the BarClosed event, the final available bar is
        // the candle that has just closed.
        int closedCandleIndex = bars.Count - 1;

        // Update this symbol/timeframe's Market Structure engine.
        // The BarClosed event supplies the candle that has just closed.
        string marketStructureKey =
            GetSeriesKey(
                bars.SymbolName,
                bars.TimeFrame);

        bool marketStructureBiasChanged = false;

        if (_marketStructureBySeries.TryGetValue(
                marketStructureKey,
                out MarketStructureBias marketStructure))
        {
            bool previousBias = marketStructure.IsBullish;
            DateTime? previousChoch = marketStructure.LastChochTime;

            marketStructure.ProcessClosedBarsThrough(
                closedCandleIndex);

            marketStructureBiasChanged =
                previousBias != marketStructure.IsBullish ||
                previousChoch != marketStructure.LastChochTime;
        }

        // Update the HTF Swing ERL TP Target from closed HTF candles
        if (bars.TimeFrame == TimeFrame.Monthly ||
            bars.TimeFrame == TimeFrame.Weekly ||
            bars.TimeFrame == TimeFrame.Daily)
        {
            bool targetStateChanged = false;

            string htfSeriesKey =
                GetSeriesKey(
                    bars.SymbolName,
                    bars.TimeFrame);

            if (_fvgRecordsBySeries.TryGetValue(
                    htfSeriesKey,
                    out List<FvgRecord> htfRecords))
            {
                foreach (FvgRecord record in htfRecords)
                {
                    if (record?.Formation == null)
                        continue;

                    if (UpdateHtfSwingErlTarget(
                            record,
                            closedCandleIndex))
                    {
                        targetStateChanged = true;
                    }
                }
            }

            if (targetStateChanged)
            {
                SaveFvgRegistry();
            }

            // Trapped Orderflow body extremes can change even when
            // the HTF ERL wick target does not extend.
            if (_startupCompleted && !_storageWriteFailed)
            {
                RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation(
                    false,
                    true);
            }
        }

        // Monitor frozen HTF ERL targets using the
        // newly confirmed closed LTF candle.
        if (bars.TimeFrame == TimeFrame.Daily ||
            bars.TimeFrame == TimeFrame.Hour4)
        {
            bool sweepStateChanged =
                ProcessHtfErlTargetSweepsForClosedLtfCandle(
                    bars,
                    closedCandleIndex);

            if (sweepStateChanged)
            {
                SaveFvgRegistry();

                RebuildPossibleCandidateSignalsFromRegistry();

                // Immediately refresh the corresponding Dashboard
                // Trade Entry cell after the confirmed LTF sweep.
                /* UpdateDashboardTradeEntryCell(
                    bars.SymbolName,
                    bars.TimeFrame); */

                UpdateDashboardTradeEntryCell(bars.SymbolName, TimeFrame.Monthly, TimeFrame.Daily);

                UpdateDashboardTradeEntryCell(bars.SymbolName, TimeFrame.Weekly, TimeFrame.Hour4);
                UpdateDashboardTradeEntryCell(bars.SymbolName, TimeFrame.Daily, TimeFrame.Hour4);

                // Remove any now-expired signals from the
                // collective Trade Entry Alerts window.
                RefreshTradeEntryAlertWindow();

                RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation();
            }
        }

        if (bars.TimeFrame == TimeFrame.Daily ||
            bars.TimeFrame == TimeFrame.Hour4)
        {
            ProcessRecoveryForLtfBars(
                bars,
                closedCandleIndex);

            StartRecoveryHistoryLoading();
        }


        DateTime closedCandleTime = bars.OpenTimes[closedCandleIndex];

        // -------------------------------------------------
        // 1. Check this CLOSED candle for a new FVG
        // -------------------------------------------------

        if (TryDetectFvg(
            bars,
            closedCandleIndex,
            out FvgFormation fvg,
            true))
        {
            ProcessNewFvg(fvg, false);

            if (bars.TimeFrame == TimeFrame.Daily ||
                bars.TimeFrame == TimeFrame.Hour4)
            {
                DetectTradeEntryForNewLtfFvg(fvg, true);

                RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation(
                    true,
                    true);

                DetectPossibleCandidateForNewLtfFvg(fvg);
            }
        }

        // -------------------------------------------------
        // 2. Check this SAME CLOSED candle for mitigation
        // -------------------------------------------------

        UpdateFvgMitigationForClosedBar(
            bars,
            closedCandleIndex);

        string seriesKey =
            GetSeriesKey(
                bars.SymbolName,
                bars.TimeFrame);

        _lastProcessedBarTimes[seriesKey] =
            closedCandleTime;

        SaveFvgCheckpoints();

        if (marketStructureBiasChanged)
        {
            RebuildTradeEntrySignalsAfterLifecycleRevalidation(
                allowWindow: true,
                allowEmail: true);
        }
    }

    private void ProcessScheduledTradeEntryValidityChecks()
    {
        if (Server.Time - _lastTradeEntryValidityCheck <
            TradeEntryValidityCheckInterval)
        {
            return;
        }

        _lastTradeEntryValidityCheck = Server.Time;

        bool hasInvalidSignals = false;

        foreach (TradeEntrySignal signal
                 in _tradeEntrySignals.Values)
        {
            if (!IsTradeEntrySignalValid(
                    signal,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                hasInvalidSignals = true;

                Print(
                    $"TRADE ENTRY INVALIDATION DETECTED | " +
                    $"HTFKey={signal?.HtfFvgKey} | " +
                    $"LTFKey={signal?.LtfFvgKey}");

                break;
            }
        }

        if (!hasInvalidSignals)
            return;

        Print(
            "TRADE ENTRY SCHEDULED REVALIDATION START");

        RebuildTradeEntrySignalsAfterLifecycleRevalidation();
    }

    private void ProcessScheduledPossibleCandidateValidityChecks()
    {
        if (Server.Time - _lastPossibleCandidateValidityCheck <
            TradeEntryValidityCheckInterval)
        {
            return;
        }

        _lastPossibleCandidateValidityCheck = Server.Time;

        List<string> invalidKeys = new List<string>();

        foreach (PossibleCandidateSignal signal
                 in _possibleCandidateSignals.Values)
        {
            if (!IsPossibleCandidateSignalValid(
                    signal,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                invalidKeys.Add(signal.Key);
            }
        }

        if (invalidKeys.Count == 0)
            return;

        foreach (string key in invalidKeys)
            _possibleCandidateSignals.Remove(key);

        SavePossibleCandidateSignals();

        Print(
            $"POSSIBLE CANDIDATE INVALIDATION | " +
            $"Removed={invalidKeys.Count} | " +
            $"Remaining={_possibleCandidateSignals.Count}");
    }

    private void SaveTradeEntrySignals()
    {
        try
        {
            Directory.CreateDirectory(BotDataPath);

            List<string> lines =
                new List<string>();

            foreach (TradeEntrySignal signal
                     in _tradeEntrySignals.Values)
            {
                if (signal == null ||
                    string.IsNullOrWhiteSpace(signal.LtfFvgKey) ||
                    string.IsNullOrWhiteSpace(signal.HtfFvgKey))
                {
                    continue;
                }

                string ltfKey =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            signal.LtfFvgKey));

                string htfKey =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            signal.HtfFvgKey));

                lines.Add(
                    string.Join("|",
                        ltfKey,
                        htfKey,
                        signal.TriggerTime.ToString("O")));
            }

            SaveStorageLinesAtomically(
                TradeEntryFilePath,
                lines,
                IsValidTradeEntryLines,
                "Trade Entry Signals");

            Print(
                $"TRADE ENTRY SIGNALS SAVED | " +
                $"Count={_tradeEntrySignals.Count} | " +
                $"Path={TradeEntryFilePath}");
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure("trade_entry_signals.txt", ex);
        }
    }

    private string NormalizeFvgKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return key;

        string[] parts = key.Split('|');

        if (parts.Length != 4)
            return key;

        if (!DateTime.TryParse(
                parts[2],
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out DateTime fvgTime))
        {
            return key;
        }

        return
            $"{parts[0]}|{parts[1]}|" +
            $"{fvgTime.ToUniversalTime():O}|{parts[3]}";
    }

    private void LoadTradeEntrySignals()
    {
        try
        {
            _tradeEntrySignals.Clear();

            if (!System.IO.File.Exists(TradeEntryFilePath) &&
                !System.IO.File.Exists(GetStorageBackupPath(TradeEntryFilePath)))
            {
                Print(
                    "TRADE ENTRY SIGNAL LOAD | " +
                    "No existing signal file or backup found.");

                return;
            }

            string[] lines =
                ReadStorageLinesWithBackup(
                    TradeEntryFilePath,
                    IsValidTradeEntryLines,
                    "Trade Entry Signals");
                    

            int loaded = 0;
            int skipped = 0;

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] parts =
                    line.Split('|');

                if (parts.Length != 3)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    string ltfKey =
                        NormalizeFvgKey(
                            System.Text.Encoding.UTF8.GetString(
                                Convert.FromBase64String(parts[0])));

                    string htfKey =
                        NormalizeFvgKey(
                            System.Text.Encoding.UTF8.GetString(
                                Convert.FromBase64String(parts[1])));

                    DateTime triggerTime =
                        DateTime.Parse(
                            parts[2],
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind);

                    if (string.IsNullOrWhiteSpace(ltfKey) ||
                        string.IsNullOrWhiteSpace(htfKey))
                    {
                        skipped++;
                        continue;
                    }

                    TradeEntrySignal signal =
                        new TradeEntrySignal
                        {
                            LtfFvgKey = ltfKey,
                            HtfFvgKey = htfKey,
                            TriggerTime = triggerTime
                        };

                    // Preserve the first saved TE for this HTF FVG.
                    // Never replace it with a later duplicate record.
                    if (_tradeEntrySignals.ContainsKey(signal.Key))
                    {
                        skipped++;
                        continue;
                    }

                    _tradeEntrySignals.Add(
                        signal.Key,
                        signal);

                    loaded++;
                }
                catch
                {
                    skipped++;
                }
            }

            Print(
                $"TRADE ENTRY SIGNALS LOADED | " +
                $"Loaded={loaded} | " +
                $"Skipped={skipped}");
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                $"TRADE ENTRY SIGNAL RECOVERY FAILED | " +
                $"Path={TradeEntryFilePath} | " +
                $"Error={ex}");
        }
    }

        private void SaveAPlusTradeEntrySignals()
    {
        try
        {
            List<string> lines = new List<string>();

            foreach (APlusTradeEntrySignal signal
                     in _aPlusTradeEntrySignals.Values)
            {
                if (signal == null ||
                    string.IsNullOrWhiteSpace(signal.LtfFvgKey) ||
                    string.IsNullOrWhiteSpace(signal.HtfFvgKey))
                {
                    continue;
                }

                string ltfKey = Convert.ToBase64String(
                    System.Text.Encoding.UTF8.GetBytes(signal.LtfFvgKey));

                string htfKey = Convert.ToBase64String(
                    System.Text.Encoding.UTF8.GetBytes(signal.HtfFvgKey));

                lines.Add(string.Join("|",
                    ltfKey,
                    htfKey,
                    signal.TriggerTime.ToString("O")));
            }

            SaveStorageLinesAtomically(
                APlusTradeEntryFilePath,
                lines,
                IsValidAPlusTradeEntryLines,
                "A+ Trade Entry Signals");
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure(
                "a_plus_trade_entry_signals.txt",
                ex);
        }
    }

    private void LoadAPlusTradeEntrySignals()
    {
        try
        {
            _aPlusTradeEntrySignals.Clear();

            if (!System.IO.File.Exists(APlusTradeEntryFilePath) &&
                !System.IO.File.Exists(GetStorageBackupPath(APlusTradeEntryFilePath)))
            {
                Print("A+ TRADE ENTRY LOAD | No existing file or backup found.");
                return;
            }

            string[] lines = ReadStorageLinesWithBackup(
                APlusTradeEntryFilePath,
                IsValidAPlusTradeEntryLines,
                "A+ Trade Entry Signals");

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] parts = line.Split('|');

                string ltfKey = NormalizeFvgKey(
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[0])));

                string htfKey = NormalizeFvgKey(
                    System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(parts[1])));

                DateTime triggerTime = DateTime.Parse(
                    parts[2],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind);

                APlusTradeEntrySignal signal = new APlusTradeEntrySignal
                {
                    LtfFvgKey = ltfKey,
                    HtfFvgKey = htfKey,
                    TriggerTime = triggerTime
                };

                if (!_aPlusTradeEntrySignals.ContainsKey(signal.Key))
                    _aPlusTradeEntrySignals.Add(signal.Key, signal);
            }

            Print(
                $"A+ TRADE ENTRY SIGNALS LOADED | " +
                $"Count={_aPlusTradeEntrySignals.Count}");
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                $"A+ TRADE ENTRY RECOVERY FAILED | " +
                $"Path={APlusTradeEntryFilePath} | Error={ex}");
        }
    }

    private void SavePossibleCandidateSignals()
    {
        try
        {
            List<string> lines = new List<string>();

            foreach (PossibleCandidateSignal signal
                     in _possibleCandidateSignals.Values)
            {
                if (signal == null ||
                    string.IsNullOrWhiteSpace(signal.LtfFvgKey) ||
                    string.IsNullOrWhiteSpace(signal.HtfFvgKey))
                {
                    continue;
                }

                string ltfKey =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            signal.LtfFvgKey));

                string htfKey =
                    Convert.ToBase64String(
                        System.Text.Encoding.UTF8.GetBytes(
                            signal.HtfFvgKey));

                lines.Add(
                    string.Join("|",
                        ltfKey,
                        htfKey,
                        signal.TriggerTime.ToString("O")));
            }

            SaveStorageLinesAtomically(
                PossibleCandidateFilePath,
                lines,
                IsValidPossibleCandidateLines,
                "Possible Candidate Signals");
        }
        catch (Exception ex)
        {
            HandleStorageWriteFailure(
                "possible_candidate_signals.txt",
                ex);
        }
    }

    private void LoadPossibleCandidateSignals()
    {
        try
        {
            _possibleCandidateSignals.Clear();

            if (!System.IO.File.Exists(PossibleCandidateFilePath) &&
                !System.IO.File.Exists(
                    GetStorageBackupPath(PossibleCandidateFilePath)))
            {
                Print(
                    "POSSIBLE CANDIDATE LOAD | " +
                    "No existing signal file or backup found.");

                return;
            }

            string[] lines =
                ReadStorageLinesWithBackup(
                    PossibleCandidateFilePath,
                    IsValidPossibleCandidateLines,
                    "Possible Candidate Signals");

            int loaded = 0;
            int skipped = 0;

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    string[] parts = line.Split('|');

                    string ltfKey =
                        NormalizeFvgKey(
                            System.Text.Encoding.UTF8.GetString(
                                Convert.FromBase64String(parts[0])));

                    string htfKey =
                        NormalizeFvgKey(
                            System.Text.Encoding.UTF8.GetString(
                                Convert.FromBase64String(parts[1])));

                    DateTime triggerTime =
                        DateTime.Parse(
                            parts[2],
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind);

                    PossibleCandidateSignal signal =
                        new PossibleCandidateSignal
                        {
                            LtfFvgKey = ltfKey,
                            HtfFvgKey = htfKey,
                            TriggerTime = triggerTime
                        };

                    if (_possibleCandidateSignals.ContainsKey(signal.Key))
                    {
                        skipped++;
                        continue;
                    }

                    _possibleCandidateSignals.Add(
                        signal.Key,
                        signal);

                    loaded++;
                }
                catch
                {
                    skipped++;
                }
            }

            Print(
                $"POSSIBLE CANDIDATES LOADED | " +
                $"Loaded={loaded} | Skipped={skipped}");
        }
        catch (Exception ex)
        {
            _storageRecoveryFailed = true;

            Print(
                $"POSSIBLE CANDIDATE RECOVERY FAILED | " +
                $"Path={PossibleCandidateFilePath} | " +
                $"Error={ex}");
        }
    }
    
    private void UpdateFvgMitigationForClosedBar(
        Bars bars,
        int closedCandleIndex)
    {
        if (bars == null ||
            closedCandleIndex < 0 ||
            closedCandleIndex >= bars.Count)
        {
            return;
        }

        string seriesKey =
            GetSeriesKey(
                bars.SymbolName,
                bars.TimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records) ||
            records.Count == 0)
        {
            return;
        }

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg =
                record.Formation;

            // Retain the original symbol/timeframe validation.
            if (!string.Equals(
                    fvg.SymbolName,
                    bars.SymbolName,
                    StringComparison.Ordinal) ||
                fvg.TimeFrame != bars.TimeFrame)
            {
                continue;
            }

            // Ignore the three formation candles.
            if (fvg.ThirdCandleOpenTime >=
                bars.OpenTimes[closedCandleIndex])
            {
                continue;
            }

            // Use the candle CLOSE only.
            // Wicks and candle direction are irrelevant.
            double candleClose =
                bars.ClosePrices[closedCandleIndex];

            bool violation =
                fvg.Direction == FvgDirection.Bullish
                    ? candleClose <= fvg.LowerPrice
                    : candleClose >= fvg.UpperPrice;

            if (!violation)
                continue;

            MitigateFvg(
                record,
                candleClose);
        }
    }

    private void RevalidateFvgRegistryFromHistory(
        TimeFrame? onlyTimeFrame = null,
        string onlySymbolName = null)
    {
        bool registryChanged = false;

        // Default to the authoritative registry.
        // Use the series index only when both filters are supplied.
        IEnumerable<FvgRecord> recordsToRevalidate =
            _fvgRegistry.Values;

        if (onlyTimeFrame != null &&
            !string.IsNullOrEmpty(onlySymbolName))
        {
            string requestedSeriesKey =
                GetSeriesKey(
                    onlySymbolName,
                    onlyTimeFrame);

            // If the index entry is unavailable, retain the
            // full-registry fallback for safety.
            if (_fvgRecordsBySeries.TryGetValue(
                    requestedSeriesKey,
                    out List<FvgRecord> indexedRecords))
            {
                recordsToRevalidate = indexedRecords;
            }
        }

        foreach (FvgRecord record in recordsToRevalidate)
        {
            if (record == null ||
                record.Formation == null)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            if (onlyTimeFrame != null &&
                fvg.TimeFrame != onlyTimeFrame)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(onlySymbolName) &&
                !string.Equals(
                    fvg.SymbolName,
                    onlySymbolName,
                    StringComparison.Ordinal))
            {
                continue;
            }

            string seriesKey =
                GetSeriesKey(
                    fvg.SymbolName,
                    fvg.TimeFrame);

            if (!_barsBySeries.TryGetValue(
                    seriesKey,
                    out Bars bars) ||
                bars == null ||
                bars.Count < 2)
            {
                continue;
            }

            // Never change lifecycle state unless loaded history
            // reaches back to the FVG formation candle.
            if (bars.OpenTimes[0] >
                fvg.ThirdCandleOpenTime)
            {
                Print(
                    $"FVG HISTORY REVALIDATION SKIPPED | " +
                    $"Reason=IncompleteHistory | " +
                    $"Symbol={fvg.SymbolName} | " +
                    $"Timeframe={fvg.TimeFrame.Name} | " +
                    $"FVG={fvg.Key} | " +
                    $"FirstLoadedBar={bars.OpenTimes[0]:O}");

                continue;
            }

            int lastClosedIndex =
                bars.Count - 2;

            bool violationFound = false;

            DateTime? violationTime = null;
            double? violationPrice = null;

            for (int i = 0; i <= lastClosedIndex; i++)
            {
                if (bars.OpenTimes[i] <=
                    fvg.ThirdCandleOpenTime)
                {
                    continue;
                }

                double candleClose =
                    bars.ClosePrices[i];

                bool violation =
                    fvg.Direction == FvgDirection.Bullish
                        ? candleClose <= fvg.LowerPrice
                        : candleClose >= fvg.UpperPrice;

                if (!violation)
                    continue;

                violationFound = true;

                violationTime =
                    GetCandleCloseTime(
                        bars.OpenTimes[i],
                        fvg.TimeFrame);

                violationPrice = candleClose;

                break;
            }

            if (violationFound)
            {
                if (record.IsActive ||
                    record.State != FvgLifecycleState.Mitigated)
                {
                    record.IsActive = false;
                    record.State = FvgLifecycleState.Mitigated;
                    record.MitigationTime = violationTime;
                    record.MitigationPrice = violationPrice;

                    registryChanged = true;

                    Print(
                        $"FVG HISTORY REVALIDATION | " +
                        $"Result=MITIGATED | " +
                        $"Symbol={fvg.SymbolName} | " +
                        $"Timeframe={fvg.TimeFrame.Name} | " +
                        $"Direction={fvg.Direction} | " +
                        $"Close={violationPrice} | " +
                        $"Boundary={(fvg.Direction == FvgDirection.Bullish ? fvg.LowerPrice : fvg.UpperPrice)}");
                }
            }
            else
            {
                if (!record.IsActive ||
                    record.State != FvgLifecycleState.Active)
                {
                    record.IsActive = true;
                    record.State = FvgLifecycleState.Active;
                    record.MitigationTime = null;
                    record.MitigationPrice = null;

                    registryChanged = true;

                    Print(
                        $"FVG HISTORY REVALIDATION | " +
                        $"Result=REACTIVATED | " +
                        $"Symbol={fvg.SymbolName} | " +
                        $"Timeframe={fvg.TimeFrame.Name} | " +
                        $"Direction={fvg.Direction} | " +
                        $"FVG={fvg.Key}");
                }
            }
        }

        if (registryChanged)
        {
            InvalidateTrappedOrderflowCache();
            SaveFvgRegistry();
        }

        Print(
            $"FVG HISTORY REVALIDATION COMPLETE | " +
            $"RegistryChanged={registryChanged} | " +
            $"Records={_fvgRegistry.Count}");
    }

    private bool RegisterFvg(FvgFormation fvg)
    {
        if (fvg == null)
            return false;

        /* if (IsSessionOpeningGapOnly(fvg))
        {
            Print(
                $"FVG REGISTRATION REJECTED | " +
                $"Reason=Session opening jump covers entire FVG | " +
                $"FVG={fvg.Key}");

            return false;
        } */

        string key = fvg.Key;

        if (_fvgRegistry.ContainsKey(key))
        {
            Print($"FVG REGISTRY DUPLICATE | {key}");
            return false;
        }

        FvgRecord record = new FvgRecord
        {
            Formation = fvg,
            DetectedTime = Server.Time,
            TradeEntryTpTarget = fvg.TimeFrame == TimeFrame.Monthly ||
                            fvg.TimeFrame == TimeFrame.Weekly ||
                            fvg.TimeFrame == TimeFrame.Daily
                                ? CalculateTradeEntryTpTarget(fvg)
                                : null,
            IsActive = true,
            State = FvgLifecycleState.Active
        };

        _fvgRegistry.Add(key, record);

        // Keep the in-memory series index synchronised.
        AddFvgRecordToSeriesIndex(record);

        InvalidateTrappedOrderflowCache();

        SaveFvgRegistry();

        Print(
            $"FVG REGISTERED | " +
            $"{fvg.SymbolName} | " +
            $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"{GetDirectionLabel(fvg.Direction)} | " +
            $"RegistryCount={_fvgRegistry.Count}");

        return true;
    }
        
    private void InitializeMissingTradeEntryTpTargets()
    {
        bool registryChanged = false;

        int checkedRecords = 0;
        int correctedTargets = 0;
        int unavailableTargets = 0;
        int sweepStatesReset = 0;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            // Only Monthly, Weekly and Daily FVGs
            // can have an HTF ERL TP target.
            if (fvg.TimeFrame != TimeFrame.Monthly &&
                fvg.TimeFrame != TimeFrame.Weekly &&
                fvg.TimeFrame != TimeFrame.Daily)
            {
                continue;
            }

            checkedRecords++;

            double? correctedTarget = null;

            // ---------------------------------------------
            // TRIGGERED HTF FVG
            // Reconstruct the frozen target using only
            // confirmed-closed HTF candles by alert time.
            // ---------------------------------------------

            if (record.PriceAlertTriggered)
            {
                if (!record.PriceAlertTriggeredTime.HasValue)
                {
                    // We cannot safely reconstruct a frozen
                    // target without its original alert time.
                    if (record.TradeEntryTpTarget.HasValue ||
                        record.TradeEntryTpTargetFrozen ||
                        record.TradeEntryTpTargetSwept ||
                        record.TradeEntryTpTargetSweptTime.HasValue)
                    {
                        record.TradeEntryTpTarget = null;
                        record.TradeEntryTpTargetFrozen = false;
                        record.TradeEntryTpTargetSwept = false;
                        record.TradeEntryTpTargetSweptTime = null;

                        registryChanged = true;
                        sweepStatesReset++;
                    }

                    unavailableTargets++;

                    Print(
                        $"ERL TARGET MIGRATION SKIPPED | " +
                        $"Reason=Triggered FVG has no saved alert time | " +
                        $"FVG={record.Key}");

                    continue;
                }

                correctedTarget =
                    CalculateTradeEntryTpTarget(
                        fvg,
                        record.PriceAlertTriggeredTime);
            }
            else
            {
                // ---------------------------------------------
                // NOT-YET-TRIGGERED HTF FVG
                // Reconstruct from all available confirmed-
                // closed HTF candles after the FVG formation.
                // ---------------------------------------------

                correctedTarget =
                    CalculateTradeEntryTpTarget(fvg);
            }

            // ---------------------------------------------
            // COMPARE AND CORRECT THE SAVED TARGET
            // ---------------------------------------------

            double? previousTarget =
                record.TradeEntryTpTarget;

            bool targetChanged =
                previousTarget != correctedTarget;

            if (targetChanged)
            {
                record.TradeEntryTpTarget =
                    correctedTarget;

                registryChanged = true;
                correctedTargets++;

                Print(
                    $"ERL TARGET CORRECTED | " +
                    $"Symbol={fvg.SymbolName} | " +
                    $"Timeframe={fvg.TimeFrame.Name} | " +
                    $"Direction={fvg.Direction} | " +
                    $"OldTarget={previousTarget?.ToString() ?? "None"} | " +
                    $"NewWickTarget={correctedTarget?.ToString() ?? "None"} | " +
                    $"FVG={record.Key}");
            }

            // ---------------------------------------------
            // TARGET FREEZE STATE
            // ---------------------------------------------

            bool shouldBeFrozen =
                record.PriceAlertTriggered &&
                correctedTarget.HasValue;

            if (record.TradeEntryTpTargetFrozen != shouldBeFrozen)
            {
                record.TradeEntryTpTargetFrozen =
                    shouldBeFrozen;

                registryChanged = true;
            }

            // ---------------------------------------------
            // RESET OLD SWEEP STATE ONLY WHEN THE TARGET
            // HAS CHANGED. The sweep must be recalculated
            // against the corrected target.
            // ---------------------------------------------

            if (targetChanged)
            {
                if (record.TradeEntryTpTargetSwept ||
                    record.TradeEntryTpTargetSweptTime.HasValue)
                {
                    record.TradeEntryTpTargetSwept = false;
                    record.TradeEntryTpTargetSweptTime = null;

                    registryChanged = true;
                    sweepStatesReset++;
                }
            }

            // A record without a valid target cannot retain
            // a frozen or swept target state.
            if (!correctedTarget.HasValue)
            {
                if (record.TradeEntryTpTargetFrozen ||
                    record.TradeEntryTpTargetSwept ||
                    record.TradeEntryTpTargetSweptTime.HasValue)
                {
                    record.TradeEntryTpTargetFrozen = false;
                    record.TradeEntryTpTargetSwept = false;
                    record.TradeEntryTpTargetSweptTime = null;

                    registryChanged = true;
                    sweepStatesReset++;
                }

                unavailableTargets++;
            }
        }

        // Save the corrected values to the actual registry file.
        if (registryChanged)
        {
            InvalidateTrappedOrderflowCache();
            SaveFvgRegistry();
        }

        Print(
            $"ERL TARGET WICK MIGRATION COMPLETE | " +
            $"Checked={checkedRecords} | " +
            $"CorrectedTargets={correctedTargets} | " +
            $"SweepStatesReset={sweepStatesReset} | " +
            $"Unavailable={unavailableTargets} | " +
            $"RegistrySaved={registryChanged}");
    }

    private bool IsSymbolInConfiguredWatchlists(string symbolName)
    {
        if (string.IsNullOrWhiteSpace(symbolName))
            return false;

        foreach (string watchlistName in WatchlistsInputs.Split(','))
        {
            string requestedName = watchlistName.Trim();

            if (string.IsNullOrWhiteSpace(requestedName))
                continue;

            Watchlist watchlist = null;

            foreach (Watchlist candidate in Watchlists)
            {
                if (string.Equals(
                        candidate.Name,
                        requestedName,
                        StringComparison.Ordinal))
                {
                    watchlist = candidate;
                    break;
                }
            }

            if (watchlist == null)
                continue;

            foreach (string watchlistSymbolName in watchlist.SymbolNames)
            {
                if (string.Equals(
                        watchlistSymbolName,
                        symbolName,
                        StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsPriceAlertIdOwnedByAnotherFvg(
        long priceAlertId,
        string currentFvgKey)
    {
        if (!_fvgKeysByPriceAlertId.TryGetValue(
                priceAlertId,
                out HashSet<string> keys))
        {
            return false;
        }

        foreach (string key in keys)
        {
            if (!string.Equals(
                    key,
                    currentFvgKey,
                    StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsFvgPriceAlertConfigurationCorrect(
        PriceAlert alert,
        Symbol symbol,
        double alertPrice,
        PriceAlertQuoteType quoteType,
        PriceAlertCondition condition)
    {
        if (alert == null ||
            symbol == null ||
            alert.Symbol == null)
        {
            return false;
        }

        double tolerance =
            Math.Max(symbol.TickSize * 0.5, 0.0000000001);

        return
            string.Equals(
                alert.Symbol.Name,
                symbol.Name,
                StringComparison.Ordinal) &&
            Math.Abs(alert.Price - alertPrice) <= tolerance &&
            alert.QuoteType == quoteType &&
            alert.Condition == condition;
    }

    private void RepairFvgPriceAlertIfNeeded(
        PriceAlert alert,
        Symbol symbol,
        double alertPrice,
        PriceAlertQuoteType quoteType,
        PriceAlertCondition condition,
        string message,
        string fvgKey)
    {
        if (alert == null || symbol == null)
            return;

        bool settingsCorrect =
            IsFvgPriceAlertConfigurationCorrect(
                alert,
                symbol,
                alertPrice,
                quoteType,
                condition);

        bool messageCorrect =
            string.Equals(
                alert.Message,
                message,
                StringComparison.Ordinal);

        if (settingsCorrect && messageCorrect)
            return;

        try
        {
            alert.Update(
                symbol,
                alertPrice,
                quoteType,
                condition,
                alert.ShowPopup,
                message);

            Print(
                $"FVG PRICE ALERT CONFIGURATION REPAIRED | " +
                $"FVG={fvgKey} | " +
                $"Price={alertPrice} | " +
                $"Quote={quoteType} | " +
                $"Condition={condition}");
        }
        catch (Exception ex)
        {
            Print(
                $"FVG PRICE ALERT CONFIGURATION REPAIR FAILED | " +
                $"FVG={fvgKey} | " +
                $"Error={ex.Message}");
        }
    }

    private void EnsureFvgPriceAlert(
        FvgFormation fvg,
        bool deferRegistrySave = false)
    {
        if (fvg == null)
            return;

        if (!IsConfirmedClosedFvg(fvg))
        {
            Print(
                $"FVG PRICE ALERT BLOCKED | " +
                $"Reason=FVG C3 is not confirmed closed or FVG failed historical verification | " +
                $"FVG={fvg.Key}");

            return;
        }

        /* if (IsSessionOpeningGapOnly(fvg))
        {
            Print(
                $"FVG PRICE ALERT SKIPPED | " +
                $"Reason=Session opening jump covers entire FVG | " +
                $"FVG={fvg.Key}");

            return;
        } */

        if (!EnableFvgPriceAlerts)
            return;

        if (!_fvgRegistry.TryGetValue(
                fvg.Key,
                out FvgRecord record))
        {
            return;
        }

        if (record == null)
            return;

        if (record.PriceAlertTriggered)
        {
            Print(
                $"FVG PRICE ALERT SKIPPED | " +
                $"Already triggered | " +
                $"Symbol={fvg.SymbolName} | " +
                $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"FVG={fvg.Key}");

            return;
        }

        if (!IsSymbolInConfiguredWatchlists(fvg.SymbolName))
        {
            Print(
                $"FVG PRICE ALERT SKIPPED | " +
                $"Symbol is not in configured watchlist(s): {fvg.SymbolName}");

            return;
        }

        // Price alerts are ONLY created for:
        // Monthly, Weekly and Daily FVGs.
        if (fvg.TimeFrame != TimeFrame.Monthly &&
            fvg.TimeFrame != TimeFrame.Weekly &&
            fvg.TimeFrame != TimeFrame.Daily)
        {
            return;
        }

        Symbol symbol =
            Symbols.GetSymbol(fvg.SymbolName);

        if (symbol == null)
        {
            Print(
                $"FVG PRICE ALERT SKIPPED | " +
                $"Symbol not found: {fvg.SymbolName}");

            return;
        }

        PriceAlertCondition condition;

        double alertPrice;

        if (fvg.Direction == FvgDirection.Bullish)
        {
            // Price approaches bullish FVG from above.
            alertPrice = fvg.UpperPrice;

            condition =
                PriceAlertCondition.LowerOrEqual;
        }
        else
        {
            // Price approaches bearish FVG from below.
            alertPrice = fvg.LowerPrice;

            condition =
                PriceAlertCondition.HigherOrEqual;
        }

        PriceAlertQuoteType quoteType =
            PriceAlertQuoteType.Ask;

        string directionText =
            fvg.Direction == FvgDirection.Bullish
                ? "Bullish"
                : "Bearish";

        string message =
            $"{GetTimeframeLabel(fvg.TimeFrame)} " +
            $"{directionText} FVG has been tapped on " +
            $"{fvg.SymbolName.ToUpperInvariant()} | " +
            $"FVG={fvg.Key}";

        // If this exact FVG already owns a Price Alert,
        // do not create another one.
        if (record.PriceAlertId.HasValue)
        {
            PriceAlert existingAlert =
                PriceAlerts.Find(record.PriceAlertId.Value);

            bool sharedWithAnotherFvg =
                IsPriceAlertIdOwnedByAnotherFvg(
                    record.PriceAlertId.Value,
                    record.Key);

            if (existingAlert != null &&
                !sharedWithAnotherFvg)
            {
                RepairFvgPriceAlertIfNeeded(
                    existingAlert,
                    symbol,
                    alertPrice,
                    quoteType,
                    condition,
                    message,
                    fvg.Key);

                return;
            }

            // The alert no longer exists, or its ID is shared
            // with another FVG. Give this FVG its own alert.
            SetFvgPriceAlertId(record, null);
        }

        // NEW: look for an existing cTrader alert
        // belonging to this exact FVG.

        PriceAlert[] existingAlerts =
            PriceAlerts.FindAll(symbol.Name);

        PriceAlert matchingAlert = null;

        // First preference:
        // exact FVG identity in the message.
        string expectedFvgTag =
            $"FVG={fvg.Key}";

        // 1. First pass: exact FVG identity in the message.
        foreach (PriceAlert existingAlert in existingAlerts)
        {
            if (existingAlert == null)
                continue;

            if (!string.IsNullOrEmpty(
                    existingAlert.Message) &&
                existingAlert.Message.Contains(
                    expectedFvgTag))
            {
                matchingAlert = existingAlert;
                break;
            }
        }

        if (matchingAlert != null)
        {
            // Save ownership before attempting the message repair.
            // If Update fails, the next queue pass can retry this
            // same alert instead of creating another one.
            SetFvgPriceAlertId(record, matchingAlert.Id);

            if (deferRegistrySave)
                _fvgRegistrySavePending = true;
            else
                SaveFvgRegistry();

            RepairFvgPriceAlertIfNeeded(
                matchingAlert,
                symbol,
                alertPrice,
                quoteType,
                condition,
                message,
                fvg.Key);

            Print(
                $"FVG PRICE ALERT REUSED | " +
                $"Symbol={symbol.Name} | " +
                $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"Direction={directionText} | " +
                $"FVG={fvg.Key} | " +
                $"Price={matchingAlert.Price} | " +
                $"Quote={matchingAlert.QuoteType} | " +
                $"Condition={matchingAlert.Condition} | " +
                $"PriceAlertId={matchingAlert.Id}");

            return;
        }


        // Do not ask cTrader to create an alert when the
        // current Ask quote has already crossed its boundary.
        // Historical recovery will confirm the tap only after
        // the appropriate LTF candle has fully closed.
        bool quoteAlreadyCrossed =
            symbol.Ask > 0 &&
            (condition == PriceAlertCondition.LowerOrEqual
                ? symbol.Ask <= alertPrice
                : symbol.Ask >= alertPrice);

        if (quoteAlreadyCrossed)
        {
            Print(
                $"FVG PRICE ALERT DEFERRED | " +
                $"Reason=Ask quote already crossed boundary | " +
                $"Symbol={symbol.Name} | " +
                $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"Direction={directionText} | " +
                $"Ask={symbol.Ask} | " +
                $"Boundary={alertPrice} | " +
                $"FVG={fvg.Key} | " +
                $"RecoveryConfirmationTime=" +
                $"{record.RecoveryConfirmationTime?.ToString("O") ?? "NONE"} | " +
                $"RecoveryScanCursor=" +
                $"{record.RecoveryScanCursor?.ToString("O") ?? "NONE"} | " +
                $"Action=WAIT_FOR_COMPLETED_LTF_CANDLE");

            return;
        }


        try
        {
            PriceAlert priceAlert =
                PriceAlerts.Add(
                    symbol,
                    alertPrice,
                    quoteType,
                    condition);

            // Persist the new alert ID immediately.
            // If the message update fails, the alert remains
            // linked to this FVG and can be repaired on retry.
            SetFvgPriceAlertId(record, priceAlert.Id);

            priceAlert.Update(
                symbol,
                alertPrice,
                quoteType,
                condition,
                true,
                message);

            if (deferRegistrySave)
                _fvgRegistrySavePending = true;
            else
                SaveFvgRegistry();

            Print(
                $"FVG PRICE ALERT CREATED | " +
                $"Symbol={symbol.Name} | " +
                $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"Direction={directionText} | " +
                $"Price={alertPrice} | " +
                $"Quote={quoteType} | " +
                $"Condition={condition} | " +
                $"PopupSound=TRUE | " +
                $"Message={message} | " +
                $"Id={priceAlert.Id}");
        }
        catch (Exception ex)
        {
            // If alert creation succeeded but its message update failed,
            // persist the ID immediately so the alert remains recoverable.
            if (record.PriceAlertId.HasValue)
            {
                SaveFvgRegistry();
                _fvgRegistrySavePending = false;
            }

            
            Print(
                $"FVG PRICE ALERT ERROR | " +
                $"Symbol={symbol.Name} | " +
                $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"Direction={directionText} | " +
                $"ExpectedPrice={alertPrice} | " +
                $"FVG={fvg.Key} | " +
                $"PriceAlertId={record.PriceAlertId?.ToString() ?? "NONE"} | " +
                $"Error={ex.Message}");

        }
    }

    private void QueuePriceAlertsForActiveFvgs()
    {
        if (!EnableFvgPriceAlerts)
            return;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null)
            {
                continue;
            }

            if (!record.IsActive ||
                record.State != FvgLifecycleState.Active ||
                record.PriceAlertTriggered)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            /* if (IsSessionOpeningGapOnly(fvg))
            {
                Print(
                    $"FVG PRICE ALERT QUEUE SKIPPED | " +
                    $"Reason=Session opening jump covers entire FVG | " +
                    $"FVG={fvg.Key}");

                continue;
            } */

            if (fvg.TimeFrame != TimeFrame.Monthly &&
                fvg.TimeFrame != TimeFrame.Weekly &&
                fvg.TimeFrame != TimeFrame.Daily)
            {
                continue;
            }

            if (_queuedPriceAlertFvgKeys.Add(record.Key))
            {
                _pendingPriceAlertFvgKeys.Enqueue(record.Key);
            }
        }
    }
   
    private void LogFvgPriceAlertAudit()
    {
        int eligible = 0;
        int historicallyOrLiveTriggered = 0;
        int validAlerts = 0;
        int missingAlerts = 0;
        int invalidOwnedAlerts = 0;
        int unconfirmed = 0;
        int queuedForProcessing = 0;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            if (fvg.TimeFrame != TimeFrame.Monthly &&
                fvg.TimeFrame != TimeFrame.Weekly &&
                fvg.TimeFrame != TimeFrame.Daily)
            {
                continue;
            }

            if (!IsSymbolInConfiguredWatchlists(fvg.SymbolName))
                continue;

            if (!IsConfirmedClosedFvg(fvg))
            {
                unconfirmed++;
                continue;
            }

            eligible++;

            if (record.PriceAlertTriggered)
            {
                historicallyOrLiveTriggered++;
                continue;
            }

            double expectedPrice =
                fvg.Direction == FvgDirection.Bullish
                    ? fvg.UpperPrice
                    : fvg.LowerPrice;

            PriceAlertCondition expectedCondition =
                fvg.Direction == FvgDirection.Bullish
                    ? PriceAlertCondition.LowerOrEqual
                    : PriceAlertCondition.HigherOrEqual;

            Symbol symbol = Symbols.GetSymbol(fvg.SymbolName);

            PriceAlert alert = null;

            if (record.PriceAlertId.HasValue)
            {
                alert = PriceAlerts.Find(
                    record.PriceAlertId.Value);
            }

            bool alertFound = alert != null;

            bool ownedByAnotherFvg =
                record.PriceAlertId.HasValue &&
                IsPriceAlertIdOwnedByAnotherFvg(
                    record.PriceAlertId.Value,
                    record.Key);

            bool configurationCorrect =
                IsFvgPriceAlertConfigurationCorrect(
                    alert,
                    symbol,
                    expectedPrice,
                    PriceAlertQuoteType.Ask,
                    expectedCondition);

            string expectedDirectionText =
                fvg.Direction == FvgDirection.Bullish
                    ? "Bullish"
                    : "Bearish";

            string expectedMessage =
                $"{GetTimeframeLabel(fvg.TimeFrame)} " +
                $"{expectedDirectionText} FVG has been tapped on " +
                $"{fvg.SymbolName.ToUpperInvariant()} | " +
                $"FVG={fvg.Key}";

            bool messageCorrect =
                alertFound &&
                string.Equals(
                    alert.Message,
                    expectedMessage,
                    StringComparison.Ordinal);

            bool valid =
                alertFound &&
                !ownedByAnotherFvg &&
                configurationCorrect &&
                messageCorrect;

            if (valid)
            {
                validAlerts++;
            }
            else
            {
                missingAlerts++;

                if (record.PriceAlertId.HasValue)
                    invalidOwnedAlerts++;

                // Queue for throttled background repair (max 5 per second)
                if (_queuedPriceAlertFvgKeys.Add(record.Key))
                {
                    _pendingPriceAlertFvgKeys.Enqueue(record.Key);
                }

                bool isQueued =
                    _queuedPriceAlertFvgKeys.Contains(record.Key);

                Print(
                    $"FVG PRICE ALERT AUDIT MISSING | " +
                    $"Symbol={fvg.SymbolName} | " +
                    $"Timeframe={GetTimeframeLabel(fvg.TimeFrame)} | " +
                    $"Direction={fvg.Direction} | " +
                    $"ExpectedPrice={expectedPrice} | " +
                    $"ExpectedCondition={expectedCondition} | " +
                    $"FVG={record.Key} | " +
                    $"PriceAlertId={record.PriceAlertId?.ToString() ?? "NONE"} | " +
                    $"AlertFound={alertFound} | " +
                    $"OwnedByAnotherFvg={ownedByAnotherFvg} | " +
                    $"ConfigurationCorrect={configurationCorrect} | " +
                    $"Queued={isQueued} | " +
                    $"Retry=NEXT_RECONCILIATION");
            }

            if (_queuedPriceAlertFvgKeys.Contains(record.Key))
                queuedForProcessing++;
        }

        Print(
            $"FVG PRICE ALERT AUDIT | " +
            $"Eligible={eligible} | " +
            $"Triggered={historicallyOrLiveTriggered} | " +
            $"ValidAlerts={validAlerts} | " +
            $"MissingAlerts={missingAlerts} | " +
            $"InvalidOwnedAlerts={invalidOwnedAlerts} | " +
            $"QueuedForProcessing={queuedForProcessing} | " +
            $"Unconfirmed={unconfirmed}");
    }

    private void ProcessQueuedPriceAlerts()
    {
        if (!EnableFvgPriceAlerts)
            return;

        int processed = 0;

        while (_pendingPriceAlertFvgKeys.Count > 0 &&
               processed < PriceAlertsPerTimerCycle)
        {
            string key =
                _pendingPriceAlertFvgKeys.Dequeue();

            _queuedPriceAlertFvgKeys.Remove(key);

            if (!_fvgRegistry.TryGetValue(
                    key,
                    out FvgRecord record))
            {
                processed++;
                continue;
            }

            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active ||
                record.PriceAlertTriggered)
            {
                processed++;
                continue;
            }

            EnsureFvgPriceAlert(
                record.Formation,
                deferRegistrySave: true);

            processed++;
        }

        // Persist all successful alert ownership changes together.
        if (_fvgRegistrySavePending)
        {
            _fvgRegistrySavePending = false;
            SaveFvgRegistry();
        }
    }

    private void EnsurePriceAlertsForActiveFvgs()
    {
        if (!EnableFvgPriceAlerts)
            return;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null)
            {
                continue;
            }

            if (!record.IsActive || record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            EnsureFvgPriceAlert(record.Formation);
        }
    }

    private void MitigateFvg(
        FvgRecord record,
        double mitigationPrice)
    {
        if (record == null ||
            record.Formation == null ||
            !record.IsActive)
        {
            return;
        }

        FvgFormation fvg = record.Formation;

        record.State = FvgLifecycleState.Mitigated;
        record.IsActive = false;

        InvalidateTrappedOrderflowCache();

        record.MitigationTime = Server.Time;
        record.MitigationPrice = mitigationPrice;

        SaveFvgRegistry();

        PrintFvgLifecycleChange(
            record,
            "MITIGATED",
            mitigationPrice);

        if (record.Formation.TimeFrame == TimeFrame.Monthly ||
            record.Formation.TimeFrame == TimeFrame.Weekly ||
            record.Formation.TimeFrame == TimeFrame.Daily ||
            record.Formation.TimeFrame == TimeFrame.Hour4)
        {
            RebuildTradeEntrySignalsAfterLifecycleRevalidation();

            RebuildPossibleCandidateSignalsFromRegistry();
        }
    }

    private void PrintFvgLifecycleChange(
        FvgRecord record,
        string eventName,
        double price)
    {
        FvgFormation fvg = record.Formation;

        Print(
            $"FVG LIFECYCLE | " +
            $"Event={eventName} | " +
            $"{fvg.SymbolName} | " +
            $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"{GetDirectionLabel(fvg.Direction)} | " +
            $"FVG={fvg.Key} | " +
            $"Price={price} | " +
            $"Lower={fvg.LowerPrice} | " +
            $"CE={fvg.ConsequentEncroachment} | " +
            $"Upper={fvg.UpperPrice}");
    }

    private void ProcessFvgRegistryStatus()
    {
        if (Server.Time - _lastRegistryStatusTime <
            TimeSpan.FromMinutes(RegistryStatusIntervalMinutes))
        {
            return;
        }

        _lastRegistryStatusTime = Server.Time;

        PrintFvgRegistryStatus();
    }

    private void PrintFvgRegistryStatus()
    {
        int active = 0;
        int mitigated = 0;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null)
                continue;

            if (record.State == FvgLifecycleState.Active &&
                record.IsActive)
            {
                active++;
            }
            else if (record.State == FvgLifecycleState.Mitigated &&
                     !record.IsActive)
            {
                mitigated++;
            }
        }

        Print(
            $"FVG REGISTRY STATUS | " +
            $"Total={_fvgRegistry.Count} | " +
            $"Active={active} | " +
            $"Mitigated={mitigated}");
    }

    private void UpdateDashboardImmediatelyForNewFvg(FvgFormation fvg)
    {
        if (fvg == null)
            return;


        string key = $"{fvg.SymbolName}|{fvg.TimeFrame.Name}";


        if (!_dashboardFvgButtons.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        if (!_dashboardFvgMainTexts.TryGetValue(
                key,
                out TextBlock mainText))
        {
            return;
        }

        if (!_dashboardFvgAgeTexts.TryGetValue(
                key,
                out TextBlock ageText))
        {
            return;
        }

        // The exact FVG that was just registered is now
        // authoritative for this Dashboard cell.
        _dashboardPreviousFvgKeys[key] = fvg.Key;

        // Update the main direction text.
        if (fvg.Direction == FvgDirection.Bullish)
        {
            mainText.Text =
                "Bull";

            mainText.ForegroundColor =
                Color.White;

            button.ForegroundColor =
                Color.White;

            button.BackgroundColor =
                Color.FromArgb(
                    255,
                    35,
                    125,
                    70);
        }
        else
        {
            mainText.Text =
                "Bear";

            mainText.ForegroundColor =
                Color.White;

            button.ForegroundColor =
                Color.White;

            button.BackgroundColor =
                Color.FromArgb(
                    255,
                    150,
                    50,
                    55);
        }

        // Update the FVG age immediately.
        ageText.Text =
            GetFvgWeekAgeText(
                fvg.ThirdCandleOpenTime);

        ageText.ForegroundColor =
            Color.White;

        // Start the same flash/flicker mechanism already used
        // by the Dashboard.
        StartDashboardCellFlash(key);

        // Immediately refresh ERL TP Target, Trapped Orderflow, and Bias Alignment
        // when a new Monthly, Weekly, or Daily HTF FVG closes.
        if (fvg.TimeFrame == TimeFrame.Monthly ||
            fvg.TimeFrame == TimeFrame.Weekly ||
            fvg.TimeFrame == TimeFrame.Daily)
        {
            UpdateDashboardTradeEntryTpCell(
                fvg.SymbolName,
                fvg.TimeFrame);

            UpdateDashboardTrappedOrderflowCell(
                fvg.SymbolName,
                fvg.TimeFrame);

            string alignmentKey =
                fvg.TimeFrame == TimeFrame.Monthly ? "M1-W1" :
                fvg.TimeFrame == TimeFrame.Weekly ? "W1-D1" : "D1-4H";

            UpdateDashboardBiasAlignmentCell(
                fvg.SymbolName,
                alignmentKey);
        }
    }

    private void ProcessNewFvg(
        FvgFormation fvg,
        bool isReconciliation)
    {
        if (fvg == null)
            return;

        string key = fvg.Key;

        if (!RegisterFvg(fvg))
            return;

        if (!isReconciliation)
        {
            EnsureFvgPriceAlert(fvg);
        }

        if (isReconciliation)
        {
            Print(
                $"FVG RECONCILIATION REGISTERED | " +
                $"{fvg.SymbolName} | " +
                $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"{GetDirectionLabel(fvg.Direction)} | " +
                $"C3={fvg.ThirdCandleOpenTime:yyyy-MM-dd HH:mm:ss} | " +
                $"Email=SUPPRESSED");

            return;
        }

        bool isHigherTimeframe =
            fvg.TimeFrame == TimeFrame.Monthly ||
            fvg.TimeFrame == TimeFrame.Weekly ||
            fvg.TimeFrame == TimeFrame.Daily;

        RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation(
            false,
            isHigherTimeframe);

        Print(
            $"NEW {fvg.Direction} FVG | " +
            $"{fvg.SymbolName} | " +
            $"{fvg.TimeFrame.Name} | " +
            $"C1={fvg.FirstCandleOpenTime:yyyy-MM-dd HH:mm:ss}" +
            $"->{fvg.FirstCandleCloseTime:yyyy-MM-dd HH:mm:ss} | " +
            $"C2={fvg.MiddleCandleOpenTime:yyyy-MM-dd HH:mm:ss}" +
            $"->{fvg.MiddleCandleCloseTime:yyyy-MM-dd HH:mm:ss} | " +
            $"C3={fvg.ThirdCandleOpenTime:yyyy-MM-dd HH:mm:ss}" +
            $"->{fvg.ThirdCandleCloseTime:yyyy-MM-dd HH:mm:ss} | " +
            $"Gap={fvg.LowerPrice} - {fvg.UpperPrice}");

        // -------------------------------------------------
        // IMMEDIATE DASHBOARD UPDATE
        //
        // The Dashboard must react to the exact same FVG
        // event that drives the New FVG Alerts window.
        //
        // This means a newly formed FVG updates the cell
        // immediately, even when the previous cell value
        // was already Bullish or already Bearish.
        // -------------------------------------------------

        UpdateDashboardImmediatelyForNewFvg(fvg);

        // -------------------------------------------------
        // COLLECTIVE FVG ALERT WINDOW
        //
        // Only genuine live/new FVGs reach this point.
        // Reconciliation FVGs return above and therefore
        // never appear in the alert window.
        // -------------------------------------------------

        AddFvgAlertToCollectiveWindow(fvg);

        // -------------------------------------------------
        // Absolute duplicate protection.
        // -------------------------------------------------

        // -------------------------------------------------
        // STAGE 6: PERSISTENT FVG EMAIL QUEUE
        // -------------------------------------------------

        // Any existing persistent record blocks a duplicate,
        // regardless of its current status.
        if (_fvgEmailQueueRecords.ContainsKey(key) ||
            _alertedFvgKeys.Contains(key) ||
            _queuedFvgEmailKeys.Contains(key) ||
            _submittedFvgEmailKeys.Contains(key))
        {
            Print(
                $"FVG EMAIL DUPLICATE SUPPRESSED | " +
                $"Key={key}");
            return;
        }

        if (!EnableFvgEmailAlerts)
        {
            Print($"FVG: Email alerts disabled. {key}");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;

        EmailQueueRecord emailRecord = new EmailQueueRecord
        {
            Key = key,
            Status = EmailQueueStatus.Pending,
            Attempts = 0,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc,
            Payload = SerializeFvgEmailPayload(fvg)
        };

        // Save Pending before adding the item to the sending queue.
        _fvgEmailQueueRecords.Add(key, emailRecord);

        if (!SaveFvgEmailQueueRecords())
        {
            Print(
                $"FVG EMAIL NOT QUEUED | " +
                $"Persistent save failed | Key={key}");
            return;
        }

        _fvgEmailQueue.Enqueue(fvg);
        _queuedFvgEmailKeys.Add(key);

        _queueCompletionLogged = false;
        _totalFvgEmailsQueued++;

        Print(
            $"FVG EMAIL QUEUED | " +
            $"{fvg.SymbolName} | " +
            $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"{GetDirectionLabel(fvg.Direction)} | " +
            $"Position={_totalFvgEmailsQueued} | " +
            $"Pending={_fvgEmailQueue.Count} | " +
            $"Status=Pending | Persisted=True");

        PrintEmailQueueStatus("NEW FVG ADDED");

    }

    private void PrintEmailQueueStatus(string reason)
    {
        int pending = _fvgEmailQueue.Count;

        int submitted = _emailSubmittedCount;

        int failed = _emailFailedAttemptCount;

        int outstanding =
            Math.Max(0, _totalFvgEmailsQueued - submitted);

        Print(
            $"FVG EMAIL STATUS | " +
            $"{reason} | " +
            $"Total={_totalFvgEmailsQueued} | " +
            $"Accepted={submitted}/{_totalFvgEmailsQueued} | " +
            $"Pending={pending} | " +
            $"FailedAttempts={failed} | " +
            $"Outstanding={outstanding} | " +
            $"Attempts={_emailAttemptCount}");
    }

    private bool SetFvgEmailQueueStatus(
        string key,
        EmailQueueStatus newStatus,
        int attempts)
    {
        if (!_fvgEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print($"FVG EMAIL STATUS UPDATE FAILED | Missing key={key}");
            return false;
        }

        EmailQueueStatus oldStatus = record.Status;
        int oldAttempts = record.Attempts;
        DateTime oldUpdatedUtc = record.UpdatedUtc;

        record.Status = newStatus;
        record.Attempts = attempts;
        record.UpdatedUtc = DateTime.UtcNow;

        if (SaveFvgEmailQueueRecords())
            return true;

        record.Status = oldStatus;
        record.Attempts = oldAttempts;
        record.UpdatedUtc = oldUpdatedUtc;

        return false;
    }

    private bool SetTradeEntryEmailQueueStatus(
        string key,
        EmailQueueStatus newStatus,
        int attempts)
    {
        if (!_tradeEntryEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print(
                $"TRADE ENTRY EMAIL STATUS UPDATE FAILED | Missing key={key}");
            return false;
        }

        EmailQueueStatus oldStatus = record.Status;
        int oldAttempts = record.Attempts;
        DateTime oldUpdatedUtc = record.UpdatedUtc;

        record.Status = newStatus;
        record.Attempts = attempts;
        record.UpdatedUtc = DateTime.UtcNow;

        if (SaveTradeEntryEmailQueueRecords())
            return true;

        record.Status = oldStatus;
        record.Attempts = oldAttempts;
        record.UpdatedUtc = oldUpdatedUtc;

        return false;
    }

    private bool SetAPlusTradeEntryEmailQueueStatus(
        string key,
        EmailQueueStatus newStatus,
        int attempts)
    {
        if (!_aPlusTradeEntryEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print($"A+ EMAIL STATUS UPDATE FAILED | Missing key={key}");
            return false;
        }

        EmailQueueStatus oldStatus = record.Status;
        int oldAttempts = record.Attempts;
        DateTime oldUpdatedUtc = record.UpdatedUtc;

        record.Status = newStatus;
        record.Attempts = attempts;
        record.UpdatedUtc = DateTime.UtcNow;

        if (SaveAPlusTradeEntryEmailQueueRecords())
            return true;

        record.Status = oldStatus;
        record.Attempts = oldAttempts;
        record.UpdatedUtc = oldUpdatedUtc;

        return false;
    }

    private void ProcessFvgEmailQueue()
    {
        if (!EnableFvgEmailAlerts ||
            _fvgEmailQueue.Count == 0)
        {
            return;
        }

        // Keep a controlled interval between email submissions.
        if (Server.Time - _lastEmailSendTime <
            TimeSpan.FromSeconds(EmailSendIntervalSeconds))
        {
            return;
        }

        FvgFormation fvg = _fvgEmailQueue.Peek();

        if (fvg == null)
        {
            _fvgEmailQueue.Dequeue();
            return;
        }

        string key = fvg.Key;

        if (!_fvgEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print(
                $"FVG EMAIL BLOCKED | " +
                $"Persistent record missing | Key={key}");
            Stop();
            return;
        }

        if (record.Status != EmailQueueStatus.Pending)
        {
            Print(
                $"FVG EMAIL BLOCKED | " +
                $"Unexpected status={record.Status} | Key={key}");
            Stop();
            return;
        }

        int attemptNumber = record.Attempts + 1;

        // Save Sending BEFORE calling the email API.
        if (!SetFvgEmailQueueStatus(
                key,
                EmailQueueStatus.Sending,
                attemptNumber))
        {
            Print(
                $"FVG EMAIL NOT SENT | " +
                $"Could not persist Sending status | Key={key}");
            return;
        }

        _emailAttemptsByFvg[key] = attemptNumber;
        _emailAttemptCount++;

        Print(
            $"FVG EMAIL ATTEMPT | " +
            $"{fvg.SymbolName} | " +
            $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
            $"Attempt={attemptNumber} | " +
            $"Status=Sending | Persisted=True");

        try
        {
            bool submitted = TrySendFvgEmail(fvg);

            _lastEmailSendTime = Server.Time;

            if (!submitted)
            {
                // A non-submission result is treated conservatively.
                if (SetFvgEmailQueueStatus(
                        key,
                        EmailQueueStatus.NeedsReview,
                        attemptNumber))
                {
                    _fvgEmailQueue.Dequeue();
                    _queuedFvgEmailKeys.Remove(key);

                    Print(
                        $"FVG EMAIL NEEDS REVIEW | " +
                        $"Send returned false | Key={key}");
                }

                return;
            }

            // Save Submitted BEFORE removing the queued item.
            if (!SetFvgEmailQueueStatus(
                    key,
                    EmailQueueStatus.Submitted,
                    attemptNumber))
            {
                Print(
                    $"FVG EMAIL SUBMISSION UNCERTAIN | " +
                    $"Could not persist Submitted status | Key={key}");
                return;
            }

            _fvgEmailQueue.Dequeue();
            _queuedFvgEmailKeys.Remove(key);
            _failedFvgEmailKeys.Remove(key);
            _submittedFvgEmailKeys.Add(key);
            _alertedFvgKeys.Add(key);

            _emailSubmittedCount++;

            Print(
                $"FVG EMAIL SUBMITTED | " +
                $"{fvg.SymbolName} | " +
                $"{GetTimeframeLabel(fvg.TimeFrame)} | " +
                $"{GetDirectionLabel(fvg.Direction)} | " +
                $"Status=Submitted | Persisted=True | " +
                $"Pending={_fvgEmailQueue.Count}");
        }
        catch (Exception ex)
        {
            _lastEmailSendTime = Server.Time;
            _emailFailedAttemptCount++;
            _failedFvgEmailKeys.Add(key);

            // Do not retry an ambiguous send exception automatically.
            if (SetFvgEmailQueueStatus(
                    key,
                    EmailQueueStatus.NeedsReview,
                    attemptNumber))
            {
                _fvgEmailQueue.Dequeue();
                _queuedFvgEmailKeys.Remove(key);

                Print(
                    $"FVG EMAIL NEEDS REVIEW | " +
                    $"Key={key} | " +
                    $"Error={ex.Message} | " +
                    $"AutomaticRetry=False");
            }
        }

        if (_fvgEmailQueue.Count != _lastLoggedPendingCount)
        {
            _lastLoggedPendingCount = _fvgEmailQueue.Count;
            PrintEmailQueueStatus("QUEUE UPDATE");
        }
    }

    private bool TrySendFvgEmail(FvgFormation fvg)
    {
        SendFvgEmail(fvg);

        return true;
    }

    private void SendFvgEmail(FvgFormation fvg)
    {
        string timeframeLabel = GetTimeframeLabel(fvg.TimeFrame);
        string directionLabel = GetDirectionLabel(fvg.Direction);

        string subject =
            $"🔔 {timeframeLabel} FVG Alert   |   {directionLabel}   |   {fvg.SymbolName}   |   {FormatPakistanTime(fvg.ThirdCandleCloseTime, "d MMM yyyy, ddd, h:mm tt")}";
        
        string body =
            $"New {timeframeLabel} {directionLabel} Fair Value Gap detected on {fvg.SymbolName}.\n\n" +

            $"Asset: {fvg.SymbolName}\n" +
            $"Timeframe: {timeframeLabel}\n" +
            $"Direction: {directionLabel}\n\n" +

            $"◆ FVG PRICE ZONE:\n" +
            $"FVG Upper Price: {fvg.UpperPrice}\n" +
            $"FVG Midpoint (CE) Price: {fvg.ConsequentEncroachment:F5}\n" +
            $"FVG Lower Price: {fvg.LowerPrice}\n\n" +

            $"◆ CANDLE 1:\n" +
            $"Open: {FormatPakistanTime(fvg.FirstCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.FirstCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"High: {fvg.FirstCandleHigh}\n" +
            $"Low: {fvg.FirstCandleLow}\n\n" +

            $"◆ CANDLE 2:\n" +
            $"Open: {FormatPakistanTime(fvg.MiddleCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.MiddleCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"◆ CANDLE 3:\n" +
            $"Open: {FormatPakistanTime(fvg.ThirdCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.ThirdCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"High: {fvg.ThirdCandleHigh}\n" +
            $"Low: {fvg.ThirdCandleLow}\n\n" +

            $"FVG ID:\n{fvg.Key}" +

            $"{emailBodyFooter}";

        try
        {
            Notifications.SendEmail(
                EmailSender,
                EmailReceiver,
                subject,
                body);
        }
        catch (Exception ex)
        {
            Print(
                $"FVG EMAIL ERROR | " +
                $"{fvg.SymbolName} | " +
                $"{timeframeLabel} | " +
                $"{directionLabel} | " +
                $"{ex.Message}");

            throw;
        }
    }

    private bool IsLtfFvgPositionAlignedWithHtf(
        FvgFormation ltfFvg,
        FvgFormation htfFvg)
    {
        if (ltfFvg == null || htfFvg == null)
            return false;

        if (ltfFvg.Direction != htfFvg.Direction)
            return false;

        if (ltfFvg.Direction == FvgDirection.Bullish)
        {
            // Bullish LTF FVG must be inside or above
            // the HTF FVG, not extend below its lower boundary.
            return ltfFvg.UpperPrice >= htfFvg.LowerPrice;
        }

        // Bearish LTF FVG must be inside or below
        // the HTF FVG, not extend above its upper boundary.
        return ltfFvg.LowerPrice <= htfFvg.UpperPrice;
    }

    private List<FvgRecord> FindMatchingTriggeredHtfFvgs(
        FvgFormation ltfFvg,
        bool isPossibleCandidate)
    {
        List<FvgRecord> matches = new List<FvgRecord>();

        if (ltfFvg == null)
            return matches;

        TimeFrame[] candidateHtfs = GetMappedHtfTimeFrames(ltfFvg.TimeFrame);
        
        if (candidateHtfs.Length == 0)
            return matches;

        DateTime ltfFormationTime = ltfFvg.ThirdCandleCloseTime;

        foreach (TimeFrame requiredHtf in candidateHtfs)
        {
            string seriesKey = GetSeriesKey(ltfFvg.SymbolName, requiredHtf);

            if (!_fvgRecordsBySeries.TryGetValue(seriesKey, out List<FvgRecord> htfRecords))
                continue;

            foreach (FvgRecord record in htfRecords)
            {
                if (record == null ||
                    record.Formation == null ||
                    !record.IsActive ||
                    record.State != FvgLifecycleState.Active)
                {
                    continue;
                }

                // Each individual HTF FVG gets its own
                // first Trade Entry opportunity.
                bool alreadyExists = isPossibleCandidate
                    ? _possibleCandidateSignals.ContainsKey(record.Key)
                    : _tradeEntrySignals.ContainsKey(record.Key);

                if (alreadyExists)
                    continue;

                FvgFormation htfFvg =
                    record.Formation;

                if (!IsConfirmedClosedFvg(htfFvg))
                    continue;

                if (htfFvg.TimeFrame != requiredHtf ||
                    htfFvg.Direction != ltfFvg.Direction ||
                    !string.Equals(
                        htfFvg.SymbolName,
                        ltfFvg.SymbolName,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                // LTF formation must occur after this
                // individual HTF FVG's alert was triggered.
                if (!IsHtfConfirmationTargetValidForLtf(
                        record,
                        ltfFormationTime,
                        isPossibleCandidate))
                {
                    continue;
                }

                if (!IsLtfFvgPositionAlignedWithHtf(
                        ltfFvg,
                        htfFvg))
                {
                    continue;
                }

                if (!isPossibleCandidate &&
                    !IsLtfMarketStructureEligible(ltfFvg))
                {
                    continue;
                }

                // Retain every independently qualifying record.
                matches.Add(record);
            }
        }

        return matches;
    }

    private void DetectTradeEntryForNewLtfFvg(
        FvgFormation ltfFvg,
        bool allowEmail,
        bool allowWindow = true)
    {
        if (ltfFvg == null)
            return;

        // Never create a Trade Entry from an unconfirmed
        // or unverified LTF FVG.
        if (!IsConfirmedClosedFvg(ltfFvg))
            return;

        List<FvgRecord> matchingHtfRecords =
            FindMatchingTriggeredHtfFvgs(
                ltfFvg,
                false);

        if (matchingHtfRecords.Count == 0)
            return;

        foreach (FvgRecord htfRecord in matchingHtfRecords)
        {
            // Only the first qualifying LTF FVG
            // can create a TE for this HTF FVG.
            if (htfRecord == null ||
                htfRecord.Formation == null ||
                _tradeEntrySignals.ContainsKey(htfRecord.Key))
            {
                continue;
            }

            FvgFormation htfFvg =
                htfRecord.Formation;

            TradeEntrySignal signal =
                new TradeEntrySignal
                {
                    LtfFvgKey = ltfFvg.Key,
                    HtfFvgKey = htfFvg.Key,
                    TriggerTime = GetTradeEntryTriggerTime(ltfFvg)
                };

            // Final shared validation before the signal is saved
            // or allowed into any notification route.
            if (!IsTradeEntrySignalValid(
                    signal,
                    out FvgRecord validatedLtfRecord,
                    out FvgRecord validatedHtfRecord))
            {
                continue;
            }

            _tradeEntrySignals.Add(
                signal.Key,
                signal);

            // Save immediately so a manual stop cannot
            // lose a newly detected TE.
            SaveTradeEntrySignals();

            if (allowEmail)
                QueueTradeEntryEmail(signal);

            UpdateDashboardTradeEntryCell(
                ltfFvg.SymbolName,
                htfFvg.TimeFrame,
                ltfFvg.TimeFrame);

            // Only a newly detected live Trade Entry may open
            // the collective window. Scheduled rebuilds must not.
            if (allowWindow)
                AddTradeEntryAlertToCollectiveWindow(signal);

            Print(
                $"🔔 TRADE ENTRY CONFIRMED | " +
                $"Symbol={ltfFvg.SymbolName} | " +
                $"Direction={ltfFvg.Direction} | " +
                $"LTF={ltfFvg.TimeFrame.Name} | " +
                $"LTF FVG={ltfFvg.Key} | " +
                $"HTF={htfFvg.TimeFrame.Name} | " +
                $"HTF FVG={htfFvg.Key} | " +
                $"TriggerTime={signal.TriggerTime:yyyy-MM-dd HH:mm:ss}");
        }
    }

    private bool DetectPossibleCandidateForNewLtfFvg(
        FvgFormation ltfFvg,
        bool saveImmediately = true)
    {
        if (ltfFvg == null ||
            !IsConfirmedClosedFvg(ltfFvg))
        {
            return false;
        }

        List<FvgRecord> matchingHtfRecords =
            FindMatchingTriggeredHtfFvgs(
                ltfFvg,
                true);

        bool added = false;

        foreach (FvgRecord htfRecord in matchingHtfRecords)
        {
            if (htfRecord == null ||
                htfRecord.Formation == null ||
                _possibleCandidateSignals.ContainsKey(htfRecord.Key))
            {
                continue;
            }

            PossibleCandidateSignal signal =
                new PossibleCandidateSignal
                {
                    LtfFvgKey = ltfFvg.Key,
                    HtfFvgKey = htfRecord.Key,
                    TriggerTime = ltfFvg.ThirdCandleCloseTime
                };

            if (!IsPossibleCandidateSignalValid(
                    signal,
                    out FvgRecord validatedLtfRecord,
                    out FvgRecord validatedHtfRecord))
            {
                continue;
            }

            _possibleCandidateSignals.Add(
                signal.Key,
                signal);

            added = true;

            Print(
                $"POSSIBLE CANDIDATE CONFIRMED | " +
                $"Symbol={ltfFvg.SymbolName} | " +
                $"Direction={ltfFvg.Direction} | " +
                $"LTF={ltfFvg.TimeFrame.Name} | " +
                $"HTF={htfRecord.Formation.TimeFrame.Name} | " +
                $"TriggerTime={signal.TriggerTime:yyyy-MM-dd HH:mm:ss}");
        }

        if (added && saveImmediately)
            SavePossibleCandidateSignals();

        return added;
    }

    private void RebuildPossibleCandidateSignalsFromRegistry()
    {
        List<string> invalidKeys =
            new List<string>();

        foreach (PossibleCandidateSignal signal
                 in _possibleCandidateSignals.Values)
        {
            if (!IsPossibleCandidateSignalValid(
                    signal,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                invalidKeys.Add(signal.Key);
            }
        }

        foreach (string key in invalidKeys)
            _possibleCandidateSignals.Remove(key);

        List<FvgRecord> activeLtfRecords =
            new List<FvgRecord>();

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            TimeFrame tf = record.Formation.TimeFrame;

            if (tf != TimeFrame.Daily &&
                tf != TimeFrame.Hour4)
            {
                continue;
            }

            activeLtfRecords.Add(record);
        }

        activeLtfRecords.Sort((a, b) =>
            a.Formation.ThirdCandleCloseTime.CompareTo(
                b.Formation.ThirdCandleCloseTime));

        bool added = false;

        foreach (FvgRecord record in activeLtfRecords)
        {
            if (DetectPossibleCandidateForNewLtfFvg(
                    record.Formation,
                    false))
            {
                added = true;
            }
        }

        if (invalidKeys.Count > 0 || added)
            SavePossibleCandidateSignals();

        // Refresh Dashboard cells only when the signal collection changed.
        if (invalidKeys.Count > 0 || added)
        {
            foreach (string symbolName in _dashboardWatchlistSymbols)
            {
                UpdateDashboardPossibleCandidateCell(
                    symbolName,
                    TimeFrame.Monthly,
                    TimeFrame.Daily);

                UpdateDashboardPossibleCandidateCell(
                    symbolName,
                    TimeFrame.Weekly,
                    TimeFrame.Hour4);

                UpdateDashboardPossibleCandidateCell(
                    symbolName,
                    TimeFrame.Daily,
                    TimeFrame.Hour4); 
            }
        }

        Print(
            $"POSSIBLE CANDIDATE REBUILD COMPLETE | " +
            $"RemovedInvalid={invalidKeys.Count} | " +
            $"ActiveLtfRecords={activeLtfRecords.Count} | " +
            $"CurrentSignals={_possibleCandidateSignals.Count}");
    }

    private void RebuildTradeEntrySignalsAfterLifecycleRevalidation(
        bool allowWindow = false,
        bool allowEmail = false)
    {
        List<string> invalidKeys =
            new List<string>();

        foreach (KeyValuePair<string, TradeEntrySignal> item
                 in _tradeEntrySignals)
        {
            if (!IsTradeEntrySignalValid(
                    item.Value,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                invalidKeys.Add(item.Key);
            }
        }

        foreach (string key in invalidKeys)
        {
            _tradeEntrySignals.Remove(key);
        }

        List<FvgRecord> activeLtfRecords =
            new List<FvgRecord>();

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            TimeFrame tf = record.Formation.TimeFrame;

            if (tf != TimeFrame.Daily &&
                tf != TimeFrame.Hour4)
            {
                continue;
            }

            activeLtfRecords.Add(record);
        }

        activeLtfRecords.Sort((a, b) =>
            a.Formation.ThirdCandleCloseTime.CompareTo(
                b.Formation.ThirdCandleCloseTime));

        bool added = false;

        foreach (FvgRecord record in activeLtfRecords)
        {
            int signalsBefore = _tradeEntrySignals.Count;

            DetectTradeEntryForNewLtfFvg(
                record.Formation,
                allowEmail,
                allowWindow);

            if (_tradeEntrySignals.Count > signalsBefore)
                added = true;
        }

        SaveTradeEntrySignals();

        // Refresh all Trade Entry cells only when signals changed.
        if (invalidKeys.Count > 0 || added)
        {
            foreach (string symbolName in _dashboardWatchlistSymbols)
            {
                UpdateDashboardTradeEntryCell(
                    symbolName,
                    TimeFrame.Monthly,
                    TimeFrame.Daily);

                UpdateDashboardTradeEntryCell(
                    symbolName,
                    TimeFrame.Weekly,
                    TimeFrame.Hour4);

                UpdateDashboardTradeEntryCell(
                    symbolName,
                    TimeFrame.Daily,
                    TimeFrame.Hour4);
            }
        }

        RefreshTradeEntryAlertWindow();

        RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation(
            allowEmail,
            allowWindow);

        Print(
            $"TRADE ENTRY REBUILD COMPLETE | " +
            $"RemovedInvalid={invalidKeys.Count} | " +
            $"ActiveLtfCandidates={activeLtfRecords.Count} | " +
            $"CurrentSignals={_tradeEntrySignals.Count}");
    }

    private void RebuildAPlusTradeEntrySignalsAfterLifecycleRevalidation(
        bool allowEmail = false,
        bool allowWindow = false)
    {
        List<string> invalidKeys = new List<string>();

        foreach (APlusTradeEntrySignal signal
                 in _aPlusTradeEntrySignals.Values)
        {
            if (!IsAPlusTradeEntrySignalValid(
                    signal,
                    out TradeEntrySignal tradeEntry,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                invalidKeys.Add(signal.Key);
            }
        }

        bool changed = false;

        foreach (string key in invalidKeys)
        {
            _aPlusTradeEntrySignals.Remove(key);
            changed = true;
        }

        foreach (TradeEntrySignal tradeEntry
                 in _tradeEntrySignals.Values)
        {
            APlusTradeEntrySignal candidate =
                new APlusTradeEntrySignal
                {
                    LtfFvgKey = tradeEntry.LtfFvgKey,
                    HtfFvgKey = tradeEntry.HtfFvgKey,
                    TriggerTime = tradeEntry.TriggerTime
                };

            if (_aPlusTradeEntrySignals.ContainsKey(candidate.Key))
                continue;

            if (!IsAPlusTradeEntrySignalValid(
                    candidate,
                    out TradeEntrySignal validatedTradeEntry,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                continue;
            }

            _aPlusTradeEntrySignals.Add(candidate.Key, candidate);
            changed = true;

            if (allowEmail)
                QueueAPlusTradeEntryEmail(candidate);

            if (allowWindow)
                AddAPlusTradeEntryAlertToCollectiveWindow(candidate);
        }

        if (changed)
        {
            SaveAPlusTradeEntrySignals();

            foreach (string symbolName in _dashboardWatchlistSymbols)
            {
                UpdateDashboardAPlusTradeEntryCell(
                    symbolName,
                    TimeFrame.Monthly,
                    TimeFrame.Daily);

                UpdateDashboardAPlusTradeEntryCell(
                    symbolName,
                    TimeFrame.Weekly,
                    TimeFrame.Hour4);

                UpdateDashboardAPlusTradeEntryCell(
                    symbolName,
                    TimeFrame.Daily,
                    TimeFrame.Hour4);
            }

            RefreshAPlusTradeEntryAlertWindow();
        }

        Print(
            $"A+ TRADE ENTRY REBUILD COMPLETE | " +
            $"RemovedInvalid={invalidKeys.Count} | " +
            $"CurrentSignals={_aPlusTradeEntrySignals.Count}");
    }

    private void ProcessTradeEntryEmailQueue()
    {
        if (!EnableTradeEntryEmailAlerts ||
            _tradeEntryEmailQueue.Count == 0)
        {
            return;
        }

        if (Server.Time - _lastTradeEntryEmailSendTime <
            TimeSpan.FromSeconds(TradeEntryEmailSendIntervalSeconds))
        {
            return;
        }

        TradeEntrySignal signal =
            _tradeEntryEmailQueue.Peek();

        if (signal == null)
        {
            _tradeEntryEmailQueue.Dequeue();
            return;
        }

        string key = signal.Key;

        if (!_tradeEntryEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print(
                $"TRADE ENTRY EMAIL BLOCKED | " +
                $"Persistent record missing | Key={key}");
            Stop();
            return;
        }

        if (record.Status != EmailQueueStatus.Pending)
        {
            Print(
                $"TRADE ENTRY EMAIL BLOCKED | " +
                $"Unexpected status={record.Status} | Key={key}");
            Stop();
            return;
        }

        // Revalidate immediately before sending.
        if (!IsTradeEntrySignalCurrentlyActionable(
                signal,
                out FvgRecord validatedLtfRecord,
                out FvgRecord validatedHtfRecord) ||
            !_tradeEntrySignals.TryGetValue(
                key,
                out TradeEntrySignal currentSignal) ||
            currentSignal == null ||
            currentSignal.LtfFvgKey != signal.LtfFvgKey ||
            currentSignal.HtfFvgKey != signal.HtfFvgKey ||
            currentSignal.TriggerTime.ToUniversalTime() !=
                signal.TriggerTime.ToUniversalTime())
        {
            // Preserve the cancellation decision before removing the item.
            if (SetTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.Cancelled,
                    record.Attempts))
            {
                _tradeEntryEmailQueue.Dequeue();
                _queuedTradeEntryEmailKeys.Remove(key);
                _failedTradeEntryEmailKeys.Remove(key);

                Print(
                    $"TRADE ENTRY EMAIL CANCELLED | " +
                    $"Signal no longer valid | Key={key}");
            }

            return;
        }

        int attemptNumber = record.Attempts + 1;

        // Save Sending BEFORE calling Notifications.SendEmail().
        if (!SetTradeEntryEmailQueueStatus(
                key,
                EmailQueueStatus.Sending,
                attemptNumber))
        {
            Print(
                $"TRADE ENTRY EMAIL NOT SENT | " +
                $"Could not persist Sending status | Key={key}");
            return;
        }

        _tradeEntryEmailAttempts[key] = attemptNumber;
        _tradeEntryEmailAttemptCount++;

        Print(
            $"TRADE ENTRY EMAIL ATTEMPT | " +
            $"Key={key} | " +
            $"Attempt={attemptNumber} | " +
            $"Status=Sending | Persisted=True");

        try
        {
            SendTradeEntryEmail(signal);

            _lastTradeEntryEmailSendTime = Server.Time;

            // Save Submitted BEFORE removing the queued item.
            if (!SetTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.Submitted,
                    attemptNumber))
            {
                Print(
                    $"TRADE ENTRY EMAIL SUBMISSION UNCERTAIN | " +
                    $"Could not persist Submitted status | Key={key}");
                return;
            }

            _tradeEntryEmailQueue.Dequeue();
            _queuedTradeEntryEmailKeys.Remove(key);
            _failedTradeEntryEmailKeys.Remove(key);
            _submittedTradeEntryEmailKeys.Add(key);

            _tradeEntryEmailSubmittedCount++;

            Print(
                $"TRADE ENTRY EMAIL SUBMITTED | " +
                $"Key={key} | " +
                $"Status=Submitted | Persisted=True | " +
                $"Pending={_tradeEntryEmailQueue.Count}");
        }
        catch (Exception ex)
        {
            _lastTradeEntryEmailSendTime = Server.Time;
            _tradeEntryEmailFailedAttemptCount++;
            _failedTradeEntryEmailKeys.Add(key);

            // An exception does not guarantee that the email
            // was never accepted. Do not automatically retry.
            if (SetTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.NeedsReview,
                    attemptNumber))
            {
                _tradeEntryEmailQueue.Dequeue();
                _queuedTradeEntryEmailKeys.Remove(key);

                Print(
                    $"TRADE ENTRY EMAIL NEEDS REVIEW | " +
                    $"Key={key} | " +
                    $"Error={ex.Message} | " +
                    $"AutomaticRetry=False");
            }
        }

        if (_tradeEntryEmailQueue.Count !=
            _lastLoggedPendingTradeEntryEmailCount)
        {
            _lastLoggedPendingTradeEntryEmailCount =
                _tradeEntryEmailQueue.Count;

            Print(
                $"TRADE ENTRY EMAIL STATUS | " +
                $"Total={_totalTradeEntryEmailsQueued} | " +
                $"Submitted={_tradeEntryEmailSubmittedCount} | " +
                $"Pending={_tradeEntryEmailQueue.Count} | " +
                $"FailedAttempts={_tradeEntryEmailFailedAttemptCount}");
        }
    }

    private void ProcessAPlusTradeEntryEmailQueue()
    {
        if (!EnableAPlusTradeEntryEmailAlerts ||
            _aPlusTradeEntryEmailQueue.Count == 0)
        {
            return;
        }

        DateTime lastAnyEmailSend =
            _lastTradeEntryEmailSendTime >
            _lastAPlusTradeEntryEmailSendTime
                ? _lastTradeEntryEmailSendTime
                : _lastAPlusTradeEntryEmailSendTime;

        if (Server.Time - lastAnyEmailSend <
            TimeSpan.FromSeconds(
                APlusTradeEntryEmailSendIntervalSeconds))
        {
            return;
        }

        APlusTradeEntrySignal signal =
            _aPlusTradeEntryEmailQueue.Peek();

        if (signal == null)
        {
            _aPlusTradeEntryEmailQueue.Dequeue();
            return;
        }

        string key = signal.Key;

        if (!_aPlusTradeEntryEmailQueueRecords.TryGetValue(
                key,
                out EmailQueueRecord record))
        {
            Print($"A+ EMAIL BLOCKED | Missing persistent record | Key={key}");
            Stop();
            return;
        }

        if (record.Status != EmailQueueStatus.Pending)
        {
            Print($"A+ EMAIL BLOCKED | Unexpected status={record.Status}");
            Stop();
            return;
        }

        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord) ||
            !_aPlusTradeEntrySignals.TryGetValue(
                key,
                out APlusTradeEntrySignal currentSignal) ||
            currentSignal == null ||
            currentSignal.LtfFvgKey != signal.LtfFvgKey ||
            currentSignal.HtfFvgKey != signal.HtfFvgKey ||
            currentSignal.TriggerTime.ToUniversalTime() !=
                signal.TriggerTime.ToUniversalTime())
        {
            if (SetAPlusTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.Cancelled,
                    record.Attempts))
            {
                _aPlusTradeEntryEmailQueue.Dequeue();
                _queuedAPlusTradeEntryEmailKeys.Remove(key);

                Print($"A+ EMAIL CANCELLED | Signal no longer valid | Key={key}");
            }

            return;
        }

        int attemptNumber = record.Attempts + 1;

        if (!SetAPlusTradeEntryEmailQueueStatus(
                key,
                EmailQueueStatus.Sending,
                attemptNumber))
        {
            Print($"A+ EMAIL NOT SENT | Could not persist Sending | Key={key}");
            return;
        }

        _aPlusTradeEntryEmailAttempts[key] = attemptNumber;
        _aPlusTradeEntryEmailAttemptCount++;

        try
        {
            SendAPlusTradeEntryEmail(signal);

            _lastAPlusTradeEntryEmailSendTime = Server.Time;

            if (!SetAPlusTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.Submitted,
                    attemptNumber))
            {
                Print($"A+ EMAIL SUBMISSION UNCERTAIN | Key={key}");
                return;
            }

            _aPlusTradeEntryEmailQueue.Dequeue();
            _queuedAPlusTradeEntryEmailKeys.Remove(key);
            _submittedAPlusTradeEntryEmailKeys.Add(key);

            _aPlusTradeEntryEmailSubmittedCount++;

            Print($"A+ EMAIL SUBMITTED | Key={key} | Persisted=True");
        }
        catch (Exception ex)
        {
            _lastAPlusTradeEntryEmailSendTime = Server.Time;
            _aPlusTradeEntryEmailFailedAttemptCount++;
            _failedAPlusTradeEntryEmailKeys.Add(key);

            if (SetAPlusTradeEntryEmailQueueStatus(
                    key,
                    EmailQueueStatus.NeedsReview,
                    attemptNumber))
            {
                _aPlusTradeEntryEmailQueue.Dequeue();
                _queuedAPlusTradeEntryEmailKeys.Remove(key);

                Print(
                    $"A+ EMAIL NEEDS REVIEW | " +
                    $"Key={key} | Error={ex.Message} | AutomaticRetry=False");
            }
        }

        if (_aPlusTradeEntryEmailQueue.Count !=
            _lastLoggedPendingAPlusTradeEntryEmailCount)
        {
            _lastLoggedPendingAPlusTradeEntryEmailCount =
                _aPlusTradeEntryEmailQueue.Count;

            Print(
                $"A+ EMAIL STATUS | " +
                $"Total={_totalAPlusTradeEntryEmailsQueued} | " +
                $"Submitted={_aPlusTradeEntryEmailSubmittedCount} | " +
                $"Pending={_aPlusTradeEntryEmailQueue.Count} | " +
                $"Failed={_aPlusTradeEntryEmailFailedAttemptCount}");
        }
    }

    private string FormatTradeEntryEmailSubject(TradeEntrySignal signal)
    {
        if (signal == null)
            return "🔔 Trade Entry Alert";

        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out FvgRecord ltfRecord) ||
            ltfRecord?.Formation == null)
        {
            return $"🔔 Trade Entry Alert | {signal.Key}";
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out FvgRecord htfRecord) ||
            htfRecord?.Formation == null)
        {
            return $"🔔 Trade Entry Alert | {signal.Key}";
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        string direction =
            ltf.Direction == FvgDirection.Bullish
                ? "Bullish"
                : "Bearish";

        string directionIcon =
            ltf.Direction == FvgDirection.Bullish
                ? "🟩"
                : "🟥";

        string htfLabel =
            GetTimeframeLabel(htf.TimeFrame);

        string ltfLabel =
            GetTimeframeLabel(ltf.TimeFrame);

        string formattedTime =
            FormatPakistanTime(
                signal.TriggerTime,
                "d MMM yyyy, ddd, h:mm tt");

        return
            $"🔔 Trade Entry Alert | " +
            $"{ltf.SymbolName} | " +
            $"{direction} {directionIcon} | " +
            $"{htfLabel} IRL | " +
            $"{ltfLabel} Entry | " +
            $"{formattedTime}";
    }

    private void SendTradeEntryEmail(
        TradeEntrySignal signal)
    {
        if (signal == null)
            throw new ArgumentNullException(nameof(signal));

        // Final protection immediately before constructing and sending
        // the email. Never send a stale or invalid Trade Entry.
        if (!IsTradeEntrySignalCurrentlyActionable(
            signal,
            out FvgRecord validatedLtfRecord,
            out FvgRecord validatedHtfRecord))
        {
            throw new InvalidOperationException(
                $"Trade Entry is no longer valid. " +
                $"HTFKey={signal.HtfFvgKey} | " +
                $"LTFKey={signal.LtfFvgKey}");
        }

        string subject =
            FormatTradeEntryEmailSubject(signal);

        string body =
            FormatTradeEntrySignal(signal) +
            emailBodyFooter;

        Notifications.SendEmail(
            EmailSender,
            EmailReceiver,
            subject,
            body);
    }

    private TradeEntrySignal ConvertToTradeEntrySignal(
        APlusTradeEntrySignal signal)
    {
        return new TradeEntrySignal
        {
            LtfFvgKey = signal.LtfFvgKey,
            HtfFvgKey = signal.HtfFvgKey,
            TriggerTime = signal.TriggerTime
        };
    }

    private string FormatAPlusTradeEntryEmailSubject(
        APlusTradeEntrySignal signal)
    {
        if (signal == null)
            return "🔔💎 A+ High-Probable Trade Entry Alert";

        return FormatTradeEntryEmailSubject(
            ConvertToTradeEntrySignal(signal))
            .Replace(
                "🔔 Trade Entry Alert",
                "🔔💎 A+ High-Probable Trade Entry Alert");
    }

    private string FormatAPlusTradeEntryEmailBody(
        APlusTradeEntrySignal signal)
    {
        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return "A+ HIGH-PROBABLE TRADE ENTRY NO LONGER VALID";
        }

        return FormatTradeEntrySignal(tradeEntry).Replace(
            "🔔 TRADE ENTRY CONFIRMED 🔔",
            "🔔💎 A+ HIGH-PROBABLE TRADE ENTRY CONFIRMED 💎🔔") +
            emailBodyFooter;
    }

    private void SendAPlusTradeEntryEmail(
        APlusTradeEntrySignal signal)
    {
        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            throw new InvalidOperationException(
                $"A+ Trade Entry is no longer valid. Key={signal?.Key}");
        }

        Notifications.SendEmail(
            EmailSender,
            EmailReceiver,
            FormatAPlusTradeEntryEmailSubject(signal),
            FormatAPlusTradeEntryEmailBody(signal));
    }

    private void QueueTradeEntryEmail(
        TradeEntrySignal signal)
    {
        if (signal == null)
            return;

        // Do not queue an invalid Trade Entry.
        if (!IsTradeEntrySignalCurrentlyActionable(
            signal,
            out FvgRecord validatedLtfRecord,
            out FvgRecord validatedHtfRecord))
        {
            Print(
                $"TRADE ENTRY EMAIL QUEUE REJECTED | " +
                $"HTFKey={signal.HtfFvgKey} | " +
                $"LTFKey={signal.LtfFvgKey}");

            return;
        }

        if (!EnableTradeEntryEmailAlerts)
        {
            Print(
                $"TRADE ENTRY EMAIL DISABLED | " +
                $"Key={signal.Key}");

            return;
        }

        
        string key = signal.Key;

        // Any existing persistent record blocks a duplicate,
        // regardless of its current status.
        if (_tradeEntryEmailQueueRecords.ContainsKey(key) ||
            _queuedTradeEntryEmailKeys.Contains(key) ||
            _submittedTradeEntryEmailKeys.Contains(key))
        {
            Print(
                $"TRADE ENTRY EMAIL DUPLICATE SUPPRESSED | " +
                $"Key={key}");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;

        EmailQueueRecord emailRecord = new EmailQueueRecord
        {
            Key = key,
            Status = EmailQueueStatus.Pending,
            Attempts = 0,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc,
            Payload = SerializeTradeEntryEmailPayload(signal)
        };

        // Save Pending before adding the item to the sending queue.
        _tradeEntryEmailQueueRecords.Add(key, emailRecord);

        if (!SaveTradeEntryEmailQueueRecords())
        {
            Print(
                $"TRADE ENTRY EMAIL NOT QUEUED | " +
                $"Persistent save failed | Key={key}");
            return;
        }

        _tradeEntryEmailQueue.Enqueue(signal);
        _queuedTradeEntryEmailKeys.Add(key);

        _tradeEntryEmailQueueCompletionLogged = false;
        _totalTradeEntryEmailsQueued++;

        Print(
            $"TRADE ENTRY EMAIL QUEUED | " +
            $"Key={key} | " +
            $"Position={_totalTradeEntryEmailsQueued} | " +
            $"Pending={_tradeEntryEmailQueue.Count} | " +
            $"Status=Pending | Persisted=True");

    }

    private void QueueAPlusTradeEntryEmail(
        APlusTradeEntrySignal signal)
    {
        if (signal == null)
            return;

        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            Print($"A+ EMAIL QUEUE REJECTED | Key={signal.Key}");
            return;
        }

        if (!EnableAPlusTradeEntryEmailAlerts)
            return;

        string key = signal.Key;

        if (_aPlusTradeEntryEmailQueueRecords.ContainsKey(key) ||
            _queuedAPlusTradeEntryEmailKeys.Contains(key) ||
            _submittedAPlusTradeEntryEmailKeys.Contains(key))
        {
            Print($"A+ EMAIL DUPLICATE SUPPRESSED | Key={key}");
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;

        EmailQueueRecord emailRecord = new EmailQueueRecord
        {
            Key = key,
            Status = EmailQueueStatus.Pending,
            Attempts = 0,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc,
            Payload = SerializeAPlusTradeEntryEmailPayload(signal)
        };

        _aPlusTradeEntryEmailQueueRecords.Add(key, emailRecord);

        if (!SaveAPlusTradeEntryEmailQueueRecords())
        {
            Print($"A+ EMAIL NOT QUEUED | Persistent save failed | Key={key}");
            return;
        }

        _aPlusTradeEntryEmailQueue.Enqueue(signal);
        _queuedAPlusTradeEntryEmailKeys.Add(key);

        _totalAPlusTradeEntryEmailsQueued++;

        Print(
            $"A+ TRADE ENTRY EMAIL QUEUED | " +
            $"Key={key} | " +
            $"Pending={_aPlusTradeEntryEmailQueue.Count} | " +
            $"Persisted=True");
    }

    private void InitializeFvgDashboard()
    {
        if (_fvgDashboard != null)
            return;

        _dashboardWatchlistSymbols = GetDashboardSymbols();

        InitializeDashboardSymbolCache();

        List<string> symbols = new List<string>(_dashboardWatchlistSymbols);

        _fvgDashboard = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            Margin = 0
        };

        var headerGrid = new Grid(2, 27)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BackgroundColor = Color.FromHex("#0F0F0F")
        };

        ConfigureDashboardColumnWidths(headerGrid);

        AddDashboardHeader(headerGrid);

        AddDashboardVerticalSeparator(headerGrid, 0, 9, 2);
        AddDashboardVerticalSeparator(headerGrid, 0, 18, 2);

        _fvgDashboard.AddChild(headerGrid);

        _dashboardGrid = new Grid(
            symbols.Count,
            1)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            Margin = new Thickness(5, 0, 5, 0),
            ShowGridLines = true
        };

        for (int row = 0; row < symbols.Count; row++)
        {
            string symbolName = symbols[row];

            Grid rowGrid = new Grid(1, 27)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

            ConfigureDashboardColumnWidths(rowGrid);

            // -------------------------------------------------
            // SYMBOL INFO
            // -------------------------------------------------

            AddDashboardSymbolButton(
                rowGrid,
                0,
                symbolName);

            AddDashboardSpreadCell(
                rowGrid,
                0,
                1,
                symbolName);


            // -------------------------------------------------
            // POSITION TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 2,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 3,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 4,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 5,
                symbolName,
                "M1-W1");

            // Trapped Orderflow Cell for M1-W1 will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 6,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 7,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);     

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 8,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);       

            // After D1 Possible Candidate
            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 9,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);


            // -------------------------------------------------
            // SWING TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 10,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 11,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 12,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 13,
                symbolName,
                "W1-D1");

            // Trapped Orderflow Cell for W1-D1 will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 14,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardFvgButton(
                rowGrid, 0, 15,
                symbolName,
                TimeFrame.Hour4);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 16,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 17,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);

            // After 4H Possible Candidate
            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 18,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);


            // -------------------------------------------------
            // SHORT-TERM SWING TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 19,
                symbolName,
                TimeFrame.Daily);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 20,
                symbolName,
                TimeFrame.Daily);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 21,
                symbolName,
                TimeFrame.Daily);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 22,
                symbolName,
                "D1-4H");

            // Trapped Orderflow Cell for D1-4H will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 23,
                symbolName,
                TimeFrame.Daily);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 24,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 25,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);

            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 26,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);


            // -------------------------------------------------
            // YELLOW CATEGORY SEPARATORS
            // -------------------------------------------------

            AddDashboardVerticalSeparator(
                rowGrid, 0, 9, 1);

            AddDashboardVerticalSeparator(
                rowGrid, 0, 18, 1);


            Border rowBorder = new Border
            {
                Child = rowGrid,

                BorderColor = Color.FromHex("#0F0F0F"),
                BorderThickness = 0,

                BackgroundColor = Color.FromHex("#0F0F0F"),

                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            _dashboardRowBorders[symbolName] = rowBorder;

            _dashboardGrid.AddChild(
                rowBorder,
                row,
                0);
        }

        _fvgDashboard.AddChild(_dashboardGrid);

        Chart.AddControl(_fvgDashboard);

        // Add the loader after the dashboard so it remains visible above it.
        InitializeProcessingLoader();

        if (_recoveryHistoryLoadsInProgress.Count > 0)
        {
            SetProcessingLoader("Loading Historical Data...");
        }

        Print(
            $"FVG DASHBOARD INITIALIZED | " +
            $"Symbols={symbols.Count} | " +
            $"Rows={symbols.Count + 1}");
    }

    private void InitializeProcessingLoader()
    {
        if (_processingLoader != null)
            return;

        _processingLoader = new StackPanel
        {
            Orientation = Orientation.Horizontal,

            Width = 370,
            Height = 30,

            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,

            Margin = new Thickness(12),

            BackgroundColor = Color.FromHex("#3B3B3B"),
            Opacity = 0.95,

            IsVisible = false,
            IsHitTestVisible = false
        };



        Grid _processingGrid =
            new Grid(1, 3)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromArgb(0, 0, 0, 0)
            };

        _processingGrid.Columns[0].SetWidthInStars(1);  
        _processingGrid.Columns[1].SetWidthInStars(1);
        _processingGrid.Columns[2].SetWidthInStars(1);  


        _processingLoaderBar = new ProgressBar
        {
            Width = 100,
            Height = 8,
            IsIndeterminate = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0)
        };

        _processingLoaderMessage = new TextBlock
        {
            Text = "Processing...",
            Width = 195,
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.White,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        _processingLoaderStatus = new TextBlock
        {
            Text = "Working",
            Width = 60,
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.Yellow,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };


        // Both controls occupy the same Grid cell.
        // This lets the main FVG text remain centered while
        // the age/subtext is independently right-aligned.
        _processingGrid.AddChild(
            _processingLoaderBar,
            0,
            0);

        _processingGrid.AddChild(
            _processingLoaderMessage,
            0,
            1);

        _processingGrid.AddChild(
            _processingLoaderStatus,
            0,
            2);

        _processingLoader.AddChild(_processingGrid);

        // _processingLoader.AddChild(_processingLoaderBar);
        // _processingLoader.AddChild(_processingLoaderMessage);
        // _processingLoader.AddChild(_processingLoaderStatus);

        Chart.AddControl(_processingLoader);
    }

    private void SetProcessingLoader(string message)
    {
        if (_processingLoader == null)
            return;

        _processingLoaderMessage.Text = message;
        _processingLoaderStatus.Text = "Working";
        _processingLoader.IsVisible = true;
    }

    private void HideProcessingLoader()
    {
        if (_processingLoader == null)
            return;

        _processingLoader.IsVisible = false;
    }

    private void RefreshRecoveryProcessingLoader()
    {
        if (_processingLoader == null)
            return;

        if (_isStopping)
        {
            HideProcessingLoader();
            return;
        }

        if (_recoveryHistoryLoadsInProgress.Count > 0)
        {
            SetProcessingLoader("Loading Historical Data...");
            return;
        }

        if (_startupCompleted)
            HideProcessingLoader();
    }

    private void InitializeDashboardSymbolCache()
    {
        _dashboardSymbolCache.Clear();

        if (_dashboardWatchlistSymbols == null ||
            _dashboardWatchlistSymbols.Count == 0)
        {
            return;
        }

        System.Diagnostics.Stopwatch watch =
            System.Diagnostics.Stopwatch.StartNew();

        Symbol[] resolvedSymbols =
            Symbols.GetSymbols(
                _dashboardWatchlistSymbols.ToArray());

        if (resolvedSymbols != null)
        {
            foreach (Symbol symbol in resolvedSymbols)
            {
                if (symbol == null)
                    continue;

                _dashboardSymbolCache[symbol.Name] = symbol;
            }
        }

        watch.Stop();

        Print(
            $"DASHBOARD SYMBOL CACHE INITIALIZED | " +
            $"Requested={_dashboardWatchlistSymbols.Count} | " +
            $"Resolved={_dashboardSymbolCache.Count} | " +
            $"Duration={watch.ElapsedMilliseconds}ms");
    }

    private void ConfigureDashboardColumnWidths(
        Grid grid)
    {
        grid.Columns[0].SetWidthInStars(0.75);   // Symbol Name Column
        grid.Columns[1].SetWidthInStars(0.20);   // Spread Column

        // Position Trading
        grid.Columns[2].SetWidthInStars(0.85);   // Monthly HTF IRL FVG Column
        grid.Columns[3].SetWidthInStars(0.70);   // Monthly HTF IRL FVG Trigger Alert Column
        grid.Columns[4].SetWidthInStars(0.6);    // Monthly Swing HTF ERL TP Target Column
        grid.Columns[5].SetWidthInStars(0.50);   // Mothly-Weekly Bias Alignment Column
        grid.Columns[6].SetWidthInStars(0.60);   // Monthly-Weekly Trapped Orderflow Column
        grid.Columns[7].SetWidthInStars(0.6);    // Daily LTF Trade Entry Column
        grid.Columns[8].SetWidthInStars(0.3);    // Daily LTF Possible Candidate Column      
        grid.Columns[9].SetWidthInStars(0.3);    // Daily LTF A+ High-Probable Trade Entry Column  

        // Swing Trading
        grid.Columns[10].SetWidthInStars(0.85);   // Weekly HTF IRL FVG Column
        grid.Columns[11].SetWidthInStars(0.70);   // Weekly HTF IRL FVG Trigger Alert Column
        grid.Columns[12].SetWidthInStars(0.6);   // Weekly Swing HTF ERL TP Target Column
        grid.Columns[13].SetWidthInStars(0.50);  // Weekly-Daily Bias Alignment Column
        grid.Columns[14].SetWidthInStars(0.60);  // Weekly-Daily Trapped Orderflow Column
        grid.Columns[15].SetWidthInStars(0.85);  // 4 Hours LTF IRL FVG Column
        grid.Columns[16].SetWidthInStars(0.6);   // 4 Hours LTF Trade Entry Column
        grid.Columns[17].SetWidthInStars(0.3);   // 4 Hours LTF Possible Candidate Column
        grid.Columns[18].SetWidthInStars(0.3);   // 4 Hours LTF A+ High-Probable Trade Entry Column  

        // Short-Term Swing Trading
        grid.Columns[19].SetWidthInStars(0.85);  // Daily HTF IRL FVG Column
        grid.Columns[20].SetWidthInStars(0.70);  // Daily HTF IRL FVG Trigger Alert Column
        grid.Columns[21].SetWidthInStars(0.6);   // Daily Swing HTF ERL TP Target Column
        grid.Columns[22].SetWidthInStars(0.50);  // Daily-4 Hours Bias Alignment Column
        grid.Columns[23].SetWidthInStars(0.60);  // Daily-4 Hours Trapped Orderflow Column
        grid.Columns[24].SetWidthInStars(0.6);   // 4 Hours SS LTF Trade Entry Column
        grid.Columns[25].SetWidthInStars(0.3);   // 4 Hours SS LTF Possible Candidate Column
        grid.Columns[26].SetWidthInStars(0.3);   // 4 Hours SS LTF A+ High-Probable Trade Entry Column  
    }

    private void AddDashboardVerticalSeparator(
        Grid grid,
        int row,
        int column,
        int rowSpan)
    {
        Border separator = new Border
        {
            Width = 2,

            BackgroundColor = Color.Yellow,

            BorderThickness = 0,

            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        grid.AddChild(
            separator,
            row,
            column,
            rowSpan,
            1);
    }

    private void AddDashboardSpreadCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName)
    {
        TextBlock textBlock = new TextBlock
        {
            Text = "—",

            Padding = new Thickness(0, 0, 0, 0),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor = Color.LightGray,

            BackgroundColor = Color.FromHex("#0F0F0F"),

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,

            TextAlignment = TextAlignment.Left,

            IsHitTestVisible = false
        };

        _dashboardSpreadTexts[symbolName] =
            textBlock;

        Border border =
            CreateDashboardCellBorder(textBlock);

        dashboardGrid.AddChild(
            border,
            row,
            column);
    }

    private void AddDashboardBiasAlignmentCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        string alignmentKey)
    {
        TextBlock textBlock = new TextBlock
        {
            Text = "—",

            Padding = new Thickness(2, 2, 2, 2),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,

            TextAlignment = TextAlignment.Center,

            IsHitTestVisible = false
        };

        string key = $"{symbolName}|{alignmentKey}";

        _dashboardBiasAlignmentTexts[key] = textBlock;

        dashboardGrid.AddChild(
            CreateDashboardCellBorder(textBlock),
            row,
            column);

        UpdateDashboardBiasAlignmentCell(
            symbolName,
            alignmentKey);
    }

    private void UpdateDashboardBiasAlignmentCell(
        string symbolName,
        string alignmentKey)
    {
        string key = $"{symbolName}|{alignmentKey}";

        if (!_dashboardBiasAlignmentTexts.TryGetValue(
                key,
                out TextBlock textBlock))
        {
            return;
        }

        TimeFrame firstTimeFrame;
        TimeFrame secondTimeFrame;

        if (alignmentKey == "M1-W1")
        {
            firstTimeFrame = TimeFrame.Monthly;
            secondTimeFrame = TimeFrame.Weekly;
        }
        else if (alignmentKey == "W1-D1")
        {
            firstTimeFrame = TimeFrame.Weekly;
            secondTimeFrame = TimeFrame.Daily;
        }
        else if (alignmentKey == "D1-4H")
        {
            firstTimeFrame = TimeFrame.Daily;
            secondTimeFrame = TimeFrame.Hour4;
        }
        else
        {
            return;
        }

        if (!TryGetMarketStructureAlignment(
                symbolName,
                firstTimeFrame,
                secondTimeFrame,
                out bool isAligned,
                out string biasAlignmentTrend))
        {
            textBlock.Text = "—";
            textBlock.ForegroundColor = Color.LightGray;
            textBlock.BackgroundColor = Color.Transparent;
            textBlock.VerticalAlignment = VerticalAlignment.Center;
            return;
        }

        if (isAligned)
        {
            textBlock.Text = "✔";
            textBlock.ForegroundColor = Color.White;
            textBlock.FontWeight = FontWeight.Bold;
            textBlock.VerticalAlignment = VerticalAlignment.Center;

            if(biasAlignmentTrend == "Bullish") {
                textBlock.BackgroundColor = Color.FromArgb(255, 35, 125, 70);
            }
            else if(biasAlignmentTrend == "Bearish") {
                textBlock.BackgroundColor = Color.FromArgb(255, 150, 50, 55);
            }
            else if(biasAlignmentTrend == "N/A") {
                textBlock.BackgroundColor = Color.Transparent;
            }
        }
        else
        {
            textBlock.Text = "✖";
            textBlock.ForegroundColor = Color.FromArgb(255, 150, 50, 0);
            textBlock.BackgroundColor = Color.Transparent;
            textBlock.FontWeight = FontWeight.Bold;
            textBlock.VerticalAlignment = VerticalAlignment.Center;
        }
    }
        
    private void UpdateDashboardSpreadValues()
    {
        if (_dashboardWatchlistSymbols == null ||
            _dashboardWatchlistSymbols.Count == 0)
        {
            return;
        }

        int updated = 0;

        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            if (!_dashboardSpreadTexts.TryGetValue(
                    symbolName,
                    out TextBlock spreadText))
            {
                continue;
            }

            if (!_dashboardSymbolCache.TryGetValue(
                    symbolName,
                    out Symbol symbol) ||
                symbol == null ||
                symbol.PipSize <= 0 ||
                symbol.Ask <= 0 ||
                symbol.Bid <= 0)
            {
                spreadText.Text = "—";
                spreadText.ForegroundColor = Color.LightGray;
                spreadText.BackgroundColor =
                    Color.FromHex("#0F0F0F");

                continue;
            }

            double spreadPips =
                (symbol.Ask - symbol.Bid) / symbol.PipSize;

            spreadText.Text =
                spreadPips.ToString(
                    "F1",
                    System.Globalization.CultureInfo.InvariantCulture);

            if (spreadPips > 3.0)
            {
                spreadText.ForegroundColor = Color.White;
                spreadText.BackgroundColor =
                    Color.FromArgb(255, 150, 50, 55);
            }
            else
            {
                spreadText.ForegroundColor = Color.LightGray;
                spreadText.BackgroundColor =
                    Color.FromHex("#0F0F0F");
            }

            updated++;
        }

        Print(
            $"DASHBOARD SPREAD REFRESH COMPLETE | " +
            $"Symbols={updated}/{_dashboardWatchlistSymbols.Count}");
    }

    private void AddDashboardTrappedOrderflowCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame primaryTimeFrame)
    {
        Button button = new Button
        {
            Text = "—",
            Padding = new Thickness(0, 0, 0, 0),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            BorderThickness = 0,
            CornerRadius = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        string key = $"{symbolName}|{primaryTimeFrame.Name}";

        button.Click += args =>
        {
            ShowTrappedOrderflowDetails(
                symbolName,
                primaryTimeFrame);
        };

        _dashboardTrappedOrderflowTexts[key] = button;

        dashboardGrid.AddChild(
            CreateDashboardCellBorder(button),
            row,
            column);

        UpdateDashboardTrappedOrderflowCell(
            symbolName,
            primaryTimeFrame);
    }

    private bool TryGetTrappedOrderflowResult(
        string symbolName,
        TimeFrame primaryTimeFrame,
        out bool hasOpposingOverlap,
        out string displayText)
    {
        string key =
            $"{symbolName}|{primaryTimeFrame.Name}";

        if (_trappedOrderflowCache.TryGetValue(
                key,
                out TrappedOrderflowCacheEntry cached) &&
            cached.DataVersion == _trappedOrderflowDataVersion)
        {
            hasOpposingOverlap = cached.HasOpposingOverlap;
            displayText = cached.DisplayText;

            return cached.HasValidPrimary;
        }

        bool hasValidPrimary =
            CalculateTrappedOrderflowResult(
                symbolName,
                primaryTimeFrame,
                out hasOpposingOverlap,
                out displayText);

        _trappedOrderflowCache[key] =
            new TrappedOrderflowCacheEntry
            {
                DataVersion = _trappedOrderflowDataVersion,
                HasValidPrimary = hasValidPrimary,
                HasOpposingOverlap = hasOpposingOverlap,
                DisplayText = displayText
            };

        return hasValidPrimary;
    }

    private bool CalculateTrappedOrderflowResult(
        string symbolName,
        TimeFrame primaryTimeFrame,
        out bool hasOpposingOverlap,
        out string displayText)
    {
        hasOpposingOverlap = false;
        displayText = "—";

        TimeFrame secondaryTimeFrame;

        if (primaryTimeFrame == TimeFrame.Monthly)
            secondaryTimeFrame = TimeFrame.Weekly;
        else if (primaryTimeFrame == TimeFrame.Weekly)
            secondaryTimeFrame = TimeFrame.Daily;
        else if (primaryTimeFrame == TimeFrame.Daily)
            secondaryTimeFrame = TimeFrame.Hour4;
        else
            return false;

        // Use the same latest active FVG selector as the
        // dashboard's HTF FVG and Trade Entry selection.
        FvgRecord primaryRecord =
            FindLatestActiveFvg(
                symbolName,
                primaryTimeFrame);

        if (primaryRecord == null ||
            primaryRecord.Formation == null ||
            !primaryRecord.TradeEntryTpTarget.HasValue)
        {
            return false;
        }

        FvgFormation primaryFvg =
            primaryRecord.Formation;

        double primaryBoundary =
            primaryFvg.Direction == FvgDirection.Bullish
                ? primaryFvg.LowerPrice
                : primaryFvg.UpperPrice;

        double? bodyExtreme =
            CalculateTrappedOrderflowBodyExtreme(
                primaryFvg,
                primaryRecord.TradeEntryTpTargetFrozen
                    ? primaryRecord.PriceAlertTriggeredTime
                    : null);

        if (!bodyExtreme.HasValue)
            return false;

        if (double.IsNaN(primaryBoundary) ||
            double.IsInfinity(primaryBoundary) ||
            double.IsNaN(bodyExtreme.Value) ||
            double.IsInfinity(bodyExtreme.Value))
        {
            return false;
        }

        // Normalize the primary FVG-to-ERL range.
        double rangeLow =
            Math.Min(primaryBoundary, bodyExtreme.Value);

        double rangeHigh =
            Math.Max(primaryBoundary, bodyExtreme.Value);

        FvgDirection opposingDirection =
            primaryFvg.Direction == FvgDirection.Bullish
                ? FvgDirection.Bearish
                : FvgDirection.Bullish;

        bool primaryTimeFrameOverlap =
            HasOpposingFvgOverlap(
                symbolName,
                primaryTimeFrame,
                opposingDirection,
                rangeLow,
                rangeHigh);

        bool secondaryTimeFrameOverlap =
            HasOpposingFvgOverlap(
                symbolName,
                secondaryTimeFrame,
                opposingDirection,
                rangeLow,
                rangeHigh);

        hasOpposingOverlap =
            primaryTimeFrameOverlap ||
            secondaryTimeFrameOverlap;

        if (!hasOpposingOverlap)
        {
            displayText = "✔";         
            return true;
        }

        string primaryLabel =
            primaryTimeFrame == TimeFrame.Monthly
                ? "M1"
                : primaryTimeFrame == TimeFrame.Weekly
                    ? "W1"
                    : "D1";

        string secondaryLabel =
            secondaryTimeFrame == TimeFrame.Weekly
                ? "W1"
                : secondaryTimeFrame == TimeFrame.Daily
                    ? "D1"
                    : "4H";

        string directionLabel =
            opposingDirection == FvgDirection.Bearish
                ? "Bear"
                : "Bull";

        if (primaryTimeFrameOverlap &&
            secondaryTimeFrameOverlap)
        {
            displayText =
                $"⚠️{primaryLabel}+{secondaryLabel} {directionLabel}";       // ✋🏻🛑⏹️⚠️🟥⭕🔴‼️❕
        }
        else if (primaryTimeFrameOverlap)
        {
            displayText =
                $"⚠️{primaryLabel} {directionLabel}";
        }
        else
        {
            displayText =
                $"⚠️{secondaryLabel} {directionLabel}";
        }

        return true;
    }

    private bool HasOpposingFvgOverlap(
        string symbolName,
        TimeFrame opposingTimeFrame,
        FvgDirection opposingDirection,
        double rangeLow,
        double rangeHigh)
    {
        string seriesKey =
            GetSeriesKey(
                symbolName,
                opposingTimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            return false;
        }

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg =
                record.Formation;

            if (fvg.TimeFrame != opposingTimeFrame ||
                fvg.Direction != opposingDirection ||
                !string.Equals(
                    fvg.SymbolName,
                    symbolName,
                    StringComparison.Ordinal))
            {
                continue;
            }

            // Ignore malformed price zones.
            if (double.IsNaN(fvg.LowerPrice) ||
                double.IsInfinity(fvg.LowerPrice) ||
                double.IsNaN(fvg.UpperPrice) ||
                double.IsInfinity(fvg.UpperPrice) ||
                fvg.LowerPrice > fvg.UpperPrice)
            {
                continue;
            }

            // Inclusive overlap: touching boundaries count.
            bool overlaps =
                fvg.LowerPrice <= rangeHigh &&
                fvg.UpperPrice >= rangeLow;

            if (overlaps)
                return true;
        }

        return false;
    }

    private List<FvgRecord> GetOpposingFvgOverlaps(
        string symbolName,
        TimeFrame opposingTimeFrame,
        FvgDirection opposingDirection,
        double rangeLow,
        double rangeHigh)
    {
        List<FvgRecord> matches = new List<FvgRecord>();

        string seriesKey =
            GetSeriesKey(symbolName, opposingTimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            return matches;
        }

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            if (fvg.TimeFrame != opposingTimeFrame ||
                fvg.Direction != opposingDirection ||
                !string.Equals(
                    fvg.SymbolName,
                    symbolName,
                    StringComparison.Ordinal))
            {
                continue;
            }

            if (double.IsNaN(fvg.LowerPrice) ||
                double.IsInfinity(fvg.LowerPrice) ||
                double.IsNaN(fvg.UpperPrice) ||
                double.IsInfinity(fvg.UpperPrice) ||
                fvg.LowerPrice > fvg.UpperPrice)
            {
                continue;
            }

            bool overlaps =
                fvg.LowerPrice <= rangeHigh &&
                fvg.UpperPrice >= rangeLow;

            if (overlaps)
                matches.Add(record);
        }

        return matches;
    }

    private string FormatTrappedOrderflowDetails(
        string symbolName,
        TimeFrame primaryTimeFrame)
    {
        TimeFrame secondaryTimeFrame;

        if (primaryTimeFrame == TimeFrame.Monthly)
            secondaryTimeFrame = TimeFrame.Weekly;
        else if (primaryTimeFrame == TimeFrame.Weekly)
            secondaryTimeFrame = TimeFrame.Daily;
        else if (primaryTimeFrame == TimeFrame.Daily)
            secondaryTimeFrame = TimeFrame.Hour4;
        else
            return "Unsupported Trapped Orderflow timeframe.";

        string result =
            $"==========================================\n" +
            $"TRAPPED ORDERFLOW DETAILS\n" +
            $"==========================================\n\n" +

            $"Symbol: {symbolName}\n" +
            $"Primary Higher Timeframe (HTF): {primaryTimeFrame.Name}\n" +
            $"Secondary Medium Timeframe (MTF): {secondaryTimeFrame.Name}\n\n";

        FvgRecord primaryRecord =
            FindLatestActiveFvg(
                symbolName,
                primaryTimeFrame);

        if (primaryRecord == null ||
            primaryRecord.Formation == null)
        {
            return result +
                $"==========================================\n" +
                $"◆  PRIMARY HTF SWING EXTREME DETAILS:\n" +
                $"==========================================\n" +
                "Not available - No active Primary HTF FVG.\n\n" +

                $"==========================================\n" +
                $"◆  TRAPPED ORDERFLOW STATUS:\n" +
                $"==========================================\n" +
                "Cannot determine.";
        }

        FvgFormation primaryFvg = primaryRecord.Formation;

        result +=
            $"==========================================\n" +
            $"◆  PRIMARY HTF SWING EXTREME DETAILS:\n" +
            $"==========================================\n" +
            $"HTF Swing ERL TP Target (Candle-Wick Extreme): " +
            $"{FormatTradeEntryErlTargetDetails(primaryFvg, primaryRecord)}\n" +
            FormatTrappedOrderflowBodyExtremeDetails(primaryFvg, primaryRecord) + "\n\n";


        result +=
            $"==========================================\n" +
            $"◆  PRIMARY HTF FVG:\n" +
            $"==========================================\n" +
            
            $"Direction: {primaryFvg.Direction} {(primaryFvg.Direction == FvgDirection.Bullish ? "🔼" : "🔽")}\n" +
            $"FVG Upper Boundary: {primaryFvg.UpperPrice}\n" +
            $"FVG Lower Boundary: {primaryFvg.LowerPrice}\n" +
            $"HTF Swing ERL TP Target (Candle-Wick Extreme): " +
            $"{FormatTradeEntryErlTargetDetails(primaryFvg, primaryRecord)}\n" +
            FormatTrappedOrderflowBodyExtremeDetails(primaryFvg, primaryRecord) + "\n" +
            $"FVG Lifecycle: {primaryRecord.State}\n\n";

        double? bodyExtreme =
            CalculateTrappedOrderflowBodyExtreme(
                primaryFvg,
                primaryRecord.TradeEntryTpTargetFrozen
                    ? primaryRecord.PriceAlertTriggeredTime
                    : null);

        if (!primaryRecord.TradeEntryTpTarget.HasValue)
        {
            return result +
                $"==========================================\n" +
                $"◆  TRAPPED ORDERFLOW STATUS:\n" +
                $"==========================================\n" +
                "Cannot determine - Primary HTF ERL TP Target is unavailable.";
        }

        if (!bodyExtreme.HasValue ||
            double.IsNaN(bodyExtreme.Value) ||
            double.IsInfinity(bodyExtreme.Value))
        {
            return result +
                $"==========================================\n" +
                $"◆  TRAPPED ORDERFLOW STATUS:\n" +
                $"==========================================\n" +
                "Cannot determine - Primary HTF Candle-Body Extreme is unavailable.";
        }

        double primaryBoundary =
            primaryFvg.Direction == FvgDirection.Bullish
                ? primaryFvg.LowerPrice
                : primaryFvg.UpperPrice;

        double rangeLow =
            Math.Min(primaryBoundary, bodyExtreme.Value);

        double rangeHigh =
            Math.Max(primaryBoundary, bodyExtreme.Value);

        FvgDirection opposingDirection =
            primaryFvg.Direction == FvgDirection.Bullish
                ? FvgDirection.Bearish
                : FvgDirection.Bullish;

        List<FvgRecord> primaryMatches =
            GetOpposingFvgOverlaps(
                symbolName,
                primaryTimeFrame,
                opposingDirection,
                rangeLow,
                rangeHigh);

        List<FvgRecord> secondaryMatches =
            GetOpposingFvgOverlaps(
                symbolName,
                secondaryTimeFrame,
                opposingDirection,
                rangeLow,
                rangeHigh);

        bool isTrapped =
            primaryMatches.Count > 0 ||
            secondaryMatches.Count > 0;


        result +=
            $"==========================================\n" +
            $"◆  TRAPPED ORDERFLOW STATUS:\n" +
            $"==========================================\n" +
            (isTrapped
                ? "⚠️ TRAPPED ORDERFLOW DETECTED\n\n"
                : "✔ NOT TRAPPED - No opposing-direction FVG overlap detected.\n\n");

        result +=
            $"Trapped Orderflow Detection Range Low: {rangeLow}\n" +
            $"Trapped Orderflow Detection Range High: {rangeHigh}\n\n";

        result +=
            $"====================================================\n" +
            $"◆  OPPOSING-DIRECTION PRIMARY {primaryTimeFrame.Name.ToUpperInvariant()} HTF FVGs:\n" +
            $"====================================================\n";

        result += primaryMatches.Count == 0
            ? "No matching active FVGs.\n\n"
            : string.Join(
                "\n\n\n====================================================\n\n\n",
                primaryMatches.ConvertAll(
                    FormatTrappedOrderflowOpposingFvg));

        result +=
            $"\n\n====================================================\n" +
            $"◆  OPPOSING-DIRECTION SECONDARY {secondaryTimeFrame.Name.ToUpperInvariant()} MTF FVGs:\n" +
            $"====================================================\n";

        result += secondaryMatches.Count == 0
            ? "No matching active FVGs.\n"
            : string.Join(
                "\n\n\n====================================================\n\n\n",
                secondaryMatches.ConvertAll(
                    FormatTrappedOrderflowOpposingFvg));

        return result;
    }

    private string FormatTrappedOrderflowOpposingFvg(
        FvgRecord record)
    {
        FvgFormation fvg = record.Formation;

        return
            $"Timeframe: {fvg.TimeFrame.Name}\n" +
            $"Direction: {fvg.Direction} {(fvg.Direction == FvgDirection.Bullish ? "🔼" : "🔽")}\n\n" +

            $"FVG Formation Time (C3 Open, PKT): " +
            $"{FormatPakistanTime(fvg.ThirdCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"FVG Confirmation Time (C3 Close, PKT): " +
            $"{FormatPakistanTime(fvg.ThirdCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"FVG Upper Boundary: {fvg.UpperPrice}\n" +
            $"FVG Midpoint (CE): {fvg.ConsequentEncroachment}\n" +
            $"FVG Lower Boundary: {fvg.LowerPrice}\n\n" +

            /* $"HTF Swing ERL TP Target (Candle-Wick Extreme): " +
            $"{FormatTradeEntryErlTargetDetails(fvg, record)}\n" +
            $"{FormatTrappedOrderflowBodyExtremeDetails(fvg, record)}\n\n" + */

            $"FVG Lifecycle: {record.State}\n" +
            $"FVG ID:\n{fvg.Key}";
    }

    private void ShowTrappedOrderflowDetails(
        string symbolName,
        TimeFrame primaryTimeFrame)
    {
        if (_trappedOrderflowDetailWindow != null)
        {
            try
            {
                _trappedOrderflowDetailWindow.Close();
            }
            catch
            {
                // Ignore errors while replacing the window.
            }
        }

        _trappedOrderflowDetailSymbol = symbolName;
        _trappedOrderflowDetailTimeFrame = primaryTimeFrame;

        _trappedOrderflowDetailText = new TextBlock
        {
            Text = FormatTrappedOrderflowDetails(
                symbolName,
                primaryTimeFrame),
            FontSize = 15,
            ForegroundColor = Color.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(15),
            Padding = new Thickness(10)
        };

        ScrollViewer scrollViewer = new ScrollViewer
        {
            Content = _trappedOrderflowDetailText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BackgroundColor = Color.FromHex("#0F0F0F")
        };

        _trappedOrderflowDetailWindow = new Window
        {
            Title = $"Trapped Orderflow - {symbolName} - {primaryTimeFrame.Name}",
            Child = scrollViewer,
            Width = 1200,
            Height = 750,
            MinWidth = 550,
            MinHeight = 500,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Top = 20,
            Topmost = true
        };

        _trappedOrderflowDetailWindow.Closed += args =>
        {
            _trappedOrderflowDetailWindow = null;
            _trappedOrderflowDetailText = null;
            _trappedOrderflowDetailSymbol = null;
        };

        _trappedOrderflowDetailWindow.Show();
    }

    private void RefreshTrappedOrderflowDetailWindow()
    {
        if (_trappedOrderflowDetailText == null ||
            string.IsNullOrWhiteSpace(_trappedOrderflowDetailSymbol))
        {
            return;
        }

        _trappedOrderflowDetailText.Text =
            FormatTrappedOrderflowDetails(
                _trappedOrderflowDetailSymbol,
                _trappedOrderflowDetailTimeFrame);
    }

    private void UpdateDashboardTrappedOrderflowCell(
        string symbolName,
        TimeFrame primaryTimeFrame)
    {
        string key = $"{symbolName}|{primaryTimeFrame.Name}";

        if (!_dashboardTrappedOrderflowTexts.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        bool hasOpposingOverlap;
        string displayText;

        bool hasValidPrimary =
            TryGetTrappedOrderflowResult(
                symbolName,
                primaryTimeFrame,
                out hasOpposingOverlap,
                out displayText);

        if (!hasValidPrimary)
        {
            button.Text = "—";
            button.ForegroundColor = Color.LightGray;
            button.BackgroundColor = Color.FromHex("#0F0F0F");

            if (string.Equals(
                _trappedOrderflowDetailSymbol,
                symbolName,
                StringComparison.Ordinal) &&
                _trappedOrderflowDetailTimeFrame == primaryTimeFrame)
            {
                RefreshTrappedOrderflowDetailWindow();
            }

            return;
        }

        button.Text = displayText;
        button.ForegroundColor = Color.White;
        button.FontWeight = FontWeight.Bold;

        button.BackgroundColor = hasOpposingOverlap
            ? Color.FromArgb(255, 150, 50, 55)
            : Color.FromArgb(255, 35, 125, 70);

        if (string.Equals(
            _trappedOrderflowDetailSymbol,
            symbolName,
            StringComparison.Ordinal) &&
            _trappedOrderflowDetailTimeFrame == primaryTimeFrame)
        {
            RefreshTrappedOrderflowDetailWindow();
        }
        
    }
    
    private void AddDashboardPriceAlertCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame timeFrame)
    {
        TextBlock textBlock = new TextBlock
        {
            Text = "—",

            Padding = new Thickness(2, 0, 2, 0),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor =
                Color.LightGray,

            BackgroundColor =
                Color.FromHex("#0F0F0F"),

            HorizontalAlignment =
                HorizontalAlignment.Stretch,

            VerticalAlignment =
                VerticalAlignment.Center,

            TextAlignment =
                TextAlignment.Center,

            IsHitTestVisible = false
        };

        string key =
            GetPriceAlertDashboardKey(
                symbolName,
                timeFrame);

        _dashboardPriceAlertTexts[key] =
            textBlock;

        Border border =
            CreateDashboardCellBorder(textBlock);

        dashboardGrid.AddChild(
            border,
            row,
            column);
    }

    private void AddDashboardAPlusTradeEntryCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {

        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";

        Button button = new Button
        {
            Text = "—",
            FontSize = 11,
            Padding = new Thickness(2, 2, 2, 2),
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            BorderThickness = 0,
            CornerRadius = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        button.Click += args =>
        {
            APlusTradeEntrySignal signal =
                FindLatestAPlusTradeEntrySignal(
                    symbolName,
                    htfTimeFrame,
                    ltfTimeFrame);

            if (signal == null)
                return;

            ShowAPlusTradeEntryDetails(signal);
        };

        _dashboardAPlusTradeEntryButtons[key] = button;

        dashboardGrid.AddChild(
            CreateDashboardCellBorder(button),
            row,
            column);

        UpdateDashboardAPlusTradeEntryCell(
            symbolName,
            htfTimeFrame,
            ltfTimeFrame);
    }

    private string GetTriggeredPriceAlertDashboardText(
        FvgRecord record)
    {
        if (record == null ||
            record.Formation == null ||
            !record.PriceAlertTriggered)
        {
            return "—";
        }

        FvgFormation fvg = record.Formation;

        double alertPrice;
        string fvgDirectionText;

        if (fvg.Direction == FvgDirection.Bullish)          // Bullish ↑⬆️🔼⤴️🔺
        {
            alertPrice = fvg.UpperPrice;
            fvgDirectionText = "⤴️";
        }
        else                                                // Bearish ↓⬇️🔽⤵️🔻
        {
            alertPrice = fvg.LowerPrice;
            fvgDirectionText = "⤵️";
        }


        int digits = -1;

        if (record.PriceAlertId.HasValue)
        {
            PriceAlert alert =
                PriceAlerts.Find(record.PriceAlertId.Value);

            if (alert != null && alert.Symbol != null)
                digits = alert.Symbol.Digits;
        }

        string precisePrice =
            digits >= 0
                ? alertPrice.ToString(
                    $"F{digits}",
                    System.Globalization.CultureInfo.InvariantCulture)
                : alertPrice.ToString(
                    "G",
                    System.Globalization.CultureInfo.InvariantCulture);

        return
            // $"{GetShortTimeframeLabel(fvg.TimeFrame)} " +
            $"{GetShortTimeframeLabel(fvg.TimeFrame).TrimEnd('1')}" +
            $"{fvgDirectionText} " +
            $"{precisePrice}";
    }

    private void AddDashboardHeader(Grid dashboardGrid)
    {

        // -------------------------------------------------
        // FULL-HEIGHT SYMBOL & SPREAD HEADERS (ROWS 0–1)
        // -------------------------------------------------

        AddDashboardSortHeaderButton(
            dashboardGrid, 0, 0,
            "Symbol",
            DashboardSortColumn.Symbol,
            rowSpan: 2);

        AddDashboardSortHeaderButton(
            dashboardGrid, 0, 1,
            "Spread",
            DashboardSortColumn.Spread,
            rowSpan: 2);

        // -------------------------------------------------
        // MAIN PARENT HEADINGS (ROW 0)
        // -------------------------------------------------

        AddDashboardGroupHeader(
            dashboardGrid,
            "Position Trading - (M1, W1, D1)",
            2,
            8);

        AddDashboardGroupHeader(
            dashboardGrid,
            "Swing Trading - (W1, D1, 4H)",
            10,
            9);

        AddDashboardGroupHeader(
            dashboardGrid,
            "Short-Term Swing Trading - (D1, 4H)",
            19,
            8);

        // -------------------------------------------------
        // POSITION TRADING SUB-COLUMNS
        // -------------------------------------------------

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 2,
            "M1 IRL FVG",
            DashboardSortColumn.HTF_IRL_FVG_M1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 3,
            "M1 IRL Trigger Alert",
            DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_M1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 4,
            "M1 ERL TP Target",
            DashboardSortColumn.HTF_Swing_ERL_TP_Target_M1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 5,
            "M1-W1 Align",
            DashboardSortColumn.Bias_Alignment_M1_W1);

        // Trapped Orderflow Header Sortable Button for M1-W1 will be Replaced Here
        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 6,
            "M1-W1 Trapped",
            DashboardSortColumn.Trapped_Orderflow_M1_W1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 7,
            "D1 Entry",
            DashboardSortColumn.LTF_Trade_Entry_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 8,
            "D1 PC",
            DashboardSortColumn.LTF_Possible_Candidate_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 9,
            "D1 A+",
            DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_D1);

        // -------------------------------------------------
        // SWING TRADING SUB-COLUMNS
        // -------------------------------------------------

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 10,
            "W1 IRL FVG",
            DashboardSortColumn.HTF_IRL_FVG_W1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 11,
            "W1 IRL Trigger Alert",
            DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_W1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 12,
            "W1 ERL TP Target",
            DashboardSortColumn.HTF_Swing_ERL_TP_Target_W1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 13,
            "W1-D1 Align",
            DashboardSortColumn.Bias_Alignment_W1_D1);

        // Trapped Orderflow Header Sortable Button for W1-D1 will be Replaced Here
        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 14,
            "W1-D1 Trapped",
            DashboardSortColumn.Trapped_Orderflow_W1_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 15,
            "4H IRL FVG",
            DashboardSortColumn.LTF_IRL_FVG_4H);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 16,
            "4H Entry",
            DashboardSortColumn.LTF_Trade_Entry_4H);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 17,
            "4H PC",
            DashboardSortColumn.LTF_Possible_Candidate_4H);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 18,
            "4H A+",
            DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_4H);

        // -------------------------------------------------
        // SHORT-TERM SWING TRADING SUB-COLUMNS
        // -------------------------------------------------

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 19,
            "D1 IRL FVG",
            DashboardSortColumn.HTF_IRL_FVG_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 20,
            "D1 IRL Trigger Alert",
            DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 21,
            "D1 ERL TP Target",
            DashboardSortColumn.HTF_Swing_ERL_TP_Target_D1);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 22,
            "D1-4H Align",
            DashboardSortColumn.Bias_Alignment_D1_4H);

        // Trapped Orderflow Header Sortable Button for D1-4H will be Replaced Here
        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 23,
            "D1-4H Trapped",
            DashboardSortColumn.Trapped_Orderflow_D1_4H);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 24,
            "4H Entry",
            DashboardSortColumn.LTF_Trade_Entry_4H_SS);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 25,
            "4H PC",
            DashboardSortColumn.LTF_Possible_Candidate_4H_SS);

        AddDashboardSortHeaderButton(
            dashboardGrid, 1, 26,
            "4H A+",
            DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_4H_SS);
    }

    private void AddDashboardGroupHeader(
        Grid dashboardGrid,
        string heading,
        int column,
        int columnSpan)
    {
        TextBlock textBlock = new TextBlock
        {
            Text = heading,

            FontSize = 12,
            FontWeight = FontWeight.Bold,

            ForegroundColor = Color.Yellow,
            BackgroundColor = Color.FromHex("#0F0F0F"),

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,

            TextAlignment = TextAlignment.Center,

            Padding = new Thickness(0, 2, 0, 2),
            Margin = new Thickness(0, 0, 0, 0),

            IsHitTestVisible = false
        };

        dashboardGrid.AddChild(
            textBlock,
            0,
            column,
            1,
            columnSpan);
    }

    private void AddDashboardTradeEntryCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {

        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";

        Button button = new Button
        {
            Text = "—",
            Padding = new Thickness(2, 2, 2, 2),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            BorderThickness = 0,
            CornerRadius = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        button.Click += args =>
        {
            TradeEntrySignal signal =
                FindLatestTradeEntrySignal(
                    symbolName,
                    htfTimeFrame,
                    ltfTimeFrame);

            if (signal == null)
                return;

            ShowTradeEntryDetails(signal);
        };

        _dashboardTradeEntryButtons[key] = button;

        dashboardGrid.AddChild(
            CreateDashboardCellBorder(button),
            row,
            column);

        UpdateDashboardTradeEntryCell(
            symbolName,
            htfTimeFrame,
            ltfTimeFrame);
    }

    private bool IsPossibleCandidateSignalValid(
        PossibleCandidateSignal signal,
        out FvgRecord ltfRecord,
        out FvgRecord htfRecord)
    {
        ltfRecord = null;
        htfRecord = null;

        if (signal == null ||
            string.IsNullOrWhiteSpace(signal.LtfFvgKey) ||
            string.IsNullOrWhiteSpace(signal.HtfFvgKey))
        {
            return false;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out ltfRecord) ||
            ltfRecord?.Formation == null)
        {
            return false;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out htfRecord) ||
            htfRecord?.Formation == null)
        {
            return false;
        }

        if (!ltfRecord.IsActive ||
            ltfRecord.State != FvgLifecycleState.Active ||
            !htfRecord.IsActive ||
            htfRecord.State != FvgLifecycleState.Active)
        {
            return false;
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        if (!IsConfirmedClosedFvg(ltf) ||
            !IsConfirmedClosedFvg(htf))
        {
            return false;
        }

        if (!string.Equals(
                ltf.SymbolName,
                htf.SymbolName,
                StringComparison.Ordinal))
        {
            return false;
        }

        bool correctTimeframePair =
            (ltf.TimeFrame == TimeFrame.Daily &&
             htf.TimeFrame == TimeFrame.Monthly) ||
            (ltf.TimeFrame == TimeFrame.Hour4 &&
             htf.TimeFrame == TimeFrame.Weekly) ||
            (ltf.TimeFrame == TimeFrame.Hour4 &&
             htf.TimeFrame == TimeFrame.Daily);

        if (!correctTimeframePair ||
            ltf.Direction != htf.Direction)
        {
            return false;
        }

        if (signal.TriggerTime.ToUniversalTime() !=
            ltf.ThirdCandleCloseTime.ToUniversalTime())
        {
            return false;
        }

        if(ltf.ThirdCandleCloseTime.ToUniversalTime() <= htf.ThirdCandleCloseTime.ToUniversalTime())
        {
            return false;
        }

        if (!IsLtfFvgPositionAlignedWithHtf(ltf, htf))
            return false;

        // Deliberately no Market Structure / CHoCH check.
        // Authentic Possible Candidates do not require
        // PriceAlertTriggeredTime. Recovered candidates must form
        // after their recovered confirmation.
        return IsHtfConfirmationTargetValidForLtf(
            htfRecord,
            signal.TriggerTime,
            true);
    }

    private bool IsTradeEntrySignalValid(
        TradeEntrySignal signal,
        out FvgRecord ltfRecord,
        out FvgRecord htfRecord)
    {
        ltfRecord = null;
        htfRecord = null;

        if (signal == null ||
            string.IsNullOrWhiteSpace(signal.LtfFvgKey) ||
            string.IsNullOrWhiteSpace(signal.HtfFvgKey))
        {
            return false;
        }

        // Both associated FVG records must exist.
        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out ltfRecord) ||
            ltfRecord == null ||
            ltfRecord.Formation == null)
        {
            return false;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out htfRecord) ||
            htfRecord == null ||
            htfRecord.Formation == null)
        {
            return false;
        }

        // Both FVGs must still be active.
        if (!ltfRecord.IsActive ||
            ltfRecord.State != FvgLifecycleState.Active ||
            !htfRecord.IsActive ||
            htfRecord.State != FvgLifecycleState.Active)
        {
            return false;
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        if (!IsConfirmedClosedFvg(ltf) ||
            !IsConfirmedClosedFvg(htf))
        {
            return false;
        }

        // Both FVGs must belong to the same symbol.
        if (!string.Equals(
                ltf.SymbolName,
                htf.SymbolName,
                StringComparison.Ordinal))
        {
            return false;
        }

        // Only the intended timeframe combinations are valid.
        bool correctTimeframePair =
            (ltf.TimeFrame == TimeFrame.Daily &&
             htf.TimeFrame == TimeFrame.Monthly) ||
            (ltf.TimeFrame == TimeFrame.Hour4 &&
             htf.TimeFrame == TimeFrame.Weekly) ||
            (ltf.TimeFrame == TimeFrame.Hour4 &&
             htf.TimeFrame == TimeFrame.Daily);

        if (!correctTimeframePair)
            return false;

        // Both FVGs must have the same direction.
        if (ltf.Direction != htf.Direction)
            return false;

        // Current HTF and LTF biases must align
        // and agree with the intended FVG direction.
        if (!TryGetMarketStructureAlignment(
                htf.SymbolName,
                htf.TimeFrame,
                ltf.TimeFrame,
                out bool currentBiasesAligned,
                out string currentBiasTrend))
        {
            return false;
        }

        string intendedBias =
            ltf.Direction == FvgDirection.Bullish
                ? "Bullish"
                : "Bearish";

        if (!currentBiasesAligned ||
            currentBiasTrend != intendedBias)
        {
            return false;
        }

        // The LTF FVG must follow whichever HTF confirmation
        // source is being used: authentic or recovered.
        if (!IsHtfConfirmationTargetValidForLtf(
                htfRecord,
                ltf.ThirdCandleCloseTime,
                false))
        {
            return false;
        }

        // The saved trigger must match the true confirmation time
        // (either LTF FVG C3 close, or the later CHoCH close).
        DateTime savedTriggerUtc =
            signal.TriggerTime.ToUniversalTime();

        DateTime expectedTriggerUtc =
            GetTradeEntryTriggerTime(ltf).ToUniversalTime();

        if (savedTriggerUtc != expectedTriggerUtc)
            return false;

        if(ltf.ThirdCandleCloseTime.ToUniversalTime() <= htf.ThirdCandleCloseTime.ToUniversalTime())
        {
            return false;
        }

        // The LTF FVG must satisfy your existing HTF alignment rule.
        if (!IsLtfFvgPositionAlignedWithHtf(ltf, htf))
            return false;
        
        if (!IsLtfMarketStructureEligible(ltf))
            return false;


        return true;
    } 

    private bool IsTradeEntrySignalCurrentlyActionable(
        TradeEntrySignal signal,
        out FvgRecord ltfRecord,
        out FvgRecord htfRecord)
    {
        ltfRecord = null;
        htfRecord = null;

        if (!IsTradeEntrySignalValid(
                signal,
                out ltfRecord,
                out htfRecord))
        {
            return false;
        }

        // A Trade Entry must no longer be displayed or sent
        // as an actionable alert once its associated HTF
        // Swing ERL TP Target has been swept by its LTF.
        bool hasAuthenticTarget =
            htfRecord.PriceAlertTriggered &&
            htfRecord.TradeEntryTpTargetFrozen &&
            htfRecord.TradeEntryTpTarget.HasValue;

        if (hasAuthenticTarget)
        {
            if (htfRecord.TradeEntryTpTargetSwept ||
                htfRecord.TradeEntryTpTargetSweptTime.HasValue)
            {
                return false;
            }
        }
        else
        {
            if (htfRecord.RecoveryTradeEntryTpTargetSwept ||
                htfRecord.RecoveryTradeEntryTpTargetSweptTime.HasValue)
            {
                return false;
            }
        }


        return true;
    }

    private bool IsAPlusTradeEntrySignalValid(
        APlusTradeEntrySignal signal,
        out TradeEntrySignal tradeEntrySignal,
        out FvgRecord ltfRecord,
        out FvgRecord htfRecord)
    {
        tradeEntrySignal = null;
        ltfRecord = null;
        htfRecord = null;

        if (signal == null ||
            string.IsNullOrWhiteSpace(signal.HtfFvgKey) ||
            string.IsNullOrWhiteSpace(signal.LtfFvgKey))
        {
            return false;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out ltfRecord) ||
            ltfRecord?.Formation == null)
        {
            return false;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out htfRecord) ||
            htfRecord?.Formation == null)
        {
            return false;
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        // A+ must be built on the exact latest actionable TE.
        tradeEntrySignal =
            FindLatestTradeEntrySignal(
                ltf.SymbolName,
                htf.TimeFrame,
                ltf.TimeFrame);

        if (tradeEntrySignal == null ||
            tradeEntrySignal.HtfFvgKey != signal.HtfFvgKey ||
            tradeEntrySignal.LtfFvgKey != signal.LtfFvgKey ||
            tradeEntrySignal.TriggerTime.ToUniversalTime() !=
                signal.TriggerTime.ToUniversalTime())
        {
            return false;
        }

        if (!IsTradeEntrySignalCurrentlyActionable(
                tradeEntrySignal,
                out ltfRecord,
                out htfRecord))
        {
            return false;
        }

        TimeFrame middleTimeFrame;

        if (htf.TimeFrame == TimeFrame.Monthly &&
            ltf.TimeFrame == TimeFrame.Daily)
        {
            middleTimeFrame = TimeFrame.Weekly;
        }
        else if (htf.TimeFrame == TimeFrame.Weekly &&
                 ltf.TimeFrame == TimeFrame.Hour4)
        {
            middleTimeFrame = TimeFrame.Daily;
        }
        else if (htf.TimeFrame == TimeFrame.Daily &&
                 ltf.TimeFrame == TimeFrame.Hour4)
        {
            middleTimeFrame = TimeFrame.Hour4;
        }
        else
        {
            return false;
        }

        string intendedBias =
            ltf.Direction == FvgDirection.Bullish
                ? "Bullish"
                : "Bearish";

        // HTF and MTF must agree.
        if (!TryGetMarketStructureAlignment(
                ltf.SymbolName,
                htf.TimeFrame,
                middleTimeFrame,
                out bool htfMtfAligned,
                out string htfMtfTrend) ||
            !htfMtfAligned ||
            htfMtfTrend != intendedBias)
        {
            return false;
        }

        // MTF and LTF must also agree.
        if (!TryGetMarketStructureAlignment(
                ltf.SymbolName,
                middleTimeFrame,
                ltf.TimeFrame,
                out bool mtfLtfAligned,
                out string mtfLtfTrend) ||
            !mtfLtfAligned ||
            mtfLtfTrend != intendedBias)
        {
            return false;
        }

        // The Trapped Orderflow calculation must refer to
        // the exact same latest active HTF FVG.
        FvgRecord latestHtf =
            FindLatestActiveFvg(
                ltf.SymbolName,
                htf.TimeFrame);

        if (latestHtf == null ||
            latestHtf.Key != htfRecord.Key)
        {
            return false;
        }

        if (!TryGetTrappedOrderflowResult(
                ltf.SymbolName,
                htf.TimeFrame,
                out bool hasOpposingOverlap,
                out string displayText) ||
            hasOpposingOverlap)
        {
            return false;
        }

        return true;
    }

    private TradeEntrySignal FindLatestTradeEntrySignal(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        if (!IsValidStrategyPair(htfTimeFrame, ltfTimeFrame))
            return null;

        // Select the exact latest active HTF FVG
        // currently represented in this dashboard category.
        FvgRecord selectedHtfRecord =
            FindLatestActiveFvg(
                symbolName,
                htfTimeFrame);

        if (selectedHtfRecord == null)
            return null;

        // TradeEntrySignal.Key is the individual HtfFvgKey.
        // Therefore this lookup cannot select an older HTF FVG's signal.
        if (!_tradeEntrySignals.TryGetValue(
                selectedHtfRecord.Key,
                out TradeEntrySignal signal))
        {
            return null;
        }

        if (!IsTradeEntrySignalCurrentlyActionable(
            signal,
            out FvgRecord ltfRecord,
            out FvgRecord htfRecord))
        {
            return null;
        }

        // Confirm that the signal still belongs to the exact
        // selected HTF FVG and the intended LTF category.
        if (htfRecord.Key != selectedHtfRecord.Key ||
            htfRecord.Formation.TimeFrame != htfTimeFrame ||
            ltfRecord.Formation.TimeFrame != ltfTimeFrame ||
            !string.Equals(
                ltfRecord.Formation.SymbolName,
                symbolName,
                StringComparison.Ordinal))
        {
            return null;
        }

        return signal;
    }

    private PossibleCandidateSignal FindLatestPossibleCandidateSignal(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        if (!IsValidStrategyPair(htfTimeFrame, ltfTimeFrame))
            return null;

        FvgRecord selectedHtfRecord =
            FindLatestActiveFvg(
                symbolName,
                htfTimeFrame);

        if (selectedHtfRecord == null ||
            !_possibleCandidateSignals.TryGetValue(
                selectedHtfRecord.Key,
                out PossibleCandidateSignal signal))
        {
            return null;
        }

        if (!IsPossibleCandidateSignalValid(
                signal,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return null;
        }

        if (htfRecord.Key != selectedHtfRecord.Key ||
            htfRecord.Formation.TimeFrame != htfTimeFrame ||
            ltfRecord.Formation.TimeFrame != ltfTimeFrame ||
            !string.Equals(
                ltfRecord.Formation.SymbolName,
                symbolName,
                StringComparison.Ordinal))
        {
            return null;
        }

        return signal;
    }

    private APlusTradeEntrySignal FindLatestAPlusTradeEntrySignal(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        if (!IsValidStrategyPair(htfTimeFrame, ltfTimeFrame))
            return null;

        FvgRecord selectedHtfRecord =
            FindLatestActiveFvg(
                symbolName,
                htfTimeFrame);

        if (selectedHtfRecord == null ||
            !_aPlusTradeEntrySignals.TryGetValue(
                selectedHtfRecord.Key,
                out APlusTradeEntrySignal signal))
        {
            return null;
        }

        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return null;
        }

        if (htfRecord.Key != selectedHtfRecord.Key ||
            htfRecord.Formation.TimeFrame != htfTimeFrame ||
            ltfRecord.Formation.TimeFrame != ltfTimeFrame ||
            !string.Equals(
                ltfRecord.Formation.SymbolName,
                symbolName,
                StringComparison.Ordinal))
        {
            return null;
        }

        return signal;
    }

    private void UpdateDashboardAPlusTradeEntryCell(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        
        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";


        if (!_dashboardAPlusTradeEntryButtons.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        APlusTradeEntrySignal signal =
            FindLatestAPlusTradeEntrySignal(
                symbolName,
                htfTimeFrame,
                ltfTimeFrame);

        if (signal == null ||
            !_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out FvgRecord htfRecord) ||
            htfRecord?.Formation == null)
        {
            button.Text = "—";
            button.ForegroundColor = Color.LightGray;
            button.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        button.Text = "💎";
        button.ForegroundColor = Color.White;

        button.BackgroundColor =
            htfRecord.Formation.Direction == FvgDirection.Bullish
                ? Color.FromArgb(255, 35, 125, 70)
                : Color.FromArgb(255, 150, 50, 55);
    }

    private void UpdateDashboardTradeEntryCell(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        
        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";


        if (!_dashboardTradeEntryButtons.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        TradeEntrySignal signal =
            FindLatestTradeEntrySignal(
                symbolName,
                htfTimeFrame,
                ltfTimeFrame);

        if (signal == null)
        {
            button.Text = "—";
            button.ForegroundColor = Color.LightGray;
            button.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out FvgRecord ltfRecord) ||
            ltfRecord?.Formation == null)
        {
            return;
        }

        FvgDirection direction =
            ltfRecord.Formation.Direction;

        button.Text =
            direction == FvgDirection.Bullish
                ? "🔔Entry"
                : "🔔Entry";

        button.ForegroundColor = Color.White;

        button.BackgroundColor =
            direction == FvgDirection.Bullish
                ? Color.FromArgb(255, 35, 125, 70)
                : Color.FromArgb(255, 150, 50, 55);

        button.Padding = new Thickness(0, 0, 0, 0);
        button.Margin = new Thickness(0, 0, 0, 0);
    }

    private void AddDashboardPossibleCandidateCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {

        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";


        Button button = new Button
        {
            Text = "—",
            Padding = new Thickness(2, 2, 2, 2),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),
            BorderThickness = 0,
            CornerRadius = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        button.Click += args =>
        {
            PossibleCandidateSignal signal =
                FindLatestPossibleCandidateSignal(
                    symbolName,
                    htfTimeFrame,
                    ltfTimeFrame);

            if (signal == null)
                return;

            ShowPossibleCandidateDetails(signal);
        };

        _dashboardPossibleCandidateButtons[key] = button;

        dashboardGrid.AddChild(
            CreateDashboardCellBorder(button),
            row,
            column);

        UpdateDashboardPossibleCandidateCell(
            symbolName,
            htfTimeFrame,
            ltfTimeFrame);
    }

    private void UpdateDashboardPossibleCandidateCell(
        string symbolName,
        TimeFrame htfTimeFrame,
        TimeFrame ltfTimeFrame)
    {
        
        string key = $"{symbolName}|{htfTimeFrame.Name}|{ltfTimeFrame.Name}";


        if (!_dashboardPossibleCandidateButtons.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        PossibleCandidateSignal signal =
            FindLatestPossibleCandidateSignal(
                symbolName,
                htfTimeFrame,
                ltfTimeFrame);

        if (signal == null)
        {
            button.Text = "—";
            button.ForegroundColor = Color.LightGray;
            button.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out FvgRecord htfRecord) ||
            htfRecord?.Formation == null)
        {
            button.Text = "—";
            button.ForegroundColor = Color.LightGray;
            button.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        button.Text = "👁️‍🗨️";
        button.ForegroundColor = Color.White;

        button.BackgroundColor =
            htfRecord.Formation.Direction == FvgDirection.Bullish
                ? Color.FromArgb(255, 35, 125, 70)
                : Color.FromArgb(255, 150, 50, 55);
    }

    private string FormatTradeEntryMarketStructureDetails(
        FvgFormation ltf)
    {
        if (ltf == null)
            return "Market Structure / CHoCH: Unavailable";

        if (!TryGetMarketStructureState(
                ltf.SymbolName,
                ltf.TimeFrame,
                out MarketStructureBias state))
        {
            return "Market Structure / CHoCH: Unavailable";
        }

        string bias = state.IsBullish ? "Bullish 🔼 🟩" : "Bearish 🔽 🟥";

        if (!state.LastChochTime.HasValue ||
            !state.LastChochWasBullish.HasValue)
        {
            return
                $"Market Structure Bias / Trend: {bias}\n" +
                "MSS / CHoCH: Unavailable";
        }

        string chochDirection =
            state.LastChochWasBullish.Value ? "Bullish 🔼 🟩" : "Bearish 🔽 🟥";

        string chochTime =
            FormatPakistanTime(
                state.LastChochTime.Value,
                "d MMMM yyyy, dddd, h:mm tt");

        return
            $"Market Structure Bias / Trend: {bias}\n" +
            $"MSS / CHoCH Direction: {chochDirection}\n" +
            $"Last MSS / CHoCH Time (PKT): {chochTime}";
    }

    private string FormatAPlusTradeEntrySignal(
        APlusTradeEntrySignal signal)
    {
        if (signal == null)
            return "No A+ Trade Entry details available.";

        if (!IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return
                "A+ HIGH-PROBABLE TRADE ENTRY NO LONGER VALID\n\n" +
                "The associated Trade Entry or A+ qualification " +
                "is no longer valid.";
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        string ltfDetails =
            FormatTradeEntryFvgDetails(
                ltf,
                ltfRecord,
                "Lower TF");

        string htfDetails =
            FormatTradeEntryFvgDetails(
                htf,
                htfRecord,
                "Higher TF");

        string marketStructureDetails =
            FormatTradeEntryMarketStructureDetails(ltf);

        bool hasOpposingOverlap;
        string trappedOrderflowStatus;
        string trappedOrderflowStatusDisplayText;

        bool hasValidPrimary =
            CalculateTrappedOrderflowResult(
                htf.SymbolName,
                htf.TimeFrame,
                out hasOpposingOverlap,
                out trappedOrderflowStatus);

        if(hasOpposingOverlap) {
            trappedOrderflowStatusDisplayText = $"⚠️ Trapped Orderflow Detected with {trappedOrderflowStatus?.Replace("⚠️", "")}ish FVG";
        }
        else {
            trappedOrderflowStatusDisplayText = $"{trappedOrderflowStatus} No Trapped Orderflow Detected";
        }

        return
            $"🔔💎 A+ HIGH-PROBABLE TRADE ENTRY CONFIRMED 💎🔔\n\n" +

            $"Symbol: {ltf.SymbolName}\n" +
            $"Direction: {ltf.Direction} {(ltf.Direction == FvgDirection.Bullish ? "🔼 🟩" : "🔽 🟥")}\n" +
            $"Trigger Time (PKT): " +
            $"{FormatPakistanTime(signal.TriggerTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"==========================================\n" +
            $"◆  LTF MARKET STRUCTURE / CHoCH:\n" +
            $"==========================================\n" +
            marketStructureDetails + "\n\n" +

            $"Trapped Orderflow Status: {trappedOrderflowStatusDisplayText}\n\n" +

            $"==========================================\n" +
            $"◆  LOWER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            ltfDetails +

            $"\n\n==========================================\n" +
            $"◆  ASSOCIATED HIGHER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            htfDetails;
    }

    private string FormatTradeEntrySignal(
        TradeEntrySignal signal)
    {
        if (signal == null)
            return "No Trade Entry details available.";

        if (!IsTradeEntrySignalValid(
            signal,
            out FvgRecord validLtfRecord,
            out FvgRecord validHtfRecord))
        {
            return
                "TRADE ENTRY NO LONGER VALID\n\n" +
                "One or both associated FVGs are missing, " +
                "inactive, mitigated, or incorrectly associated.";
        }

        if (!_fvgRegistry.TryGetValue(
                signal.LtfFvgKey,
                out FvgRecord ltfRecord) ||
            ltfRecord?.Formation == null)
        {
            return "Associated LTF FVG could not be found.";
        }

        if (!_fvgRegistry.TryGetValue(
                signal.HtfFvgKey,
                out FvgRecord htfRecord) ||
            htfRecord?.Formation == null)
        {
            return "Associated HTF FVG could not be found.";
        }

        FvgFormation ltf =
            ltfRecord.Formation;

        FvgFormation htf =
            htfRecord.Formation;

        string ltfDetails =
            FormatTradeEntryFvgDetails(
                ltf,
                ltfRecord,
                "Lower TF");

        string htfDetails =
            FormatTradeEntryFvgDetails(
                htf,
                htfRecord,
                "Higher TF");

        string marketStructureDetails =
            FormatTradeEntryMarketStructureDetails(ltf);

        bool hasOpposingOverlap;
        string trappedOrderflowStatus;
        string trappedOrderflowStatusDisplayText;

        bool hasValidPrimary =
            CalculateTrappedOrderflowResult(
                htf.SymbolName,
                htf.TimeFrame,
                out hasOpposingOverlap,
                out trappedOrderflowStatus);

        if(hasOpposingOverlap) {
            trappedOrderflowStatusDisplayText = $"⚠️ Trapped Orderflow Detected with {trappedOrderflowStatus?.Replace("⚠️", "")}ish FVG";
        }
        else {
            trappedOrderflowStatusDisplayText = $"{trappedOrderflowStatus} No Trapped Orderflow Detected";
        }

        return
            $"🔔 TRADE ENTRY CONFIRMED 🔔\n\n" +

            $"Symbol: {ltf.SymbolName}\n" +
            $"Direction: {ltf.Direction} {(ltf.Direction == FvgDirection.Bullish ? "🔼 🟩" : "🔽 🟥")}\n" +
            $"Trigger Time (PKT): " +
            $"{FormatPakistanTime(signal.TriggerTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"==========================================\n" +
            $"◆  LTF MARKET STRUCTURE / CHoCH:\n" +
            $"==========================================\n" +
            marketStructureDetails + "\n\n" +

            $"Trapped Orderflow Status: {trappedOrderflowStatusDisplayText}\n\n" +

            $"==========================================\n" +
            $"◆  LOWER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            ltfDetails +

            $"\n\n==========================================\n" +
            $"◆  ASSOCIATED HIGHER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            htfDetails;
    }

    private bool TryGetDisplayErlTarget(
        FvgRecord record,
        out double target,
        out bool isFrozen,
        out bool isSwept,
        out DateTime? sweptTime,
        out string source)
    {
        target = 0;
        isFrozen = false;
        isSwept = false;
        sweptTime = null;
        source = "Not available";

        if (record == null)
            return false;

        // Authentic frozen target has priority.
        if (record.PriceAlertTriggered &&
            record.TradeEntryTpTargetFrozen &&
            record.TradeEntryTpTarget.HasValue)
        {
            target = record.TradeEntryTpTarget.Value;
            isFrozen = true;
            isSwept =
                record.TradeEntryTpTargetSwept ||
                record.TradeEntryTpTargetSweptTime.HasValue;
            sweptTime = record.TradeEntryTpTargetSweptTime;
            source = "Authentic";
            return true;
        }

        // Otherwise use the independent recovered target.
        if (record.RecoveryConfirmationTime.HasValue &&
            record.RecoveryTradeEntryTpTargetFrozen &&
            record.RecoveryTradeEntryTpTarget.HasValue)
        {
            target = record.RecoveryTradeEntryTpTarget.Value;
            isFrozen = true;
            isSwept =
                record.RecoveryTradeEntryTpTargetSwept ||
                record.RecoveryTradeEntryTpTargetSweptTime.HasValue;
            sweptTime = record.RecoveryTradeEntryTpTargetSweptTime;
            source = "Recovered";
            return true;
        }

        // Preserve the existing live, unfrozen target display.
        if (record.TradeEntryTpTarget.HasValue)
        {
            target = record.TradeEntryTpTarget.Value;
            isFrozen = record.TradeEntryTpTargetFrozen;
            isSwept =
                record.TradeEntryTpTargetSwept ||
                record.TradeEntryTpTargetSweptTime.HasValue;
            sweptTime = record.TradeEntryTpTargetSweptTime;
            source = "Authentic";
            return true;
        }

        return false;
    }

    private string FormatTradeEntryErlTargetDetails(
        FvgFormation fvg,
        FvgRecord record)
    {
        if (fvg == null || record == null)
            return "Not available";

        if (fvg.TimeFrame != TimeFrame.Monthly &&
            fvg.TimeFrame != TimeFrame.Weekly &&
            fvg.TimeFrame != TimeFrame.Daily)
        {
            return "Not applicable for this timeframe";
        }

        if (!TryGetDisplayErlTarget(
                record,
                out double target,
                out bool isFrozen,
                out bool isSwept,
                out DateTime? sweptTime,
                out string source))
        {
            return "Not available";
        }

        Symbol symbol = Symbols.GetSymbol(fvg.SymbolName);

        string targetPrice =
            symbol != null
                ? target.ToString(
                    $"F{symbol.Digits}",
                    System.Globalization.CultureInfo.InvariantCulture)
                : target.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);

        string targetStatus;

        if (isSwept)
        {
            targetStatus = "SWEPT";

            if (sweptTime.HasValue)
            {
                targetStatus +=
                    " at " +
                    FormatPakistanTime(
                        sweptTime.Value,
                        "d MMMM yyyy, dddd, h:mm tt");
            }
        }
        else
        {
            targetStatus = isFrozen
                ? "Frozen - Not Swept"
                : "Updating - Not Frozen";
        }

        return $"{targetPrice} ({source} | {targetStatus})";
    }

    private string FormatTrappedOrderflowBodyExtremeDetails(
        FvgFormation fvg,
        FvgRecord record)
    {
        if (fvg == null || record == null)
            return "Not available";

        double? bodyExtreme =
            CalculateTrappedOrderflowBodyExtreme(
                fvg,
                record.TradeEntryTpTargetFrozen
                    ? record.PriceAlertTriggeredTime
                    : null);

        if (!bodyExtreme.HasValue)
            return "Not available";

        Symbol symbol = Symbols.GetSymbol(fvg.SymbolName);

        string price =
            symbol != null
                ? bodyExtreme.Value.ToString(
                    $"F{symbol.Digits}",
                    System.Globalization.CultureInfo.InvariantCulture)
                : bodyExtreme.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);

        string label =
            fvg.Direction == FvgDirection.Bullish
                ? "HTF Swing Highest Candle-Body Extreme"
                : "HTF Swing Lowest Candle-Body Extreme";

        string status =
            record.TradeEntryTpTargetFrozen &&
            record.PriceAlertTriggeredTime.HasValue
                ? "Frozen"
                : "Updating";

        return $"{label}: {price} ({status})";
    }
        
    private string FormatTradeEntryFvgDetails(
        FvgFormation fvg,
        FvgRecord record,
        String tfType)
    {
        if (fvg == null)
            return "FVG information unavailable.";

        string priceAlertTime =
            record?.PriceAlertTriggeredTime.HasValue == true
                ? FormatPakistanTime(
                    record.PriceAlertTriggeredTime.Value,
                    "d MMMM yyyy, dddd, h:mm tt")
                : "Not available";

        DateTime? thirdCandleOpenTime = null;
        DateTime? thirdCandleCloseTime = null;

        if (tfType == "Lower TF")
        {
            thirdCandleOpenTime = fvg.ThirdCandleOpenTime;
            thirdCandleCloseTime = fvg.ThirdCandleCloseTime;
        }
        else if (tfType == "Higher TF")
        {
            thirdCandleOpenTime = fvg.ThirdCandleOpenTime;
            thirdCandleCloseTime = fvg.ThirdCandleCloseTime;
        }

        string thirdCandleOpenDisplay =
            thirdCandleOpenTime.HasValue
                ? FormatPakistanTime(
                    thirdCandleOpenTime.Value,
                    "d MMMM yyyy, dddd, h:mm tt")
                : "Not available";

        string thirdCandleCloseDisplay =
            thirdCandleCloseTime.HasValue
                ? FormatPakistanTime(
                    thirdCandleCloseTime.Value,
                    "d MMMM yyyy, dddd, h:mm tt")
                : "Not available";

        return
            $"Timeframe: {fvg.TimeFrame.Name}\n" +
            $"Direction: {fvg.Direction} {(fvg.Direction == FvgDirection.Bullish ? "🔼 🟩" : "🔽 🟥")}\n\n" +

            $"FVG Formation (C3 Open, PKT): " +
            $"{thirdCandleOpenDisplay}\n" +

            $"FVG Confirmation (C3 Close, PKT): " +
            $"{thirdCandleCloseDisplay}\n\n" +
 
            $"FVG Upper Boundary: {fvg.UpperPrice}\n" +
            $"FVG Midpoint (CE): {fvg.ConsequentEncroachment}\n" +
            $"FVG Lower Boundary: {fvg.LowerPrice}\n\n" +

            $"HTF Swing ERL TP Target (Candle-Wick Extreme): " +
            $"{FormatTradeEntryErlTargetDetails(fvg, record)}\n" +
            (tfType == "Higher TF"
                ? FormatTrappedOrderflowBodyExtremeDetails(fvg, record) + "\n\n"
                : "\n") +

            $"Price Alert Triggered: " +
            $"{record?.PriceAlertTriggered == true}\n" +

            $"Price Alert Trigger Time (PKT): " +
            $"{priceAlertTime}\n\n" +

            $"FVG Lifecycle: {record?.State}\n\n" +

            $"FVG ID:\n{fvg.Key}";
    }

    private void AddTradeEntryAlertToCollectiveWindow(
        TradeEntrySignal signal)
    {
        if (signal == null)
            return;

        // Never open or refresh the alert window for an invalid signal.
        if (!IsTradeEntrySignalCurrentlyActionable(
            signal,
            out FvgRecord validatedLtfRecord,
            out FvgRecord validatedHtfRecord))
        {
            Print(
                $"TRADE ENTRY WINDOW SUPPRESSED | " +
                $"HTFKey={signal.HtfFvgKey} | " +
                $"LTFKey={signal.LtfFvgKey}");

            return;
        }

        // Do not display historical signals discovered
        // during startup reconciliation.
        if (_startupReconciliationInProgress)
            return;

        if (_tradeEntryAlertWindow == null)
        {
            _tradeEntryAlertText = new TextBlock
            {
                FontSize = 14,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(15),
                Padding = new Thickness(10)
            };

            ScrollViewer scrollViewer = new ScrollViewer
            {
                Content = _tradeEntryAlertText,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

            _tradeEntryAlertWindow = new Window
            {
                Title = "🔔 Collective Trade Entry Alerts",
                Child = scrollViewer,
                Width = 850,
                Height = 750,
                MinWidth = 550,
                MinHeight = 500,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Top = 20,
                Topmost = true
            };

            _tradeEntryAlertWindow.Closed += args =>
            {
                _tradeEntryAlertWindow = null;
                _tradeEntryAlertText = null;
            };

            _tradeEntryAlertWindow.Show();
        }

        RefreshTradeEntryAlertWindow();
    }

    private void RefreshTradeEntryAlertWindow()
    {
        if (_tradeEntryAlertText == null)
            return;

        List<TradeEntrySignal> validSignals =
            new List<TradeEntrySignal>();

        foreach (TradeEntrySignal signal in _tradeEntrySignals.Values)
        {
            if (IsTradeEntrySignalCurrentlyActionable(
                signal,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
            {
                validSignals.Add(signal);
            }
        }

        validSignals.Sort((a, b) =>
            b.TriggerTime.CompareTo(a.TriggerTime));

        _tradeEntryAlertText.Text =
            validSignals.Count == 0
                ? "NO ACTIVE TRADE ENTRY ALERTS"
                : "ACTIVE TRADE ENTRY ALERTS\n\n" +
                  string.Join(
                      "\n\n\n==========================================\n\n\n",
                      validSignals.ConvertAll(FormatTradeEntrySignal));
    }

    private void AddAPlusTradeEntryAlertToCollectiveWindow(
        APlusTradeEntrySignal signal)
    {
        if (signal == null ||
            !IsAPlusTradeEntrySignalValid(
                signal,
                out TradeEntrySignal tradeEntry,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return;
        }

        if (_startupReconciliationInProgress)
            return;

        if (_aPlusTradeEntryAlertWindow == null)
        {
            _aPlusTradeEntryAlertText = new TextBlock
            {
                FontSize = 14,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(15),
                Padding = new Thickness(10)
            };

            ScrollViewer scrollViewer = new ScrollViewer
            {
                Content = _aPlusTradeEntryAlertText,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

            _aPlusTradeEntryAlertWindow = new Window
            {
                Title = "🔔💎 A+ High-Probable Trade Entry Alerts",
                Child = scrollViewer,
                Width = 850,
                Height = 750,
                MinWidth = 550,
                MinHeight = 500,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Top = 20,
                Topmost = true
            };

            _aPlusTradeEntryAlertWindow.Closed += args =>
            {
                _aPlusTradeEntryAlertWindow = null;
                _aPlusTradeEntryAlertText = null;
            };

            _aPlusTradeEntryAlertWindow.Show();
        }

        RefreshAPlusTradeEntryAlertWindow();
    }

    private void RefreshAPlusTradeEntryAlertWindow()
    {
        if (_aPlusTradeEntryAlertText == null)
            return;

        List<APlusTradeEntrySignal> validSignals =
            new List<APlusTradeEntrySignal>();

        foreach (APlusTradeEntrySignal signal
                 in _aPlusTradeEntrySignals.Values)
        {
            if (IsAPlusTradeEntrySignalValid(
                    signal,
                    out TradeEntrySignal tradeEntry,
                    out FvgRecord ltfRecord,
                    out FvgRecord htfRecord))
            {
                validSignals.Add(signal);
            }
        }

        validSignals.Sort((a, b) =>
            b.TriggerTime.CompareTo(a.TriggerTime));

        _aPlusTradeEntryAlertText.Text =
            validSignals.Count == 0
                ? "NO ACTIVE A+ HIGH-PROBABLE TRADE ENTRY ALERTS"
                : "🔔💎 ACTIVE A+ HIGH-PROBABLE TRADE ENTRY ALERTS 💎🔔\n\n" +
                  string.Join(
                      "\n\n\n==========================================\n\n\n",
                      validSignals.ConvertAll(
                          FormatAPlusTradeEntrySignal));
    }

    private string FormatPossibleCandidateSignal(
        PossibleCandidateSignal signal)
    {
        if (signal == null)
            return "No Possible Candidate details available.";

        if (!IsPossibleCandidateSignalValid(
                signal,
                out FvgRecord ltfRecord,
                out FvgRecord htfRecord))
        {
            return
                "POSSIBLE CANDIDATE NO LONGER VALID\n\n" +
                "One or both associated FVGs are missing, " +
                "inactive, mitigated, or incorrectly associated.";
        }

        FvgFormation ltf = ltfRecord.Formation;
        FvgFormation htf = htfRecord.Formation;

        string ltfDetails =
            FormatTradeEntryFvgDetails(
                ltf,
                ltfRecord,
                "Lower TF");

        string htfDetails =
            FormatTradeEntryFvgDetails(
                htf,
                htfRecord,
                "Higher TF");

        bool hasOpposingOverlap;
        string trappedOrderflowStatus;
        string trappedOrderflowStatusDisplayText;

        bool hasValidPrimary =
            CalculateTrappedOrderflowResult(
                htf.SymbolName,
                htf.TimeFrame,
                out hasOpposingOverlap,
                out trappedOrderflowStatus);

        if(hasOpposingOverlap) {
            trappedOrderflowStatusDisplayText = $"⚠️ Trapped Orderflow Detected with {trappedOrderflowStatus?.Replace("⚠️", "")}ish FVG";
        }
        else {
            trappedOrderflowStatusDisplayText = $"{trappedOrderflowStatus} No Trapped Orderflow Detected";
        }

        return
            $"POSSIBLE CANDIDATE CONFIRMED\n\n" +

            $"Symbol: {ltf.SymbolName}\n" +
            $"Direction: {ltf.Direction} {(ltf.Direction == FvgDirection.Bullish ? "🔼" : "🔽")}\n" +
            $"Trigger Time (PKT): " +
            $"{FormatPakistanTime(signal.TriggerTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"Market Structure / CHoCH: Not Required for Possible Candidate\n\n" +

            $"Trapped Orderflow Status: {trappedOrderflowStatusDisplayText}\n\n" +

            $"==========================================\n" +
            $"◆  LOWER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            ltfDetails +

            $"\n\n==========================================\n" +
            $"◆  ASSOCIATED HIGHER TIMEFRAME FVG:\n" +
            $"==========================================\n\n" +

            htfDetails;
    }

    private void ShowTradeEntryDetails(
        TradeEntrySignal signal)
    {
        if (signal == null)
            return;

        if (_tradeEntryDetailWindow != null)
        {
            try
            {
                _tradeEntryDetailWindow.Close();
            }
            catch
            {
                // Ignore errors while replacing the window.
            }
        }

        _tradeEntryDetailText = new TextBlock
        {
            Text = FormatTradeEntrySignal(signal),
            FontSize = 15,
            ForegroundColor = Color.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(15),
            Padding = new Thickness(10)
        };

        ScrollViewer scrollViewer = new ScrollViewer
        {
            Content = _tradeEntryDetailText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BackgroundColor = Color.FromHex("#0F0F0F")
        };

        _tradeEntryDetailWindow = new Window
        {
            Title = "🔔 Trade Entry Details",
            Child = scrollViewer,            
            Width = 750,
            Height = 750,
            MinWidth = 550,
            MinHeight = 500,
            WindowStartupLocation =
                WindowStartupLocation.CenterScreen,
            Top = 20,
            Topmost = true
        };

        _tradeEntryDetailWindow.Closed += args =>
        {
            _tradeEntryDetailWindow = null;
            _tradeEntryDetailText = null;
        };

        _tradeEntryDetailWindow.Show();
    }

    private void ShowAPlusTradeEntryDetails(
        APlusTradeEntrySignal signal)
    {
        if (signal == null)
            return;

        if (_aPlusTradeEntryDetailWindow != null)
        {
            try
            {
                _aPlusTradeEntryDetailWindow.Close();
            }
            catch
            {
                // Ignore errors while replacing the window.
            }
        }

        _aPlusTradeEntryDetailText = new TextBlock
        {
            Text = FormatAPlusTradeEntrySignal(signal),
            FontSize = 15,
            ForegroundColor = Color.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(15),
            Padding = new Thickness(10)
        };

        ScrollViewer scrollViewer = new ScrollViewer
        {
            Content = _aPlusTradeEntryDetailText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BackgroundColor = Color.FromHex("#0F0F0F")
        };

        _aPlusTradeEntryDetailWindow = new Window
        {
            Title = "🔔💎 A+ High-Probable Trade Entry Details",
            Child = scrollViewer,
            Width = 750,
            Height = 750,
            MinWidth = 550,
            MinHeight = 500,
            WindowStartupLocation =
                WindowStartupLocation.CenterScreen,
            Top = 20,
            Topmost = true
        };

        _aPlusTradeEntryDetailWindow.Closed += args =>
        {
            _aPlusTradeEntryDetailWindow = null;
            _aPlusTradeEntryDetailText = null;
        };

        _aPlusTradeEntryDetailWindow.Show();
    }

    private void ShowPossibleCandidateDetails(
        PossibleCandidateSignal signal)
    {
        if (signal == null)
            return;

        if (_possibleCandidateDetailWindow != null)
        {
            try
            {
                _possibleCandidateDetailWindow.Close();
            }
            catch
            {
                // Ignore errors while replacing the window.
            }
        }

        _possibleCandidateDetailText = new TextBlock
        {
            Text = FormatPossibleCandidateSignal(signal),
            FontSize = 15,
            ForegroundColor = Color.White,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(15),
            Padding = new Thickness(10)
        };

        ScrollViewer scrollViewer = new ScrollViewer
        {
            Content = _possibleCandidateDetailText,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BackgroundColor = Color.FromHex("#0F0F0F")
        };

        _possibleCandidateDetailWindow = new Window
        {
            Title = "Possible Candidate Details",
            Child = scrollViewer,
            Width = 750,
            Height = 750,
            MinWidth = 550,
            MinHeight = 500,
            WindowStartupLocation =
                WindowStartupLocation.CenterScreen,
            Top = 20,
            Topmost = true
        };

        _possibleCandidateDetailWindow.Closed += args =>
        {
            _possibleCandidateDetailWindow = null;
            _possibleCandidateDetailText = null;
        };

        _possibleCandidateDetailWindow.Show();
    }

    private void AddDashboardNonClickableHeader(
        Grid dashboardGrid,
        int row,
        int column,
        string text)
    {
        TextBlock header = new TextBlock
        {
            Text = text,

            Padding =
                new Thickness(5, 0, 5, 0),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor =
                Color.White,

            BackgroundColor =
                Color.FromHex("#0F0F0F"),

            HorizontalAlignment =
                HorizontalAlignment.Center,

            VerticalAlignment =
                VerticalAlignment.Stretch,

            TextAlignment =
                TextAlignment.Center,

            IsHitTestVisible = false
        };

        dashboardGrid.AddChild(
            header,
            row,
            column);
    }

    private void AddDashboardSortHeaderButton(
        Grid dashboardGrid,
        int row,
        int column,
        string text,
        DashboardSortColumn sortColumn,
        int rowSpan = 1,
        int columnSpan = 1)
    {
        Button button = new Button
        {
            Text = text,

            Padding = new Thickness(0, 0, 0, 0),

            Margin = new Thickness(0, 0, 0, 0),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor = Color.White,
            BackgroundColor = Color.FromHex("#0F0F0F"),

            BorderThickness = 0,
            CornerRadius = 0,

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,

            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        button.Click += args =>
        {
            SortDashboardRows(sortColumn);
        };

        dashboardGrid.AddChild(
            button,
            row,
            column,
            rowSpan,
            columnSpan);
    }

    private void RebuildDashboardRows(List<string> symbols)
    {

        DateTime rebuildStartTime = DateTime.UtcNow;

        Print(
            $"DASHBOARD REBUILD START | Symbols={symbols.Count}");

            
        if (_fvgDashboard == null ||
            _dashboardGrid == null)
        {
            return;
        }

        _fvgDashboard.RemoveChild(
            _dashboardGrid);

        _dashboardFvgButtons.Clear();
        _dashboardFvgMainTexts.Clear();
        _dashboardFvgAgeTexts.Clear();
        _dashboardRowBorders.Clear();
        _dashboardSymbolButtons.Clear();
        _dashboardPriceAlertTexts.Clear();
        _dashboardTradeEntryButtons.Clear();
        _dashboardPossibleCandidateButtons.Clear();
        _dashboardAPlusTradeEntryButtons.Clear();

        _dashboardSpreadTexts.Clear();
        _dashboardBiasAlignmentTexts.Clear();

        _dashboardTrappedOrderflowTexts.Clear();

        Grid newDashboardGrid =
            new Grid(
                symbols.Count,
                1)
            {
                HorizontalAlignment =
                    HorizontalAlignment.Stretch,

                VerticalAlignment =
                    VerticalAlignment.Stretch,

                BackgroundColor =
                    Color.FromHex("#0F0F0F"),

                Margin =
                    new Thickness(3, 0, 3, 0),

                ShowGridLines = true
            };

        for (int row = 0;
             row < symbols.Count;
             row++)
        {
            string symbolName =
                symbols[row];

            Grid rowGrid = new Grid(1, 27)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

            ConfigureDashboardColumnWidths(rowGrid);

            // -------------------------------------------------
            // SYMBOL INFO
            // -------------------------------------------------

            AddDashboardSymbolButton(
                rowGrid,
                0,
                symbolName);

            AddDashboardSpreadCell(
                rowGrid,
                0,
                1,
                symbolName);


            // -------------------------------------------------
            // POSITION TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 2,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 3,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 4,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 5,
                symbolName,
                "M1-W1");

            // Trapped Orderflow Cell for M1-W1 will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 6,
                symbolName,
                TimeFrame.Monthly);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 7,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);     

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 8,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);       

            // After D1 Possible Candidate
            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 9,
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);


            // -------------------------------------------------
            // SWING TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 10,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 11,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 12,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 13,
                symbolName,
                "W1-D1");

            // Trapped Orderflow Cell for W1-D1 will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 14,
                symbolName,
                TimeFrame.Weekly);

            AddDashboardFvgButton(
                rowGrid, 0, 15,
                symbolName,
                TimeFrame.Hour4);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 16,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 17,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);

            // After 4H Possible Candidate
            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 18,
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);


            // -------------------------------------------------
            // SHORT-TERM SWING TRADING
            // -------------------------------------------------

            AddDashboardFvgButton(
                rowGrid, 0, 19,
                symbolName,
                TimeFrame.Daily);

            AddDashboardPriceAlertCell(
                rowGrid, 0, 20,
                symbolName,
                TimeFrame.Daily);

            AddDashboardTradeEntryTpCell(
                rowGrid, 0, 21,
                symbolName,
                TimeFrame.Daily);

            AddDashboardBiasAlignmentCell(
                rowGrid, 0, 22,
                symbolName,
                "D1-4H");

            // Trapped Orderflow Cell for D1-4H will be Replaced Here
            AddDashboardTrappedOrderflowCell(
                rowGrid, 0, 23,
                symbolName,
                TimeFrame.Daily);

            AddDashboardTradeEntryCell(
                rowGrid, 0, 24,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);

            AddDashboardPossibleCandidateCell(
                rowGrid, 0, 25,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);

            AddDashboardAPlusTradeEntryCell(
                rowGrid, 0, 26,
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);


            // -------------------------------------------------
            // YELLOW CATEGORY SEPARATORS
            // -------------------------------------------------

            AddDashboardVerticalSeparator(
                rowGrid, 0, 9, 1);

            AddDashboardVerticalSeparator(
                rowGrid, 0, 18, 1);


            Border rowBorder =
                new Border
                {
                    Child = rowGrid,

                    BorderColor =
                        Color.FromHex("#0F0F0F"),

                    BorderThickness = 0,

                    BackgroundColor =
                        Color.FromHex("#0F0F0F"),

                    HorizontalAlignment =
                        HorizontalAlignment.Stretch,

                    VerticalAlignment =
                        VerticalAlignment.Stretch
                };

            _dashboardRowBorders[symbolName] =
                rowBorder;

            newDashboardGrid.AddChild(
                rowBorder,
                row,
                0);
        }

        _dashboardGrid =
            newDashboardGrid;

        _fvgDashboard.AddChild(
            _dashboardGrid);

        UpdateFvgDashboard();

        // Immediately populate spread cells after rebuilding.
        UpdateDashboardSpreadValues();

        ProcessDashboardCellFlashes();

        Print(
        $"DASHBOARD REBUILD END | DurationSeconds=" +
        $"{(DateTime.UtcNow - rebuildStartTime).TotalSeconds:F2}");
    }

    private void AddDashboardTradeEntryTpCell(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame htfTimeFrame)
    {
        string key =
            $"{symbolName}|{htfTimeFrame.Name}";

        TextBlock textBlock =
            new TextBlock
            {
                Text = "—",
                Padding = new Thickness(2, 2, 2, 2),
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                ForegroundColor = Color.LightGray,
                BackgroundColor = Color.FromHex("#0F0F0F"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false
            };

        _dashboardTradeEntryTpTexts[key] =
            textBlock;

        Border border =
            CreateDashboardCellBorder(textBlock);

        dashboardGrid.AddChild(
            border,
            row,
            column);
    }
        
    private FvgRecord FindLatestActiveErlRecord(
        string symbolName,
        TimeFrame htfTimeFrame)
    {
        if (htfTimeFrame != TimeFrame.Monthly &&
            htfTimeFrame != TimeFrame.Weekly &&
            htfTimeFrame != TimeFrame.Daily)
        {
            return null;
        }

        string seriesKey =
            GetSeriesKey(symbolName, htfTimeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            return null;
        }

        FvgRecord latest = null;

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            if (latest == null ||
                record.Formation.ThirdCandleCloseTime >
                latest.Formation.ThirdCandleCloseTime)
            {
                latest = record;
            }
        }

        return latest;
    }

    private bool HasErlTargetBeenSwept(
        FvgRecord record,
        out DateTime sweptTime)
    {
        sweptTime = DateTime.MinValue;

        if (record == null ||
            !record.TradeEntryTpTargetSwept ||
            !record.TradeEntryTpTargetSweptTime.HasValue)
        {
            return false;
        }

        sweptTime =
            record.TradeEntryTpTargetSweptTime.Value;

        return true;
    }

    private void UpdateDashboardErlSweptCell(
        string symbolName,
        TimeFrame htfTimeFrame,
        TextBlock textBlock,
        FvgRecord activeRecord)
    {
        if (textBlock == null)
            return;

        if (TryGetDisplayErlTarget(
                activeRecord,
                out double target,
                out bool isFrozen,
                out bool isSwept,
                out DateTime? sweptTime,
                out string source) &&
            isSwept &&
            sweptTime.HasValue) 
            // && Server.Time - sweptTime.Value < DashboardErlSweptDuration)
        {
            textBlock.Text = "Swept";
            textBlock.ForegroundColor = Color.White;
            textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
            textBlock.Padding = new Thickness(0, 0, 0, 0);
            textBlock.Margin = new Thickness(0, 0, 0, 0);
            return;
        }

        textBlock.Text = "—";
        textBlock.ForegroundColor = Color.LightGray;
        textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
    }

    private void UpdateDashboardTradeEntryTpCell(
        string symbolName,
        TimeFrame htfTimeFrame)
    {
        System.Diagnostics.Stopwatch totalWatch =
            System.Diagnostics.Stopwatch.StartNew();

        string key =
            $"{symbolName}|{htfTimeFrame.Name}";

        if (!_dashboardTradeEntryTpTexts.TryGetValue(
                key,
                out TextBlock textBlock))
        {
            return;
        }

        System.Diagnostics.Stopwatch lookupWatch =
            System.Diagnostics.Stopwatch.StartNew();

        FvgRecord activeRecord =
            FindLatestActiveFvg(symbolName, htfTimeFrame);

        lookupWatch.Stop();

        if (activeRecord == null)
        {
            textBlock.Text = "—";
            textBlock.ForegroundColor = Color.LightGray;
            textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        if (!activeRecord.TradeEntryTpTarget.HasValue &&
            !activeRecord.PriceAlertTriggered &&
            !activeRecord.TradeEntryTpTargetFrozen)
        {
            double? recalculatedTarget =
                CalculateTradeEntryTpTarget(activeRecord.Formation);

            if (recalculatedTarget.HasValue)
            {
                activeRecord.TradeEntryTpTarget = recalculatedTarget.Value;
                InvalidateTrappedOrderflowCache();
                SaveFvgRegistry();
            }
        }

        System.Diagnostics.Stopwatch sweptWatch =
            System.Diagnostics.Stopwatch.StartNew();

        UpdateDashboardErlSweptCell(
            symbolName,
            htfTimeFrame,
            textBlock,
            activeRecord);

        sweptWatch.Stop();

        System.Diagnostics.Stopwatch targetWatch =
            System.Diagnostics.Stopwatch.StartNew();

        bool hasTarget = TryGetDisplayErlTarget(
            activeRecord,
            out double target,
            out bool isFrozen,
            out bool isSwept,
            out DateTime? sweptTime,
            out string source);

        targetWatch.Stop();

        if (!hasTarget)
        {
            textBlock.Text = "—";
            textBlock.ForegroundColor = Color.LightGray;
            textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
            return;
        }

        if (isSwept)
        {
            if (sweptTime.HasValue)
            // && Server.Time - sweptTime.Value < DashboardErlSweptDuration)
            {
                textBlock.Text = "Swept";
                textBlock.ForegroundColor = Color.White;
                textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
            }
            else
            {
                textBlock.Text = "—";
                textBlock.ForegroundColor = Color.LightGray;
                textBlock.BackgroundColor = Color.FromHex("#0F0F0F");
            }

            return;
        }

        textBlock.Text = target.ToString(
            "G",
            System.Globalization.CultureInfo.InvariantCulture);

        textBlock.ForegroundColor = Color.White;

        textBlock.BackgroundColor =
            activeRecord.Formation.Direction ==
                FvgDirection.Bullish
                    ? Color.FromArgb(255, 35, 125, 70)
                    : Color.FromArgb(255, 150, 50, 55);

        textBlock.Padding = new Thickness(0, 0, 0, 0);
        textBlock.Margin = new Thickness(0, 0, 0, 0);

        totalWatch.Stop();

        if (totalWatch.ElapsedMilliseconds >= 100)
        {
            Print(
                $"SLOW TP DASHBOARD CELL | " +
                $"Symbol={symbolName} | " +
                $"Timeframe={htfTimeFrame.Name} | " +
                $"FindFVG={lookupWatch.ElapsedMilliseconds}ms | " +
                $"SweptCheck={sweptWatch.ElapsedMilliseconds}ms | " +
                $"Target={targetWatch.ElapsedMilliseconds}ms | " +
                $"Total={totalWatch.ElapsedMilliseconds}ms");
        }
    }

    private void AddDashboardText(
        Grid dashboardGrid,
        int row,
        int column,
        string text,
        string key)
    {
        bool isHeader = key.StartsWith("HEADER|");
        bool isSymbol = key.EndsWith("|Symbol");

        TextBlock textBlock = new TextBlock
        {
            Text = text,
            Margin = isHeader
                ? 0
                : isSymbol
                    ? 0
                    : 0,

            Padding = new Thickness(5, 0, 5, 0),

            FontSize = isHeader
                ? 11
                : isSymbol
                    ? 11
                    : 11,

            FontWeight = FontWeight.Bold,

            ForegroundColor = isHeader
                ? Color.White
                : Color.White,

            BackgroundColor = isHeader
                ? Color.FromHex("#0F0F0F")
                : isSymbol
                    ? Color.FromHex("#0F0F0F")
                    : Color.FromHex("#0F0F0F"),

            HorizontalAlignment = isHeader
                ? HorizontalAlignment.Center
                : isSymbol
                    ? HorizontalAlignment.Left
                    : HorizontalAlignment.Stretch,

            VerticalAlignment = VerticalAlignment.Stretch
        };

        _dashboardCells[key] = textBlock;

        dashboardGrid.AddChild(
            textBlock,
            row,
            column);
    }

    private void AddDashboardSymbolButton(
        Grid dashboardGrid,
        int row,
        string symbolName)
    {
        Button button = new Button
        {
            Text = symbolName,

            Padding = new Thickness(3, 0, 2, 0),

            FontSize = 11,
            FontWeight = FontWeight.Bold,

            ForegroundColor = Color.White,
            BackgroundColor = Color.FromHex("#0F0F0F"),

            BorderThickness = 0,
            CornerRadius = 0,

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,

            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        _dashboardSymbolButtons[symbolName] = button;

        button.Click += args =>
        {
            SelectDashboardRow(symbolName);
        };

        dashboardGrid.AddChild(
            button,
            row,
            0);
    }

    private Border CreateDashboardCellBorder(
        ControlBase child)
    {
        return new Border
        {
            Child = child,

            BorderColor = Color.FromHex("#0F0F0F"),
            BorderThickness = 0,

            BackgroundColor = Color.FromHex("#0F0F0F"),

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
    }

    private void SelectDashboardRow(
        string symbolName)
    {
        ClearSelectedDashboardRow();

        if (!_dashboardRowBorders.TryGetValue(
                symbolName,
                out Border rowBorder))
        {
            return;
        }

        rowBorder.BorderColor = Color.FromHex("#FFFFFF01");
        rowBorder.BorderThickness = 2;

        if (_dashboardSymbolButtons.TryGetValue(
                symbolName,
                out Button symbolButton))
        {
            symbolButton.ForegroundColor = Color.FromHex("#FFFFFF01");
        }

        _selectedDashboardSymbol = symbolName;
    }

    private void ClearSelectedDashboardRow()
    {
        if (string.IsNullOrWhiteSpace(
                _selectedDashboardSymbol))
        {
            return;
        }

        if (_dashboardRowBorders.TryGetValue(
                _selectedDashboardSymbol,
                out Border rowBorder))
        {
            rowBorder.BorderThickness = 0;
            rowBorder.BorderColor = Color.FromHex("#0F0F0F");
        }

        if (_dashboardSymbolButtons.TryGetValue(
                _selectedDashboardSymbol,
                out Button symbolButton))
        {
            symbolButton.ForegroundColor = Color.White;
        }

        _selectedDashboardSymbol = null;
    }

    private void AddDashboardFvgButton(
        Grid dashboardGrid,
        int row,
        int column,
        string symbolName,
        TimeFrame timeFrame)
    {
        string key =
            $"{symbolName}|{timeFrame.Name}";

        Button button = new Button
        {
            // Padding = new Thickness(5, 0, 5, 0),
            Padding = new Thickness(2, 2, 2, 2),

            ForegroundColor = Color.LightGray,
            BackgroundColor = Color.FromHex("#0F0F0F"),

            BorderThickness = 0,
            CornerRadius = 0,

            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            // VerticalAlignment = VerticalAlignment.Center,

            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
            // VerticalContentAlignment = VerticalAlignment.Center
        };

        // -------------------------------------------------
        // Custom cell content
        //
        // Main text stays centered.
        // Age text sits at the extreme bottom-right.
        // -------------------------------------------------

        Grid cellContent =
            new Grid(1, 2)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromArgb(0, 0, 0, 0)
            };

        cellContent.Columns[0].SetWidthInStars(0.80);  
        cellContent.Columns[1].SetWidthInStars(1.40);

        TextBlock mainText =
            new TextBlock
            {
                Text = "—",

                FontSize = 11,
                FontWeight = FontWeight.Bold,

                ForegroundColor = Color.LightGray,

                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,

                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,

                TextAlignment = TextAlignment.Left,

                Padding = new Thickness(0, 0, 2, 0),

                IsHitTestVisible = false
            };

        TextBlock ageText =
            new TextBlock
            {
                Text = "",

                FontSize = 9,
                FontWeight = FontWeight.Normal,

                ForegroundColor = Color.White,

                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,

                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,

                TextAlignment = TextAlignment.Left,

                Padding = new Thickness(2, 0, 0, 0),

                IsHitTestVisible = false
            };

        // Both controls occupy the same Grid cell.
        // This lets the main FVG text remain centered while
        // the age/subtext is independently right-aligned.
        cellContent.AddChild(
            mainText,
            0,
            0);

        cellContent.AddChild(
            ageText,
            0,
            1);

        button.Content = cellContent;

        button.Click += args =>
        {
            ClearSelectedDashboardRow();

            ShowFvgInformation(
                symbolName,
                timeFrame);
        };

        _dashboardFvgButtons[key] = button;

        _dashboardFvgMainTexts[key] = mainText;
        _dashboardFvgAgeTexts[key] = ageText;

        Border border =
            CreateDashboardCellBorder(button);

        dashboardGrid.AddChild(
            border,
            row,
            column);
    }

    private void ShowFvgInformation(
        string symbolName,
        TimeFrame timeFrame)
    {
        FvgRecord activeFvg =
            FindLatestActiveFvg(
                symbolName,
                timeFrame);

        string timeframeLabel =
            GetTimeframeLabel(timeFrame);

        if (activeFvg == null)
        {
            ShowFvgNoInformationWindow(
                symbolName,
                timeframeLabel);

            return;
        }

        FvgFormation fvg =
            activeFvg.Formation;

        string fvgDirectionText = "—";

        if (fvg.Direction == FvgDirection.Bullish)
        {
            fvgDirectionText = "Bullish  🔼";
        }
        else if (fvg.Direction == FvgDirection.Bearish)
        {
            fvgDirectionText = "Bearish  🔽";
        }


        string message =
            $"Asset: {fvg.SymbolName}\n" +
            $"Timeframe: {timeframeLabel}\n" +
            $"Direction: {fvgDirectionText}\n\n" +

            $"◆  PRICE-ACTION SWING EXTREME DETAILS:\n" +
            $"HTF Swing ERL TP Target (Candle-Wick Extreme): " +
            $"{FormatTradeEntryErlTargetDetails(fvg, activeFvg)}\n" +
            FormatTrappedOrderflowBodyExtremeDetails(fvg, activeFvg) + "\n\n" +

            $"◆  FVG PRICE ZONE:\n" +
            $"FVG Upper Price: {fvg.UpperPrice}\n" +
            $"FVG Midpoint (CE) Price: {fvg.ConsequentEncroachment:F5}\n" +
            $"FVG Lower Price: {fvg.LowerPrice}\n\n" +

            $"◆  CANDLE 1:\n" +
            $"Open: {FormatPakistanTime(fvg.FirstCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.FirstCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"High: {fvg.FirstCandleHigh}\n" +
            $"Low: {fvg.FirstCandleLow}\n\n" +

            $"◆  CANDLE 2:\n" +
            $"Open: {FormatPakistanTime(fvg.MiddleCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.MiddleCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n\n" +

            $"◆  CANDLE 3:\n" +
            $"Open: {FormatPakistanTime(fvg.ThirdCandleOpenTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Close: {FormatPakistanTime(fvg.ThirdCandleCloseTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"High: {fvg.ThirdCandleHigh}\n" +
            $"Low: {fvg.ThirdCandleLow}\n\n" +

            $"Detected on: {FormatPakistanTime(activeFvg.DetectedTime, "d MMMM yyyy, dddd, h:mm tt")}\n" +
            $"Status: ACTIVE";

        // -------------------------------------------------
        // Close an already-open FVG information window.
        // -------------------------------------------------

        if (_fvgInformationWindow != null)
        {
            try
            {
                _fvgInformationWindow.Close();
            }
            catch
            {
                // Ignore close errors from an already-closed window.
            }

            _fvgInformationWindow = null;
        }

        // -------------------------------------------------
        // Create non-modal cTrader window.
        // -------------------------------------------------

        TextBox informationText =
            new TextBox
            {
                Text = message,

                FontSize = 16,
                FontWeight = FontWeight.Normal,

                ForegroundColor = Color.White,
                BackgroundColor = Color.FromHex("#0F0F0F"),

                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,

                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Left,

                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,

                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,

                SelectionColor = Color.White,
                SelectionOpacity = 0.35,

                BorderThickness = 0,

                Margin = new Thickness(10),
                Padding = new Thickness(30, 15, 30, 15)
            };

        Button closeButton =
            new Button
            {
                Text = "OK",
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(50, 10, 50, 10),
                Margin = new Thickness(0, 20, 0, 0)
            };

        StackPanel content =
            new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

        content.AddChild(informationText);
        content.AddChild(closeButton);

        _fvgInformationWindow =
            new Window
            {
                Title =
                    $"{symbolName} | {timeframeLabel} | Active FVG",

                Child = content,

                Width = 1200,
                Height = 780,
                MinWidth = 550,
                MinHeight = 500,

                WindowStartupLocation =
                    WindowStartupLocation.CenterScreen,
                Top = 20,

                Topmost = true
            };

        closeButton.Click += args =>
        {
            if (_fvgInformationWindow != null)
            {
                _fvgInformationWindow.Close();
                _fvgInformationWindow = null;
            }
        };

        _fvgInformationWindow.Closed += args =>
        {
            _fvgInformationWindow = null;
        };

        _fvgInformationWindow.Show();
    }

    private void ShowFvgNoInformationWindow(
        string symbolName,
        string timeframeLabel)
    {
        TextBlock informationText =
            new TextBlock
            {
                Text =
                    $"No active {timeframeLabel} FVG currently exists for {symbolName}.",

                FontSize = 16,
                FontWeight = FontWeight.Normal,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10),
                Padding = new Thickness(50, 30, 50, 30)
            };

        Button closeButton =
            new Button
            {
                Text = "OK",
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(50, 10, 50, 10),
                Margin = new Thickness(10)
            };

        StackPanel content =
            new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

        content.AddChild(informationText);
        content.AddChild(closeButton);

        _fvgInformationWindow =
            new Window
            {
                Title =
                    $"{symbolName} | {timeframeLabel} FVG",

                Child = content,

                Width = 500,
                Height = 250,

                WindowStartupLocation =
                    WindowStartupLocation.CenterScreen,
                Top = 20,

                Topmost = true
            };

        closeButton.Click += args =>
        {
            if (_fvgInformationWindow != null)
            {
                _fvgInformationWindow.Close();
                _fvgInformationWindow = null;
            }
        };

        _fvgInformationWindow.Closed += args =>
        {
            _fvgInformationWindow = null;
        };

        _fvgInformationWindow.Show();
    }

    private void AddFvgAlertToCollectiveWindow(FvgFormation fvg)
    {
        if (fvg == null)
            return;

        string fvgDirectionText = "—";

        if (fvg.Direction == FvgDirection.Bullish)
        {
            fvgDirectionText = "Bullish  🔼";
        }
        else if (fvg.Direction == FvgDirection.Bearish)
        {
            fvgDirectionText = "Bearish  🔽";
        }
        

        string alertLine =
            $"🔔 {GetTimeframeLabel(fvg.TimeFrame)} FVG Alert   |   " +
            $"{fvgDirectionText}   |   " +
            $"{fvg.SymbolName}   |   " +
            $"{FormatPakistanTime(fvg.ThirdCandleCloseTime, "d MMM yyyy, ddd, h:mm tt")}";

        if (fvg.TimeFrame == TimeFrame.Monthly)
        {
            _pendingMonthlyFvgAlerts.Add(alertLine);
        }
        else if (fvg.TimeFrame == TimeFrame.Weekly)
        {
            _pendingWeeklyFvgAlerts.Add(alertLine);
        }
        else if (fvg.TimeFrame == TimeFrame.Daily)
        {
            _pendingDailyFvgAlerts.Add(alertLine);
        }
        else if (fvg.TimeFrame == TimeFrame.Hour4)
        {
            _pendingFourHourFvgAlerts.Add(alertLine);
        }
        else
        {
            return;
        }

        UpdateFvgAlertWindow();
    }

    private void UpdateFvgAlertWindow()
    {
        if (_fvgAlertWindow == null)
        {
            CreateFvgAlertWindow();
            return;
        }

        RefreshFvgAlertWindowContent();
    }

    private void CreateFvgAlertWindow()
    {
        TextBlock title =
            new TextBlock
            {
                Text = "NEW FVG ALERTS",
                FontSize = 17,
                FontWeight = FontWeight.Bold,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0),
                Padding = new Thickness(30, 30, 30, 30),
            };

        _monthlyFvgAlertsText =
            new TextBlock
            {
                FontSize = 15,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0),
                Padding = new Thickness(30, 5, 30, 5),
            };

        _weeklyFvgAlertsText =
            new TextBlock
            {
                FontSize = 15,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0),
                Padding = new Thickness(30, 5, 30, 5),
            };

        _dailyFvgAlertsText =
            new TextBlock
            {
                FontSize = 15,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0),
                Padding = new Thickness(30, 5, 30, 5),
            };

        _fourHourFvgAlertsText =
            new TextBlock
            {
                FontSize = 15,
                ForegroundColor = Color.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0),
                Padding = new Thickness(30, 5, 30, 5),
            };
  

        _fvgAlertContent =
            new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

        _fvgAlertContent.AddChild(title);

        _fvgAlertContent.AddChild(_monthlyFvgAlertsText);
        _fvgAlertContent.AddChild(_weeklyFvgAlertsText);
        _fvgAlertContent.AddChild(_dailyFvgAlertsText);
        _fvgAlertContent.AddChild(_fourHourFvgAlertsText);

        ScrollViewer scrollViewer =
            new ScrollViewer
            {
                Content = _fvgAlertContent,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

        Button okButton =
            new Button
            {
                Text = "OK",
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(60, 10, 60, 10),
                Margin = new Thickness(0, 25, 0, 30)
            };

        okButton.Click += args =>
        {
            if (_fvgAlertWindow != null)
            {
                _fvgAlertWindow.Close();
                _fvgAlertWindow = null;
            }

            ClearPendingFvgAlerts();
        };

        Grid content = new Grid(2, 1)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                BackgroundColor = Color.FromHex("#0F0F0F")
            };

        // Row 0 = the scrollable alert area.
        // It receives all remaining window height.
        content.Rows[0].SetHeightInStars(1.0);

        // Row 1 = the fixed OK button area.
        // Its height is determined automatically by the button.
        content.Rows[1].SetHeightToAuto();

        content.AddChild(scrollViewer, 0, 0);
        content.AddChild(okButton, 1, 0);

        _fvgAlertWindow =
            new Window
            {
                Title = "New FVG Alerts",
                Child = content,

                Width = 850,
                Height = 750,
                MinWidth = 550,
                MinHeight = 500,

                WindowStartupLocation =
                    WindowStartupLocation.CenterScreen,
                Top = 20,

                Topmost = true
            };

        _fvgAlertWindow.Closed += args =>
        {
            _fvgAlertWindow = null;
        };

        RefreshFvgAlertWindowContent();

        _fvgAlertWindow.Show();
    }

    private void RefreshFvgAlertWindowContent()
    {
        if (_monthlyFvgAlertsText == null ||
            _weeklyFvgAlertsText == null ||
            _dailyFvgAlertsText == null ||
            _fourHourFvgAlertsText == null)
        {
            return;
        }

        _monthlyFvgAlertsText.Text =
            BuildFvgAlertSection(
                "MONTHLY FVG ALERTS:",
                _pendingMonthlyFvgAlerts);

        _weeklyFvgAlertsText.Text =
            BuildFvgAlertSection(
                "WEEKLY FVG ALERTS:",
                _pendingWeeklyFvgAlerts);

        _dailyFvgAlertsText.Text =
            BuildFvgAlertSection(
                "DAILY FVG ALERTS:",
                _pendingDailyFvgAlerts);

        _fourHourFvgAlertsText.Text =
            BuildFvgAlertSection(
                "4 HOURS FVG ALERTS:",
                _pendingFourHourFvgAlerts);
    }

    private string BuildFvgAlertSection(
        string heading,
        List<string> alerts)
    {
        if (alerts == null || alerts.Count == 0)
            return $"◆  {heading}\n" + "—" + "\n\n";

        return
            $"◆  {heading}\n\n" +
            string.Join(
                Environment.NewLine + Environment.NewLine,
                alerts) +
            Environment.NewLine +
            Environment.NewLine;
    }

    private void ClearPendingFvgAlerts()
    {
        _pendingMonthlyFvgAlerts.Clear();
        _pendingWeeklyFvgAlerts.Clear();
        _pendingDailyFvgAlerts.Clear();
        _pendingFourHourFvgAlerts.Clear();

        _monthlyFvgAlertsText = null;
        _weeklyFvgAlertsText = null;
        _dailyFvgAlertsText = null;
        _fourHourFvgAlertsText = null;

        _fvgAlertContent = null;
    }

    private List<string> GetDashboardSymbols()
    {
        List<string> symbols =
            new List<string>();

        foreach (string watchlistName in WatchlistsInputs.Split(','))
        {
            string requestedName = watchlistName.Trim();

            if (string.IsNullOrWhiteSpace(requestedName))
                continue;

            Watchlist watchlist = null;

            foreach (Watchlist candidate in Watchlists)
            {
                if (string.Equals(
                        candidate.Name,
                        requestedName,
                        StringComparison.Ordinal))
                {
                    watchlist = candidate;
                    break;
                }
            }

            if (watchlist == null)
                continue;

            foreach (string symbolName in watchlist.SymbolNames)
            {
                if (!Symbols.Exists(symbolName))
                    continue;

                if (!symbols.Contains(symbolName))
                    symbols.Add(symbolName);
            }
        }

        return symbols;
    }

    private void SortDashboardRows(
        DashboardSortColumn sortColumn)
    {
        if (_dashboardGrid == null)
            return;

        SetProcessingLoader("Sorting Dashboard...");

        try
        {
            SortDashboardRowsCore(sortColumn);
        }
        finally
        {
            if (_recoveryHistoryLoadsInProgress.Count > 0)
            {
                SetProcessingLoader("Loading Historical Data...");
            }
            else
            {
                HideProcessingLoader();
            }
        }
    }

    private void SortDashboardRowsCore(
        DashboardSortColumn sortColumn)
    {
        if (_dashboardGrid == null)
            return;

        _dashboardSortColumn = sortColumn;

        List<string> sortedSymbols =
            new List<string>(_dashboardWatchlistSymbols);

        if (sortColumn == DashboardSortColumn.Symbol)
        {
            // Restore exact Watchlist order.
            RebuildDashboardRows(sortedSymbols);

            return;
        }

        if (sortColumn == DashboardSortColumn.Spread)
        {
            Dictionary<string, double?> spreadBySymbol =
                new Dictionary<string, double?>();

            Dictionary<string, int> spreadWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                string symbolName =
                    _dashboardWatchlistSymbols[i];

                spreadWatchlistOrder[symbolName] = i;

                _dashboardSymbolCache.TryGetValue(
                    symbolName,
                    out Symbol symbol);

                if (symbol == null ||
                    symbol.PipSize <= 0 ||
                    symbol.Ask <= 0 ||
                    symbol.Bid <= 0)
                {
                    spreadBySymbol[symbolName] = null;
                    continue;
                }

                double spreadPips =
                    (symbol.Ask - symbol.Bid) /
                    symbol.PipSize;

                spreadBySymbol[symbolName] =
                    spreadPips;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                double? spreadA =
                    spreadBySymbol[symbolA];

                double? spreadB =
                    spreadBySymbol[symbolB];

                // Symbols without valid spread data go last.
                if (!spreadA.HasValue &&
                    !spreadB.HasValue)
                {
                    return spreadWatchlistOrder[symbolA].CompareTo(
                        spreadWatchlistOrder[symbolB]);
                }

                if (!spreadA.HasValue)
                    return 1;

                if (!spreadB.HasValue)
                    return -1;

                // Highest spread first.
                int result =
                    spreadB.Value.CompareTo(
                        spreadA.Value);

                // Preserve original Watchlist order for equal spreads.
                return result != 0
                    ? result
                    : spreadWatchlistOrder[symbolA].CompareTo(
                        spreadWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);

            return;
        }

        // -------------------------------------------------
        // TRAPPED ORDERFLOW SORTING
        // -------------------------------------------------

        if (sortColumn == DashboardSortColumn.Trapped_Orderflow_M1_W1 ||
            sortColumn == DashboardSortColumn.Trapped_Orderflow_W1_D1 ||
            sortColumn == DashboardSortColumn.Trapped_Orderflow_D1_4H)
        {
            TimeFrame primaryTimeFrame;

            if (sortColumn == DashboardSortColumn.Trapped_Orderflow_M1_W1)
                primaryTimeFrame = TimeFrame.Monthly;
            else if (sortColumn == DashboardSortColumn.Trapped_Orderflow_W1_D1)
                primaryTimeFrame = TimeFrame.Weekly;
            else
                primaryTimeFrame = TimeFrame.Daily;

            Dictionary<string, int> trappedRankBySymbol =
                new Dictionary<string, int>();

            Dictionary<string, int> trappedWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                string symbolName =
                    _dashboardWatchlistSymbols[i];

                trappedWatchlistOrder[symbolName] = i;

                bool hasOpposingOverlap;
                string displayText;

                bool hasValidPrimary =
                    TryGetTrappedOrderflowResult(
                        symbolName,
                        primaryTimeFrame,
                        out hasOpposingOverlap,
                        out displayText);

                int rank;

                if (!hasValidPrimary)
                {
                    // No valid primary FVG or no ERL target.
                    rank = 2;
                }
                else if (hasOpposingOverlap)
                {
                    // Red cells.
                    rank = 1;
                }
                else
                {
                    // Green cells.
                    rank = 0;
                }

                trappedRankBySymbol[symbolName] = rank;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                int rankResult =
                    trappedRankBySymbol[symbolA].CompareTo(
                        trappedRankBySymbol[symbolB]);

                if (rankResult != 0)
                    return rankResult;

                // Preserve original Watchlist order within each group.
                return trappedWatchlistOrder[symbolA].CompareTo(
                    trappedWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);

            return;
        }

        // -------------------------------------------------
        // MARKET STRUCTURE + BIAS ALIGNMENT SORTING
        // -------------------------------------------------

        if (sortColumn == DashboardSortColumn.Bias_Alignment_M1_W1 ||
            sortColumn == DashboardSortColumn.Bias_Alignment_W1_D1 || 
            sortColumn == DashboardSortColumn.Bias_Alignment_D1_4H)
        {
            TimeFrame firstTimeFrame;
            TimeFrame secondTimeFrame;

            if (sortColumn == DashboardSortColumn.Bias_Alignment_M1_W1)
            {
                firstTimeFrame = TimeFrame.Monthly;
                secondTimeFrame = TimeFrame.Weekly;
            }
            else if (sortColumn == DashboardSortColumn.Bias_Alignment_W1_D1)
            {
                firstTimeFrame = TimeFrame.Weekly;
                secondTimeFrame = TimeFrame.Daily;
            }
            else
            {
                firstTimeFrame = TimeFrame.Daily;
                secondTimeFrame = TimeFrame.Hour4;
            }

            Dictionary<string, int> alignmentWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                alignmentWatchlistOrder[
                    _dashboardWatchlistSymbols[i]] = i;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                bool hasA =
                    TryGetMarketStructureAlignment(
                        symbolA,
                        firstTimeFrame,
                        secondTimeFrame,
                        out bool alignedA,
                        out string biasAlignmentTrendA);

                bool hasB =
                    TryGetMarketStructureAlignment(
                        symbolB,
                        firstTimeFrame,
                        secondTimeFrame,
                        out bool alignedB,
                        out string biasAlignmentTrendB);

                // Symbols without both bias states go last.
                if (!hasA && !hasB)
                {
                    return alignmentWatchlistOrder[symbolA].CompareTo(
                        alignmentWatchlistOrder[symbolB]);
                }

                if (!hasA)
                    return 1;

                if (!hasB)
                    return -1;

                // Aligned symbols appear first.
                if (alignedA != alignedB)
                    return alignedA ? -1 : 1;

                // Preserve Watchlist order for equal results.
                return alignmentWatchlistOrder[symbolA].CompareTo(
                    alignmentWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);

            return;
        }

        if (sortColumn == DashboardSortColumn.LTF_Possible_Candidate_D1 ||
            sortColumn == DashboardSortColumn.LTF_Possible_Candidate_4H ||
            sortColumn == DashboardSortColumn.LTF_Possible_Candidate_4H_SS)
        {
            TimeFrame htfTimeFrame;
            TimeFrame ltfTimeFrame;

            if (sortColumn == DashboardSortColumn.LTF_Possible_Candidate_D1)
            {
                htfTimeFrame = TimeFrame.Monthly;
                ltfTimeFrame = TimeFrame.Daily;
            }
            else if (sortColumn == DashboardSortColumn.LTF_Possible_Candidate_4H)
            {
                htfTimeFrame = TimeFrame.Weekly;
                ltfTimeFrame = TimeFrame.Hour4;
            }
            else
            {
                htfTimeFrame = TimeFrame.Daily;
                ltfTimeFrame = TimeFrame.Hour4;
            }

            Dictionary<string, int> pcWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                pcWatchlistOrder[_dashboardWatchlistSymbols[i]] = i;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                PossibleCandidateSignal signalA =
                    FindLatestPossibleCandidateSignal(
                        symbolA,
                        htfTimeFrame,
                        ltfTimeFrame);

                PossibleCandidateSignal signalB =
                    FindLatestPossibleCandidateSignal(
                        symbolB,
                        htfTimeFrame,
                        ltfTimeFrame);

                if (signalA == null && signalB == null)
                    return pcWatchlistOrder[symbolA].CompareTo(
                        pcWatchlistOrder[symbolB]);

                if (signalA == null)
                    return 1;

                if (signalB == null)
                    return -1;

                int result =
                    signalB.TriggerTime.CompareTo(
                        signalA.TriggerTime);

                return result != 0
                    ? result
                    : pcWatchlistOrder[symbolA].CompareTo(
                        pcWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);
            return;
        }

        if (sortColumn == DashboardSortColumn.LTF_Trade_Entry_D1 ||
            sortColumn == DashboardSortColumn.LTF_Trade_Entry_4H ||
            sortColumn == DashboardSortColumn.LTF_Trade_Entry_4H_SS)
        {
            TimeFrame htfTimeFrame;
            TimeFrame ltfTimeFrame;

            if (sortColumn == DashboardSortColumn.LTF_Trade_Entry_D1)
            {
                htfTimeFrame = TimeFrame.Monthly;
                ltfTimeFrame = TimeFrame.Daily;
            }
            else if (sortColumn == DashboardSortColumn.LTF_Trade_Entry_4H)
            {
                htfTimeFrame = TimeFrame.Weekly;
                ltfTimeFrame = TimeFrame.Hour4;
            }
            else
            {
                htfTimeFrame = TimeFrame.Daily;
                ltfTimeFrame = TimeFrame.Hour4;
            }


            Dictionary<string, int> teWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                teWatchlistOrder[
                    _dashboardWatchlistSymbols[i]] = i;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                TradeEntrySignal signalA =
                    FindLatestTradeEntrySignal(
                        symbolA,
                        htfTimeFrame,
                        ltfTimeFrame);

                TradeEntrySignal signalB =
                    FindLatestTradeEntrySignal(
                        symbolB,
                        htfTimeFrame,
                        ltfTimeFrame);

                // Symbols without a TE go last.
                if (signalA == null && signalB == null)
                {
                    return teWatchlistOrder[symbolA].CompareTo(
                        teWatchlistOrder[symbolB]);
                }

                if (signalA == null)
                    return 1;

                if (signalB == null)
                    return -1;

                // Newest TE first.
                int result =
                    signalB.TriggerTime.CompareTo(
                        signalA.TriggerTime);

                return result != 0
                    ? result
                    : teWatchlistOrder[symbolA].CompareTo(
                        teWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);
            return;
        }

        if (sortColumn == DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_D1 ||
            sortColumn == DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_4H ||
            sortColumn == DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_4H_SS)
        {
            TimeFrame htfTimeFrame;
            TimeFrame ltfTimeFrame;

            if (sortColumn == DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_D1)
            {
                htfTimeFrame = TimeFrame.Monthly;
                ltfTimeFrame = TimeFrame.Daily;
            }
            else if (sortColumn == DashboardSortColumn.LTF_APlus_High_Probable_Trade_Entry_4H)
            {
                htfTimeFrame = TimeFrame.Weekly;
                ltfTimeFrame = TimeFrame.Hour4;
            }
            else
            {
                htfTimeFrame = TimeFrame.Daily;
                ltfTimeFrame = TimeFrame.Hour4;
            }

            Dictionary<string, int> aPlusWatchlistOrder =
                new Dictionary<string, int>();

            for (int i = 0;
                 i < _dashboardWatchlistSymbols.Count;
                 i++)
            {
                aPlusWatchlistOrder[
                    _dashboardWatchlistSymbols[i]] = i;
            }

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                APlusTradeEntrySignal signalA =
                    FindLatestAPlusTradeEntrySignal(
                        symbolA,
                        htfTimeFrame,
                        ltfTimeFrame);

                APlusTradeEntrySignal signalB =
                    FindLatestAPlusTradeEntrySignal(
                        symbolB,
                        htfTimeFrame,
                        ltfTimeFrame);

                if (signalA == null && signalB == null)
                    return aPlusWatchlistOrder[symbolA].CompareTo(
                        aPlusWatchlistOrder[symbolB]);

                if (signalA == null)
                    return 1;

                if (signalB == null)
                    return -1;

                int result =
                    signalB.TriggerTime.CompareTo(
                        signalA.TriggerTime);

                return result != 0
                    ? result
                    : aPlusWatchlistOrder[symbolA].CompareTo(
                        aPlusWatchlistOrder[symbolB]);
            });

            RebuildDashboardRows(sortedSymbols);
            return;
        }

        if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_M1 ||
            sortColumn == DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_W1 ||
            sortColumn == DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_D1)
        {
            TimeFrame alertTimeFrame;

            if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_M1)
                alertTimeFrame = TimeFrame.Monthly;
            else if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_Triggered_Alert_W1)
                alertTimeFrame = TimeFrame.Weekly;
            else
                alertTimeFrame = TimeFrame.Daily;

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                string keyA =
                    GetPriceAlertDashboardKey(
                        symbolA,
                        alertTimeFrame);

                string keyB =
                    GetPriceAlertDashboardKey(
                        symbolB,
                        alertTimeFrame);

                bool hasA =
                    _latestTriggeredPriceAlertBySymbolAndTimeFrame.TryGetValue(
                        keyA,
                        out FvgRecord alertA) &&
                    alertA != null &&
                    alertA.PriceAlertTriggeredTime.HasValue;

                bool hasB =
                    _latestTriggeredPriceAlertBySymbolAndTimeFrame.TryGetValue(
                        keyB,
                        out FvgRecord alertB) &&
                    alertB != null &&
                    alertB.PriceAlertTriggeredTime.HasValue;

                if (!hasA && !hasB)
                {
                    return _dashboardWatchlistSymbols.IndexOf(symbolA)
                        .CompareTo(
                            _dashboardWatchlistSymbols.IndexOf(symbolB));
                }

                if (!hasA)
                    return 1;

                if (!hasB)
                    return -1;

                int result =
                    alertB.PriceAlertTriggeredTime.Value.CompareTo(
                        alertA.PriceAlertTriggeredTime.Value);

                return result != 0
                    ? result
                    : _dashboardWatchlistSymbols.IndexOf(symbolA)
                        .CompareTo(
                            _dashboardWatchlistSymbols.IndexOf(symbolB));
            });

            RebuildDashboardRows(sortedSymbols);
            return;
        }

        if (sortColumn == DashboardSortColumn.HTF_Swing_ERL_TP_Target_M1 ||
            sortColumn == DashboardSortColumn.HTF_Swing_ERL_TP_Target_W1 ||
            sortColumn == DashboardSortColumn.HTF_Swing_ERL_TP_Target_D1)
        {
            TimeFrame erlTimeFrame;

            if (sortColumn == DashboardSortColumn.HTF_Swing_ERL_TP_Target_M1)
                erlTimeFrame = TimeFrame.Monthly;
            else if (sortColumn == DashboardSortColumn.HTF_Swing_ERL_TP_Target_W1)
                erlTimeFrame = TimeFrame.Weekly;
            else
                erlTimeFrame = TimeFrame.Daily;
                

            sortedSymbols.Sort((symbolA, symbolB) =>
            {
                FvgRecord recordA =
                    FindLatestActiveErlRecord(
                        symbolA,
                        erlTimeFrame);

                FvgRecord recordB =
                    FindLatestActiveErlRecord(
                        symbolB,
                        erlTimeFrame);

                if (recordA == null && recordB == null)
                    return _dashboardWatchlistSymbols.IndexOf(symbolA)
                        .CompareTo(_dashboardWatchlistSymbols.IndexOf(symbolB));

                if (recordA == null)
                    return 1;

                if (recordB == null)
                    return -1;

                int result =
                    recordB.Formation.ThirdCandleCloseTime.CompareTo(
                        recordA.Formation.ThirdCandleCloseTime);

                return result != 0
                    ? result
                    : _dashboardWatchlistSymbols.IndexOf(symbolA)
                        .CompareTo(_dashboardWatchlistSymbols.IndexOf(symbolB));
            });

            RebuildDashboardRows(sortedSymbols);
            return;
        }

        TimeFrame timeFrame;

        if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_M1)
        {
            timeFrame = TimeFrame.Monthly;
        }
        else if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_W1)
        {
            timeFrame = TimeFrame.Weekly;
        }
        else if (sortColumn == DashboardSortColumn.HTF_IRL_FVG_D1)
        {
            timeFrame = TimeFrame.Daily;
        }
        else if (sortColumn == DashboardSortColumn.LTF_IRL_FVG_4H)
        {
            timeFrame = TimeFrame.Hour4;
        }
        else
        {
            timeFrame = TimeFrame.Hour4;
        }

        Dictionary<string, int> watchlistOrder =
            new Dictionary<string, int>();

        for (int i = 0;
             i < _dashboardWatchlistSymbols.Count;
             i++)
        {
            watchlistOrder[
                _dashboardWatchlistSymbols[i]] = i;
        }

        sortedSymbols.Sort(
            (symbolA, symbolB) =>
            {
                FvgRecord fvgA =
                    FindLatestActiveFvg(
                        symbolA,
                        timeFrame);

                FvgRecord fvgB =
                    FindLatestActiveFvg(
                        symbolB,
                        timeFrame);

                // Assets with no active FVG go last.
                if (fvgA == null && fvgB == null)
                {
                    return watchlistOrder[symbolA]
                        .CompareTo(
                            watchlistOrder[symbolB]);
                }

                if (fvgA == null)
                    return 1;

                if (fvgB == null)
                    return -1;

                DateTime timeA =
                    fvgA.Formation.ThirdCandleCloseTime;

                DateTime timeB =
                    fvgB.Formation.ThirdCandleCloseTime;

                // Newest confirmed FVG first.
                int result =
                    timeB.CompareTo(timeA);

                // Preserve Watchlist order when
                // confirmation times are identical.
                if (result == 0)
                {
                    result =
                        watchlistOrder[symbolA]
                            .CompareTo(
                                watchlistOrder[symbolB]);
                }

                return result;
            });

        RebuildDashboardRows(sortedSymbols);
    }

    private void ProcessFvgDashboard()
    {
        if (_fvgDashboard == null)
            return;

        if (Server.Time - _lastDashboardUpdateTime <
            TimeSpan.FromSeconds(DashboardUpdateIntervalSeconds))
        {
            return;
        }

        _lastDashboardUpdateTime =
            Server.Time;

        UpdateFvgDashboard();
    }

    private string GetFvgWeekAgeText(
        DateTime fvgConfirmationTime)
    {
        // Match the PKT convention already used elsewhere
        // in this cBot.
        DateTime confirmationPakt =
            ToPakistanTime(fvgConfirmationTime).DateTime;

        DateTime nowPakt =
            ToPakistanTime(Server.Time).DateTime;

        // Monday 00:00 is the beginning of the calendar week.
        DateTime currentWeekStart =
            nowPakt.Date;

        int daysSinceMonday =
            currentWeekStart.DayOfWeek == DayOfWeek.Sunday
                ? 6
                : (int)currentWeekStart.DayOfWeek - 1;

        currentWeekStart =
            currentWeekStart.AddDays(-daysSinceMonday);

        DateTime fvgWeekStart =
            confirmationPakt.Date;

        int fvgDaysSinceMonday =
            fvgWeekStart.DayOfWeek == DayOfWeek.Sunday
                ? 6
                : (int)fvgWeekStart.DayOfWeek - 1;

        fvgWeekStart =
            fvgWeekStart.AddDays(-fvgDaysSinceMonday);

        int weeksAgo =
            (int)((currentWeekStart - fvgWeekStart).TotalDays / 7);

        if (weeksAgo <= 0)
            return "(This Week)";

        if (weeksAgo == 1)
            return "(Prev Week)";

        return $"({weeksAgo} Weeks)";
    }

    private DateTime? GetOrderBlockCandleOpenTime(FvgFormation fvg)
    {
        if (fvg == null)
            return null;

        string seriesKey = GetSeriesKey(fvg.SymbolName, fvg.TimeFrame);

        if (!_barsBySeries.TryGetValue(seriesKey, out Bars bars) ||
            bars == null ||
            bars.Count < 3)
        {
            return null;
        }

        DateTime c1OpenUtc = fvg.FirstCandleOpenTime.ToUniversalTime();
        int c1Index = -1;

        for (int i = bars.Count - 2; i >= 0; i--)
        {
            if (bars.OpenTimes[i].ToUniversalTime() == c1OpenUtc)
            {
                c1Index = i;
                break;
            }
        }

        if (c1Index < 0)
            return null;

        // Walk backward from C1 to find the last opposing-color closed candle (the Order Block)
        for (int i = c1Index; i >= 0; i--)
        {
            double open = bars.OpenPrices[i];
            double close = bars.ClosePrices[i];

            if (fvg.Direction == FvgDirection.Bullish && close < open)              // Bullish Orderblock detected, get its Candle Open Time
                return bars.OpenTimes[i].ToUniversalTime();

            if (fvg.Direction == FvgDirection.Bearish && close > open)              // Bearish Orderblock detected, get its Candle Open Time
                return bars.OpenTimes[i].ToUniversalTime();
        }

        return null;
    }

    private void UpdateFvgDashboard()
    {

        System.Diagnostics.Stopwatch dashboardTotal =
        System.Diagnostics.Stopwatch.StartNew();

        System.Diagnostics.Stopwatch dashboardSection =
            System.Diagnostics.Stopwatch.StartNew();

        long spreadMs = 0;
        long fvgCellsMs = 0;
        long titleMs = 0;
        long priceAlertsMs = 0;
        long tradeEntryTpMs = 0;
        long marketStructureMs = 0;
        long trappedOrderflowMs = 0;
        long possibleCandidateMs = 0;


        // Spread is informational only, and does not need
        // to be recalculated on every Dashboard refresh.
        
        // Spread values are refreshed separately in small batches.

        spreadMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        foreach (KeyValuePair<string, Button> cell
                 in _dashboardFvgButtons)
        {
            string key = cell.Key;

            string[] parts =
                key.Split('|');

            if (parts.Length != 2)
                continue;

            string symbolName = parts[0];
            string timeframeName = parts[1];

            TimeFrame timeFrame;

            if (timeframeName == TimeFrame.Hour4.Name)
                timeFrame = TimeFrame.Hour4;
            else if (timeframeName == TimeFrame.Daily.Name)
                timeFrame = TimeFrame.Daily;
            else if (timeframeName == TimeFrame.Weekly.Name)
                timeFrame = TimeFrame.Weekly;
            else if (timeframeName == TimeFrame.Monthly.Name)
                timeFrame = TimeFrame.Monthly;
            else
                continue;

            FvgRecord activeFvg =
                FindLatestActiveFvg(
                    symbolName,
                    timeFrame);

            string currentFvgKey =
                activeFvg?.Key ?? "—";

            bool hasPreviousIdentity =
                _dashboardPreviousFvgKeys.TryGetValue(
                    key,
                    out string previousFvgKey);

            bool fvgIdentityChanged =
                hasPreviousIdentity &&
                previousFvgKey != currentFvgKey;

            _dashboardPreviousFvgKeys[key] =
                currentFvgKey;

            _dashboardFvgMainTexts.TryGetValue(
                key,
                out TextBlock mainText);

            _dashboardFvgAgeTexts.TryGetValue(
                key,
                out TextBlock ageText);

            if (mainText == null ||
                ageText == null)
            {
                continue;
            }

            if (activeFvg == null)
            {
                mainText.Text = "—";

                mainText.ForegroundColor =
                    Color.LightGray;

                ageText.Text = "";

                cell.Value.ForegroundColor =
                    Color.LightGray;

                cell.Value.BackgroundColor =
                    Color.FromHex("#0F0F0F");

                mainText.HorizontalAlignment = HorizontalAlignment.Center;
                mainText.TextAlignment = TextAlignment.Center;
            }
            else if (activeFvg.Formation.Direction ==
                     FvgDirection.Bullish)
            {
                mainText.Text =
                    "Bull";

                mainText.ForegroundColor =
                    Color.White;

                ageText.Text =
                    GetFvgWeekAgeText(
                        activeFvg.Formation.ThirdCandleOpenTime);

                ageText.ForegroundColor =
                    Color.White;

                cell.Value.ForegroundColor =
                    Color.White;

                cell.Value.BackgroundColor =
                    Color.FromArgb(
                        255,
                        35,
                        125,
                        70);

                mainText.HorizontalAlignment = HorizontalAlignment.Left;
                mainText.TextAlignment = TextAlignment.Left;
            }
            else
            {
                mainText.Text =
                    "Bear";

                mainText.ForegroundColor =
                    Color.White;

                ageText.Text =
                    GetFvgWeekAgeText(
                        activeFvg.Formation.ThirdCandleOpenTime);

                ageText.ForegroundColor =
                    Color.White;

                cell.Value.ForegroundColor =
                    Color.White;

                cell.Value.BackgroundColor =
                    Color.FromArgb(
                        255,
                        150,
                        50,
                        55);

                mainText.HorizontalAlignment = HorizontalAlignment.Left;
                mainText.TextAlignment = TextAlignment.Left;
            }

            // -------------------------------------------------
            // Start flash when FVG identity changes.
            // -------------------------------------------------

            if (fvgIdentityChanged)
            {
                StartDashboardCellFlash(key);
            }

            // -------------------------------------------------
            // Keep the cell flashing while its flash period
            // is still active.
            //
            // UpdateFvgDashboard() runs every second and would
            // otherwise overwrite the flash background with the
            // normal Bullish/Bearish background.
            //
            // Flash has priority over normal cell background.
            // -------------------------------------------------

            if (_dashboardCellFlashUntil.TryGetValue(
                    key,
                    out DateTime flashUntil) &&
                Server.Time < flashUntil)
            {
                cell.Value.BackgroundColor =
                    Color.FromHex("#FFFFFF01");

                cell.Value.ForegroundColor =
                    Color.Black;

                if (_dashboardFvgMainTexts.TryGetValue(
                        key,
                        out TextBlock flashMainText))
                {
                    flashMainText.ForegroundColor =
                        Color.Black;
                }

                if (_dashboardFvgAgeTexts.TryGetValue(
                        key,
                        out TextBlock flashAgeText))
                {
                    flashAgeText.ForegroundColor =
                        Color.Black;
                }
            }
        }


        fvgCellsMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        if (_dashboardTitle != null)
        {
            _dashboardTitle.Text =
                $"Custom FVGs Detector Monitor     |     Active FVGs: {CountActiveFvgs()}     |     Total FVGs: {_fvgRegistry.Count}";
        }

        if (_dashboardSubtitle != null)
        {
            _dashboardSubtitle.Text =
                "ICT Multi-Timeframe FVGs Detector Dashboard";
        }


        titleMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        // Update each price-alert dashboard cell only once
        // per symbol during this dashboard refresh.
        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            UpdateDashboardPriceAlertCell(
                symbolName,
                TimeFrame.Monthly);

            UpdateDashboardPriceAlertCell(
                symbolName,
                TimeFrame.Weekly);

            UpdateDashboardPriceAlertCell(
                symbolName,
                TimeFrame.Daily);
        }


        priceAlertsMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        // Update TP cells using your existing timer
        // So TP monitoring remains timer-driven. No OnTick().
        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            UpdateDashboardTradeEntryTpCell(
                symbolName,
                TimeFrame.Monthly);

            UpdateDashboardTradeEntryTpCell(
                symbolName,
                TimeFrame.Weekly);

            UpdateDashboardTradeEntryTpCell(
                symbolName,
                TimeFrame.Daily);
        }


        tradeEntryTpMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        // Update Market Structure alignment columns.
        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            UpdateDashboardBiasAlignmentCell(
                symbolName,
                "M1-W1");

            UpdateDashboardBiasAlignmentCell(
                symbolName,
                "W1-D1");

            UpdateDashboardBiasAlignmentCell(
                symbolName,
                "D1-4H");
        }


        marketStructureMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        // Update the three Trapped Orderflow columns.
        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            UpdateDashboardTrappedOrderflowCell(
                symbolName,
                TimeFrame.Monthly);

            UpdateDashboardTrappedOrderflowCell(
                symbolName,
                TimeFrame.Weekly);

            UpdateDashboardTrappedOrderflowCell(
                symbolName,
                TimeFrame.Daily);
        }


        trappedOrderflowMs = dashboardSection.ElapsedMilliseconds;
        dashboardSection.Restart();


        // Update the three Possible Candidate columns.
        foreach (string symbolName in _dashboardWatchlistSymbols)
        {
            UpdateDashboardPossibleCandidateCell(
                symbolName,
                TimeFrame.Monthly,
                TimeFrame.Daily);

            UpdateDashboardPossibleCandidateCell(
                symbolName,
                TimeFrame.Weekly,
                TimeFrame.Hour4);

            UpdateDashboardPossibleCandidateCell(
                symbolName,
                TimeFrame.Daily,
                TimeFrame.Hour4);
        }


        possibleCandidateMs = dashboardSection.ElapsedMilliseconds;
        dashboardTotal.Stop();
        Print(
            $"DASHBOARD PERFORMANCE | " +
            $"Total={dashboardTotal.ElapsedMilliseconds}ms | " +
            $"Spread={spreadMs}ms | " +
            $"FVGCells={fvgCellsMs}ms | " +
            $"Title={titleMs}ms | " +
            $"PriceAlerts={priceAlertsMs}ms | " +
            $"TradeEntryTP={tradeEntryTpMs}ms | " +
            $"MarketStructure={marketStructureMs}ms | " +
            $"TrappedOrderflow={trappedOrderflowMs}ms | " +
            $"PossibleCandidate={possibleCandidateMs}ms");

    }

    private void UpdateDashboardPriceAlertCell(
        string symbolName,
        TimeFrame timeFrame)
    {
        System.Diagnostics.Stopwatch totalWatch =
            System.Diagnostics.Stopwatch.StartNew();

        string key =
            GetPriceAlertDashboardKey(
                symbolName,
                timeFrame);

        if (!_dashboardPriceAlertTexts.TryGetValue(
                key,
                out TextBlock priceAlertText))
        {
            return;
        }

        System.Diagnostics.Stopwatch lookupWatch =
            System.Diagnostics.Stopwatch.StartNew();

        FvgRecord selectedRecord =
            FindLatestActiveFvg(
                symbolName,
                timeFrame);

        lookupWatch.Stop();

        long formattingMs = 0;

        if (selectedRecord != null &&
            selectedRecord.PriceAlertTriggered &&
            selectedRecord.PriceAlertTriggeredTime.HasValue)
        {
            System.Diagnostics.Stopwatch formattingWatch =
                System.Diagnostics.Stopwatch.StartNew();

            priceAlertText.Text =
                GetTriggeredPriceAlertDashboardText(
                    selectedRecord);

            priceAlertText.ForegroundColor = selectedRecord.Formation.Direction == FvgDirection.Bullish
                ? Color.FromHex("#089981")
                : Color.FromHex("#F23645");
                // Color.White;

            priceAlertText.TextAlignment =
                TextAlignment.Left;

            formattingWatch.Stop();
            formattingMs =
                formattingWatch.ElapsedMilliseconds;
        }
        else
        {
            priceAlertText.Text = "—";

            priceAlertText.ForegroundColor =
                Color.LightGray;

            priceAlertText.TextAlignment =
                TextAlignment.Center;
        }

        totalWatch.Stop();

        if (totalWatch.ElapsedMilliseconds >= 100)
        {
            Print(
                $"SLOW PRICE ALERT DASHBOARD CELL | " +
                $"Symbol={symbolName} | " +
                $"Timeframe={timeFrame.Name} | " +
                $"Lookup={lookupWatch.ElapsedMilliseconds}ms | " +
                $"Formatting={formattingMs}ms | " +
                $"Total={totalWatch.ElapsedMilliseconds}ms");
        }
    }

    private void RebuildLatestTriggeredPriceAlertCache()
    {
        _latestTriggeredPriceAlertBySymbolAndTimeFrame.Clear();

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null ||
                record.Formation == null ||
                !record.PriceAlertTriggered ||
                !record.PriceAlertTriggeredTime.HasValue)
            {
                continue;
            }

            FvgFormation fvg =
                record.Formation;

            if (fvg.TimeFrame != TimeFrame.Monthly &&
                fvg.TimeFrame != TimeFrame.Weekly &&
                fvg.TimeFrame != TimeFrame.Daily)
            {
                continue;
            }

            string key =
                GetPriceAlertDashboardKey(
                    fvg.SymbolName,
                    fvg.TimeFrame);

            if (!_latestTriggeredPriceAlertBySymbolAndTimeFrame.TryGetValue(
                    key,
                    out FvgRecord existingRecord) ||
                !existingRecord.PriceAlertTriggeredTime.HasValue ||
                record.PriceAlertTriggeredTime.Value >
                existingRecord.PriceAlertTriggeredTime.Value)
            {
                _latestTriggeredPriceAlertBySymbolAndTimeFrame[key] =
                    record;
            }
        }
    }

    private void StartDashboardCellFlash(string key)
    {
        if (!_dashboardFvgButtons.TryGetValue(
                key,
                out Button button))
        {
            return;
        }

        _dashboardCellFlashUntil[key] =
            Server.Time.AddMilliseconds(
                DashboardCellFlashMilliseconds);

        _dashboardCellFlashState[key] = true;

        button.BackgroundColor =
            Color.FromHex("#FFFFFF01");

        button.ForegroundColor =
            Color.Black;

        if (_dashboardFvgMainTexts.TryGetValue(
                key,
                out TextBlock mainText))
        {
            mainText.ForegroundColor =
                Color.Black;
        }

        if (_dashboardFvgAgeTexts.TryGetValue(
                key,
                out TextBlock ageText))
        {
            ageText.ForegroundColor =
                Color.Black;
        }
    }

    private void ProcessDashboardCellFlashes()
    {
        if (_dashboardCellFlashUntil.Count == 0)
            return;

        List<string> expiredKeys =
            new List<string>();

        foreach (KeyValuePair<string, DateTime> flash
                 in _dashboardCellFlashUntil)
        {
            string key = flash.Key;

            if (!_dashboardFvgButtons.TryGetValue(
                    key,
                    out Button button))
            {
                expiredKeys.Add(key);
                continue;
            }

            // Flash has finished.
            if (Server.Time >= flash.Value)
            {
                expiredKeys.Add(key);

                RestoreDashboardCellBackground(
                    key,
                    button);

                continue;
            }

            // Toggle the current flash state.
            bool flashOn = true;

            if (_dashboardCellFlashState.TryGetValue(
                    key,
                    out bool currentState))
            {
                flashOn = !currentState;
            }

            _dashboardCellFlashState[key] = flashOn;

            if (flashOn)
            {
                button.BackgroundColor =
                    Color.FromHex("#FFFFFF01");

                button.ForegroundColor =
                    Color.Black;

                if (_dashboardFvgMainTexts.TryGetValue(
                        key,
                        out TextBlock mainText))
                {
                    mainText.ForegroundColor =
                        Color.Black;
                }

                if (_dashboardFvgAgeTexts.TryGetValue(
                        key,
                        out TextBlock ageText))
                {
                    ageText.ForegroundColor =
                        Color.Black;
                }
            }
            else
            {
                RestoreDashboardCellBackground(
                    key,
                    button);
            }
        }

        foreach (string key in expiredKeys)
        {
            _dashboardCellFlashUntil.Remove(key);
            _dashboardCellFlashState.Remove(key);
        }
    }

    private void RestoreDashboardCellBackground(
        string key,
        Button button)
    {
        string[] parts =
            key.Split('|');

        if (parts.Length != 2)
            return;

        string symbolName = parts[0];
        string timeframeName = parts[1];

        TimeFrame timeFrame;

        if (timeframeName == TimeFrame.Hour4.Name)
            timeFrame = TimeFrame.Hour4;
        else if (timeframeName == TimeFrame.Daily.Name)
            timeFrame = TimeFrame.Daily;
        else if (timeframeName == TimeFrame.Weekly.Name)
            timeFrame = TimeFrame.Weekly;
        else if (timeframeName == TimeFrame.Monthly.Name)
            timeFrame = TimeFrame.Monthly;
        else
            return;

        FvgRecord activeFvg =
            FindLatestActiveFvg(
                symbolName,
                timeFrame);

        if (activeFvg == null)
        {
            button.BackgroundColor =
                Color.FromHex("#0F0F0F");

            button.ForegroundColor =
                Color.LightGray;

            return;
        }

        if (activeFvg.Formation.Direction ==
            FvgDirection.Bullish)
        {
            button.BackgroundColor =
                Color.FromArgb(
                    255,
                    35,
                    125,
                    70);

            button.ForegroundColor =
                Color.White;
        }
        else
        {
            button.BackgroundColor =
                Color.FromArgb(
                    255,
                    150,
                    50,
                    55);

            button.ForegroundColor =
                Color.White;
        }

        if (_dashboardFvgMainTexts.TryGetValue(
                key,
                out TextBlock mainText))
        {
            mainText.ForegroundColor =
                mainText.Text == "—"
                    ? Color.LightGray
                    : Color.White;
        }

        if (_dashboardFvgAgeTexts.TryGetValue(
                key,
                out TextBlock ageText))
        {
            ageText.ForegroundColor =
                Color.White;
        }
    }

    private FvgRecord FindLatestActiveFvg(
        string symbolName,
        TimeFrame timeFrame)
    {
        string seriesKey =
            GetSeriesKey(symbolName, timeFrame);

        if (!_fvgRecordsBySeries.TryGetValue(
                seriesKey,
                out List<FvgRecord> records))
        {
            return null;
        }

        FvgRecord latest = null;

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            if (!string.Equals(
                    fvg.SymbolName,
                    symbolName,
                    StringComparison.Ordinal) ||
                fvg.TimeFrame != timeFrame)
            {
                continue;
            }

            if (latest == null ||
                fvg.ThirdCandleOpenTime >
                latest.Formation.ThirdCandleOpenTime)
            {
                latest = record;
            }
        }

        if (latest == null)
            return null;

        // Only apply consecutive Order Block leg selection to HTFs
        if (timeFrame != TimeFrame.Monthly &&
            timeFrame != TimeFrame.Weekly &&
            timeFrame != TimeFrame.Daily)
        {
            return latest;
        }

        DateTime? latestObTime =
            GetOrderBlockCandleOpenTime(latest.Formation);

        if (!latestObTime.HasValue)
            return latest;

        // Find all active FVGs from the exact same Order Block expansion leg
        FvgRecord deepestTappedInLeg = null;

        foreach (FvgRecord record in records)
        {
            if (record == null ||
                record.Formation == null ||
                !record.IsActive ||
                record.State != FvgLifecycleState.Active)
            {
                continue;
            }

            FvgFormation fvg = record.Formation;

            if (!string.Equals(
                    fvg.SymbolName,
                    symbolName,
                    StringComparison.Ordinal) ||
                fvg.TimeFrame != timeFrame ||
                fvg.Direction != latest.Formation.Direction)
            {
                continue;
            }

            bool isTapped =
                record.PriceAlertTriggered ||
                record.RecoveryConfirmationTime.HasValue;

            if (!isTapped)
                continue;

            DateTime? obTime =
                GetOrderBlockCandleOpenTime(fvg);

            if (!obTime.HasValue ||
                obTime.Value != latestObTime.Value)
            {
                continue;
            }

            if (deepestTappedInLeg == null)
            {
                deepestTappedInLeg = record;
            }
            else if (fvg.Direction == FvgDirection.Bullish &&
                     fvg.UpperPrice < deepestTappedInLeg.Formation.UpperPrice)
            {
                // Deeper Bullish FVG in the same expansion leg
                deepestTappedInLeg = record;
            }
            else if (fvg.Direction == FvgDirection.Bearish &&
                     fvg.LowerPrice > deepestTappedInLeg.Formation.LowerPrice)
            {
                // Deeper Bearish FVG in the same expansion leg
                deepestTappedInLeg = record;
            }
        }

        return deepestTappedInLeg ?? latest;
    }

    private int CountActiveFvgs()
    {
        int count = 0;

        foreach (FvgRecord record in _fvgRegistry.Values)
        {
            if (record == null)
                continue;

            if (record.IsActive &&
                record.State == FvgLifecycleState.Active)
            {
                count++;
            }
        }

        return count;
    }

    private string GetTimeframeLabel(TimeFrame timeFrame)
    {
        if (timeFrame == TimeFrame.Hour4)
            return "4 Hours";

        if (timeFrame == TimeFrame.Daily)
            return "Daily";

        if (timeFrame == TimeFrame.Weekly)
            return "Weekly";

        if (timeFrame == TimeFrame.Monthly)
            return "Monthly";

        return timeFrame.Name;
    }

    private string GetShortTimeframeLabel(TimeFrame timeFrame)
    {
        if (timeFrame == TimeFrame.Hour4)
            return "4H";

        if (timeFrame == TimeFrame.Daily)
            return "D1";

        if (timeFrame == TimeFrame.Weekly)
            return "W1";

        if (timeFrame == TimeFrame.Monthly)
            return "M1";

        return timeFrame.Name;
    }

    private TimeFrame[] GetMappedHtfTimeFrames(TimeFrame ltfTimeFrame)
    {
        if (ltfTimeFrame == TimeFrame.Daily)
            return new[] { TimeFrame.Monthly };

        if (ltfTimeFrame == TimeFrame.Hour4)
            return new[] { TimeFrame.Weekly, TimeFrame.Daily };

        return Array.Empty<TimeFrame>();
    }

    private bool IsValidStrategyPair(TimeFrame htfTimeFrame, TimeFrame ltfTimeFrame)
    {
        return (htfTimeFrame == TimeFrame.Monthly && ltfTimeFrame == TimeFrame.Daily) ||
               (htfTimeFrame == TimeFrame.Weekly && ltfTimeFrame == TimeFrame.Hour4) ||
               (htfTimeFrame == TimeFrame.Daily && ltfTimeFrame == TimeFrame.Hour4);
    }

    private string GetDirectionLabel(FvgDirection direction)
    {
        return direction == FvgDirection.Bullish
            ? "Bullish 🟩" 
            : "Bearish 🟥";
    }

    private static DateTimeOffset ToPakistanTime(DateTime utcTime)
    {
        DateTime explicitlyUtc =
            DateTime.SpecifyKind(
                utcTime,
                DateTimeKind.Utc);

        return new DateTimeOffset(explicitlyUtc)
            .ToOffset(TimeSpan.FromHours(5));
    }

    private static string FormatPakistanTime(
        DateTime utcTime,
        string format = "d MMMM yyyy, dddd, h:mm tt")
    {
        return ToPakistanTime(utcTime).ToString(
            format,
            System.Globalization.CultureInfo.InvariantCulture)
            + " PKT (UTC+05:00)";
    }

    private void LogSlowTimerSection(
        string section,
        System.Diagnostics.Stopwatch watch)
    {
        watch.Stop();

        if (watch.ElapsedMilliseconds >= 100)
        {
            Print(
                $"SLOW TIMER SECTION | " +
                $"Section={section} | " +
                $"Duration={watch.ElapsedMilliseconds}ms");
        }
    }
}
