using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// "메시지": 저장해 두고 다시 쓰는 메시지 설정 (S2F41 명령, S6F11 이벤트 등). 항목마다 이름·형식·값·단위를 두고,
/// 값에 {변수}를 쓰면 시나리오가 보낼 때 채운다. 시나리오 송신 단계는 설정을 이름으로 가리킨다.
/// </summary>
public sealed partial class MessagesViewModel : ObservableObject
{
    readonly ProjectStore _store;
    readonly SecsSession _session;
    readonly IDialogs _dialogs;
    bool _restoring;

    [ObservableProperty] string searchText = "";
    [ObservableProperty] MessagePreset? selected;
    [ObservableProperty] PresetEditorViewModel? editor;
    [ObservableProperty] MessageSpec? template;

    public MessagesViewModel(ProjectStore store, SecsSession session, IDialogs dialogs)
    {
        _store = store;
        _session = session;
        _dialogs = dialogs;
        var list = new ListCollectionView(Items);
        list.Filter = o => o is MessagePreset m && $"{m.Name} {m.Id} {m.Description}".Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
        List = list;
        Reload();
        store.MessagesChanged += Reload;
        store.ScenariosChanged += () => Editor?.Refresh();
    }

    public ObservableCollection<MessagePreset> Items { get; } = new();

    /// <summary>검색어로 거른 목록.</summary>
    public ICollectionView List { get; }

    /// <summary>새 메시지를 만들 표준 메시지 목록. 맵을 싣는 회신(S14F2)도 있다.</summary>
    public IReadOnlyList<MessageSpec> Catalog { get; } = MessageCatalog.All.Concat(MessageCatalog.Replies).OrderBy(spec => spec.Message.Stream).ThenBy(spec => spec.Message.Function).ToArray();

    public IReadOnlyList<SecsFormat> Formats => Options.Formats;

    partial void OnSearchTextChanged(string value) => List.Refresh();

    partial void OnSelectedChanged(MessagePreset? oldValue, MessagePreset? newValue)
    {
        if (_restoring) return;
        if (!ConfirmLeave())
        {
            Application.Current.Dispatcher.InvokeAsync(() => Restore(oldValue)); // 바인딩이 끝난 뒤 되돌린다
            return;
        }
        if (Selected != newValue) Application.Current.Dispatcher.InvokeAsync(() => Restore(newValue)); // 저장하면서 목록을 다시 읽었다
        Editor = newValue == null ? null : new PresetEditorViewModel(newValue.Clone(), newValue.Name, this);
    }

    /// <summary>이름으로 연다 (송신 단계 설정의 [열기]).</summary>
    public void Open(string name)
    {
        if (Items.FirstOrDefault(m => m.Name == name) is { } preset) Selected = preset;
    }

    /// <summary>메시지로 새 설정을 만든다 (저장 전).</summary>
    public void CreateFrom(SecsMessage message, string name)
    {
        if (!ConfirmLeave()) return;
        Restore(null);
        Editor = new PresetEditorViewModel(MessagePreset.From(UniqueName(name), message), null, this) { IsDirty = true };
    }

    [RelayCommand]
    void New()
    {
        if (Template is not { } spec)
        {
            _dialogs.Info("[새로 만들기] 옆 목록에서 표준 메시지를 고르세요.");
            return;
        }
        CreateFrom(spec.Message, $"{spec.Id} {spec.Name}");
    }

    [RelayCommand]
    void Save()
    {
        if (Editor is { IsDirty: true }) TrySave(); // 고친 것이 없는데 Ctrl+S로 버전만 오르지 않게
    }

    [RelayCommand]
    void SaveAs()
    {
        if (Editor is not { } e || e.Check() is { } error && Fail(error)) return;
        var copy = e.Preset.Clone();
        copy.Name = UniqueName(e.Preset.Name + " 복사");
        copy.Version = 0;
        if (!Store(() => _store.SaveMessage(copy))) return;
        e.IsDirty = false; // 고친 내용은 사본에 들어갔다
        Open(copy.Name);
    }

    [RelayCommand]
    void Delete()
    {
        if (Editor is not { } e) return;
        if (e.OriginalName is not { } name)
        {
            if (_dialogs.Confirm("아직 저장하지 않은 메시지입니다. 버릴까요?")) Editor = null;
            return;
        }
        var usages = Usages(name);
        if (!_dialogs.Confirm($"'{name}'을(를) 지울까요?"
                              + (usages.Count > 0 ? $"\n\n이 설정을 쓰는 단계가 있습니다 (지우면 검사에서 오류로 나옵니다):\n{string.Join("\n", usages)}" : "")
                              + "\n\n파일은 messages\\deleted 폴더로 옮겨 둡니다.")) return;
        Editor = null;
        Store(() => _store.DeleteMessage(name));
    }

    [RelayCommand]
    void Revert()
    {
        if (Editor is not { } e) return;
        Editor = e.OriginalName != null && _store.FindMessage(e.OriginalName) is { } stored ? new PresetEditorViewModel(stored.Clone(), stored.Name, this) : null;
    }

    /// <summary>지금 연결로 바로 보낸다 (변수는 이 설정을 쓰는 첫 시나리오의 처음 값).</summary>
    [RelayCommand]
    async Task SendNow()
    {
        if (Editor is not { } e || e.Check() is { } error && Fail(error)) return;
        if (e.Preset.Function % 2 == 0)
        {
            _dialogs.Info("회신(짝수 Function) 메시지는 받은 메시지에 대한 답이라 따로 보낼 수 없습니다. 시나리오의 송신 단계나 자동 회신으로 씁니다.");
            return;
        }
        SecsMessage message;
        try { message = e.Preset.Build(Lookup(e)); }
        catch (FormatException ex)
        {
            e.SendResult = ex.Message;
            return;
        }
        try
        {
            var reply = await _session.Connection.SendAsync(message);
            string code = ReplyCode.Describe(reply);
            e.SendResult = $"{DateTime.Now:HH:mm:ss} {message.Name} 보냄" + (reply == null ? "" : $", 회신 {reply.Name}{(code.Length > 0 ? $", {code}" : "")}\n{reply}");
        }
        catch (SecsException ex) when (ex.ErrorReport is { } report) { e.SendResult = $"장비가 {message.Name}을(를) 거절했습니다, {ReplyCode.DescribeError(report)}"; }
        catch (Exception ex) { e.SendResult = $"{message.Name} 송신 실패: {ex.Message}"; }
    }

    /// <summary>맵을 창에서 고친다. [확인]을 누르면 그 XML, 아니면 null.</summary>
    internal string? EditMap(SubstrateMap map, string title)
    {
        var edited = new MapViewModel(new[] { map }, true, title, _dialogs);
        return _dialogs.Edit(edited) ? edited.Map.ToString() : null;
    }

    /// <summary>다른 화면으로 가기 전에: 저장하지 않은 변경이 있으면 물어본다. 계속해도 되면 true.</summary>
    public bool ConfirmLeave()
    {
        if (Editor is not { IsDirty: true } e) return true;
        return _dialogs.YesNoCancel($"메시지 설정 '{e.Preset.Name}'의 변경 내용을 저장할까요?") switch
        {
            true => TrySave(),
            false => true,
            null => false,
        };
    }

    /// <summary>같은 SxFy에 자동 회신을 켠 다른 설정. 없으면 null.</summary>
    internal string? OtherAutoReply(PresetEditorViewModel e) => _store.Messages
        .FirstOrDefault(m => m.AutoReply && (m.Stream, m.Function) == (e.Preset.Stream, e.Preset.Function) && m.Name != e.OriginalName)?.Name;

    internal List<string> Usages(string name) => _store.Scenarios
        .SelectMany(s => s.Steps.Where(step => step.Kind == StepKind.Send && step.Message == name).Select(step => $"{s.Name} {step.Id}단계"))
        .ToList();

    /// <summary>미리보기·바로 보내기에 쓰는 변수값: 이 설정을 쓰는 첫 시나리오의 처음 값.</summary>
    internal Func<string, string?> Lookup(PresetEditorViewModel e)
    {
        var scenario = _store.Scenarios.FirstOrDefault(s => s.Steps.Any(step => step.Kind == StepKind.Send && step.Message == (e.OriginalName ?? e.Preset.Name)));
        var values = new Dictionary<string, string>();
        foreach (var v in scenario?.Variables ?? new()) values[v.Variable.Trim()] = v.Value;
        var names = e.ValueNames().ToLookup(ScenarioText.IsPath);
        e.LookupSource = string.Join(" ", new[]
        {
            names[true].Any() && e.IsReply ? $"{string.Join(", ", names[true].Distinct().Select(path => $"{{{path}}}"))}은(는) 받은 메시지의 항목입니다. 보낼 때 채우고, 여기에는 표준 예제의 값이 보입니다." : "",
            !names[false].Any() ? "" : scenario != null ? $"변수는 '{scenario.Name}'의 처음 값입니다." : "이 설정을 쓰는 시나리오가 없어 변수를 채우지 못합니다.",
        }.Where(text => text.Length > 0));
        var asked = AskedItems(e.Preset, scenario?.Role ?? _store.Settings.Role);
        return name => values.TryGetValue(name, out var value) ? value : asked(name);
    }

    /// <summary>회신의 값에 쓴 {3.1}을 미리 볼 때 쓸, 상대가 보내는 표준 메시지의 항목.</summary>
    internal static Func<string, string?> AskedItems(MessagePreset reply, ScenarioRole role)
    {
        var asked = reply.Function > 0 && reply.Function % 2 == 0 ? MessageCatalog.Sample(reply.Stream, (byte)(reply.Function - 1), fromEquipment: role == ScenarioRole.Host) : null;
        return path => ScenarioText.Find(asked?.Item, path) is { } item ? ScenarioText.ValueText(item) : null;
    }

    bool TrySave()
    {
        if (Editor is not { } e) return false;
        if (e.Check() is { } error) return !Fail(error);
        var oldName = e.OriginalName;
        if (!Store(() => _store.SaveMessage(e.Preset, oldName))) return false;
        e.Saved();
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

    bool Fail(string error)
    {
        _dialogs.Info(error);
        return true;
    }

    void Reload()
    {
        var keep = Editor?.Preset.Name;
        var fallback = Editor?.OriginalName;
        _restoring = true; // 목록을 비우는 동안 선택이 풀려도 편집기는 그대로
        try
        {
            Items.Clear();
            foreach (var preset in _store.Messages) Items.Add(preset);
            Selected = Items.FirstOrDefault(m => m.Name == keep) ?? Items.FirstOrDefault(m => m.Name == fallback);
        }
        finally { _restoring = false; }
    }

    // 편집기는 그대로 두고 목록 선택만 바꾼다
    void Restore(MessagePreset? preset)
    {
        _restoring = true;
        Selected = preset;
        _restoring = false;
    }

    string UniqueName(string name)
    {
        var unique = name.Trim();
        for (int i = 2; _store.Messages.Any(m => string.Equals(m.Name, unique, StringComparison.OrdinalIgnoreCase)); i++) unique = $"{name.Trim()} ({i})";
        return unique;
    }
}

/// <summary>메시지 설정 하나의 편집 사본. 항목 트리는 한 줄씩 펼쳐 보인다 (들여쓰기 = 깊이).</summary>
public sealed partial class PresetEditorViewModel : ObservableObject
{
    readonly MessagesViewModel _owner;

    [ObservableProperty] bool isDirty;
    [ObservableProperty] string name;
    [ObservableProperty] string description;
    [ObservableProperty] string stream;
    [ObservableProperty] string function;
    [ObservableProperty] bool wait;
    [ObservableProperty] bool autoReply;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditMapCommand))]
    ItemRowViewModel? selectedRow;

    [ObservableProperty] string template = "";
    [ObservableProperty] string preview = "";
    [ObservableProperty] string lookupSource = "";
    [ObservableProperty] string usages = "";
    [ObservableProperty] string sendResult = "";
    [ObservableProperty] string smlText = "";

    public PresetEditorViewModel(MessagePreset preset, string? originalName, MessagesViewModel owner)
    {
        Preset = preset;
        OriginalName = originalName;
        _owner = owner;
        name = preset.Name;
        description = preset.Description;
        stream = preset.Stream.ToString();
        function = preset.Function.ToString();
        wait = preset.Wait;
        autoReply = preset.AutoReply;
        Rebuild(null);
    }

    /// <summary>편집 중인 사본.</summary>
    public MessagePreset Preset { get; }

    /// <summary>저장된 이름 (새로 만들어 아직 저장 안 했으면 null).</summary>
    public string? OriginalName { get; private set; }

    public string VersionText => OriginalName == null ? "저장 전" : $"v{Preset.Version}";

    public ObservableCollection<ItemRowViewModel> Rows { get; } = new();

    public bool HasBody => Preset.Body != null;

    /// <summary>회신 메시지인지 (0이 아닌 짝수 Function).</summary>
    public bool IsReply => Preset.Function > 0 && Preset.Function % 2 == 0;

    partial void OnNameChanged(string value) => Edit(() => Preset.Name = value.Trim());

    partial void OnDescriptionChanged(string value) => Edit(() => Preset.Description = value);

    partial void OnStreamChanged(string value) => Edit(() => { if (byte.TryParse(value, out var s) && s <= 127) Preset.Stream = s; });

    partial void OnFunctionChanged(string value)
    {
        Edit(() => { if (byte.TryParse(value, out var f)) Preset.Function = f; });
        OnPropertyChanged(nameof(IsReply));
        if (!IsReply) AutoReply = false;
    }

    partial void OnWaitChanged(bool value) => Edit(() => Preset.Wait = value);

    partial void OnAutoReplyChanged(bool value) => Edit(() => Preset.AutoReply = value);

    /// <summary>저장하기 전에 검사한다. 틀리면 오류 글자.</summary>
    public string? Check()
    {
        if (Preset.Name.Length == 0) return "이름을 넣으세요.";
        if (!byte.TryParse(Stream, out var s) || s > 127) return "Stream은 0~127입니다.";
        if (!byte.TryParse(Function, out _)) return "Function은 0~255입니다.";
        if (AutoReply && _owner.OtherAutoReply(this) is { } other) return $"{Preset.Id} 자동 회신은 '{other}'에 켜져 있습니다. 한 메시지에 하나만 켤 수 있으니 그쪽을 먼저 끄세요.";
        if (AutoReply && ValueNames().FirstOrDefault(name => !ScenarioText.IsPath(name)) is { } variable) return $"자동 회신에는 변수를 쓸 수 없습니다: {{{variable}}}. 받은 메시지의 항목은 {{1.2}}처럼 씁니다.";
        return Rows.FirstOrDefault(r => r.Error.Length > 0) is { } bad ? $"항목 {bad.Path} '{bad.Name}': {bad.Error}" : null;
    }

    public void Saved()
    {
        OriginalName = Preset.Name;
        IsDirty = false;
        OnPropertyChanged(nameof(VersionText));
        Refresh();
    }

    [RelayCommand]
    void AddBody()
    {
        Preset.Body = new PresetItem { Format = SecsFormat.L };
        Rebuild(null);
        IsDirty = true;
    }

    [RelayCommand]
    void AddAfter(ItemRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row?.Parent == null)
        {
            AddInside(row);
            return;
        }
        var item = new PresetItem { Format = row.Item.Format == SecsFormat.L ? SecsFormat.U4 : row.Item.Format };
        row.Parent.Items.Insert(row.Parent.Items.IndexOf(row.Item) + 1, item);
        Rebuild(item);
        IsDirty = true;
    }

    [RelayCommand]
    void AddInside(ItemRowViewModel? row)
    {
        row ??= SelectedRow ?? Rows.FirstOrDefault();
        if (row is not { IsList: true }) return;
        var item = new PresetItem { Format = SecsFormat.A };
        row.Item.Items.Add(item);
        Rebuild(item);
        IsDirty = true;
    }

    [RelayCommand]
    void Remove(ItemRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row == null) return;
        if (row.Parent == null) Preset.Body = null;
        else row.Parent.Items.Remove(row.Item);
        Rebuild(null);
        IsDirty = true;
    }

    bool CanEditMap(ItemRowViewModel? row) => (row ?? SelectedRow) is { Format: SecsFormat.A };

    /// <summary>고른 A 항목의 맵 XML(E142, G85)을 창에서 고친다. 맵이 없으면 새 맵을 만들어 넣는다.</summary>
    [RelayCommand(CanExecute = nameof(CanEditMap))]
    void EditMap(ItemRowViewModel? row)
    {
        row ??= SelectedRow!;
        var map = SubstrateMap.Find(row.Value) ?? SubstrateMap.Create(MapFormat.E142, "Integer2", "Strip", IsReply ? "{3.1}" : "", 5, 20);
        if (_owner.EditMap(map, $"맵 편집, {Preset.Name}") is { } xml) row.Value = xml;
    }

    /// <summary>SML(값만, {변수} 없이)로 본문을 바꾼다. S14F2 같은 이름이 있으면 메시지도 그것으로 바꾼다. 항목 이름은 새로 붙인다.</summary>
    [RelayCommand]
    void ImportSml()
    {
        try
        {
            var (body, named) = SmlInput.Read(SmlText);
            Preset.Body = body == null ? null : PresetItem.From(body);
            if (named != null) (Stream, Function, Wait) = (named.Stream.ToString(), named.Function.ToString(), named.ReplyExpected);
            SendResult = "";
        }
        catch (FormatException ex)
        {
            SendResult = $"SML 오류: {ex.Message}";
            return;
        }
        Rebuild(null);
        IsDirty = true;
    }

    /// <summary>항목 값이 바뀌었다. 형식이 L로(또는 L에서) 바뀌면 트리를 다시 펼친다.</summary>
    internal void RowChanged(ItemRowViewModel row, bool structure)
    {
        IsDirty = true;
        EditMapCommand.NotifyCanExecuteChanged(); // 형식이 바뀌었을 수 있다
        if (structure) Rebuild(row.Item);
        else Refresh();
    }

    /// <summary>미리보기, 사용처, 항목 오류를 다시 계산한다.</summary>
    public void Refresh()
    {
        foreach (var row in Rows) row.Validate();
        Template = Preset.Id + (Preset.Body == null ? "" : Environment.NewLine + Render(Preset.Body, 0));
        try { Preview = Preset.Build(_owner.Lookup(this)).ToString(); }
        catch (FormatException ex) { Preview = $"아직 채울 수 없음: {ex.Message}"; }
        var used = _owner.Usages(OriginalName ?? Preset.Name);
        Usages = used.Count == 0 ? "없음" : string.Join(Environment.NewLine, used);
    }

    /// <summary>값에 쓴 {이름}들.</summary>
    internal IEnumerable<string> ValueNames() => Rows.SelectMany(row => ScenarioText.Names(row.Item.Value));

    void Edit(Action change)
    {
        change();
        IsDirty = true;
        OnPropertyChanged(nameof(Preset));
        Refresh();
    }

    void Rebuild(PresetItem? select)
    {
        Rows.Clear();
        if (Preset.Body != null) Add(Preset.Body, null, 0, "0");
        OnPropertyChanged(nameof(HasBody));
        SelectedRow = Rows.FirstOrDefault(r => r.Item == select);
        Refresh();
    }

    void Add(PresetItem item, PresetItem? parent, int depth, string path)
    {
        Rows.Add(new ItemRowViewModel(item, parent, depth, path, this));
        for (int i = 0; i < item.Items.Count; i++) Add(item.Items[i], item, depth + 1, path == "0" ? $"{i + 1}" : $"{path}.{i + 1}");
    }

    // 항목 이름을 주석으로 단 SML 모양 (값의 {변수}는 그대로)
    static string Render(PresetItem item, int depth)
    {
        var text = new StringBuilder();
        string pad = new(' ', depth * 2);
        string comment = (item.Name.Length > 0 ? item.Name : "") + (item.Unit.Length > 0 ? $" [{item.Unit}]" : "");
        if (item.Format == SecsFormat.L)
        {
            text.Append(pad).Append("<L").Append(comment.Length > 0 ? $"    * {comment}" : "");
            foreach (var child in item.Items) text.AppendLine().Append(Render(child, depth + 1));
            text.AppendLine().Append(pad).Append('>');
        }
        else
        {
            string value = item.Format is SecsFormat.A or SecsFormat.J or SecsFormat.C2 ? $"\"{item.Value}\"" : item.Value;
            text.Append(pad).Append($"<{(item.Format == SecsFormat.Boolean ? "BOOLEAN" : item.Format.ToString())} {value}>").Append(comment.Length > 0 ? $"    * {comment}" : "");
        }
        return text.ToString();
    }
}

/// <summary>항목 트리의 한 줄.</summary>
public sealed partial class ItemRowViewModel : ObservableObject
{
    readonly PresetEditorViewModel _owner;
    string? _mapText;

    [ObservableProperty] string name;
    [ObservableProperty] SecsFormat format;
    [ObservableProperty] string value;
    [ObservableProperty] string unit;
    [ObservableProperty] string error = "";

    public ItemRowViewModel(PresetItem item, PresetItem? parent, int depth, string path, PresetEditorViewModel owner)
    {
        Item = item;
        Parent = parent;
        Path = path;
        Depth = depth;
        _owner = owner;
        name = item.Name;
        format = item.Format;
        value = item.Value;
        unit = item.Unit;
    }

    public PresetItem Item { get; }

    public PresetItem? Parent { get; }

    /// <summary>시나리오에서 {경로}로 읽는 위치 (본문 전체는 0).</summary>
    public string Path { get; }

    public int Depth { get; }

    public bool IsList => Format == SecsFormat.L;

    /// <summary>L의 값 칸에 쓰는 하위 항목 수.</summary>
    public string ListCount => $"항목 {Item.Items.Count}개";

    /// <summary>값이 맵 XML이면 줄인 글, 아니면 빈 글자. 예: E142 맵 5행 x 20열, 양품 97/100</summary>
    public string MapText => _mapText ??= Format == SecsFormat.A ? SubstrateMap.Find(Value)?.Summary ?? "" : "";

    /// <summary>값을 글로 적는 칸인가: L은 항목 수를, 맵은 줄인 글을 보인다.</summary>
    public bool IsText => !IsList && MapText.Length == 0;

    /// <summary>값 칸의 글. 맵일 때는 칸이 숨으므로 비우고, 숨은 칸이 맵을 지우지 못하게 한다: 숨은 칸도 긴 글을 넣으면 화면이 멈춘다.</summary>
    public string Typed
    {
        get => IsText ? Value : "";
        set { if (IsText) Value = value; }
    }

    /// <summary>설정 방식: 고정값, 또는 실행할 때 채우는 변수. L은 비운다.</summary>
    public string Mode => IsList ? "" : ScenarioText.Names(Value).Any() ? "변수" : "고정값";

    partial void OnNameChanged(string value)
    {
        Item.Name = value;
        _owner.RowChanged(this, structure: false);
    }

    partial void OnFormatChanged(SecsFormat oldValue, SecsFormat newValue)
    {
        Item.Format = newValue;
        bool structure = oldValue == SecsFormat.L || newValue == SecsFormat.L;
        if (newValue == SecsFormat.L) Item.Value = "";
        else if (oldValue == SecsFormat.L) Item.Items.Clear();
        FindMap();
        _owner.RowChanged(this, structure);
    }

    partial void OnValueChanged(string value)
    {
        Item.Value = value;
        OnPropertyChanged(nameof(Mode));
        FindMap();
        _owner.RowChanged(this, structure: false);
    }

    void FindMap()
    {
        _mapText = null;
        OnPropertyChanged(nameof(MapText));
        OnPropertyChanged(nameof(IsText));
        OnPropertyChanged(nameof(Typed));
    }

    partial void OnUnitChanged(string value)
    {
        Item.Unit = value;
        _owner.RowChanged(this, structure: false);
    }

    /// <summary>고정값이 형식에 맞는지 (변수가 든 값은 실행할 때 검사한다).</summary>
    internal void Validate()
    {
        if (IsList || ScenarioText.Names(Value).Any())
        {
            Error = "";
            return;
        }
        try
        {
            new MessagePreset { Stream = 1, Function = 1, Body = new PresetItem { Format = Format, Value = Value } }.Build(_ => null);
            Error = "";
        }
        catch (FormatException ex) { Error = ex.Message.Replace("항목 (0, " + Format + "): ", ""); }
    }
}
