// ファイルの再利用・安全な削除・Undo の復元を、ディスクと動作する API スタブで検証する。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace Jeni.KaihenNavi
{
    internal static class InnerColorAssetTests
    {
        private static int checks;
        private static int referenceQueries, imports;
        private static readonly Dictionary<string, Object> assets = new Dictionary<string, Object>();
        private static readonly Dictionary<string, Object> deleted = new Dictionary<string, Object>();
        private static readonly Dictionary<string, AssetImporter> importers = new Dictionary<string, AssetImporter>();
        private static readonly Dictionary<Object, string> paths = new Dictionary<Object, string>();
        private static readonly Dictionary<string, string> guids = new Dictionary<string, string>();
        private static readonly Dictionary<string, object> json = new Dictionary<string, object>();
        private static readonly Dictionary<string, string[]> dependencies = new Dictionary<string, string[]>();
        private static readonly List<Object> transient = new List<Object>();
        private static readonly List<Renderer> renderers = new List<Renderer>();
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static void Check(bool condition, string message)
        {
            checks++;
            if (!condition) throw new Exception(message);
        }
        private static object Clone(object value)
        {
            if (value == null || value is string || value.GetType().IsValueType) return value;
            var array = value as Array;
            if (array != null)
            {
                var copy = Array.CreateInstance(value.GetType().GetElementType(), array.Length);
                for (var i = 0; i < array.Length; i++) copy.SetValue(Clone(array.GetValue(i)), i);
                return copy;
            }
            var list = value as IList;
            var result = Activator.CreateInstance(value.GetType(), true);
            if (list != null) foreach (var item in list) ((IList)result).Add(Clone(item));
            else foreach (var field in value.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                field.SetValue(result, Clone(field.GetValue(value)));
            return result;
        }
        private static void Add(Object asset, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!guids.ContainsKey(path)) guids[path] = Guid.NewGuid().ToString("N");
            File.WriteAllText(path, "asset:" + asset.name);
            File.WriteAllText(path + ".meta", guids[path]);
            Check(!assets.ContainsKey(path), "CreateAsset must never overwrite an existing asset");
            assets[path] = asset; paths[asset] = path;
            var backup = asset as BackupSnapshot;
            if (backup != null)
                dependencies[path] = backup.renderers.SelectMany(r => r.materials.Select(AssetDatabase.GetAssetPath)
                    .Concat(new[] { AssetDatabase.GetAssetPath(r.mesh) })).Where(p => !string.IsNullOrEmpty(p)).ToArray();
            importers[path] = new TextureImporter { assetPath = path };
        }
        private static void Import(string path)
        {
            imports++;
            if (assets.ContainsKey(path)) return;
            Object previous;
            if (deleted.TryGetValue(path, out previous))
            {
                var material = previous as Material;
                var restored = material != null ? new Material(material) : previous is Texture2D ?
                    (Object)new Texture2D(1, 1, TextureFormat.RGBA32, false) : previous is Mesh ? CopyMesh((Mesh)previous) : Activator.CreateInstance(previous.GetType(), true) as Object;
                assets[path] = restored; paths[restored] = path;
            }
            else
            {
                assets[path] = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                paths[assets[path]] = path;
            }
            if (!File.Exists(path + ".meta"))
            {
                guids[path] = Guid.NewGuid().ToString("N"); File.WriteAllText(path + ".meta", guids[path]);
            }
            guids[path] = File.ReadAllText(path + ".meta");
            if (!importers.ContainsKey(path)) importers[path] = new TextureImporter { assetPath = path };
        }
        private static IEnumerable<string> Dependencies(string path, HashSet<string> visited)
        {
            if (!visited.Add(path)) yield break;
            yield return path;
            string[] links;
            if (!dependencies.TryGetValue(path, out links)) links = new string[0];
            Object asset;
            var material = assets.TryGetValue(path, out asset) ? asset as Material : null;
            if (material != null) links = links.Concat(material.GetTexturePropertyNames()
                .Select(p => AssetDatabase.GetAssetPath(material.GetTexture(p)))).ToArray();
            foreach (var link in links.Where(p => !string.IsNullOrEmpty(p)))
                foreach (var child in Dependencies(link, visited)) yield return child;
        }
        private static void Setup()
        {
            Resources.FindForTests = type => renderers.Cast<Object>().Concat(transient).Where(type.IsInstanceOfType).ToArray();
            Object.InstantiateForTests = original => original is Mesh ? (Object)CopyMesh((Mesh)original) : new Material((Material)original);
            ScriptableObject.CreateForTests = type =>
            {
                var value = (ScriptableObject)Activator.CreateInstance(type, true); transient.Add(value); return value;
            };
            EditorUtility.CopyForTests = (source, target) =>
            {
                var mesh = source as Mesh;
                if (mesh != null)
                {
                    var copy = (Mesh)target;
                    copy.vertices = mesh.vertices.ToArray(); copy.uv = mesh.uv; copy.normals = mesh.normals;
                    copy.bindposes = mesh.bindposes; copy.blendShapeCount = mesh.blendShapeCount;
                    copy.subMeshCount = mesh.subMeshCount;
                    for (var i = 0; i < mesh.subMeshCount; i++) copy.SetTriangles(mesh.GetTriangles(i).ToArray(), i);
                }
                else
                {
                    ((Material)target).values = new Dictionary<string, object>(((Material)source).values);
                    ((Material)target).keywords = new HashSet<string>(((Material)source).keywords);
                }
            };
            JsonUtility.SerializeForTests = value =>
            {
                var key = Guid.NewGuid().ToString(); json[key] = Clone(value); return key;
            };
            JsonUtility.DeserializeForTests = (key, type) => Clone(json[key]);
            AssetImporter.LoadForTests = path => path != null && File.Exists(path) && importers.ContainsKey(path) ? importers[path] : null;
            AssetDatabase.PathForTests = asset => asset != null && paths.ContainsKey(asset) ? paths[asset] : "";
            AssetDatabase.LoadForTests = path => path != null && assets.ContainsKey(path) && File.Exists(path) ? assets[path] : null;
            AssetDatabase.LoadAllForTests = path => AssetDatabase.LoadForTests(path) == null ? new Object[0] : new[] { assets[path] };
            AssetDatabase.LocalIdForTests = asset => 1;
            AssetDatabase.PathsForTests = () =>
            {
                referenceQueries++;
                return assets.Keys.Where(File.Exists).ToArray();
            };
            AssetDatabase.GuidForTests = path => path != null && guids.ContainsKey(path) ? guids[path] : "";
            AssetDatabase.PathFromGuidForTests = guid => guids.FirstOrDefault(p => p.Value == guid).Key ?? "";
            AssetDatabase.FolderForTests = Directory.Exists;
            EditorUtility.PersistentForTests = asset => paths.ContainsKey(asset);
            AssetDatabase.FindForTests = (filter, folders) =>
            {
                return assets.Where(pair => File.Exists(pair.Key) && folders.Any(f => pair.Key.StartsWith(f + "/", StringComparison.Ordinal)) &&
                    (filter == "" || pair.Key.EndsWith(".prefab", StringComparison.Ordinal) ||
                        (filter != "t:Prefab t:Material" && pair.Value is ScriptableObject) || pair.Value is Material) &&
                    (filter != "t:BackupSnapshot" || pair.Value is BackupSnapshot))
                    .Select(pair => guids[pair.Key]).ToArray();
            };
            AssetDatabase.CreateForTests = Add;
            AssetDatabase.ImportForTests = Import;
            AssetDatabase.DeleteForTests = path =>
            {
                if (assets.ContainsKey(path)) { deleted[path] = assets[path]; assets.Remove(path); }
                File.Delete(path); File.Delete(path + ".meta");
            };
            AssetDatabase.DependenciesForTests = roots => roots.SelectMany(p => Dependencies(p, new HashSet<string>())).Distinct().ToArray();
            AssetDatabase.MoveForTests = (from, to) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Move(from, to); File.Move(from + ".meta", to + ".meta");
                assets[to] = assets[from]; paths[assets[to]] = to; assets.Remove(from);
                importers[to] = importers[from]; importers.Remove(from); guids[to] = guids[from]; guids.Remove(from);
            };
        }
        private static void Restore(VRCAvatarDescriptor avatar, InnerColorState.Entry entry)
        {
            typeof(InnerColorFeature).GetMethod("RestoreSecond", Private).Invoke(null, new object[] { avatar, entry, "test" });
        }
        private static Mesh CopyMesh(Mesh source)
        {
            var copy = new Mesh { name = source.name, vertices = source.vertices.ToArray(), uv = source.uv,
                normals = source.normals, blendShapeCount = source.blendShapeCount, bindposes = source.bindposes,
                subMeshCount = source.subMeshCount };
            for (var i = 0; i < source.subMeshCount; i++) copy.SetTriangles(source.GetTriangles(i).ToArray(), i);
            return copy;
        }
        private static void RestoreMeshes(VRCAvatarDescriptor avatar, InnerColorState state)
        {
            typeof(InnerColorFeature).GetMethod("RestoreAll", Private).Invoke(null, new object[] { avatar, state, "test" });
        }
        private static void Replay(InnerColorAssetUndo journal, bool applied)
        {
            typeof(InnerColorAssetUndo).GetField("applied", Private).SetValue(journal, applied);
            Undo.ReplayForTests();
        }
        internal static void Run()
        {
            var originalDirectory = Directory.GetCurrentDirectory();
            var temp = Path.Combine(Path.GetTempPath(), "kn-inner-assets-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp); Directory.SetCurrentDirectory(temp);
            try { Setup(); RunChecks(); CheckFileConflicts(); CheckSourceIdentity(); }
            finally { Directory.SetCurrentDirectory(originalDirectory); Directory.Delete(temp, true); }
            Console.WriteLine("InnerColor asset tests passed (" + checks + " checks).");
        }
        // Undo の後で別の人やエディタが置いたファイルを、やり直しで巻き戻さない。
        private static void CheckSourceIdentity()
        {
            var go = new GameObject("SourceIdentity") { scene = new UnityEngine.SceneManagement.Scene { validForTests = true, isLoaded = true } };
            var avatar = go.AddComponent<VRCAvatarDescriptor>();
            var hair = go.AddComponent<SkinnedMeshRenderer>();
            var folder = WorkFolders.ForAvatar(go);
            var material = new Material(new Shader()) { name = "Hair" };
            var original = new Mesh { name = "Source", subMeshCount = 1 };
            const string materialPath = "Assets/External/TestSource.mat";
            const string meshPath = "Assets/External/TestSource.asset";
            const string movedMaterial = "Assets/Moved/TestSource.mat";
            const string movedMesh = "Assets/Moved/TestSource.asset";
            Add(material, materialPath); Add(original, meshPath);
            var origin = InnerColorState.AssetRef.Of(material);
            var originalKey = origin.Key;
            var meshRef = InnerColorState.AssetRef.Of(original);
            var oldRef = new InnerColorState.AssetRef { path = materialPath, localId = 1 };
            Check(oldRef.Load<Material>() == material, "Legacy paths still resolve when the original is present");
            Check(new InnerColorState.AssetRef { path = materialPath }.Load<Material>() == material,
                "Legacy main assets can lack a local ID");
            Check(new InnerColorState.AssetRef { path = materialPath, localId = 7 }.Load<Material>() == null,
                "Legacy local IDs must match");
            AssetDatabase.MoveAsset(materialPath, movedMaterial);
            AssetDatabase.MoveAsset(meshPath, movedMesh);
            Check(origin.Load<Material>() == material && meshRef.Load<Mesh>() == original,
                "Original materials and meshes follow asset moves");
            Check(origin.Key == originalKey, "A move must not change a generated material key");
            var unrelated = new Material(new Shader()) { name = "Hair" };
            var wrongMesh = new Mesh { name = "Source", subMeshCount = 1 };
            Add(unrelated, materialPath); Add(wrongMesh, meshPath);
            Check(origin.Load<Material>() == material && meshRef.Load<Mesh>() == original,
                "Reusing a path and a local ID must not replace a moved source");
            Check(origin.Load<Mesh>() == null, "A GUID also requires the right asset type");
            AssetDatabase.LocalIdForTests = obj => 42;
            Check(origin.Load<Material>() == null && meshRef.Load<Mesh>() == null,
                "A different sub-asset under the right GUID must not be selected");
            AssetDatabase.LocalIdForTests = obj => 1;
            var inner = new Material(material) { name = "Generated" };
            var generated = new Mesh { name = "Generated" };
            var copyPath = folder + "/Materials/Identity.mat";
            var generatedPath = folder + "/Meshes/Identity.asset";
            Add(inner, copyPath); Add(generated, generatedPath);
            var assignment = new InnerColorState.Assignment { rendererPath = "", rendererIndex = 0 };
            var entry = new InnerColorState.MeshEntry
            {
                assignment = assignment, meshPath = generatedPath, materialPath = copyPath,
                originalMesh = meshRef, originalMaterials = new[] { origin, InnerColorState.AssetRef.Of(null) }
            };
            var data = new InnerColorState.Data();
            data.meshes.Add(entry);
            var target = new BackupSnapshot();
            target.extras.Add(new BackupSnapshot.ExtraState { key = "inner-color", json = JsonUtility.ToJson(data) });
            target.renderers.Add(new BackupSnapshot.RendererState
            {
                path = "", rendererIndex = 0, hasMesh = true, mesh = null, materials = new Material[] { material, null, null }
            });
            var fallback = typeof(BackupService).GetMethod("Apply", Private);
            hair.sharedMesh = generated; hair.sharedMaterials = new[] { material, inner, (Material)null };
            fallback.Invoke(null, new object[] { avatar, target });
            Check(hair.sharedMesh == original && hair.sharedMaterials.SequenceEqual(new Material[] { material, null }),
                "History must use moved originals and preserve deliberately empty slots");
            Check(target.renderers[0].mesh == null && target.renderers[0].materials.Length == 3,
                "Restoring a backup must not rewrite the backup itself");
            var live = new Mesh { name = "Current" };
            var current = new Material[] { unrelated, inner };
            hair.sharedMesh = live; hair.sharedMaterials = current;
            var actual = guids[movedMesh]; guids[movedMesh] = Guid.NewGuid().ToString("N");
            Check(meshRef.Load<Mesh>() == null, "Replacing the .meta file invalidates the recorded mesh identity");
            fallback.Invoke(null, new object[] { avatar, target });
            Check(hair.sharedMesh == live && hair.sharedMaterials.SequenceEqual(current),
                "Missing original mesh must leave the live renderer intact");
            guids[movedMesh] = actual;
            var sourceGuid = guids[movedMaterial]; guids[movedMaterial] = Guid.NewGuid().ToString("N");
            Check(origin.Load<Material>() == null, "Missing original material must not resolve to the old path");
            hair.sharedMesh = live; hair.sharedMaterials = current;
            fallback.Invoke(null, new object[] { avatar, target });
            Check(hair.sharedMesh == live && hair.sharedMaterials.SequenceEqual(current),
                "One missing original material must preserve all live slots and the mesh");
            var ledger = new InnerColorState { data = data };
            hair.sharedMesh = generated; hair.sharedMaterials = new[] { material, inner, (Material)null };
            var rejected = false;
            try { RestoreMeshes(avatar, ledger); }
            catch (TargetInvocationException e) { rejected = e.InnerException is InvalidOperationException; }
            Check(rejected && hair.sharedMesh == generated && hair.sharedMaterials[1] == inner,
                "Reset must stop before consuming a ledger with a missing original material");
            guids[movedMaterial] = sourceGuid;
            var legacy = new InnerColorState.Entry { materialPath = copyPath };
            legacy.assignments.Add(new InnerColorState.Assignment { rendererPath = "", slot = -1, original = origin });
            legacy.assignments.Add(new InnerColorState.Assignment { rendererPath = "", slot = 0 });
            legacy.assignments.Add(null);
            legacy.assignments.Add(new InnerColorState.Assignment { rendererPath = "", slot = 1, original = origin });
            hair.sharedMaterials = new[] { inner, inner };
            bool success = true;
            try { Restore(avatar, legacy); } catch (TargetInvocationException) { success = false; }
            Check(success && hair.sharedMaterials.SequenceEqual(new[] { inner, material }),
                "Ignore invalid legacy slots without skipping a later valid assignment");
            var other = go.AddComponent<SkinnedMeshRenderer>();
            hair.sharedMesh = original; hair.sharedMaterials = new Material[] { material, null };
            other.sharedMesh = original; other.sharedMaterials = new Material[] { material };
            var secondOriginal = InnerColorState.AssetRef.Of(unrelated);
            var valid = new InnerColorState.MeshEntry
            {
                assignment = new InnerColorState.Assignment { rendererPath = "", rendererIndex = 1 },
                meshPath = generatedPath, materialPath = copyPath, originalMesh = meshRef,
                originalMaterials = new[] { secondOriginal }
            };
            ledger.data.meshes.Insert(0, valid);
            guids[movedMaterial] = Guid.NewGuid().ToString("N");
            hair.sharedMesh = generated; hair.sharedMaterials = new[] { inner, inner, (Material)null };
            other.sharedMesh = generated; other.sharedMaterials = new[] { unrelated, inner };
            try { RestoreMeshes(avatar, ledger); } catch (TargetInvocationException) { }
            Check(other.sharedMesh == generated && other.sharedMaterials.Length == 2 && other.sharedMaterials[1] == inner,
                "A late missing source must be detected before changing the first renderer");
            guids[movedMaterial] = sourceGuid;
            hair.sharedMesh = original; hair.sharedMaterials = new Material[] { material, null };
            other.sharedMesh = original; other.sharedMaterials = new Material[] { material };
            var undo = InnerColorAssetUndo.Begin(avatar);
            var createdPath = folder + "/Materials/Replay_InnerColor.mat";
            var created = new Material(material);
            undo.Track(createdPath);
            Add(created, createdPath);
            hair.sharedMesh = generated; hair.sharedMaterials = new[] { material, created };
            other.sharedMesh = generated; other.sharedMaterials = new[] { inner };
            undo.Commit("restore");
            guids[movedMaterial] = Guid.NewGuid().ToString("N");
            Replay(undo, false);
            Check(hair.sharedMesh == generated && hair.sharedMaterials.SequenceEqual(new[] { material, created }) &&
                other.sharedMesh == generated && other.sharedMaterials[0] == inner,
                "Undo must not partially reassign renderers if the target material has disappeared");
            Check(File.Exists(createdPath), "Failed Undo must not delete its generated inputs");
            guids[movedMaterial] = sourceGuid;
            Replay(undo, true);
            string finalPath = "Assets/Moved/FinalName.mat";
            AssetDatabase.MoveAsset(movedMaterial, finalPath);
            Replay(undo, false);
            Check(hair.sharedMesh == original && hair.sharedMaterials.SequenceEqual(new Material[] { material, null }) &&
                other.sharedMesh == original && other.sharedMaterials[0] == material,
                "Undo must accept a moved source and keep deliberately empty slots");
            Replay(undo, true);
            Check(other.sharedMesh == generated && hair.sharedMaterials[1] != null &&
                AssetDatabase.GetAssetPath(hair.sharedMaterials[1]) == createdPath,
                "Redo must accept the re-imported generated material");
        }

        private static void CheckFileConflicts()
        {
            var root = new GameObject("Guard");
            var avatar = root.AddComponent<VRCAvatarDescriptor>();
            var folder = WorkFolders.ForAvatar(root);
            Directory.CreateDirectory(WorkFolders.Backups(root));
            Directory.CreateDirectory(WorkFolders.Materials(root));
            var state = InnerColorState.Load(avatar, true);
            var dir = folder + "/Materials/";
            foreach (var mode in new[] { "edited", "meta", "replaced", "orphan", "zero", "moved" })
            {
                var first = dir + mode + "_InnerColor.mat";
                var second = dir + mode + "2_InnerColor.mat";
                var journal = InnerColorAssetUndo.Begin(avatar);
                journal.Track(first); journal.Track(second);
                Add(new Material(new Shader()), first);
                Add(new Material(new Shader()), second);
                InnerColorAssets.Mark(first, mode); InnerColorAssets.Mark(second, mode);
                journal.Commit("guard");
                if (mode == "edited" || mode == "meta")
                {
                    var edited = second + (mode == "meta" ? ".meta" : "");
                    File.WriteAllText(edited, "changed");
                    Replay(journal, false);
                    Check(File.Exists(edited) && File.ReadAllText(edited) == "changed" && File.Exists(first),
                        mode + " conflict must prevent partial Undo");
                    continue;
                }
                if (mode == "moved")
                {
                    var moved = dir + "renamed.mat";
                    AssetDatabase.MoveAsset(second, moved);
                    Replay(journal, false);
                    Replay(journal, true);
                    Check(File.Exists(moved) && !File.Exists(second) && File.Exists(first), "Moving a file must not duplicate its GUID");
                    continue;
                }
                Replay(journal, false);
                Check(!File.Exists(first) && !File.Exists(second), "Unmodified generated files can be removed");
                var replacement = second + (mode == "orphan" ? ".meta" : "");
                var text = mode == "zero" ? "" : "replacement";
                File.WriteAllText(replacement, text);
                Replay(journal, true);
                Check(!File.Exists(first) && File.Exists(replacement) && File.ReadAllText(replacement) == text,
                    mode + " conflict must prevent partial Redo");
            }
            // 名前だけが古い版の生成物に似ているものと、台帳に古いパスが残ったもの。
            var manual = dir + "Manual_BeforeInnerColor.mat";
            var mask = folder + "/Textures/Manual_InnerMask.png";
            Add(new Material(new Shader()), manual);
            Add(new Texture2D(1, 1, TextureFormat.RGBA32, false), mask);
            state.data.entries.Add(new InnerColorState.Entry { originalPath = manual, maskPath = mask });
            var outside = folder + "/Archives/Archived_InnerColor.mat";
            var copy = dir + "Copied_InnerColor 1.mat";
            Add(new Material(new Shader()), outside);
            Add(new Material(new Shader()), copy);
            InnerColorAssets.Mark(outside, "copy");
            InnerColorAssets.Mark(copy, "copy");
            var candidates = InnerColorAssets.Candidates(avatar);
            Check(!candidates.Contains(outside) && !candidates.Contains(copy), "Do not remove copies which inherited the import tag");
            Check(!candidates.Contains(manual) && !candidates.Contains(mask), "Unmarked files must not be cleanup candidates");
            var pending = dir + "Reserved_InnerColor.mat";
            File.WriteAllText(pending + ".meta", "reserved");
            Check(InnerColorAssets.StablePath(dir.TrimEnd('/'), "Reserved", "_InnerColor.mat", "key") != pending,
                "An orphan .meta reserves the filename");

            foreach (var ext in new[] { ".prefab", ".unity", ".anim", ".controller" })
            {
                var path = dir + ext.Substring(1) + "_InnerColor.mat";
                Add(new Material(new Shader()), path);
                InnerColorAssets.Mark(path, ext);
                var external = "Assets/HandEdited/Linked" + ext;
                Add(new GameObject("Link"), external);
                dependencies[external] = new[] { path };
                InnerColorAssets.Cleanup(new HashSet<string> { path }, InnerColorAssetUndo.Begin(avatar));
                Check(File.Exists(path), ext + " outside the tool folder must protect generated materials");
            }

            foreach (var ext in new[] { "", ".meta" })
            {
                var path = dir + "Retry" + ext + "_InnerColor.mat";
                Add(new Material(new Shader()), path);
                InnerColorAssets.Mark(path, "retry");
                EditorApplication.delayCall = null;
                InnerColorAssets.RetryCleanup(avatar, new HashSet<string> { path }, Undo.GetCurrentGroup(), "delayed");
                File.WriteAllText(path + ext, "changed");
                var callback = EditorApplication.delayCall;
                EditorApplication.delayCall = null;
                callback();
                Check(File.Exists(path + ext) && File.ReadAllText(path + ext) == "changed", "Delayed cleanup must recheck " + path + ext);
            }
            // 操作と関係ない割り当てや 2nd カラーを、後から変更しても元に戻さない。
            var renderer = root.AddComponent<SkinnedMeshRenderer>();
            var untouched = new Material(new Shader());
            untouched.SetFloat("_UseMain2ndTex", 0.25f);
            Add(untouched, dir + "Untouched.mat");
            var user = new Material(new Shader());
            Add(user, dir + "User.mat");
            renderer.sharedMaterials = new[] { untouched };
            var separate = InnerColorAssetUndo.Begin(avatar);
            var extra = dir + "Extra_InnerColor.mat";
            separate.Track(extra);
            Add(new Material(new Shader()), extra);
            InnerColorAssets.Mark(extra, "extra");
            separate.Commit("separate");
            renderer.sharedMaterials = new[] { user };
            untouched.SetFloat("_UseMain2ndTex", 0.75f);
            Replay(separate, false);
            Check(renderer.sharedMaterials[0] == user, "Undo must leave unrelated assignments unchanged");
            Check(untouched.GetFloat("_UseMain2ndTex") == 0.75f, "Undo must leave unrelated second colors unchanged");
            Replay(separate, true);
            Check(renderer.sharedMaterials[0] == user && untouched.GetFloat("_UseMain2ndTex") == 0.75f,
                "Redo must not reset unrelated edits");
            var interruptedJournal = InnerColorAssetUndo.Begin(avatar);
            var interrupted = dir + "Interrupted.mat";
            interruptedJournal.Track(interrupted);
            Add(new Material(new Shader()), interrupted);
            interruptedJournal.Rollback();
            Check(File.Exists(interrupted), "A failed operation cannot delete a file it did not create");

            var fresh = new GameObject("EmptyGuard").AddComponent<VRCAvatarDescriptor>();
            var emptyPath = InnerColorState.PathFor(fresh);
            Directory.CreateDirectory(Path.GetDirectoryName(emptyPath));
            File.WriteAllText(emptyPath, "");
            var guard = InnerColorAssetUndo.Begin(fresh);
            guard.Rollback();
            Check(File.Exists(emptyPath) && new FileInfo(emptyPath).Length == 0, "Rollback must preserve an existing empty file");
            // 作成完了を確認できたファイルは、後から変更されていない場合だけ取り消せる。
            foreach (var edited in new[] { false, true })
            {
                var produced = dir + "Produced" + edited + "_InnerColor.mat";
                var failed = InnerColorAssetUndo.Begin(avatar);
                failed.Track(produced);
                Add(new Material(new Shader()), produced);
                InnerColorAssets.Mark(produced, "created");
                failed.NoteWritten(produced);
                if (edited) File.AppendAllText(produced, "later");
                failed.Rollback();
                Check(File.Exists(produced) == edited && File.Exists(produced + ".meta") == edited,
                    "Rollback must remove only its own unchanged file and metadata");
            }
            var removed = dir + "Restore_InnerColor.mat";
            Add(new Material(new Shader()), removed);
            InnerColorAssets.Mark(removed, "removed");
            var guid = File.ReadAllText(removed + ".meta");
            var cleanup = InnerColorAssetUndo.Begin(avatar);
            InnerColorAssets.Cleanup(new HashSet<string> { removed }, cleanup);
            Check(!File.Exists(removed), "Cleanup must still remove unused generated files");
            cleanup.Rollback();
            Check(File.Exists(removed) && File.ReadAllText(removed + ".meta") == guid, "Rollback must recover a deleted file with its GUID");
            var retag = dir + "Retag_InnerColor.mat";
            Add(new Material(new Shader()), retag);
            var metaPath = retag + ".meta";
            var originalMeta = File.ReadAllText(metaPath);
            var change = InnerColorAssetUndo.Begin(avatar);
            change.Track(retag);
            File.WriteAllText(metaPath, originalMeta + "-mark");
            change.Commit("retag");
            Replay(change, false);
            Check(File.ReadAllText(metaPath) == originalMeta, "Restore the previous importer metadata");
            Replay(change, true);
            Check(File.ReadAllText(metaPath) == originalMeta + "-mark", "Restore the updated importer metadata");
            Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "A successful replacement leaves no temporary files");
            var other = new GameObject("OtherGuard").AddComponent<VRCAvatarDescriptor>();
            var occupied = InnerColorState.PathFor(other);
            Directory.CreateDirectory(Path.GetDirectoryName(occupied));
            File.WriteAllText(occupied, "original");
            var stopped = false;
            try { InnerColorState.Load(other, true); }
            catch (IOException) { stopped = true; }
            Check(stopped && File.ReadAllText(occupied) == "original", "A different file at the state path must be preserved");
        }

        private static void RunChecks()
        {
            Check(!WorkFolders.IsToolPath("Assets/KaihenNaviOther/file.mat"), "Similar root must not be owned");
            Check(!WorkFolders.IsToolPath("Assets/KaihenNavi/../Bought.mat"), "Traversal must not be owned");
            var roots = InnerColorAssets.ReferenceRoots(new[] {
                WorkFolders.Root + "/Bases/Base.prefab", WorkFolders.Root + "/Bases/Base.prefab",
                WorkFolders.Root + "/Avatars/Other/Backups/backup.asset", WorkFolders.Root + "/Avatars/Other/Materials/Hair.mat",
                WorkFolders.Root + "/candidate.mat", "Assets/Purchased/Hair.mat", "Packages/Other/Test.mat", null
            }, new HashSet<string> { WorkFolders.Root + "/candidate.mat" });
            Check(roots.Length == 3 && !roots.Any(p => p.Contains("Backups")) && roots.Contains("Assets/Purchased/Hair.mat"),
                "Reference roots must exclude history and candidates, include other materials, and deduplicate");
            Check(InnerColorAssets.Unsaved(HideFlags.DontSave) && InnerColorAssets.Unsaved(HideFlags.HideAndDontSave) &&
                !InnerColorAssets.Unsaved(HideFlags.None) && !InnerColorAssets.Unsaved(HideFlags.HideInHierarchy),
                "Preview proxies that are never saved must not keep generated files");
            var go = new GameObject("TestAvatar") { scene = new UnityEngine.SceneManagement.Scene { validForTests = true, isLoaded = true } };
            var avatar = go.AddComponent<VRCAvatarDescriptor>();
            var hair = go.AddComponent<SkinnedMeshRenderer>();
            var other = go.AddComponent<SkinnedMeshRenderer>();
            renderers.Add(hair); renderers.Add(other);
            var source = new Material(new Shader { name = "lilToonMulti" }) { name = "Hair" };
            source.SetFloat("_lilToonVersion", 1);
            source.SetColor("_Color", new Color(0.3f, 0.4f, 0.5f, 0.4f));
            source.SetVector("_MainTexHSVG", new Vector4(0.2f, 0.8f, 0.7f, 1.2f));
            foreach (var name in InnerColorFeature.Floats) source.SetFloat(name, 0.25f);
            foreach (var name in InnerColorFeature.Vectors) source.SetVector(name, new Vector4(1, 2, 3, 4));
            source.SetColor("_Color2nd", new Color(0.1f, 0.2f, 0.3f));
            var oldTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            Add(oldTexture, "Assets/Purchased/old.png");
            source.SetTexture("_Main2ndTex", oldTexture); source.SetTexture("_Main2ndBlendMask", oldTexture);
            source.SetTextureScale("_Main2ndTex", new Vector2(2, 3));
            source.SetTextureOffset("_Main2ndTex", new Vector2(0.4f, 0.5f));
            source.EnableKeyword("_SUNDISK_NONE");
            Add(source, "Assets/Purchased/Hair.mat");
            var originalMesh = new Mesh { name = "Hair", subMeshCount = 2, blendShapeCount = 3,
                vertices = new[] { Vector3.zero, Vector3.up, Vector3.forward, Vector3.one }, bindposes = new Matrix4x4[4] };
            originalMesh.SetTriangles(new[] { 0, 1, 2, 1, 2, 3 }, 0);
            originalMesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            Add(originalMesh, "Assets/Purchased/Hair.asset");
            var purchasedBytes = File.ReadAllBytes("Assets/Purchased/Hair.asset");
            var purchasedMatBytes = File.ReadAllBytes("Assets/Purchased/Hair.mat");
            hair.sharedMesh = originalMesh; other.sharedMesh = originalMesh;
            hair.sharedMaterials = new[] { source, source }; other.sharedMaterials = new[] { source, source };
            var folder = WorkFolders.ForAvatar(go);
            Directory.CreateDirectory(WorkFolders.Backups(go));
            Directory.CreateDirectory(WorkFolders.Materials(go));
            var feature = new InnerColorFeature();
            typeof(InnerColorFeature).GetField("_status", Private).SetValue(feature, new Label());
            var context = new FeatureContext { Avatar = avatar, Backup = new BackupService(), FeatureId = "innerColor" };
            var journal = InnerColorAssetUndo.Begin(avatar);
            var state = InnerColorState.Load(avatar, true);
            Check(AssetDatabase.GetAssetPath(state) == folder + "/Backups/InnerColorState.asset", "State must live in the avatar Backups folder");
            var surface = new InnerColorFeature.Surface { renderer = hair, original = originalMesh,
                materials = new[] { source, source }, slot = 0,
                split = new InnerColorTriangles.Split { outer = new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 } }, inner = new[] { 1, 2, 3 } } };
            feature.ApplySurface(avatar, surface, state, journal, "test");
            var first = state.data.meshes.Single();
            var firstMesh = hair.sharedMesh;
            var firstMaterial = hair.sharedMaterials[2];
            Check(first.originalMesh.Load<Mesh>() == originalMesh && first.originalMaterials.Length == 2, "State must retain original mesh and all material slots");
            Check(firstMesh != originalMesh && firstMesh.subMeshCount == 3 && hair.sharedMaterials.Length == 3, "Applying must add exactly one submesh and material slot");
            Check(firstMesh.GetTriangles(0).SequenceEqual(new[] { 0, 1, 2 }) && firstMesh.GetTriangles(1).SequenceEqual(originalMesh.GetTriangles(1)) &&
                firstMesh.GetTriangles(2).SequenceEqual(new[] { 1, 2, 3 }), "Only selected triangles may move to the appended submesh");
            Check(firstMesh.blendShapeCount == 3 && firstMesh.bindposes.Length == 4 && firstMesh.vertices.SequenceEqual(originalMesh.vertices), "Cloning must retain the mesh data used for skinning and blend shapes");
            Check(other.sharedMesh == originalMesh && other.sharedMaterials.Length == 2 && hair.sharedMaterials[0] == source, "Other hair and outer material assignments must remain unchanged");
            Check(firstMaterial.GetVector("_MainTexHSVG").y == 0 && firstMaterial.GetVector("_MainTexHSVG").z == 1 && firstMaterial.GetVector("_MainTexHSVG").w == 1,
                "lilToon must remove texture saturation and keep shading");
            Check(firstMaterial.GetColor("_Color").r == 1 && firstMaterial.GetColor("_Color").a == 0.4f && firstMaterial.IsKeywordEnabled("EFFECT_HUE_VARIATION"),
                "Tint must preserve transparency and enable tone correction on Multi");
            Check(!Directory.Exists(folder + "/Textures"), "Face mode must not generate mask textures");
            // 分類の接続部分も確認する。焼いた頂点は変わっていても、三角形は元メッシュから読む。
            var animator = go.AddComponent<Animator>(); animator.isHuman = true;
            animator.BoneForTests = bone => new Transform { position = new Vector3(0, 1, 0) };
            go.activeInHierarchy = true; go.transform.up = Vector3.up; hair.enabled = true;
            EditorApplication.timeSinceStartup = 10; AvatarMeasure.Forget();
            var usedScale = true;
            SkinnedMeshRenderer.BakeForTests = (renderer, mesh, scale) =>
            {
                usedScale &= scale;
                mesh.vertices = renderer.sharedMesh.vertices.Select(v => v + new Vector3(-10, 0, 0)).ToArray();
            };
            var baked = (List<InnerColorFeature.Surface>)typeof(InnerColorFeature).GetMethod("Bake", Private)
                .Invoke(feature, new object[] { avatar, state });
            Check(usedScale && baked.Count == 1 && baked[0].original == originalMesh && baked[0].materials.Length == 2,
                "Bake must use the current pose with scale while resolving the pre-split mesh and materials");
            Check(baked[0].split.inner.SequenceEqual(new[] { 0, 1, 2 }) && baked[0].split.outer.Length == 2 &&
                baked[0].split.inner.Length + baked[0].split.outer.Sum(t => t.Length) == 9 && originalMesh.uv == null,
                "Current baked positions must determine each original face exactly once without requiring UVs");
            SkinnedMeshRenderer.BakeForTests = null;
            journal.Commit("test");
            var firstGuid = AssetDatabase.AssetPathToGUID(first.meshPath);
            Check(first.meshPath == folder + "/Meshes/TestAvatar_InnerColor.asset" &&
                first.materialPath == folder + "/Materials/Hair_InnerColor.mat", "Generated names must be fixed and contain no key");
            // 調整を 3 回行い、ファイルとインスタンスを再利用する。値の Undo 登録は変更前かも確認する。
            for (var adjustment = 0; adjustment < 3; adjustment++)
            {
                var nextJournal = InnerColorAssetUndo.Begin(avatar);
                RestoreMeshes(avatar, state);
                Check(hair.sharedMesh == originalMesh && hair.sharedMaterials.SequenceEqual(new[] { source, source }),
                    "Before adjustment the exact original assignments must be available");
                state.data = new InnerColorState.Data();
                var oldMesh = CopyMesh(firstMesh);
                var oldMaterial = new Material(firstMaterial);
                Mesh undoMesh = null;
                Material undoMaterial = null;
                Undo.CompleteRecordForTests = value => { if (ReferenceEquals(value, firstMesh)) undoMesh = CopyMesh((Mesh)value); };
                Undo.RecordForTests = value => { if (ReferenceEquals(value, firstMaterial)) undoMaterial = new Material((Material)value); };
                typeof(InnerColorFeature).GetField("_color", Private).SetValue(feature, new Color(0.2f * adjustment, 0.4f, 0.6f));
                typeof(InnerColorFeature).GetField("_brightness", Private).SetValue(feature, adjustment + 2f);
                surface.split = new InnerColorTriangles.Split { outer = new[] { new[] { 1, 2, 3 }, new[] { 0, 2, 3 } }, inner = new[] { 0, 1, 2 } };
                feature.ApplySurface(avatar, surface, state, nextJournal, "test");
                Undo.CompleteRecordForTests = null; Undo.RecordForTests = null;
                Check(hair.sharedMesh == firstMesh && hair.sharedMaterials[2] == firstMaterial &&
                    state.data.meshes.Single().meshPath == first.meshPath && state.data.meshes.Single().materialPath == first.materialPath,
                    "Every adjustment must reuse the same mesh/material instances and paths");
                Check(undoMesh != null && undoMesh.GetTriangles(2).SequenceEqual(oldMesh.GetTriangles(2)) &&
                    undoMaterial != null && undoMaterial.GetColor("_Color").r == oldMaterial.GetColor("_Color").r,
                    "Complete mesh Undo and material Undo must capture the previous values before mutation");
                // (float) で丸める。丸めないと、実行環境によっては右辺が float より高い精度のまま比べられる（Windows の Mono）。
                Check(firstMesh.GetTriangles(2).SequenceEqual(new[] { 0, 1, 2 }) && firstMaterial.GetColor("_Color").r == (float)(0.2f * adjustment) &&
                    firstMaterial.GetVector("_MainTexHSVG").w == (float)(1f / (adjustment + 2)), "Adjustment must update triangles, tint and brightness in place");
                var adjustedMesh = CopyMesh(firstMesh); var adjustedMaterial = new Material(firstMaterial);
                nextJournal.Commit("test");
                var files = (IList)typeof(InnerColorAssetUndo).GetField("oldFiles", Private).GetValue(nextJournal);
                Check(files.Count == 0 && !(bool)typeof(InnerColorAssetUndo).GetField("applied", Private).GetValue(nextJournal),
                    "Adjustment must not record existing files or add a file replay to Undo");
                // ネイティブ Undo の代わりに、API に渡された時点の値を戻す。Undo 通知で上書きされないことを調べる。
                EditorUtility.CopySerialized(undoMesh, firstMesh); EditorUtility.CopySerialized(undoMaterial, firstMaterial);
                Undo.ReplayForTests();
                Check(firstMesh.GetTriangles(2).SequenceEqual(oldMesh.GetTriangles(2)) && firstMaterial.GetColor("_Color").r == oldMaterial.GetColor("_Color").r,
                    "Undo notification must leave native-restored values intact");
                EditorUtility.CopySerialized(adjustedMesh, firstMesh); EditorUtility.CopySerialized(adjustedMaterial, firstMaterial);
                Undo.ReplayForTests();
                Check(Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 1 &&
                    Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 1,
                    "Apply, three adjustments and native Undo/Redo must not grow the generated file count");
            }
            context.Backup.BeginEdit(avatar, "innerColor");
            context.Backup.CompletePending();
            var backup = assets.Values.OfType<BackupSnapshot>().Last();
            Check(backup.renderers[0].hasMesh && backup.renderers[0].mesh == hair.sharedMesh && backup.renderers[1].rendererIndex == 1,
                "History must save mesh references and distinguish renderers on the same object");
            hair.sharedMesh = originalMesh;
            typeof(BackupService).GetMethod("Apply", Private).Invoke(null, new object[] { avatar, backup });
            Check(hair.sharedMesh == firstMesh, "History restore must apply an existing mesh even when materials have not changed");
            // 別の未保存アバター、保存済み Prefab、他のマテリアルの参照を守る。
            other.sharedMesh = firstMesh;
            var protectedJournal = InnerColorAssetUndo.Begin(avatar);
            InnerColorAssets.Cleanup(new HashSet<string> { first.meshPath }, protectedJournal);
            Check(File.Exists(first.meshPath), "Another scene renderer must protect a generated mesh");
            other.sharedMesh = originalMesh;
            var otherPrefab = folder + "/Other.prefab";
            Add(new GameObject("SavedAvatar"), otherPrefab);
            dependencies[otherPrefab] = new[] { first.meshPath, first.materialPath };
            RestoreMeshes(avatar, state);
            InnerColorAssets.Cleanup(new HashSet<string> { first.meshPath, first.materialPath }, protectedJournal);
            Check(File.Exists(first.meshPath) && File.Exists(first.materialPath), "Saved avatar dependencies must protect mesh and material");
            dependencies.Remove(otherPrefab);
            var linkedMaterial = "Assets/HandEdited/Linked.mat";
            Add(new Material(source), linkedMaterial);
            dependencies[linkedMaterial] = new[] { first.materialPath };
            InnerColorAssets.Cleanup(new HashSet<string> { first.materialPath }, protectedJournal);
            Check(File.Exists(first.materialPath), "Another material outside the tool folder must protect a generated material");
            dependencies.Remove(linkedMaterial);
            // 旧版のキー付き生成物も、台帳から外れていても片付ける。
            var legacyMesh = folder + "/Meshes/Hair_00aebcffc2_InnerColor.asset";
            var legacyMaterial = folder + "/Materials/Hair_00aebcffc2_InnerColor.mat";
            Add(CopyMesh(firstMesh), legacyMesh); InnerColorAssets.Mark(legacyMesh, "old-key");
            Add(new Material(firstMaterial), legacyMaterial); InnerColorAssets.Mark(legacyMaterial, "old-key");
            hair.sharedMesh = firstMesh; hair.sharedMaterials = new[] { source, source, firstMaterial };
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            var resetJournal = transient.OfType<InnerColorAssetUndo>().Last();
            Check(hair.sharedMesh == originalMesh && hair.sharedMaterials.Length == 2 &&
                Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 0 &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 0,
                "Apply, three adjustments and reset must leave zero inner-color files, including old keyed files and history-only references");
            var refreshedAfterImport = false;
            Action refresh = () => refreshedAfterImport = AssetDatabase.GetAssetPath(hair.sharedMesh) == first.meshPath &&
                InnerColorState.Load(avatar).data.meshes.Count == 1;
            InnerColorAssetUndo.Replayed += refresh;
            Replay(resetJournal, false);
            InnerColorAssetUndo.Replayed -= refresh;
            Check(refreshedAfterImport, "UI refresh must follow file import and state/renderer reference restoration");
            Check(AssetDatabase.GetAssetPath(hair.sharedMesh) == first.meshPath && hair.sharedMaterials.Length == 3 &&
                hair.sharedMaterials[2] != null && File.Exists(first.meshPath) && InnerColorState.Load(avatar).data.meshes.Count == 1,
                "Undo reset must reconnect freshly imported mesh and material with state");
            Check(AssetDatabase.AssetPathToGUID(first.meshPath) == firstGuid && hair.sharedMesh.GetTriangles(2).SequenceEqual(new[] { 0, 1, 2 }) &&
                hair.sharedMaterials[2].GetColor("_Color").r == 0.4f && File.Exists(legacyMesh) && File.Exists(legacyMaterial),
                "Undo reset must retain GUID, adjusted triangles/tint and the old keyed files");
            Replay(resetJournal, true);
            Check(hair.sharedMesh == originalMesh && hair.sharedMaterials.Length == 2 && !File.Exists(first.meshPath) && !File.Exists(first.materialPath),
                "Redo reset must restore originals and delete generated files again");
            // 履歴側の参照は Unity では Missing になる。欠損を含む復元は元の髪へ戻す。
            backup.renderers[0].mesh = null; backup.renderers[0].materials = new[] { source, source, (Material)null };
            typeof(BackupService).GetMethod("RestoreExtras", Private).Invoke(null, new object[] { avatar, backup });
            typeof(BackupService).GetMethod("Apply", Private).Invoke(null, new object[] { avatar, backup });
            Check(hair.sharedMesh == originalMesh && hair.sharedMaterials.SequenceEqual(new[] { source, source }) && state.data.meshes.Count == 0,
                "History referencing deleted inner-color files must restore the original hair and remove stale ledger entries");
            Check(!File.Exists(first.meshPath) && !File.Exists(first.materialPath), "History fallback must not regenerate deleted files");
            // 画面の反映処理を通し、同名の髪 2 つと共有マテリアルでも増えないことを確認する。
            typeof(InnerColorFeature).GetField("_avatar", Private).SetValue(feature, avatar);
            other.enabled = true;
            SkinnedMeshRenderer.BakeForTests = (renderer, mesh, scale) => mesh.vertices = renderer.sharedMesh.vertices.ToArray();
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            var createJournal = transient.OfType<InnerColorAssetUndo>().Last();
            Replay(createJournal, false);
            Check(hair.sharedMesh == originalMesh && other.sharedMesh == originalMesh && state.data.meshes.Count == 0 &&
                Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 0 &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 0,
                "Undo initial application must restore originals and remove newly created files");
            Replay(createJournal, true);
            Check(state.data.meshes.Count == 2 && hair.sharedMaterials[2] != null && other.sharedMaterials[2] != null,
                "Redo initial application must recreate files and reconnect both hair renderers");
            var sharedMaterial = hair.sharedMaterials[2];
            var sharedMesh = hair.sharedMesh;
            var otherMesh = other.sharedMesh;
            Check(state.data.meshes.Count == 2 && sharedMesh != otherMesh && sharedMaterial == other.sharedMaterials[2],
                "Two same-name hair renderers must have separate meshes and share one material from the same source");
            var queriesBeforeAdjustment = referenceQueries;
            var importsBeforeAdjustment = imports;
            for (var adjustment = 0; adjustment < 3; adjustment++)
            {
                typeof(InnerColorFeature).GetField("_range", Private).SetValue(feature, 25f * adjustment);
                typeof(InnerColorFeature).GetField("_brightness", Private).SetValue(feature, 2f + adjustment);
                typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
                Check(state.data.meshes.Count == 2 && hair.sharedMesh == sharedMesh && other.sharedMesh == otherMesh &&
                    hair.sharedMaterials[2] == sharedMaterial && other.sharedMaterials[2] == sharedMaterial &&
                    Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 2 &&
                    Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 1,
                    "The actual Preview flow must keep one mesh per hair and one shared material through three adjustments");
            }
            Check(referenceQueries == queriesBeforeAdjustment && imports == importsBeforeAdjustment,
                "Routine adjustments must neither reimport files nor rescan all references");
            // 同名の一方を外した後も、残った髪を空いたファイル名へ移して作り直さない。
            var excluded = (HashSet<SkinnedMeshRenderer>)typeof(InnerColorFeature).GetField("_excluded", Private).GetValue(feature);
            excluded.Add(hair);
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            Check(hair.sharedMesh == originalMesh && other.sharedMesh == otherMesh && other.sharedMaterials[2] == sharedMaterial &&
                Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 1 &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 1,
                "Removing a same-name hair must not recreate or rename the remaining generated mesh");
            excluded.Remove(hair);
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            Check(other.sharedMesh == otherMesh && state.data.meshes.Count == 2,
                "Re-enabling the other hair must keep existing generated instances");
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            Check(hair.sharedMesh == originalMesh && other.sharedMesh == originalMesh &&
                hair.sharedMaterials.SequenceEqual(new[] { source, source }) && other.sharedMaterials.SequenceEqual(new[] { source, source }) &&
                Directory.GetFiles(folder + "/Meshes", "*_InnerColor.asset").Length == 0 &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 0,
                "Actual Preview, three adjustments and Reset must restore both hair renderers and leave zero files");
            // 色変え（このアバター用の同名の複製へ差し替え）の後に調整・元に戻すをしても、色変えを消さない。
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            var innerBeforeRecolor = hair.sharedMaterials[2];
            var innerPathBeforeRecolor = AssetDatabase.GetAssetPath(innerBeforeRecolor);
            var recolored = new Material(source) { name = "Hair" };
            recolored.SetVector("_MainTexHSVG", new Vector4(0.5f, 1, 1, 1));
            Add(recolored, folder + "/Materials/Hair.mat");
            foreach (var r in new[] { hair, other })
                r.sharedMaterials = new[] { recolored, recolored, r.sharedMaterials[2] };
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            Check(hair.sharedMaterials.Length == 3 && hair.sharedMaterials[0] == recolored && hair.sharedMaterials[1] == recolored &&
                other.sharedMaterials[0] == recolored && hair.sharedMaterials[2] == innerBeforeRecolor &&
                AssetDatabase.GetAssetPath(hair.sharedMaterials[2]) == innerPathBeforeRecolor &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 1 &&
                state.data.meshes.All(m => m.originalMaterials[0].Load<Material>() == recolored),
                "Adjusting after a recolor must keep the recolored copy and reuse the inner-color material file");
            Check(innerBeforeRecolor.GetVector("_MainTexHSVG").y == 0, "The inner-color material must stay desaturated");
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            Check(hair.sharedMesh == originalMesh && hair.sharedMaterials.SequenceEqual(new[] { recolored, recolored }) &&
                other.sharedMaterials.SequenceEqual(new[] { recolored, recolored }) && File.Exists(folder + "/Materials/Hair.mat") &&
                Directory.GetFiles(folder + "/Materials", "*_InnerColor.mat").Length == 0,
                "Reset after a recolor must keep the recolored copy and remove only inner-color files");
            // プレビュー用の複製が古い参照を一時的に持っていても、少し後の片付け直しで消え、Ctrl+Z では戻る。
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            var proxyInner = hair.sharedMaterials[2];
            var proxyInnerPath = AssetDatabase.GetAssetPath(proxyInner);
            var proxyObject = new GameObject("Proxy") { scene = new UnityEngine.SceneManagement.Scene { validForTests = true, isLoaded = true } };
            var proxy = proxyObject.AddComponent<SkinnedMeshRenderer>();
            proxy.sharedMaterials = new[] { proxyInner };
            renderers.Add(proxy);
            EditorApplication.delayCall = null;
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            Check(File.Exists(proxyInnerPath) && EditorApplication.delayCall != null && hair.sharedMaterials.Length == 2,
                "A generated material still referenced by a renderer must be kept and retried later");
            proxy.sharedMaterials = new Material[0];
            var delayed = EditorApplication.delayCall; EditorApplication.delayCall = null; delayed();
            Check(!File.Exists(proxyInnerPath), "The deferred retry must delete the file once the stale reference is gone");
            var retryJournal = transient.OfType<InnerColorAssetUndo>().Last();
            Replay(retryJournal, false);
            Check(File.Exists(proxyInnerPath), "Undo must restore the file deleted by the deferred retry");
            Replay(retryJournal, true);
            Check(!File.Exists(proxyInnerPath), "Redo must delete the file again");
            // 参照が戻っていれば、片付け直しでも消さない。
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            proxyInner = hair.sharedMaterials[2]; proxyInnerPath = AssetDatabase.GetAssetPath(proxyInner);
            proxy.sharedMaterials = new[] { proxyInner };
            EditorApplication.delayCall = null;
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            delayed = EditorApplication.delayCall; EditorApplication.delayCall = null; delayed();
            Check(File.Exists(proxyInnerPath) && EditorApplication.update != null, "The retry must re-check references and keep used files");
            EditorApplication.update = null;
            // Ctrl+Z の後（まとまりの番号は変わらない）は、片付け直しで消さない・記録を足さない。
            typeof(InnerColorFeature).GetMethod("Preview", Private).Invoke(feature, new object[] { context });
            proxyInner = hair.sharedMaterials[2]; proxyInnerPath = AssetDatabase.GetAssetPath(proxyInner);
            proxy.sharedMaterials = new[] { proxyInner };
            EditorApplication.delayCall = null;
            typeof(InnerColorFeature).GetMethod("Reset", Private).Invoke(feature, new object[] { context });
            Check(File.Exists(proxyInnerPath) && EditorApplication.delayCall != null, "The test schedules a retry");
            proxy.sharedMaterials = new Material[0];
            var journalsBefore = transient.OfType<InnerColorAssetUndo>().Count();
            Undo.ReplayForTests();
            delayed = EditorApplication.delayCall; EditorApplication.delayCall = null; delayed();
            Check(File.Exists(proxyInnerPath) && EditorApplication.update == null &&
                  transient.OfType<InnerColorAssetUndo>().Count() == journalsBefore,
                "An Undo/Redo after the reset cancels the pending retry");
            proxy.sharedMaterials = new Material[0];
            renderers.Remove(proxy);
            InnerColorAssets.Cleanup(new HashSet<string> { proxyInnerPath }, InnerColorAssetUndo.Begin(avatar));
            SkinnedMeshRenderer.BakeForTests = null;
            // 色の明るさは暗い髪を補正し、非 lilToon では色だけにとどめる。
            var bright = new Material(source);
            InnerColorFeature.ConfigureMaterial(bright, Color.white, 4);
            Check(bright.GetVector("_MainTexHSVG").w == 0.25f, "Increasing brightness must lower gamma for dark textures");
            InnerColorFeature.ConfigureMaterial(bright, new Color(0, 0, 0), 0.25f);
            Check(bright.GetVector("_MainTexHSVG").w == 4 && bright.GetColor("_Color").r == 0, "Darkening and black presets must remain available");
            var generic = new Material((Shader)null); generic.SetColor("_Color", new Color(1, 1, 1, 0.7f));
            generic.SetVector("_MainTexHSVG", new Vector4(1, 2, 3, 4));
            InnerColorFeature.ConfigureMaterial(generic, new Color(0.2f, 0.3f, 0.4f), 4);
            Check(generic.GetVector("_MainTexHSVG").y == 2 && generic.GetColor("_Color").r == 0.2f && generic.GetColor("_Color").a == 0.7f,
                "Other shaders must receive only the selected color with original alpha");
            // 旧方式の値・画像・キーワード・元の割り当ては引き続き復元する。
            AssetDatabase.DeleteAsset(InnerColorState.PathFor(avatar));
            var oldState = new InnerColorState(); Add(oldState, folder + "/InnerColorState.asset");
            var oldCopy = new Material(source); var legacy = folder + "/Materials/Before.mat";
            Add(oldCopy, folder + "/Materials/Legacy.mat"); Add(new Material(source), legacy);
            oldCopy.SetFloat("_UseMain2ndTex", 1); oldCopy.DisableKeyword("_SUNDISK_NONE");
            oldCopy.SetTexture("_Main2ndTex", null);
            hair.sharedMaterials = new[] { oldCopy, source };
            oldState.data.entries.Add(new InnerColorState.Entry { materialPath = folder + "/Materials/Legacy.mat", originalPath = legacy,
                assignments = new List<InnerColorState.Assignment> { new InnerColorState.Assignment { rendererPath = "", rendererIndex = 0,
                    slot = 0, original = InnerColorState.AssetRef.Of(source) } } });
            oldState.data.meshes = null;
            var migrated = InnerColorState.Load(avatar);
            Check(migrated.data.meshes != null && migrated.data.entries[0].before != null && File.Exists(folder + "/InnerColorState.asset") && !File.Exists(InnerColorState.PathFor(avatar)),
                "Reading legacy state must preserve its file location and normalize missing fields");
            Restore(avatar, migrated.data.entries[0]);
            Check(hair.sharedMaterials[0] == source && oldCopy.GetFloat("_UseMain2ndTex") == 0.25f && oldCopy.IsKeywordEnabled("_SUNDISK_NONE") &&
                oldCopy.GetTexture("_Main2ndTex") == oldTexture && oldCopy.GetTextureScale("_Main2ndTex").y == 3,
                "Legacy reset must restore original slots and exact second-color properties");
            Check(File.ReadAllBytes("Assets/Purchased/Hair.asset").SequenceEqual(purchasedBytes) && originalMesh.subMeshCount == 2 &&
                originalMesh.GetTriangles(0).Length == 6 && File.ReadAllBytes("Assets/Purchased/Hair.mat").SequenceEqual(purchasedMatBytes) &&
                source.GetVector("_MainTexHSVG").y == 0.8f && source.GetColor("_Color").r == 0.3f,
                "Purchased mesh and material must remain unchanged in memory and on disk");
        }
    }
}
