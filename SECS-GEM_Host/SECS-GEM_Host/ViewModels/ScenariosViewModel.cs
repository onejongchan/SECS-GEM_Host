using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>[단계 추가]의 한 칸: 종류와 이름.</summary>
public sealed record PaletteItem(StepKind Value, string Text);

/// <summary>
/// "시나리오": 목록, 흐름 편집(흐름도 + 단계 설정), 실행 화면(진행, 문제 단계, 판정 근거, 통신 로그).
/// 편집은 사본에 하고 [저장]으로 저장한다 (버전이 오른다). 실행하면 먼저 저장하고, 끝나면 실행 이력에 남긴다.
/// </summary>
public sealed partial class ScenariosViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly ProjectFolders _folders;
    readonly SecsSession _session;
    readonly IDialogs _dialogs;
    readonly Navigator _navigator;
    readonly MessagesViewModel _messages;
    readonly SettingsViewModel _settings;
    ScenarioRunner? _runner;
    string? _opened; // 편집하는 시나리오가 저장된 이름
    string _logs = System.IO.Path.Combine(AppContext.BaseDirectory, "logs"); // 통신 로그를 고를 폴더: 처음에는 이 프로그램의 로그, 그다음은 마지막에 고른 곳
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

    public ScenariosViewModel(ProjectStore store, ProjectFolders folders, SecsSession session, IDialogs dialogs, Navigator navigator, MessagesViewModel messages, SettingsViewModel settings)
    {
        _store = store;
        _folders = folders;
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
            StartEdits(); // 편집 취소가 없어진 이름을 되살리지 않게
            OnNodeSelected(Flow.SelectedNode);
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

    /// <summary>흐름도에 더할 단계 종류.</summary>
    public IReadOnlyList<PaletteItem> Palette { get; } = Enum.GetValues<StepKind>().Select(k => new PaletteItem(k, Options.KindText(k))).ToArray();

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

    partial void OnNameChanged(string value) => Edit(w => w.Name = value.Trim(), nameof(Name));

    partial void OnDescriptionChanged(string value) => Edit(w => w.Description = value, nameof(Description));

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

    /// <summary>[가져오기]: 다른 프로젝트의 시나리오 파일을 거기서 쓰는 메시지 설정과 함께 넣는다.</summary>
    [RelayCommand]
    void Import()
    {
        if (!ConfirmLeave()) return;
        var projects = System.IO.Path.Combine(_folders.Root, "projects");
        var (scenarios, messages) = (new List<string>(), new List<string>());
        foreach (var file in _dialogs.OpenFiles("시나리오 (*.json)|*.json", System.IO.Directory.Exists(projects) ? projects : _folders.Root))
            if (!Store(() =>
                {
                    var added = _store.ImportScenario(file);
                    scenarios.Add(added.Scenario.Name);
                    messages.AddRange(added.Messages.Select(m => m.Name));
                }, "가져오지")) break;
        if (scenarios.Count == 0) return;
        Restore(Items.FirstOrDefault(s => s.Name == scenarios[0]), open: true);
        _dialogs.Info($"시나리오를 넣었습니다: {string.Join(", ", scenarios)}" + (messages.Count > 0 ? $"\n\n함께 넣은 메시지: {string.Join(", ", messages)}" : ""));
    }

    /// <summary>[로그에서]: 통신 로그에서 고른 메시지로 시나리오를 만들어 넣는다.</summary>
    [RelayCommand]
    async Task FromLog()
    {
        if (!ConfirmLeave()) return;
        var files = _dialogs.OpenFiles("통신 로그 (*.log;*.txt)|*.log;*.txt|모든 파일 (*.*)|*.*", _logs);
        if (files.Count == 0) return;
        _logs = System.IO.Path.GetDirectoryName(files[0])!;
        var log = new LogViewModel(files, _settings.Role, _session.LogReply());
        var reading = log.ReadAsync();
        bool chosen = _dialogs.Choose(log);
        await reading;
        if (!chosen || log.Made is not { } made || !Store(() => _store.AddLog(made), "만들지")) return;
        var scenario = made.Record.Snapshot!;
        Restore(Items.FirstOrDefault(s => s.Name == scenario.Name), open: true);
        _dialogs.Info($"시나리오를 만들었습니다: {scenario.Name}\n\n단계 {scenario.Steps.Count}개, 메시지 설정 {made.Record.Messages.Count}개"
            + (scenario.Variables.Count > 0 ? $", 변수 {string.Join(", ", scenario.Variables.Select(v => v.Variable))}" : "")
            + $"\n\n로그는 실행 이력에 {made.Record.Id}로 남겼습니다. 시나리오를 실행한 뒤 실행 이력에서 로그와 비교할 수 있습니다.");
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

    /// <summary>[되돌리기]: 마지막으로 저장한 상태로. 이것도 편집 취소로 되돌릴 수 있다.</summary>
    [RelayCommand]
    void Revert()
    {
        if (Stored is not { } stored) return;
        if (!IsEditing) ShowEditor();
        var step = Flow.SelectedNode?.Step.Key;
        Show(stored.Clone(), step);
        Record(step);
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

    partial void OnIsEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(EditorChecked));
        EditCommandsChanged();
    }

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
        var step = Run?.Scenario.Find(stepId);
        ShowEditor();
        Flow.Select(step == null ? null : Working.Same(step)?.Id); // 실행한 뒤에 번호가 바뀌었을 수 있다
    }

    /// <summary>[시나리오 설정]: 단계 선택을 풀고 이름·역할·변수를 보인다.</summary>
    [RelayCommand]
    void ShowSettings() => Flow.SelectedNode = null;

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
        ShowEditor();
        var before = Flow.SelectedNode?.Step.Key;
        foreach (var input in record.Inputs)
        {
            if (Working!.Variables.FirstOrDefault(v => v.Variable == input.Variable) is { } v) v.Value = input.Value;
            else Working.Variables.Add(new Assignment { Variable = input.Variable, Value = input.Value });
        }
        LoadVariables();
        Flow.SelectedNode = null;
        Record(before);
        _navigator.Current = Page.Scenarios;
    }

    // --- 단계 편집기가 쓰는 것 ---

    /// <summary>단계의 설정을 고쳤다. typing은 글을 친 입력칸 (콤보나 확인란이면 null).</summary>
    internal void StepChanged(object? typing)
    {
        if (Working == null) return;
        Flow.Load(Working, _store.FindMessage, runView: false);
        Record(Flow.SelectedNode?.Step.Key, typing);
    }

    internal IReadOnlyList<Option<string>> Targets(ScenarioStep self, EndResult end) =>
        new[] { new Option<string>("", end == EndResult.Pass ? "여기서 끝 (PASS)" : "여기서 끝 (FAIL)") }
            .Concat(Working?.Steps.Where(s => s != self).Select(s => new Option<string>(s.Id, $"{s.Id} {Flow.Node(s.Id)?.Label}")) ?? Enumerable.Empty<Option<string>>())
            .ToList();

    internal void OpenMessage(string name)
    {
        if (!_messages.ConfirmLeave()) return;
        _messages.Open(name);
        _navigator.Current = Page.Messages;
    }

    /// <summary>메시지 SML에 든 맵을 창으로 본다.</summary>
    [RelayCommand]
    internal void ShowMap(string sml) => MapViewModel.Show(sml, _dialogs);

    /// <summary>송신 단계 미리보기: 시나리오 변수의 처음 값으로 채운 메시지.</summary>
    internal string PreviewMessage(string name)
    {
        if (_store.FindMessage(name) is not { } preset) return name.Length == 0 ? "" : $"메시지 설정 '{name}'이(가) 없습니다.";
        var values = Working?.Variables.GroupBy(v => v.Variable.Trim()).ToDictionary(g => g.Key, g => g.Last().Value) ?? new();
        var asked = MessagesViewModel.AskedItems(preset, Working?.Role ?? ScenarioRole.Host);
        try { return preset.Build(n => values.GetValueOrDefault(n) ?? asked(n)).ToString(); }
        catch (FormatException ex) { return $"{ex.Message}\n(변수 설정 단계나 수신 단계에서 채우는 값이면 실행할 때 채워집니다.)"; }
    }

    /// <summary>수신 대기 단계의 항목 경로 힌트에 쓸 메시지: 이전 실행에서 받은 것(Received), 없으면 표준 예제.</summary>
    internal (string Source, SecsMessage? Message, bool Received) SampleMessage(ScenarioStep step)
    {
        if (!ScenarioText.TryParseName(step.Expect, out byte s, out byte f)) return ("기다릴 메시지를 S6F11처럼 쓰면 항목이 보입니다.", null, false);
        if (LastRun() is { } run && MessageOf(run, step) is { } received && received.Stream == s && received.Function == f) return ($"{run.Id}에서 받은 값", received, true);
        return MessageCatalog.Sample(s, f, fromEquipment: Working?.Role != ScenarioRole.Equipment) is { } sample ? ("표준 예제 (실제 장비 값과 다를 수 있음)", sample, false) : ($"S{s}F{f}의 표준 예제가 없습니다.", null, false);
    }

    /// <summary>그 실행에서 이 단계가 보내거나 받은 메시지.</summary>
    internal static SecsMessage? MessageOf(RunRecord run, ScenarioStep? step)
    {
        try { return step != null && run.Last(step)?.Message is { Length: > 0 } sml ? SecsMessage.Parse(sml) : null; }
        catch (FormatException) { return null; }
    }

    /// <summary>이 시나리오의 마지막 실행.</summary>
    internal RunRecord? LastRun() => _store.Runs.FirstOrDefault(r => r.Scenario == _opened);

    internal IEnumerable<string> VariableNames() => Working == null
        ? Enumerable.Empty<string>()
        : Working.Variables.Select(v => v.Variable).Concat(Working.Steps.SelectMany(s => s.Set).Select(a => a.Variable)).Where(n => n.Length > 0).Distinct();

    // --- 실행 ---

    bool CanStart() => !IsRunning;

    async Task StartAsync(bool stepMode)
    {
        if (Working == null || IsRunning) return;
        if (_session.Refuse(Working) is { } reason)
        {
            _dialogs.Info(reason);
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
        _session.Running = $"시나리오 '{scenario.Name}'";
        RunRecord record;
        try { record = await _session.RunAsync(runner); }
        finally
        {
            _session.Running = null;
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

    Scenario? Stored => _opened == null ? null : _store.FindScenario(_opened);

    void Open(Scenario? scenario)
    {
        _opened = scenario?.Name;
        Problems = "";
        Run = null;
        IsEditing = true;
        Show(scenario, null);
        StartEdits();
        OnNodeSelected(null);
    }

    // 편집 화면의 시나리오를 바꾸고 그 단계를 고른다
    void Show(Scenario? scenario, string? stepKey)
    {
        Working = scenario;
        _restoring = true;
        Name = scenario?.Name ?? "";
        Description = scenario?.Description ?? "";
        Role = scenario?.Role ?? ScenarioRole.Host;
        _restoring = false;
        LoadVariables();
        if (scenario != null) Draw(stepKey);
        else
        {
            Flow.Nodes.Clear();
            Flow.Edges.Clear();
        }
        OnPropertyChanged(nameof(VersionText));
    }

    void Draw(string? stepKey)
    {
        Flow.SelectedNode = null; // 번호와 선이 바뀌었을 수 있으니 단계 설정을 새로 연다
        Flow.Load(Working!, _store.FindMessage, runView: false);
        Flow.SelectedNode = Flow.Nodes.FirstOrDefault(n => n.Step.Key == stepKey);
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

    void VariablesChanged(object? typing = null)
    {
        StepEditor?.Refresh();
        Record(null, typing);
    }

    void Edit(Action<Scenario> change, object? typing = null)
    {
        if (_restoring || Working == null) return;
        change(Working);
        Record(null, typing);
    }

    void OnNodeSelected(FlowNodeViewModel? node)
    {
        if (IsEditing) StepEditor = node == null || Working == null ? null : new StepEditorViewModel(node.Step, this);
        else Run?.ShowStep(node?.Id);
        EditCommandsChanged();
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
        var oldName = _opened;
        _opened = Working.Name; // 저장하면 목록을 다시 읽으면서 이 이름을 고른다
        if (!Store(() => _store.SaveScenario(Working, oldName)))
        {
            _opened = oldName;
            return false;
        }
        EditsChanged();
        OnPropertyChanged(nameof(VersionText));
        return true;
    }

    bool Store(Action action, string failed = "저장하지")
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            _dialogs.Info($"{failed} 못했습니다: {ex.Message}");
            return false;
        }
    }

    void Reload()
    {
        _restoring = true; // 목록을 비우는 동안 선택이 풀려도 편집 사본은 그대로
        try
        {
            Items.Clear();
            foreach (var scenario in _store.Scenarios) Items.Add(scenario);
            Selected = Items.FirstOrDefault(s => s.Name == _opened);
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

    string UniqueName(string name)
    {
        var unique = name.Trim();
        for (int i = 2; _store.Scenarios.Any(s => string.Equals(s.Name, unique, StringComparison.OrdinalIgnoreCase)); i++) unique = $"{name.Trim()} ({i})";
        return unique;
    }
}
