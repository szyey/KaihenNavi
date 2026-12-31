using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Jeni.KaihenNavi
{
    /// <summary>
    /// AssetDatabase の作成・削除は Unity Undo の対象外なので、内容と .meta を記録する。
    /// Assets 内にごみ箱は作らない。Editor 内のオブジェクトだけで保持し、同じ GUID で戻す。
    /// Undo 後はインポートで失われた参照もパス・local ID からつなぎ直す。
    /// </summary>
    [InitializeOnLoad]
    internal sealed class InnerColorAssetUndo : ScriptableObject
    {
        [Serializable]
        internal sealed class FileState
        {
            public string path, guid;
            public byte[] content, meta;
            internal static FileState Read(string path)
            {
                return new FileState
                {
                    path = path, guid = File.Exists(path) ? AssetDatabase.AssetPathToGUID(path) : null,
                    content = File.Exists(path) ? File.ReadAllBytes(path) : null,
                    meta = File.Exists(path + ".meta") ? File.ReadAllBytes(path + ".meta") : null,
                };
            }
            /// <summary>
            /// ファイルがあったか。Unity の保存（Undo の記録など）を通ると null の配列は空の配列になるので、空も「無い」とみなす。
            /// 空のまま書くと、GUID の無い .meta ができて Unity がエラーを出していた（実際に操作して確かめた）。
            /// </summary>
            internal bool Exists { get { return content != null && content.Length > 0; } }

            // ファイルだけ移動した場合にも、元の場所に同じ GUID の .meta を作らない。
            internal bool Moved()
            {
                if (string.IsNullOrEmpty(guid)) return false;
                var current = AssetDatabase.GUIDToAssetPath(guid);
                return !string.IsNullOrEmpty(current) && current != path && File.Exists(current);
            }

            internal bool MatchesDisk()
            {
                try { return Matches(path, content) && Matches(path + ".meta", meta); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }

            private static bool Matches(string file, byte[] expected)
            {
                // 記録上の「なし」と、後で置かれた 0 バイトの実ファイルは区別する。
                if (expected == null || expected.Length == 0) return !File.Exists(file) && !Directory.Exists(file);
                if (!File.Exists(file)) return false;
                using (var input = File.OpenRead(file))
                {
                    if (input.Length != expected.Length) return false;
                    // 大きなメッシュを比較するためにもう一度丸ごとメモリに載せない。
                    var buffer = new byte[Math.Min(expected.Length, 65536)];
                    int offset = 0, length;
                    while ((length = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (offset + length > expected.Length) return false;
                        for (var i = 0; i < length; i++)
                            if (buffer[i] != expected[offset + i]) return false;
                        offset += length;
                    }
                    return offset == expected.Length;
                }
            }

            internal void Write(FileState expected)
            {
                if (!Exists || !WorkFolders.IsToolPath(path)) return;
                WorkFolders.Ensure(Path.GetDirectoryName(path).Replace('\\', '/'));
                if (!expected.MatchesDisk()) throw new IOException(L10n.Tr("innerColor.fileConflict", path));
                WritePart(path, content, expected.content);
                if (meta != null && meta.Length > 0) WritePart(path + ".meta", meta, expected.meta);
            }

            // 新規ファイルは既存のパスを上書きしない。印の変更などは書き込みが完了してから置き換える。
            private static void WritePart(string file, byte[] bytes, byte[] expected)
            {
                if (expected != null && bytes.SequenceEqual(expected)) return;
                var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    if (expected == null || expected.Length == 0) File.Move(temp, file);
                    else if (Matches(file, expected)) File.Replace(temp, file, null);
                    else throw new IOException(L10n.Tr("innerColor.fileConflict", file));
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
        [Serializable]
        private sealed class RendererState
        {
            public Renderer renderer;
            public InnerColorState.AssetRef[] materials;
            public InnerColorState.AssetRef mesh;

            internal bool SameAssignments(RendererState other)
            {
                if (!Same(mesh, other.mesh) || materials.Length != other.materials.Length) return false;
                for (var i = 0; i < materials.Length; i++)
                    if (!Same(materials[i], other.materials[i])) return false;
                return true;
            }

            private static bool Same(InnerColorState.AssetRef a, InnerColorState.AssetRef b)
            {
                if (a == null || b == null) return a == b;
                return a.localId == b.localId && a.unavailable == b.unavailable &&
                    (string.IsNullOrEmpty(a.guid) && string.IsNullOrEmpty(b.guid) ? a.path == b.path : a.guid == b.guid);
            }
        }
        [Serializable]
        private sealed class MaterialState
        {
            public string path;
            public InnerColorState.AssetRef target;
            public InnerColorState.SecondState second;
        }
        [Serializable]
        private sealed class Snapshot
        {
            public List<RendererState> renderers = new List<RendererState>();
            public List<MaterialState> materials = new List<MaterialState>();
            public string stateJson;
            internal static Snapshot Capture(VRCAvatarDescriptor avatar, Snapshot previous = null)
            {
                var result = new Snapshot();
                var state = InnerColorState.Load(avatar);
                result.stateJson = state == null ? null : JsonUtility.ToJson(state.data);
                foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
                    result.renderers.Add(new RendererState { renderer = renderer,
                        materials = (renderer.sharedMaterials ?? new Material[0]).Select(InnerColorState.AssetRef.Of).ToArray(),
                        mesh = renderer is SkinnedMeshRenderer ? InnerColorState.AssetRef.Of(((SkinnedMeshRenderer)renderer).sharedMesh) : null });
                // 2nd の設定を変更するのは旧方式の復元だけ。別の服や色変えの設定は記録しない。
                var paths = previous == null ? Enumerable.Empty<string>() : previous.materials.Select(m => m.path);
                if (state != null) paths = paths.Concat(state.data.entries.Select(e => e.materialPath));
                foreach (var path in paths.Distinct().Where(WorkFolders.IsToolPath))
                {
                    var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                    if (WorkFolders.IsOwnedBy(material, avatar.gameObject))
                        result.materials.Add(new MaterialState { path = path, target = InnerColorState.AssetRef.Of(material),
                            second = InnerColorState.SecondState.Capture(material) });
                }
                return result;
            }
            // ファイル変更に関係しないレンダラーまで Undo 時点の設定に戻さない。
            internal void KeepChangedAssignments(Snapshot previous)
            {
                var original = previous.renderers.Where(r => r.renderer != null).ToDictionary(r => r.renderer);
                var unchanged = new HashSet<Renderer>();
                foreach (var saved in renderers)
                {
                    RendererState old;
                    if (saved.renderer != null && original.TryGetValue(saved.renderer, out old) && saved.SameAssignments(old))
                        unchanged.Add(saved.renderer);
                }
                renderers.RemoveAll(r => unchanged.Contains(r.renderer));
                previous.renderers.RemoveAll(r => unchanged.Contains(r.renderer));
            }

            // 今回の取り込みで戻る参照だけはインポート後に確かめる。割り当てや削除は全件の確認後に行う。
            internal bool SourcesAvailable(HashSet<string> importing = null)
            {
                foreach (var saved in renderers)
                {
                    if (saved.renderer == null) continue;
                    if ((saved.renderer is SkinnedMeshRenderer && !Available<Mesh>(saved.mesh, importing)) ||
                        saved.materials == null || saved.materials.Any(m => !Available<Material>(m, importing)))
                    {
                        Debug.LogWarning(L10n.Tr("innerColor.missingSource", saved.renderer.name));
                        return false;
                    }
                }
                return true;
            }

            private static bool Available<T>(InnerColorState.AssetRef source, HashSet<string> importing) where T : UnityEngine.Object
            {
                return source != null && (source.Empty || (importing != null && importing.Contains(source.path)) ||
                    source.Load<T>() != null);
            }

            internal void Apply(VRCAvatarDescriptor avatar, HashSet<string> remove)
            {
                foreach (var saved in renderers)
                {
                    if (saved.renderer == null) continue;
                    saved.renderer.sharedMaterials = saved.materials.Select(m => m.Load<Material>()).ToArray();
                    var skinned = saved.renderer as SkinnedMeshRenderer;
                    if (skinned != null && saved.mesh != null) skinned.sharedMesh = saved.mesh.Load<Mesh>();
                    PrefabUtility.RecordPrefabInstancePropertyModifications(saved.renderer);
                    EditorUtility.SetDirty(saved.renderer);
                }
                foreach (var saved in materials)
                {
                    var material = saved.target == null ? AssetDatabase.LoadAssetAtPath<Material>(saved.path) :
                        saved.target.Load<Material>();
                    if (!WorkFolders.IsOwnedBy(material, avatar.gameObject) || remove.Contains(AssetDatabase.GetAssetPath(material))) continue;
                    saved.second.Apply(material);
                    AssetDatabase.SaveAssetIfDirty(material);
                }
                var state = InnerColorState.Load(avatar, !string.IsNullOrEmpty(stateJson));
                if (state != null && !remove.Contains(AssetDatabase.GetAssetPath(state)))
                {
                    state.data = string.IsNullOrEmpty(stateJson) ? new InnerColorState.Data() :
                        JsonUtility.FromJson<InnerColorState.Data>(stateJson);
                    state.Normalize();
                    EditorUtility.SetDirty(state);
                    AssetDatabase.SaveAssetIfDirty(state);
                }
            }
        }

        [SerializeField] private VRCAvatarDescriptor avatar;
        [SerializeField] private Snapshot before, after;
        [SerializeField] private List<FileState> oldFiles = new List<FileState>();
        [SerializeField] private List<FileState> newFiles = new List<FileState>();
        [SerializeField] private bool applied;
        [SerializeField] private long order;
        [NonSerialized] private bool observed;
        // 失敗時の復旧用。作成を試みただけのパスと、実際に変更したファイルを区別する。
        [NonSerialized] private readonly Dictionary<string, FileState> pending = new Dictionary<string, FileState>();

        /// <summary>ファイルの再読み込みと参照の復元が終わった後に、画面へ知らせる。</summary>
        internal static event Action Replayed;

        static InnerColorAssetUndo() { Undo.undoRedoPerformed += Replay; }
        private void OnEnable() { observed = applied; }

        internal static InnerColorAssetUndo Begin(VRCAvatarDescriptor avatar)
        {
            var journal = CreateInstance<InnerColorAssetUndo>();
            journal.hideFlags = HideFlags.HideAndDontSave;
            journal.avatar = avatar;
            journal.before = Snapshot.Capture(avatar);
            journal.order = DateTime.UtcNow.Ticks;
            // 既存台帳と既存アセットの値は Unity の Undo だけに任せる。
            var path = InnerColorState.PathFor(avatar);
            if (InnerColorState.Load(avatar) == null && !InnerColorAssets.Occupied(path)) journal.Track(path);
            return journal;
        }

        internal void Track(string path)
        {
            if (!WorkFolders.IsToolPath(path) || oldFiles.Any(f => f.path == path)) return;
            oldFiles.Add(FileState.Read(path));
        }

        internal void NoteWritten(string path)
        {
            pending[path] = FileState.Read(path);
        }

        internal void NoteDeleted(string path)
        {
            pending[path] = new FileState { path = path };
        }

        /// <summary>今回の台帳・生成物・旧版の復元先だけを保存する。</summary>
        internal void SaveChanges()
        {
            var state = InnerColorState.Load(avatar);
            if (state == null) return;
            var paths = state.data.meshes.SelectMany(m => new[] { m.meshPath, m.materialPath })
                .Concat(before.materials.Select(m => m.path)).Distinct();
            foreach (var path in paths)
            {
                var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (WorkFolders.IsOwnedBy(asset, avatar.gameObject)) AssetDatabase.SaveAssetIfDirty(asset);
            }
            AssetDatabase.SaveAssetIfDirty(state);
        }

        internal void Commit(string undoName)
        {
            if (oldFiles.Count == 0)
            {
                // 調整だけならファイルの再インポートや参照の再設定は不要。
                DestroyImmediate(this);
                return;
            }
            foreach (var file in oldFiles)
            {
                var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(file.path);
                if (asset != null) AssetDatabase.SaveAssetIfDirty(asset);
            }
            after = Snapshot.Capture(avatar, before);
            after.KeepChangedAssignments(before);
            newFiles = oldFiles.Select(f => FileState.Read(f.path)).ToList();
            // 内容の記録を完成させてから、目印だけを Undo に載せる。
            Undo.RecordObject(this, undoName);
            applied = true;
            observed = true;
            pending.Clear();
        }

        internal void Rollback()
        {
            try
            {
                var changed = oldFiles.Where(f => pending.ContainsKey(f.path)).ToList();
                Apply(before, changed, changed.Select(f => pending[f.path]).ToList());
            }
            finally { DestroyImmediate(this); }
        }

        private static void Replay()
        {
            var journals = Resources.FindObjectsOfTypeAll<InnerColorAssetUndo>().Where(j => j.applied != j.observed).ToList();
            foreach (var journal in journals.Where(j => !j.applied).OrderByDescending(j => j.order)
                .Concat(journals.Where(j => j.applied).OrderBy(j => j.order)))
            {
                try
                {
                    journal.Apply(journal.applied ? journal.after : journal.before,
                        journal.applied ? journal.newFiles : journal.oldFiles,
                        journal.applied ? journal.oldFiles : journal.newFiles);
                }
                catch (Exception e) { Debug.LogException(e); }
                finally { journal.observed = journal.applied; }
            }
            if (journals.Count > 0 && Replayed != null) Replayed();
        }

        private void Apply(Snapshot snapshot, List<FileState> files, List<FileState> expected)
        {
            if (avatar == null) return;
            var restore = new List<FileState>();
            var imports = new List<FileState>();
            var source = expected.ToDictionary(f => f.path);
            var remove = new HashSet<string>();
            // 後ろの 1 件で衝突しても前のファイルだけ書き換えないよう、最初に全部を確かめる。
            foreach (var file in files)
            {
                FileState original;
                var same = file.MatchesDisk();
                var current = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(file.path);
                if (!WorkFolders.IsToolPath(file.path) || file.Moved() || expected.Count != files.Count ||
                    !source.TryGetValue(file.path, out original) || original.Moved() || (!same && !original.MatchesDisk()) ||
                    (!same && current != null && !(current is InnerColorState) && EditorUtility.IsDirty(current)))
                {
                    Debug.LogWarning(L10n.Tr("innerColor.fileConflict", file.path));
                    return;
                }
                if (file.Exists && (!same || current == null)) imports.Add(file);
                if (same) continue;
                if (file.Exists) restore.Add(file);
                else remove.Add(file.path);
            }
            if (!snapshot.SourcesAvailable(new HashSet<string>(imports.Select(f => f.path)))) return;
            // 依存先と .meta を全て置いてからインポートする。
            foreach (var file in restore) file.Write(source[file.path]);
            foreach (var file in imports)
            {
                AssetDatabase.ImportAsset(file.path);
                if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(file.path) == null ||
                    (!string.IsNullOrEmpty(file.guid) && AssetDatabase.AssetPathToGUID(file.path) != file.guid))
                    throw new IOException(L10n.Tr("innerColor.fileConflict", file.path));
            }
            if (imports.Count > 0 && !snapshot.SourcesAvailable()) return;
            snapshot.Apply(avatar, remove);
            MyAvatar.Save(avatar, false);
            // やり直しで自分用 Prefab に戻った範囲外のマテリアルの変更が、消すはずの内側用 .mat を参照したままにしないよう、
            // 参照を調べる前に片付ける（Undo 側では配列が長いので何もしない）
            MyAvatar.RemoveStaleOverridesWithoutUndo(avatar);
            var referenced = InnerColorAssets.Referenced(remove);
            foreach (var path in remove)
            {
                if (referenced.Contains(path)) continue;
                // インポートや保存時のコールバックによる差し替えにも備える。
                if (!source[path].MatchesDisk())
                {
                    Debug.LogWarning(L10n.Tr("innerColor.fileConflict", path));
                    continue;
                }
                if (!AssetDatabase.DeleteAsset(path)) Debug.LogWarning(L10n.Tr("innerColor.fileConflict", path));
            }
            SceneView.RepaintAll();
        }
    }
}
