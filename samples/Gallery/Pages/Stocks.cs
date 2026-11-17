// Stocks: a trading app on a simulated market of made-up companies. Prices tick every second and the watchlist's
// sparklines, the chart and the holdings follow. The chart switches between a day, five days, a month, six months
// and a year, the line easing from one to the next; hover it for the price at any time. Buy and sell at the market
// or with a limit that fills when the price gets there. The watchlist reorders by drag, or Alt and the arrows.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class GalleryApp
{
    // A watchlist row is 7000 + its stock as a drag payload. A day is 9:30 to 16:00 in five-minute bars, one bar
    // every six seconds here, so a day goes by in under eight minutes.
    private const int StockPayload = 7000, DaySlots = 79, ChartMax = 256, StockOrders = 8;
    private const double StockTick = 1.0, SlotSeconds = 6;
    private const float ChartHeight = 300, ChartGutter = 64;
    private const float CardsSideBySide = 1300; // the stats and order cards share a row from this window width

    private static readonly string[] StockSym = ["NOVA", "PLSM", "QNTA", "HLX", "MERI", "KITE", "TIDE", "ORBT"];
    private static readonly string[] StockName =
        ["Novagen Labs", "Plasma Semiconductor", "Quanta Cloud", "Helix Robotics", "Meridian Bank", "Kite Energy", "Tidewater Foods", "Orbital Freight"];
    private static readonly string[] StockSector =
        ["Health care", "Semiconductors", "Software", "Industrials", "Financials", "Energy", "Consumer staples", "Transport"];
    private static readonly string[] StockRowKey = ["stock.0", "stock.1", "stock.2", "stock.3", "stock.4", "stock.5", "stock.6", "stock.7"];
    private static readonly string[] StockChartLabel =
    [
        "Novagen Labs price chart", "Plasma Semiconductor price chart", "Quanta Cloud price chart", "Helix Robotics price chart",
        "Meridian Bank price chart", "Kite Energy price chart", "Tidewater Foods price chart", "Orbital Freight price chart",
    ];
    private static readonly string[] StockSparkLabel =
    [
        "NOVA today", "PLSM today", "QNTA today", "HLX today", "MERI today", "KITE today", "TIDE today", "ORBT today",
    ];
    private static readonly float[] StockStart = [182.40f, 318.65f, 146.88f, 64.15f, 97.30f, 41.92f, 52.07f, 23.80f];
    private static readonly float[] StockVol = [0.016f, 0.026f, 0.021f, 0.019f, 0.011f, 0.018f, 0.009f, 0.028f]; // a day's swing
    private static readonly float[] StockDrift = [0.0009f, 0.0016f, 0.0007f, 0.0004f, 0.0003f, -0.0004f, 0.0001f, -0.0008f]; // a day's trend
    private static readonly float[] StockBillions = [1.42f, 2.86f, 0.94f, 0.61f, 1.18f, 2.05f, 0.88f, 0.47f]; // shares out
    private static readonly float[] StockEarnings = [6.10f, 7.95f, 2.38f, 2.71f, 8.86f, 3.92f, 2.64f, -0.85f]; // a share, a year
    private static readonly float[] StockDayVolume = [21.4f, 48.2f, 17.9f, 9.6f, 12.3f, 30.8f, 6.1f, 14.7f]; // millions, a day

    private static readonly string[] RangeNames = ["1D", "5D", "1M", "6M", "1Y"];
    private static readonly string[] RangeSpans = ["Today", "Past five days", "Past month", "Past six months", "Past year"];
    // Each range is so many trading days to today, at so many points a day: 1D is today's five-minute bars.
    private static readonly int[] RangePoints = [DaySlots, 65, 88, 126, 252];
    private static readonly int[] RangeDays = [1, 5, 22, 126, 252], RangePerDay = [DaySlots, 13, 4, 1, 1];
    private static readonly string[] RangeLabels =
        ["Show today", "Show the past five days", "Show the past month", "Show the past six months", "Show the past year"];

    private float[][][]? _stockHist; // [stock][range - 1][point]
    private readonly float[][] _day = new float[8][];
    private readonly float[] _prevClose = new float[8], _dayVolume = new float[8], _yearLow = new float[8], _yearHigh = new float[8];
    private readonly PlotSeries[] _spark = new PlotSeries[8];
    private readonly sbyte[] _flash = new sbyte[8];
    private readonly float[] _mom = new float[8], _indexDay = new float[DaySlots];
    private readonly PlotSeries _index = new(DaySlots);
    private readonly int[] _watch = [0, 1, 2, 3, 4, 5, 6, 7];
    private int _dayCount, _stock, _stockRange, _stockMoved = -1, _hover = -1;
    private uint _stockRng = 0x9E3779B9;
    private double _stockNext, _slotNext, _flashOff = double.PositiveInfinity;
    private DateTime[] _tradeDays = [];
    private (int At, string Text)[][] _axis = [];

    // The chart: what it shows now, eased towards what it should show.
    private readonly PlotSeries _chart = new(ChartMax);
    private readonly float[] _chartShow = new float[ChartMax], _chartTarget = new float[ChartMax], _chartTmp = new float[ChartMax];
    private int _chartN, _chartSlots = 2;
    private float _chartLo, _chartHi, _chartLoTo, _chartHiTo;
    private bool _chartMoving;
    private double _chartLast;
    private float _chartW = 600;
    private readonly PointerState _chartPointer = new();
    private readonly KeyState _stockKey = new();

    // The ticket, the money and the orders waiting for their price.
    private bool _sell, _limitOrder, _reviewOrder;
    private readonly NumberState _orderShares = new(10, 1, 100_000, 1, 0);
    private readonly NumberState _orderLimit = new(180, 0.01, 100_000, 0.05, 2);
    private double _cash = 25_000;
    private readonly int[] _held = new int[8];
    private readonly double[] _cost = new double[8];
    private readonly int[] _ordStock = new int[StockOrders], _ordQty = new int[StockOrders];
    private readonly bool[] _ordSell = new bool[StockOrders];
    private readonly double[] _ordLimit = new double[StockOrders];
    private int _openOrders;

    private float Gauss()
    {
        // Box-Muller from a xorshift: the same market every run.
        float u = (Next() + 1) / 4294967297f, v = Next() / 4294967296f;
        return MathF.Sqrt(-2 * MathF.Log(u)) * MathF.Cos(2 * MathF.PI * v);

        uint Next()
        {
            uint x = _stockRng;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return _stockRng = x;
        }
    }

    private void InitStocks()
    {
        // The trading days of the past year, oldest first, up to today, Monday 16 November 2026.
        _tradeDays = new DateTime[252];
        DateTime d = new(2026, 11, 16);
        for (int i = 251; i >= 0; d = d.AddDays(-1))
            if (d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) _tradeDays[i--] = d;

        _stockHist = new float[8][][];
        for (int s = 0; s < 8; s++)
        {
            // Each range's days before today: a walk back from yesterday's close, in that range's steps.
            _stockHist[s] = new float[4][];
            for (int r = 1; r < 5; r++)
            {
                int perDay = RangePerDay[r], n = (RangeDays[r] - 1) * perDay;
                float vol = StockVol[s] / MathF.Sqrt(perDay), drift = StockDrift[s] / perDay;
                var h = new float[n];
                h[n - 1] = StockStart[s];
                for (int i = n - 1; i > 0; i--) h[i - 1] = h[i] / (1 + drift + vol * Gauss());
                _stockHist[s][r - 1] = h;
            }
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (float v in _stockHist[s][3]) { lo = MathF.Min(lo, v); hi = MathF.Max(hi, v); }
            _yearLow[s] = lo;
            _yearHigh[s] = hi;
            _day[s] = new float[DaySlots];
            _spark[s] = new PlotSeries(DaySlots);
        }
        // The day so far: open at 9:30, now a little after one.
        NewDay(StockStart, 44);

        Axes();

        _held[0] = 12; _cost[0] = 150.20;
        _held[1] = 5; _cost[1] = 280.00;
        _held[5] = 60; _cost[5] = 33.75;
        _held[6] = 40; _cost[6] = 55.10;
        _chartSlots = 2;
        ChartRetarget();
    }

    // The close: today joins the past days of every range, and tomorrow is a trading day.
    private void CloseDay()
    {
        for (int s = 0; s < 8; s++)
            for (int r = 1; r < 5; r++)
            {
                float[] h = _stockHist![s][r - 1];
                int perDay = RangePerDay[r], step = (DaySlots + perDay - 1) / perDay;
                h.AsSpan(perDay).CopyTo(h);
                for (int k = 0; k < perDay - 1; k++) h[^(perDay - k)] = _day[s][k * step];
                h[^1] = Price(s);
            }
        _tradeDays.AsSpan(1).CopyTo(_tradeDays);
        DateTime next = _tradeDays[^2].AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) next = next.AddDays(1);
        _tradeDays[^1] = next;
        Axes();
    }

    // Axis labels: made once a day.
    private void Axes()
    {
        var day = new (int, string)[6];
        for (int h = 10; h <= 15; h++) day[h - 10] = ((h * 60 - 570) / 5, $"{h}:00");
        var five = new (int, string)[5];
        for (int i = 0; i < 5; i++) five[i] = (i * 13, i == 4 ? "Today" : _tradeDays[247 + i].ToString("ddd d"));
        var month = new (int, string)[5];
        for (int i = 0; i < 5; i++) month[i] = (i * 20 + 4, _tradeDays[231 + i * 5].ToString("d MMM"));
        _axis = [day, five, month, TradeMonths(126, 1), TradeMonths(0, 2)];
    }

    // The first trading day of each month (every `step`th) from trading day `from` on.
    private (int, string)[] TradeMonths(int from, int step)
    {
        var list = new List<(int, string)>();
        int month = _tradeDays[from].Month, seen = 0;
        for (int i = from + 1; i < 252; i++)
        {
            if (_tradeDays[i].Month == month) continue;
            month = _tradeDays[i].Month;
            if (seen++ % step == 0) list.Add((i - from, _tradeDays[i].ToString("MMM")));
        }
        return list.ToArray();
    }

    private void NewDay(ReadOnlySpan<float> close, int bars)
    {
        _dayCount = bars;
        for (int s = 0; s < 8; s++)
        {
            float[] day = _day[s];
            _prevClose[s] = close[s];
            day[0] = close[s] * (1 + StockVol[s] * 0.3f * Gauss()); // the gap at the open
            float vol = StockVol[s] / MathF.Sqrt(DaySlots), drift = StockDrift[s] / DaySlots;
            // Moves carry on a little from one bar to the next, so the line swings rather than jitters.
            float mom = 0;
            for (int i = 1; i < bars; i++)
            {
                mom = 0.45f * mom + 0.55f * vol * Gauss();
                day[i] = day[i - 1] * (1 + drift + mom);
            }
            _dayVolume[s] = StockDayVolume[s] * bars / DaySlots;
            _spark[s].Slots = DaySlots;
            _spark[s].Set(day.AsSpan(0, bars));
        }
        IndexUpdate();
    }

    // The market index: the eight together, 1,000 at yesterday's close.
    private void IndexUpdate()
    {
        for (int i = 0; i < _dayCount; i++)
        {
            float sum = 0;
            for (int s = 0; s < 8; s++) sum += _day[s][i] / _prevClose[s];
            _indexDay[i] = sum / 8 * 1000;
        }
        _index.Slots = DaySlots;
        _index.Set(_indexDay.AsSpan(0, _dayCount));
    }

    private float Price(int s) => _day[s][_dayCount - 1];
    private float DayChange(int s) => Price(s) - _prevClose[s];
    private float DayOpen(int s) => _day[s][0];

    private float DayHigh(int s)
    {
        float hi = float.MinValue;
        foreach (float v in _day[s].AsSpan(0, _dayCount)) hi = MathF.Max(hi, v);
        return hi;
    }

    private float DayLow(int s)
    {
        float lo = float.MaxValue;
        foreach (float v in _day[s].AsSpan(0, _dayCount)) lo = MathF.Min(lo, v);
        return lo;
    }

    // The range's points: the days before today, then today's bars at the range's step, then the price now.
    private ReadOnlySpan<float> RangeValues(int s, int range)
    {
        if (range == 0) return _day[s].AsSpan(0, _dayCount);
        float[] past = _stockHist![s][range - 1];
        past.CopyTo(_rangeBuf, 0);
        int n = past.Length, perDay = RangePerDay[range], step = (DaySlots + perDay - 1) / perDay;
        for (int k = 0; k < perDay - 1 && k * step < _dayCount - 1; k++) _rangeBuf[n++] = _day[s][k * step];
        _rangeBuf[n++] = Price(s);
        return _rangeBuf.AsSpan(0, n);
    }

    private readonly float[] _rangeBuf = new float[ChartMax];

    // The line's reference: yesterday's close for the day, the first price for the others.
    private float RangeBase(int s, int range) => range == 0 ? _prevClose[s] : _stockHist![s][range - 1][0];

    // Points the chart should show for the stock and range picked. Its own points move from where they are drawn
    // now to there: resampled across, so a range or count that changes keeps the line's shape until it eases.
    // A new stock (`rescale`) keeps the line where it is on screen and eases its shape into the new one; a new range
    // of the same stock eases the scale too, since the prices are the same.
    private void ChartRetarget(bool rescale = false)
    {
        ReadOnlySpan<float> src = RangeValues(_stock, _stockRange);
        int oldN = _chartN, oldSlots = _chartSlots;
        int n = src.Length, slots = RangePoints[_stockRange];
        src.CopyTo(_chartTarget);
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (float v in src) { lo = MathF.Min(lo, v); hi = MathF.Max(hi, v); }
        if (_stockRange == 0) { lo = MathF.Min(lo, _prevClose[_stock]); hi = MathF.Max(hi, _prevClose[_stock]); }
        float pad = MathF.Max((hi - lo) * 0.12f, hi * 0.002f);
        _chartLoTo = lo - pad;
        _chartHiTo = hi + pad;
        if (oldN == 0)
        {
            // The first time: a flat line through the middle that rises into shape.
            _chartLo = _chartLoTo;
            _chartHi = _chartHiTo;
            _chartShow.AsSpan(0, n).Fill((lo + hi) / 2);
        }
        else if (n != oldN || slots != oldSlots)
        {
            _chartShow.AsSpan(0, oldN).CopyTo(_chartTmp);
            for (int j = 0; j < n; j++)
            {
                float at = j / (float)(slots - 1) * (oldSlots - 1);
                int i = (int)at;
                _chartShow[j] = i >= oldN - 1 ? _chartTmp[oldN - 1] : _chartTmp[i] + (_chartTmp[i + 1] - _chartTmp[i]) * (at - i);
            }
        }
        if (rescale && oldN != 0 && _chartHi > _chartLo)
        {
            float k = (_chartHiTo - _chartLoTo) / (_chartHi - _chartLo);
            for (int j = 0; j < n; j++) _chartShow[j] = _chartLoTo + (_chartShow[j] - _chartLo) * k;
            _chartLo = _chartLoTo;
            _chartHi = _chartHiTo;
        }
        _chartN = n;
        _chartSlots = slots;
        _chart.Slots = slots;
        if (!_chartMoving) _chartLast = _now;
        _chartMoving = true;
        // What's drawn now matches the points and the range set: nothing has eased yet.
        _chart.Set(_chartShow.AsSpan(0, n));
        _chart.SetRange(_chartLo, _chartHi);
    }

    // One frame of the ease: every point and both ends of the range close most of the way in a fifth of a second.
    private void ChartStep(double now)
    {
        float dt = (float)Math.Clamp(now - _chartLast, 0, 0.05);
        _chartLast = now;
        float k = 1 - MathF.Exp(-dt * 14), eps = (_chartHiTo - _chartLoTo) * 0.0004f;
        bool moving = false;
        for (int j = 0; j < _chartN; j++) Ease(ref _chartShow[j], _chartTarget[j]);
        Ease(ref _chartLo, _chartLoTo);
        Ease(ref _chartHi, _chartHiTo);
        _chart.Set(_chartShow.AsSpan(0, _chartN));
        _chart.SetRange(_chartLo, _chartHi);
        _chartMoving = moving;

        void Ease(ref float v, float to)
        {
            float d = to - v;
            if (MathF.Abs(d) <= eps) v = to;
            else { v += d * k; moving = true; }
        }
    }

    private double StocksNextTick()
    {
        if (_page != Page.Stocks || _stockHist == null) return double.PositiveInfinity;
        double next = Math.Min(_stockNext, _flashOff);
        return _chartMoving ? Math.Min(next, _chartLast + 1.0 / 120) : next;
    }

    private void StocksTick(double now)
    {
        if (_page != Page.Stocks || _stockHist == null) return;
        _now = now;
        if (now >= _flashOff)
        {
            Array.Clear(_flash);
            _flashOff = double.PositiveInfinity;
        }
        if (now >= _stockNext)
        {
            if (_stockNext == 0) _slotNext = now + SlotSeconds;
            _stockNext = now + StockTick;
            bool newBar = now >= _slotNext;
            if (newBar)
            {
                _slotNext = now + SlotSeconds;
                if (_dayCount == DaySlots)
                {
                    // The close: tomorrow opens from today's last price.
                    CloseDay();
                    Span<float> close = stackalloc float[8];
                    for (int s = 0; s < 8; s++) close[s] = Price(s);
                    NewDay(close, 1);
                }
                else
                {
                    for (int s = 0; s < 8; s++) _day[s][_dayCount] = _day[s][_dayCount - 1];
                    _dayCount++;
                }
            }
            // Most stocks trade in a second; each that does moves a little and flashes its price.
            for (int s = 0; s < 8; s++)
            {
                if (Gauss() < -0.5f) continue;
                float vol = StockVol[s] / MathF.Sqrt(DaySlots * (float)(SlotSeconds / StockTick));
                _mom[s] = 0.55f * _mom[s] + 0.45f * vol * Gauss();
                float before = Price(s), after = MathF.Max(0.5f, before * (1 + StockDrift[s] / 500 + _mom[s]));
                after = MathF.Round(after * 100) / 100;
                if (after == before) continue;
                _day[s][_dayCount - 1] = after;
                _flash[s] = (sbyte)(after > before ? 1 : -1);
                _dayVolume[s] += StockDayVolume[s] / (DaySlots * 6) * (0.5f + MathF.Abs(Gauss()));
                _yearLow[s] = MathF.Min(_yearLow[s], after);
                _yearHigh[s] = MathF.Max(_yearHigh[s], after);
            }
            for (int s = 0; s < 8; s++) _spark[s].Set(_day[s].AsSpan(0, _dayCount));
            IndexUpdate();
            _flashOff = now + 0.45;
            FillOrders();
            ChartRetarget();
        }
        if (_chartMoving) ChartStep(now);
    }

    // Limit orders fill when the price reaches them: a buy at or under its limit, a sell at or over.
    private void FillOrders()
    {
        for (int o = 0; o < _openOrders; o++)
        {
            int s = _ordStock[o];
            double price = Price(s);
            bool fills = _ordSell[o] ? price >= _ordLimit[o] : price <= _ordLimit[o];
            if (!fills || !Trade(s, _ordQty[o], _ordSell[o], price)) continue;
            _toasts.Show(_ordSell[o] ? $"Filled: sold {_ordQty[o]} {StockSym[s]} at {price:N2}." : $"Filled: bought {_ordQty[o]} {StockSym[s]} at {price:N2}.",
                NoticeKind.Success, timeout: 4);
            RemoveOrder(o--);
        }
    }

    private void RemoveOrder(int o)
    {
        for (int i = o; i < _openOrders - 1; i++)
        {
            _ordStock[i] = _ordStock[i + 1];
            _ordQty[i] = _ordQty[i + 1];
            _ordSell[i] = _ordSell[i + 1];
            _ordLimit[i] = _ordLimit[i + 1];
        }
        _openOrders--;
    }

    // Buys or sells at a price: false when there isn't the money or the shares.
    private bool Trade(int s, int qty, bool sell, double price)
    {
        double total = qty * price;
        if (sell)
        {
            if (qty > _held[s]) return false;
            _held[s] -= qty;
            _cash += total;
            if (_held[s] == 0) _cost[s] = 0;
        }
        else
        {
            if (total > _cash) return false;
            _cost[s] = (_cost[s] * _held[s] + total) / (_held[s] + qty);
            _held[s] += qty;
            _cash -= total;
        }
        return true;
    }

    private double HoldingsValue()
    {
        double v = 0;
        for (int s = 0; s < 8; s++) v += _held[s] * (double)Price(s);
        return v;
    }

    private double HoldingsDayChange()
    {
        double v = 0;
        for (int s = 0; s < 8; s++) v += _held[s] * (double)DayChange(s);
        return v;
    }

    private static ColorF UpDown(Theme t, double change) => change >= 0 ? t.Success : t.Error;

    private void StocksPage(Ui<Msg> ui)
    {
        if (_stockHist == null) InitStocks();
        Theme t = ui.Theme;
        Header(ui, "SHOWCASE", "Stocks",
            "A trading app on a simulated market of made-up companies. Prices tick every second; the sparklines, the chart and your holdings follow. Pick a range and the line eases into it, hover the chart for the price at any time, and buy or sell at the market or with a limit that fills when the price gets there.");
        StockSummary(ui, 2, t);
        using (ui.Row().Key(3).FillWidth().Gap(20).AlignItems(Align.Stretch).Begin())
        {
            Watchlist(ui, 1, t);
            using (ui.Column().Key(2).Share().Gap(20).Begin())
            {
                ChartCard(ui, 1, t);
                // Side by side, or one above the other where the window is too narrow for both: wider than the
                // rest of the page needs, as the two share what the watchlist leaves.
                using (ui.Box().Key(2).Direction(ui.ByWidth(CardsSideBySide, Axis.Column, Axis.Row)).FillWidth().Gap(20).AlignItems(Align.Stretch).Begin())
                {
                    StatsCard(ui, 1, t);
                    TicketCard(ui, 2, t);
                }
            }
        }
        HoldingsCard(ui, 4, t);
        StockPreview(ui, t);
        if (_reviewOrder) ReviewDialog(ui, t);
    }

    // Portfolio, buying power and the market's clock.
    private void StockSummary(Ui<Msg> ui, int key, Theme t)
    {
        double value = HoldingsValue(), change = HoldingsDayChange(), before = value - change;
        int minutes = 570 + (_dayCount - 1) * 5;
        using (ui.Grid().Key(key).FillWidth().Columns(3).Gap(20).Begin())
        {
            using (SummaryTile(ui, 1, t, "Portfolio"))
            {
                ui.Text($"${_cash + value:N2}").Key(2).FontSize(28).Bold();
                ui.Text($"{(change >= 0 ? "+" : "−")}{Math.Abs(change):N2} ({(before > 0 ? change / before * 100 : 0):+0.00;−0.00}%) today").Key(3)
                    .FontSize(Look.Small).TextColor(UpDown(t, change)).Animate(t.Spring);
            }
            using (SummaryTile(ui, 2, t, "Buying power"))
            {
                ui.Text($"${_cash:N2}").Key(2).FontSize(28).Bold();
                ui.Text($"{_openOrders} open {(_openOrders == 1 ? "order" : "orders")}").Key(3).FontSize(Look.Small).TextColor(t.MutedText);
            }
            using (SummaryTile(ui, 3, t, "Market"))
            {
                using (ui.Row().Key(2).Gap(10).AlignItems(Align.Center).Begin())
                {
                    using (ui.Box().Key(1).Size(14, 14).Center().Role(Role.Decoration).Begin())
                    {
                        ui.Box().Key(1).Absolute(0, 0).Size(14, 14).Radius(7).Fill(t.Success.WithAlpha(0.25f));
                        ui.Box().Key(2).Absolute(3, 3).Size(8, 8).Radius(4).Fill(t.Success);
                    }
                    ui.Text($"Open · {minutes / 60}:{minutes % 60:00}").Key(2).FontSize(28).Bold();
                }
                ui.Text("Five minutes go by every six seconds").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
            }
        }
    }

    private static ChildScope<Msg> SummaryTile(Ui<Msg> ui, int key, Theme t, string title)
    {
        // A grid cell each (Stocks three across, RMM four or two): the tile fills it.
        ChildScope<Msg> tile = ui.Column().Key(key).FillWidth().Gap(6).Padding(20, 18).Radius(Look.CardRadius).Fill(t.Surface)
            .Border(1, t.Border).Role(Role.Group).Label(title).Begin();
        ui.Text(title).Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
        return tile;
    }

    // The watchlist: each stock with today's sparkline, its price and the day's change. Drag to reorder.
    private void Watchlist(Ui<Msg> ui, int key, Theme t)
    {
        int dragged = Drag.Active && !Drag.External && Drag.Payload >= StockPayload && Drag.Payload < StockPayload + 8 ? (int)(Drag.Payload - StockPayload) : -1;
        var drop = new Msg(Act.SkDrop);
        int gap = dragged < 0 ? -1 : ui.DropSlot(drop, Array.IndexOf(_watch, dragged));
        using (ui.Column().Key(key).Width(318).Gap(10).Padding(new Edges(10, 16, 10, 10)).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Begin())
        {
            using (ui.Row().Key(1).Padding(8, 0).AlignItems(Align.Center).Begin())
            {
                ui.Text("Watchlist").Key(1).FontSize(Look.Lead).Bold().Grow();
                ui.Text("8 stocks").Key(2).FontSize(Look.Caption).TextColor(t.MutedText);
            }
            using (ui.Column().Key(2).FillWidth().Gap(2).OnDrop(drop).Animate(t.Spring).Role(Role.List).Label("Watchlist").Begin())
                for (int v = 0, i = 0; v < 8; v++)
                {
                    if (v == gap)
                    {
                        ui.DropGap().Key(99).Radius(12);
                        continue;
                    }
                    if (_watch[i] == dragged) i++;
                    WatchRow(ui, t, _watch[i], i, false);
                    i++;
                }
            ui.Spacer().Key(3);
            MarketIndex(ui, 4, t);
        }
    }

    private void MarketIndex(Ui<Msg> ui, int key, Theme t)
    {
        float now = _indexDay[_dayCount - 1], change = now - 1000;
        ColorF tone = UpDown(t, change);
        using (ui.Column().Key(key).FillWidth().Gap(8).Padding(new Edges(8, 14, 8, 6)).Border(new Edges(0, 1, 0, 0), t.Border)
            .Role(Role.Group).Label("Market index").Begin())
        {
            using (ui.Row().Key(1).FillWidth().AlignItems(Align.End).Begin())
            {
                using (ui.Column().Key(1).Gap(2).Grow().Begin())
                {
                    ui.Text("Gallery 8 index").Key(1).FontSize(Look.Caption).Bold().TextColor(t.MutedText);
                    ui.Text($"{now:N2}").Key(2).FontSize(Look.Heading).Bold();
                }
                ui.Text($"{(change >= 0 ? "▲" : "▼")} {change / 10:+0.00;−0.00}%").Key(2).FontSize(Look.Small).Bold().TextColor(tone)
                    .Padding(new Edges(0, 0, 0, 3)).Animate(t.Spring);
            }
            ui.Plot(_index, 1.75f, t.IsDark ? 0.3f : 0.2f).Key(2).FillWidth().Height(64).TextColor(tone).Animate(t.Spring).Label("Gallery 8 index today");
        }
    }

    private void WatchRow(Ui<Msg> ui, Theme t, int s, int at, bool preview)
    {
        bool on = s == _stock;
        float change = DayChange(s);
        ColorF tone = UpDown(t, change);
        Element<Msg> row = preview
            ? ui.Row().Key(1).Size(Drag.SourceSize.X, Drag.SourceSize.Y).Fill(t.RaisedSurface).Lifted()
            : ui.Row().Key(StockRowKey[s]).FillWidth().Fill(on ? t.Accent.WithAlpha(t.IsDark ? 0.16f : 0.10f) : ColorF.Transparent)
                .HoverFill(on ? t.Accent.WithAlpha(t.IsDark ? 0.20f : 0.13f) : t.Hover).OnClick(new Msg(Act.SkSelect, s))
                .Draggable(StockPayload + s, DragAxis.Vertical).OnKey(_stockKey, new Msg(Act.SkKey, at)).Focusable()
                .Role(Role.Option, on).Label(StockName[s]).Animate(t.Spring);
        using (row.Height(60).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(12).Morph(9600 + s).Begin())
        {
            using (ui.Column().Key(1).Share().Gap(2).Begin())
            {
                ui.Text(StockSym[s]).Key(1).Bold();
                ui.Text(StockName[s]).Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis();
            }
            ui.Plot(_spark[s], 1.5f, 0.22f).Key(2).Size(64, 28).TextColor(tone).Animate(t.Spring).Label(StockSparkLabel[s]);
            using (ui.Column().Key(3).Width(78).Gap(3).AlignItems(Align.End).Begin())
            {
                sbyte flash = preview ? (sbyte)0 : _flash[s];
                ui.Text($"{Price(s):N2}").Key(1).Bold().Padding(5, 1).Radius(5)
                    .Fill(flash == 0 ? tone.WithAlpha(0) : tone.WithAlpha(t.IsDark ? 0.28f : 0.18f)).Animate(t.Spring);
                ui.Text($"{change / _prevClose[s] * 100:+0.00;−0.00}%").Key(2).FontSize(Look.Caption).Bold().TextColor(t.OnAccent)
                    .Padding(6, 2).Radius(6).Fill(tone.ReadableOn(t.OnAccent)).Animate(t.Spring);
            }
        }
    }

    private void StockPreview(Ui<Msg> ui, Theme t)
    {
        if (!Drag.Active || Drag.External || Drag.Payload < StockPayload || Drag.Payload >= StockPayload + 8) return;
        int s = (int)(Drag.Payload - StockPayload);
        using (ui.DragPreview().Key(905).Begin())
            WatchRow(ui, t, s, 0, true);
    }

    // The chart: the price, the range, the line with the area under it, the price axis on the right and the times
    // under it. Hover for a crosshair and the price at that time.
    private void ChartCard(Ui<Msg> ui, int key, Theme t)
    {
        int s = _stock;
        float last = _chartTarget[_chartN - 1], baseline = RangeBase(s, _stockRange);
        bool hovering = _hover >= 0 && _hover < _chartN;
        float shown = hovering ? _chartTarget[_hover] : last, change = shown - baseline;
        ColorF tone = UpDown(t, last - baseline);
        using (ui.Column().Key(key).FillWidth().Gap(16).Padding(24).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(16).WrapItems().AlignItems(Align.Start).Begin())
            {
                using (ui.Column().Key(1).Gap(4).Grow().Begin())
                {
                    using (ui.Row().Key(1).Gap(10).AlignItems(Align.Center).Begin())
                    {
                        ColorF chip = t.Accent.WithAlpha(t.IsDark ? 0.18f : 0.10f);
                        ui.Text(StockSym[s]).Key(1).FontSize(Look.Caption).Bold().TextColor(t.Readable(t.Accent, chip)).Padding(8, 3).Radius(6).Fill(chip);
                        ui.Text(StockName[s]).Key(2).FontSize(Look.Lead).Bold().Ellipsis();
                    }
                    using (ui.Row().Key(2).Gap(12).AlignItems(Align.End).Begin())
                    {
                        ui.Text($"{shown:N2}").Key(1).FontSize(40).Bold();
                        ui.Text($"{(change >= 0 ? "▲" : "▼")} {Math.Abs(change):N2} ({change / baseline * 100:+0.00;−0.00}%)").Key(2)
                            .FontSize(Look.Lead).Bold().TextColor(UpDown(t, change)).Padding(new Edges(0, 0, 0, 8)).Animate(t.Spring);
                    }
                    if (hovering) HoverTime(ui, 3, t, _hover);
                    else ui.Text($"{StockSector[s]} · {RangeSpans[_stockRange]}").Key(3).FontSize(Look.Small).Wrap().TextColor(t.MutedText);
                }
                using (ui.Segmented().Key(2).Label("Range").Begin())
                    for (int r = 0; r < RangeNames.Length; r++)
                        ui.Segment(_stockRange == r, new Msg(Act.SkRange, r), RangeNames[r]).Key(r + 1).Tooltip(RangeLabels[r]);
            }

            // The grid, the dots and the crosshair follow the line exactly as it eases, so they snap rather than spring.
            float w = _chartW, plotW = MathF.Max(40, w - ChartGutter), h = ChartHeight;
            using (ui.Box().Key("stocks.chart").FillWidth().Height(h).OnResize(new Msg(Act.SkResize))
                .OnPointerMove(_chartPointer, new Msg(Act.SkHover)).Cursor(PointerCursor.Crosshair).Clip()
                .Snap().Begin())
            {
                // Price lines at round numbers, labelled on the right.
                // The lines are the ones the range eases to, placed where the eased range puts them, so they slide
                // with the line instead of jumping.
                float lo = _chartLo, hi = _chartHi, step = NiceStep((_chartHiTo - _chartLoTo) / 4);
                float hoverY = hovering ? (1 - _chart.YOf(_chartShow[_hover])) * h : float.NaN;
                float closeY = _stockRange == 0 ? (1 - (_prevClose[s] - lo) / (hi - lo)) * h : float.NaN;
                int k = 0;
                for (float v = MathF.Ceiling(_chartLoTo / step) * step; v < _chartHiTo && k < 8; v += step, k++)
                {
                    float y = (1 - (v - lo) / (hi - lo)) * h;
                    if (y < 9 || y > h - 9) continue;
                    ui.Box().Key(10 + k).Absolute(0, y).Size(plotW, 1).Fill(t.Border.WithAlpha(0.7f)).Role(Role.Decoration);
                    ui.Text($"{v:N2}").Key(20 + k).Absolute(plotW + 10, y - 9).FontSize(Look.Caption).TextColor(t.MutedText)
                        .Opacity(MathF.Abs(y - hoverY) < 20 || MathF.Abs(y - closeY) < 18 ? 0 : 1).Role(Role.Decoration);
                }
                if (_stockRange == 0)
                {
                    // Yesterday's close, dashed.
                    float y = (1 - (_prevClose[s] - lo) / (hi - lo)) * h;
                    ui.Box().Key(30).Absolute(0, y).Size(plotW, 1).Border(new Edges(0, 1, 0, 0), t.MutedText.WithAlpha(0.8f))
                        .BorderLine(BorderLine.Dashed).Role(Role.Decoration);
                    ui.Text($"{_prevClose[s]:N2}").Key(31).Absolute(plotW + 4, y - 11).FontSize(Look.Caption).Bold().TextColor(t.MutedText)
                        .Opacity(MathF.Abs(y - hoverY) < 22 ? 0 : 1)
                        .Padding(6, 3).Radius(5).Fill(t.Surface).Border(1, t.MutedText.WithAlpha(0.6f)).Tooltip("Previous close").Role(Role.Decoration);
                }
                ui.Plot(_chart, 2.25f, t.IsDark ? 0.32f : 0.22f).Key(1).Absolute(0, 0).Size(plotW, h).TextColor(tone).Animate(t.Spring)
                    .Label(StockChartLabel[s]);
                if (!hovering)
                {
                    // Now: a dot at the end of the line.
                    float x = _chart.XOf(_chartN - 1) * plotW, y = (1 - _chart.YOf(_chartShow[_chartN - 1])) * h;
                    ui.Box().Key(32).Absolute(x - 10, y - 10).Size(20, 20).Radius(10).Fill(tone.WithAlpha(0.2f)).Role(Role.Decoration);
                    ui.Box().Key(33).Absolute(x - 4, y - 4).Size(8, 8).Radius(4).Fill(tone).Role(Role.Decoration);
                }
                if (hovering)
                {
                    float x = _chart.XOf(_hover) * plotW, y = (1 - _chart.YOf(_chartShow[_hover])) * h;
                    ui.Box().Key(40).Absolute(x, 0).Size(1, h).Fill(t.Text.WithAlpha(0.35f)).Role(Role.Decoration);
                    ui.Box().Key(41).Absolute(0, y).Size(plotW, 1).Fill(t.Text.WithAlpha(0.18f)).Role(Role.Decoration);
                    ui.Box().Key(42).Absolute(x - 6, y - 6).Size(12, 12).Radius(6).Fill(t.Surface).Border(3, tone).Role(Role.Decoration);
                    ui.Text($"{_chartShow[_hover]:N2}").Key(43).Absolute(plotW + 4, y - 11).FontSize(Look.Caption).Bold().TextColor(t.OnAccent)
                        .Padding(6, 3).Radius(5).Fill(tone).Role(Role.Decoration);
                }
            }
            // Times along the bottom.
            using (ui.Box().Key(3).FillWidth().Height(16).Snap().Role(Role.Decoration).Begin())
            {
                (int At, string Text)[] axis = _axis[_stockRange];
                int slots = RangePoints[_stockRange];
                for (int i = 0; i < axis.Length; i++)
                    ui.Text(axis[i].Text).Key(i + 1).Absolute(axis[i].At / (float)(slots - 1) * plotW - 16, 0).FontSize(Look.Caption)
                        .TextColor(t.MutedText);
            }
        }
    }

    private void HoverTime(Ui<Msg> ui, int key, Theme t, int i)
    {
        Element<Msg> e;
        switch (_stockRange)
        {
            case 0:
                int m = 570 + i * 5;
                e = ui.Text($"Today, {m / 60}:{m % 60:00}");
                break;
            case 1 or 2 when i < _chartN - 1:
                int perDay = RangePerDay[_stockRange], day = 252 - RangeDays[_stockRange] + i / perDay;
                int at = 570 + i % perDay * (DaySlots + perDay - 1) / perDay * 5;
                e = day == 251 ? ui.Text($"Today, {at / 60}:{at % 60:00}") : ui.Text($"{_tradeDays[day]:ddd d MMM}, {at / 60}:{at % 60:00}");
                break;
            case 3 or 4 when i < _chartN - 1: e = ui.Text($"{_tradeDays[252 - RangeDays[_stockRange] + i]:ddd d MMM yyyy}"); break;
            default:
                int now = 570 + (_dayCount - 1) * 5;
                e = ui.Text($"Now, {now / 60}:{now % 60:00}");
                break;
        }
        e.Key(key).FontSize(Look.Small).TextColor(t.MutedText);
    }

    private static float NiceStep(float raw)
    {
        if (raw <= 0) return 1;
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(raw))), f = raw / mag;
        return mag * (f < 1.5f ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10);
    }

    // The day in numbers, and where the price is in its year.
    // The stats and order cards: half the row each where they sit side by side, the full width stacked.
    private static Element<Msg> HalfOrFull(Ui<Msg> ui, Element<Msg> card) => ui.Below(CardsSideBySide) ? card.FillWidth() : card.Share();

    private void StatsCard(Ui<Msg> ui, int key, Theme t)
    {
        int s = _stock;
        float price = Price(s);
        using (HalfOrFull(ui, ui.Column().Key(key)).Gap(14).Padding(24).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border).Begin())
        {
            ui.Text("Key stats").Key(1).FontSize(Look.Lead).Bold();
            using (ui.Grid().Key(2).Columns(2).Gap(10).FillWidth().Begin())
            {
                using (Stat(ui, 1, t, "Open")) ui.Text($"{DayOpen(s):N2}").Key(2).Bold();
                using (Stat(ui, 2, t, "Prev close")) ui.Text($"{_prevClose[s]:N2}").Key(2).Bold();
                using (Stat(ui, 3, t, "Day high")) ui.Text($"{DayHigh(s):N2}").Key(2).Bold();
                using (Stat(ui, 4, t, "Day low")) ui.Text($"{DayLow(s):N2}").Key(2).Bold();
                using (Stat(ui, 5, t, "Volume")) ui.Text($"{_dayVolume[s]:0.0}M").Key(2).Bold();
                using (Stat(ui, 6, t, "Market cap")) ui.Text($"{price * StockBillions[s]:N1}B").Key(2).Bold();
                using (Stat(ui, 7, t, "P/E")) (StockEarnings[s] > 0 ? ui.Text($"{price / StockEarnings[s]:0.0}") : ui.Text("—")).Key(2).Bold();
                using (Stat(ui, 8, t, "You hold")) ui.Text($"{_held[s]} shares").Key(2).Bold();
            }
            float lo = _yearLow[s], hi = _yearHigh[s], at = hi > lo ? (price - lo) / (hi - lo) : 0.5f;
            using (ui.Column().Key(3).FillWidth().Gap(8).Role(Role.Group).Label("52-week range").Begin())
            {
                using (ui.Row().Key(1).FillWidth().Begin())
                {
                    ui.Text("52-week range").Key(1).FontSize(Look.Small).TextColor(t.MutedText).Grow();
                    ui.Text($"{lo:N2} – {hi:N2}").Key(2).FontSize(Look.Small);
                }
                using (ui.Box().Key(2).FillWidth().Height(12).Begin())
                {
                    ui.Box().Key(1).Absolute(0, 4).FillWidth().Height(4).Radius(2).LinearGradient(t.Error.WithAlpha(0.7f), t.Success.WithAlpha(0.7f), 90)
                        .Role(Role.Decoration);
                    ui.Box().Key(2).Absolute(at * ((_chartW + 48 - 20) / 2 - 48 - 4), 0).Size(4, 12).Radius(2).Fill(t.Text).Animate(t.Spring).Role(Role.Decoration);
                }
            }
        }
    }

    // A stat's name over its value: the value goes in the scope.
    private static ChildScope<Msg> Stat(Ui<Msg> ui, int key, Theme t, string name)
    {
        ChildScope<Msg> cell = ui.Column().Key(key).Gap(3).Begin();
        ui.Text(name).Key(1).FontSize(Look.Small).TextColor(t.MutedText);
        return cell;
    }

    // Buy or sell: at the market now, or a limit that waits for its price.
    private void TicketCard(Ui<Msg> ui, int key, Theme t)
    {
        int s = _stock;
        double price = Price(s), at = _limitOrder ? _orderLimit.Value : price;
        int qty = (int)_orderShares.Value;
        double total = qty * at;
        bool can = _sell ? qty <= _held[s] : total <= _cash;
        using (HalfOrFull(ui, ui.Column().Key(key)).Gap(14).Padding(24).Radius(Look.CardRadius).Fill(t.Surface).Border(1, t.Border)
            .Role(Role.Group).Label("Order").Begin())
        {
            using (ui.Row().Key(1).FillWidth().Gap(12).AlignItems(Align.Center).Begin())
            {
                ui.Text($"Trade {StockSym[s]}").Key(1).FontSize(Look.Lead).Bold().Grow();
                using (ui.Segmented().Key(2).Label("Side").Begin())
                {
                    ui.Segment(!_sell, new Msg(Act.SkSide, 0), "Buy").Key(1);
                    ui.Segment(_sell, new Msg(Act.SkSide, 1), "Sell").Key(2);
                }
            }
            using (ui.Row().Key(2).FillWidth().Gap(12).AlignItems(Align.End).WrapItems().Begin())
            {
                using (ui.Column().Key(1).Gap(6).Begin())
                {
                    ui.Text("Shares").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                    ui.NumberField(_orderShares, new Msg(Act.SkShares)).Key(2).Width(110).Label("Shares");
                }
                using (ui.Column().Key(2).Gap(6).Begin())
                {
                    ui.Text("Order type").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                    using (ui.Segmented().Key(2).Label("Order type").Begin())
                    {
                        ui.Segment(!_limitOrder, new Msg(Act.SkType, 0), "Market").Key(1);
                        ui.Segment(_limitOrder, new Msg(Act.SkType, 1), "Limit").Key(2);
                    }
                }
            }
            if (_limitOrder)
                using (ui.Column().Key(3).Gap(6).Begin())
                {
                    ui.Text(_sell ? "Sell at or above" : "Buy at or below").Key(1).FontSize(Look.Small).TextColor(t.MutedText);
                    ui.NumberField(_orderLimit, new Msg(Act.SkLimit)).Key(2).Width(140).Label("Limit price");
                }
            using (ui.Column().Key(4).FillWidth().Gap(6).Padding(new Edges(0, 4, 0, 0)).Begin())
            {
                using (TicketLine(ui, 1, t, "Market price")) (ui.Text($"{price:N2}")).Key(2).FontSize(Look.Small).Bold();
                using (TicketLine(ui, 2, t, _sell ? "Estimated proceeds" : "Estimated cost")) (ui.Text($"${total:N2}")).Key(2).FontSize(Look.Small).Bold();
                if (_sell) using (TicketLine(ui, 3, t, "You hold")) (ui.Text($"{_held[s]} shares")).Key(2).FontSize(Look.Small).Bold();
                else using (TicketLine(ui, 3, t, "Buying power")) (ui.Text($"${_cash:N2}")).Key(2).FontSize(Look.Small).Bold();
            }
            if (!can)
                ui.Text(_sell ? "You don't hold that many shares." : "That's more than your buying power.").Key(5).FontSize(Look.Small)
                    .TextColor(t.Error);
            ui.Button(new Msg(Act.SkReview), _sell ? "Review sale" : "Review purchase", ButtonKind.Primary).Key(6).FillWidth().Disabled(!can || qty < 1);
            if (_openOrders > 0)
                using (ui.Column().Key(7).FillWidth().Gap(6).Role(Role.List).Label("Open orders").Begin())
                {
                    ui.Text("Open orders").Key(100).FontSize(Look.Small).Bold().TextColor(t.MutedText);
                    for (int o = 0; o < _openOrders; o++)
                        using (ui.Row().Key(o + 1).FillWidth().Gap(8).AlignItems(Align.Center).Padding(10, 6).Radius(8).Fill(t.Hover).Role(Role.ListItem)
                            .Label("Open order").Begin())
                        {
                            ui.Text($"{(_ordSell[o] ? "Sell" : "Buy")} {_ordQty[o]} {StockSym[_ordStock[o]]} at {_ordLimit[o]:N2}").Key(1)
                                .FontSize(Look.Small).Grow();
                            ui.Button(new Msg(Act.SkCancelOrder, o), "Cancel").Key(2);
                        }
                }
        }
    }

    // A name on the left and its value on the right: the value goes in the scope.
    private static ChildScope<Msg> TicketLine(Ui<Msg> ui, int key, Theme t, string name)
    {
        ChildScope<Msg> line = ui.Row().Key(key).FillWidth().Begin();
        ui.Text(name).Key(1).FontSize(Look.Small).TextColor(t.MutedText).Grow();
        return line;
    }

    private void ReviewDialog(Ui<Msg> ui, Theme t)
    {
        int s = _stock, qty = (int)_orderShares.Value;
        double at = _limitOrder ? _orderLimit.Value : Price(s);
        using (ui.Dialog().Key(906).OnDismiss(new Msg(Act.SkReviewClose)).LabelledBy("gpu-cs.dialog.title").Width(420).Begin())
        {
            ui.DialogTitle(_sell ? "Review your sale" : "Review your purchase");
            using (ui.Column().Key(2).FillWidth().Gap(8).Begin())
            {
                using (TicketLine(ui, 1, t, "Stock")) (ui.Text($"{StockSym[s]} · {StockName[s]}")).Key(2).FontSize(Look.Small).Bold();
                using (TicketLine(ui, 2, t, _sell ? "Sell" : "Buy")) (ui.Text($"{qty} shares")).Key(2).FontSize(Look.Small).Bold();
                using (TicketLine(ui, 3, t, "Order")) (_limitOrder ? ui.Text($"Limit at {at:N2}") : ui.Text($"Market, about {at:N2}")).Key(2).FontSize(Look.Small).Bold();
                using (TicketLine(ui, 4, t, _sell ? "You get about" : "You pay about")) (ui.Text($"${qty * at:N2}")).Key(2).FontSize(Look.Small).Bold();
            }
            ui.Text(_limitOrder ? "It waits until the price gets there, and fills then." : "It fills now, at the price when you place it.")
                .Key(3).FontSize(Look.Small).TextColor(t.MutedText).Wrap();
            using (ui.Row().Key(4).Gap(8).Justify(Justify.End).FillWidth().Begin())
            {
                ui.Button(new Msg(Act.SkReviewClose), "Cancel").Key(1);
                ui.Button(new Msg(Act.SkPlace), _sell ? "Place sale" : "Place purchase", ButtonKind.Primary).Key(2).Default();
            }
        }
    }

    // What you hold, worth what, and how it has done today and since you bought it.
    private static readonly string[] HoldingHeads = ["Stock", "Shares", "Avg cost", "Price", "Value", "Today", "Return"];

    private void HoldingsCard(Ui<Msg> ui, int key, Theme t)
    {
        using (Card(ui, key, "Holdings", "Click a row to chart it. Values move with the price."))
        using (ui.Column().Key(1).FillWidth().Gap(2).Role(Role.Table).Label("Holdings").Begin())
        {
            using (ui.Row().Key(1).FillWidth().Padding(12, 6).Begin())
                for (int c = 0; c < HoldingHeads.Length; c++)
                    ui.Text(HoldingHeads[c]).Key(c + 1).Share().FontSize(Look.Caption).Bold().TextColor(t.MutedText)
                        .TextAlign(c == 0 ? TextAlign.Start : TextAlign.End);
            int shown = 0;
            for (int s = 0; s < 8; s++)
            {
                if (_held[s] == 0) continue;
                shown++;
                double price = Price(s), value = _held[s] * price, day = _held[s] * (double)DayChange(s), ret = value - _held[s] * _cost[s];
                using (ui.Row().Key(10 + s).FillWidth().Padding(12, 10).Radius(10).AlignItems(Align.Center)
                    .Fill(s == _stock ? t.Accent.WithAlpha(t.IsDark ? 0.12f : 0.07f) : ColorF.Transparent).HoverFill(t.Hover)
                    .OnClick(new Msg(Act.SkSelect, s)).Role(Role.TableRow).Label(StockName[s]).Begin())
                {
                    using (ui.Row().Key(1).Share().Gap(8).AlignItems(Align.Center).Begin())
                    {
                        ui.Text(StockSym[s]).Key(1).Bold();
                        ui.Text(StockName[s]).Key(2).FontSize(Look.Caption).TextColor(t.MutedText).Ellipsis();
                    }
                    HoldingCell(ui, 2, ui.Text($"{_held[s]}"));
                    HoldingCell(ui, 3, ui.Text($"{_cost[s]:N2}"));
                    HoldingCell(ui, 4, ui.Text($"{price:N2}"));
                    HoldingCell(ui, 5, ui.Text($"{value:N2}")).Bold();
                    HoldingCell(ui, 6, ui.Text($"{day:+#,0.00;−#,0.00}")).TextColor(UpDown(t, day)).Animate(t.Spring);
                    HoldingCell(ui, 7, ui.Text($"{ret:+#,0.00;−#,0.00}")).TextColor(UpDown(t, ret)).Animate(t.Spring);
                }
            }
            if (shown == 0)
                ui.Text("Nothing yet. Buy a stock and it shows here.").Key(99).FontSize(Look.Small).TextColor(t.MutedText).Padding(12, 10);
        }
    }

    private static Element<Msg> HoldingCell(Ui<Msg> ui, int key, Element<Msg> text) =>
        text.Key(key).Share().TextAlign(TextAlign.End);

    private void UpdateStocks(UiContext ctx, Msg msg)
    {
        switch (msg.Action)
        {
            case Act.SkSelect:
                if (msg.Id == _stock) break;
                _stock = msg.Id;
                _hover = -1;
                if (!_limitOrder) _orderLimit.Set(Math.Round(Price(_stock), 1));
                _now = ctx.Now;
                ChartRetarget(rescale: true);
                break;
            case Act.SkRange:
                if (msg.Id == _stockRange) break;
                _stockRange = msg.Id;
                _hover = -1;
                _now = ctx.Now;
                ChartRetarget();
                break;
            case Act.SkResize:
                if (Tree.TryGetLaidOutBounds("stocks.chart", out RectF chart)) _chartW = chart.Width;
                break;
            case Act.SkHover:
                _hover = _chartPointer.Inside && _chartPointer.Point.X < _chartW - ChartGutter
                    ? _chart.IndexAt(_chartPointer.Point.X / MathF.Max(1, _chartW - ChartGutter)) : -1;
                break;
            case Act.SkDrop when Drag.Slot >= 0:
                int dragged = (int)(Drag.Payload - StockPayload);
                Reorder.Move(_watch.AsSpan(), Array.IndexOf(_watch, dragged), Drag.Slot);
                _stockMoved = dragged;
                break;
            case Act.SkKey:
                StockKey(ctx, msg.Id);
                break;
            case Act.SkSide: _sell = msg.Id == 1; break;
            case Act.SkType:
                _limitOrder = msg.Id == 1;
                if (_limitOrder) _orderLimit.Set(Math.Round(Price(_stock), 1));
                break;
            case Act.SkShares: case Act.SkLimit: break;
            case Act.SkReview: _reviewOrder = true; break;
            case Act.SkReviewClose: _reviewOrder = false; break;
            case Act.SkPlace:
            {
                _reviewOrder = false;
                int s = _stock, qty = (int)_orderShares.Value;
                if (_limitOrder)
                {
                    if (_openOrders == StockOrders) { _toasts.Show("Eight orders are open; cancel one first.", NoticeKind.Warning, timeout: 4); break; }
                    _ordStock[_openOrders] = s;
                    _ordQty[_openOrders] = qty;
                    _ordSell[_openOrders] = _sell;
                    _ordLimit[_openOrders] = _orderLimit.Value;
                    _openOrders++;
                    _toasts.Show(_sell ? $"Order placed: sell {qty} {StockSym[s]} at {_orderLimit.Value:N2} or more." : $"Order placed: buy {qty} {StockSym[s]} at {_orderLimit.Value:N2} or less.",
                        NoticeKind.Info, timeout: 4);
                    FillOrders();
                }
                else
                {
                    double price = Price(s);
                    if (Trade(s, qty, _sell, price))
                        _toasts.Show(_sell ? $"Sold {qty} {StockSym[s]} at {price:N2}." : $"Bought {qty} {StockSym[s]} at {price:N2}.", NoticeKind.Success, timeout: 4);
                    else _toasts.Show(_sell ? "You don't hold that many shares." : "That's more than your buying power.", NoticeKind.Warning, timeout: 4);
                }
                break;
            }
            case Act.SkCancelOrder:
                if (msg.Id < _openOrders)
                {
                    _toasts.Show($"Cancelled: {(_ordSell[msg.Id] ? "sell" : "buy")} {_ordQty[msg.Id]} {StockSym[_ordStock[msg.Id]]}.", NoticeKind.Info, timeout: 3);
                    RemoveOrder(msg.Id);
                }
                break;
        }
    }

    // Up and Down pick the stock above or below; Alt+Up and Alt+Down move it in the list.
    private void StockKey(UiContext ctx, int at)
    {
        int step = _stockKey.Is(Keys.Up) || _stockKey.Is(Keys.Up, KeyModifiers.Alt) ? -1
            : _stockKey.Is(Keys.Down) || _stockKey.Is(Keys.Down, KeyModifiers.Alt) ? 1 : 0;
        if (step == 0 || at + step < 0 || at + step >= 8) { _stockKey.Handled = step != 0; return; }
        int s = _watch[at];
        if (_stockKey.Modifiers == KeyModifiers.Alt)
        {
            Reorder.Move(_watch.AsSpan(), at, at + step);
            _stockMoved = s;
        }
        else
        {
            s = _watch[at + step];
            if (s != _stock)
            {
                _stock = s;
                _hover = -1;
                _now = ctx.Now;
                ChartRetarget(rescale: true);
            }
        }
        Tree.FocusKeyed(StockRowKey[s], ctx.Now);
    }
}
