using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>"SV, EC 여러 개 확인" 창의 한 줄: 적은 ID 하나와 그 값, 판정.</summary>
public sealed partial class ValueLine : ObservableObject
{
    string? _last; // 마지막으로 받은 값

    [ObservableProperty] string? name;
    [ObservableProperty] string? value;
    [ObservableProperty] string? units;
    [ObservableProperty] string? format;

    /// <summary>방금 읽은 값이 그 전에 받은 값과 다른가.</summary>
    [ObservableProperty] bool isChanged;

    /// <summary>바뀌기 전의 값과, 바뀐 것을 안 시각.</summary>
    [ObservableProperty] string? previous;
    [ObservableProperty] DateTime? changedAt;

    /// <summary>이래야 하는 값: 5, ON, >=10, !=0, 10~20. 비우면 견주지 않는다.</summary>
    [ObservableProperty] string expected;

    [ObservableProperty] bool? passed;
    [ObservableProperty] string note = "";

    public ValueLine(IdRow row)
    {
        Row = row;
        expected = row.Expected ?? "";
        Show();
    }

    public IdRow Row { get; }

    public string Kind => IdList.KindText(Row.Kind);

    public (ulong, string) Order => IdLine.OrderOf(Row.Id);

    /// <summary>이름, 단위와 한계를 받아 적는다. 비어 있는 것은 그대로 둔다.</summary>
    public void Describe(IdRow told)
    {
        static string? Or(string? told, string? own) => string.IsNullOrEmpty(told) ? own : told;
        (Row.Name, Row.Units, Row.Min, Row.Max) = (Or(told.Name, Row.Name), Or(told.Units, Row.Units), Or(told.Min, Row.Min), Or(told.Max, Row.Max));
        Expected = Or(told.Expected, Expected)!;
        Show();
    }

    /// <summary>Row에 읽은 것을 화면에 보인다.</summary>
    public void Show()
    {
        (Name, Value, Units, Format) = (Row.Name, Row.Value, Row.Units, Row.Format);
        IsChanged = Value != null && _last != null && Value != _last;
        if (IsChanged) (Previous, ChangedAt) = (_last, DateTime.Now);
        _last = Value ?? _last;
        Judge();
    }

    /// <summary>다른 장비로 바꿨다: 읽은 값을 지운다.</summary>
    public void Clear()
    {
        (_last, Previous, ChangedAt) = (null, null, null);
        (Row.Value, Row.Format, Row.Exists, Row.Problem) = (null, null, null, null);
        Show();
    }

    partial void OnExpectedChanged(string value)
    {
        Row.Expected = value;
        Judge();
    }

    void Judge() => (_, Passed, Note) = IdList.CheckValue(Row);
}

/// <summary>표에 보이는 줄들.</summary>
public sealed class ValueLines : ObservableCollection<ValueLine>
{
    /// <summary>통째로 바꾸고 한 번만 알린다: 줄마다 알리면 표가 5,000줄에 1초 넘게 멈춘다.</summary>
    public void Replace(IEnumerable<ValueLine> lines)
    {
        Items.Clear();
        foreach (var line in lines) Items.Add(line);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// "SV, EC 여러 개 확인" 창: SVID와 ECID를 여러 개 적어 두고 값을 한 번에, 또는 몇 초마다 읽어서 기대값과 견준다.
/// 적은 것은 프로젝트에 저장되어 다음에 열 때 그대로 있다. 장비의 설정은 바꾸지 않는다.
/// </summary>
public sealed partial class ValuesViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly IDialogs _dialogs;
    readonly Dictionary<(IdKind, string), ValueLine> _all = new(); // 적었던 것 모두: 지웠다가 다시 적어도 기대값이 남아 있다
    readonly HashSet<IdKind> _asked = new(); // 이 연결에서 이름을 물은 종류
    Dictionary<(IdKind, string), IdRow> _known = new(); // 장비가 알려 준 이름, 단위, 한계
    List<ValueLine> _lines = new(); // 적은 ID 모두. 표에는 그 가운데 고른 것만 보일 수 있다
    IdList _list = new();
    string _target;
    DateTime? _readAt;
    bool _isOpen, _isEdited, _isCounting;
    CancellationTokenSource? _stop, _repeat;

    /// <summary>적은 ID들. 한 줄에 하나씩이나 쉼표로, 10-20 같은 범위도 된다.</summary>
    [ObservableProperty] string svids;
    [ObservableProperty] string ecids;

    /// <summary>계속 읽을 때의 간격(초).</summary>
    [ObservableProperty] int seconds;

    [ObservableProperty] SecsFormat? idFormat;

    [ObservableProperty] ValueLine? selected;

    /// <summary>표에 보일 종류: 전체, SV만, EC만. [읽기]는 보이지 않는 것도 모두 읽는다.</summary>
    [ObservableProperty] IdFilter filter;

    /// <summary>그 가운데 보일 줄: 고칠 것이 있는 줄만, 값을 받은 줄만, 한 번이라도 바뀐 줄만, ID나 이름이나 판정에 이 글이 있는 줄만.</summary>
    [ObservableProperty] bool onlyProblems;
    [ObservableProperty] bool onlyThere;
    [ObservableProperty] bool onlyChanged;
    [ObservableProperty] string searchText = "";

    /// <summary>받지 못한 것과 그 까닭.</summary>
    [ObservableProperty] string problems = "";

    [ObservableProperty] string summary = "";

    /// <summary>마지막으로 읽은 시각. 오래 걸리면 "읽는 중 1,200 / 5,000".</summary>
    [ObservableProperty] string status = "";

    /// <summary>[계속 읽기]</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    bool isRepeating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand), nameof(StopCommand))]
    bool isReading;

    public ValuesViewModel(SendTarget target, ProjectStore store, IDialogs dialogs)
    {
        Target = target;
        _store = store;
        _dialogs = dialogs;
        _target = target.Name;
        var saved = store.Settings.Values;
        (svids, ecids, seconds, idFormat) = (saved.Svids, saved.Ecids, saved.Seconds, store.Settings.IdFormat);
        foreach (var row in saved.Rows) Find(row.Kind, row.Id).Describe(row);
        FindLines();
        _isEdited = false;
        target.PropertyChanged += OnTargetChanged;
    }

    public SendTarget Target { get; }

    public ValueLines Lines { get; } = new();

    public IReadOnlyList<Option<SecsFormat?>> IdFormats { get; } = Options.IdFormats.Select(format => new Option<SecsFormat?>(format, $"{format}")).Prepend(new(null, "장비를 따름")).ToArray();

    // 화면에 보이는 순서
    IEnumerable<ValueLine> Shown => CollectionViewSource.GetDefaultView(Lines).Cast<ValueLine>();

    /// <summary>창을 열거나, 열려 있으면 앞으로 가져온다. target은 새로 열 때의 "보낼 곳".</summary>
    public void Open(string target)
    {
        if (!_isOpen) Target.Name = target;
        _isOpen = true;
        _dialogs.Show(this);
    }

    /// <summary>창을 닫았다.</summary>
    public void Leave()
    {
        _isOpen = false;
        Stop();
        Save();
    }

    /// <summary>SV와 EC 줄을 적어 넣는다. 이미 적힌 ID는 이름과 기대값만 채운다.</summary>
    public void Add(IEnumerable<IdRow> rows)
    {
        foreach (var kind in rows.Where(row => row.Kind is IdKind.SV or IdKind.EC).GroupBy(row => row.Kind))
        {
            var text = kind.Key == IdKind.SV ? Svids : Ecids;
            var there = IdList.ParseIds(text).Select(id => Find(kind.Key, id)).ToHashSet();
            var more = new List<string>();
            foreach (var row in kind)
            {
                var line = Find(row.Kind, row.Id);
                line.Describe(row);
                if (there.Add(line)) more.Add(row.Id);
            }
            text = string.Join(Environment.NewLine, more.Prepend(text.TrimEnd()).Where(part => part.Length > 0));
            if (kind.Key == IdKind.SV) Svids = text; else Ecids = text;
        }
        int others = rows.Count(row => row.Kind is not (IdKind.SV or IdKind.EC));
        Problems = others > 0 ? $"값을 물을 수 있는 SV와 EC만 넣었습니다 (다른 {others}줄은 뺌)" : "";
        ShowSummary();
    }

    /// <summary>SVID와 ECID 칸에 붙여 넣은 표. 엑셀에서 이름이나 기대값까지 함께 복사했을 때다.</summary>
    [RelayCommand]
    void PasteSvids(string table) => Paste(table, IdKind.SV);

    [RelayCommand]
    void PasteEcids(string table) => Paste(table, IdKind.EC);

    void Paste(string table, IdKind kind)
    {
        try
        {
            var rows = IdList.Parse(table, kind);
            foreach (var row in rows.Where(row => row.Kind == IdKind.EC)) row.Expected ??= row.Value; // 표에 적힌 EC의 값은 그래야 하는 값이고, SV의 값은 그때의 값이다
            Add(rows);
        }
        catch (FormatException ex) { Problems = $"붙여 넣은 표를 읽지 못했습니다: {ex.Message}"; }
    }

    /// <summary>기대값 칸에 여러 줄을 붙여 넣으면 고른 줄부터 아래로 하나씩 들어간다.</summary>
    [RelayCommand]
    void PasteExpected(string text)
    {
        foreach (var (line, value) in Shown.SkipWhile(line => line != Selected).Zip(text.TrimEnd('\r', '\n').Split('\n')).ToList()) line.Expected = value.Split('\t')[0].Trim();
    }

    /// <summary>표에서 고른 줄을 지운다.</summary>
    [RelayCommand]
    void Remove(IList lines)
    {
        var gone = lines.Cast<ValueLine>().ToLookup(line => line.Row.Kind, line => line.Row.Id);
        if (gone.Contains(IdKind.SV)) Svids = IdList.Without(Svids, gone[IdKind.SV]);
        if (gone.Contains(IdKind.EC)) Ecids = IdList.Without(Ecids, gone[IdKind.EC]);
    }

    /// <summary>표에서 고른 줄의 기대값을 비운다.</summary>
    [RelayCommand]
    void ClearExpected(IList lines)
    {
        foreach (var line in lines.Cast<ValueLine>().ToList()) line.Expected = "";
    }

    bool CanRead() => !IsReading && _lines.Count > 0;

    /// <summary>[읽기]: 적은 ID의 값을 모두 한 번 읽는다.</summary>
    [RelayCommand(CanExecute = nameof(CanRead))]
    Task Read() => ReadAsync(_lines.ToList());

    bool CanStop() => IsReading || IsRepeating;

    [RelayCommand(CanExecute = nameof(CanStop))]
    void Stop()
    {
        IsRepeating = false;
        if (IsReading) _stop!.Cancel();
    }

    async partial void OnIsRepeatingChanged(bool value)
    {
        _repeat?.Cancel();
        if (!value) return;
        var repeat = _repeat = new CancellationTokenSource();
        for (bool first = true; !repeat.IsCancellationRequested; first = false)
        {
            // 없거나 거절당한 ID는 다시 묻지 않는다. [읽기]를 누르거나, 장비를 고치고 다시 연결하면 묻는다
            var lines = _lines.Where(line => first || _asked.Count == 0 || line.Row is { Problem: null, Exists: not false }).ToList();
            if (!IsReading && lines.Count > 0) await ReadAsync(lines);
            try { for (int waited = 0; waited < Math.Max(Seconds, 1); waited++) await Task.Delay(1000, repeat.Token); } // 간격을 고치면 바로 따른다
            catch (OperationCanceledException) { }
        }
    }

    async Task ReadAsync(IReadOnlyList<ValueLine> lines)
    {
        Save();
        using var stop = _stop = new CancellationTokenSource();
        IsReading = true;
        var (list, target) = (_list, _target); // 읽는 사이에 끊기면 _list는 새것이 된다
        list.Problems.Clear();
        list.IdFormat = IdFormat;
        foreach (var line in lines) (line.Row.Value, line.Row.Exists, line.Row.Problem) = (null, null, null); // 받지 못한 값을 전에 읽은 값으로 두지 않는다
        var (clock, told, waiting) = (Stopwatch.StartNew(), new List<IdRow>(), lines.ToDictionary(line => line.Row)); // waiting: 아직 보이지 않은 줄
        var progress = new Progress<IReadOnlyList<IdRow>>(rows => // 오래 걸리면 0.5초마다 그때까지 받은 것을 보인다: 느린 장비에서 5,000개면 몇 분이 걸린다
        {
            told.AddRange(rows);
            if (clock.ElapsedMilliseconds < 500 || target != _target) return;
            foreach (var row in told) if (waiting.Remove(row, out var line)) line.Show();
            told.Clear();
            Status = $"읽는 중 {lines.Count - waiting.Count:N0} / {lines.Count:N0}";
            ShowSummary();
            ShowLines(keep: Selected);
            clock.Restart();
        });
        try
        {
            var asking = AskAsync(list, lines, progress, stop.Token);
            if (await Task.WhenAny(asking, Task.Delay(500)) != asking) Status = "읽는 중"; // 금방 끝나면 깜박이지 않게
            await asking;
            bool isRead = lines.Any(line => line.Row.Value != null);
            if (isRead) _readAt = DateTime.Now;
            Status = isRead ? $"{_readAt:HH:mm:ss}에 읽음" : "";
        }
        catch (OperationCanceledException) { Status = "중지함"; }
        catch (Exception ex) when (ex is SecsException or InvalidOperationException)
        {
            Status = "";
            _asked.Clear();
            list.Problems.Add(ex is SecsException ? $"연결되어 있지 않거나 끊겼습니다 ({ex.Message})" : ex.Message);
        }
        IsReading = false;
        if (target != _target) Restart(); // 읽는 사이에 보낼 곳을 바꿨다: 받은 것은 다른 장비의 값이다
        else
        {
            foreach (var line in waiting.Values) line.Show();
            Problems = string.Join(Environment.NewLine, list.Problems);
            ShowSummary();
            ShowLines(keep: Selected);
        }
    }

    async Task AskAsync(IdList list, IReadOnlyList<ValueLine> lines, IProgress<IReadOnlyList<IdRow>> progress, CancellationToken stop)
    {
        var connection = Target.Connection;
        connection.StateChanged -= OnStateChanged;
        connection.StateChanged += OnStateChanged;
        // 이름은 연결마다 한 번만 묻는다: 회신하지 않는 장비에서 읽을 때마다 T3를 기다리지 않고, 목록이 큰 장비의 로그를 채우지 않게
        foreach (var kind in lines.Select(line => line.Row.Kind).Distinct().Where(_asked.Add))
        {
            await list.ReadAsync(connection, kind, stop);
            foreach (var row in list.Rows) _known.TryAdd(row.Key, row);
            foreach (var line in _all.Values) Describe(line);
            _isEdited = true;
        }
        foreach (var line in lines) if (_known.ContainsKey(line.Row.Key)) line.Row.Exists = true;
        await list.ReadValuesAsync(connection, lines.Select(line => line.Row), stop, progress);
    }

    // 끊겼다가 다시 연결되면 다른 장비일 수 있다: 이름을 다시 묻는다
    void OnStateChanged(object? sender, HsmsState state)
    {
        if (state != HsmsState.Selected) Ui.Post(Forget);
    }

    void Forget()
    {
        _asked.Clear();
        _known = new();
        _list = new();
    }

    void OnTargetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Target.Name is not { Length: > 0 } name || name == _target) return; // 장비들이 바뀌면 콤보 상자가 고른 것을 잠시 비운다
        _target = name;
        if (IsReading) _stop!.Cancel();
        Restart();
    }

    void Restart()
    {
        Forget();
        foreach (var line in _all.Values) line.Clear();
        (Problems, Status, _readAt) = ("", "", null);
        ShowSummary();
        ShowLines();
    }

    ValueLine Find(IdKind kind, string id)
    {
        var row = new IdRow { Kind = kind, Id = id };
        if (_all.TryGetValue(row.Key, out var line)) return line;
        _all[row.Key] = line = new ValueLine(row);
        Describe(line);
        line.PropertyChanged += OnLineChanged;
        return line;
    }

    void Describe(ValueLine line)
    {
        if (_known.TryGetValue(line.Row.Key, out var known)) line.Describe(known);
    }

    void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ValueLine.Expected)) return;
        _isEdited = true;
        if (_isCounting) return;
        _isCounting = true;
        Ui.Post(ShowSummary); // 5,000줄에 한꺼번에 붙여 넣어도 한 번만 센다
    }

    partial void OnSvidsChanged(string value) => FindLines();

    partial void OnEcidsChanged(string value) => FindLines();

    partial void OnFilterChanged(IdFilter value) => ShowLines();

    partial void OnOnlyProblemsChanged(bool value) => ShowLines();

    partial void OnOnlyThereChanged(bool value) => ShowLines();

    partial void OnOnlyChangedChanged(bool value) => ShowLines();

    partial void OnSearchTextChanged(string value) => ShowLines();

    partial void OnSecondsChanged(int value) => _isEdited = true;

    partial void OnIdFormatChanged(SecsFormat? value)
    {
        _isEdited = true;
        Save(); // 창을 열지 않고 목록 화면에서도 바꾼다
    }

    // 적은 글에서 줄을 찾는다. 새 ID를 적으면 고른 것만 보던 표도 모두 보인다: 적은 것이 표에 없으면 못 읽은 줄 안다
    void FindLines()
    {
        _isEdited = true;
        var before = _lines.ToHashSet();
        _lines = IdList.ParseIds(Svids).Select(id => Find(IdKind.SV, id)).Concat(IdList.ParseIds(Ecids).Select(id => Find(IdKind.EC, id))).Distinct().ToList();
        var added = _lines.Where(line => !before.Contains(line)).ToList();
        if (added.Count > 0) (OnlyProblems, OnlyThere, OnlyChanged, SearchText) = (false, false, false, "");
        if (!added.All(IsShownKind)) Filter = IdFilter.All;
        ReadCommand.NotifyCanExecuteChanged();
        ShowSummary();
        ShowLines();
    }

    bool IsShownKind(ValueLine line) => Filter == IdFilter.All || $"{Filter}" == $"{line.Row.Kind}";

    // 표를 맞춘다. 몇 줄만 바뀌면 그 줄만 넣고 뺀다: 고른 줄과 스크롤이 움직이지 않게. keep은 맞지 않아도 둘 줄이다: 기대값을 적는 사이에 줄이 사라지지 않게
    void ShowLines(ValueLine? keep = null)
    {
        var search = SearchText.Trim();
        bool IsWanted(ValueLine line) => IsShownKind(line) && (!OnlyProblems || line.Passed == false) && (!OnlyThere || line.Value != null) && (!OnlyChanged || line.ChangedAt != null)
                                         && (search.Length == 0 || $"{line.Row.Id} {line.Name} {line.Note}".Contains(search, StringComparison.OrdinalIgnoreCase));
        var wanted = _lines.Where(line => line == keep || IsWanted(line)).ToList();
        var (there, kept) = (Lines.ToHashSet(), wanted.ToHashSet());
        int changes = Lines.Count(line => !kept.Contains(line)) + wanted.Count(line => !there.Contains(line));
        if (changes > 100 || !Lines.Where(kept.Contains).SequenceEqual(wanted.Where(there.Contains)))
        {
            Lines.Replace(wanted);
            return;
        }
        if (changes == 0) return;
        for (int i = Lines.Count - 1; i >= 0; i--)
            if (!kept.Contains(Lines[i])) Lines.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
            if (i == Lines.Count || Lines[i] != wanted[i]) Lines.Insert(i, wanted[i]);
    }

    void ShowSummary()
    {
        _isCounting = false;
        var parts = new[] { ("SV", _lines.Count(line => line.Row.Kind == IdKind.SV)), ("EC", _lines.Count(line => line.Row.Kind == IdKind.EC)), ("일치", _lines.Count(line => line.Passed == true)), ("문제", _lines.Count(line => line.Passed == false)) };
        Summary = string.Join(", ", parts.Where(part => part.Item2 > 0).Select(part => $"{part.Item1} {part.Item2}"));
    }

    /// <summary>적은 것을 프로젝트에 저장한다. 창을 떠날 때와 읽을 때마다 부르고, 고친 것이 없으면 쓰지 않는다.</summary>
    public void Save()
    {
        if (!_isEdited) return;
        _isEdited = false;
        _store.Settings.IdFormat = IdFormat;
        _store.Settings.Values = new ValueList
        {
            Svids = Svids, Ecids = Ecids, Seconds = Seconds,
            Rows = _lines.Select(line => line.Row).Where(row => (row.Name + row.Expected).Length > 0)
                .Select(row => new IdRow { Kind = row.Kind, Id = row.Id, Name = row.Name, Units = row.Units, Min = row.Min, Max = row.Max, Expected = row.Expected }).ToList(),
        };
        try { _store.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Info($"적은 ID를 저장하지 못했습니다: {ex.Message}"); }
    }

    /// <summary>[CSV로 내보내기]: 보이는 순서대로. 엑셀에서 복사해 이 창에 붙여 넣으면 같은 ID와 기대값이 된다.</summary>
    [RelayCommand]
    void Export()
    {
        var csv = new CsvFile();
        csv.Line("보낼 곳", Target.Name, "읽은 시각", $"{_readAt:yyyy-MM-dd HH:mm:ss}");
        csv.Line();
        csv.Line("구분", "ID", "이름", "값", "단위", "형식", "이전 값", "바뀐 시각", "기대값", "판정");
        foreach (var line in Shown) csv.Line(line.Kind, line.Row.Id, line.Name, line.Value, line.Units, line.Format, line.Previous, $"{line.ChangedAt:HH:mm:ss}", line.Expected, line.Note);
        csv.Save(_dialogs, $"SV, EC 값 {DateTime.Now:yyyyMMdd HHmm}.csv");
    }
}
