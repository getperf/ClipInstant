namespace ClipInstant.Domain.Editing;

public sealed record HistoryEntry<T>(T Before, T After, string Label);

/// <summary>
/// 一つの作業単位のUndo/Redo（M1試作）。Undo/Redo合計の段数を上限とし、新しい編集でRedo分岐を捨て、上限を超えた最古を除く。
/// </summary>
public sealed class EditHistory<T>
{
    private readonly List<HistoryEntry<T>> _entries = [];
    private int _position;

    public EditHistory(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        Limit = limit;
    }

    public EditHistory<T> Clone()
    {
        var copy = new EditHistory<T>(Limit);
        copy._entries.AddRange(_entries);
        copy._position = _position;
        return copy;
    }

    public int Limit { get; }
    public int Count => _entries.Count;
    public bool CanUndo => _position > 0;
    public bool CanRedo => _position < _entries.Count;
    public IEnumerable<T> States => _entries.SelectMany(e => new[] { e.Before, e.After });

    /// <summary>beforeからの新しい編集を加えた後も残る状態。追加前の容量判定に使う。</summary>
    public IEnumerable<T> StatesAfterPush(T before) => _entries.Take(_position)
        .Skip(Math.Max(0, _position + 1 - Limit)).SelectMany(e => new[] { e.Before, e.After }).Append(before);

    public void Push(T before, T after, string label)
    {
        _entries.RemoveRange(_position, _entries.Count - _position);
        _entries.Add(new(before, after, label));
        if (_entries.Count > Limit) _entries.RemoveAt(0);
        _position = _entries.Count;
    }

    /// <summary>Redo分岐のない最上段。直前の編集をその場で作り直すときに使う。</summary>
    public HistoryEntry<T>? Top => _position > 0 && _position == _entries.Count ? _entries[^1] : null;

    /// <summary>最上段の編集後の状態だけを置き換える（段数は増やさない）。Redo分岐があるときは使えない。</summary>
    public void ReplaceTop(T after)
    {
        if (Top is not { } top) throw new InvalidOperationException("No top entry to replace.");
        _entries[^1] = top with { After = after };
    }

    /// <summary>最上段を取り除く（作り直しの結果が編集前と同じになったとき）。Redoには残さない。</summary>
    public HistoryEntry<T> RemoveTop()
    {
        if (Top is not { } top) throw new InvalidOperationException("No top entry to remove.");
        _entries.RemoveAt(_entries.Count - 1);
        _position = _entries.Count;
        return top;
    }

    /// <summary>全段の状態を置き換える（段数・位置は変えない）。保存先の結び付けの差し替えに使う。</summary>
    public void Map(Func<T, T> change)
    {
        for (var i = 0; i < _entries.Count; i++)
            _entries[i] = _entries[i] with { Before = change(_entries[i].Before), After = change(_entries[i].After) };
    }

    public HistoryEntry<T> Undo() => CanUndo ? _entries[--_position] : throw new InvalidOperationException("Nothing to undo.");

    public HistoryEntry<T> Redo() => CanRedo ? _entries[_position++] : throw new InvalidOperationException("Nothing to redo.");
}
