using System;
using System.Collections.Generic;
using cAlgo.API;
using cAlgo.API.Indicators;

namespace cAlgo.Robots
{
    [Robot(TimeZone = TimeZones.UTC, AccessRights = AccessRights.None)]
    public class MonuTrade : Robot
    {
        [Parameter("Risk USD Per Trade", DefaultValue = 10)]
        public double RiskUsd { get; set; }
        [Parameter("Max Volume (Lots)", DefaultValue = 0.01)]
        public double MaxVolumeLots { get; set; }
        [Parameter("Minimum Agent Votes", DefaultValue = 5, MinValue = 3, MaxValue = 10)]
        public int MinVotes { get; set; }
        [Parameter("SL ATR Multiplier", DefaultValue = 1.5)]
        public double SlAtrMult { get; set; }
        [Parameter("TP1 R Multiple", DefaultValue = 1.0)]
        public double Tp1R { get; set; }
        [Parameter("TP2 R Multiple", DefaultValue = 2.0)]
        public double Tp2R { get; set; }
        [Parameter("TP3 R Multiple", DefaultValue = 3.5)]
        public double Tp3R { get; set; }
        [Parameter("Cooldown Bars", DefaultValue = 4)]
        public int CooldownBars { get; set; }
        [Parameter("Max Trades Per Day (0=Auto Gold4 BTC7)", DefaultValue = 0)]
        public int MaxTradesInput { get; set; }
        [Parameter("Max Daily Loss USD", DefaultValue = 30)]
        public double MaxDailyLossUsd { get; set; }
        [Parameter("Max Spread / ATR Ratio", DefaultValue = 0.2)]
        public double MaxSpreadAtrRatio { get; set; }

        private ExponentialMovingAverage _ema50, _ema200;
        private RelativeStrengthIndex _rsi;
        private MacdCrossOver _macd;
        private BollingerBands _bb;
        private AverageTrueRange _atr;

        private DateTime _currentDay;
        private int _tradesToday, _consecutiveLosses, _lastTradeBar = -999;
        private double _dailyStartEquity;
        private bool _pausedToday;
        private readonly Dictionary<long,int> _stage = new Dictionary<long,int>();

        private bool IsGold => SymbolName.Contains("XAU") || SymbolName.Contains("GOLD");
        private bool IsBtc => SymbolName.Contains("BTC");
        private int MaxTradesPerDay => MaxTradesInput > 0 ? MaxTradesInput : (IsGold ? 4 : 7);

        protected override void OnStart()
        {
            if (!IsGold && !IsBtc) { Print("Sirf XAUUSD / BTCUSD"); Stop(); return; }
            _ema50 = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 50);
            _ema200 = Indicators.ExponentialMovingAverage(Bars.ClosePrices, 200);
            _rsi = Indicators.RelativeStrengthIndex(Bars.ClosePrices, 14);
            _macd = Indicators.MacdCrossOver(Bars.ClosePrices, 12, 26, 9);
            _bb = Indicators.BollingerBands(Bars.ClosePrices, 20, 2, MovingAverageType.Simple);
            _atr = Indicators.AverageTrueRange(14, MovingAverageType.Exponential);
            _currentDay = Server.Time.Date;
            _dailyStartEquity = Account.Equity;
            Positions.Closed += OnClosed;
            Print("Started ", SymbolName, " MaxTrades=", MaxTradesPerDay);
        }

        private void DailyReset()
        {
            if (Server.Time.Date == _currentDay) return;
            _currentDay = Server.Time.Date;
            _tradesToday = 0; _consecutiveLosses = 0; _pausedToday = false;
            _dailyStartEquity = Account.Equity;
            Print("NEW DAY RESET ", _currentDay);
        }

        protected override void OnBar()
        {
            DailyReset();
            if (_pausedToday || _tradesToday >= MaxTradesPerDay) return;
            if (Bars.Count - _lastTradeBar <= CooldownBars) return;
            if (Positions.FindAll("MonuTrade", SymbolName).Length >= 1) return;
            if (_dailyStartEquity - Account.Equity >= MaxDailyLossUsd) { _pausedToday = true; return; }
            if (IsGold && (Server.Time.Hour < 8 || Server.Time.Hour >= 17)) return;

            int i = Bars.Count - 2;
            if (i < 210) return;
            double close = Bars.ClosePrices[i], open = Bars.OpenPrices[i];
            double high = Bars.HighPrices[i], low = Bars.LowPrices[i];
            double atr = _atr.Result[i];
            if (atr <= 0) return;
            double spread = Symbol.Ask - Symbol.Bid;
            if (spread / atr > MaxSpreadAtrRatio) return;

            double swingHigh = double.MinValue, swingLow = double.MaxValue;
            for (int j = i - 20; j < i; j++) {
                swingHigh = Math.Max(swingHigh, Bars.HighPrices[j]);
                swingLow = Math.Min(swingLow, Bars.LowPrices[j]);
            }
            bool bullSweep = low < swingLow && close > swingLow && close > open;
            bool bearSweep = high > swingHigh && close < swingHigh && close < open;
            bool bullEng = close > open && Bars.ClosePrices[i-1] < Bars.OpenPrices[i-1] && close > Bars.OpenPrices[i-1];
            bool bearEng = close < open && Bars.ClosePrices[i-1] > Bars.OpenPrices[i-1] && close < Bars.OpenPrices[i-1];

            // Patrick Nill PBD
            double push = Math.Abs(Bars.ClosePrices[i-4] - Bars.OpenPrices[i-4]);
            double boxH = Math.Max(Bars.HighPrices[i-3], Math.Max(Bars.HighPrices[i-2], Bars.HighPrices[i-1]));
            double boxL = Math.Min(Bars.LowPrices[i-3], Math.Min(Bars.LowPrices[i-2], Bars.LowPrices[i-1]));
            bool tight = push > atr * 1.2 && (boxH - boxL) < atr;
            bool pbdLong = tight && Bars.ClosePrices[i-4] < Bars.OpenPrices[i-4] && close > boxH;
            bool pbdShort = tight && Bars.ClosePrices[i-4] > Bars.OpenPrices[i-4] && close < boxL;

            // Famous Agents Voting - 10 Agents
            int longVotes = 0, shortVotes = 0;
            if (close > _ema200.Result[i]) longVotes++; else shortVotes++;                 // 1 Trend
            if (_ema50.Result[i] > _ema200.Result[i]) longVotes++; else shortVotes++;       // 2 EMA Cross
            if (_rsi.Result[i] > 50 && _rsi.Result[i] < 70) longVotes++;
            if (_rsi.Result[i] < 50 && _rsi.Result[i] > 30) shortVotes++;                   // 3 RSI
            if (_macd.Histogram[i] > 0) longVotes++; else shortVotes++;                     // 4 MACD
            if (close > _bb.Main[i]) longVotes++; else shortVotes++;                        // 5 Bollinger
            if (close > Bars.ClosePrices[i-10]) longVotes++; else shortVotes++;             // 6 Momentum
            if (bullEng) longVotes++; if (bearEng) shortVotes++;                            // 7 Price Action
            if (bullSweep) longVotes += 2; if (bearSweep) shortVotes += 2;                  // 8 Liquidity Sweep
            if (pbdLong) longVotes += 2; if (pbdShort) shortVotes += 2;                     // 9 PBD
            if (IsBtc && close > swingHigh) longVotes++;                                    // 10 BTC Momentum
            if (IsBtc && close < swingLow) shortVotes++;

            Print($"Votes Long={longVotes} Short={shortVotes} Need={MinVotes}");
            if (longVotes >= MinVotes && longVotes > shortVotes + 1) Trade(TradeType.Buy, atr);
            else if (shortVotes >= MinVotes && shortVotes > longVotes + 1) Trade(TradeType.Sell, atr);
        }

        private void Trade(TradeType type, double atr)
        {
            double slPips = atr * SlAtrMult / Symbol.PipSize;
            double tpPips = slPips * Tp3R;
            double vol = Symbol.NormalizeVolumeInUnits(RiskUsd / (slPips * Symbol.PipValue), RoundingMode.Down);
            double maxVol = Symbol.NormalizeVolumeInUnits(MaxVolumeLots * Symbol.LotSize, RoundingMode.Down);
            if (vol > maxVol) vol = maxVol;
            if (vol < Symbol.VolumeInUnitsMin) vol = Symbol.VolumeInUnitsMin;
            var r = ExecuteMarketOrder(type, SymbolName, vol, "MonuTrade", slPips, tpPips);
            if (r.IsSuccessful) { _tradesToday++; _lastTradeBar = Bars.Count; _stage[r.Position.Id] = 0; }
        }

        protected override void OnTick()
        {
            DailyReset();
            foreach (var p in Positions.FindAll("MonuTrade", SymbolName))
            {
                if (p.StopLoss == null) continue;
                int stage = _stage.ContainsKey(p.Id) ? _stage[p.Id] : 0;
                double risk = Math.Abs(p.EntryPrice - p.StopLoss.Value);
                // Stage 0 ka risk original SL se bada ho sakta hai BE ke baad, isliye stage se kaam lo
                if (p.TradeType == TradeType.Buy)
                {
                    if (stage == 0 && Symbol.Bid >= p.EntryPrice + risk * Tp1R)
                    { ModifyPosition(p, p.EntryPrice, p.TakeProfit); _stage[p.Id] = 1; }
                    else if (stage == 1 && Symbol.Bid >= p.EntryPrice + risk * Tp2R)
                    { ModifyPosition(p, p.EntryPrice + risk, p.TakeProfit); _stage[p.Id] = 2; }
                }
                else
                {
                    if (stage == 0 && Symbol.Ask <= p.EntryPrice - risk * Tp1R)
                    { ModifyPosition(p, p.EntryPrice, p.TakeProfit); _stage[p.Id] = 1; }
                    else if (stage == 1 && Symbol.Ask <= p.EntryPrice - risk * Tp2R)
                    { ModifyPosition(p, p.EntryPrice - risk, p.TakeProfit); _stage[p.Id] = 2; }
                }
            }
        }

        private void OnClosed(PositionClosedEventArgs a)
        {
            if (a.Position.Label != "MonuTrade") return;
            if (a.Position.NetProfit < 0) {
                _consecutiveLosses++;
                if (_consecutiveLosses >= 3) { _pausedToday = true; Print("3 Loss - Paused till tomorrow"); }
            } else if (a.Position.NetProfit > 0) _consecutiveLosses = 0;
        }
    }
}
