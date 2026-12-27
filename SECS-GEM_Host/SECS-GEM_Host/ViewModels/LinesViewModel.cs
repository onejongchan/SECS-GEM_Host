using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// "장비 설정": 장비 구성의 목록과 편집. 구성 하나에 장비들의 연결, VID와 리포트와 이벤트, 흐름의 단계가 모두 들어 있고, Job은 구성을 이름으로 가리킨다.
/// SECS-GEM_Client도 같은 파일을 읽어 그 장비들이 된다.
/// </summary>
public sealed partial class LinesViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly LineSession _line;
    readonly IDialogs _dialogs;
    string? _opened; // 편집하는 구성이 저장된 이름
    bool _reloading;

    [ObservableProperty] string? selectedLine;
    [ObservableProperty] LineEditViewModel? edit;
    [ObservableProperty] Option<Func<LineProfile>> template;

    /// <summary>[보내기]의 결과(장비마다 회신 한 줄)나 [장비에서 읽기]의 결과(넣은 것).</summary>
    [ObservableProperty] string result = "";

    public LinesViewModel(ProjectStore store, LineSession line, IDialogs dialogs)
    {
        _store = store;
        _line = line;
        _dialogs = dialogs;
        template = Templates[0];
        store.LinesChanged += () => Ui.Post(Reload); // 목록을 고르는 도중에 저장하기도 한다: 끝난 뒤에 다시 읽는다
        line.Changed += SendCommand.NotifyCanExecuteChanged;
        Open(store.Lines.FirstOrDefault()?.Name);
        Reload();
    }

    public ObservableCollection<string> Lines { get; } = new();

    public IReadOnlyList<Option<Func<LineProfile>>> Templates { get; } = LineTemplates.All.Select(create => new Option<Func<LineProfile>>(create, create().Name)).ToArray();

    /// <summary>[연결]이 연결할 구성.</summary>
    public string LineName => Edit?.Name ?? "";

    // ---------- 목록과 저장 ----------

    partial void OnSelectedLineChanged(string? oldValue, string? newValue)
    {
        if (_reloading) return;
        if (newValue != null && ConfirmLeave()) Open(newValue);
        else Ui.Post(Reload); // 고르던 구성으로 되돌린다
    }

    partial void OnEditChanged(LineEditViewModel? oldValue, LineEditViewModel? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnEdited;
        if (newValue != null) newValue.PropertyChanged += OnEdited;
        OnPropertyChanged(nameof(LineName));
        ReadNamesCommand.NotifyCanExecuteChanged();
    }

    void OnEdited(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LineEditViewModel.Name)) OnPropertyChanged(nameof(LineName));
        if (e.PropertyName == nameof(LineEditViewModel.SelectedEquipment)) ReadNamesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>다른 구성이나 화면으로 가기 전에: 저장하지 않은 변경이 있으면 물어본다. 계속해도 되면 true.</summary>
    public bool ConfirmLeave() => Edit is not { IsDirty: true } || _dialogs.YesNoCancel($"장비 구성 '{Edit.Name}'의 변경 내용을 저장할까요?") switch
    {
        true => TrySave(),
        false => true,
        null => false,
    };

    /// <summary>[새로 만들기]: 고른 견본으로.</summary>
    [RelayCommand]
    void New()
    {
        if (!ConfirmLeave()) return;
        var line = Template.Value();
        line.Name = UniqueName(line.Name);
        if (Store(() => _store.SaveLine(line))) Open(line.Name);
    }

    [RelayCommand]
    void Duplicate()
    {
        if (Edit == null || !ConfirmLeave() || _store.FindLine(_opened!) is not { } stored) return;
        var line = ScenarioJson.Clone(stored);
        line.Name = UniqueName(line.Name + " 복사");
        if (Store(() => _store.SaveLine(line))) Open(line.Name);
    }

    [RelayCommand]
    void Delete()
    {
        if (_opened is not { } name) return;
        var jobs = _store.Jobs.Where(job => job.Line == name).Select(job => job.Name).ToList();
        if (!_dialogs.Confirm($"장비 구성 '{name}'을(를) 지울까요?"
                              + (jobs.Count > 0 ? $"\n\n이 구성을 쓰는 Job이 있습니다 (지우면 다른 구성을 골라야 시작할 수 있습니다):\n{string.Join("\n", jobs)}" : "")
                              + "\n\n파일은 lines\\deleted 폴더로 옮겨 둡니다. 결과는 남습니다.")) return;
        if (Store(() => _store.DeleteLine(name))) Open(_store.Lines.FirstOrDefault()?.Name);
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
    void CloseResult() => Result = "";

    // ---------- 연결 ----------

    /// <summary>[연결]: 저장하고 이 구성의 장비들에 연결한다.</summary>
    public async Task ConnectAsync()
    {
        if (Ready() is not { } line) return;
        Result = "";
        if (await _line.UseAsync(line) is { } error) _dialogs.Info(error);
    }

    bool IsConnected() => _line.Host != null;

    /// <summary>[보내기]: 저장하고, 연결되어 있는 장비에 S2F37, S2F33, S2F35를 다시 보낸다.</summary>
    [RelayCommand(CanExecute = nameof(IsConnected))]
    async Task Send()
    {
        if (Ready() is not { } line) return;
        try
        {
            var replies = await _line.ApplyAsync(line);
            Result = replies.Count > 0 ? string.Join("\n", replies) : "보낼 장비가 없습니다. 장비가 준비되고, 리포트와 이벤트 설정을 보내게 되어 있어야 합니다.";
        }
        catch (InvalidOperationException ex) { _dialogs.Info(ex.Message); }
    }

    bool HasEquipment() => Edit?.SelectedEquipment != null;

    /// <summary>[장비에서 읽기]: 고른 장비에 VID와 이벤트의 목록을 묻고, 창에서 고른 것을 표에 넣는다. 저장은 하지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(HasEquipment))]
    async Task ReadNames()
    {
        var equipment = Edit!.SelectedEquipment!;
        var table = equipment.ToSetting();
        // 묻기만 하는 연결: 리포트와 이벤트 설정을 보내지 않고, 표와 단계가 비어 있어도 된다
        var asked = new EquipmentSetting { Name = table.Name, Link = table.Link, NoOnlineRequest = table.NoOnlineRequest, NoReportSetup = true };
        if (equipment.LinkErrors().Concat(asked.Problems()).FirstOrDefault() is { } error)
        {
            _dialogs.Info(error);
            return;
        }
        string? connected = _line.Find(table.Link);
        if (connected == null && _line.Taken(table.Link) is { } taken)
        {
            _dialogs.Info(taken);
            return;
        }
        Result = "";
        await using var own = connected == null ? new LineHost(new LineProfile { Equipments = { asked } }, SecsSession.HostReply) : null;
        try
        {
            if (own != null) await own.ConnectAsync();
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException)
        {
            _dialogs.Info($"연결을 시작하지 못했습니다: {ex.Message}");
            return;
        }
        var names = new NameListViewModel(own ?? _line.Host!, connected ?? table.Name, table);
        var reading = names.ReadAsync();
        bool chosen = _dialogs.Choose(names);
        names.Stop();
        await reading;
        if (!chosen) return;
        Result = names.AddTo(table);
        equipment.Append(table);
    }

    // 저장된, 쓸 수 있는 구성. 고칠 것이 있으면 null
    LineProfile? Ready()
    {
        if (Edit == null || Edit.IsDirty && !TrySave()) return null;
        if (Edit.Problems.Count == 0) return _store.FindLine(_opened!);
        _dialogs.Info($"먼저 고칠 것이 있습니다:\n\n{string.Join("\n", Edit.Problems.Take(10))}" + (Edit.Problems.Count > 10 ? $"\n외 {Edit.Problems.Count - 10}개" : ""));
        return null;
    }

    // ---------- 내부 ----------

    void Open(string? name)
    {
        var old = Edit;
        _opened = name;
        Edit = name != null && _store.FindLine(name) is { } line ? new LineEditViewModel(line, _dialogs) { Tab = old?.Tab ?? 0 } : null;
        Result = "";
    }

    // 목록을 다시 읽고 편집하는 구성을 고른다
    void Reload()
    {
        _reloading = true;
        if (!Lines.SequenceEqual(_store.Lines.Select(line => line.Name)))
        {
            Lines.Clear();
            foreach (var line in _store.Lines) Lines.Add(line.Name);
        }
        SelectedLine = _opened;
        _reloading = false;
    }

    bool TrySave()
    {
        if (Edit!.Check() is { } error)
        {
            _dialogs.Info(error);
            return false;
        }
        var line = Edit.ToLine();
        if (!Store(() => _store.SaveLine(line, _opened))) return false;
        _opened = line.Name;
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

    string UniqueName(string name)
    {
        var unique = name;
        for (int i = 2; _store.Lines.Any(line => string.Equals(line.Name, unique, StringComparison.OrdinalIgnoreCase)); i++) unique = $"{name} ({i})";
        return unique;
    }
}
