using ClipInstant.Domain.Annotations;
using ClipInstant.Domain.Workspace;

namespace ClipInstant.Application.Ports;

/// <summary>一覧の保持で残すファイルの結び付け。Modifiedは保存の時点で変更ありだったか。</summary>
public sealed record SessionFileBinding(string Path, ImageFileFormat Format, DateTime LastWriteUtc, bool Modified);

/// <summary>一覧の保持の1タブ。ImageNameは置き場所の中のPNGのファイル名。</summary>
public sealed record SessionTab(string ImageName, Annotation? Pending, SessionFileBinding? File);

/// <summary>一覧の保持の目録。SelectedIndexはTabsの中の位置。</summary>
public sealed record SessionManifest(IReadOnlyList<SessionTab> Tabs, int SelectedIndex);

/// <summary>目録の読込結果。目録がなければManifestもErrorCodeもnull。InvalidEntriesは読まなかった項目の数。</summary>
public sealed record SessionReadResult(SessionManifest? Manifest, string? ErrorCode = null, int InvalidEntries = 0);

/// <summary>一覧の保持の置き場所（目録・画像・ロック）。画像の読み書きはIImageFilesで行う。</summary>
public interface ISessionStore : IDisposable
{
    /// <summary>画像を置くフォルダ。</summary>
    string Folder { get; }

    /// <summary>ロックを取る。取れたら保持してよい。既に持っていればtrue。</summary>
    bool TryLock();

    SessionReadResult Read();

    /// <summary>置き場所の中のファイルの完全パス。</summary>
    string ImagePath(string name);

    /// <summary>目録を一時名へ書いてから置き換える。成功時null、失敗時はエラーコード。</summary>
    string? Write(SessionManifest manifest);

    /// <summary>namesにない画像を消す。消せないものは残す（例外を投げない）。</summary>
    void DeleteImagesExcept(IReadOnlySet<string> names);

    /// <summary>目録と画像を消す。何か残っていたらtrue。消せないものは残す。</summary>
    bool Clear();
}
