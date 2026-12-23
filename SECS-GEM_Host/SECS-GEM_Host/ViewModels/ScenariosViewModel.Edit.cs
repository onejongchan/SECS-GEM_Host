using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 흐름 편집: 단계를 넣고, 옮기고, 복사하고, 지우고, 잇는다. 도구 단추, 키, 오른쪽 클릭 메뉴, 끌어 놓기가 모두 여기로 온다.
/// 변경마다 시나리오 전체를 남겨 [편집 취소]와 [편집 복구]로 오간다.
/// </summary>
public sealed partial class ScenariosViewModel
{
    // 그때의 시나리오와, 취소(Before)하거나 복구(After)하면 고를 단계. _edits[_at]이 지금 상태다
    readonly List<(string Json, string? Before, string? After)> _edits = new();
    int _at;
    object? _typing; // 마지막 변경이 글을 친 것이면 그 입력칸. 이어서 친 글은 한 번에 취소한다
    ScenarioStep? _copied;
    string? _copiedFrom;

    /// <summary>오른쪽 클릭 메뉴를 연 선 (빈 곳이면 null).</summary>
    [ObservableProperty] FlowPlace? line;

    /// <summary>끌고 있는 것: 단계(ScenarioStep), 새로 넣을 종류(StepKind), 다시 이을 선(FlowPlace).</summary>
    public object? Dragged { get; set; }

    public bool CanEdit => Working != null && IsEditing && !IsRunning;

    // 고른 단계 (편집할 수 있을 때만)
    ScenarioStep? Picked => CanEdit ? Flow.SelectedNode?.Step : null;

    bool HasPicked => Picked != null;

    // --- 넣기 ---

    /// <summary>
    /// [단계 추가]: 고른 단계 뒤에(종료 단계를 골랐으면 그 앞에) 새 단계를 넣는다. 고른 단계가 없으면 성공 경로의 끝에 넣는다.
    /// [거짓 쪽에 추가]를 켰으면 고른 단계의 거짓(실패) 쪽에 넣는다.
    /// </summary>
    [RelayCommand]
    void AddStep(StepKind kind) => Add(NewStep(kind, StepEditor is { AddToElse: true }));

    [RelayCommand(CanExecute = nameof(CanAddBefore))]
    void AddBefore(StepKind kind)
    {
        if (Picked is not { } target) return;
        var step = NewStep(kind);
        Change(step, () => ScenarioEdit.InsertBefore(Working!, step, target));
    }

    static bool CanAddBefore(StepKind kind) => kind != StepKind.End; // 종료를 앞에 넣으면 고른 단계가 끊긴다

    [RelayCommand]
    void AddAfter(StepKind kind) => Insert(kind, Flow.SelectedNode?.Next);

    [RelayCommand]
    void AddToElse(StepKind kind) => Insert(kind, Flow.SelectedNode?.Else);

    [RelayCommand]
    void AddOnLine(StepKind kind) => Insert(kind, Line);

    // --- 복사, 옮기기, 지우기 ---

    [RelayCommand(CanExecute = nameof(HasPicked))]
    void CopyStep()
    {
        (_copied, _copiedFrom) = (ScenarioEdit.Copy(Working!, Picked!), _opened);
        EditCommandsChanged();
    }

    [RelayCommand(CanExecute = nameof(HasPicked))]
    void CutStep()
    {
        CopyStep();
        DeleteStep();
    }

    bool CanPaste => CanEdit && _copied != null;

    /// <summary>복사한 단계를 [단계 추가]와 같은 자리에 넣는다.</summary>
    [RelayCommand(CanExecute = nameof(CanPaste))]
    void PasteStep() => Add(Pasted());

    [RelayCommand(CanExecute = nameof(CanPaste))]
    void PasteOnLine() => Insert(Pasted(), Line);

    ScenarioStep Pasted() => ScenarioEdit.Paste(_copied!, sameScenario: _copiedFrom == _opened);

    /// <summary>단계를 지우고 앞뒤를 잇는다. 잘라 낸 단계를 바로 붙여넣으면 제자리로 가게 앞 단계를 고른다.</summary>
    [RelayCommand(CanExecute = nameof(HasPicked))]
    void DeleteStep()
    {
        var step = Picked!;
        var steps = Working!.Steps;
        Change(steps.Find(s => s != step && s.Next == step.Id) ?? steps.Find(s => s != step && s.Else == step.Id) ?? steps.Find(s => s != step),
            () => ScenarioEdit.Remove(Working!, step));
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    void MoveUp() => Change(Picked, () => ScenarioEdit.MoveBy(Working!, Picked!, up: true));

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    void MoveDown() => Change(Picked, () => ScenarioEdit.MoveBy(Working!, Picked!, up: false));

    bool CanMoveUp => CanMove(up: true);

    bool CanMoveDown => CanMove(up: false);

    bool CanMove(bool up) => Picked is { } step && Working!.Clone() is var copy && ScenarioEdit.MoveBy(copy, copy.Same(step)!, up); // 사본에 해 본다

    // --- 끌어 놓기 ---

    /// <summary>끌고 있는 단계나 종류를 이 자리에 놓을 수 있는가.</summary>
    public bool CanDrop(FlowPlace place) => CanEdit && (Dragged is StepKind || Dragged is ScenarioStep step && ScenarioEdit.CanMove(Working!, step, place.From, place.IsElse));

    public void Drop(FlowPlace place)
    {
        if (!CanDrop(place)) return;
        if (Dragged is StepKind kind) Insert(kind, place);
        else if (Dragged is ScenarioStep step) Change(step, () => ScenarioEdit.Move(Working!, step, place.From, place.IsElse));
    }

    /// <summary>선을 그 단계로 잇는다 (null이면 끊는다). 번호는 그대로 둔다: 선을 하나 고칠 때마다 번호가 바뀌면 다음에 고칠 단계를 놓친다.</summary>
    public void Connect(FlowPlace place, ScenarioStep? to)
    {
        if (place.From is not { } from || to == from) return;
        Change(from, () =>
        {
            if (place.IsElse) from.Else = to?.Id;
            else from.Next = to?.Id;
        }, renumber: false);
    }

    [RelayCommand]
    void Unlink()
    {
        if (Line != null) Connect(Line, null);
    }

    // --- 편집 취소 ---

    bool CanUndo => CanEdit && _at > 0;

    bool CanRedo => CanEdit && _at < _edits.Count - 1;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    void Undo() => GoTo(_at - 1, _edits[_at].Before);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    void Redo() => GoTo(_at + 1, _edits[_at + 1].After);

    void GoTo(int at, string? stepKey)
    {
        _at = at;
        _typing = null;
        var scenario = ScenarioJson.Deserialize<Scenario>(_edits[at].Json);
        scenario.Version = Working!.Version;
        Show(scenario, stepKey);
        EditsChanged();
        Flow.Focus();
    }

    // --- 내부 ---

    ScenarioStep NewStep(StepKind kind, bool isElse = false) => kind switch
    {
        StepKind.Send => new() { Kind = kind, Message = _store.Messages.FirstOrDefault()?.Name ?? "" },
        StepKind.Wait => new() { Kind = kind, Expect = "S6F11", Timeout = 10 },
        StepKind.If => new() { Kind = kind, Conditions = { new Condition { Left = "{변수}", Op = CompareOp.Equal, Right = "0" } } },
        StepKind.Delay => new() { Kind = kind, Seconds = 1 },
        StepKind.SetVariable => new() { Kind = kind, Set = { new Assignment { Variable = "Count", Value = "0" } } },
        _ => new() { Kind = kind, Result = isElse ? EndResult.Fail : EndResult.Pass }, // 거짓 쪽은 종료가 없어도 FAIL이다
    };

    void Add(ScenarioStep step) => Change(step, () => ScenarioEdit.Add(Working!, step, Picked, StepEditor is { AddToElse: true }));

    void Insert(StepKind kind, FlowPlace? place) => Insert(NewStep(kind, place is { IsElse: true }), place);

    void Insert(ScenarioStep step, FlowPlace? place)
    {
        if (place != null) Change(step, () => ScenarioEdit.Insert(Working!, step, place.From, place.IsElse));
    }

    // 흐름도를 고치고 그 단계를 고른다. 단계를 넣고 옮기고 지우면 번호를 흐름 순서대로 다시 매긴다
    void Change(ScenarioStep? select, Action change, bool renumber = true)
    {
        if (!CanEdit) return;
        var before = Flow.SelectedNode?.Step.Key;
        change();
        if (renumber) ScenarioEdit.Renumber(Working!, _store.FindMessage);
        Draw(select?.Key);
        Record(before);
        Flow.Focus();
    }

    // 변경을 남긴다. before는 바꾸기 전에 고른 단계, typing은 글을 친 입력칸
    void Record(string? before, object? typing = null)
    {
        var json = Json(Working!);
        if (json == _edits[_at].Json) return;
        if (typing != null && typing.Equals(_typing)) before = _edits[_at--].Before; // 이어서 친 글은 앞의 기록과 바꾼다
        _edits.RemoveRange(_at + 1, _edits.Count - _at - 1);
        bool changed = json != _edits[_at].Json; // 친 글을 도로 지웠으면 기록도 없앤다
        if (changed) _edits.Insert(++_at, (json, before, Flow.SelectedNode?.Step.Key));
        _typing = changed ? typing : null;
        EditsChanged();
    }

    void StartEdits()
    {
        _edits.Clear();
        _at = 0;
        _typing = null;
        if (Working != null) _edits.Add((Json(Working), null, null));
        EditsChanged();
    }

    void EditsChanged()
    {
        IsDirty = Working != null && (Stored is not { } stored || Json(stored) != _edits[_at].Json);
        EditCommandsChanged();
    }

    void EditCommandsChanged()
    {
        foreach (var command in new IRelayCommand[] { CopyStepCommand, CutStepCommand, PasteStepCommand, PasteOnLineCommand, DeleteStepCommand, MoveUpCommand, MoveDownCommand, UndoCommand, RedoCommand })
            command.NotifyCanExecuteChanged();
    }

    // 버전은 저장할 때 오르니 비교하지 않는다
    static string Json(Scenario scenario)
    {
        var copy = scenario.Clone();
        copy.Version = 0;
        return ScenarioJson.Serialize(copy);
    }
}
