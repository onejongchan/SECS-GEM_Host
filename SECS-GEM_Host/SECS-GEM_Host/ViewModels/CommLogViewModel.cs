using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecsGem.Simulation.Scenarios;
using SECS_GEM_Host.Services;

namespace SECS_GEM_Host.ViewModels;

/// <summary>
/// 통신 로그를 보는 곳: 수동 송신 화면과 통신 로그 창이 하나씩 갖는다. 로그와 숨길 메시지는 함께 쓰고, 찾는 말과 고른 줄은 따로다
/// (창에서 지난 메시지를 읽는 동안에도 수동 송신 화면은 새 회신을 보인다).
/// </summary>
public sealed partial class CommLogViewModel : ObservableObject
{
    readonly UiLogAppender _log;
    readonly IDialogs _dialogs;
    readonly ListCollectionView _view;
    (byte Stream, byte? Function)[] _hidden = Array.Empty<(byte, byte?)>();
    (byte Stream, byte? Function)? _wanted;
    LogEntry? _read, _readPartner; // 본문에 보이는 것

    /// <summary>찾는 말: S2F41처럼 메시지 이름이거나, 본문에 있는 글.</summary>
    [ObservableProperty] string searchText = "";

    [ObservableProperty] bool onlyProblems;

    /// <summary>새 줄이 오면 그 줄을 골라 보인다. 다른 줄을 고르거나 위로 올리면 꺼진다.</summary>
    [ObservableProperty] bool isFollowing = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowOnlyCommand), nameof(HideCommand))]
    LogEntry? selected;

    /// <summary>고른 메시지와 그 회신(요청)의 글.</summary>
    [ObservableProperty] string body = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowMapCommand))]
    bool hasMap;

    /// <summary>예: 1,204 / 2,647</summary>
    [ObservableProperty] string count = "";

    /// <summary>장비 구성의 연결도 있어서 어느 연결인지 보여야 한다.</summary>
    [ObservableProperty] bool hasPlaces;

    public CommLogViewModel(UiLogAppender log, IDialogs dialogs)
    {
        (_log, _dialogs) = (log, dialogs);
        _view = new ListCollectionView(log.Entries) { Filter = IsShown };
        log.Changed += Follow;
        log.HiddenChanged += () =>
        {
            OnPropertyChanged(nameof(Hidden));
            Refresh();
        };
        Refresh(); // 다른 화면이 이미 숨긴 메시지가 있다
    }

    /// <summary>거른 줄들.</summary>
    public ICollectionView Entries => _view;

    /// <summary>보이지 않을 메시지들. 예: S1F3, S2F13, S6</summary>
    public string Hidden { get => _log.Hidden; set => _log.Hidden = value; }

    partial void OnSearchTextChanged(string value) => Refresh(isCleared: value.Length == 0);

    partial void OnOnlyProblemsChanged(bool value) => Refresh(isCleared: !value);

    partial void OnIsFollowingChanged(bool value) => Follow();

    // 읽던 줄이 지워지거나 걸러지면(null) 본문은 그대로 둔다
    partial void OnSelectedChanged(LogEntry? value)
    {
        if (value == null) return;
        Read();
        IsFollowing = value == Last;
    }

    LogEntry? Last => _view.Count > 0 ? (LogEntry)_view.GetItemAt(_view.Count - 1) : null;

    void Refresh(bool isCleared = false)
    {
        _hidden = Regex.Split(Hidden, @"[\s,;]+").Select(NameIn).OfType<(byte, byte?)>().ToArray();
        _wanted = NameIn(SearchText.Trim());
        var at = Selected ?? (IsFollowing ? null : _read);
        bool stays = at != null && (!IsFollowing || isCleared && at != _log.Entries.LastOrDefault()); // 찾기를 지우면 찾은 줄의 앞뒤를 본다
        _view.Refresh();
        if (stays) // 그 줄, 걸러졌으면 가장 가까운 줄
        {
            Selected = null;
            int index = _log.Entries.IndexOf(at!);
            Selected = _log.Entries.Skip(index).FirstOrDefault(IsShown) ?? _log.Entries.Take(index).LastOrDefault(IsShown);
            IsFollowing = false;
        }
        Follow();
    }

    void Follow()
    {
        Count = _view.Count == _log.Entries.Count ? $"{_view.Count:N0}" : $"{_view.Count:N0} / {_log.Entries.Count:N0}";
        HasPlaces |= _log.Entries.LastOrDefault()?.Place is not (null or "" or "기본 연결");
        if (IsFollowing) Selected = Last;
        Read();
    }

    void Read()
    {
        if (Selected is not { } entry)
        {
            if (_log.Entries.Count == 0) (Body, HasMap, _read) = ("", false, null); // 지웠다
            return;
        }
        if (_read == entry && _readPartner == entry.Partner) return;
        (_read, _readPartner) = (entry, entry.Partner);
        var both = new[] { entry, entry.Partner }.OfType<LogEntry>().OrderBy(e => e.Wait ? 0 : 1).ToArray();
        Body = string.Join(Environment.NewLine + Environment.NewLine, both.Select(e => ScenarioText.Shorten(Lines(e), "복사하거나 파일로 저장하면 모두 나옵니다")));
        HasMap = both.Any(e => MapViewModel.IsIn(e.Sml));
    }

    bool IsShown(object item)
    {
        var entry = (LogEntry)item;
        return (!OnlyProblems || entry.IsProblem) && !_hidden.Any(entry.IsOf)
               && (_wanted is { } name ? entry.IsOf(name) : entry.Text.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    // S2F41이나 S6. 다른 글이면 null
    static (byte Stream, byte? Function)? NameIn(string text) =>
        Regex.Match(text, @"^S(\d{1,3})(?:F(\d{1,3}))?$", RegexOptions.IgnoreCase) is { Success: true } m && byte.TryParse(m.Groups[1].Value, out byte s)
            ? (s, byte.TryParse(m.Groups[2].Value, out byte f) ? f : null) : null;

    static string Lines(LogEntry entry) => $"{entry.Time:HH:mm:ss.fff} {entry.Text}";

    bool IsMessage() => Selected is { IsMessage: true };

    /// <summary>이 메시지와 회신만 본다.</summary>
    [RelayCommand(CanExecute = nameof(IsMessage))]
    void ShowOnly() => SearchText = $"S{Selected!.Stream}F{Selected.Function}";

    /// <summary>이 메시지와 회신을 뺀다. 되풀이해 오는 메시지가 많을 때 쓴다.</summary>
    [RelayCommand(CanExecute = nameof(IsMessage))]
    void Hide(IList rows)
    {
        var names = rows.Cast<LogEntry>().Where(entry => entry.IsMessage).Select(entry => $"S{entry.Stream}F{(entry.Function > 0 && entry.Function % 2 == 0 ? entry.Function - 1 : entry.Function)}").Distinct();
        Hidden = string.Join(", ", names.Prepend(Hidden.Trim(' ', ',')).Where(name => name.Length > 0));
    }

    /// <summary>고른 줄들을 로그 파일처럼, 줄이지 않고 복사한다.</summary>
    [RelayCommand]
    void Copy(IList rows)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, rows.Cast<LogEntry>().OrderBy(_log.Entries.IndexOf).Select(Lines))); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentNullException) { _dialogs.Info("복사하지 못했습니다. 클립보드를 다른 프로그램이 쓰고 있으면 잠시 뒤에 다시 하세요."); }
    }

    [RelayCommand(CanExecute = nameof(HasMap))]
    void ShowMap() => MapViewModel.Show(new[] { _read!, _readPartner }.First(entry => entry != null && MapViewModel.IsIn(entry.Sml))!.Sml, _dialogs);

    [RelayCommand]
    void Clear() => _log.Clear();

    /// <summary>보이는 줄들을 로그 파일과 같은 모양으로 저장한다: 시나리오 화면의 [로그에서]로 다시 읽을 수 있다.</summary>
    [RelayCommand]
    void Save()
    {
        var shown = _view.Cast<LogEntry>().ToList();
        if (_dialogs.SaveFile($"통신 로그 {DateTime.Now:yyyy-MM-dd HHmm}.log", "로그 (*.log)|*.log|모든 파일|*.*") is not { } file) return;
        try { File.WriteAllLines(file, shown.Select(entry => $"{entry.Time:yyyy-MM-dd HH:mm:ss.fff} {entry.Level,-5} {entry.Text}"), new UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.Info($"저장하지 못했습니다: {ex.Message}"); }
    }
}
