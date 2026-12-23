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
    Next,
    Else,

    /// <summary>실행 화면: 지나간 성공·참 경로.</summary>
    Taken,

    /// <summary>실행 화면: 지나간 실패·거짓 경로.</summary>
    TakenElse,

    /// <summary>실행 화면: 지나가지 않은 경로.</summary>
    Dimmed,
}

/// <summary>
/// 흐름도: 단계를 자동으로 배치한다. 첫 단계부터 성공·참(Next)은 아래로, 실패·거짓(Else)은 오른쪽으로.
/// 첫 단계에서 이어지지 않는 단계는 맨 오른쪽 열에 둔다. 선은 꺾은선이고 화살표로 방향을 보인다.
/// </summary>
public sealed partial class FlowViewModel : ObservableObject
{
    public const double NodeWidth = 236, NodeHeight = 92;
    const double ColumnGap = 96, RowGap = 42, Margin = 24, LaneGap = 10;

    [ObservableProperty] double width;
    [ObservableProperty] double height;
    [ObservableProperty] double zoom = 1;
    [ObservableProperty] FlowNodeViewModel? selectedNode;
    [ObservableProperty] bool isRunView;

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
        IsRunView = runView;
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
            node.Update(findMessage, X(col), Y(row), runView);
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
                    Edges.Add(Edge(step, isElse, cells[step.Id], to, used, ref lanes, runView));
        int columns = cells.Count == 0 ? 1 : cells.Values.Max(c => c.Col) + 1, rows = cells.Count == 0 ? 1 : cells.Values.Max(c => c.Row) + 1;
        Width = X(columns) - ColumnGap + Margin + lanes * LaneGap + 24;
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

    /// <summary>단계가 끝났다: 노드 색과 지나간 선.</summary>
    public void MarkFinished(StepResult result)
    {
        if (Node(result.StepId) is not { } node) return;
        node.Result = result.Detail;
        node.State = result.Outcome switch
        {
            StepOutcome.Passed => NodeState.Passed,
            StepOutcome.Branched => NodeState.Branched,
            StepOutcome.Failed => NodeState.Failed,
            _ => NodeState.Running,
        };
        bool isElse = result.Outcome != StepOutcome.Passed;
        if (Edges.FirstOrDefault(e => e.From == result.StepId && e.IsElse == isElse) is { } edge) edge.State = isElse ? EdgeState.TakenElse : EdgeState.Taken;
    }

    static double X(int col) => Margin + col * (NodeWidth + ColumnGap);

    static double Y(int row) => Margin + row * (NodeHeight + RowGap);

    static FlowEdgeViewModel Edge(ScenarioStep step, bool isElse, (int Col, int Row) a, (int Col, int Row) b, HashSet<(int, int)> used, ref int lanes, bool runView)
    {
        Rect from = new(X(a.Col), Y(a.Row), NodeWidth, NodeHeight), to = new(X(b.Col), Y(b.Row), NodeWidth, NodeHeight);
        bool Free(int col, int row) => !used.Contains((col, row));
        bool ColumnFree(int col, int r1, int r2) => Enumerable.Range(Math.Min(r1, r2) + 1, Math.Max(0, Math.Abs(r2 - r1) - 1)).All(r => Free(col, r));
        bool RowFree(int row, int c1, int c2) => Enumerable.Range(c1 + 1, Math.Max(0, c2 - c1 - 1)).All(c => Free(c, row));
        double midA = from.Top + NodeHeight / 2, midB = to.Top + NodeHeight / 2, centerB = to.Left + NodeWidth / 2;
        Point[] points;
        Point label;
        if (b.Col == a.Col && b.Row > a.Row && ColumnFree(a.Col, a.Row, b.Row))
        {
            points = new[] { new Point(from.Left + NodeWidth / 2, from.Bottom), new Point(centerB, to.Top) };
            label = new Point(from.Left + NodeWidth / 2 + 6, from.Bottom + 2);
        }
        else if (b.Row == a.Row && b.Col > a.Col && RowFree(a.Row, a.Col, b.Col))
        {
            points = new[] { new Point(from.Right, midA), new Point(to.Left, midB) };
            label = new Point(from.Right + 8, midA - 20);
        }
        else if (b.Col > a.Col && RowFree(a.Row, a.Col, b.Col) && Free(b.Col, a.Row) && ColumnFree(b.Col, a.Row, b.Row))
        {
            points = new[] { new Point(from.Right, midA), new Point(centerB, midA), new Point(centerB, b.Row > a.Row ? to.Top : to.Bottom) };
            label = new Point(from.Right + 8, midA - 20);
        }
        else
        {
            // 되돌아가는 선과 막힌 선: 오른쪽 통로로 돌아간다 (통로마다 조금씩 비켜서)
            double lane = X(Math.Max(a.Col, b.Col)) + NodeWidth + 18 + lanes++ * LaneGap;
            points = new[] { new Point(from.Right, midA), new Point(lane, midA), new Point(lane, midB), new Point(to.Right, midB) };
            label = new Point(from.Right + 8, midA - 20);
        }
        string text = step.Kind == StepKind.If ? (isElse ? "거짓" : "참")
            : isElse ? (step.Kind == StepKind.Wait && step.Timeout > 0 ? "실패·시간 초과" : "실패") : "";
        return new FlowEdgeViewModel(step.Id, isElse, Line(points), Arrow(points[^2], points[^1]), text, label.X, label.Y)
        {
            State = runView ? EdgeState.Dimmed : isElse ? EdgeState.Else : EdgeState.Next,
        };
    }

    static Geometry Line(Point[] points)
    {
        var geometry = Geometry.Parse(string.Create(CultureInfo.InvariantCulture, $"M {points[0].X},{points[0].Y} ")
                                      + string.Join(" ", points.Skip(1).Select(p => string.Create(CultureInfo.InvariantCulture, $"L {p.X},{p.Y}"))));
        geometry.Freeze();
        return geometry;
    }

    static Geometry Arrow(Point from, Point tip)
    {
        var d = tip - from;
        d.Normalize();
        var n = new Vector(-d.Y, d.X);
        Point a = tip - d * 9 + n * 5, b = tip - d * 9 - n * 5;
        var geometry = Geometry.Parse(string.Create(CultureInfo.InvariantCulture, $"M {tip.X},{tip.Y} L {a.X},{a.Y} L {b.X},{b.Y} Z"));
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
    [ObservableProperty] string result = "";
    [ObservableProperty] NodeState state;
    [ObservableProperty] int count;
    [ObservableProperty] bool breakpoint;

    /// <summary>실행이 FAIL로 끝난 원인 단계 (빨간색).</summary>
    [ObservableProperty] bool isProblem;

    public FlowNodeViewModel(ScenarioStep step) => Step = step;

    public ScenarioStep Step { get; }

    public string Id => Step.Id;

    public StepKind Kind => Step.Kind;

    public string KindText => Options.KindText(Step.Kind);

    /// <summary>PASS 종료 노드 (FAIL 종료와 색이 다르다).</summary>
    public bool IsPassEnd => Step.Kind == StepKind.End && Step.Result == EndResult.Pass;

    public double Width => FlowViewModel.NodeWidth;

    public double Height => FlowViewModel.NodeHeight;

    public void ResetRun()
    {
        State = NodeState.Pending;
        Result = "";
        Count = 0;
        IsProblem = false;
    }

    internal void Update(Func<string, MessagePreset?> findMessage, double x, double y, bool runView)
    {
        X = x;
        Y = y;
        Breakpoint = Step.Breakpoint;
        if (!runView) State = NodeState.Normal;
        else if (State == NodeState.Normal) State = NodeState.Pending;
        var step = Step;
        bool titled = step.Title.Length > 0;
        string conditions = string.Join(step.Any ? " 또는 " : " 그리고 ", step.Conditions);
        string assignments = string.Join(", ", step.Set);
        string delay = $"{step.Seconds:0.###}초 지연", end = step.Result == EndResult.Pass ? "PASS" : "FAIL";
        static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));
        // 제목이 있으면 제목을 크게, 단계 내용을 작게
        (Title, Sub) = step.Kind switch
        {
            StepKind.Send => (titled ? step.Title : step.Message.Length > 0 ? step.Message : "메시지 설정을 고르세요",
                findMessage(step.Message) is { } preset ? Join(preset.Id, Values(preset.Body)) : step.Message.Length > 0 ? $"'{step.Message}' 설정이 없습니다" : ""),
            StepKind.Wait => (titled ? step.Title : $"{step.Expect} 수신", Join(titled ? step.Expect : "", conditions, step.Timeout > 0 ? $"{step.Timeout:0.###}초" : "")),
            StepKind.If => (titled ? step.Title : conditions.Length > 0 ? conditions : "조건을 넣으세요", titled ? conditions : ""),
            StepKind.Delay => (titled ? step.Title : delay, titled ? delay : ""),
            StepKind.SetVariable => (titled ? step.Title : assignments.Length > 0 ? assignments : "변수를 넣으세요", titled ? assignments : ""),
            _ => (titled ? step.Title : end, titled ? end : ""),
        };
        OnPropertyChanged(nameof(IsPassEnd));
    }

    static string Values(PresetItem? body)
    {
        IEnumerable<string> Leaves(PresetItem item) => item.Format == SecsGem.SecsFormat.L ? item.Items.SelectMany(Leaves) : new[] { item.Value };
        var text = body == null ? "본문 없음" : string.Join(" · ", Leaves(body).Where(v => v.Length > 0));
        return text.Length > 60 ? text[..59] + "…" : text;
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
