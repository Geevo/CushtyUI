// Stocks: a trading app on a simulated market of made-up companies. Prices tick every second and the watchlist's
// sparklines, the chart and the holdings follow. The chart switches between a day, five days, a month, six months
// and a year, the line easing from one to the next; hover it for the price at any time. Buy and sell at the market
// or with a limit that fills when the price gets there. The watchlist reorders by drag, or Alt and the arrows.

using GpuCs;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;

public sealed partial class StocksPage : GalleryView
{
    private const int StockCount = 8;
    private const int RowPayload = 7000;    // a watchlist row's drag payload is this + its stock
    private const int RowMorph = 9600;      // a watchlist row's morph id is this + its stock, its drag preview's too
    // A day is 9:30 to 16:00 in five-minute bars, one bar every six seconds here, so a day goes by in under eight
    // minutes.
    private const int DaySlots = 79;
    private const int OpenMinutes = 570;    // 9:30, in minutes from midnight
    private const int YearDays = 252;       // trading days in a year
    private const int ChartMax = 256;       // the most points a chart range has
    private const int MaxOrders = 8;        // the most limit orders open at once
    private const double TradeSeconds = 1.0; // seconds from one trade to the next
    private const double SlotSeconds = 6;   // seconds a five-minute bar takes
    private const float ChartHeight = 300;
    private const float ChartGutter = 64;   // the price labels' column right of the plot
    private const float CardsSideBySide = 1300; // the stats and order cards share a row from this window width

    private static readonly string[] Symbols = ["NOVA", "PLSM", "QNTA", "HLX", "MERI", "KITE", "TIDE", "ORBT"];
    private static readonly string[] Names =
    [
        "Novagen Labs", "Plasma Semiconductor", "Quanta Cloud", "Helix Robotics",
        "Meridian Bank", "Kite Energy", "Tidewater Foods", "Orbital Freight",
    ];
    private static readonly string[] Sectors =
    [
        "Health care", "Semiconductors", "Software", "Industrials",
        "Financials", "Energy", "Consumer staples", "Transport",
    ];
    private static readonly string[] RowKeys =
        ["stock.0", "stock.1", "stock.2", "stock.3", "stock.4", "stock.5", "stock.6", "stock.7"];
    private static readonly string[] ChartLabels =
    [
        "Novagen Labs price chart", "Plasma Semiconductor price chart",
        "Quanta Cloud price chart", "Helix Robotics price chart",
        "Meridian Bank price chart", "Kite Energy price chart",
        "Tidewater Foods price chart", "Orbital Freight price chart",
    ];
    private static readonly string[] SparkLabels =
    [
        "NOVA today", "PLSM today", "QNTA today", "HLX today", "MERI today", "KITE today", "TIDE today", "ORBT today",
    ];
    private static readonly float[] StartPrices = [182.40f, 318.65f, 146.88f, 64.15f, 97.30f, 41.92f, 52.07f, 23.80f];
    // A day's swing.
    private static readonly float[] Volatility = [0.016f, 0.026f, 0.021f, 0.019f, 0.011f, 0.018f, 0.009f, 0.028f];
    // A day's trend.
    private static readonly float[] Drift =
        [0.0009f, 0.0016f, 0.0007f, 0.0004f, 0.0003f, -0.0004f, 0.0001f, -0.0008f];
    // Shares out, in billions.
    private static readonly float[] BillionsOfShares = [1.42f, 2.86f, 0.94f, 0.61f, 1.18f, 2.05f, 0.88f, 0.47f];
    // Earnings a share, a year.
    private static readonly float[] Earnings = [6.10f, 7.95f, 2.38f, 2.71f, 8.86f, 3.92f, 2.64f, -0.85f];
    // Shares traded in a day, in millions.
    private static readonly float[] DayVolumes = [21.4f, 48.2f, 17.9f, 9.6f, 12.3f, 30.8f, 6.1f, 14.7f];

    private static readonly string[] RangeNames = ["1D", "5D", "1M", "6M", "1Y"];
    private static readonly string[] RangeSpans =
        ["Today", "Past five days", "Past month", "Past six months", "Past year"];
    // Each range is so many trading days to today, at so many points a day: 1D is today's five-minute bars.
    private static readonly int[] RangePoints = [DaySlots, 65, 88, 126, 252];
    private static readonly int[] RangeDays = [1, 5, 22, 126, 252];
    private static readonly int[] RangePerDay = [DaySlots, 13, 4, 1, 1];
    private static readonly string[] RangeLabels =
    [
        "Show today", "Show the past five days", "Show the past month", "Show the past six months",
        "Show the past year",
    ];

    private readonly ToastState _toasts;
    private readonly DragState _drag;
    private readonly float[][][] _history; // [stock][range - 1][point]
    private readonly float[][] _day = new float[StockCount][];  // each stock's bars today
    private readonly float[] _prevClose = new float[StockCount];
    private readonly float[] _dayVolume = new float[StockCount];
    private readonly float[] _yearLow = new float[StockCount];
    private readonly float[] _yearHigh = new float[StockCount];
    private readonly PlotSeries[] _spark = new PlotSeries[StockCount];
    private readonly sbyte[] _flash = new sbyte[StockCount];   // 1 or -1 while a price flashes up or down
    private readonly float[] _momentum = new float[StockCount];
    private readonly float[] _indexDay = new float[DaySlots];
    private readonly PlotSeries _index = new(DaySlots);
    private readonly int[] _watch = [0, 1, 2, 3, 4, 5, 6, 7];  // the stocks in watchlist order
    private int _dayCount;              // today's bars so far
    private int _stock;                 // the stock charted
    private int _range;                 // the range charted, an index into RangeNames
    private int _hover = -1;            // the chart point under the pointer, or -1
    private uint _random = 0x9E3779B9;  // the xorshift's state: any seed but 0
    private double _nextTrade;          // when the next trade is
    private double _nextBar;            // when the next bar starts
    private double _flashOff = double.PositiveInfinity;
    private DateTime[] _tradeDays = [];
    private (int At, string Text)[][] _axis = [];

    // The chart: what it shows now, eased towards what it should show.
    private readonly PlotSeries _chart = new(ChartMax);
    private readonly float[] _chartShow = new float[ChartMax];
    private readonly float[] _chartTarget = new float[ChartMax];
    private readonly float[] _chartScratch = new float[ChartMax];
    private int _chartCount;
    private int _chartSlots = 2;
    private float _chartLo;
    private float _chartHi;
    private float _chartLoTo;
    private float _chartHiTo;
    private bool _chartMoving;
    private double _chartLast;
    private float _chartW = 600;
    private readonly PointerState _chartPointer = new();

    // The ticket, the money and the orders waiting for their price.
    private bool _sell;
    private bool _limitOrder;
    private bool _reviewOrder;
    private readonly NumberState _orderShares = new(10, 1, 100_000, 1, 0);
    private readonly NumberState _orderLimit = new(180, 0.01, 100_000, 0.05, 2);
    private double _cash = 25_000;
    private readonly int[] _held = new int[StockCount];
    private readonly double[] _cost = new double[StockCount];
    private readonly int[] _ordStock = new int[MaxOrders];
    private readonly int[] _ordQty = new int[MaxOrders];
    private readonly bool[] _ordSell = new bool[MaxOrders];
    private readonly double[] _ordLimit = new double[MaxOrders];
    private int _openOrders;

    // A random number from the normal distribution, mean 0 and deviation 1.
    private float Gauss()
    {
        // Box-Muller from a xorshift: the same market every run. radial is in (0, 1], never 0 for the log;
        // angular in [0, 1).
        float radial = (Next() + 1) / 4294967297f;
        float angular = Next() / 4294967296f;
        return MathF.Sqrt(-2 * MathF.Log(radial)) * MathF.Cos(2 * MathF.PI * angular);

        uint Next()
        {
            uint x = _random;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return _random = x;
        }
    }

    // The market's past year, today so far, and what's held to begin with.
    public StocksPage(ToastState toasts, DragState drag)
    {
        _toasts = toasts;
        _drag = drag;
        // The trading days of the past year, oldest first, up to today, Monday 16 November 2026.
        _tradeDays = new DateTime[YearDays];
        DateTime day = new(2026, 11, 16);
        for (int i = YearDays - 1; i >= 0; day = day.AddDays(-1))
        {
            if (day.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                _tradeDays[i--] = day;
            }
        }

        _history = new float[StockCount][][];
        for (int stock = 0; stock < StockCount; stock++)
        {
            // Each range's days before today: a walk back from yesterday's close, in that range's steps.
            _history[stock] = new float[RangeNames.Length - 1][];
            for (int range = 1; range < RangeNames.Length; range++)
            {
                int perDay = RangePerDay[range];
                int count = (RangeDays[range] - 1) * perDay;
                float vol = Volatility[stock] / MathF.Sqrt(perDay);
                float drift = Drift[stock] / perDay;
                var history = new float[count];
                history[count - 1] = StartPrices[stock];
                for (int i = count - 1; i > 0; i--)
                {
                    history[i - 1] = history[i] / (1 + drift + (vol * Gauss()));
                }

                _history[stock][range - 1] = history;
            }

            // The year's low and high, from the year's range.
            float low = float.MaxValue;
            float high = float.MinValue;
            foreach (float price in _history[stock][3])
            {
                low = MathF.Min(low, price);
                high = MathF.Max(high, price);
            }

            _yearLow[stock] = low;
            _yearHigh[stock] = high;
            _day[stock] = new float[DaySlots];
            _spark[stock] = new PlotSeries(DaySlots);
        }

        // The day so far: open at 9:30, now a little after one.
        NewDay(StartPrices, 44);

        Axes();

        _held[0] = 12;
        _cost[0] = 150.20;
        _held[1] = 5;
        _cost[1] = 280.00;
        _held[5] = 60;
        _cost[5] = 33.75;
        _held[6] = 40;
        _cost[6] = 55.10;
        _chartSlots = 2;
        ChartRetarget(now: 0); // before any tick: the ease's first step is its longest
    }

    // The close: today joins the past days of every range, and tomorrow is a trading day.
    private void CloseDay()
    {
        for (int stock = 0; stock < StockCount; stock++)
        {
            for (int range = 1; range < RangeNames.Length; range++)
            {
                // The oldest day's points go out of the front; today's, at the range's step, and the close come in.
                float[] history = _history[stock][range - 1];
                int perDay = RangePerDay[range];
                int step = (DaySlots + perDay - 1) / perDay; // bars from one of the range's points to the next
                history.AsSpan(perDay).CopyTo(history);
                for (int point = 0; point < perDay - 1; point++)
                {
                    history[^(perDay - point)] = _day[stock][point * step];
                }

                history[^1] = Price(stock);
            }
        }

        _tradeDays.AsSpan(1).CopyTo(_tradeDays);
        DateTime next = _tradeDays[^2].AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            next = next.AddDays(1);
        }

        _tradeDays[^1] = next;
        Axes();
    }

    // Axis labels: made once a day.
    private void Axes()
    {
        // Today: each hour from 10:00, at its five-minute bar.
        var day = new (int, string)[6];
        for (int hour = 10; hour <= 15; hour++)
        {
            day[hour - 10] = (((hour * 60) - OpenMinutes) / 5, $"{hour}:00");
        }

        // Five days: each day's first point, 13 points a day.
        var five = new (int, string)[5];
        for (int i = 0; i < 5; i++)
        {
            five[i] = (i * 13, i == 4 ? "Today" : _tradeDays[YearDays - 5 + i].ToString("ddd d"));
        }

        // A month: every fifth day from the range's second, 4 points a day.
        var month = new (int, string)[5];
        for (int i = 0; i < 5; i++)
        {
            month[i] = ((i * 20) + 4, _tradeDays[YearDays - 21 + (i * 5)].ToString("d MMM"));
        }

        _axis = [day, five, month, TradeMonths(126, 1), TradeMonths(0, 2)];
    }

    // The first trading day of each month (every `step`th) from trading day `from` on.
    private (int, string)[] TradeMonths(int from, int step)
    {
        var list = new List<(int, string)>();
        int month = _tradeDays[from].Month;
        int seen = 0;
        for (int i = from + 1; i < YearDays; i++)
        {
            if (_tradeDays[i].Month == month)
            {
                continue;
            }

            month = _tradeDays[i].Month;
            if (seen++ % step == 0)
            {
                list.Add((i - from, _tradeDays[i].ToString("MMM")));
            }
        }

        return [.. list];
    }

    private void NewDay(ReadOnlySpan<float> close, int bars)
    {
        _dayCount = bars;
        for (int stock = 0; stock < StockCount; stock++)
        {
            float[] day = _day[stock];
            _prevClose[stock] = close[stock];
            day[0] = close[stock] * (1 + (Volatility[stock] * 0.3f * Gauss())); // the gap at the open
            float vol = Volatility[stock] / MathF.Sqrt(DaySlots);
            float drift = Drift[stock] / DaySlots;
            // Moves carry on a little from one bar to the next, so the line swings rather than jitters.
            float momentum = 0;
            for (int i = 1; i < bars; i++)
            {
                momentum = (0.45f * momentum) + (0.55f * vol * Gauss());
                day[i] = day[i - 1] * (1 + drift + momentum);
            }

            _dayVolume[stock] = DayVolumes[stock] * bars / DaySlots;
            _spark[stock].Slots = DaySlots;
            _spark[stock].Set(day.AsSpan(0, bars));
        }

        IndexUpdate();
    }

    // The market index: the eight together, 1,000 at yesterday's close.
    private void IndexUpdate()
    {
        for (int i = 0; i < _dayCount; i++)
        {
            float sum = 0;
            for (int stock = 0; stock < StockCount; stock++)
            {
                sum += _day[stock][i] / _prevClose[stock];
            }

            _indexDay[i] = sum / StockCount * 1000;
        }

        _index.Slots = DaySlots;
        _index.Set(_indexDay.AsSpan(0, _dayCount));
    }

    private float Price(int stock) => _day[stock][_dayCount - 1];
    private float DayChange(int stock) => Price(stock) - _prevClose[stock];
    private float DayOpen(int stock) => _day[stock][0];

    private float DayHigh(int stock)
    {
        float high = float.MinValue;
        foreach (float price in _day[stock].AsSpan(0, _dayCount))
        {
            high = MathF.Max(high, price);
        }

        return high;
    }

    private float DayLow(int stock)
    {
        float low = float.MaxValue;
        foreach (float price in _day[stock].AsSpan(0, _dayCount))
        {
            low = MathF.Min(low, price);
        }

        return low;
    }

    // The range's points: the days before today, then today's bars at the range's step, then the price now.
    private ReadOnlySpan<float> RangeValues(int stock, int range)
    {
        if (range == 0)
        {
            return _day[stock].AsSpan(0, _dayCount);
        }

        float[] past = _history[stock][range - 1];
        past.CopyTo(_rangeBuf, 0);
        int count = past.Length;
        int perDay = RangePerDay[range];
        int step = (DaySlots + perDay - 1) / perDay; // bars from one of the range's points to the next
        for (int point = 0; point < perDay - 1 && point * step < _dayCount - 1; point++)
        {
            _rangeBuf[count++] = _day[stock][point * step];
        }

        _rangeBuf[count++] = Price(stock);
        return _rangeBuf.AsSpan(0, count);
    }

    private readonly float[] _rangeBuf = new float[ChartMax];

    // The line's reference: yesterday's close for the day, the first price for the others.
    private float RangeBase(int stock, int range) => range == 0 ? _prevClose[stock] : _history[stock][range - 1][0];

    // Points the chart should show for the stock and range picked. Its own points move from where they are drawn
    // now to there: resampled across, so a range or count that changes keeps the line's shape until it eases.
    // A new stock (`rescale`) keeps the line where it is on screen and eases its shape into the new one; a new range
    // of the same stock eases the scale too, since the prices are the same.
    private void ChartRetarget(double now, bool rescale = false)
    {
        ReadOnlySpan<float> source = RangeValues(_stock, _range);
        int oldCount = _chartCount;
        int oldSlots = _chartSlots;
        int count = source.Length;
        int slots = RangePoints[_range];
        source.CopyTo(_chartTarget);
        float low = float.MaxValue;
        float high = float.MinValue;
        foreach (float price in source)
        {
            low = MathF.Min(low, price);
            high = MathF.Max(high, price);
        }

        if (_range == 0)
        {
            low = MathF.Min(low, _prevClose[_stock]);
            high = MathF.Max(high, _prevClose[_stock]);
        }

        // Room above and below: an eighth or so of the range, and at least a little for a flat line.
        float pad = MathF.Max((high - low) * 0.12f, high * 0.002f);
        _chartLoTo = low - pad;
        _chartHiTo = high + pad;
        if (oldCount == 0)
        {
            // The first time: a flat line through the middle that rises into shape.
            _chartLo = _chartLoTo;
            _chartHi = _chartHiTo;
            _chartShow.AsSpan(0, count).Fill((low + high) / 2);
        }
        else if (count != oldCount || slots != oldSlots)
        {
            // Each new point starts where the old line was at its place, between the two old points either side.
            _chartShow.AsSpan(0, oldCount).CopyTo(_chartScratch);
            for (int j = 0; j < count; j++)
            {
                float at = j / (float)(slots - 1) * (oldSlots - 1);
                int before = (int)at;
                _chartShow[j] = before >= oldCount - 1
                    ? _chartScratch[oldCount - 1]
                    : _chartScratch[before] + ((_chartScratch[before + 1] - _chartScratch[before]) * (at - before));
            }
        }

        if (rescale && oldCount != 0 && _chartHi > _chartLo)
        {
            float scale = (_chartHiTo - _chartLoTo) / (_chartHi - _chartLo);
            for (int j = 0; j < count; j++)
            {
                _chartShow[j] = _chartLoTo + ((_chartShow[j] - _chartLo) * scale);
            }

            _chartLo = _chartLoTo;
            _chartHi = _chartHiTo;
        }

        _chartCount = count;
        _chartSlots = slots;
        _chart.Slots = slots;
        if (!_chartMoving)
        {
            _chartLast = now;
        }

        _chartMoving = true;
        // What's drawn now matches the points and the range set: nothing has eased yet.
        _chart.Set(_chartShow.AsSpan(0, count));
        _chart.SetRange(_chartLo, _chartHi);
    }

    // One frame of the ease: every point and both ends of the range close most of the way in a fifth of a second.
    private void ChartStep(double now)
    {
        float dt = (float)Math.Clamp(now - _chartLast, 0, 0.05);
        _chartLast = now;
        float blend = 1 - MathF.Exp(-dt * 14);
        float snap = (_chartHiTo - _chartLoTo) * 0.0004f; // closer than this, a value takes its target
        bool moving = false;
        for (int j = 0; j < _chartCount; j++)
        {
            Ease(ref _chartShow[j], _chartTarget[j]);
        }

        Ease(ref _chartLo, _chartLoTo);
        Ease(ref _chartHi, _chartHiTo);
        _chart.Set(_chartShow.AsSpan(0, _chartCount));
        _chart.SetRange(_chartLo, _chartHi);
        _chartMoving = moving;

        void Ease(ref float value, float to)
        {
            float distance = to - value;
            if (MathF.Abs(distance) <= snap)
            {
                value = to;
            }
            else
            {
                value += distance * blend;
                moving = true;
            }
        }
    }

    // When the page next needs a tick: the next trade, the flash going, or the chart's next frame.
    private double NextTick()
    {
        double next = Math.Min(_nextTrade, _flashOff);
        // While the chart eases, a frame at 120 a second.
        return _chartMoving ? Math.Min(next, _chartLast + (1.0 / 120)) : next;
    }

    [Command]
    private void Tick()
    {
        double now = Now;
        if (now >= _flashOff)
        {
            Array.Clear(_flash);
            _flashOff = double.PositiveInfinity;
        }

        if (now >= _nextTrade)
        {
            if (_nextTrade == 0)
            {
                _nextBar = now + SlotSeconds;
            }

            _nextTrade = now + TradeSeconds;
            bool newBar = now >= _nextBar;
            if (newBar)
            {
                _nextBar = now + SlotSeconds;
                if (_dayCount == DaySlots)
                {
                    // The close: tomorrow opens from today's last price.
                    CloseDay();
                    Span<float> close = stackalloc float[StockCount];
                    for (int stock = 0; stock < StockCount; stock++)
                    {
                        close[stock] = Price(stock);
                    }

                    NewDay(close, 1);
                }
                else
                {
                    for (int stock = 0; stock < StockCount; stock++)
                    {
                        _day[stock][_dayCount] = _day[stock][_dayCount - 1];
                    }

                    _dayCount++;
                }
            }

            Trades();
            for (int stock = 0; stock < StockCount; stock++)
            {
                _spark[stock].Set(_day[stock].AsSpan(0, _dayCount));
            }

            IndexUpdate();
            _flashOff = now + 0.45; // how long a price flashes
            FillOrders();
            ChartRetarget(now);
        }

        if (_chartMoving)
        {
            ChartStep(now);
        }
    }

    // Most stocks trade in a second (a normal number under -0.5 one time in three skips one); each that does moves
    // a little and flashes its price.
    private void Trades()
    {
        const float TicksADay = DaySlots * (float)(SlotSeconds / TradeSeconds);
        for (int stock = 0; stock < StockCount; stock++)
        {
            if (Gauss() < -0.5f)
            {
                continue;
            }

            float vol = Volatility[stock] / MathF.Sqrt(TicksADay); // a tick's share of the day's swing
            _momentum[stock] = (0.55f * _momentum[stock]) + (0.45f * vol * Gauss());
            float before = Price(stock);
            // About a tick's share of the day's trend, and never under 50 cents; then to the cent.
            float after = MathF.Max(0.5f, before * (1 + (Drift[stock] / 500) + _momentum[stock]));
            after = MathF.Round(after * 100) / 100;
            if (after == before)
            {
                continue;
            }

            _day[stock][_dayCount - 1] = after;
            _flash[stock] = (sbyte)(after > before ? 1 : -1);
            // A bar's share of the day's volume, six trades to a bar, from half to about twice that.
            _dayVolume[stock] += DayVolumes[stock] / (DaySlots * 6) * (0.5f + MathF.Abs(Gauss()));
            _yearLow[stock] = MathF.Min(_yearLow[stock], after);
            _yearHigh[stock] = MathF.Max(_yearHigh[stock], after);
        }
    }

    // Limit orders fill when the price reaches them: a buy at or under its limit, a sell at or over.
    private void FillOrders()
    {
        for (int order = 0; order < _openOrders; order++)
        {
            int stock = _ordStock[order];
            int qty = _ordQty[order];
            bool sell = _ordSell[order];
            double price = Price(stock);
            bool fills = sell ? price >= _ordLimit[order] : price <= _ordLimit[order];
            if (!fills || !Trade(stock, qty, sell, price))
            {
                continue;
            }

            string symbol = Symbols[stock];
            if (sell)
            {
                _toasts.Show($"Filled: sold {qty} {symbol} at {price:N2}.", NoticeKind.Success, timeout: 4);
            }
            else
            {
                _toasts.Show($"Filled: bought {qty} {symbol} at {price:N2}.", NoticeKind.Success, timeout: 4);
            }

            RemoveOrder(order);
            order--; // the next order has moved into this place
        }
    }

    private void RemoveOrder(int order)
    {
        for (int i = order; i < _openOrders - 1; i++)
        {
            _ordStock[i] = _ordStock[i + 1];
            _ordQty[i] = _ordQty[i + 1];
            _ordSell[i] = _ordSell[i + 1];
            _ordLimit[i] = _ordLimit[i + 1];
        }

        _openOrders--;
    }

    // Buys or sells at a price: false when there isn't the money or the shares.
    private bool Trade(int stock, int qty, bool sell, double price)
    {
        double total = qty * price;
        if (sell)
        {
            if (qty > _held[stock])
            {
                return false;
            }

            _held[stock] -= qty;
            _cash += total;
            if (_held[stock] == 0)
            {
                _cost[stock] = 0;
            }
        }
        else
        {
            if (total > _cash)
            {
                return false;
            }

            _cost[stock] = ((_cost[stock] * _held[stock]) + total) / (_held[stock] + qty);
            _held[stock] += qty;
            _cash -= total;
        }

        return true;
    }

    private double HoldingsValue()
    {
        double value = 0;
        for (int stock = 0; stock < StockCount; stock++)
        {
            value += _held[stock] * (double)Price(stock);
        }

        return value;
    }

    private double HoldingsDayChange()
    {
        double change = 0;
        for (int stock = 0; stock < StockCount; stock++)
        {
            change += _held[stock] * (double)DayChange(stock);
        }

        return change;
    }

    private ColorF UpDown(double change) => change >= 0 ? Colors.Success : Colors.Error;

    protected override void Render()
    {
        At(NextTick(), TickCommand);
        Header(
            "SHOWCASE",
            "Stocks",
            "A trading app on a simulated market of made-up companies. Prices tick every second; the sparklines, " +
            "the chart and your holdings follow. Pick a range and the line eases into it, hover the chart for the " +
            "price at any time, and buy or sell at the market or with a limit that fills when the price gets there.");
        Summary(2);
        using (Row().FillWidth().Gap(20).ItemsStretch())
        {
            Watchlist(1);
            using (Column().Share().Gap(20))
            {
                ChartCard();
                // Side by side, or one above the other where the window is too narrow for both: wider than the
                // rest of the page needs, as the two share what the watchlist leaves.
                Axis direction = ByWidth(CardsSideBySide, Axis.Column, Axis.Row);
                using (Column().Direction(direction).FillWidth().Gap(20).ItemsStretch())
                {
                    StatsCard(1);
                    TicketCard(2);
                }
            }
        }

        HoldingsCard(4);
        RowPreview();
        if (_reviewOrder)
        {
            ReviewDialog();
        }
    }

    // Portfolio, buying power and the market's clock.
    private void Summary(int key)
    {
        double value = HoldingsValue();
        double change = HoldingsDayChange();
        double before = value - change;
        string sign = change >= 0 ? "+" : "−";
        double percent = before > 0 ? change / before * 100 : 0;
        string orders = _openOrders == 1 ? "order" : "orders";
        int minutes = OpenMinutes + ((_dayCount - 1) * 5); // the last bar's time
        using (Container tiles = Grid(id: key).FillWidth().Gap(20))
        {
            tiles.Columns(tiles.Below(600 * TextScale) ? 1 : 3); // large text takes the width of all three
            using (SummaryTile(1, "Portfolio"))
            {
                Text($"${_cash + value:N2}").FontSize(28).Bold();
                Text($"{sign}{Math.Abs(change):N2} ({percent:+0.00;−0.00}%) today")
                    .Animate(Colors.Spring).Small().TextColor(UpDown(change));
            }

            using (SummaryTile(2, "Buying power"))
            {
                Text($"${_cash:N2}").FontSize(28).Bold();
                Text($"{_openOrders} open {orders}").Small().Muted();
            }

            using (SummaryTile(3, "Market"))
            {
                using (Row().Gap(10).ItemsCenter())
                {
                    // A green dot in a soft ring: the market is open.
                    using (Column().Decorative().Size(14).Center())
                    {
                        Box().Size(14).Absolute(0, 0).Fill(Colors.Success.WithAlpha(0.25f)).Radius(7);
                        Box().Size(8).Absolute(3, 3).Fill(Colors.Success).Radius(4);
                    }

                    Text($"Open · {minutes / 60}:{minutes % 60:00}").FontSize(28).Bold();
                }

                Text("Five minutes go by every six seconds")
                    .Small().Muted().Wrap();
            }
        }
    }

    // The stock dragged by its watchlist row, or -1.
    private int DraggedStock()
    {
        DragState drag = _drag;
        bool stockRow = drag.Payload >= RowPayload && drag.Payload < RowPayload + StockCount;
        return drag.Active && !drag.External && stockRow ? (int)(drag.Payload - RowPayload) : -1;
    }

    // The watchlist: each stock with today's sparkline, its price and the day's change. Drag to reorder.
    private void Watchlist(int key)
    {
        int dragged = DraggedStock();
        int gap = dragged < 0 ? -1 : DropSlot(DropCommand, Array.IndexOf(_watch, dragged));
        using (Column(id: key)
            .Width(318).Pad(10).PadTop(16).Gap(10)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border))
        {
            using (Row().PadX(8).ItemsCenter())
            {
                Text("Watchlist").Grow().Lead().Bold();
                Text("8 stocks").Caption().Muted();
            }

            using (Column(role: Role.List, label: "Watchlist").FillWidth().Gap(2).OnDrop(DropCommand))
            {
                // Eight places: the gap where the dragged stock would land, and the others in order around it.
                for (int place = 0, at = 0; place < StockCount; place++)
                {
                    if (place == gap)
                    {
                        DropGap(id: 99).Radius(12);
                        continue;
                    }

                    if (_watch[at] == dragged)
                    {
                        at++;
                    }

                    WatchRow(_watch[at], at, false);
                    at++;
                }
            }

            Spacer();
            MarketIndex(4);
        }
    }

    private void MarketIndex(int key)
    {
        float now = _indexDay[_dayCount - 1];
        float change = now - 1000;
        float percent = change / 10; // of 1,000
        string arrow = change >= 0 ? "▲" : "▼";
        float area = Colors.IsDark ? 0.3f : 0.2f;
        ColorF tone = UpDown(change);
        using (Column(id: key, role: Role.Group, label: "Market index")
            .FillWidth().PadX(8).PadTop(14).PadBottom(6).Gap(8)
            .BorderTop(1, Colors.Border))
        {
            using (Row().FillWidth().ItemsEnd())
            {
                using (Column().Grow().Gap(2))
                {
                    Text("Gallery 8 index").Caption().Bold().Muted();
                    Text($"{now:N2}").Heading().Bold();
                }

                Text($"{arrow} {percent:+0.00;−0.00}%")
                    .PadBottom(3)
                    .Animate(Colors.Spring).Small().Bold().TextColor(tone);
            }

            Plot(_index, 1.75f, area, label: "Gallery 8 index today")
                .Height(64).FillWidth()
                .Animate(Colors.Spring).TextColor(tone);
        }
    }

    private void WatchRow(int stock, int at, bool preview)
    {
        bool selected = stock == _stock;
        float change = DayChange(stock);
        ColorF tone = UpDown(change);
        Container row;
        if (preview)
        {
            row = Row()
                .Width(_drag.SourceSize.X).Height(_drag.SourceSize.Y)
                .Fill(Colors.RaisedSurface).Lifted();
        }
        else
        {
            ColorF fill = selected ? Colors.Tint(Colors.Accent) : ColorF.Transparent;
            ColorF hoverFill = selected ? Colors.Tint(Colors.Accent, 0.13f) : Colors.Hover;
            row = Row(id: RowKeys[stock], label: Names[stock])
                .FillWidth()
                .Fill(fill).HoverFill(hoverFill).Animate(Colors.Spring)
                .OnClick(SelectCommand(stock))
                .Role(Role.Option, selected)
                .Draggable(RowPayload + stock, DragAxis.Vertical)
                .OnKey(Keys.Up, PickWatchedCommand(at - 1))
                .OnKey(Keys.Down, PickWatchedCommand(at + 1))
                .OnKey(Keys.Up, KeyModifiers.Alt, MoveWatchedCommand(at, at - 1))
                .OnKey(Keys.Down, KeyModifiers.Alt, MoveWatchedCommand(at, at + 1))
                .Focusable();
        }

        // The row opened as it was made, either way; what both have is set here.
        using (row.Height(60).PadX(10).Gap(10).ItemsCenter().Radius(12).Morph(RowMorph + stock))
        {
            using (Column().Share().Gap(2))
            {
                Text(Symbols[stock]).Bold();
                Text(Names[stock]).Caption().Muted().Ellipsis();
            }

            Plot(_spark[stock], 1.5f, 0.22f, label: SparkLabels[stock])
                .Width(64).Height(28)
                .Animate(Colors.Spring).TextColor(tone);
            using (Column().Width(78).Gap(3).ItemsEnd())
            {
                // The price flashes green or red for a moment when it moves; never in the drag preview.
                sbyte flash = preview ? (sbyte)0 : _flash[stock];
                ColorF priceFill = flash == 0 ? tone.WithAlpha(0) : Colors.Tint(tone, 0.18f);
                float percent = change / _prevClose[stock] * 100;
                Text($"{Price(stock):N2}")
                    .PadX(5).PadY(1)
                    .Fill(priceFill).Radius(5).Animate(Colors.Spring).Bold();
                Text($"{percent:+0.00;−0.00}%")
                    .PadX(6).PadY(2)
                    .Fill(tone.ReadableOn(Colors.OnAccent)).Radius(6).Animate(Colors.Spring).Caption()
                    .Bold().TextColor(Colors.OnAccent);
            }
        }
    }

    private void RowPreview()
    {
        int stock = DraggedStock();
        if (stock < 0)
        {
            return;
        }

        using (DragPreview())
        {
            WatchRow(stock, 0, true);
        }
    }

    // The chart: the price, the range, the line with the area under it, the price axis on the right and the times
    // under it. Hover for a crosshair and the price at that time.
    private void ChartCard()
    {
        int stock = _stock;
        float last = _chartTarget[_chartCount - 1];
        float baseline = RangeBase(stock, _range);
        bool hovering = _hover >= 0 && _hover < _chartCount;
        float shown = hovering ? _chartTarget[_hover] : last;
        float change = shown - baseline;
        string arrow = change >= 0 ? "▲" : "▼";
        float percent = change / baseline * 100;
        ColorF tone = UpDown(last - baseline);
        using (Column(id: "stocks.card")
            .FillWidth().Pad(24).Gap(16)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border))
        {
            using (Row().FillWidth().Gap(16).ItemsStart().WrapItems())
            {
                using (Column().Grow().Gap(4))
                {
                    using (Row().Gap(10).ItemsCenter())
                    {
                        ColorF chip = Colors.Tint(Colors.Accent);
                        Text(Symbols[stock])
                            .PadX(8).PadY(3)
                            .Fill(chip).Radius(6).Caption().Bold()
                            .TextColor(Colors.Readable(Colors.Accent, chip));
                        Text(Names[stock]).Lead().Bold().Ellipsis();
                    }

                    using (Row().Gap(12, 0).ItemsEnd().WrapItems())
                    {
                        Text($"{shown:N2}").FontSize(40).Bold();
                        Text($"{arrow} {Math.Abs(change):N2} ({percent:+0.00;−0.00}%)")
                            .PadBottom(8)
                            .Animate(Colors.Spring).Lead().Bold().TextColor(UpDown(change));
                    }

                    if (hovering)
                    {
                        HoverTime(3, _hover);
                    }
                    else
                    {
                        Text($"{Sectors[stock]} · {RangeSpans[_range]}")
                            .Small().Muted().Wrap();
                    }
                }

                using (Segmented(label: "Range"))
                {
                    for (int range = 0; range < RangeNames.Length; range++)
                    {
                        Segment(RangeNames[range], _range == range, PickRangeCommand(range), id: range + 1)
                            .Tooltip(RangeLabels[range]);
                    }
                }

                Button(Icons.Copy, CopyChartCommand, label: "Copy the chart as a picture");
            }

            float plotW = MathF.Max(40, _chartW - ChartGutter * TextScale);
            ChartPlot(stock, tone, hovering, plotW);
            ChartTimes(plotW);
        }
    }

    // The plot: price lines at round numbers labelled on the right, yesterday's close dashed on the day's chart, the
    // line, and a dot at its end or a crosshair where the pointer is. The grid, the dots and the crosshair follow the
    // line exactly as it eases, so they snap rather than spring.
    private void ChartPlot(int stock, ColorF tone, bool hovering, float plotW)
    {
        float height = ChartHeight;
        using (Column(id: "stocks.chart").Height(height).FillWidth().Clip().Cursor(PointerCursor.Crosshair)
            .OnResize(ChartResizedCommand)
            .OnPointerMove(_chartPointer, ChartHoverCommand)
            .Snap())
        {
            // Price lines at round numbers, labelled on the right.
            // The lines are the ones the range eases to, placed where the eased range puts them, so they slide
            // with the line instead of jumping.
            float low = _chartLo;
            float high = _chartHi;
            float step = NiceStep((_chartHiTo - _chartLoTo) / 4);
            float hoverY = hovering ? (1 - _chart.YOf(_chartShow[_hover])) * height : float.NaN;
            float closeY = _range == 0 ? PriceY(_prevClose[stock]) : float.NaN;
            int line = 0;
            for (float price = MathF.Ceiling(_chartLoTo / step) * step;
                price < _chartHiTo && line < 8;
                price += step, line++)
            {
                float y = PriceY(price);
                if (y < 9 || y > height - 9)
                {
                    continue; // too near the top or the bottom for its label
                }

                // A label gives way to the hover's or the close's where they would overlap.
                bool covered = MathF.Abs(y - hoverY) < 20 || MathF.Abs(y - closeY) < 18;
                Box(id: 10 + line).Decorative()
                    .Width(plotW).Height(1).Absolute(0, y)
                    .Fill(Colors.Border.WithAlpha(0.7f));
                Text($"{price:N2}", id: 20 + line).Decorative()
                    .Absolute(plotW + 10, y - 9)
                    .Opacity(covered ? 0 : 1).Caption().Muted();
            }

            if (_range == 0)
            {
                // Yesterday's close, dashed.
                float y = PriceY(_prevClose[stock]);
                Box().Decorative()
                    .Width(plotW).Height(1).Absolute(0, y)
                    .BorderTop(1, Colors.MutedText.WithAlpha(0.8f)).BorderLine(BorderLine.Dashed);
                bool covered = MathF.Abs(y - hoverY) < 22;
                Text($"{_prevClose[stock]:N2}").Decorative()
                    .PadX(6).PadY(3).Absolute(plotW + 4, y - 11)
                    .Fill(Colors.Surface).Radius(5).Border(1, Colors.MutedText.WithAlpha(0.6f)).Opacity(covered ? 0 : 1)
                    .Caption().Bold().Muted()
                    .Tooltip("Previous close");
            }

            float area = Colors.IsDark ? 0.32f : 0.22f;
            Plot(_chart, 2.25f, area, label: ChartLabels[stock])
                .Width(plotW).Height(height).Absolute(0, 0)
                .Animate(Colors.Spring).TextColor(tone);
            if (!hovering)
            {
                // Now: a dot at the end of the line.
                float x = _chart.XOf(_chartCount - 1) * plotW;
                float y = (1 - _chart.YOf(_chartShow[_chartCount - 1])) * height;
                Box().Decorative()
                    .Size(20).Absolute(x - 10, y - 10)
                    .Fill(tone.WithAlpha(0.2f)).Radius(10);
                Box().Decorative().Size(8).Absolute(x - 4, y - 4).Fill(tone).Radius(4);
            }
            else
            {
                // The crosshair, a ring on the line, and the price there on the axis.
                float x = _chart.XOf(_hover) * plotW;
                float y = (1 - _chart.YOf(_chartShow[_hover])) * height;
                Box().Decorative()
                    .Width(1).Height(height).Absolute(x, 0)
                    .Fill(Colors.Text.WithAlpha(0.35f));
                Box().Decorative()
                    .Width(plotW).Height(1).Absolute(0, y)
                    .Fill(Colors.Text.WithAlpha(0.18f));
                Box().Decorative()
                    .Size(12).Absolute(x - 6, y - 6)
                    .Fill(Colors.Surface).Radius(6).Border(3, tone);
                Text($"{_chartShow[_hover]:N2}").Decorative()
                    .PadX(6).PadY(3).Absolute(plotW + 4, y - 11)
                    .Fill(tone).Radius(5).Caption().Bold().TextColor(Colors.OnAccent);
            }

            // A price's height in the plot, on the eased range.
            float PriceY(float price) => (1 - ((price - low) / (high - low))) * height;
        }
    }

    // Times along the bottom.
    private void ChartTimes(float plotW)
    {
        using (Column().Decorative().Height(16 * TextScale).FillWidth().Snap())
        {
            (int At, string Text)[] axis = _axis[_range];
            int slots = RangePoints[_range];
            float room = 36 * TextScale; // what a time needs: one that would touch the last is left out
            float free = float.NegativeInfinity;
            for (int i = 0; i < axis.Length; i++)
            {
                float x = (axis[i].At / (float)(slots - 1) * plotW) - (16 * TextScale); // about centred on its point
                if (x < free)
                {
                    continue;
                }

                free = x + room;
                Text(axis[i].Text, id: i + 1).Absolute(x, 0).Caption().Muted();
            }
        }
    }

    // When the chart's point `i` is: a time today, a day and time, or a day, by the range.
    private void HoverTime(int key, int point)
    {
        Element text;
        switch (_range)
        {
            case 0:
                {
                    int minutes = OpenMinutes + (point * 5);
                    text = Text($"Today, {minutes / 60}:{minutes % 60:00}");
                    break;
                }
            case 1 or 2 when point < _chartCount - 1:
                {
                    // The day the point is in, and the time of the bar it was taken from.
                    int perDay = RangePerDay[_range];
                    int day = YearDays - RangeDays[_range] + (point / perDay);
                    int minutes = OpenMinutes + (point % perDay * (DaySlots + perDay - 1) / perDay * 5);
                    if (day == YearDays - 1)
                    {
                        text = Text($"Today, {minutes / 60}:{minutes % 60:00}");
                    }
                    else
                    {
                        text = Text($"{_tradeDays[day]:ddd d MMM}, {minutes / 60}:{minutes % 60:00}");
                    }

                    break;
                }
            case 3 or 4 when point < _chartCount - 1:
                text = Text($"{_tradeDays[YearDays - RangeDays[_range] + point]:ddd d MMM yyyy}");
                break;
            default:
                {
                    // The last point: the price now.
                    int minutes = OpenMinutes + ((_dayCount - 1) * 5);
                    text = Text($"Now, {minutes / 60}:{minutes % 60:00}");
                    break;
                }
        }

        text.Id(key).Small().Muted();
    }

    // A round step for price lines about `raw` apart: 1, 2 or 5 times a power of ten.
    private static float NiceStep(float raw)
    {
        if (raw <= 0)
        {
            return 1;
        }

        float magnitude = MathF.Pow(10, MathF.Floor(MathF.Log10(raw)));
        float fraction = raw / magnitude; // 1 to 10
        int nice = fraction switch
        {
            < 1.5f => 1,
            < 3 => 2,
            < 7 => 5,
            _ => 10,
        };
        return magnitude * nice;
    }

    // The day in numbers, and where the price is in its year.
    private void StatsCard(int key)
    {
        int stock = _stock;
        float price = Price(stock);
        // Half the row where the cards sit side by side, the full width stacked.
        bool stacked = Below(CardsSideBySide);
        using (Column(id: key)
            .FillWidth(stacked).Share(!stacked).Pad(24).Gap(14)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border))
        {
            Text("Key stats").Lead().Bold();
            using (Grid().FillWidth().Gap(10).Columns(2))
            {
                using (Stat(1, "Open"))
                {
                    Text($"{DayOpen(stock):N2}").Bold();
                }

                using (Stat(2, "Prev close"))
                {
                    Text($"{_prevClose[stock]:N2}").Bold();
                }

                using (Stat(3, "Day high"))
                {
                    Text($"{DayHigh(stock):N2}").Bold();
                }

                using (Stat(4, "Day low"))
                {
                    Text($"{DayLow(stock):N2}").Bold();
                }

                using (Stat(5, "Volume"))
                {
                    Text($"{_dayVolume[stock]:0.0}M").Bold();
                }

                using (Stat(6, "Market cap"))
                {
                    Text($"{price * BillionsOfShares[stock]:N1}B").Bold();
                }

                using (Stat(7, "P/E"))
                {
                    // No P/E for a company losing money.
                    Element ratio = Earnings[stock] > 0
                        ? Text($"{price / Earnings[stock]:0.0}")
                        : Text("—");
                    ratio.Bold();
                }

                using (Stat(8, "You hold"))
                {
                    Text($"{_held[stock]} shares").Bold();
                }
            }

            // The price's place in the year's range, 0 at the low and 1 at the high.
            float low = _yearLow[stock];
            float high = _yearHigh[stock];
            float position = high > low ? (price - low) / (high - low) : 0.5f;
            // The bar's width, from the chart's: this card's share of the chart card (the chart and 24 px of padding
            // each side) after the 20 px gap, less this card's padding and the 4 px marker.
            float track = ((_chartW + 48 - 20) / 2) - 48 - 4;
            ColorF from = Colors.Error.WithAlpha(0.7f);
            ColorF to = Colors.Success.WithAlpha(0.7f);
            using (Column(role: Role.Group, label: "52-week range").FillWidth().Gap(8))
            {
                using (Row().FillWidth().WrapItems())
                {
                    Text("52-week range").Grow().Small().Muted();
                    Text($"{low:N2} – {high:N2}").Small();
                }

                using (Column().Height(12).FillWidth())
                {
                    Box().Decorative()
                        .Height(4).FillWidth().Absolute(0, 4)
                        .Radius(2).LinearGradient(from, to, 90);
                    Box().Decorative()
                        .Width(4).Height(12).Absolute(position * track, 0)
                        .Fill(Colors.Text).Radius(2).Animate(Colors.Spring);
                }
            }
        }
    }

    // A stat's name over its value: the value goes in the scope.
    private Container Stat(int key, string name)
    {
        Container cell = Column(id: key).Gap(3);
        Text(name).Small().Muted();
        return cell;
    }

    // Buy or sell: at the market now, or a limit that waits for its price.
    private void TicketCard(int key)
    {
        int stock = _stock;
        double price = Price(stock);
        double at = _limitOrder ? _orderLimit.Value : price;
        int qty = (int)_orderShares.Value;
        double total = qty * at;
        bool canPlace = _sell ? qty <= _held[stock] : total <= _cash;
        // Half the row where the cards sit side by side, the full width stacked.
        bool stacked = Below(CardsSideBySide);
        using (Column(id: key, role: Role.Group, label: "Order")
            .FillWidth(stacked).Share(!stacked).Pad(24).Gap(14)
            .Fill(Colors.Surface).Radius(Look.CardRadius).Border(1, Colors.Border))
        {
            using (Row().FillWidth().Gap(12).ItemsCenter().WrapItems())
            {
                Text($"Trade {Symbols[stock]}").Grow().Lead().Bold();
                using (Segmented(label: "Side"))
                {
                    Segment("Buy", !_sell, PickSideCommand(false));
                    Segment("Sell", _sell, PickSideCommand(true));
                }
            }

            using (Row().FillWidth().Gap(12).ItemsEnd().WrapItems())
            {
                using (Column().Gap(6))
                {
                    Text("Shares").Small().Muted();
                    NumberField(_orderShares, label: "Shares").Width(110);
                }

                using (Column().Gap(6))
                {
                    Text("Order type").Small().Muted();
                    using (Segmented(label: "Order type"))
                    {
                        Segment("Market", !_limitOrder, PickLimitOrderCommand(false));
                        Segment("Limit", _limitOrder, PickLimitOrderCommand(true));
                    }
                }
            }

            if (_limitOrder)
            {
                using (Column().Gap(6))
                {
                    string limitName = _sell ? "Sell at or above" : "Buy at or below";
                    Text(limitName).Small().Muted();
                    NumberField(_orderLimit, label: "Limit price").Width(140);
                }
            }

            using (Column().FillWidth().PadTop(4).Gap(6))
            {
                using (TicketLine(1, "Market price"))
                {
                    Text($"{price:N2}").Small().Bold();
                }

                using (TicketLine(2, _sell ? "Estimated proceeds" : "Estimated cost"))
                {
                    Text($"${total:N2}").Small().Bold();
                }

                if (_sell)
                {
                    using (TicketLine(3, "You hold"))
                    {
                        Text($"{_held[stock]} shares").Small().Bold();
                    }
                }
                else
                {
                    using (TicketLine(3, "Buying power"))
                    {
                        Text($"${_cash:N2}").Small().Bold();
                    }
                }
            }

            if (!canPlace)
            {
                string why = _sell ? "You don't hold that many shares." : "That's more than your buying power.";
                Text(why).Small().TextColor(Colors.Error);
            }

            string review = _sell ? "Review sale" : "Review purchase";
            Button(review, ReviewCommand, ButtonKind.Primary).FillWidth().Disabled(!canPlace || qty < 1);
            if (_openOrders > 0)
            {
                OpenOrders();
            }
        }
    }

    private void OpenOrders()
    {
        using (Column(role: Role.List, label: "Open orders").FillWidth().Gap(6))
        {
            Text("Open orders").Small().Bold().Muted();
            for (int order = 0; order < _openOrders; order++)
            {
                string side = _ordSell[order] ? "Sell" : "Buy";
                string symbol = Symbols[_ordStock[order]];
                using (Row(id: order + 1, role: Role.ListItem, label: "Open order")
                    .FillWidth().PadX(10).PadY(6).Gap(8).ItemsCenter()
                    .Fill(Colors.Hover).Radius(8))
                {
                    Text($"{side} {_ordQty[order]} {symbol} at {_ordLimit[order]:N2}")
                        .Grow()
                        .Small();
                    Button("Cancel", CancelOrderCommand(order));
                }
            }
        }
    }

    // A name on the left and its value on the right: the value goes in the scope.
    private Container TicketLine(int key, string name)
    {
        Container line = Row(id: key).FillWidth();
        Text(name).Grow().Small().Muted();
        return line;
    }

    private void ReviewDialog()
    {
        int stock = _stock;
        int qty = (int)_orderShares.Value;
        double at = _limitOrder ? _orderLimit.Value : Price(stock);
        using (Dialog().Width(420).OnDismiss(CloseReviewCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            DialogTitle(_sell ? "Review your sale" : "Review your purchase");
            using (Column().FillWidth().Gap(8))
            {
                using (TicketLine(1, "Stock"))
                {
                    Text($"{Symbols[stock]} · {Names[stock]}").Small().Bold();
                }

                using (TicketLine(2, _sell ? "Sell" : "Buy"))
                {
                    Text($"{qty} shares").Small().Bold();
                }

                using (TicketLine(3, "Order"))
                {
                    Element order = _limitOrder
                        ? Text($"Limit at {at:N2}")
                        : Text($"Market, about {at:N2}");
                    order.Small().Bold();
                }

                using (TicketLine(4, _sell ? "You get about" : "You pay about"))
                {
                    Text($"${qty * at:N2}").Small().Bold();
                }
            }

            string when = _limitOrder
                ? "It waits until the price gets there, and fills then."
                : "It fills now, at the price when you place it.";
            Text(when).Small().Muted().Wrap();
            using (Row().FillWidth().Gap(8).Justify(Justify.End))
            {
                Button("Cancel", CloseReviewCommand);
                string place = _sell ? "Place sale" : "Place purchase";
                Button(place, PlaceCommand, ButtonKind.Primary).Default();
            }
        }
    }

    // What you hold, worth what, and how it has done today and since you bought it.
    private static readonly string[] HoldingHeads =
        ["Stock", "Shares", "Avg cost", "Price", "Value", "Today", "Return"];
    private const int AverageCost = 2; // the column that goes first when they don't all fit: the return says as much

    private void HoldingsCard(int key)
    {
        using (Card(key, "Holdings", "Click a row to chart it. Values move with the price."))
        using (Container table = Column(role: Role.Table, label: "Holdings").FillWidth().Gap(2))
        {
            // Large text: a column fewer, and the name under the symbol.
            bool tight = table.Below(600 * TextScale);
            using (Row().FillWidth().PadX(12).PadY(6))
            {
                for (int column = 0; column < HoldingHeads.Length; column++)
                {
                    if (tight && column == AverageCost)
                    {
                        continue;
                    }

                    TextAlign align = column == 0 ? TextAlign.Start : TextAlign.End;
                    Text(HoldingHeads[column], id: column + 1)
                        .Share()
                        .Caption().Bold().Muted().TextAlign(align);
                }
            }

            float selectedAlpha = Colors.IsDark ? 0.12f : 0.07f;
            int shown = 0;
            for (int stock = 0; stock < StockCount; stock++)
            {
                if (_held[stock] == 0)
                {
                    continue;
                }

                shown++;
                double price = Price(stock);
                double value = _held[stock] * price;
                double today = _held[stock] * (double)DayChange(stock);
                double gain = value - (_held[stock] * _cost[stock]);
                ColorF fill = stock == _stock ? Colors.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                using (Row(id: 10 + stock, role: Role.TableRow, label: Names[stock])
                    .FillWidth().PadX(12).PadY(10).ItemsCenter()
                    .Fill(fill).HoverFill(Colors.Hover).Radius(10)
                    .OnClick(SelectCommand(stock)))
                {
                    Axis nameRuns = tight ? Axis.Column : Axis.Row;
                    Align nameAlign = tight ? Align.Stretch : Align.Center;
                    using (Column().Direction(nameRuns).Share().Gap(tight ? 0 : 8).AlignItems(nameAlign))
                    {
                        Text(Symbols[stock]).Bold();
                        Text(Names[stock]).Caption().Muted().Ellipsis();
                    }

                    HoldingCell(2, Text($"{_held[stock]}"));
                    if (!tight)
                    {
                        HoldingCell(3, Text($"{_cost[stock]:N2}"));
                    }

                    HoldingCell(4, Text($"{price:N2}"));
                    HoldingCell(5, Text($"{value:N2}")).Bold();
                    HoldingCell(6, Text($"{today:+#,0.00;−#,0.00}"))
                        .TextColor(UpDown(today)).Animate(Colors.Spring);
                    HoldingCell(7, Text($"{gain:+#,0.00;−#,0.00}"))
                        .TextColor(UpDown(gain)).Animate(Colors.Spring);
                }
            }

            if (shown == 0)
            {
                Text("Nothing yet. Buy a stock and it shows here.")
                    .PadX(12).PadY(10)
                    .Small().Muted();
            }
        }
    }

    private static Element HoldingCell(int key, Element text) =>
        text.Id(key).Share().TextAlign(TextAlign.End);

    [Command]
    private void Select(int stock)
    {
        if (stock == _stock)
        {
            return;
        }

        _stock = stock;
        _hover = -1;
        if (!_limitOrder)
        {
            _orderLimit.Set(Math.Round(Price(_stock), 1));
        }

        ChartRetarget(Now, rescale: true);
    }

    [Command]
    private void PickRange(int range)
    {
        if (range == _range)
        {
            return;
        }

        _range = range;
        _hover = -1;
        ChartRetarget(Now);
    }

    [Command]
    private async void CopyChart()
    {
        // A picture has only what's on screen.
        ScrollIntoView("stocks.card");
        bool copied = await PictureOf("stocks.card") is { } picture && SetClipboard(picture);
        _toasts.Show(copied ? "Copied the chart." : "The chart couldn't be copied.",
            copied ? NoticeKind.Success : NoticeKind.Error, timeout: 2);
    }

    [Command]
    private void ChartResized()
    {
        float chart = LaidOutBoundsOf("stocks.chart").Width;
        _chartW = chart > 0 ? chart : _chartW;
    }

    [Command]
    private void ChartHover()
    {
        float plotWidth = _chartW - ChartGutter * TextScale;
        bool overPlot = _chartPointer.Inside && _chartPointer.Point.X < plotWidth;
        _hover = overPlot ? _chart.IndexAt(_chartPointer.Point.X / MathF.Max(1, plotWidth)) : -1;
    }

    // A watchlist row dropped: the stock moves to the gap it was dropped in.
    [Command]
    private void Drop()
    {
        if (_drag.Slot < 0)
        {
            return;
        }

        int dragged = (int)(_drag.Payload - RowPayload);
        Reorder.Move(_watch.AsSpan(), Array.IndexOf(_watch, dragged), _drag.Slot);
    }

    [Command]
    private void PickSide(bool sell) => _sell = sell;

    [Command]
    private void PickLimitOrder(bool limit)
    {
        _limitOrder = limit;
        if (_limitOrder)
        {
            _orderLimit.Set(Math.Round(Price(_stock), 1));
        }
    }

    [Command]
    private void Review() => _reviewOrder = true;

    [Command]
    private void CloseReview() => _reviewOrder = false;

    [Command]
    private void Place()
    {
        _reviewOrder = false;
        if (_limitOrder)
        {
            PlaceLimitOrder();
        }
        else
        {
            PlaceMarketOrder();
        }
    }

    [Command]
    private void CancelOrder(int order)
    {
        if (order >= _openOrders)
        {
            return;
        }

        string side = _ordSell[order] ? "sell" : "buy";
        string symbol = Symbols[_ordStock[order]];
        _toasts.Show($"Cancelled: {side} {_ordQty[order]} {symbol}.", NoticeKind.Info, timeout: 3);
        RemoveOrder(order);
    }

    private void PlaceLimitOrder()
    {
        int stock = _stock;
        int qty = (int)_orderShares.Value;
        if (_openOrders == MaxOrders)
        {
            _toasts.Show("Eight orders are open; cancel one first.", NoticeKind.Warning, timeout: 4);
            return;
        }

        _ordStock[_openOrders] = stock;
        _ordQty[_openOrders] = qty;
        _ordSell[_openOrders] = _sell;
        _ordLimit[_openOrders] = _orderLimit.Value;
        _openOrders++;
        string symbol = Symbols[stock];
        double limit = _orderLimit.Value;
        if (_sell)
        {
            _toasts.Show($"Order placed: sell {qty} {symbol} at {limit:N2} or more.", NoticeKind.Info, timeout: 4);
        }
        else
        {
            _toasts.Show($"Order placed: buy {qty} {symbol} at {limit:N2} or less.", NoticeKind.Info, timeout: 4);
        }

        FillOrders();
    }

    private void PlaceMarketOrder()
    {
        int stock = _stock;
        int qty = (int)_orderShares.Value;
        double price = Price(stock);
        string symbol = Symbols[stock];
        if (!Trade(stock, qty, _sell, price))
        {
            string why = _sell ? "You don't hold that many shares." : "That's more than your buying power.";
            _toasts.Show(why, NoticeKind.Warning, timeout: 4);
        }
        else if (_sell)
        {
            _toasts.Show($"Sold {qty} {symbol} at {price:N2}.", NoticeKind.Success, timeout: 4);
        }
        else
        {
            _toasts.Show($"Bought {qty} {symbol} at {price:N2}.", NoticeKind.Success, timeout: 4);
        }
    }

    // Up and Down pick the stock above or below; Alt+Up and Alt+Down move it in the list. An arrow at either end does
    // nothing.
    [Command]
    private void PickWatched(int at)
    {
        if (at < 0 || at >= StockCount)
        {
            return;
        }

        int stock = _watch[at];
        if (stock != _stock)
        {
            _stock = stock;
            _hover = -1;
            ChartRetarget(Now, rescale: true);
        }

        Focus(RowKeys[stock]);
    }

    [Command]
    private void MoveWatched(int at, int to)
    {
        if (to < 0 || to >= StockCount)
        {
            return;
        }

        int stock = _watch[at];
        Reorder.Move(_watch.AsSpan(), at, to);
        Focus(RowKeys[stock]);
    }
}
