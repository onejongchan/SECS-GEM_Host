using System.IO;
using System.Text.Json;
using log4net;
using SecsGem;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.Services;

/// <summary>
/// 프로젝트 폴더에 저장한다: messages\*.json (메시지 설정), scenarios\*.json (시나리오), runs\RUN-###.json (실행 이력), settings.json (연결 설정).
/// 설정·시나리오를 하나씩 파일로 두어, 같은 폴더를 쓰는 다른 Host 창이 저장해도 서로의 다른 설정을 덮어쓰지 않는다.
/// UI 스레드에서만 쓴다. 돌려주는 객체는 저장된 것이므로 고치려면 복사해서 고친 뒤 Save로 저장한다.
/// </summary>
public sealed class ProjectStore
{
    static readonly ILog Log = LogManager.GetLogger(typeof(ProjectStore));
    readonly Folder<MessagePreset> _messages;
    readonly Folder<Scenario> _scenarios;
    readonly List<RunRecord> _runs = new();

    public ProjectStore(string root)
    {
        Root = Path.GetFullPath(root);
        bool fresh = !Directory.Exists(Path.Combine(Root, "messages")) && !Directory.Exists(Path.Combine(Root, "scenarios"));
        _messages = new Folder<MessagePreset>(this, Path.Combine(Root, "messages"), m => m.Name);
        _scenarios = new Folder<Scenario>(this, Path.Combine(Root, "scenarios"), s => s.Name);
        RunsFolder = Path.Combine(Root, "runs");
        Directory.CreateDirectory(RunsFolder);
        foreach (var file in Directory.EnumerateFiles(RunsFolder, "RUN-*.json"))
            if (Read<RunRecord>(file) is { } run) _runs.Add(run);
        _runs.Sort((a, b) => b.Started.CompareTo(a.Started));
        Settings = File.Exists(SettingsFile) ? Read<AppSettings>(SettingsFile) ?? new AppSettings() : new AppSettings();
        if (fresh) SampleProject.AddTo(this);
    }

    public string Root { get; }

    public string RunsFolder { get; }

    /// <summary>읽지 못한 파일 (파일은 그대로 둔다).</summary>
    public List<string> Problems { get; } = new();

    public AppSettings Settings { get; }

    public event Action? MessagesChanged;

    public event Action? ScenariosChanged;

    public event Action? RunsChanged;

    /// <summary>메시지 설정 이름이 바뀌었다 (이전 이름, 새 이름). 저장된 시나리오는 이미 바꿨다 — 편집 중인 사본만 따라 바꾸면 된다.</summary>
    public event Action<string, string>? MessageRenamed;

    public IReadOnlyList<MessagePreset> Messages => _messages.Items;

    public IReadOnlyList<Scenario> Scenarios => _scenarios.Items;

    /// <summary>최근 실행이 앞.</summary>
    public IReadOnlyList<RunRecord> Runs => _runs;

    string SettingsFile => Path.Combine(Root, "settings.json");

    public MessagePreset? FindMessage(string name) => _messages.Find(name);

    public Scenario? FindScenario(string name) => _scenarios.Find(name);

    /// <summary>버전을 올려 저장한다. 이름을 바꾸면 그 설정을 쓰던 시나리오 단계도 새 이름으로 바꾼다. 이름이 겹치면 InvalidOperationException.</summary>
    public void SaveMessage(MessagePreset preset, string? oldName = null)
    {
        preset.Version = Math.Max(preset.Version, FindMessage(oldName ?? preset.Name)?.Version ?? 0) + 1;
        _messages.Save(preset, oldName);
        if (oldName != null && oldName != preset.Name)
            foreach (var scenario in Scenarios.Where(s => s.Steps.Any(step => step.Kind == StepKind.Send && step.Message == oldName)).ToList())
            {
                var renamed = scenario.Clone();
                foreach (var step in renamed.Steps.Where(step => step.Kind == StepKind.Send && step.Message == oldName)) step.Message = preset.Name;
                SaveScenario(renamed, scenario.Name);
            }
        if (oldName != null && oldName != preset.Name) MessageRenamed?.Invoke(oldName, preset.Name);
        MessagesChanged?.Invoke();
    }

    public void DeleteMessage(string name)
    {
        _messages.Delete(name);
        MessagesChanged?.Invoke();
    }

    /// <summary>버전을 올려 저장한다. 이름이 겹치면 InvalidOperationException.</summary>
    public void SaveScenario(Scenario scenario, string? oldName = null)
    {
        scenario.Version = Math.Max(scenario.Version, FindScenario(oldName ?? scenario.Name)?.Version ?? 0) + 1;
        _scenarios.Save(scenario, oldName);
        ScenariosChanged?.Invoke();
    }

    public void DeleteScenario(string name)
    {
        _scenarios.Delete(name);
        ScenariosChanged?.Invoke();
    }

    /// <summary>다음 번호(RUN-###)를 붙여 저장한다. 다른 Host 창이 같은 번호를 먼저 쓰면 다음 번호로.</summary>
    public void SaveRun(RunRecord run)
    {
        int next = Directory.EnumerateFiles(RunsFolder, "RUN-*.json")
            .Select(file => int.TryParse(Path.GetFileNameWithoutExtension(file)[4..], out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        while (true)
        {
            run.Id = $"RUN-{next:000}";
            var file = Path.Combine(RunsFolder, run.Id + ".json");
            try
            {
                using var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew));
                writer.Write(ScenarioJson.Serialize(run));
                break;
            }
            catch (IOException) when (File.Exists(file)) { next++; }
        }
        _runs.Insert(0, run);
        RunsChanged?.Invoke();
    }

    public void SaveSettings() => Write(SettingsFile, ScenarioJson.Serialize(Settings));

    // 쓰다가 꺼져도 원래 파일이 깨지지 않게: 임시 파일에 다 쓴 뒤 바꿔 넣는다
    static void Write(string file, string json)
    {
        var temp = file + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, file, overwrite: true);
    }

    T? Read<T>(string file) where T : class
    {
        try { return ScenarioJson.Deserialize<T>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Problems.Add($"{Path.GetRelativePath(Root, file)}: {ex.Message}");
            Log.Warn($"읽지 못한 파일 {file}: {ex.Message}");
            return null;
        }
    }

    // 이름이 겹치지 않는 항목들을 한 폴더에 파일 하나씩
    sealed class Folder<T> where T : class
    {
        readonly string _dir;
        readonly Func<T, string> _name;
        readonly List<T> _items = new();
        readonly Dictionary<T, string> _files = new(ReferenceEqualityComparer.Instance);

        public Folder(ProjectStore store, string dir, Func<T, string> name)
        {
            _dir = dir;
            _name = name;
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order())
            {
                if (store.Read<T>(file) is not { } item) continue;
                if (_items.Any(i => SameName(_name(i), name(item))))
                {
                    store.Problems.Add($"{Path.GetFileName(file)}: '{name(item)}' 이름이 다른 파일과 겹쳐 읽지 않았습니다");
                    continue;
                }
                _items.Add(item);
                _files[item] = file;
            }
            Sort();
        }

        public IReadOnlyList<T> Items => _items;

        public T? Find(string name) => _items.Find(i => _name(i) == name);

        public void Save(T item, string? oldName)
        {
            var name = _name(item).Trim();
            if (name.Length == 0) throw new InvalidOperationException("이름을 넣으세요");
            var previous = oldName == null ? null : Find(oldName);
            if (_items.Any(i => i != previous && SameName(_name(i), name))) throw new InvalidOperationException($"'{name}' 이름이 이미 있습니다");
            var copy = ScenarioJson.Clone(item);
            string file = previous != null && _name(previous) == name ? _files[previous] : FreeFile(name);
            Write(file, ScenarioJson.Serialize(copy));
            if (previous != null)
            {
                if (_files[previous] != file) File.Delete(_files[previous]);
                _items.Remove(previous);
                _files.Remove(previous);
            }
            _items.Add(copy);
            _files[copy] = file;
            Sort();
        }

        // 지운 파일은 deleted 폴더로 옮겨 둔다 (잘못 지웠을 때 되살릴 수 있게)
        public void Delete(string name)
        {
            if (Find(name) is not { } item) return;
            var deleted = Path.Combine(_dir, "deleted");
            Directory.CreateDirectory(deleted);
            File.Move(_files[item], Path.Combine(deleted, $"{DateTime.Now:yyyyMMdd-HHmmss} {Path.GetFileName(_files[item])}"), overwrite: true);
            _items.Remove(item);
            _files.Remove(item);
        }

        static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        void Sort() => _items.Sort((a, b) => string.Compare(_name(a), _name(b), StringComparison.CurrentCulture));

        string FreeFile(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var stem = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            if (stem.Length > 80) stem = stem[..80];
            if (stem.Length == 0) stem = "이름 없음";
            var file = Path.Combine(_dir, stem + ".json");
            for (int i = 2; File.Exists(file); i++) file = Path.Combine(_dir, $"{stem} ({i}).json");
            return file;
        }
    }
}

/// <summary>연결 설정 (프로젝트 폴더의 settings.json).</summary>
public sealed class AppSettings
{
    /// <summary>Host: 명령을 보내고 이벤트를 받는다. Equipment: 명령에 회신하고 이벤트를 보낸다 (모의 장비).</summary>
    public ScenarioRole Role { get; set; }

    public HsmsMode Mode { get; set; }

    public string IpAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 5000;

    public ushort DeviceId { get; set; }

    /// <summary>T3 회신 대기 시간(초).</summary>
    public double T3 { get; set; } = 45;
}
