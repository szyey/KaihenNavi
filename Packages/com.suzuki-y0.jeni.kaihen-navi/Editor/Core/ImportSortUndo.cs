using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Jeni.KaihenNavi
{
    /// <summary>
    /// 振り分け（フォルダの移動）は Unity の Undo の対象外なので、移動の記録を Editor 内のオブジェクトに控える。
    /// Ctrl+Z では元の場所へ戻し、やり直しでは再び移す。台帳（ItemLedger）と取り込みの Undo の控え（PackageImportUndo）も追従させる。
    /// アバターには付けない。InnerColorAssetUndo と同じく、Undo には目印（applied）だけを載せる。
    /// </summary>
    [InitializeOnLoad]
    internal sealed class ImportSortUndo : ScriptableObject
    {
        [Serializable]
        internal sealed class RemovedFolder
        {
            public string path;
            public string meta;
        }

        [SerializeField] private List<string> createFolders = new List<string>();
        [SerializeField] private List<SortMove> moves = new List<SortMove>();
        [SerializeField] private List<string> shops = new List<string>();
        [SerializeField] private List<RemovedFolder> removed = new List<RemovedFolder>();
        [SerializeField] private List<string> created = new List<string>();
        [SerializeField] private bool applied;
        [SerializeField] private long order;
        [SerializeField] private List<string> sourceGuids = new List<string>();
        [SerializeField] private List<string> shopGuids = new List<string>();
        [SerializeField] private List<string> createdGuids = new List<string>();
        [SerializeField] private bool needsRetry;
        [NonSerialized] private bool observed;

        /// <summary>移動・戻しが終わったあとに、画面へ知らせる。</summary>
        internal static event Action Changed;

        static ImportSortUndo() { Undo.undoRedoPerformed += Replay; }
        private void OnEnable() { observed = applied; }

        /// <summary>移して、成功したら Ctrl+Z 1 回分として記録する。失敗したら途中までの移動を戻して理由を返す。</summary>
        internal static string Run(List<string> createFolders, List<SortMove> moves, List<string> shops, string undoName)
        {
            var journal = CreateInstance<ImportSortUndo>();
            journal.hideFlags = HideFlags.HideAndDontSave;
            journal.createFolders = (createFolders ?? new List<string>()).ToList();
            // 呼び出し側の変更やロールバックで当初の計画を失わない。
            journal.moves = (moves ?? new List<SortMove>()).Select(m => new SortMove { from = m.from, to = m.to }).ToList();
            journal.sourceGuids = journal.moves.Select(m => AssetDatabase.AssetPathToGUID(m.from)).ToList();
            journal.shops = (shops ?? new List<string>()).Distinct().ToList();
            journal.shopGuids = journal.shops.Select(path => AssetDatabase.AssetPathToGUID(path)).ToList();
            journal.order = DateTime.UtcNow.Ticks;
            var error = journal.Apply(true);
            if (error != null)
            {
                if (!journal.needsRetry) DestroyImmediate(journal);
                if (Changed != null) Changed();
                return error;
            }
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            // 内容の記録を完成させてから、目印だけを Undo に載せる
            Undo.RecordObject(journal, undoName);
            journal.applied = true;
            journal.observed = true;
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            if (Changed != null) Changed();
            return null;
        }

        private const string RetryMenu = "Assets/かいへんナビ/振り分けの移動を再試行";

        [MenuItem(RetryMenu, true, 1201)]
        private static bool CanRetry()
        {
            return Resources.FindObjectsOfTypeAll<ImportSortUndo>().Any(j => j.needsRetry);
        }

        [MenuItem(RetryMenu, false, 1201)]
        private static void Replay()
        {
            var journals = Resources.FindObjectsOfTypeAll<ImportSortUndo>()
                .Where(j => j.needsRetry || j.applied != j.observed).ToList();
            if (journals.Count == 0) return;
            // 元のパスに依存する次の操作は、先の操作が成功してから実行する。
            foreach (var journal in journals.Where(j => !j.applied).OrderByDescending(j => j.order)
                .Concat(journals.Where(j => j.applied).OrderBy(j => j.order)))
            {
                var error = journal.Apply(journal.applied);
                if (error != null)
                {
                    journal.needsRetry = true;
                    Debug.LogWarning("[KaihenNavi] " + error + "\n" + L10n.Tr("sort.retry", RetryMenu));
                    break;
                }
                journal.needsRetry = false;
                journal.observed = journal.applied;
            }
            if (Changed != null) Changed();
        }

        // 途中まで移動していても、各フォルダの GUID から残りを決め直す。
        private List<SortMove> Plan(bool forward)
        {
            var remaining = new List<SortMove>();
            for (int i = 0; i < moves.Count; i++)
            {
                var m = moves[i];
                var from = forward ? m.from : m.to;
                var to = forward ? m.to : m.from;
                var guid = i < sourceGuids.Count ? sourceGuids[i] : null;
                if (string.IsNullOrEmpty(guid)) throw new IOException(L10n.Tr("sort.missing", from));
                if (AssetDatabase.IsValidFolder(to) && AssetDatabase.AssetPathToGUID(to) == guid) continue;
                if (Directory.Exists(to) || File.Exists(to) || File.Exists(to + ".meta"))
                    throw new IOException(L10n.Tr("sort.exists", to));
                if (!AssetDatabase.IsValidFolder(from) || AssetDatabase.AssetPathToGUID(from) != guid)
                    throw new IOException(L10n.Tr("sort.missing", from));
                remaining.Add(m);
            }
            if (!forward)
            {
                // 同名の別ショップが再作成されていたら、そこへ混ぜない。
                foreach (var folder in removed)
                {
                    int index = shops.IndexOf(folder.path);
                    if (Directory.Exists(folder.path) && index >= 0 && index < shopGuids.Count &&
                        shopGuids[index] == AssetDatabase.AssetPathToGUID(folder.path)) continue;
                    if (Directory.Exists(folder.path) || File.Exists(folder.path) || File.Exists(folder.path + ".meta"))
                        throw new IOException(L10n.Tr("sort.exists", folder.path));
                }
                remaining.Reverse();
            }
            return remaining;
        }

        private string Apply(bool forward)
        {
            bool started = false;
            try
            {
                var remaining = Plan(forward);
                started = true;
                Move(remaining, forward);
                return null;
            }
            catch (Exception e)
            {
                var reason = L10n.Tr(forward ? "sort.failed" : "sort.undoFailed", e.Message);
                if (!started) return reason;
                try { Move(Plan(!forward), !forward); }
                catch (Exception rollback)
                {
                    needsRetry = true;
                    reason += "\n" + rollback.Message + "\n" + L10n.Tr("sort.retry", RetryMenu);
                }
                return reason;
            }
        }

        private void Move(List<SortMove> remaining, bool forward)
        {
            if (forward)
            {
                foreach (var folder in createFolders)
                {
                    if (AssetDatabase.IsValidFolder(folder)) continue;
                    WorkFolders.Ensure(folder);
                    int index = created.IndexOf(folder);
                    var guid = AssetDatabase.AssetPathToGUID(folder);
                    if (index < 0) { created.Add(folder); createdGuids.Add(guid); }
                    else createdGuids[index] = guid;
                }
            }
            else
            {
                foreach (var folder in removed)
                {
                    if (Directory.Exists(folder.path)) continue;
                    if (File.Exists(folder.path) || File.Exists(folder.path + ".meta"))
                        throw new IOException(L10n.Tr("sort.exists", folder.path));
                    Directory.CreateDirectory(folder.path);
                    if (!string.IsNullOrEmpty(folder.meta)) File.WriteAllText(folder.path + ".meta", folder.meta);
                    AssetDatabase.ImportAsset(folder.path, ImportAssetOptions.ForceSynchronousImport);
                }
            }

            foreach (var move in remaining)
            {
                var from = forward ? move.from : move.to;
                var to = forward ? move.to : move.from;
                var parent = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(parent)) WorkFolders.Ensure(parent.Replace('\\', '/'));
                var error = AssetDatabase.MoveAsset(from, to);
                if (!string.IsNullOrEmpty(error)) throw new IOException(error);
            }

            if (forward)
            {
                for (int i = 0; i < shops.Count; i++)
                {
                    string shop = shops[i];
                    if (i >= shopGuids.Count || string.IsNullOrEmpty(shopGuids[i]) ||
                        AssetDatabase.AssetPathToGUID(shop) != shopGuids[i]) continue;
                    if (!Directory.Exists(shop) || Directory.EnumerateFileSystemEntries(shop).Any()) continue;
                    var meta = File.Exists(shop + ".meta") ? File.ReadAllText(shop + ".meta") : null;
                    if (!AssetDatabase.DeleteAsset(shop)) throw new IOException(shop);
                    removed.RemoveAll(f => f.path == shop);
                    removed.Add(new RemovedFolder { path = shop, meta = meta });
                }
            }
            else
            {
                for (int i = created.Count - 1; i >= 0; i--)
                {
                    string folder = created[i];
                    if (i >= createdGuids.Count || string.IsNullOrEmpty(createdGuids[i]) ||
                        AssetDatabase.AssetPathToGUID(folder) != createdGuids[i]) continue;
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any() &&
                        !AssetDatabase.DeleteAsset(folder)) throw new IOException(folder);
                }
            }

            // 一部だけ台帳に反映済みの場合も、全件を同じ向きにそろえる。
            FollowPaths(moves, forward);
            if (!forward)
            {
                created.Clear();
                createdGuids.Clear();
                removed.Clear();
            }
        }

        /// <summary>台帳と、取り込みの Undo の控え（Library）のパスを移動に合わせる。</summary>
        private static void FollowPaths(List<SortMove> done, bool forward)
        {
            if (done.Count == 0) return;
            Func<string, string> map = p => ImportSorter.RewritePath(p, done, forward);
            ItemLedger.RewritePaths(map);
            PackageImportUndo.RewritePaths(map);
        }
    }
}
