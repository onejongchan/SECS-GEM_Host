using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// "연속 실행": 시나리오 여러 개를 차례로 돌리고 결과를 하나로 모은다. 왼쪽은 목록과 지난 결과, 오른쪽은 편집과 결과 표.
/// 시나리오마다의 자세한 기록은 실행 이력(RUN-###)에 남는다.
/// </summary>
public sealed partial class SuitesViewModel : ObservableObject
{
    static readonly TimeSpan LinkLimit = TimeSpan.FromMinutes(1); // 도중에 끊기면 다시 연결될 때까지 이만큼 기다린다

    readonly ProjectStore _store;
    readonly SecsSession _session;
    readonly ScenariosViewModel _scenarios;
    readonly IDialogs _dialogs;
    CancellationTokenSource? _stop;
    SuiteRecord? _running;
    string? _opened; // 편집하는 것이 저장된 이름
    bool _reloading;

    [ObservableProperty] string? selected;
    [ObservableProperty] SuiteEditViewModel? edit;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReportCommand))]
    SuiteRecord? selectedRecord;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenRunCommand))]
    SuiteRow? selectedRow;

    [ObservableProperty] string problems = "";

    /// <summary>결과 표 위의 한 줄: 실행 중이면 지금 하는 일, 끝났으면 요약.</summary>
    [ObservableProperty] string status = "";

    /// <summary>PASS가 아닌 줄만 보인다.</summary>
    [ObservableProperty] bool onlyProblems;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(ReportCommand))]
    bool isRunning;

    public SuitesViewModel(ProjectStore store, SecsSession session, ScenariosViewModel scenarios, IDialogs dialogs)
    {
        _store = store;
        _session = session;
        _scenarios = scenarios;
        _dialogs = dialogs;
        RowsView = new ListCollectionView(Rows) { Filter = o => !OnlyProblems || ((SuiteRow)o).Outcome != RunOutcome.Passed };
        store.SuitesChanged += () => Ui.Post(Reload); // 목록을 고르는 도중에 저장하기도 한다: 끝난 뒤에 다시 읽는다
        store.ScenarioRenamed += (old, name) => Edit?.ScenarioRenamed(old, name);
        store.ScenariosChanged += () => Edit?.ReadScenarios();
        foreach (var run in store.SuiteRuns) Records.Add(run);
        Open(store.Suites.FirstOrDefault()?.Name);
        Reload();
        SelectedRecord = Records.FirstOrDefault();
    }

    public ObservableCollection<string> Suites { get; } = new();

    /// <summary>지난 결과. 최근 것이 앞이고, 실행 중이면 그 실행이 맨 앞.</summary>
    public ObservableCollection<SuiteRecord> Records { get; } = new();

    ObservableCollection<SuiteRow> Rows { get; } = new();

    /// <summary>고른 결과의 줄들.</summary>
    public ICollectionView RowsView { get; }

    // ---------- 목록과 편집 ----------

    partial void OnSelectedChanged(string? value)
    {
        if (_reloading) return;
        if (value != null && ConfirmLeave()) Open(value);
        else Ui.Post(Reload); // 고르던 것으로 되돌린다
    }

    /// <summary>다른 것이나 화면으로 가기 전에: 저장하지 않은 변경이 있으면 물어본다. 계속해도 되면 true.</summary>
    public bool ConfirmLeave() => Edit is not { IsDirty: true } || _dialogs.YesNoCancel($"연속 실행 '{Edit.Name}'의 변경 내용을 저장할까요?") switch
    {
        true => TrySave(),
        false => true,
        null => false,
    };

    [RelayCommand]
    void New()
    {
        if (ConfirmLeave()) Create(new Suite { Name = "새 연속 실행" });
    }

    [RelayCommand]
    void Duplicate()
    {
        if (Edit == null || !ConfirmLeave()) return;
        var copy = Edit.ToSuite();
        copy.Name += " 복사";
        Create(copy);
    }

    void Create(Suite suite)
    {
        var name = suite.Name;
        for (int i = 2; _store.Suites.Any(s => string.Equals(s.Name, suite.Name, StringComparison.OrdinalIgnoreCase)); i++) suite.Name = $"{name} ({i})";
        if (Store(() => _store.SaveSuite(suite))) Open(suite.Name);
    }

    [RelayCommand]
    void Delete()
    {
        if (_opened is not { } name || !_dialogs.Confirm($"연속 실행 '{name}'을(를) 지울까요?\n\n파일은 suites\\deleted 폴더로 옮겨 둡니다. 시나리오와 결과는 남습니다.")) return;
        if (Store(() => _store.DeleteSuite(name))) Open(_store.Suites.FirstOrDefault()?.Name);
    }

    [RelayCommand]
    void Save()
    {
        if (Edit is { IsDirty: true }) TrySave();
    }

    /// <summary>[되돌리기]: 마지막으로 저장한 상태로.</summary>
    [RelayCommand]
    void Revert() => Open(_opened);

    [RelayCommand]
    void CloseProblems() => Problems = "";

    // ---------- 실행 ----------

    bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart))]
    async Task Start()
    {
        if (Edit == null || Edit.IsDirty && !TrySave()) return;
        var suite = Edit.ToSuite();
        if (_session.Refuse(_store.FindScenario(suite.Items.FirstOrDefault()?.Scenario ?? "") ?? new Scenario { Role = _session.Role }) is { } reason)
        {
            _dialogs.Info(reason);
            return;
        }
        var found = suite.Problems(_session.Role, _store.FindScenario, _store.FindMessage);
        Problems = string.Join(Environment.NewLine, found);
        if (suite.Items.Count == 0 || found.Count > 0 && !_dialogs.Confirm($"검사에서 문제가 {found.Count}개 나왔습니다:\n\n{string.Join("\n", found.Take(8))}\n\n그래도 실행할까요?")) return;

        var o = _session.Connection.Options;
        var record = _running = new SuiteRecord
        {
            Suite = suite.Name, Role = _session.Role, Started = DateTime.Now, Outcome = RunOutcome.Running, Link = $"{o.Mode} {o.IpAddress}:{o.Port}, Device ID {o.DeviceId}",
        };
        int total = suite.Items.Count * Math.Max(suite.Repeat, 1);
        using var stop = _stop = new CancellationTokenSource();
        IsRunning = true;
        _session.Running = $"연속 실행 '{suite.Name}'";
        Records.Insert(0, record);
        SelectedRecord = record;
        try
        {
            await suite.RunAsync(record, _store.FindScenario, (scenario, inputs) => RunOneAsync(record, total, scenario, inputs, stop.Token), result =>
            {
                if (SelectedRecord != record) return;
                bool follow = SelectedRow == null || SelectedRow == Rows[^1]; // 지난 줄을 골라 보고 있으면 그대로 둔다
                var row = new SuiteRow(result);
                if (Rows.Count < record.Results.Count) Rows.Add(row);
                else Rows[^1] = row;
                if (follow) SelectedRow = row;
            }, stop.Token);
        }
        finally
        {
            _session.Running = null;
            _stop = null;
            _running = null;
            IsRunning = false;
        }
        record.Equipment = _session.Equipment;
        Store(() => _store.SaveSuiteRun(record));
        // 번호와 결과가 정해졌다: 목록의 줄을 새로 그린다
        bool shown = SelectedRecord == record;
        int i = Records.IndexOf(record);
        Records.RemoveAt(i);
        Records.Insert(i, record);
        if (!shown) return;
        SelectedRecord = null;
        SelectedRecord = record;
    }

    async Task<RunRecord> RunOneAsync(SuiteRecord record, int total, Scenario scenario, IReadOnlyList<Assignment> inputs, CancellationToken stop)
    {
        void Show(string what)
        {
            if (SelectedRecord == record) Status = $"실행 중, {total}개 중 {record.Results.Count}번째, {scenario.Name} {what}";
        }
        if (_session.Connection.State != SecsGem.HsmsState.Selected) Show("연결을 기다림");
        await _session.WaitForLinkAsync(LinkLimit, stop);
        var runner = _session.CreateRunner(scenario, _store.FindMessage);
        runner.Updated += update =>
        {
            if (update is { Event: RunEvent.StepStarted, Step: { } step }) Ui.Post(() => { if (_running == record) Show($"{step.StepId}단계"); });
        };
        var run = await _session.RunAsync(runner, inputs, stop);
        Store(() => _store.SaveRun(run));
        return run;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    void Stop() => _stop?.Cancel();

    /// <summary>연결을 끊기 전에 실행을 멈춘다.</summary>
    public void StopRun() => Stop();

    // ---------- 결과 ----------

    partial void OnSelectedRecordChanged(SuiteRecord? value)
    {
        Rows.Clear();
        foreach (var result in value?.Results ?? new()) Rows.Add(new SuiteRow(result));
        SelectedRow = value == _running ? Rows.LastOrDefault() : Rows.FirstOrDefault(row => row.Outcome != RunOutcome.Passed);
        Status = value == null ? "" : value == _running ? "실행 중" : string.Join(", ", new[] { value.Id, value.Summary, Options.Duration(value.Seconds), value.Equipment, value.Link }.Where(text => text.Length > 0));
    }

    partial void OnOnlyProblemsChanged(bool value) => RowsView.Refresh();

    bool CanOpenRun() => SelectedRow is { Run.Length: > 0 };

    /// <summary>[실행 화면에서 보기]: 고른 시나리오의 기록을 시나리오 화면에서 연다. 문제 단계가 있으면 그 단계를 고른다.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenRun))]
    void OpenRun()
    {
        if (_store.Runs.FirstOrDefault(r => r.Id == SelectedRow!.Run) is { } run) _scenarios.ShowRecord(run, run.ProblemStep);
        else _dialogs.Info($"실행 이력 {SelectedRow!.Run}이(가) 없습니다.");
    }

    bool CanReport() => SelectedRecord != null && SelectedRecord != _running;

    /// <summary>[보고서]: 고른 결과를 인쇄할 수 있는 HTML로 저장한다.</summary>
    [RelayCommand(CanExecute = nameof(CanReport))]
    void Report() => SuiteReport.Save(_dialogs, SelectedRecord!, _store);

    // ---------- 내부 ----------

    void Open(string? name)
    {
        _opened = name;
        Problems = "";
        Edit = name != null && _store.FindSuite(name) is { } suite ? new SuiteEditViewModel(suite, _store) : null;
    }

    // 목록을 다시 읽고 편집하는 것을 고른다
    void Reload()
    {
        _reloading = true;
        if (!Suites.SequenceEqual(_store.Suites.Select(suite => suite.Name)))
        {
            Suites.Clear();
            foreach (var suite in _store.Suites) Suites.Add(suite.Name);
        }
        Selected = _opened;
        _reloading = false;
    }

    bool TrySave()
    {
        if (Edit!.Error() is { } error)
        {
            _dialogs.Info(error);
            return false;
        }
        var suite = Edit.ToSuite();
        if (!Store(() => _store.SaveSuite(suite, _opened))) return false;
        _opened = suite.Name;
        Edit.Saved();
        return true;
    }

    bool Store(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _dialogs.Info($"저장하지 못했습니다: {ex.Message}");
            return false;
        }
    }
}

/// <summary>결과 표의 한 줄.</summary>
public sealed record SuiteRow(int Round, string Scenario, RunOutcome Outcome, string Seconds, string? ProblemStep, string Text, string Run)
{
    public SuiteRow(SuiteResult r) : this(r.Round, r.Scenario, r.Outcome, r.Outcome == RunOutcome.Running ? "" : Options.Duration(r.Seconds), r.ProblemStep, r.Outcome == RunOutcome.Passed ? "" : r.Summary, r.Run) { }
}
