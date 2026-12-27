using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

public enum JobView
{
    Edit,
    Run,
}

/// <summary>
/// "Job / Lot": 장비 구성의 장비들에 연결해서 Job 하나(여러 Lot)를 그 구성의 단계대로 따라간다.
/// 왼쪽은 Job 목록과 지난 결과, 오른쪽은 Job 편집과 진행 화면 중 하나.
/// 명령과 회신은 연결(LineHost)이 스스로 보내고, 이 화면은 진행을 읽어 보인다.
/// </summary>
public sealed partial class JobsViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly LineSession _line;
    readonly IDialogs _dialogs;
    JobRecord? _running;
    string? _opened; // 편집하는 Job이 저장된 이름
    LineHost? _host; // 화면에 보이는 연결과, 마지막으로 읽은 그 Version
    int _seen;
    bool _reloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(View))]
    JobView mode;

    [ObservableProperty] string? selectedJob;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(View))]
    JobEditViewModel? edit;

    /// <summary>진행 화면에 보이는 실행. null이면 실시간: 실행 중인 Job, 없으면 Job 없이 주고받는 메시지.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    JobRecord? selectedResult;

    [ObservableProperty] string problems = "";
    [ObservableProperty] HostFault fault;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(PushCommand), nameof(ExportCommand))]
    bool isRunning;

    public JobsViewModel(ProjectStore store, LineSession line, IDialogs dialogs)
    {
        _store = store;
        _line = line;
        _dialogs = dialogs;
        store.JobsChanged += () => Ui.Post(Reload); // 목록을 고르는 도중에 저장하기도 한다: 끝난 뒤에 다시 읽는다
        store.LineRenamed += (old, name) => Edit?.LineRenamed(old, name);
        store.LinesChanged += () => Edit?.ReadLines();
        line.Changed += OnLineChanged;
        line.Finished += OnFinished;
        Run.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(JobRunViewModel.SelectedLot)) PushCommand.NotifyCanExecuteChanged(); };
        foreach (var run in store.JobRuns) Results.Add(run);
        Open(store.Jobs.FirstOrDefault()?.Name);
        Reload();
    }

    public ObservableCollection<string> Jobs { get; } = new();

    /// <summary>지난 결과. 최근 것이 앞이고, 실행 중이면 그 실행이 맨 앞.</summary>
    public ObservableCollection<JobRecord> Results { get; } = new();

    public JobRunViewModel Run { get; } = new();

    public IReadOnlyList<Option<HostFault>> Faults => Options.HostFaults;

    /// <summary>오른쪽 화면.</summary>
    public object? View => Mode == JobView.Edit ? Edit : Run;

    /// <summary>[연결]이 연결할 장비 구성.</summary>
    public string LineName => Edit?.Line ?? "";

    // ---------- Job 목록과 편집 ----------

    partial void OnSelectedJobChanged(string? oldValue, string? newValue)
    {
        if (_reloading) return;
        if (newValue != null && ConfirmLeave())
        {
            Open(newValue);
            Mode = JobView.Edit;
        }
        else Ui.Post(Reload); // 고르던 Job으로 되돌린다
    }

    partial void OnEditChanged(JobEditViewModel? oldValue, JobEditViewModel? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnEdited;
        if (newValue != null) newValue.PropertyChanged += OnEdited;
        OnPropertyChanged(nameof(LineName));
    }

    void OnEdited(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobEditViewModel.Line)) OnPropertyChanged(nameof(LineName));
    }

    /// <summary>다른 Job이나 화면으로 가기 전에: 저장하지 않은 변경이 있으면 물어본다. 계속해도 되면 true.</summary>
    public bool ConfirmLeave() => Edit is not { IsDirty: true } || _dialogs.YesNoCancel($"Job '{Edit.Name}'의 변경 내용을 저장할까요?") switch
    {
        true => TrySave(),
        false => true,
        null => false,
    };

    [RelayCommand]
    void NewJob()
    {
        if (!ConfirmLeave()) return;
        var job = new Job { Name = UniqueName("새 Job"), Line = Edit?.Line ?? _store.Lines.FirstOrDefault()?.Name ?? "", Recipe = Edit?.Recipe ?? "", Map = Edit?.ToJob().Map ?? "" };
        if (job.Map.Length == 0) job.Map = "1111\n1111";
        if (Store(() => _store.SaveJob(job))) OpenEditor(job.Name);
    }

    [RelayCommand]
    void Duplicate()
    {
        if (Edit == null || !ConfirmLeave()) return;
        var job = Edit.ToJob();
        job.Name = UniqueName(job.Name + " 복사");
        if (Store(() => _store.SaveJob(job))) OpenEditor(job.Name);
    }

    [RelayCommand]
    void DeleteJob()
    {
        if (_opened is not { } name || !_dialogs.Confirm($"Job '{name}'을(를) 지울까요?\n\n파일은 jobs\\deleted 폴더로 옮겨 둡니다. 결과는 남습니다.")) return;
        if (Store(() => _store.DeleteJob(name))) OpenEditor(_store.Jobs.FirstOrDefault()?.Name);
    }

    [RelayCommand]
    void Save()
    {
        if (Edit != null && TrySave()) Check();
    }

    /// <summary>[되돌리기]: 마지막으로 저장한 상태로.</summary>
    [RelayCommand]
    void Revert() => Open(_opened);

    [RelayCommand]
    void CloseProblems() => Problems = "";

    // ---------- 연결과 실행 ----------

    /// <summary>이 Job의 장비 구성으로 연결한다. 연결을 시작했으면 true.</summary>
    public async Task<bool> ConnectAsync()
    {
        if (CheckLine() is not { } line) return false;
        if (await _line.UseAsync(line) is not { } error) return true;
        _dialogs.Info(error);
        return false;
    }

    public async Task DisconnectAsync()
    {
        Stop();
        await _line.StopAsync();
    }

    bool CanStart() => !IsRunning;

    /// <summary>[시작]: Job을 저장하고, 그 장비 구성으로 연결되어 있지 않으면 연결한 뒤 시작한다. 장비가 준비되기를 기다리지 않아도 된다.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    async Task Start()
    {
        if (Edit == null || Edit.IsDirty && !TrySave()) return;
        var job = Edit.ToJob();
        if (!Check() || !await ConnectAsync() || _line.Host is not { } host || IsRunning) return; // 연결하는 동안 [시작]을 또 누르거나 연결을 끊었을 수 있다
        _running = host.Start(job);
        IsRunning = true;
        Results.Insert(0, _running);
        SelectedResult = _running;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    void Stop()
    {
        if (_line.Host?.Stop() is { } record) OnFinished(record); // null: 방금 스스로 끝나서 Finished가 오고 있다
    }

    bool CanPush() => IsRunning && IsLive && Run.SelectedLot is { State: not LotState.Done };

    /// <summary>[명령 보내기]: 장비가 Lot의 도착을 보고하지 않거나 명령을 거절했을 때, 고른 Lot의 명령을 직접 보낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanPush))]
    void Push()
    {
        if (_line.Host?.Push(Run.SelectedLot!.LotId) == false) _dialogs.Info("보낼 명령이 없습니다. 이미 보냈거나, 앞 Lot이나 장비를 기다리는 중입니다.");
    }

    /// <summary>[실시간]: 지난 결과를 보다가 지금 연결에서 주고받는 것으로 돌아온다.</summary>
    [RelayCommand]
    void ShowLive()
    {
        SelectedResult = _running;
        Mode = JobView.Run;
    }

    partial void OnFaultChanged(HostFault value)
    {
        if (_line.Host is { } host) host.Fault = value;
    }

    partial void OnSelectedResultChanged(JobRecord? value)
    {
        if (_reloading) return;
        ReadRun();
        if (value != null) Mode = JobView.Run;
    }

    void OnLineChanged()
    {
        if (_line.Host is not { } host) return;
        if (host != _host) // 새로 연결했다
        {
            (_host, _seen) = (host, -1);
            host.Fault = Fault;
        }
        Run.Tick();
        if (host.Version == _seen) return;
        _seen = host.Version;
        Fault = host.Fault; // 한 번 쓰면 저절로 풀린다
        if (IsLive) ReadRun();
        PushCommand.NotifyCanExecuteChanged();
    }

    bool IsLive => SelectedResult == null || SelectedResult == _running;

    // 진행 화면에 고른 실행을 보인다: 실시간은 연결에서, 지난 결과는 저장된 것에서
    void ReadRun()
    {
        if (!IsLive)
        {
            _store.LoadLog(SelectedResult!);
            Run.Update(SelectedResult, SelectedResult!.Log);
        }
        else if (_line.Host is { } host)
        {
            host.Read((record, log) =>
            {
                if (record != null || _running == null) Run.Update(record, log); // 방금 끝난 Job은 Finished가 와서 보인다
            });
        }
        else Run.Update(null, Array.Empty<LineEntry>());
    }

    void OnFinished(JobRecord record)
    {
        bool shown = IsLive;
        _running = null;
        IsRunning = false;
        try { _store.SaveJobRun(record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Info($"결과를 저장하지 못했습니다: {ex.Message}"); }
        // 번호와 결과가 정해졌다: 목록의 줄을 새로 그린다
        _reloading = true;
        int i = Results.IndexOf(record);
        Results.RemoveAt(i);
        Results.Insert(i, record);
        if (shown) SelectedResult = record;
        _reloading = false;
        ReadRun();
    }

    /// <summary>[CSV로 내보내기]: 보이는 실행의 Lot, Strip, Tray, 문제, 통신 로그.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    void Export()
    {
        var run = SelectedResult!;
        var line = run.Line;
        var steps = line.Used.ToLookup(step => step.Scope);
        var csv = new CsvFile();
        static string At(DateTime? time) => time?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "";
        csv.Line("Job", run.Job, run.Id);
        csv.Line("장비 구성", line.Name);
        csv.Line("시작", At(run.Started));
        csv.Line("걸린 시간(초)", run.Seconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
        csv.Line("결과", Options.OutcomeText(run.Outcome), run.Summary);
        csv.Line();
        csv.Line(new object?[] { "Lot ID", $"{line.Magazine} ID", "상태", "처리할 Unit", "OK", "NG" }.Concat(steps[StepScope.Lot].Select(step => step.Title)).ToArray());
        foreach (var lot in run.Lots)
            csv.Line(new object?[] { lot.LotId, lot.MagazineId, Options.LotStateText(lot.State), lot.Handed, lot.Ok, lot.Ng }.Concat(steps[StepScope.Lot].Select(step => Time(lot, step))).ToArray());
        csv.Line();
        if (steps.Contains(StepScope.Strip))
        {
            csv.Line(new object?[] { "Lot ID", $"{line.Strip} ID", "처리할 Unit", "OK", "NG" }.Concat(steps[StepScope.Strip].Select(step => step.Title)).ToArray());
            foreach (var lot in run.Lots)
                foreach (var strip in lot.Strips)
                    csv.Line(new object?[] { lot.LotId, strip.StripId, strip.Handed, strip.Ok, strip.Ng }.Concat(steps[StepScope.Strip].Select(step => Time(strip, step))).ToArray());
            csv.Line();
        }
        if (steps.Contains(StepScope.Tray))
        {
            csv.Line("Lot ID", $"{line.Tray} ID", "구분", "수량", "장착", "마감");
            foreach (var lot in run.Lots)
                foreach (var tray in lot.Trays) csv.Line(lot.LotId, tray.TrayId, tray.IsNg ? "NG" : "OK", tray.Count, At(tray.Mounted), At(tray.Ended));
            csv.Line();
        }
        csv.Line("문제 시간", "Lot ID", "대상", "단계", "내용");
        foreach (var p in run.Problems) csv.Line(At(p.Time), p.LotId, p.Target, p.Step, p.Text);
        csv.Line();
        csv.Line("시간", "장비", "방향", "메시지", "단계", "Lot ID", "대상", "값", "회신", "문제");
        foreach (var e in run.Log) csv.Line(At(e.Time), e.Equipment, e.FromHost ? "송신" : "수신", e.Message, e.Step, e.LotId, e.Target, e.Data, e.Reply, e.Problem);
        csv.Save(_dialogs, $"{run.Id} {run.Job}.csv");

        static string Time(StepRecord record, StepSetting step) => record.Steps.TryGetValue(step.Id, out var time) ? At(time) : "";
    }

    bool CanExport() => !IsLive; // 실행 중인 기록은 아직 바뀌고 있다

    // ---------- 내부 ----------

    void Open(string? name)
    {
        _opened = name;
        Problems = "";
        Edit = name != null && _store.FindJob(name) is { } job ? new JobEditViewModel(job, _store) : null;
    }

    void OpenEditor(string? name)
    {
        Open(name);
        Mode = JobView.Edit;
    }

    // 목록을 다시 읽고 편집하는 Job을 고른다
    void Reload()
    {
        _reloading = true;
        if (!Jobs.SequenceEqual(_store.Jobs.Select(job => job.Name)))
        {
            Jobs.Clear();
            foreach (var job in _store.Jobs) Jobs.Add(job.Name);
        }
        SelectedJob = _opened;
        _reloading = false;
    }

    bool TrySave()
    {
        var job = Edit!.ToJob();
        if (!Store(() => _store.SaveJob(job, _opened))) return false;
        _opened = job.Name;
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

    // 시작하기 전에 고칠 것을 화면 위에 보인다. 없으면 true
    bool Check() => CheckLine() is { } line && Show(Edit!.ToJob().Problems(line));

    // 이 Job의 장비 구성 (저장된 것). 고르지 않았거나 고칠 것이 있으면 null
    LineProfile? CheckLine()
    {
        if (Edit == null) return null;
        if (_store.FindLine(Edit.Line) is { } line) return Show(line.Problems().Select(p => $"장비 구성 {line.Name}: {p}").ToList()) ? line : null;
        Show(new[] { "장비 구성을 고르세요" });
        return null;
    }

    bool Show(IReadOnlyList<string> found)
    {
        Problems = string.Join(Environment.NewLine, found);
        if (found.Count > 0) Mode = JobView.Edit;
        return found.Count == 0;
    }

    string UniqueName(string name)
    {
        var unique = name;
        for (int i = 2; _store.Jobs.Any(job => string.Equals(job.Name, unique, StringComparison.OrdinalIgnoreCase)); i++) unique = $"{name} ({i})";
        return unique;
    }
}
