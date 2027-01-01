using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using SecsGem.Simulation;

namespace SECS_GEM_Host.ViewModels;

/// <summary>ID 표의 한 줄: 읽은 값과 그 전 값, 판정. 다시 읽어도 같은 줄의 칸만 고친다: 고른 줄과 스크롤이 움직이지 않게.</summary>
public partial class IdLine : ObservableObject
{
    string? _last; // 마지막으로 받은 값

    [ObservableProperty] string? value;
    [ObservableProperty] string? format;

    /// <summary>방금 읽은 값이 그 전에 받은 값과 다른가.</summary>
    [ObservableProperty] bool isChanged;

    /// <summary>바뀌기 전의 값과, 바뀐 것을 안 시각.</summary>
    [ObservableProperty] string? previous;
    [ObservableProperty] DateTime? changedAt;

    [ObservableProperty] bool? passed;
    [ObservableProperty] string note = "";

    public IdLine(IdRow row) => Row = row;

    public IdRow Row { get; }

    public string Kind => IdList.KindText(Row.Kind);

    /// <summary>ID 열의 정렬: 번호는 번호 순서대로.</summary>
    public (ulong, string) Order => (ulong.TryParse(Row.Id, out ulong number) ? number : ulong.MaxValue, Row.Id);

    /// <summary>Row에 읽은 것을 화면에 보인다. 읽을 때마다 한 번 부른다.</summary>
    public virtual void Show()
    {
        (Value, Format) = (Row.Value, Row.Format);
        IsChanged = Value != null && _last != null && Value != _last;
        if (IsChanged) (Previous, ChangedAt) = (_last, DateTime.Now);
        _last = Value ?? _last;
    }

    /// <summary>다른 장비로 바꿨다: 읽은 값을 지운다.</summary>
    public void Clear()
    {
        (_last, Previous, ChangedAt) = (null, null, null);
        (Row.Value, Row.Format, Row.Exists, Row.Problem) = (null, null, null, null);
        Show();
    }
}

/// <summary>표에 보이는 줄들.</summary>
public sealed class ShownLines<T> : ObservableCollection<T> where T : class
{
    /// <summary>보일 줄에 맞춘다. 몇 줄만 바뀌면 그 줄만 넣고 뺀다: 고른 줄과 스크롤이 움직이지 않게. 많으면 통째로 바꾸고 한 번만 알린다: 줄마다 알리면 표가 5,000줄에 1초 넘게 멈춘다.</summary>
    public void Fit(IReadOnlyList<T> wanted)
    {
        var (there, kept) = (this.ToHashSet(), wanted.ToHashSet());
        int changes = this.Count(line => !kept.Contains(line)) + wanted.Count(line => !there.Contains(line));
        if (changes > 100 || !this.Where(kept.Contains).SequenceEqual(wanted.Where(there.Contains)))
        {
            Items.Clear();
            foreach (var line in wanted) Items.Add(line);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            return;
        }
        if (changes == 0) return;
        for (int i = Count - 1; i >= 0; i--)
            if (!kept.Contains(this[i])) RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
            if (i == Count || this[i] != wanted[i]) Insert(i, wanted[i]);
    }
}

/// <summary>SV와 EC의 값을 읽어 표에 보이는 두 화면이 함께 쓰는 것.</summary>
public static class ValueReading
{
    /// <summary>
    /// ask로 값을 묻고 줄에 보인다. 오래 걸리면 0.5초마다 그때까지 받은 것을 보이고 tell에 그 수를 준다: 느린 장비에서 5,000개면 몇 분이 걸린다.
    /// 받지 못한 값은 비운다: 전에 읽은 값을 지금 값으로 알지 않게. 중지했으면 전에 읽은 값을 그대로 둔다.
    /// </summary>
    public static async Task ShowAsync(IReadOnlyCollection<IdLine> lines, Func<IProgress<IReadOnlyList<IdRow>>, Task> ask, Action<int> tell)
    {
        var (waiting, told) = (lines.ToDictionary(line => line.Row), new Told());
        foreach (var row in waiting.Keys) (row.Exists, row.Problem) = (row.Exists == true ? true : null, null); // 전의 판정은 지운다: 끊겨서 묻지 못하면 있는지 알 수 없다
        var asking = ask(told);
        while (await Task.WhenAny(asking, Task.Delay(500)) != asking)
        {
            told.Show(waiting);
            tell(lines.Count - waiting.Count);
        }
        told.Show(waiting);
        if (!asking.IsCanceled)
            foreach (var (row, line) in waiting)
            {
                row.Value = null;
                line.Show();
            }
        await asking;
    }

    /// <summary>[계속 읽기]: 그만둘 때까지 몇 초마다 read를 부른다. 처음에만 true를 준다.</summary>
    public static async Task RepeatAsync(Func<bool, Task> read, Func<int> seconds, CancellationToken stop)
    {
        for (bool first = true; !stop.IsCancellationRequested; first = false)
        {
            await read(first);
            try { for (int waited = 0; waited < Math.Max(seconds(), 1); waited++) await Task.Delay(1000, stop); } // 간격을 고치면 바로 따른다
            catch (OperationCanceledException) { }
        }
    }

    // 답을 받은 줄들. 받는 스레드가 적고 화면이 꺼낸다
    sealed class Told : IProgress<IReadOnlyList<IdRow>>
    {
        readonly ConcurrentQueue<IReadOnlyList<IdRow>> _parts = new();

        public void Report(IReadOnlyList<IdRow> rows) => _parts.Enqueue(rows);

        public void Show(Dictionary<IdRow, IdLine> waiting)
        {
            while (_parts.TryDequeue(out var part))
                foreach (var row in part)
                    if (waiting.Remove(row, out var line)) line.Show();
        }
    }
}
