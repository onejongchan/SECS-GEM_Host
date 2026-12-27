using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>"Job 편집": Job 하나의 사본을 고친다. 쓸 장비 구성, Lot마다 Magazine과 Strip, 그리고 모든 Strip의 처음 Map.</summary>
public sealed partial class JobEditViewModel : ObservableObject
{
    readonly ProjectStore _store;
    string _saved;
    string _line;

    [ObservableProperty] string name;
    [ObservableProperty] string recipe;
    [ObservableProperty] string map;

    /// <summary>고를 수 있는 장비 구성.</summary>
    [ObservableProperty] IReadOnlyList<string> lineNames = Array.Empty<string>();

    /// <summary>고른 장비 구성: 부르는 이름과, 무엇이 있어야 하는지를 여기서 읽는다.</summary>
    [ObservableProperty] LineProfile profile = new();

    /// <summary>Map의 크기와 Unit 수, 틀렸으면 그 이유.</summary>
    [ObservableProperty] string mapInfo = "";
    [ObservableProperty] bool isMapWrong;

    /// <summary>[새 Map]의 크기.</summary>
    [ObservableProperty] string rows = "6";
    [ObservableProperty] string columns = "12";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveLotCommand))]
    LotEditViewModel? selectedLot;

    [ObservableProperty] bool isDirty;

    public JobEditViewModel(Job job, ProjectStore store)
    {
        _store = store;
        (name, _line, recipe, map) = (job.Name, job.Line, job.Recipe, job.Map);
        foreach (var lot in job.Lots) Add(new LotEditViewModel(lot));
        SelectedLot = Lots.FirstOrDefault();
        ReadLines();
        ReadMap();
        _saved = ScenarioJson.Serialize(ToJob());
        IsDirty = false;
    }

    public ObservableCollection<LotEditViewModel> Lots { get; } = new();

    /// <summary>장비 구성의 이름. 콤보 상자가 목록을 바꾸는 동안 잠시 보내는 null은 무시한다.</summary>
    public string Line
    {
        get => _line;
        set
        {
            if (value == null || !SetProperty(ref _line, value)) return;
            Profile = _store.FindLine(value) ?? new();
            Changed();
        }
    }

    public Job ToJob() => new()
    {
        Name = Name.Trim(),
        Line = Line,
        Recipe = Recipe.Trim(),
        Map = string.Join("\n", Map.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
        Lots = Lots.Select(lot => new Lot { LotId = lot.LotId.Trim(), MagazineId = lot.MagazineId.Trim(), StripIds = lot.StripIds }).ToList(),
    };

    /// <summary>지금 내용이 저장되었다.</summary>
    public void Saved()
    {
        _saved = ScenarioJson.Serialize(ToJob());
        IsDirty = false;
    }

    /// <summary>장비 구성이 저장되거나 지워졌다: 목록과 고른 구성을 다시 읽는다.</summary>
    public void ReadLines()
    {
        LineNames = _store.Lines.Select(line => line.Name).ToArray();
        OnPropertyChanged(nameof(Line)); // 목록을 바꾸면 콤보 상자가 고른 것을 비운다
        Profile = _store.FindLine(Line) ?? new();
    }

    /// <summary>장비 구성의 이름이 바뀌었다. 저장된 Job은 이미 새 이름이다.</summary>
    public void LineRenamed(string old, string name)
    {
        var saved = ScenarioJson.Deserialize<Job>(_saved);
        if (saved.Line == old) saved.Line = name;
        _saved = ScenarioJson.Serialize(saved);
        if (Line == old) Line = name;
        Changed();
    }

    partial void OnNameChanged(string value) => Changed();

    partial void OnRecipeChanged(string value) => Changed();

    partial void OnMapChanged(string value)
    {
        ReadMap();
        Changed();
    }

    /// <summary>[추가]: 마지막 Lot 다음 번호로, Strip 수는 마지막 Lot과 같게.</summary>
    [RelayCommand]
    void AddLot()
    {
        var last = Lots.LastOrDefault();
        string lotId = NextId(last?.LotId ?? "LOT-000", Lots.Select(lot => lot.LotId));
        var added = new LotEditViewModel(new Lot
        {
            LotId = lotId,
            MagazineId = NextId(last?.MagazineId ?? "MAG-000", Lots.Select(lot => lot.MagazineId)),
            StripIds = Enumerable.Range(1, Math.Max(last?.StripCount ?? 5, 1)).Select(i => $"{lotId}-{i:00}").ToList(),
        });
        Add(added);
        SelectedLot = added;
        Changed();
    }

    bool CanRemoveLot() => SelectedLot != null;

    [RelayCommand(CanExecute = nameof(CanRemoveLot))]
    void RemoveLot()
    {
        int i = Lots.IndexOf(SelectedLot!);
        Lots.RemoveAt(i);
        SelectedLot = Lots.ElementAtOrDefault(Math.Min(i, Lots.Count - 1));
        Changed();
    }

    /// <summary>[새 Map]: 모두 양품인 Map으로 바꾼다.</summary>
    [RelayCommand]
    void NewMap()
    {
        if (int.TryParse(Rows, out int rows) && int.TryParse(Columns, out int columns) && rows is >= 1 and <= 200 && columns is >= 1 and <= 200)
            Map = string.Join("\n", Enumerable.Repeat(new string('1', columns), rows));
        else (MapInfo, IsMapWrong) = ("행과 열은 1~200입니다", true);
    }

    void Add(LotEditViewModel lot)
    {
        lot.PropertyChanged += (_, _) => Changed();
        Lots.Add(lot);
    }

    void Changed() => IsDirty = ScenarioJson.Serialize(ToJob()) != _saved;

    void ReadMap()
    {
        try
        {
            var read = StripMap.Parse(Map);
            (MapInfo, IsMapWrong) = ($"{read.RowCount}행 {read.ColumnCount}열, Unit {read.Units}개", false);
        }
        catch (FormatException ex) { (MapInfo, IsMapWrong) = (ex.Message, true); }
    }

    // 끝의 번호를 하나 올린다 (LOT-009 → LOT-010). 번호가 없으면 -2를 붙인다
    static string NextId(string id, IEnumerable<string> used)
    {
        var taken = used.ToHashSet();
        do
        {
            var number = Regex.Match(id, @"\d{1,9}$");
            id = number.Success ? id[..number.Index] + (int.Parse(number.Value) + 1).ToString("D" + number.Length) : id + "-2";
        }
        while (taken.Contains(id));
        return id;
    }
}

/// <summary>Lot 표의 한 줄. Strip ID는 한 줄에 하나씩 쓴 글로 고친다 (엑셀에서 붙여 넣을 수 있게).</summary>
public sealed partial class LotEditViewModel : ObservableObject
{
    [ObservableProperty] string lotId;
    [ObservableProperty] string magazineId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StripCount))]
    string strips;

    public LotEditViewModel(Lot lot)
    {
        lotId = lot.LotId;
        magazineId = lot.MagazineId;
        strips = string.Join("\n", lot.StripIds);
    }

    public List<string> StripIds => Strips.Split(new[] { '\n', '\t', ',' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    public int StripCount => StripIds.Count;
}
