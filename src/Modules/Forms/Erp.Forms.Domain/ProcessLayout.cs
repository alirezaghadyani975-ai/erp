namespace Erp.Forms.Domain;

/// <summary>جای یک مرحله در نقشه (گوشه بالا و شروع کارت).</summary>
public sealed record PlacedNode(ProcessNode Node, double X, double Y);

/// <summary>یک خط نقشه.</summary>
/// <param name="From">کلید مرحله مبدأ؛ null = شروع.</param>
/// <param name="Slots">شماره خروجی‌هایی از مبدأ که همین خط را می‌سازند (ترتیب <see cref="ProcessNode.Links"/>).</param>
/// <param name="Path">مسیر SVG.</param>
/// <param name="IsBack">برگشت به مرحله قبل.</param>
public sealed record PlacedEdge(string? From, string To, IReadOnlyList<int> Slots, string? Label, string Path, double LabelX, double LabelY, double PlusX, double PlusY, bool IsBack);

/// <summary>
/// چیدن خودکار نقشه فرایند از بالا به پایین: هر مرحله زیر آخرین مرحله قبلی‌اش، شاخه‌ها کنار هم (اولی سمت راست) و برگشت‌ها از کنار نقشه.
/// کاربر چیزی را جابه‌جا نمی‌کند؛ نقشه همیشه از روی خود طرح ساخته می‌شود.
/// </summary>
public sealed class ProcessLayout
{
    public const double NodeWidth = 196, NodeHeight = 62, LayerGap = 76, ColumnGap = 24, Margin = 24, StartSize = 34;
    private const double DummyWidth = 30, Lane = 26;

    public List<PlacedNode> Nodes { get; } = [];
    public List<PlacedEdge> Edges { get; } = [];
    public double Width { get; private set; }
    public double Height { get; private set; }
    /// <summary>مرکز دایره شروع.</summary>
    public double StartX { get; private set; }

    /// <summary>خانه یک لایه: مرحله، یا جای عبور خطی که از روی لایه‌ها می‌گذرد.</summary>
    private sealed class Cell
    {
        public ProcessNode? Node;
        public int Layer;
        public double X;
        public readonly List<Cell> Up = [], Down = [];
        public double Width => Node is null ? DummyWidth : NodeWidth;
    }

    public ProcessLayout(ProcessDefinition p)
    {
        if (p.Find(p.First) is null) { Height = 120; Width = NodeWidth + 2 * Margin; StartX = Width / 2; if (p.Nodes.Count == 0) return; }
        var layer = Layers(p, out var back);
        var cells = p.Nodes.ToDictionary(n => n.Key, n => new Cell { Node = n, Layer = layer[n.Key] });
        var grid = new List<List<Cell>>();
        void Put(Cell c)
        {
            while (grid.Count <= c.Layer) grid.Add([]);
            grid[c.Layer].Add(c);
        }
        foreach (var n in Ordered(p)) Put(cells[n.Key]);

        // خط‌های هم‌مبدأ و هم‌مقصد یکی می‌شوند؛ خط بلند در هر لایه میانی یک خانه می‌گیرد تا از روی مرحله‌ها رد نشود
        var routes = new List<(ProcessNode From, string To, List<int> Slots, string? Label, List<Cell>? Via)>();
        foreach (var n in p.Nodes)
            foreach (var g in n.Links().Select((l, i) => (l.Label, l.To, Slot: i)).Where(l => l.To is not null && cells.ContainsKey(l.To) && l.To != n.Key).GroupBy(l => l.To!))
            {
                var label = string.Join("، ", g.Select(l => l.Label).Where(l => !string.IsNullOrWhiteSpace(l)));
                List<Cell>? via = null;
                if (!back.Contains((n.Key, g.Key)))
                {
                    via = [cells[n.Key]];
                    for (var i = layer[n.Key] + 1; i < layer[g.Key]; i++) { var d = new Cell { Layer = i }; Put(d); via.Add(d); }
                    via.Add(cells[g.Key]);
                    for (var i = 1; i < via.Count; i++) { via[i - 1].Down.Add(via[i]); via[i].Up.Add(via[i - 1]); }
                }
                routes.Add((n, g.Key, g.Select(l => l.Slot).ToList(), label.Length == 0 ? null : label, via));
            }

        Order(grid);
        Place(grid);

        var backs = routes.Count(r => r.Via is null);
        var min = grid.SelectMany(l => l).Select(c => c.X - c.Width / 2).DefaultIfEmpty(0).Min();
        var max = grid.SelectMany(l => l).Select(c => c.X + c.Width / 2).DefaultIfEmpty(0).Max();
        // راست به چپ: اولین شاخه سمت راست؛ برگشت‌ها سمت چپ نقشه
        var left = Margin + (backs == 0 ? 0 : backs * Lane + 60);
        foreach (var c in grid.SelectMany(l => l)) c.X = max - c.X + left;
        Width = max - min + left + Margin;
        double Top(int l) => Margin + StartSize + 30 + l * (NodeHeight + LayerGap);
        Height = Top(grid.Count - 1) + NodeHeight + Margin;

        foreach (var c in cells.Values) Nodes.Add(new PlacedNode(c.Node!, c.X - NodeWidth / 2, Top(c.Layer)));
        if (p.Find(p.First) is not null)
        {
            var first = cells[p.First!];
            StartX = first.X;
            var (from, to) = (Margin + StartSize, Top(first.Layer));
            Edges.Add(new PlacedEdge(null, p.First!, [], null, F($"M {first.X} {from} L {first.X} {to}"), first.X, from, first.X, (from + to) / 2, false));
        }

        var laneNo = 0;
        foreach (var r in routes)
        {
            var source = cells[r.From.Key];
            if (r.Via is { } via)
            {
                // خروجی‌های یک مرحله کنار هم از زیر کارت بیرون می‌آیند تا برچسب‌ها روی هم نیفتند
                var siblings = routes.Where(x => x.From == r.From && x.Via is not null).OrderBy(x => x.Via![1].X).ToList();
                var at = source.X + (siblings.IndexOf(r) - (siblings.Count - 1) / 2.0) * Math.Min(64, (NodeWidth - 24) / siblings.Count);
                var (x, y) = (at, Top(source.Layer) + NodeHeight);
                var path = F($"M {x} {y}");
                foreach (var c in via.Skip(1))
                {
                    var next = Top(c.Layer);
                    path += Curve(x, y, c.X, next);
                    if (c.Node is null) path += F($" L {c.X} {next + NodeHeight}");
                    (x, y) = (c.X, c.Node is null ? next + NodeHeight : next);
                }
                var target = via[1].X;
                var startY = Top(source.Layer) + NodeHeight;
                Edges.Add(new PlacedEdge(r.From.Key, r.To, r.Slots, r.Label, path, at + (target - at) * 0.62, startY + LayerGap * 0.46, at + (target - at) * 0.94, startY + LayerGap * 0.8, false));
            }
            else
            {
                var target = cells[r.To];
                var lane = Margin + laneNo++ * Lane;
                var (sx, sy, tx, ty) = (source.X - NodeWidth / 2, Top(source.Layer) + NodeHeight / 2 + 8, target.X - NodeWidth / 2, Top(target.Layer) + NodeHeight / 2 - 8);
                // از بین لایه‌ها به کنار می‌رود تا از روی کارت‌های هم‌ردیف رد نشود
                var out_ = Top(source.Layer) + NodeHeight + 10 + laneNo % 3 * 5;
                var in_ = Top(target.Layer) - 12 - laneNo % 3 * 5;
                var clear = grid[source.Layer].Where(c => c.Node is not null && c != source).All(c => c.X > source.X);
                var clearIn = grid[target.Layer].Where(c => c.Node is not null && c != target).All(c => c.X > target.X);
                var path = clear ? F($"M {sx} {sy} H {lane + 8} Q {lane} {sy} {lane} {sy - 8}") : F($"M {source.X - 60} {Top(source.Layer) + NodeHeight} V {out_ - 6} Q {source.X - 60} {out_} {source.X - 66} {out_} H {lane + 8} Q {lane} {out_} {lane} {out_ - 8}");
                path += clearIn ? F($" V {ty + 8} Q {lane} {ty} {lane + 8} {ty} H {tx}") : F($" V {in_ + 8} Q {lane} {in_} {lane + 8} {in_} H {target.X - 66} Q {target.X - 60} {in_} {target.X - 60} {in_ + 6} V {Top(target.Layer)}");
                // برچسب روی بخش افقی بلندتر می‌نشیند تا زیر کارت نرود
                var (startEnd, endEnd) = (clear ? sx : source.X - 66, clearIn ? tx : target.X - 66);
                var (labelX, labelY) = startEnd >= endEnd ? ((startEnd + lane) / 2, clear ? sy : out_) : ((endEnd + lane) / 2, clearIn ? ty : in_);
                Edges.Add(new PlacedEdge(r.From.Key, r.To, r.Slots, r.Label, path, labelX, labelY, lane, (sy + ty) / 2, true));
            }
        }
    }

    private static string F(FormattableString s) => FormattableString.Invariant(s);

    private static string Curve(double x1, double y1, double x2, double y2) =>
        Math.Abs(x1 - x2) < 1 ? F($" L {x2} {y2}") : F($" C {x1} {y1 + (y2 - y1) * 0.55} {x2} {y2 - (y2 - y1) * 0.55} {x2} {y2}");

    /// <summary>لایه = بلندترین مسیر از شروع بدون خط‌های برگشت. مرحله‌ای که راهی به آن نیست پایین نقشه می‌آید.</summary>
    private static Dictionary<string, int> Layers(ProcessDefinition p, out HashSet<(string, string)> back)
    {
        var found = back = [];
        var state = new Dictionary<string, int>();
        var order = new List<string>();
        void Visit(string key)
        {
            state[key] = 1;
            foreach (var (_, to) in p.Find(key)!.Links())
            {
                if (to is null || p.Find(to) is null || to == key) continue;
                if (state.GetValueOrDefault(to) == 1) found.Add((key, to));
                else if (state.GetValueOrDefault(to) == 0) Visit(to);
            }
            state[key] = 2;
            order.Add(key);
        }
        if (p.Find(p.First) is not null) Visit(p.First!);
        var reached = order.Count;
        foreach (var n in p.Nodes) if (state.GetValueOrDefault(n.Key) == 0) Visit(n.Key);
        order.Reverse();
        var layer = p.Nodes.ToDictionary(n => n.Key, _ => 0);
        foreach (var key in order)
            foreach (var (_, to) in p.Find(key)!.Links())
                if (to is not null && layer.ContainsKey(to) && to != key && !found.Contains((key, to))) layer[to] = Math.Max(layer[to], layer[key] + 1);
        // جزیره‌های وصل‌نشده زیر نقشه اصلی
        var main = p.First is null ? [] : p.Reachable(p.First).Append(p.First).ToHashSet();
        var bottom = main.Count == 0 ? 0 : main.Where(layer.ContainsKey).Select(k => layer[k]).DefaultIfEmpty(-1).Max() + 1;
        foreach (var n in p.Nodes.Where(n => !main.Contains(n.Key))) layer[n.Key] += bottom;
        return layer;
    }

    /// <summary>ترتیب اولیه: پیمایش از شروع، شاخه اول جلوتر.</summary>
    private static IEnumerable<ProcessNode> Ordered(ProcessDefinition p)
    {
        var seen = new HashSet<string>();
        var stack = new Stack<string>();
        foreach (var root in p.Nodes.Select(n => n.Key).Prepend(p.First).OfType<string>())
        {
            stack.Push(root);
            while (stack.TryPop(out var key))
            {
                if (p.Find(key) is not { } n || !seen.Add(key)) continue;
                yield return n;
                foreach (var (_, to) in n.Links().Reverse()) if (to is not null) stack.Push(to);
            }
        }
    }

    /// <summary>کم کردن تقاطع خط‌ها: ترتیب هر لایه با میانگین جای همسایه‌هایش؛ بهترین چیدمان همه دورها می‌ماند.</summary>
    private static void Order(List<List<Cell>> grid)
    {
        var best = grid.Select(r => r.ToList()).ToList();
        var fewest = Crossings(grid);
        for (var pass = 0; pass < 16 && fewest > 0; pass++)
        {
            var down = pass % 2 == 0;
            for (var i = down ? 1 : grid.Count - 2; i >= 0 && i < grid.Count; i += down ? 1 : -1)
            {
                var neighbours = grid[down ? i - 1 : i + 1].Select((c, x) => (c, x)).ToDictionary(t => t.c, t => t.x);
                var keys = grid[i].Select((c, x) =>
                {
                    var near = (down ? c.Up : c.Down).Where(neighbours.ContainsKey).Select(n => (double)neighbours[n]).ToList();
                    return (Cell: c, Key: near.Count == 0 ? x : near.Average(), Index: x);
                }).OrderBy(t => t.Key).ThenBy(t => pass % 4 < 2 ? t.Index : -t.Index).Select(t => t.Cell).ToList();
                grid[i].Clear();
                grid[i].AddRange(keys);
            }
            // جابه‌جا کردن دو خانه کنار هم وقتی تقاطع را کم می‌کند
            foreach (var row in grid)
                for (var i = 0; i + 1 < row.Count; i++)
                {
                    var before = Crossings(grid);
                    (row[i], row[i + 1]) = (row[i + 1], row[i]);
                    if (Crossings(grid) >= before) (row[i], row[i + 1]) = (row[i + 1], row[i]);
                }
            if (Crossings(grid) is var now && now < fewest) (best, fewest) = (grid.Select(r => r.ToList()).ToList(), now);
        }
        for (var i = 0; i < grid.Count; i++) (grid[i], _) = (best[i], 0);
    }

    private static int Crossings(List<List<Cell>> grid)
    {
        var total = 0;
        for (var i = 0; i + 1 < grid.Count; i++)
        {
            var at = grid[i + 1].Select((c, x) => (c, x)).ToDictionary(t => t.c, t => t.x);
            var ends = grid[i].SelectMany((c, x) => c.Down.Where(at.ContainsKey).Select(d => (From: x, To: at[d]))).ToList();
            for (var a = 0; a < ends.Count; a++)
                for (var b = a + 1; b < ends.Count; b++)
                    if ((ends[a].From - ends[b].From) * (ends[a].To - ends[b].To) < 0) total++;
        }
        return total;
    }

    /// <summary>جای افقی: هر خانه تا حد ممکن زیر همسایه‌هایش، بدون روی هم افتادن.</summary>
    private static void Place(List<List<Cell>> grid)
    {
        static double Gap(Cell a, Cell b) => (a.Width + b.Width) / 2 + ColumnGap;
        foreach (var row in grid)
            for (var i = 1; i < row.Count; i++) row[i].X = row[i - 1].X + Gap(row[i - 1], row[i]);
        for (var pass = 0; pass < 12; pass++)
        {
            var rows = pass % 2 == 0 ? grid.AsEnumerable() : Enumerable.Reverse(grid);
            foreach (var row in rows)
            {
                var wish = row.Select(c =>
                {
                    var near = (pass % 2 == 0 ? c.Up : c.Down).Concat(pass > 7 ? pass % 2 == 0 ? c.Down : c.Up : []).ToList();
                    return near.Count == 0 ? c.X : near.Average(n => n.X);
                }).ToArray();
                for (var i = 0; i < row.Count; i++) row[i].X = i == 0 ? wish[0] : Math.Max(wish[i], row[i - 1].X + Gap(row[i - 1], row[i]));
                // کل ردیف به اندازه میانگین انحراف برمی‌گردد تا به یک طرف نرود
                var shift = Enumerable.Range(0, row.Count).Average(i => wish[i] - row[i].X);
                foreach (var c in row) c.X += shift;
            }
        }
    }
}
