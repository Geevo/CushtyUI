// Stocks: a trading app on a simulated market of made-up companies. Prices tick every second and the watchlist's
// sparklines, the chart and the holdings follow. The chart switches between a day, five days, a month, six months
// and a year, the line easing from one to the next; hover it for the price at any time. Buy and sell at the market
// or with a limit that fills when the price gets there. The watchlist reorders by drag, or Alt and the arrows.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.UI;
using static Parts;

public sealed partial class StocksPage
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
    private readonly ElementTree<Command> _tree;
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
    private readonly KeyState _rowKey = new();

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
    public StocksPage(ToastState toasts, ElementTree<Command> tree, DragState drag)
    {
        _toasts = toasts;
        _tree = tree;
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
    public double NextTick()
    {
        double next = Math.Min(_nextTrade, _flashOff);
        // While the chart eases, a frame at 120 a second.
        return _chartMoving ? Math.Min(next, _chartLast + (1.0 / 120)) : next;
    }

    public void Tick(double now)
    {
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

    private static ColorF UpDown(Theme theme, double change) => change >= 0 ? theme.Success : theme.Error;

    public void Render(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        Header(ui, "SHOWCASE", "Stocks",
            "A trading app on a simulated market of made-up companies. Prices tick every second; the sparklines, " +
            "the chart and your holdings follow. Pick a range and the line eases into it, hover the chart for the " +
            "price at any time, and buy or sell at the market or with a limit that fills when the price gets there.");
        Summary(ui, 2, theme);
        using (ui.Row(key: 3, fillWidth: true, gap: 20, alignItems: Align.Stretch))
        {
            Watchlist(ui, 1, theme);
            using (ui.Column(key: 2, share: true, gap: 20))
            {
                ChartCard(ui, 1, theme);
                // Side by side, or one above the other where the window is too narrow for both: wider than the
                // rest of the page needs, as the two share what the watchlist leaves.
                Axis direction = ui.ByWidth(CardsSideBySide, Axis.Column, Axis.Row);
                using (ui.Column(key: 2).Direction(direction).FillWidth().Gap(20).AlignItems(Align.Stretch))
                {
                    StatsCard(ui, 1, theme);
                    TicketCard(ui, 2, theme);
                }
            }
        }

        HoldingsCard(ui, 4, theme);
        RowPreview(ui, theme);
        if (_reviewOrder)
        {
            ReviewDialog(ui, theme);
        }
    }

    // Portfolio, buying power and the market's clock.
    private void Summary(Ui<Command> ui, int key, Theme theme)
    {
        double value = HoldingsValue();
        double change = HoldingsDayChange();
        double before = value - change;
        string sign = change >= 0 ? "+" : "−";
        double percent = before > 0 ? change / before * 100 : 0;
        string orders = _openOrders == 1 ? "order" : "orders";
        int minutes = OpenMinutes + ((_dayCount - 1) * 5); // the last bar's time
        using (ui.Grid(key: key, fillWidth: true, gap: 20, columns: 3))
        {
            using (SummaryTile(ui, 1, theme, "Portfolio"))
            {
                ui.Text($"${_cash + value:N2}", key: 2, fontSize: 28, bold: true);
                ui.Text(
                    $"{sign}{Math.Abs(change):N2} ({percent:+0.00;−0.00}%) today",
                    key: 3,
                    fontSize: Look.Small,
                    textColor: UpDown(theme, change),
                    animate: theme.Spring);
            }

            using (SummaryTile(ui, 2, theme, "Buying power"))
            {
                ui.Text($"${_cash:N2}", key: 2, fontSize: 28, bold: true);
                ui.Text($"{_openOrders} open {orders}", key: 3, fontSize: Look.Small, textColor: theme.MutedText);
            }

            using (SummaryTile(ui, 3, theme, "Market"))
            {
                using (ui.Row(key: 2, gap: 10, alignItems: Align.Center))
                {
                    // A green dot in a soft ring: the market is open.
                    using (ui.Column(key: 1, size: 14, center: true, role: Role.Decoration))
                    {
                        ui.Box(key: 1, size: 14, radius: 7, fill: theme.Success.WithAlpha(0.25f), absolute: (0, 0));
                        ui.Box(key: 2, size: 8, radius: 4, fill: theme.Success, absolute: (3, 3));
                    }

                    ui.Text($"Open · {minutes / 60}:{minutes % 60:00}", key: 2, fontSize: 28, bold: true);
                }

                ui.Text(
                    "Five minutes go by every six seconds",
                    key: 3,
                    fontSize: Look.Small,
                    wrap: true,
                    textColor: theme.MutedText);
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
    private void Watchlist(Ui<Command> ui, int key, Theme theme)
    {
        int dragged = DraggedStock();
        int gap = dragged < 0 ? -1 : ui.DropSlot(DropCommand, Array.IndexOf(_watch, dragged));
        using (ui.Column(
            key: key,
            width: 318,
            gap: 10,
            padding: new Edges(10, 16, 10, 10),
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, padding: (8, 0), alignItems: Align.Center))
            {
                ui.Text("Watchlist", key: 1, fontSize: Look.Lead, bold: true, grow: true);
                ui.Text("8 stocks", key: 2, fontSize: Look.Caption, textColor: theme.MutedText);
            }

            using (ui.Column(key: 2, role: Role.List, label: "Watchlist", fillWidth: true, gap: 2).OnDrop(DropCommand))
            {
                // Eight places: the gap where the dragged stock would land, and the others in order around it.
                for (int place = 0, at = 0; place < StockCount; place++)
                {
                    if (place == gap)
                    {
                        ui.DropGap(key: 99, radius: 12);
                        continue;
                    }

                    if (_watch[at] == dragged)
                    {
                        at++;
                    }

                    WatchRow(ui, theme, _watch[at], at, false);
                    at++;
                }
            }

            ui.Spacer(key: 3);
            MarketIndex(ui, 4, theme);
        }
    }

    private void MarketIndex(Ui<Command> ui, int key, Theme theme)
    {
        float now = _indexDay[_dayCount - 1];
        float change = now - 1000;
        float percent = change / 10; // of 1,000
        string arrow = change >= 0 ? "▲" : "▼";
        float area = theme.IsDark ? 0.3f : 0.2f;
        ColorF tone = UpDown(theme, change);
        using (ui.Column(
            key: key,
            role: Role.Group,
            label: "Market index",
            fillWidth: true,
            gap: 8,
            padding: new Edges(8, 14, 8, 6),
            border: (new Edges(0, 1, 0, 0), theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, alignItems: Align.End))
            {
                using (ui.Column(key: 1, gap: 2, grow: true))
                {
                    ui.Text("Gallery 8 index", key: 1, fontSize: Look.Caption, bold: true, textColor: theme.MutedText);
                    ui.Text($"{now:N2}", key: 2, fontSize: Look.Heading, bold: true);
                }

                ui.Text(
                    $"{arrow} {percent:+0.00;−0.00}%",
                    key: 2,
                    padding: new Edges(0, 0, 0, 3),
                    fontSize: Look.Small,
                    bold: true,
                    textColor: tone,
                    animate: theme.Spring);
            }

            ui.Plot(
                _index,
                1.75f,
                area,
                key: 2,
                label: "Gallery 8 index today",
                fillWidth: true,
                height: 64,
                textColor: tone,
                animate: theme.Spring);
        }
    }

    private void WatchRow(Ui<Command> ui, Theme theme, int stock, int at, bool preview)
    {
        bool selected = stock == _stock;
        float change = DayChange(stock);
        ColorF tone = UpDown(theme, change);
        Element<Command> row;
        if (preview)
        {
            row = ui.Row(
                key: 1,
                width: _drag.SourceSize.X,
                height: _drag.SourceSize.Y,
                fill: theme.RaisedSurface).Lifted();
        }
        else
        {
            float fillAlpha = theme.IsDark ? 0.16f : 0.10f;
            float hoverAlpha = theme.IsDark ? 0.20f : 0.13f;
            ColorF fill = selected ? theme.Accent.WithAlpha(fillAlpha) : ColorF.Transparent;
            ColorF hoverFill = selected ? theme.Accent.WithAlpha(hoverAlpha) : theme.Hover;
            row = ui.Row(
                key: RowKeys[stock],
                label: Names[stock],
                fillWidth: true,
                fill: fill,
                hoverFill: hoverFill,
                onClick: SelectCommand(stock),
                animate: theme.Spring)
                .Role(Role.Option, selected)
                .Draggable(RowPayload + stock, DragAxis.Vertical)
                .OnKey(_rowKey, WatchKeyCommand(at))
                .Focusable();
        }

        // The row opened as it was made, either way; what both have is set here.
        using (row.Height(60).Padding(10, 0).Gap(10).AlignItems(Align.Center).Radius(12).Morph(RowMorph + stock))
        {
            using (ui.Column(key: 1, share: true, gap: 2))
            {
                ui.Text(Symbols[stock], key: 1, bold: true);
                ui.Text(Names[stock], key: 2, fontSize: Look.Caption, textColor: theme.MutedText, ellipsis: true);
            }

            ui.Plot(
                _spark[stock],
                1.5f,
                0.22f,
                key: 2,
                label: SparkLabels[stock],
                width: 64,
                height: 28,
                textColor: tone,
                animate: theme.Spring);
            using (ui.Column(key: 3, width: 78, gap: 3, alignItems: Align.End))
            {
                // The price flashes green or red for a moment when it moves; never in the drag preview.
                sbyte flash = preview ? (sbyte)0 : _flash[stock];
                float flashAlpha = theme.IsDark ? 0.28f : 0.18f;
                ColorF priceFill = flash == 0 ? tone.WithAlpha(0) : tone.WithAlpha(flashAlpha);
                float percent = change / _prevClose[stock] * 100;
                ui.Text(
                    $"{Price(stock):N2}",
                    key: 1,
                    padding: (5, 1),
                    bold: true,
                    radius: 5,
                    fill: priceFill,
                    animate: theme.Spring);
                ui.Text(
                    $"{percent:+0.00;−0.00}%",
                    key: 2,
                    padding: (6, 2),
                    fontSize: Look.Caption,
                    bold: true,
                    textColor: theme.OnAccent,
                    radius: 6,
                    fill: tone.ReadableOn(theme.OnAccent),
                    animate: theme.Spring);
            }
        }
    }

    private void RowPreview(Ui<Command> ui, Theme theme)
    {
        int stock = DraggedStock();
        if (stock < 0)
        {
            return;
        }

        using (ui.DragPreview(key: 905))
        {
            WatchRow(ui, theme, stock, 0, true);
        }
    }

    // The chart: the price, the range, the line with the area under it, the price axis on the right and the times
    // under it. Hover for a crosshair and the price at that time.
    private void ChartCard(Ui<Command> ui, int key, Theme theme)
    {
        int stock = _stock;
        float last = _chartTarget[_chartCount - 1];
        float baseline = RangeBase(stock, _range);
        bool hovering = _hover >= 0 && _hover < _chartCount;
        float shown = hovering ? _chartTarget[_hover] : last;
        float change = shown - baseline;
        string arrow = change >= 0 ? "▲" : "▼";
        float percent = change / baseline * 100;
        ColorF tone = UpDown(theme, last - baseline);
        using (ui.Column(
            key: key,
            fillWidth: true,
            gap: 16,
            padding: 24,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 16, wrapItems: true, alignItems: Align.Start))
            {
                using (ui.Column(key: 1, gap: 4, grow: true))
                {
                    using (ui.Row(key: 1, gap: 10, alignItems: Align.Center))
                    {
                        ColorF chip = theme.Accent.WithAlpha(theme.IsDark ? 0.18f : 0.10f);
                        ui.Text(
                            Symbols[stock],
                            key: 1,
                            padding: (8, 3),
                            fontSize: Look.Caption,
                            bold: true,
                            textColor: theme.Readable(theme.Accent, chip),
                            radius: 6,
                            fill: chip);
                        ui.Text(Names[stock], key: 2, fontSize: Look.Lead, bold: true, ellipsis: true);
                    }

                    using (ui.Row(key: 2, gap: 12, alignItems: Align.End))
                    {
                        ui.Text($"{shown:N2}", key: 1, fontSize: 40, bold: true);
                        ui.Text(
                            $"{arrow} {Math.Abs(change):N2} ({percent:+0.00;−0.00}%)",
                            key: 2,
                            padding: new Edges(0, 0, 0, 8),
                            fontSize: Look.Lead,
                            bold: true,
                            textColor: UpDown(theme, change),
                            animate: theme.Spring);
                    }

                    if (hovering)
                    {
                        HoverTime(ui, 3, theme, _hover);
                    }
                    else
                    {
                        ui.Text(
                            $"{Sectors[stock]} · {RangeSpans[_range]}",
                            key: 3,
                            fontSize: Look.Small,
                            wrap: true,
                            textColor: theme.MutedText);
                    }
                }

                using (ui.Segmented(key: 2, label: "Range"))
                {
                    for (int range = 0; range < RangeNames.Length; range++)
                    {
                        ui.Segment(
                            _range == range,
                            PickRangeCommand(range),
                            RangeNames[range],
                            key: range + 1,
                            tooltip: RangeLabels[range]);
                    }
                }
            }

            float plotW = MathF.Max(40, _chartW - ChartGutter);
            ChartPlot(ui, theme, stock, tone, hovering, plotW);
            ChartTimes(ui, theme, plotW);
        }
    }

    // The plot: price lines at round numbers labelled on the right, yesterday's close dashed on the day's chart, the
    // line, and a dot at its end or a crosshair where the pointer is. The grid, the dots and the crosshair follow the
    // line exactly as it eases, so they snap rather than spring.
    private void ChartPlot(Ui<Command> ui, Theme theme, int stock, ColorF tone, bool hovering, float plotW)
    {
        float height = ChartHeight;
        using (ui.Column(
            key: "stocks.chart",
            fillWidth: true,
            height: height,
            clip: true,
            cursor: PointerCursor.Crosshair)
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
                ui.Box(
                    key: 10 + line,
                    role: Role.Decoration,
                    width: plotW,
                    height: 1,
                    fill: theme.Border.WithAlpha(0.7f),
                    absolute: (0, y));
                ui.Text(
                    $"{price:N2}",
                    key: 20 + line,
                    role: Role.Decoration,
                    fontSize: Look.Caption,
                    textColor: theme.MutedText,
                    opacity: covered ? 0 : 1,
                    absolute: (plotW + 10, y - 9));
            }

            if (_range == 0)
            {
                // Yesterday's close, dashed.
                float y = PriceY(_prevClose[stock]);
                ui.Box(
                    key: 30,
                    role: Role.Decoration,
                    width: plotW,
                    height: 1,
                    border: (new Edges(0, 1, 0, 0), theme.MutedText.WithAlpha(0.8f)),
                    absolute: (0, y)).BorderLine(BorderLine.Dashed);
                bool covered = MathF.Abs(y - hoverY) < 22;
                ui.Text(
                    $"{_prevClose[stock]:N2}",
                    key: 31,
                    role: Role.Decoration,
                    tooltip: "Previous close",
                    padding: (6, 3),
                    fontSize: Look.Caption,
                    bold: true,
                    textColor: theme.MutedText,
                    opacity: covered ? 0 : 1,
                    radius: 5,
                    fill: theme.Surface,
                    border: (1, theme.MutedText.WithAlpha(0.6f)),
                    absolute: (plotW + 4, y - 11));
            }

            float area = theme.IsDark ? 0.32f : 0.22f;
            ui.Plot(
                _chart,
                2.25f,
                area,
                key: 1,
                label: ChartLabels[stock],
                width: plotW,
                height: height,
                textColor: tone,
                animate: theme.Spring,
                absolute: (0, 0));
            if (!hovering)
            {
                // Now: a dot at the end of the line.
                float x = _chart.XOf(_chartCount - 1) * plotW;
                float y = (1 - _chart.YOf(_chartShow[_chartCount - 1])) * height;
                ui.Box(
                    key: 32,
                    size: 20,
                    radius: 10,
                    fill: tone.WithAlpha(0.2f),
                    role: Role.Decoration,
                    absolute: (x - 10, y - 10));
                ui.Box(key: 33, size: 8, radius: 4, fill: tone, role: Role.Decoration, absolute: (x - 4, y - 4));
            }
            else
            {
                // The crosshair, a ring on the line, and the price there on the axis.
                float x = _chart.XOf(_hover) * plotW;
                float y = (1 - _chart.YOf(_chartShow[_hover])) * height;
                ui.Box(
                    key: 40,
                    width: 1,
                    height: height,
                    fill: theme.Text.WithAlpha(0.35f),
                    role: Role.Decoration,
                    absolute: (x, 0));
                ui.Box(
                    key: 41,
                    width: plotW,
                    height: 1,
                    fill: theme.Text.WithAlpha(0.18f),
                    role: Role.Decoration,
                    absolute: (0, y));
                ui.Box(
                    key: 42,
                    role: Role.Decoration,
                    size: 12,
                    radius: 6,
                    fill: theme.Surface,
                    border: (3, tone),
                    absolute: (x - 6, y - 6));
                ui.Text(
                    $"{_chartShow[_hover]:N2}",
                    key: 43,
                    role: Role.Decoration,
                    padding: (6, 3),
                    fontSize: Look.Caption,
                    bold: true,
                    textColor: theme.OnAccent,
                    radius: 5,
                    fill: tone,
                    absolute: (plotW + 4, y - 11));
            }

            // A price's height in the plot, on the eased range.
            float PriceY(float price) => (1 - ((price - low) / (high - low))) * height;
        }
    }

    // Times along the bottom.
    private void ChartTimes(Ui<Command> ui, Theme theme, float plotW)
    {
        using (ui.Column(key: 3, fillWidth: true, height: 16, role: Role.Decoration).Snap())
        {
            (int At, string Text)[] axis = _axis[_range];
            int slots = RangePoints[_range];
            for (int i = 0; i < axis.Length; i++)
            {
                float x = (axis[i].At / (float)(slots - 1) * plotW) - 16; // about centred on its point
                ui.Text(axis[i].Text, key: i + 1, fontSize: Look.Caption, textColor: theme.MutedText, absolute: (x, 0));
            }
        }
    }

    // When the chart's point `i` is: a time today, a day and time, or a day, by the range.
    private void HoverTime(Ui<Command> ui, int key, Theme theme, int point)
    {
        Element<Command> text;
        switch (_range)
        {
            case 0:
                {
                    int minutes = OpenMinutes + (point * 5);
                    text = ui.Text($"Today, {minutes / 60}:{minutes % 60:00}");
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
                        text = ui.Text($"Today, {minutes / 60}:{minutes % 60:00}");
                    }
                    else
                    {
                        text = ui.Text($"{_tradeDays[day]:ddd d MMM}, {minutes / 60}:{minutes % 60:00}");
                    }

                    break;
                }
            case 3 or 4 when point < _chartCount - 1:
                text = ui.Text($"{_tradeDays[YearDays - RangeDays[_range] + point]:ddd d MMM yyyy}");
                break;
            default:
                {
                    // The last point: the price now.
                    int minutes = OpenMinutes + ((_dayCount - 1) * 5);
                    text = ui.Text($"Now, {minutes / 60}:{minutes % 60:00}");
                    break;
                }
        }

        text.Key(key).FontSize(Look.Small).TextColor(theme.MutedText);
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
    private void StatsCard(Ui<Command> ui, int key, Theme theme)
    {
        int stock = _stock;
        float price = Price(stock);
        // Half the row where the cards sit side by side, the full width stacked.
        bool stacked = ui.Below(CardsSideBySide);
        using (ui.Column(
            key: key,
            fillWidth: stacked,
            share: !stacked,
            padding: 24,
            gap: 14,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            ui.Text("Key stats", key: 1, fontSize: Look.Lead, bold: true);
            using (ui.Grid(key: 2, gap: 10, fillWidth: true, columns: 2))
            {
                using (Stat(ui, 1, theme, "Open"))
                {
                    ui.Text($"{DayOpen(stock):N2}", key: 2, bold: true);
                }

                using (Stat(ui, 2, theme, "Prev close"))
                {
                    ui.Text($"{_prevClose[stock]:N2}", key: 2, bold: true);
                }

                using (Stat(ui, 3, theme, "Day high"))
                {
                    ui.Text($"{DayHigh(stock):N2}", key: 2, bold: true);
                }

                using (Stat(ui, 4, theme, "Day low"))
                {
                    ui.Text($"{DayLow(stock):N2}", key: 2, bold: true);
                }

                using (Stat(ui, 5, theme, "Volume"))
                {
                    ui.Text($"{_dayVolume[stock]:0.0}M", key: 2, bold: true);
                }

                using (Stat(ui, 6, theme, "Market cap"))
                {
                    ui.Text($"{price * BillionsOfShares[stock]:N1}B", key: 2, bold: true);
                }

                using (Stat(ui, 7, theme, "P/E"))
                {
                    // No P/E for a company losing money.
                    Element<Command> ratio = Earnings[stock] > 0
                        ? ui.Text($"{price / Earnings[stock]:0.0}")
                        : ui.Text("—");
                    ratio.Key(2).Bold();
                }

                using (Stat(ui, 8, theme, "You hold"))
                {
                    ui.Text($"{_held[stock]} shares", key: 2, bold: true);
                }
            }

            // The price's place in the year's range, 0 at the low and 1 at the high.
            float low = _yearLow[stock];
            float high = _yearHigh[stock];
            float position = high > low ? (price - low) / (high - low) : 0.5f;
            // The bar's width, from the chart's: this card's share of the chart card (the chart and 24 px of padding
            // each side) after the 20 px gap, less this card's padding and the 4 px marker.
            float track = ((_chartW + 48 - 20) / 2) - 48 - 4;
            ColorF from = theme.Error.WithAlpha(0.7f);
            ColorF to = theme.Success.WithAlpha(0.7f);
            using (ui.Column(key: 3, role: Role.Group, label: "52-week range", fillWidth: true, gap: 8))
            {
                using (ui.Row(key: 1, fillWidth: true))
                {
                    ui.Text("52-week range", key: 1, fontSize: Look.Small, textColor: theme.MutedText, grow: true);
                    ui.Text($"{low:N2} – {high:N2}", key: 2, fontSize: Look.Small);
                }

                using (ui.Column(key: 2, fillWidth: true, height: 12))
                {
                    ui.Box(
                        key: 1,
                        role: Role.Decoration,
                        fillWidth: true,
                        height: 4,
                        radius: 2,
                        absolute: (0, 4)).LinearGradient(from, to, 90);
                    ui.Box(
                        key: 2,
                        role: Role.Decoration,
                        width: 4,
                        height: 12,
                        radius: 2,
                        fill: theme.Text,
                        animate: theme.Spring,
                        absolute: (position * track, 0));
                }
            }
        }
    }

    // A stat's name over its value: the value goes in the scope.
    private static Element<Command> Stat(Ui<Command> ui, int key, Theme theme, string name)
    {
        Element<Command> cell = ui.Column(key: key, gap: 3);
        ui.Text(name, key: 1, fontSize: Look.Small, textColor: theme.MutedText);
        return cell;
    }

    // Buy or sell: at the market now, or a limit that waits for its price.
    private void TicketCard(Ui<Command> ui, int key, Theme theme)
    {
        int stock = _stock;
        double price = Price(stock);
        double at = _limitOrder ? _orderLimit.Value : price;
        int qty = (int)_orderShares.Value;
        double total = qty * at;
        bool canPlace = _sell ? qty <= _held[stock] : total <= _cash;
        // Half the row where the cards sit side by side, the full width stacked.
        bool stacked = ui.Below(CardsSideBySide);
        using (ui.Column(
            key: key,
            role: Role.Group,
            label: "Order",
            fillWidth: stacked,
            share: !stacked,
            padding: 24,
            gap: 14,
            radius: Look.CardRadius,
            fill: theme.Surface,
            border: (1, theme.Border)))
        {
            using (ui.Row(key: 1, fillWidth: true, gap: 12, alignItems: Align.Center))
            {
                ui.Text($"Trade {Symbols[stock]}", key: 1, fontSize: Look.Lead, bold: true, grow: true);
                using (ui.Segmented(key: 2, label: "Side"))
                {
                    ui.Segment(!_sell, PickSideCommand(false), "Buy", key: 1);
                    ui.Segment(_sell, PickSideCommand(true), "Sell", key: 2);
                }
            }

            using (ui.Row(key: 2, fillWidth: true, gap: 12, alignItems: Align.End, wrapItems: true))
            {
                using (ui.Column(key: 1, gap: 6))
                {
                    ui.Text("Shares", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                    ui.NumberField(_orderShares, key: 2, width: 110, label: "Shares");
                }

                using (ui.Column(key: 2, gap: 6))
                {
                    ui.Text("Order type", key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                    using (ui.Segmented(key: 2, label: "Order type"))
                    {
                        ui.Segment(!_limitOrder, PickLimitOrderCommand(false), "Market", key: 1);
                        ui.Segment(_limitOrder, PickLimitOrderCommand(true), "Limit", key: 2);
                    }
                }
            }

            if (_limitOrder)
            {
                using (ui.Column(key: 3, gap: 6))
                {
                    string limitName = _sell ? "Sell at or above" : "Buy at or below";
                    ui.Text(limitName, key: 1, fontSize: Look.Small, textColor: theme.MutedText);
                    ui.NumberField(_orderLimit, key: 2, width: 140, label: "Limit price");
                }
            }

            using (ui.Column(key: 4, fillWidth: true, gap: 6, padding: new Edges(0, 4, 0, 0)))
            {
                using (TicketLine(ui, 1, theme, "Market price"))
                {
                    ui.Text($"{price:N2}", key: 2, fontSize: Look.Small, bold: true);
                }

                using (TicketLine(ui, 2, theme, _sell ? "Estimated proceeds" : "Estimated cost"))
                {
                    ui.Text($"${total:N2}", key: 2, fontSize: Look.Small, bold: true);
                }

                if (_sell)
                {
                    using (TicketLine(ui, 3, theme, "You hold"))
                    {
                        ui.Text($"{_held[stock]} shares", key: 2, fontSize: Look.Small, bold: true);
                    }
                }
                else
                {
                    using (TicketLine(ui, 3, theme, "Buying power"))
                    {
                        ui.Text($"${_cash:N2}", key: 2, fontSize: Look.Small, bold: true);
                    }
                }
            }

            if (!canPlace)
            {
                string why = _sell ? "You don't hold that many shares." : "That's more than your buying power.";
                ui.Text(why, key: 5, fontSize: Look.Small, textColor: theme.Error);
            }

            string review = _sell ? "Review sale" : "Review purchase";
            ui.Button(
                ReviewCommand,
                review,
                ButtonKind.Primary,
                key: 6,
                fillWidth: true,
                disabled: !canPlace || qty < 1);
            if (_openOrders > 0)
            {
                OpenOrders(ui, theme);
            }
        }
    }

    private void OpenOrders(Ui<Command> ui, Theme theme)
    {
        using (ui.Column(key: 7, role: Role.List, label: "Open orders", fillWidth: true, gap: 6))
        {
            ui.Text("Open orders", key: 100, fontSize: Look.Small, bold: true, textColor: theme.MutedText);
            for (int order = 0; order < _openOrders; order++)
            {
                string side = _ordSell[order] ? "Sell" : "Buy";
                string symbol = Symbols[_ordStock[order]];
                using (ui.Row(
                    key: order + 1,
                    role: Role.ListItem,
                    label: "Open order",
                    fillWidth: true,
                    gap: 8,
                    alignItems: Align.Center,
                    padding: (10, 6),
                    radius: 8,
                    fill: theme.Hover))
                {
                    ui.Text(
                        $"{side} {_ordQty[order]} {symbol} at {_ordLimit[order]:N2}",
                        key: 1,
                        fontSize: Look.Small,
                        grow: true);
                    ui.Button(CancelOrderCommand(order), "Cancel", key: 2);
                }
            }
        }
    }

    // A name on the left and its value on the right: the value goes in the scope.
    private static Element<Command> TicketLine(Ui<Command> ui, int key, Theme theme, string name)
    {
        Element<Command> line = ui.Row(key: key, fillWidth: true);
        ui.Text(name, key: 1, fontSize: Look.Small, textColor: theme.MutedText, grow: true);
        return line;
    }

    private void ReviewDialog(Ui<Command> ui, Theme theme)
    {
        int stock = _stock;
        int qty = (int)_orderShares.Value;
        double at = _limitOrder ? _orderLimit.Value : Price(stock);
        using (ui.Dialog(
            key: 906,
            width: 420,
            onDismiss: CloseReviewCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            ui.DialogTitle(_sell ? "Review your sale" : "Review your purchase");
            using (ui.Column(key: 2, fillWidth: true, gap: 8))
            {
                using (TicketLine(ui, 1, theme, "Stock"))
                {
                    ui.Text($"{Symbols[stock]} · {Names[stock]}", key: 2, fontSize: Look.Small, bold: true);
                }

                using (TicketLine(ui, 2, theme, _sell ? "Sell" : "Buy"))
                {
                    ui.Text($"{qty} shares", key: 2, fontSize: Look.Small, bold: true);
                }

                using (TicketLine(ui, 3, theme, "Order"))
                {
                    Element<Command> order = _limitOrder
                        ? ui.Text($"Limit at {at:N2}")
                        : ui.Text($"Market, about {at:N2}");
                    order.Key(2).FontSize(Look.Small).Bold();
                }

                using (TicketLine(ui, 4, theme, _sell ? "You get about" : "You pay about"))
                {
                    ui.Text($"${qty * at:N2}", key: 2, fontSize: Look.Small, bold: true);
                }
            }

            string when = _limitOrder
                ? "It waits until the price gets there, and fills then."
                : "It fills now, at the price when you place it.";
            ui.Text(when, key: 3, fontSize: Look.Small, textColor: theme.MutedText, wrap: true);
            using (ui.Row(key: 4, gap: 8, justify: Justify.End, fillWidth: true))
            {
                ui.Button(CloseReviewCommand, "Cancel", key: 1);
                string place = _sell ? "Place sale" : "Place purchase";
                ui.Button(PlaceCommand, place, ButtonKind.Primary, key: 2).Default();
            }
        }
    }

    // What you hold, worth what, and how it has done today and since you bought it.
    private static readonly string[] HoldingHeads =
        ["Stock", "Shares", "Avg cost", "Price", "Value", "Today", "Return"];

    private void HoldingsCard(Ui<Command> ui, int key, Theme theme)
    {
        using (Card(ui, key, "Holdings", "Click a row to chart it. Values move with the price."))
        using (ui.Column(key: 1, role: Role.Table, label: "Holdings", fillWidth: true, gap: 2))
        {
            using (ui.Row(key: 1, fillWidth: true, padding: (12, 6)))
            {
                for (int column = 0; column < HoldingHeads.Length; column++)
                {
                    TextAlign align = column == 0 ? TextAlign.Start : TextAlign.End;
                    ui.Text(
                        HoldingHeads[column],
                        key: column + 1,
                        share: true,
                        fontSize: Look.Caption,
                        bold: true,
                        textColor: theme.MutedText,
                        textAlign: align);
                }
            }

            float selectedAlpha = theme.IsDark ? 0.12f : 0.07f;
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
                ColorF fill = stock == _stock ? theme.Accent.WithAlpha(selectedAlpha) : ColorF.Transparent;
                using (ui.Row(
                    key: 10 + stock,
                    role: Role.TableRow,
                    label: Names[stock],
                    fillWidth: true,
                    padding: (12, 10),
                    alignItems: Align.Center,
                    radius: 10,
                    fill: fill,
                    hoverFill: theme.Hover,
                    onClick: SelectCommand(stock)))
                {
                    using (ui.Row(key: 1, share: true, gap: 8, alignItems: Align.Center))
                    {
                        ui.Text(Symbols[stock], key: 1, bold: true);
                        ui.Text(
                            Names[stock],
                            key: 2,
                            fontSize: Look.Caption,
                            textColor: theme.MutedText,
                            ellipsis: true);
                    }

                    HoldingCell(ui, 2, ui.Text($"{_held[stock]}"));
                    HoldingCell(ui, 3, ui.Text($"{_cost[stock]:N2}"));
                    HoldingCell(ui, 4, ui.Text($"{price:N2}"));
                    HoldingCell(ui, 5, ui.Text($"{value:N2}")).Bold();
                    HoldingCell(ui, 6, ui.Text($"{today:+#,0.00;−#,0.00}"))
                        .TextColor(UpDown(theme, today)).Animate(theme.Spring);
                    HoldingCell(ui, 7, ui.Text($"{gain:+#,0.00;−#,0.00}"))
                        .TextColor(UpDown(theme, gain)).Animate(theme.Spring);
                }
            }

            if (shown == 0)
            {
                ui.Text(
                    "Nothing yet. Buy a stock and it shows here.",
                    key: 99,
                    padding: (12, 10),
                    fontSize: Look.Small,
                    textColor: theme.MutedText);
            }
        }
    }

    private static Element<Command> HoldingCell(Ui<Command> ui, int key, Element<Command> text) =>
        text.Key(key).Share().TextAlign(TextAlign.End);

    [Command]
    private void Select(UiContext ui, int stock)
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

        ChartRetarget(ui.Now, rescale: true);
    }

    [Command]
    private void PickRange(UiContext ui, int range)
    {
        if (range == _range)
        {
            return;
        }

        _range = range;
        _hover = -1;
        ChartRetarget(ui.Now);
    }

    [Command]
    private void ChartResized()
    {
        if (_tree.TryGetLaidOutBounds("stocks.chart", out RectF chart))
        {
            _chartW = chart.Width;
        }
    }

    [Command]
    private void ChartHover()
    {
        float plotWidth = _chartW - ChartGutter;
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

    // Up and Down pick the stock above or below; Alt+Up and Alt+Down move it in the list.
    [Command]
    private void WatchKey(UiContext ui, int at)
    {
        int step = 0;
        if (_rowKey.Is(Keys.Up) || _rowKey.Is(Keys.Up, KeyModifiers.Alt))
        {
            step = -1;
        }
        else if (_rowKey.Is(Keys.Down) || _rowKey.Is(Keys.Down, KeyModifiers.Alt))
        {
            step = 1;
        }

        if (step == 0 || at + step < 0 || at + step >= StockCount)
        {
            _rowKey.Handled = step != 0; // an arrow at either end is still ours; any other key isn't
            return;
        }

        int stock = _watch[at];
        if (_rowKey.Modifiers == KeyModifiers.Alt)
        {
            Reorder.Move(_watch.AsSpan(), at, at + step);
        }
        else
        {
            stock = _watch[at + step];
            if (stock != _stock)
            {
                _stock = stock;
                _hover = -1;
                ChartRetarget(ui.Now, rescale: true);
            }
        }

        _tree.FocusKeyed(RowKeys[stock], ui.Now);
    }
}
