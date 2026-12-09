namespace ClipInstant.Domain.Workspace;

public sealed record ImageContent(Guid Id, int Width, int Height);

public sealed class TabDocument
{
    internal TabDocument(int id)
    {
        Id = id;
    }

    /// <summary>言語非依存の内部ID。削除や言語切替で再利用・変更しない。</summary>
    public int Id { get; }

    public ImageContent? Image { get; private set; }

    /// <summary>読み込み元・保存先のファイル（2026-10-20）。なければ新規（「画像 n」）。</summary>
    public FileBinding? Source { get; private set; }
    internal void SetContent(ImageContent? image, FileBinding? source = null) { Image = image; Source = source; }

    public bool HasContent => Image is not null;
}

/// <summary>
/// タブ集合・選択・一覧表示の規則（T1、2026-10-30から一覧を主画面にするL1）。現在画像はIDと寸法だけを参照する。履歴調整はApplication、画素所有はInfrastructure。
/// </summary>
public sealed class WorkspaceModel
{
    private readonly List<TabDocument> _tabs = [];
    private int _nextId = 1;

    public WorkspaceModel()
    {
        AddEmpty();
    }

    public IReadOnlyList<TabDocument> Tabs => _tabs;

    public int SelectedId { get; private set; }

    /// <summary>起動時は一覧（L1）。一覧はタブの数によらず使える。</summary>
    public bool IsListMode { get; private set; } = true;

    public TabDocument Selected => _tabs[IndexOf(SelectedId)];

    public TabDocument? Find(int id) => _tabs.Find(t => t.Id == id);

    public int IndexOf(int id) => _tabs.FindIndex(t => t.Id == id);

    /// <summary>＋による明示追加。追加したタブを選択し、表示モードは変えない（L1）。</summary>
    public TabDocument AddEmpty() => Add();

    /// <summary>タブのクリック。選択して画像表示へ移る（選択中タブでも一覧を抜ける）。</summary>
    public bool Select(int id)
    {
        if (Find(id) is null)
        {
            return false;
        }

        SelectedId = id;
        IsListMode = false;
        return true;
    }

    /// <summary>タブのクリック。画像表示中に選択中のタブなら一覧へ戻り、それ以外は選んで画像表示へ移る（L1）。</summary>
    public bool ClickTab(int id)
    {
        if (Find(id) is null)
        {
            return false;
        }

        if (!IsListMode && SelectedId == id)
        {
            IsListMode = true;
            return true;
        }

        return Select(id);
    }

    /// <summary>一覧での単クリック。選択だけ変え、一覧に留まる。</summary>
    public bool SelectInList(int id)
    {
        if (!IsListMode || Find(id) is null)
        {
            return false;
        }

        SelectedId = id;
        return true;
    }

    /// <summary>並べ替え（L1）。移したタブを選び、表示モードは変えない。位置が変わらなければfalse。</summary>
    public bool Move(int id, int index)
    {
        var from = IndexOf(id);
        if (from < 0)
        {
            return false;
        }

        index = Math.Clamp(index, 0, _tabs.Count - 1);
        if (index == from)
        {
            return false;
        }

        var tab = _tabs[from];
        _tabs.RemoveAt(from);
        _tabs.Insert(index, tab);
        SelectedId = id;
        return true;
    }

    /// <summary>閉じた・取り除いたタブを元の位置へ戻して選ぶ（直前の一覧操作の取り消し、L1）。表示モードは変えない。</summary>
    public void Insert(TabDocument tab, int index)
    {
        if (Find(tab.Id) is not null) return;
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        SelectedId = tab.Id;
    }

    /// <summary>タブを取り除く（直前の追加の取り消し、L1）。最後の1つは取り除かない。選択中なら右隣、なければ左隣を選ぶ。</summary>
    public bool Remove(int id)
    {
        if (_tabs.Count < 2 || Find(id) is null) return false;
        return Delete(id);
    }

    /// <summary>右クリックで開いた対象を選択する。表示モードは変えない。</summary>
    public bool SelectTarget(int id)
    {
        if (Find(id) is null)
        {
            return false;
        }

        SelectedId = id;
        return true;
    }

    /// <summary>「画像を表示」・サムネイルのダブルクリック。</summary>
    public bool ShowImage(int id) => Select(id);

    public void ToggleList() => IsListMode = !IsListMode;

    /// <summary>一覧へ移る（画像表示中にタブを閉じたとき、L1）。</summary>
    public void ShowList() => IsListMode = true;

    /// <summary>指定された全タブを閉じる。選択中のタブも閉じる場合は右側、次に左側の残存タブを選ぶ。</summary>
    public bool DeleteMany(IReadOnlySet<int> ids)
    {
        if (ids.Count == 0 || ids.Any(id => Find(id) is null)) return false;
        var selectedIndex = IndexOf(SelectedId);
        if (ids.Contains(SelectedId))
        {
            var next = _tabs.Skip(selectedIndex + 1).FirstOrDefault(tab => !ids.Contains(tab.Id))
                ?? _tabs.Take(selectedIndex).LastOrDefault(tab => !ids.Contains(tab.Id));
            if (next is not null) SelectedId = next.Id;
        }

        _tabs.RemoveAll(tab => ids.Contains(tab.Id));
        if (_tabs.Count == 0) AddEmpty();
        return true;
    }

    /// <summary>タブの破棄。選択中なら右隣、なければ左隣を選ぶ。最後の1つなら空タブ1つにする。表示モードは変えない。</summary>
    public bool Delete(int id)
    {
        var index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        _tabs.RemoveAt(index);
        if (_tabs.Count == 0)
        {
            _tabs.Add(new TabDocument(_nextId++));
            SelectedId = _tabs[0].Id;
        }
        else if (SelectedId == id)
        {
            SelectedId = _tabs[Math.Min(index, _tabs.Count - 1)].Id;
        }

        return true;
    }

    /// <summary>
    /// 対象より左（または右）のタブをすべて閉じる（2026-10-20）。対象は残して選択し、表示モードは変えない。
    /// 閉じるタブがなければfalse。
    /// </summary>
    public bool CloseSide(int id, bool left)
    {
        var closing = SideOf(id, left);
        if (closing.Count == 0) return false;
        _tabs.RemoveAll(t => closing.Contains(t));
        SelectedId = id;
        return true;
    }

    /// <summary>対象より左（または右）のタブ。対象がなければ空。</summary>
    public IReadOnlyList<TabDocument> SideOf(int id, bool left)
    {
        var index = IndexOf(id);
        if (index < 0) return [];
        return left ? _tabs.Take(index).ToList() : _tabs.Skip(index + 1).ToList();
    }

    /// <summary>隣のタブを選ぶ（端では反対の端へ回る）。表示モードは変えない。タブが1つならfalse。</summary>
    public bool Step(int delta)
    {
        if (_tabs.Count < 2) return false;
        var index = (IndexOf(SelectedId) + delta % _tabs.Count + _tabs.Count) % _tabs.Count;
        SelectedId = _tabs[index].Id;
        return true;
    }

    private TabDocument Add()
    {
        var tab = new TabDocument(_nextId++);
        _tabs.Add(tab);
        SelectedId = tab.Id;
        return tab;
    }
}
