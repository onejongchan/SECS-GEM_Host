using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>맵의 네모 하나. 칸은 0부터 세고 끝 칸도 들어간다.</summary>
public sealed record MapArea(int Top, int Left, int Bottom, int Right);

/// <summary>맵 창: 메시지에 실을 맵 XML(E142, G85)을 칸으로 보며 고치거나, 주고받은 맵을 본다.</summary>
public sealed partial class MapViewModel : ObservableObject
{
    const int MaxSize = 1000;

    readonly IDialogs _dialogs;
    readonly Stack<string> _undo = new(), _redo = new(); // 고치기 전의 맵 XML
    bool _isShowing, _isTyping;

    /// <summary>보고 있는 맵. 고쳐도 같은 맵이고 Version만 오른다.</summary>
    [ObservableProperty] SubstrateMap map;

    [ObservableProperty] int version;

    /// <summary>칸에 넣을 Bin.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveBinCommand))]
    BinRow? selectedBin;

    /// <summary>맵의 XML. 고쳐 쓰면 맵이 바로 따라 바뀐다.</summary>
    [ObservableProperty] string xml = "";

    /// <summary>방금 한 것을 받지 못한 까닭.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notice))]
    string error = "";

    /// <summary>적은 XML이 맵이 아니다: 고칠 때까지 [확인]을 막는다.</summary>
    [ObservableProperty] bool isBroken;

    /// <summary>여러 맵 가운데 보고 있는 것.</summary>
    [ObservableProperty] int index;

    public MapViewModel(IReadOnlyList<SubstrateMap> maps, bool canEdit, string title, IDialogs dialogs)
    {
        (Maps, map, CanEdit, Title, _dialogs) = (maps, maps[0], canEdit, title, dialogs);
        Show();
        selectedBin = Bins.FirstOrDefault(bin => bin.IsFail) ?? Bins.FirstOrDefault(); // 보통 불량 칸을 넣으려고 연다
    }

    /// <summary>메시지 SML에 맵이 들어 있을 만한가. 단추를 보일지 정하는 데 쓰므로 읽어 보지는 않는다.</summary>
    public static bool IsIn(string sml) => sml.Contains("BinCode", StringComparison.OrdinalIgnoreCase) || sml.Contains("<Device", StringComparison.OrdinalIgnoreCase);

    /// <summary>메시지 SML에 든 맵을 창으로 보인다.</summary>
    public static void Show(string sml, IDialogs dialogs)
    {
        try
        {
            var message = SecsMessage.Parse(sml);
            if (SubstrateMap.In(message.Item) is { Count: > 0 } maps) dialogs.Show(new MapViewModel(maps, false, $"{message.Name}의 맵", dialogs));
            else dialogs.Info("이 메시지에서 E142나 G85 맵을 찾지 못했습니다.");
        }
        catch (FormatException ex) { dialogs.Info($"메시지를 읽지 못했습니다: {ex.Message}"); }
    }

    /// <summary>한 메시지에 든 맵들. 보통 하나다.</summary>
    public IReadOnlyList<SubstrateMap> Maps { get; }

    public bool HasMany => Maps.Count > 1;

    public bool CanEdit { get; }

    public string Title { get; }

    /// <summary>Bin들과, 맨 끝에 빈 자리의 코드.</summary>
    public ObservableCollection<BinRow> Bins { get; } = new();

    public static IReadOnlyList<Option<MapFormat>> Formats { get; } = new Option<MapFormat>[] { new(MapFormat.E142, "SEMI E142"), new(MapFormat.G85, "SEMI G85") };

    /// <summary>코드의 모양.</summary>
    public static IReadOnlyList<Option<string>> BinTypes { get; } = new Option<string>[]
    {
        new("Integer2", "Integer2 (16진수 4글자, E142만)"), new("HexaDecimal", "HexaDecimal (16진수 2글자)"), new("Decimal", "Decimal (10진수 3글자)"), new("Ascii", "Ascii (1글자)"),
    };

    // Integer2는 E142에만 있다: 하나를 바꾸면 다른 하나도 맞는 것으로 바꾼다
    public MapFormat Format { get => Map.Format; set => Convert(value, value == MapFormat.G85 && BinType == "Integer2" ? "HexaDecimal" : BinType); }

    public string BinType { get => BinTypes.FirstOrDefault(type => type.Value.Equals(Map.BinType, StringComparison.OrdinalIgnoreCase))?.Value ?? Map.BinType; set => Convert(value == "Integer2" ? MapFormat.E142 : Format, value); }

    public string Type { get => Map.Type; set => Change(m => m.Type = value.Trim()); }

    public string Id { get => Map.Id; set => Change(m => m.Id = value.Trim()); }

    public string Rows { get => Map.RowCount.ToString(CultureInfo.InvariantCulture); set => Resize(value, Columns); }

    public string Columns { get => Map.ColumnCount.ToString(CultureInfo.InvariantCulture); set => Resize(Rows, value); }

    public string Origin => Map.Origin;

    public string Summary => Map.Summary;

    /// <summary>받지 못한 까닭이나, 맵 안에서 서로 맞지 않는 것. 맞지 않아도 보낼 수는 있다: 장비가 어떻게 하는지 볼 때 쓴다.</summary>
    public string Notice => Error.Length > 0 ? Error : string.Join(Environment.NewLine, Map.Problems());

    partial void OnIndexChanged(int value) => Map = Maps[value];

    partial void OnMapChanged(SubstrateMap value) => Show();

    partial void OnXmlChanged(string value)
    {
        if (_isShowing) return;
        SubstrateMap read;
        try { read = SubstrateMap.Parse(value); }
        catch (FormatException ex)
        {
            (Error, IsBroken) = (ex.Message, true);
            return;
        }
        if (!_isTyping) Remember();
        _isTyping = true; // 이어서 치는 동안은 한 번에 취소한다
        Map = read;
    }

    /// <summary>네모 안의 칸에 고른 Bin을 넣는다.</summary>
    [RelayCommand]
    void Paint(MapArea area)
    {
        if (SelectedBin is { } bin) Change(m => m.Fill(area.Top, area.Left, area.Bottom, area.Right, bin.Code));
    }

    [RelayCommand]
    void AddBin()
    {
        int count = Bins.Count;
        Change(m => m.SetBin(null, m.NextCode(), "Fail", ""));
        if (Bins.Count > count) SelectedBin = Bins.Last(bin => !bin.IsNull);
    }

    bool CanRemoveBin() => SelectedBin is { IsNull: false, Count: 0 };

    [RelayCommand(CanExecute = nameof(CanRemoveBin))]
    void RemoveBin() => Change(m => m.RemoveBin(SelectedBin!.Code));

    internal void SetBin(BinRow bin, string code, string quality, string description) => Change(m => m.SetBin(bin.Code, code, quality, description));

    [RelayCommand(CanExecute = nameof(CanUndo))]
    void Undo() => Step(_undo, _redo);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    void Redo() => Step(_redo, _undo);

    bool CanUndo() => _undo.Count > 0;

    bool CanRedo() => _redo.Count > 0;

    /// <summary>맵 파일을 연다. 고객사가 준 견본이나 실제 맵을 그대로 쓸 수 있다.</summary>
    [RelayCommand]
    void Open()
    {
        if (_dialogs.OpenFile("맵 XML (*.xml)|*.xml|모든 파일|*.*", "") is not { } file) return;
        try
        {
            var read = SubstrateMap.Parse(File.ReadAllText(file));
            Remember();
            Map = read;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) { Error = $"{Path.GetFileName(file)}: {ex.Message}"; }
    }

    [RelayCommand]
    void Save()
    {
        string name = string.Concat(Id.Split(Path.GetInvalidFileNameChars()));
        if (_dialogs.SaveFile($"{(name.Length > 0 ? name : "map")}.xml", "맵 XML (*.xml)|*.xml") is not { } file) return;
        try { File.WriteAllText(file, Map.ToString(), new UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error = $"저장하지 못했습니다: {ex.Message}"; }
    }

    void Resize(string rows, string columns)
    {
        static bool IsSize(string text, out int size) => int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out size) && size is >= 1 and <= MaxSize;
        if (IsSize(rows, out int r) && IsSize(columns, out int c)) Change(m => m.Resize(r, c, (Bins.FirstOrDefault(bin => bin.IsGood) ?? Bins[0]).Code));
        else Refuse($"행과 열은 1~{MaxSize}입니다");
    }

    void Convert(MapFormat format, string binType)
    {
        if ((format, binType) == (Format, BinType)) return;
        var made = Map.To(format, binType);
        Remember();
        Map = made;
    }

    void Change(Action<SubstrateMap> edit)
    {
        _isTyping = false;
        string before = Map.ToString();
        try { edit(Map); }
        catch (FormatException ex)
        {
            Refuse(ex.Message);
            return;
        }
        if (Map.ToString() != before) Remember(before);
        Show();
    }

    // 화면의 칸을 맵의 값으로 되돌리고 까닭을 보인다
    void Refuse(string reason)
    {
        Show();
        Error = reason;
    }

    void Remember(string? before = null)
    {
        _undo.Push(before ?? Map.ToString());
        _redo.Clear();
        _isTyping = false;
    }

    void Step(Stack<string> from, Stack<string> to)
    {
        to.Push(Map.ToString());
        _isTyping = false;
        Map = SubstrateMap.Parse(from.Pop());
    }

    void Show()
    {
        _isShowing = true;
        if (!_isTyping) Xml = Map.ToString(); // 치고 있는 글은 그대로 둔다: 바꾸면 커서가 처음으로 간다
        _isShowing = false;
        var bins = Map.Bins().Select(bin => (Bin: bin, IsNull: false)).ToList();
        if (Map.NullBin.Length > 0) bins.Add((new MapBin(Map.NullBin, "", "빈 자리", Map.RowCount * Map.ColumnCount - Map.Units), true));
        // 줄은 그대로 두고 내용만 바꾼다: 새로 만들면 표에서 고치던 칸이 커서를 잃는다
        while (Bins.Count > bins.Count) Bins.RemoveAt(Bins.Count - 1);
        while (Bins.Count < bins.Count) Bins.Add(new BinRow(this));
        for (int i = 0; i < bins.Count; i++) Bins[i].Show(bins[i].Bin, bins[i].IsNull, bins.Take(i).Count(other => other.Bin.IsGood == bins[i].Bin.IsGood && !other.IsNull));
        SelectedBin ??= Bins.FirstOrDefault();
        (Error, IsBroken) = ("", false);
        Version++;
        foreach (string name in new[] { nameof(Format), nameof(BinType), nameof(Type), nameof(Id), nameof(Rows), nameof(Columns), nameof(Origin), nameof(Summary), nameof(Notice) }) OnPropertyChanged(name);
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        RemoveBinCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>맵 창의 Bin 표 한 줄.</summary>
public sealed class BinRow : ObservableObject
{
    // 양품은 초록, 불량은 Bin마다 다른 색, 판정을 적지 않은 Bin은 푸른 회색
    static readonly IReadOnlyList<string> PassOrFail = new[] { "Pass", "Fail" };
    static readonly string[] Good = { "#BFE3BC", "#8CCB88", "#DCE8A6" }, Fail = { "#D13438", "#F59B23", "#8E5BB5", "#8A5A2B", "#DB6BAA", "#3C5A99" }, Unknown = { "#C9D3DF", "#9FB0C4", "#E1D9C8" };

    readonly MapViewModel _owner;
    MapBin _bin = new("", "", "", 0);

    public BinRow(MapViewModel owner) => _owner = owner;

    public string Code { get => _bin.Code; set => _owner.SetBin(this, value, Quality, Description); }

    /// <summary>Pass나 Fail.</summary>
    public string Quality
    {
        get => _bin.Quality;
        set
        {
            if (value != null) _owner.SetBin(this, Code, value, Description); // 목록이 바뀌는 동안에는 null이 온다
        }
    }

    public string Description { get => _bin.Description; set => _owner.SetBin(this, Code, Quality, value); }

    public int Count => _bin.Count;

    public bool IsGood => _bin.IsGood;

    public bool IsFail => !IsNull && !IsGood && Quality.Length > 0;

    /// <summary>Bin이 아니라 빈 자리의 코드다.</summary>
    public bool IsNull { get; private set; }

    public bool CanEdit => _owner.CanEdit && !IsNull;

    /// <summary>칸의 색. 예: #D13438</summary>
    public string Color { get; private set; } = "#FFFFFF";

    /// <summary>고를 수 있는 판정. 받은 맵에 다른 말로 적혀 있으면 그것도 있다.</summary>
    public IReadOnlyList<string> Qualities { get; private set; } = PassOrFail;

    /// <summary>예: 0002 Reject (Fail)</summary>
    public string Text => $"{Code} {Description}".Trim() + (Quality.Length > 0 ? $" ({Quality})" : "");

    internal void Show(MapBin bin, bool isNull, int order)
    {
        (_bin, IsNull) = (bin, isNull);
        var colors = IsGood ? Good : IsFail ? Fail : Unknown;
        if (Quality.Length > 0 && !Qualities.Contains(Quality)) Qualities = PassOrFail.Append(Quality).ToArray();
        Color = isNull ? "#FFFFFF" : colors[order % colors.Length];
        OnPropertyChanged(""); // 모두
    }
}
