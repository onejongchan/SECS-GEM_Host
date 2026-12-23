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

/// <summary>
/// 흐름도: 단계를 순서도 기호로 그리고 자동으로 배치한다. 첫 단계부터 성공·참(Next)은 아래로, 실패·거짓(Else)은 오른쪽으로.
/// 첫 단계에서 이어지지 않는 단계는 맨 오른쪽 열에 둔다. 선은 꺾은선이고 화살표로 방향을 보인다.
/// </summary>
public sealed partial class FlowViewModel : ObservableObject
{
    const double CellWidth = 216, CellHeight = 72, ColumnGap = 96, RowGap = 36, LaneGap = 10;
    const double Margin = 24.5; // 좌표가 x.5여야 1px 선이 번지지 않는다
    const double Notch = 0.32; // 송신 기호의 끝과 수신 기호의 파인 깊이 (높이에 대한 비율)

    [ObservableProperty] double width;
    [ObservableProperty] double height;
    [ObservableProperty] double zoom = 1;
    [ObservableProperty] FlowNodeViewModel? selectedNode;

    /// <summary>확대 콤보의 배율.</summary>
    public IReadOnlyList<double> Zooms { get; } = new[] { 0.5, 0.75, 1, 1.25, 1.5 };

    public ObservableCollection<FlowNodeViewModel> Nodes { get; } = new();

    public ObservableCollection<FlowEdgeViewModel> Edges { get; } = new();

    /// <summary>노드를 골랐다 (null = 선택 해제).</summary>
    public event Action<FlowNodeViewModel?>? Selected;

    partial void OnSelectedNodeChanged(FlowNodeViewModel? value) => Selected?.Invoke(value);

    public FlowNodeViewModel? Node(string? id) => Nodes.FirstOrDefault(n => n.Id == id);

    public void Select(string? id) => SelectedNode = Node(id);

    /// <summary>시나리오를 다시 그린다. 같은 단계의 노드는 그대로 써서 선택과 편집이 끊기지 않는다.</summary>
    public void Load(Scenario scenario, Func<string, MessagePreset?> findMessage, bool runView)
    {
        var cells = new Dictionary<string, (int Col, int Row)>();
        var used = new HashSet<(int, int)>();
        void Place(ScenarioStep step, int col, int row)
        {
            if (cells.ContainsKey(step.Id)) return;
            while (used.Contains((col, row))) row++;
            cells[step.Id] = (col, row);
            used.Add((col, row));
            if (scenario.Find(step.Next) is { } next) Place(next, col, row + 1);
            if (scenario.Find(step.Else) is { } other) Place(other, col + 1, row);
        }
        if (scenario.Steps.Count > 0) Place(scenario.Steps[0], 0, 0);
        int spare = cells.Count == 0 ? 0 : cells.Values.Max(c => c.Col) + 1;
        foreach (var step in scenario.Steps.Where(s => !cells.ContainsKey(s.Id))) Place(step, spare, 0);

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
        int lanes = 0;
        foreach (var step in scenario.Steps.Where(s => cells.ContainsKey(s.Id)))
            foreach (var (target, isElse) in new[] { (step.Next, false), (step.Else, true) })
                if (target != null && cells.TryGetValue(target, out var to))
                    Edges.Add(Edge(step, isElse, scenario.Find(target)!.Kind, cells[step.Id], to, used, ref lanes, runView));
        int columns = cells.Count == 0 ? 1 : cells.Values.Max(c => c.Col) + 1, rows = cells.Count == 0 ? 1 : cells.Values.Max(c => c.Row) + 1;
        Width = X(columns) - ColumnGap + Margin + (lanes > 0 ? 18 + lanes * LaneGap : 0);
        Height = Y(rows) - RowGap + Margin;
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
            .Select(j => $"{j.Left} = {j.Actual}" + (passed || j.Note.Length == 0 ? "" : $" ({j.Note})")).Distinct().ToList();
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

    static FlowEdgeViewModel Edge(ScenarioStep step, bool isElse, StepKind target, (int Col, int Row) a, (int Col, int Row) b, HashSet<(int, int)> used, ref int lanes, bool runView)
    {
        Rect from = Box(step.Kind, a.Col, a.Row), to = Box(target, b.Col, b.Row);
        bool Free(int col, int row) => !used.Contains((col, row));
        bool ColumnFree(int col, int r1, int r2) => Enumerable.Range(Math.Min(r1, r2) + 1, Math.Max(0, Math.Abs(r2 - r1) - 1)).All(r => Free(col, r));
        bool RowFree(int row, int c1, int c2) => Enumerable.Range(c1 + 1, Math.Max(0, c2 - c1 - 1)).All(c => Free(c, row));
        double midA = from.Top + from.Height / 2, midB = to.Top + to.Height / 2, centerA = from.Left + from.Width / 2, centerB = to.Left + to.Width / 2;
        Point[] points;
        Point label = new(from.Right + 8, midA - 18);
        if (b.Col == a.Col && b.Row > a.Row && ColumnFree(a.Col, a.Row, b.Row))
        {
            points = new[] { new Point(centerA, from.Bottom), new Point(centerB, to.Top) };
            label = new Point(centerA - 20, from.Bottom + 5);
        }
        else if (b.Row == a.Row && b.Col > a.Col && RowFree(a.Row, a.Col, b.Col))
        {
            points = new[] { new Point(from.Right, midA), new Point(to.Left + (target == StepKind.Wait ? to.Height * Notch : 0), midB) };
        }
        else if (b.Col > a.Col && RowFree(a.Row, a.Col, b.Col) && Free(b.Col, a.Row) && ColumnFree(b.Col, a.Row, b.Row))
        {
            points = new[] { new Point(from.Right, midA), new Point(centerB, midA), new Point(centerB, b.Row > a.Row ? to.Top : to.Bottom) };
        }
        else
        {
            // 되돌아가는 선과 막힌 선: 오른쪽 통로로 돌아간다 (통로마다 조금씩 비켜서)
            double lane = X(Math.Max(a.Col, b.Col)) + CellWidth + 18 + lanes++ * LaneGap;
            points = new[] { new Point(from.Right, midA), new Point(lane, midA), new Point(lane, midB), new Point(to.Right, midB) };
        }
        string text = step.Kind == StepKind.If ? (isElse ? "거짓" : "참") : isElse ? "실패" : "";
        return new FlowEdgeViewModel(step.Id, isElse, Line(points), Arrow(points[^2], points[^1]), text, label.X, label.Y)
        {
            State = runView ? EdgeState.Dimmed : EdgeState.Normal,
        };
    }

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

    public FlowNodeViewModel(ScenarioStep step) => Step = step;

    public ScenarioStep Step { get; }

    public string Id => Step.Id;

    public StepKind Kind => Step.Kind;

    /// <summary>PASS 종료 노드 (FAIL 종료와 색이 다르다).</summary>
    public bool IsPassEnd => Step.Kind == StepKind.End && Step.Result == EndResult.Pass;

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

    public FlowEdgeViewModel(string from, bool isElse, Geometry data, Geometry arrow, string label, double labelX, double labelY)
    {
        From = from;
        IsElse = isElse;
        Data = data;
        ArrowData = arrow;
        Label = label;
        LabelX = labelX;
        LabelY = labelY;
    }

    public string From { get; }

    public bool IsElse { get; }

    public Geometry Data { get; }

    public Geometry ArrowData { get; }

    public string Label { get; }

    public double LabelX { get; }

    public double LabelY { get; }
}
