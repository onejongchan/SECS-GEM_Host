using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;
using Condition = SecsGem.Simulation.Scenarios.Condition;

namespace SECS_GEM_Host.ViewModels;

/// <summary>[단계 추가]의 한 칸: 종류, 이름, 흐름도와 같은 기호.</summary>
public sealed record PaletteItem(StepKind Value, string Text, Geometry Shape);

/// <summary>
/// "시나리오": 목록, 흐름 편집(흐름도 + 단계 설정), 실행 화면(진행, 문제 단계, 판정 근거, 통신 로그).
/// 편집은 사본에 하고 [저장]으로 저장한다 (버전이 오른다). 실행하면 먼저 저장하고, 끝나면 실행 이력에 남긴다.
/// </summary>
public sealed partial class ScenariosViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly SecsSession _session;
    readonly IDialogs _dialogs;
    readonly Navigator _navigator;
    readonly MessagesViewModel _messages;
    readonly SettingsViewModel _settings;
    ScenarioRunner? _runner;
    bool _restoring;

    [ObservableProperty] Scenario? selected;
    [ObservableProperty] Scenario? working;
    [ObservableProperty] bool isDirty;
    [ObservableProperty] bool isEditing = true;
    [ObservableProperty] StepEditorViewModel? stepEditor;
    [ObservableProperty] RunViewModel? run;
    [ObservableProperty] string problems = "";
    [ObservableProperty] string name = "";
    [ObservableProperty] string description = "";
    [ObservableProperty] ScenarioRole role;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunScenarioCommand), nameof(StepOnceCommand), nameof(ContinueCommand), nameof(StopCommand))]
    bool isRunning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StepOnceCommand), nameof(ContinueCommand))]
    bool isPaused;

    public ScenariosViewModel(ProjectStore store, SecsSession session, IDialogs dialogs, Navigator navigator, MessagesViewModel messages, SettingsViewModel settings)
    {
        _store = store;
        _session = session;
        _dialogs = dialogs;
        _navigator = navigator;
        _messages = messages;
        _settings = settings;
        var list = new ListCollectionView(Items);
        list.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Scenario.Role)));
        List = list;
        Flow.Selected += OnNodeSelected;
        store.ScenariosChanged += Reload;
        store.MessagesChanged += () =>
        {
            OnPropertyChanged(nameof(MessageNames));
            if (Working != null && IsEditing) Flow.Load(Working, _store.FindMessage, runView: false);
            StepEditor?.Refresh();
        };
        store.MessageRenamed += (oldName, newName) =>
        {
            foreach (var step in Working?.Steps.Where(s => s.Kind == StepKind.Send && s.Message == oldName) ?? Enumerable.Empty<ScenarioStep>()) step.Message = newName;
        };
        Reload();
        Selected = Items.FirstOrDefault();
    }

    public ObservableCollection<Scenario> Items { get; } = new();

    /// <summary>역할(Host, Equipment)로 묶은 목록.</summary>
    public ICollectionView List { get; }

    public FlowViewModel Flow { get; } = new();

    /// <summary>시나리오 변수와 처음 값 (실행할 때 입력값).</summary>
    public ObservableCollection<AssignmentRow> Variables { get; } = new();

    public IReadOnlyList<Option<ScenarioRole>> Roles => Options.Roles;

    public IReadOnlyList<string> MessageNames => _store.Messages.Select(m => m.Name).ToList();

    public string VersionText => Working == null ? "" : Selected == null ? "저장 전" : $"v{Working.Version}";

    /// <summary>흐름도에 더할 단계 종류와 그 기호.</summary>
    public IReadOnlyList<PaletteItem> Palette { get; } =
        Enum.GetValues<StepKind>().Select(k => new PaletteItem(k, Options.KindText(k), FlowViewModel.Symbol(k, 22, 12))).ToArray();

    public IReadOnlyList<string> ExpectSuggestions
    {
        get
        {
            var replies = Working?.Steps.Where(s => s.Kind == StepKind.Send).Select(s => _store.FindMessage(s.Message))
                .Where(p => p is { Wait: true }).Select(p => $"S{p!.Stream}F{p.Function + 1}") ?? Enumerable.Empty<string>();
            bool equipment = Working?.Role == ScenarioRole.Equipment;
            var primaries = MessageCatalog.All.Where(m => m.Message.Function % 2 == 1 && !m.IsSentBy(equipment)).Select(m => $"S{m.Message.Stream}F{m.Message.Function}");
            return replies.Concat(primaries).Distinct().ToList();
        }
    }

    partial void OnSelectedChanged(Scenario? oldValue, Scenario? newValue)
    {
        if (_restoring) return;
        if (IsRunning || !ConfirmLeave())
        {
            Application.Current.Dispatcher.InvokeAsync(() => Restore(oldValue));
            return;
        }
        if (Selected != newValue) Application.Current.Dispatcher.InvokeAsync(() => Restore(newValue)); // 저장하면서 목록을 다시 읽었다
        Open(newValue?.Clone());
    }

    partial void OnNameChanged(string value) => Edit(w => w.Name = value.Trim());

    partial void OnDescriptionChanged(string value) => Edit(w => w.Description = value);

    partial void OnRoleChanged(ScenarioRole value) => Edit(w => w.Role = value);

    partial void OnIsDirtyChanged(bool value) => SaveCommand.NotifyCanExecuteChanged();

    /// <summary>다른 시나리오나 화면으로 가기 전에: 저장하지 않은 변경이 있으면 물어본다. 계속해도 되면 true.</summary>
    public bool ConfirmLeave()
    {
        if (!IsDirty || Working == null) return true;
        return _dialogs.YesNoCancel($"시나리오 '{Working.Name}'의 변경 내용을 저장할까요?") switch
        {
            true => TrySave(),
            false => true,
            null => false,
        };
    }

    [RelayCommand]
    void NewScenario()
    {
        if (!ConfirmLeave()) return;
        var scenario = new Scenario
        {
            Name = UniqueName("새 시나리오"),
            Role = _settings.Role,
            Steps =
            {
                new ScenarioStep { Id = "01", Kind = StepKind.Send, Next = "02" },
                new ScenarioStep { Id = "02", Kind = StepKind.End, Result = EndResult.Pass },
            },
        };
        if (Store(() => _store.SaveScenario(scenario))) Restore(Items.FirstOrDefault(s => s.Name == scenario.Name), open: true);
    }

    [RelayCommand]
    void Duplicate()
    {
        if (Working == null || !ConfirmLeave()) return;
        var copy = Working.Clone();
        copy.Name = UniqueName(Working.Name + " 복사");
        copy.Version = 0;
        if (Store(() => _store.SaveScenario(copy))) Restore(Items.FirstOrDefault(s => s.Name == copy.Name), open: true);
    }

    [RelayCommand]
    void DeleteScenario()
    {
        if (Selected is not { } scenario || IsRunning) return;
        if (!_dialogs.Confirm($"시나리오 '{scenario.Name}'을(를) 지울까요?\n\n파일은 scenarios\\deleted 폴더로 옮겨 둡니다. 실행 이력은 남습니다.")) return;
        IsDirty = false;
        Store(() => _store.DeleteScenario(scenario.Name));
        Restore(Items.FirstOrDefault(), open: true);
    }

    [RelayCommand(CanExecute = nameof(IsDirty))]
    void Save() => TrySave();

    [RelayCommand]
    void Revert()
    {
        if (Selected is { } stored) Open(stored.Clone());
    }

    /// <summary>[검사]: 실행 전에 흐름도의 문제를 찾는다.</summary>
    [RelayCommand]
    void Check()
    {
        if (Working == null) return;
        var found = ScenarioCheck.Problems(Working, _store.FindMessage);
        Problems = found.Count == 0 ? "검사했습니다. 문제가 없습니다." : string.Join(Environment.NewLine, found);
    }

    [RelayCommand]
    void CloseProblems() => Problems = "";

    /// <summary>도구 모음의 [흐름 편집]/[실행 화면] 전환 단추 (체크가 바뀌면 화면을 바꾼다).</summary>
    public bool EditorChecked
    {
        get => IsEditing;
        set
        {
            if (value != IsEditing)
            {
                if (value) ShowEditor();
                else ShowRunView();
            }
            OnPropertyChanged(); // 바꾸지 못했으면(실행 중) 단추를 되돌린다
        }
    }

    partial void OnIsEditingChanged(bool value) => OnPropertyChanged(nameof(EditorChecked));

    void ShowEditor()
    {
        if (Working == null || IsRunning) return;
        IsEditing = true;
        Flow.Load(Working, _store.FindMessage, runView: false);
        OnNodeSelected(Flow.SelectedNode);
    }

    void ShowRunView()
    {
        if (Working == null) return;
        if (Run == null && LastRun() is { } last) Run = new RunViewModel(last, last.Snapshot ?? Working, Flow);
        IsEditing = false;
        LoadRunFlow();
    }

    /// <summary>실행 화면 오른쪽의 [편집]: 흐름 편집으로 가서 그 단계를 고른다.</summary>
    [RelayCommand]
    void EditStep(string? stepId)
    {
        if (Working == null || IsRunning) return;
        ShowEditor();
        Flow.Select(stepId);
    }

    /// <summary>[시나리오 설정]: 단계 선택을 풀고 이름·역할·변수를 보인다.</summary>
    [RelayCommand]
    void ShowSettings() => Flow.SelectedNode = null;

    /// <summary>
    /// [단계 추가]: 고른 단계 뒤에(종료 단계를 골랐으면 그 앞에) 새 단계를 넣는다. 고른 단계가 없으면 성공 경로의 끝에 넣는다.
    /// [거짓 쪽에 추가]를 켰으면 고른 단계의 거짓(실패) 쪽에 넣는다. 그 자리에 있던 단계는 새 단계 뒤로 잇고, 없었으면 FAIL 종료를 함께 넣는다.
    /// </summary>
    [RelayCommand]
    void AddStep(StepKind kind)
    {
        if (Working == null || IsRunning) return;
        if (!IsEditing) ShowEditor();
        var steps = Working.Steps;
        var step = new ScenarioStep { Id = NextId(), Kind = kind };
        bool toElse = StepEditor is { AddToElse: true };
        switch (kind)
        {
            case StepKind.Send: step.Message = _store.Messages.FirstOrDefault()?.Name ?? ""; break;
            case StepKind.Wait: step.Expect = "S6F11"; step.Timeout = 10; break;
            case StepKind.If: step.Conditions.Add(new Condition { Left = "{변수}", Op = CompareOp.Equal, Right = "0" }); break;
            case StepKind.Delay: step.Seconds = 1; break;
            case StepKind.SetVariable: step.Set.Add(new Assignment { Variable = "Count", Value = "0" }); break;
            case StepKind.End when toElse: step.Result = EndResult.Fail; break; // 거짓 쪽은 종료가 없어도 FAIL이다
        }
        // 새 단계 뒤로 잇기. 거짓 쪽에 넣은 IF는 거짓일 때 그리로 간다 (둘 다 거짓이면 원래 가던 곳)
        void LinkRest(string? id, bool onElse)
        {
            if (kind == StepKind.If && onElse) step.Else = id;
            else if (kind != StepKind.End) step.Next = id;
        }
        var anchor = Flow.SelectedNode?.Step;
        var seen = new HashSet<string>(); // 되돌아가는 선이 있어도 한 바퀴만 따라간다
        if (anchor == null)
            for (var s = steps.FirstOrDefault(); s != null && seen.Add(s.Id); s = Working.Find(s.Next)) anchor = s;
        if (anchor == null) steps.Add(step);
        else if (anchor.Kind == StepKind.End)
        {
            // 종료 앞에 넣기: 종료로 오던 선을 새 단계로 돌린다
            foreach (var s in steps)
            {
                if (s.Next == anchor.Id) s.Next = step.Id;
                if (s.Else == anchor.Id) s.Else = step.Id;
            }
            LinkRest(anchor.Id, onElse: anchor.Result == EndResult.Fail);
            steps.Insert(steps.IndexOf(anchor), step);
        }
        else
        {
            LinkRest(toElse ? anchor.Else : anchor.Next, toElse);
            if (toElse) anchor.Else = step.Id;
            else anchor.Next = step.Id;
            steps.Insert(steps.IndexOf(anchor) + 1, step);
            if (toElse && step.Next == null && kind is not (StepKind.If or StepKind.End))
            {
                // 빈 거짓 쪽은 FAIL이지만 새 단계 뒤가 비면 PASS로 끝난다
                var fail = new ScenarioStep { Id = NextId(), Kind = StepKind.End, Result = EndResult.Fail };
                step.Next = fail.Id;
                steps.Insert(steps.IndexOf(step) + 1, fail);
            }
        }
        StepChanged();
        Flow.Select(step.Id);
    }

    /// <summary>단계를 지운다. 이 단계로 오던 선은 이 단계의 다음 단계로 잇는다 (거짓 쪽의 IF는 넣을 때처럼 거짓 쪽으로).</summary>
    public void DeleteStep(ScenarioStep step)
    {
        if (Working == null || IsRunning) return;
        foreach (var s in Working.Steps)
        {
            if (s.Next == step.Id) s.Next = step.Next;
            if (s.Else == step.Id) s.Else = step.Kind == StepKind.If ? step.Else : step.Next;
        }
        Working.Steps.Remove(step);
        Flow.SelectedNode = null;
        StepChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    Task RunScenario() => StartAsync(stepMode: false);

    /// <summary>
    /// [한 단계]: 멈춰 있으면 한 단계 실행하고 다시 멈춘다. 실행 중이면 다음 단계 앞에서 멈춘다.
    /// 실행 전이면 첫 단계 앞에서 멈춘 채로 시작한다 (실행이 끝날 때까지 이 명령이 진행 중이라 겹쳐 실행을 허용한다).
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    async Task StepOnce()
    {
        if (_runner is { } runner)
        {
            if (runner.IsPaused) runner.Resume(stepMode: true);
            else runner.StepMode = true;
        }
        else await StartAsync(stepMode: true);
    }

    [RelayCommand(CanExecute = nameof(IsPaused))]
    void Continue() => _runner?.Resume(stepMode: false);

    [RelayCommand(CanExecute = nameof(IsRunning))]
    void Stop() => _runner?.Stop();

    /// <summary>연결을 끊기 전에 실행을 멈춘다.</summary>
    public void StopRun() => _runner?.Stop();

    /// <summary>실행 이력에서 연다: 그때의 시나리오로 흐름도를 그리고 문제 단계를 고른다.</summary>
    public void ShowRecord(RunRecord record, string? stepId)
    {
        if (IsRunning) return;
        if (Items.FirstOrDefault(s => s.Name == record.Scenario) is { } scenario && scenario != Selected)
        {
            if (!ConfirmLeave()) return;
            Restore(scenario, open: true);
        }
        Run = new RunViewModel(record, record.Snapshot ?? Working ?? new Scenario(), Flow);
        IsEditing = false;
        LoadRunFlow();
        Flow.Select(stepId ?? record.ProblemStep);
        _navigator.Current = Page.Scenarios;
    }

    /// <summary>실행 이력의 시작 변수값을 이 시나리오의 처음 값으로 넣는다 (저장은 직접).</summary>
    public void LoadInputs(RunRecord record)
    {
        if (IsRunning || Items.FirstOrDefault(s => s.Name == record.Scenario) is not { } scenario) return;
        if (scenario != Selected)
        {
            if (!ConfirmLeave()) return;
            Restore(scenario, open: true);
        }
        foreach (var input in record.Inputs)
        {
            if (Working!.Variables.FirstOrDefault(v => v.Variable == input.Variable) is { } v) v.Value = input.Value;
            else Working.Variables.Add(new Assignment { Variable = input.Variable, Value = input.Value });
        }
        LoadVariables();
        IsDirty = true;
        ShowEditor();
        Flow.SelectedNode = null;
        _navigator.Current = Page.Scenarios;
    }

    // --- 단계 편집기가 쓰는 것 ---

    internal void StepChanged()
    {
        if (Working == null) return;
        IsDirty = true;
        Flow.Load(Working, _store.FindMessage, runView: false);
    }

    internal IReadOnlyList<Option<string>> Targets(ScenarioStep self) =>
        new[] { new Option<string>("", "여기서 끝") }
            .Concat(Working?.Steps.Where(s => s != self).Select(s => new Option<string>(s.Id, $"{s.Id} {Flow.Node(s.Id)?.Label}")) ?? Enumerable.Empty<Option<string>>())
            .ToList();

    internal void OpenMessage(string name)
    {
        if (!_messages.ConfirmLeave()) return;
        _messages.Open(name);
        _navigator.Current = Page.Messages;
    }

    /// <summary>송신 단계 미리보기: 시나리오 변수의 처음 값으로 채운 메시지.</summary>
    internal string PreviewMessage(string name)
    {
        if (_store.FindMessage(name) is not { } preset) return name.Length == 0 ? "" : $"메시지 설정 '{name}'이(가) 없습니다.";
        var values = Working?.Variables.GroupBy(v => v.Variable.Trim()).ToDictionary(g => g.Key, g => g.Last().Value) ?? new();
        try { return preset.Build(n => values.GetValueOrDefault(n)).ToString(); }
        catch (FormatException ex) { return $"{ex.Message}\n(변수 설정 단계나 수신 단계에서 채우는 값이면 실행할 때 채워집니다.)"; }
    }

    /// <summary>수신 대기 단계의 항목 경로 힌트에 쓸 메시지: 이전 실행에서 받은 것, 없으면 표준 예제.</summary>
    internal (string Source, SecsMessage? Message) SampleMessage(ScenarioStep step)
    {
        if (LastRun() is { } run && run.Last(step.Id)?.Message is { Length: > 0 } sml)
        {
            try { return ($"{run.Id}에서 받은 값", SecsMessage.Parse(sml)); }
            catch (FormatException) { }
        }
        if (!ScenarioText.TryParseName(step.Expect, out byte s, out byte f)) return ("기다릴 메시지를 S6F11처럼 쓰면 항목이 보입니다.", null);
        var spec = MessageCatalog.All.FirstOrDefault(m => m.Message.Stream == s && m.Message.Function == f);
        return spec == null ? ($"S{s}F{f}의 표준 예제가 없습니다.", null) : ("표준 예제 (실제 장비 값과 다를 수 있음)", spec.Message);
    }

    /// <summary>이 시나리오의 마지막 실행.</summary>
    internal RunRecord? LastRun() => Working == null ? null : _store.Runs.FirstOrDefault(r => r.Scenario == (Selected?.Name ?? Working.Name));

    internal IEnumerable<string> VariableNames() => Working == null
        ? Enumerable.Empty<string>()
        : Working.Variables.Select(v => v.Variable).Concat(Working.Steps.SelectMany(s => s.Set).Select(a => a.Variable)).Where(n => n.Length > 0).Distinct();

    // --- 실행 ---

    bool CanStart() => !IsRunning;

    async Task StartAsync(bool stepMode)
    {
        if (Working == null || IsRunning) return;
        if (!_session.IsStarted)
        {
            _dialogs.Info("연결이 시작되지 않았습니다. 위쪽 [연결]을 누른 뒤 실행하세요.");
            return;
        }
        if (Working.Role != _session.Role)
        {
            _dialogs.Info($"이 시나리오는 {Options.RoleText(Working.Role)} 역할인데 지금 연결은 {Options.RoleText(_session.Role)} 역할입니다.\n위쪽 역할을 바꾸고 다시 연결하세요.");
            return;
        }
        var found = ScenarioCheck.Problems(Working, _store.FindMessage);
        if (found.Count > 0 && !_dialogs.Confirm($"검사에서 문제가 {found.Count}개 나왔습니다:\n\n{string.Join("\n", found.Take(8))}\n\n그래도 실행할까요?")) return;
        if (IsDirty && !TrySave()) return;

        var scenario = Working.Clone();
        var runner = _session.CreateRunner(scenario, _store.FindMessage);
        runner.StepMode = stepMode;
        IsEditing = false;
        Flow.Load(scenario, _store.FindMessage, runView: true);
        Flow.ResetRun();
        var view = new RunViewModel(scenario, Flow);
        view.SetInputs(scenario.Variables);
        Run = view;
        runner.Updated += update => Ui.Post(() =>
        {
            view.Apply(update);
            if (update.Event is RunEvent.Paused or RunEvent.Resumed) IsPaused = update.Event == RunEvent.Paused;
        });
        _runner = runner;
        IsRunning = true;
        _session.Attach(runner);
        RunRecord record;
        try { record = await Task.Run(() => runner.RunAsync()); }
        finally
        {
            _session.Attach(null);
            _runner = null;
            IsRunning = false;
            IsPaused = false;
        }
        try { _store.SaveRun(record); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { _dialogs.Info($"실행 기록을 저장하지 못했습니다: {ex.Message}"); }
        view.Finish(record);
        if (record.ProblemStep != null) Flow.Select(record.ProblemStep);
    }

    // --- 내부 ---

    void Open(Scenario? scenario)
    {
        Working = scenario;
        IsDirty = false;
        Problems = "";
        Run = null;
        IsEditing = true;
        _restoring = true;
        Name = scenario?.Name ?? "";
        Description = scenario?.Description ?? "";
        Role = scenario?.Role ?? ScenarioRole.Host;
        _restoring = false;
        LoadVariables();
        Flow.SelectedNode = null;
        if (scenario != null) Flow.Load(scenario, _store.FindMessage, runView: false);
        else
        {
            Flow.Nodes.Clear();
            Flow.Edges.Clear();
        }
        OnPropertyChanged(nameof(VersionText));
        OnNodeSelected(null);
    }

    void LoadVariables()
    {
        Variables.Clear();
        foreach (var v in Working?.Variables ?? new()) Variables.Add(new AssignmentRow(v, VariablesChanged));
    }

    [RelayCommand]
    void AddVariable()
    {
        if (Working == null) return;
        var v = new Assignment { Variable = $"Var{Working.Variables.Count + 1}", Value = "" };
        Working.Variables.Add(v);
        Variables.Add(new AssignmentRow(v, VariablesChanged));
        VariablesChanged();
    }

    [RelayCommand]
    void RemoveVariable(AssignmentRow row)
    {
        Working?.Variables.Remove(row.Assignment);
        Variables.Remove(row);
        VariablesChanged();
    }

    void VariablesChanged()
    {
        IsDirty = true;
        StepEditor?.Refresh();
    }

    void Edit(Action<Scenario> change)
    {
        if (_restoring || Working == null) return;
        change(Working);
        IsDirty = true;
    }

    void OnNodeSelected(FlowNodeViewModel? node)
    {
        if (IsEditing) StepEditor = node == null || Working == null ? null : new StepEditorViewModel(node.Step, this);
        else Run?.ShowStep(node?.Id);
    }

    void LoadRunFlow()
    {
        if (Run == null)
        {
            Flow.Load(Working!, _store.FindMessage, runView: true);
            Flow.ResetRun();
            return;
        }
        Flow.Load(Run.Scenario, _store.FindMessage, runView: true);
        if (Run.Record != null) Run.Finish(Run.Record);
    }

    bool TrySave()
    {
        if (Working == null) return false;
        var oldName = Selected?.Name;
        if (!Store(() => _store.SaveScenario(Working, oldName))) return false;
        IsDirty = false;
        OnPropertyChanged(nameof(VersionText));
        return true;
    }

    bool Store(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            _dialogs.Info($"저장하지 못했습니다: {ex.Message}");
            return false;
        }
    }

    void Reload()
    {
        var keep = Working?.Name;
        var fallback = Selected?.Name;
        _restoring = true; // 목록을 비우는 동안 선택이 풀려도 편집 사본은 그대로
        try
        {
            Items.Clear();
            foreach (var scenario in _store.Scenarios) Items.Add(scenario);
            Selected = Items.FirstOrDefault(s => s.Name == keep) ?? Items.FirstOrDefault(s => s.Name == fallback);
        }
        finally { _restoring = false; }
        OnPropertyChanged(nameof(VersionText));
    }

    void Restore(Scenario? scenario, bool open = false)
    {
        _restoring = true;
        Selected = scenario;
        _restoring = false;
        if (open) Open(scenario?.Clone());
    }

    string NextId()
    {
        int max = Working!.Steps.Select(s => int.TryParse(s.Id, out int n) ? n : 0).DefaultIfEmpty(0).Max();
        for (int n = max + 1; ; n++)
        {
            var id = n.ToString("00");
            if (Working.Find(id) == null) return id;
        }
    }

    string UniqueName(string name)
    {
        var unique = name.Trim();
        for (int i = 2; _store.Scenarios.Any(s => string.Equals(s.Name, unique, StringComparison.OrdinalIgnoreCase)); i++) unique = $"{name.Trim()} ({i})";
        return unique;
    }
}
