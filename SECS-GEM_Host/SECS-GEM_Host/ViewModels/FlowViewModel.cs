using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

public enum NodeState
{
    /// <summary>편집 화면.</summary>
    Normal,

    /// <summary>실행 화면: 아직(또는 끝까지) 실행되지 않음.</summary>
    Pending,
    Running,
    Paused,
    Passed,
    Branched,
    Failed,
}

public enum EdgeState
{
    /// <summary>편집 화면.</summary>
    Normal,

    /// <summary>실행 화면: 지나가지 않은 경로.</summary>
    Dimmed,

    /// <summary>실행 화면: 지나간 경로.</summary>
    Taken,

    /// <summary>실행 화면: 문제 단계에서 나간 경로.</summary>
    Problem,
}

/// <summary>단계를 넣거나 옮길 자리: 단계에서 나가는 선 위. From이 null이면 첫 단계 앞이다. Points는 나온 곳부터의 꺾인 점.</summary>
public sealed record FlowPlace(ScenarioStep? From, bool IsElse, params Point[] Points);

/// <summary>
/// 흐름도: 단계를 순서도 기호로 그리고 자동으로 배치한다. 첫 단계부터 성공·참(Next)은 아래로, 실패·거짓(Else)은 오른쪽으로.
/// 종료는 나머지를 다 놓은 뒤 이어진 단계 옆에, 첫 단계에서 이어지지 않는 단계는 맨 오른쪽 열에 둔다. 선은 꺾은선이고 화살표로 방향을 보인다.
/// </summary>
public sealed partial class FlowViewModel : ObservableObject
{
    const double CellWidth = 216, CellHeight = 72, ColumnGap = 96, RowGap = 50, LaneGap = 10;
    const double Margin = 24.5; // 좌표가 x.5여야 1px 선이 번지지 않는다
    const double Notch = 0.32; // 송신 기호의 끝과 수신 기호의 파인 깊이 (높이에 대한 비율)

    // 돌아가는 선이 쓰는 통로: 세로는 가는 단계마다 하나, 가로는 지나간 구간
    // shortcut: 세로 다섯, 가로 두 줄까지라 그보다 많으면 포개진다, 그런 흐름이 흔해지면 ColumnGap과 RowGap을 늘려 줄을 더 둔다
    readonly List<string> _lanes = new();
    readonly List<(string To, double Y, double Left, double Right)> _runs = new();
    readonly List<FlowPlace> _places = new();

    [ObservableProperty] double width;
    [ObservableProperty] double height;
    [ObservableProperty] double zoom = 1;
    [ObservableProperty] FlowNodeViewModel? selectedNode;

    /// <summary>파랗게 덧그리는 선: 끄는 것이 놓일 자리, 새로 이을 선, 메뉴를 연 선.</summary>
    [ObservableProperty] Geometry? mark;

    /// <summary>확대 콤보의 배율.</summary>
    public IReadOnlyList<double> Zooms { get; } = new[] { 0.5, 0.75, 1, 1.25, 1.5 };

    public ObservableCollection<FlowNodeViewModel> Nodes { get; } = new();

    public ObservableCollection<FlowEdgeViewModel> Edges { get; } = new();

    /// <summary>노드를 골랐다 (null = 선택 해제).</summary>
    public event Action<FlowNodeViewModel?>? Selected;

    /// <summary>고른 단계(없으면 흐름도)에 키보드 초점을 달라.</summary>
    public event Action? FocusWanted;

    partial void OnSelectedNodeChanged(FlowNodeViewModel? value) => Selected?.Invoke(value);

    public FlowNodeViewModel? Node(string? id) => Nodes.FirstOrDefault(n => n.Id == id);

    public void Select(string? id) => SelectedNode = Node(id);

    public void Focus() => FocusWanted?.Invoke();

    public FlowNodeViewModel? NodeAt(Point at) => Nodes.FirstOrDefault(n => new Rect(n.X, n.Y, n.Width, n.Height).Contains(at));

    /// <summary>이 점 가까이에 단계를 놓을 자리 (너무 멀면 null).</summary>
    public FlowPlace? PlaceNear(Point at) => Nearest(_places, at, 60);

    /// <summary>이 점에 그려진 선.</summary>
    public FlowPlace? LineAt(Point at) => Nearest(Edges.Select(e => e.Place), at, 8);

    public void MarkPlace(FlowPlace? place) => Mark = place == null ? null : Line(place.Points);

    /// <summary>끌고 있는 선: 나온 곳에서 이을 단계까지. 단계 위가 아니면 마우스까지.</summary>
    public void MarkLink(FlowPlace line, FlowNodeViewModel? target, Point at) => Mark = target == null
        ? new LineGeometry(line.Points[0], at)
        : new GeometryGroup
        {
            Children =
            {
                new LineGeometry(line.Points[0], new Point(target.X + target.Width / 2, target.Y - 5)),
                new RectangleGeometry(new Rect(target.X - 5, target.Y - 5, target.Width + 10, target.Height + 10)),
            },
        };

    /// <summary>시나리오를 다시 그린다. 같은 단계의 노드는 그대로 써서 선택과 편집이 끊기지 않는다.</summary>
    public void Load(Scenario scenario, Func<string, MessagePreset?> findMessage, bool runView)
    {
        var cells = new Dictionary<string, (int Col, int Row)>();
        var used = new HashSet<(int, int)>();
        var ends = new List<(string Id, int Col, int Row)>();
        void Put(string id, int col, int row)
        {
            while (!used.Add((col, row))) row++;
            cells[id] = (col, row);
        }
        void Place(ScenarioStep? step, int col, int row)
        {
            if (step == null || cells.ContainsKey(step.Id)) return;
            if (step.Kind == StepKind.End)
            {
                ends.Add((step.Id, col, row));
                return;
            }
            Put(step.Id, col, row);
            row = cells[step.Id].Row;
            Place(scenario.Find(step.Next), col, row + 1);
            Place(scenario.Find(step.Else), col + 1, row);
        }
        void PlaceEnds()
        {
            foreach (var places in ends.GroupBy(e => e.Id)) // 여러 단계가 같은 종료로 가면 빈칸이 있는 단계 옆
            {
                var at = places.FirstOrDefault(e => !used.Contains((e.Col, e.Row)), places.First());
                Put(at.Id, at.Col, at.Row);
            }
            ends.Clear();
        }
        Place(scenario.Steps.FirstOrDefault(), 0, 0);
        PlaceEnds();
        int spare = cells.Count == 0 ? 0 : cells.Values.Max(c => c.Col) + 1;
        foreach (var step in scenario.Steps.Where(s => !cells.ContainsKey(s.Id)))
        {
            Place(step, spare, 0);
            PlaceEnds();
        }

        var nodes = new List<FlowNodeViewModel>();
        foreach (var step in scenario.Steps.Where(s => cells.ContainsKey(s.Id) && !nodes.Any(n => n.Id == s.Id)))
        {
            var node = Nodes.FirstOrDefault(n => n.Step == step) ?? new FlowNodeViewModel(step);
            var (col, row) = cells[step.Id];
            node.Update(findMessage, Box(step.Kind, col, row), runView);
            nodes.Add(node);
        }
        if (!nodes.SequenceEqual(Nodes))
        {
            var keep = SelectedNode;
            Nodes.Clear();
            foreach (var node in nodes) Nodes.Add(node);
            SelectedNode = nodes.Contains(keep!) ? keep : null;
        }

        Edges.Clear();
        _lanes.Clear();
        _runs.Clear();
        foreach (var step in scenario.Steps.Where(s => cells.ContainsKey(s.Id)))
            foreach (var (target, isElse) in new[] { (step.Next, false), (step.Else, true) })
                if (target != null && cells.TryGetValue(target, out var to))
                    Edges.Add(Edge(step, isElse, scenario.Find(target)!, cells[step.Id], to, used, runView));
        _places.Clear();
        _places.AddRange(Edges.Select(e => e.Place));
        foreach (var n in nodes) // 첫 단계 앞과 아직 잇지 않은 쪽은 짧은 선으로 둔다
        {
            if (n.Step == scenario.Steps[0]) _places.Add(new FlowPlace(null, false, n.Top - new Vector(0, 20), n.Top));
            if (n.HasNext && scenario.Find(n.Step.Next) == null) _places.Add(new FlowPlace(n.Step, false, n.Next.Points[0], n.Next.Points[0] + new Vector(0, 28)));
            if (n.HasElse && scenario.Find(n.Step.Else) == null) _places.Add(new FlowPlace(n.Step, true, n.Else.Points[0], n.Else.Points[0] + new Vector(44, 0)));
        }
        // 돌아가는 선과 기호 아래의 글(FlowChart.xaml의 note, 실행 화면에서는 나중에 쓴다)은 맨 끝 단계보다 바깥으로 나간다
        var parts = nodes.Select(n => n.Note.Length > 0 || runView && n.Kind != StepKind.End ? new Rect(n.X, n.Y, 326, n.Height + 35) : new Rect(n.X, n.Y, n.Width, n.Height)).Concat(Edges.Select(e => e.Data.Bounds)).ToList();
        Width = parts.Select(p => p.Right).DefaultIfEmpty().Max() + 16; // 이 여백이면 세 열, 여섯 줄이 기본 창에 스크롤 없이 들어간다
        Height = parts.Select(p => p.Bottom).DefaultIfEmpty().Max() + 16;
    }

    /// <summary>실행을 처음부터 다시 그린다: 모든 노드는 대기, 모든 선은 흐리게.</summary>
    public void ResetRun()
    {
        foreach (var node in Nodes) node.ResetRun();
        foreach (var edge in Edges) edge.State = EdgeState.Dimmed;
    }

    public void MarkStarted(StepResult result)
    {
        if (Node(result.StepId) is not { } node) return;
        node.Count++;
        node.State = NodeState.Running;
    }

    public void MarkPaused(string? stepId)
    {
        if (Node(stepId) is { } node) node.State = NodeState.Paused;
    }

    /// <summary>단계가 끝났다: 기호 색, 옆에 쓰는 판정값, 지나간 선.</summary>
    public void MarkFinished(StepResult result)
    {
        if (Node(result.StepId) is not { } node) return;
        bool passed = result.Outcome == StepOutcome.Passed;
        var judged = result.Judgements.Where(j => passed || !j.Passed) // 실패면 틀린 값과 얼마나 벗어났는지
            .Select(j => j.Value() + (passed || j.Note.Length == 0 ? "" : $" ({j.Note})"))
            .Prepend(passed ? result.Code : "").Where(text => text.Length > 0).Distinct().ToList();
        node.Note = node.Kind == StepKind.End ? "" : passed || judged.Count > 0 ? string.Join(", ", judged) : result.Detail;
        node.State = result.Outcome switch
        {
            StepOutcome.Passed => NodeState.Passed,
            StepOutcome.Branched => NodeState.Branched,
            StepOutcome.Failed => NodeState.Failed,
            _ => NodeState.Running,
        };
        if (OutEdge(result.StepId, result.Outcome != StepOutcome.Passed) is { } edge) edge.State = EdgeState.Taken;
    }

    /// <summary>실행이 FAIL로 끝난 원인 단계와 거기서 나간 선을 빨갛게.</summary>
    public void MarkProblem(string? stepId)
    {
        if (Node(stepId) is not { } node) return;
        node.IsProblem = true;
        if (OutEdge(node.Id, isElse: true) is { State: EdgeState.Taken } edge) edge.State = EdgeState.Problem;
    }

    /// <summary>
    /// 순서도 기호: 송신은 오른쪽이 뾰족한 오각형, 수신은 왼쪽이 파인 모양(통신 규격 순서도의 신호 송신·수신), IF는 마름모,
    /// 지연은 D 모양, 변수 설정은 사각형, 종료는 양끝이 둥근 모양.
    /// </summary>
    public static Geometry Symbol(StepKind kind, double w, double h)
    {
        double r = h / 2, notch = h * Notch;
        FormattableString path = kind switch
        {
            StepKind.Send => $"M 0,0 L {w - notch},0 L {w},{r} L {w - notch},{h} L 0,{h} Z",
            StepKind.Wait => $"M 0,0 L {w},0 L {w},{h} L 0,{h} L {notch},{r} Z",
            StepKind.If => $"M {w / 2},0 L {w},{r} L {w / 2},{h} L 0,{r} Z",
            StepKind.Delay => $"M 0,0 L {w - r},0 A {r},{r} 0 0 1 {w - r},{h} L 0,{h} Z",
            StepKind.SetVariable => $"M 0,0 L {w},0 L {w},{h} L 0,{h} Z",
            _ => $"M {r},0 L {w - r},0 A {r},{r} 0 0 1 {w - r},{h} L {r},{h} A {r},{r} 0 0 1 {r},0 Z",
        };
        return Frozen(path);
    }

    FlowEdgeViewModel? OutEdge(string stepId, bool isElse) => Edges.FirstOrDefault(e => e.From == stepId && e.IsElse == isElse);

    static double X(int col) => Margin + col * (CellWidth + ColumnGap);

    static double Y(int row) => Margin + row * (CellHeight + RowGap);

    /// <summary>칸 가운데에 놓은 기호의 자리. 마름모는 글이 들어가게 높고, 종료는 작다.</summary>
    static Rect Box(StepKind kind, int col, int row)
    {
        var (w, h) = kind switch { StepKind.If => (CellWidth, CellHeight), StepKind.End => (200, 44), _ => (CellWidth, 50) };
        return new Rect(X(col) + (CellWidth - w) / 2, Y(row) + (CellHeight - h) / 2, w, h);
    }

    /// <summary>
    /// 선 하나. 성공·참은 늘 아래로, 실패·거짓은 늘 오른쪽으로 나간다 (한 모서리에서 같이 나가면 어느 쪽인지 알 수 없다).
    /// 곧장 이을 수 없으면 줄과 줄, 열과 열 사이의 통로로 돌아간다 (다른 단계 뒤로 지나가면 그 단계에 이어진 것처럼 보인다).
    /// </summary>
    FlowEdgeViewModel Edge(ScenarioStep step, bool isElse, ScenarioStep target, (int Col, int Row) a, (int Col, int Row) b, HashSet<(int, int)> used, bool runView)
    {
        Rect from = Box(step.Kind, a.Col, a.Row), to = Box(target.Kind, b.Col, b.Row);
        bool ColumnFree(int col, int r1, int r2) => Enumerable.Range(Math.Min(r1, r2) + 1, Math.Max(0, Math.Abs(r2 - r1) - 1)).All(r => !used.Contains((col, r)));
        bool RowFree(int row, int c1, int c2) => Enumerable.Range(c1 + 1, Math.Max(0, c2 - c1 - 1)).All(c => !used.Contains((c, row)));
        double midA = from.Top + from.Height / 2, midB = to.Top + to.Height / 2, centerA = from.Left + from.Width / 2, centerB = to.Left + to.Width / 2;
        // 가로 통로: 윗줄의 조건 글과 아랫줄의 화살촉 사이에 두 줄. 나가는 선은 위, 들어오는 선은 아래를 쓰고, 다른 단계로 가는 선이 먼저 있으면 바꾼다
        double Channel(int row, double x1, double x2, bool leaving)
        {
            double left = Math.Min(x1, x2), right = Math.Max(x1, x2);
            bool Free(double y) => !_runs.Any(r => r.Y == y && r.To != target.Id && r.Left <= right && left <= r.Right);
            var (first, second) = leaving ? (Y(row) - 17, Y(row) - 12) : (Y(row) - 12, Y(row) - 17);
            double y = Free(first) || !Free(second) ? first : second;
            _runs.Add((target.Id, y, left, right));
            return y;
        }
        double Lane(int col) // 세로 통로: 열 사이의 오른쪽부터 (왼쪽에는 "거짓" 글자와 조건 글이 있다). 같은 단계로 가는 선은 한 통로로 모인다
        {
            if (!_lanes.Contains(target.Id)) _lanes.Add(target.Id);
            return X(col) + CellWidth + 82 - _lanes.IndexOf(target.Id) % 5 * LaneGap;
        }
        Point[] points;
        if (!isElse && b.Col == a.Col && b.Row > a.Row && ColumnFree(a.Col, a.Row, b.Row))
        {
            points = new[] { new Point(centerA, from.Bottom), new Point(centerB, to.Top) };
        }
        else if (!isElse && b.Row == a.Row + 1)
        {
            double between = Channel(b.Row, centerA, centerB, leaving: true);
            points = new[] { new Point(centerA, from.Bottom), new Point(centerA, between), new Point(centerB, between), new Point(centerB, to.Top) };
        }
        else if (!isElse)
        {
            double lane = Lane(b.Col < a.Col && b.Row > a.Row ? a.Col - 1 : a.Col), below = Channel(a.Row + 1, centerA, lane, leaving: true), above = Channel(b.Row, lane, centerB, leaving: false);
            points = new[] { new Point(centerA, from.Bottom), new Point(centerA, below), new Point(lane, below), new Point(lane, above), new Point(centerB, above), new Point(centerB, to.Top) };
        }
        else if (b.Row == a.Row && b.Col > a.Col && RowFree(a.Row, a.Col, b.Col))
        {
            points = new[] { new Point(from.Right, midA), new Point(to.Left + (target.Kind == StepKind.Wait ? to.Height * Notch : 0), midB) };
        }
        else if (b.Col > a.Col && RowFree(a.Row, a.Col, b.Col + 1) && ColumnFree(b.Col, a.Row, b.Row) && (b.Row > a.Row || target.Kind == StepKind.End))
        {
            points = new[] { new Point(from.Right, midA), new Point(centerB, midA), new Point(centerB, b.Row > a.Row ? to.Top : to.Bottom) };
        }
        else
        {
            int last = Math.Max(a.Col, b.Col), col = RowFree(a.Row, a.Col, last + 1) ? last : a.Col;
            double lane = Lane(col);
            if (target.Kind == StepKind.End && (col == b.Col || col == b.Col - 1)) // 종료에서는 나가는 선이 없어 옆으로 들어가도 섞이지 않는다
            {
                points = new[] { new Point(from.Right, midA), new Point(lane, midA), new Point(lane, midB), new Point(col == b.Col ? to.Right : to.Left, midB) };
            }
            else
            {
                double above = Channel(b.Row, lane, centerB, leaving: false);
                points = new[] { new Point(from.Right, midA), new Point(lane, midA), new Point(lane, above), new Point(centerB, above), new Point(centerB, to.Top) };
            }
        }
        string text = step.Kind == StepKind.If ? (isElse ? "거짓" : "참") : isElse ? "실패" : "";
        Point label = isElse ? new(from.Right + 8, midA - 18) : new(centerA - 20, from.Bottom + 5);
        return new FlowEdgeViewModel(new FlowPlace(step, isElse, points), Line(points), Arrow(points[^2], points[^1]), text, label.X, label.Y)
        {
            State = runView ? EdgeState.Dimmed : EdgeState.Normal,
        };
    }

    // 여러 선이 한 통로로 모인 곳이면 가까운 단계에서 나온 선
    static FlowPlace? Nearest(IEnumerable<FlowPlace> places, Point at, double reach) => places
        .Select(p => (Place: p, Distance: p.Points.Zip(p.Points.Skip(1), (a, b) => Distance(a, b, at)).Min())).Where(x => x.Distance <= reach)
        .OrderBy(x => Math.Round(x.Distance)).ThenBy(x => (x.Place.Points[0] - at).Length).Select(x => x.Place).FirstOrDefault();

    // 선은 가로세로로만 꺾인다
    static double Distance(Point a, Point b, Point at) =>
        new Vector(Math.Max(0, Math.Max(Math.Min(a.X, b.X) - at.X, at.X - Math.Max(a.X, b.X))), Math.Max(0, Math.Max(Math.Min(a.Y, b.Y) - at.Y, at.Y - Math.Max(a.Y, b.Y)))).Length;

    static Geometry Line(Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], isFilled: false, isClosed: false);
            g.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        return geometry;
    }

    static Geometry Arrow(Point from, Point tip)
    {
        var d = tip - from;
        d.Normalize();
        var n = new Vector(-d.Y, d.X);
        Point a = tip - d * 9 + n * 4, b = tip - d * 9 - n * 4;
        return Frozen($"M {tip.X},{tip.Y} L {a.X},{a.Y} L {b.X},{b.Y} Z");
    }

    static Geometry Frozen(FormattableString path)
    {
        var geometry = Geometry.Parse(path.ToString(CultureInfo.InvariantCulture));
        geometry.Freeze();
        return geometry;
    }
}

/// <summary>흐름도의 단계 하나.</summary>
public sealed partial class FlowNodeViewModel : ObservableObject
{
    [ObservableProperty] double x;
    [ObservableProperty] double y;
    [ObservableProperty] string title = "";
    [ObservableProperty] string sub = "";

    /// <summary>기호 아래에 쓰는 글: 편집이면 IF 조건, 실행이면 판정한 값이나 실패 이유.</summary>
    [ObservableProperty] string note = "";

    /// <summary>가리키면 보이는 설명 (기호 안에서는 긴 글이 잘린다).</summary>
    [ObservableProperty] string hint = "";
    [ObservableProperty] NodeState state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Repeats))]
    int count;

    [ObservableProperty] bool breakpoint;

    /// <summary>실행이 FAIL로 끝난 원인 단계 (빨간색).</summary>
    [ObservableProperty] bool isProblem;

    public FlowNodeViewModel(ScenarioStep step)
    {
        Step = step;
        next = new FlowPlace(step, false);
        @else = new FlowPlace(step, true);
    }

    public ScenarioStep Step { get; }

    public string Id => Step.Id;

    public StepKind Kind => Step.Kind;

    /// <summary>PASS 종료 노드 (FAIL 종료와 색이 다르다).</summary>
    public bool IsPassEnd => Step.Kind == StepKind.End && Step.Result == EndResult.Pass;

    public bool HasNext => Kind != StepKind.End;

    public bool HasElse => Kind is StepKind.Send or StepKind.Wait or StepKind.If;

    /// <summary>선이 나가는 곳: 성공·참은 아래 가운데, 실패·거짓은 오른쪽 가운데. 여기를 끌어 다른 단계에 잇는다.</summary>
    [ObservableProperty] FlowPlace next;
    [ObservableProperty] FlowPlace @else;

    internal Point Top => new(X + Width / 2, Y);

    public double Width { get; private set; }

    public double Height { get; private set; }

    public Geometry? Shape { get; private set; }

    /// <summary>반복해서 실행했을 때만: "3회".</summary>
    public string Repeats => Count > 1 ? $"{Count}회" : "";

    /// <summary>다음 단계 콤보에 쓰는 이름.</summary>
    public string Label => Kind == StepKind.End && Sub.Length > 0 ? $"{Title} {Sub}" : Title;

    public void ResetRun()
    {
        State = NodeState.Pending;
        Note = "";
        Count = 0;
        IsProblem = false;
    }

    internal void Update(Func<string, MessagePreset?> findMessage, Rect box, bool runView)
    {
        X = box.X;
        Y = box.Y;
        if (Shape == null) (Width, Height, Shape) = (box.Width, box.Height, FlowViewModel.Symbol(Kind, box.Width, box.Height)); // 종류는 바뀌지 않는다
        Next = new FlowPlace(Step, false, new Point(box.X + box.Width / 2, box.Bottom));
        Else = new FlowPlace(Step, true, new Point(box.Right, box.Y + box.Height / 2));
        OnPropertyChanged(nameof(Id)); // 단계를 넣고 옮기면 번호가 바뀐다
        Breakpoint = Step.Breakpoint;
        var step = Step;
        bool titled = step.Title.Length > 0;
        string conditions = string.Join(step.Any ? " 또는\n" : " 그리고\n", step.Conditions);
        string assignments = string.Join(", ", step.Set);
        string timeout = step.Timeout > 0 ? $"{step.Timeout:0.###}초" : "", delay = $"{step.Seconds:0.###}초";
        string message = step.Message.Length == 0 ? "메시지 설정을 고르세요" : findMessage(step.Message) == null ? $"'{step.Message}' 설정이 없습니다" : step.Message;
        static string Join(string separator, params string[] parts) => string.Join(separator, parts.Where(p => p.Length > 0));
        (Title, Sub) = step.Kind switch
        {
            StepKind.Send => (titled ? step.Title : message, titled ? message : ""),
            StepKind.Wait => (titled ? step.Title : $"{step.Expect} 수신", Join(", ", titled ? step.Expect : "", conditions.Replace("\n", " "), timeout)),
            StepKind.If => (titled ? step.Title : conditions.Length > 0 ? "조건 판정" : "조건을 넣으세요", ""),
            StepKind.Delay => (titled ? step.Title : $"{delay} 지연", titled ? delay : ""),
            StepKind.SetVariable => (titled ? step.Title : assignments.Length > 0 ? assignments : "변수를 넣으세요", titled ? assignments : ""),
            _ => (step.Result == EndResult.Pass ? "PASS" : "FAIL", step.Title),
        };
        Hint = Join("\n", $"{Id} {Options.KindText(Kind)}", step.Title, step.Kind switch
        {
            StepKind.Send => message,
            StepKind.Wait => Join("\n", $"{step.Expect} 수신", conditions, timeout.Length > 0 ? $"시간 제한 {timeout}" : ""),
            StepKind.If => conditions,
            StepKind.Delay => delay,
            _ => "",
        }, assignments);
        if (!runView)
        {
            State = NodeState.Normal;
            Note = step.Kind == StepKind.If ? conditions : "";
        }
        else if (State == NodeState.Normal) State = NodeState.Pending;
        OnPropertyChanged(nameof(IsPassEnd));
    }
}

/// <summary>흐름도의 선 하나.</summary>
public sealed partial class FlowEdgeViewModel : ObservableObject
{
    [ObservableProperty] EdgeState state;

    public FlowEdgeViewModel(FlowPlace place, Geometry data, Geometry arrow, string label, double labelX, double labelY)
    {
        Place = place;
        Data = data;
        ArrowData = arrow;
        Label = label;
        LabelX = labelX;
        LabelY = labelY;
    }

    public FlowPlace Place { get; }

    public string From => Place.From!.Id;

    public bool IsElse => Place.IsElse;

    public Geometry Data { get; }

    public Geometry ArrowData { get; }

    public string Label { get; }

    public double LabelX { get; }

    public double LabelY { get; }
}
