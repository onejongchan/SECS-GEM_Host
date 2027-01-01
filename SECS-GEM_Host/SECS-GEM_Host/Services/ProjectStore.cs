using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using log4net;
using SecsGem;
using SecsGem.Simulation;
using SecsGem.Simulation.Lots;
using SecsGem.Simulation.Scenarios;

namespace SECS_GEM_Host.Services;

/// <summary>
/// 프로젝트 폴더에 저장한다: messages\*.json (메시지 설정), scenarios\*.json (시나리오), runs\RUN-###.json (실행 이력), settings.json (연결 설정),
/// suites\*.json (연속 실행), suiteruns\SUITERUN-###.json (연속 실행 결과),
/// lines\*.json (장비 구성), jobs\*.json (Job), jobruns\JOBRUN-###.json (Job 결과, 통신 로그는 jobruns\log). 장비 구성과 Job은 SECS-GEM_Client도 읽는다.
/// 설정·시나리오를 하나씩 파일로 두어, 같은 폴더를 쓰는 다른 Host 창이 저장해도 서로의 다른 설정을 덮어쓰지 않는다.
/// UI 스레드에서만 쓴다. 돌려주는 객체는 저장된 것이므로 고치려면 복사해서 고친 뒤 Save로 저장한다.
/// </summary>
public sealed class ProjectStore
{
    static readonly ILog Log = LogManager.GetLogger(typeof(ProjectStore));
    readonly Folder<MessagePreset> _messages;
    readonly Folder<Scenario> _scenarios;
    readonly Folder<Suite> _suites;
    readonly Folder<LineProfile> _lines;
    readonly Folder<Job> _jobs;
    readonly List<RunRecord> _runs;
    readonly List<SuiteRecord> _suiteRuns;
    readonly List<JobRecord> _jobRuns;

    public ProjectStore(string root, string name)
    {
        Root = Path.GetFullPath(root);
        Name = name;
        bool fresh = !Directory.Exists(Path.Combine(Root, "messages")) && !Directory.Exists(Path.Combine(Root, "scenarios"));
        bool noLines = !Directory.Exists(Path.Combine(Root, "lines")), noJobs = !Directory.Exists(Path.Combine(Root, "jobs")), noSuites = !Directory.Exists(Path.Combine(Root, "suites")); // 이 화면들이 생기기 전의 프로젝트
        _messages = new Folder<MessagePreset>(this, Path.Combine(Root, "messages"), m => m.Name);
        _scenarios = new Folder<Scenario>(this, Path.Combine(Root, "scenarios"), s => s.Name);
        _runs = ReadRuns<RunRecord>(RunsFolder, "RUN-", run => run.Started);
        _suites = new Folder<Suite>(this, Path.Combine(Root, "suites"), s => s.Name);
        _suiteRuns = ReadRuns<SuiteRecord>(SuiteRunsFolder, "SUITERUN-", run => run.Started);
        _lines = new Folder<LineProfile>(this, Path.Combine(Root, "lines"), l => l.Name);
        _jobs = new Folder<Job>(this, Path.Combine(Root, "jobs"), j => j.Name);
        Directory.CreateDirectory(JobLogsFolder);
        _jobRuns = ReadRuns<JobRecord>(JobRunsFolder, "JOBRUN-", run => run.Started);
        foreach (var run in _jobRuns.Where(run => run.Line.Equipments.Count == 0)) run.Line = LineTemplates.SawVision(); // 2026-12-25까지의 결과: 장비가 SAW와 VISION뿐이라 구성을 남기지 않았다
        Settings = File.Exists(SettingsFile) ? Read<AppSettings>(SettingsFile) ?? new AppSettings() : new AppSettings();
        if (noLines)
        {
            SampleProject.AddLines(this);
            foreach (var job in Jobs.Where(j => j.Line.Length == 0).ToList()) SetLine(job, LineTemplates.SawVision().Name); // 구성을 고를 수 없던 때의 Job
        }
        if (fresh) SampleProject.AddTo(this);
        else
        {
            if (noJobs) SampleProject.AddJobs(this);
            if (noSuites) SampleProject.AddGemCheck(this);
        }
    }

    public string Root { get; }

    /// <summary>프로젝트 이름 (ProjectFolders).</summary>
    public string Name { get; }

    /// <summary>읽지 못한 파일 (파일은 그대로 둔다).</summary>
    public List<string> Problems { get; } = new();

    public AppSettings Settings { get; }

    public event Action? MessagesChanged;

    public event Action? ScenariosChanged;

    public event Action? SuitesChanged;

    public event Action? RunsChanged;

    public event Action? LinesChanged;

    public event Action? JobsChanged;

    /// <summary>메시지 설정 이름이 바뀌었다 (이전 이름, 새 이름). 저장된 시나리오는 이미 바꿨다 — 편집 중인 사본만 따라 바꾸면 된다.</summary>
    public event Action<string, string>? MessageRenamed;

    /// <summary>시나리오 이름이 바뀌었다 (이전 이름, 새 이름). 저장된 연속 실행은 이미 바꿨다.</summary>
    public event Action<string, string>? ScenarioRenamed;

    /// <summary>장비 구성 이름이 바뀌었다 (이전 이름, 새 이름). 저장된 Job은 이미 바꿨다.</summary>
    public event Action<string, string>? LineRenamed;

    public IReadOnlyList<MessagePreset> Messages => _messages.Items;

    public IReadOnlyList<Scenario> Scenarios => _scenarios.Items;

    /// <summary>최근 실행이 앞.</summary>
    public IReadOnlyList<RunRecord> Runs => _runs;

    /// <summary>연속 실행.</summary>
    public IReadOnlyList<Suite> Suites => _suites.Items;

    /// <summary>최근 결과가 앞.</summary>
    public IReadOnlyList<SuiteRecord> SuiteRuns => _suiteRuns;

    /// <summary>장비 구성.</summary>
    public IReadOnlyList<LineProfile> Lines => _lines.Items;

    public IReadOnlyList<Job> Jobs => _jobs.Items;

    /// <summary>최근 결과가 앞. 통신 로그는 비어 있을 수 있다: <see cref="LoadLog"/>로 읽는다.</summary>
    public IReadOnlyList<JobRecord> JobRuns => _jobRuns;

    string SettingsFile => Path.Combine(Root, "settings.json");

    string RunsFolder => Path.Combine(Root, "runs");

    string SuiteRunsFolder => Path.Combine(Root, "suiteruns");

    string JobRunsFolder => Path.Combine(Root, "jobruns");

    string JobLogsFolder => Path.Combine(JobRunsFolder, "log");

    public MessagePreset? FindMessage(string name) => _messages.Find(name);

    public Scenario? FindScenario(string name) => _scenarios.Find(name);

    public Suite? FindSuite(string name) => _suites.Find(name);

    public LineProfile? FindLine(string name) => _lines.Find(name);

    public Job? FindJob(string name) => _jobs.Find(name);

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

    /// <summary>버전을 올려 저장한다. 이름을 바꾸면 그 시나리오가 든 연속 실행도 새 이름으로 바꾼다. 이름이 겹치면 InvalidOperationException.</summary>
    public void SaveScenario(Scenario scenario, string? oldName = null)
    {
        scenario.Version = Math.Max(scenario.Version, FindScenario(oldName ?? scenario.Name)?.Version ?? 0) + 1;
        _scenarios.Save(scenario, oldName);
        if (oldName != null && oldName != scenario.Name)
        {
            foreach (var suite in Suites.Where(s => s.Items.Any(item => item.Scenario == oldName)).ToList())
            {
                var renamed = ScenarioJson.Clone(suite);
                foreach (var item in renamed.Items.Where(item => item.Scenario == oldName)) item.Scenario = scenario.Name;
                SaveSuite(renamed, suite.Name);
            }
            ScenarioRenamed?.Invoke(oldName, scenario.Name);
        }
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
        WriteNext(RunsFolder, "RUN-", id =>
        {
            run.Id = id;
            return ScenarioJson.Serialize(run);
        });
        _runs.Insert(0, run);
        RunsChanged?.Invoke();
    }

    /// <summary>다른 프로젝트의 시나리오 파일을, 그 옆 messages 폴더에 있는 메시지 설정과 함께 넣는다. 시나리오가 아니면 InvalidOperationException.</summary>
    public (Scenario Scenario, IReadOnlyList<MessagePreset> Messages) ImportScenario(string file)
    {
        Scenario scenario;
        try { scenario = ScenarioJson.Deserialize<Scenario>(File.ReadAllText(file)); }
        catch (JsonException ex) { throw new InvalidOperationException($"{Path.GetFileName(file)}을(를) 읽지 못했습니다. {ex.Message}"); }
        if (scenario.Name.Length == 0 || scenario.Steps.Count == 0) throw new InvalidOperationException($"{Path.GetFileName(file)}은(는) 시나리오 파일이 아닙니다. 프로젝트 폴더의 scenarios 안에서 고르세요.");
        var folder = Path.Combine(Path.GetDirectoryName(file)!, "..", "messages");
        var theirs = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json").Select(Read<MessagePreset>).OfType<MessagePreset>().ToList() : new();
        return AddScenario(scenario, theirs);
    }

    /// <summary>통신 로그로 만든 시나리오를 메시지 설정과 함께 넣고, 로그는 그 시나리오의 첫 실행 이력으로 남긴다 (<see cref="LogScenario.Record"/>).</summary>
    public (Scenario Scenario, IReadOnlyList<MessagePreset> Messages) AddLog(LogScenario made)
    {
        var added = AddScenario(made.Scenario, made.Messages);
        var snapshot = added.Scenario.Clone();
        (made.Record.Scenario, made.Record.ScenarioVersion, made.Record.Snapshot) = (snapshot.Name, snapshot.Version, snapshot);
        made.Record.Messages = snapshot.Steps.Select(step => FindMessage(step.Message)).OfType<MessagePreset>().Distinct().ToList();
        SaveRun(made.Record);
        return added;
    }

    (Scenario Scenario, IReadOnlyList<MessagePreset> Messages) AddScenario(Scenario scenario, IReadOnlyCollection<MessagePreset> theirs)
    {
        var added = ScenarioImport.Fit(scenario, theirs, Scenarios, Messages);
        foreach (var message in added.Messages) SaveMessage(message);
        SaveScenario(added.Scenario);
        return added;
    }

    /// <summary>이름이 겹치면 InvalidOperationException.</summary>
    public void SaveSuite(Suite suite, string? oldName = null)
    {
        _suites.Save(suite, oldName);
        SuitesChanged?.Invoke();
    }

    public void DeleteSuite(string name)
    {
        _suites.Delete(name);
        SuitesChanged?.Invoke();
    }

    /// <summary>다음 번호(SUITERUN-###)를 붙여 저장한다.</summary>
    public void SaveSuiteRun(SuiteRecord run)
    {
        WriteNext(SuiteRunsFolder, "SUITERUN-", id =>
        {
            run.Id = id;
            return ScenarioJson.Serialize(run);
        });
        _suiteRuns.Insert(0, run);
    }

    public void SaveSettings() => Write(SettingsFile, ScenarioJson.Serialize(Settings));

    /// <summary>이름을 바꾸면 그 구성을 쓰던 Job도 새 이름으로 바꾼다. 이름이 겹치면 InvalidOperationException.</summary>
    public void SaveLine(LineProfile line, string? oldName = null)
    {
        _lines.Save(line, oldName);
        if (oldName != null && oldName != line.Name)
        {
            foreach (var job in Jobs.Where(j => j.Line == oldName).ToList()) SetLine(job, line.Name);
            LineRenamed?.Invoke(oldName, line.Name);
        }
        LinesChanged?.Invoke();
    }

    public void DeleteLine(string name)
    {
        _lines.Delete(name);
        LinesChanged?.Invoke();
    }

    void SetLine(Job job, string line)
    {
        var changed = ScenarioJson.Clone(job);
        changed.Line = line;
        SaveJob(changed, job.Name);
    }

    /// <summary>이름이 겹치면 InvalidOperationException.</summary>
    public void SaveJob(Job job, string? oldName = null)
    {
        _jobs.Save(job, oldName);
        JobsChanged?.Invoke();
    }

    public void DeleteJob(string name)
    {
        _jobs.Delete(name);
        JobsChanged?.Invoke();
    }

    /// <summary>다음 번호(JOBRUN-###)를 붙여 저장한다. 통신 로그는 커서 따로 둔다: 프로그램을 켤 때마다 모두 읽지 않게.</summary>
    public void SaveJobRun(JobRecord run)
    {
        var log = run.Log;
        run.Log = new();
        try
        {
            WriteNext(JobRunsFolder, "JOBRUN-", id =>
            {
                run.Id = id;
                return ScenarioJson.Serialize(run);
            });
        }
        finally { run.Log = log; }
        _jobRuns.Insert(0, run);
        Write(LogFile(run), ScenarioJson.Serialize(log));
    }

    /// <summary>저장된 결과의 통신 로그를 읽어 넣는다.</summary>
    public void LoadLog(JobRecord run)
    {
        if (run.Log.Count > 0 || !File.Exists(LogFile(run))) return;
        run.Log = Read<List<LineEntry>>(LogFile(run)) ?? new();
        foreach (var entry in run.Log.Where(e => e.Equipment is "" or "Vision" && run.Line.Find("Vision") == null)) // 2026-12-25까지의 기록
            (entry.Equipment, entry.OfUnit) = (entry.Equipment.Length == 0 ? "SAW" : "VISION", entry.Step == "Unit Sorted");
    }

    string LogFile(JobRecord run) => Path.Combine(JobLogsFolder, run.Id + ".json");

    // 다음 번호를 붙여 새 파일로 쓴다. 다른 Host 창이 같은 번호를 먼저 쓰면 다음 번호로
    static void WriteNext(string folder, string prefix, Func<string, string> json)
    {
        int next = Directory.EnumerateFiles(folder, prefix + "*.json")
            .Select(file => int.TryParse(Path.GetFileNameWithoutExtension(file)[prefix.Length..], out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        while (true)
        {
            string id = $"{prefix}{next:000}", file = Path.Combine(folder, id + ".json");
            try
            {
                using var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew));
                writer.Write(json(id));
                return;
            }
            catch (IOException) when (File.Exists(file)) { next++; }
        }
    }

    // 쓰다가 꺼져도 원래 파일이 깨지지 않게: 임시 파일에 다 쓴 뒤 바꿔 넣는다
    static void Write(string file, string json)
    {
        var temp = file + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, file, overwrite: true);
    }

    // 번호를 붙인 결과 파일들. 최근 것이 앞
    // shortcut: 시작할 때 모두 읽는다 (1,500개에 약 0.4초), 결과가 만 개를 넘어 시작이 느려지면 고를 때 읽는다
    List<T> ReadRuns<T>(string folder, string prefix, Func<T, DateTime> started) where T : class
    {
        Directory.CreateDirectory(folder);
        return Directory.EnumerateFiles(folder, prefix + "*.json").AsParallel().Select(Read<T>).OfType<T>().OrderByDescending(started).ToList();
    }

    T? Read<T>(string file) where T : class
    {
        try { return ScenarioJson.Deserialize<T>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            lock (Problems) Problems.Add($"{Path.GetRelativePath(Root, file)}: {ex.Message}");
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

    /// <summary>T5 다시 접속하기까지의 간격(초).</summary>
    public double T5 { get; set; } = 10;

    /// <summary>T6 제어 메시지(Select, Linktest)의 응답 대기 시간(초).</summary>
    public double T6 { get; set; } = 5;

    /// <summary>T7 접속한 뒤 Select를 기다리는 시간(초).</summary>
    public double T7 { get; set; } = 10;

    /// <summary>T8 한 메시지의 바이트 사이 최대 간격(초).</summary>
    public double T8 { get; set; } = 5;

    /// <summary>Linktest를 보내는 주기(초). 0이면 보내지 않는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] // 0도 적어 둔다: 빼면 읽을 때 60이 된다
    public double Linktest { get; set; } = 60;

    /// <summary>장비의 목록과 비교하는 기준 목록 파일. 프로젝트 폴더 안이면 그 폴더부터의 경로, 없으면 빈 글자.</summary>
    public string ReferenceList { get; set; } = "";

    /// <summary>SVID와 ECID를 물을 때의 형식. null이면 장비가 알려 준 형식.</summary>
    public SecsFormat? IdFormat { get; set; }

    /// <summary>목록 화면에서 계속 읽을 때의 간격(초).</summary>
    public int ListSeconds { get; set; } = 3;

    public ValueList Values { get; set; } = new();
}

/// <summary>"SV, EC 여러 개 확인" 창에 적은 것.</summary>
public sealed class ValueList
{
    /// <summary>적은 글 그대로. 예: 1, 2, 10-20</summary>
    public string Svids { get; set; } = "";

    public string Ecids { get; set; } = "";

    /// <summary>적은 ID의 이름, 단위와 기대값.</summary>
    public List<IdRow> Rows { get; set; } = new();

    /// <summary>계속 읽을 때의 간격(초).</summary>
    public int Seconds { get; set; } = 3;
}
