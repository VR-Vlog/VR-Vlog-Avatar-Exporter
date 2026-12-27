using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace VRVlog.LilToonExporter.LanTransfer.Tests
{
    public class TransferReviewTests
    {
        [Test]
        public void OnlyManualReviewUsesSelection()
        {
            var a = new GameObject("A");
            var b = new GameObject("B");
            try
            {
                var both = new[] { a, b };
                var restored = new[] { b };
                Assert.AreSame(a, TransferReview.ReviewTarget("manual", new[] { a }, Array.Empty<GameObject>()));
                Assert.AreSame(b, TransferReview.ReviewTarget("manual", both, restored));
                Assert.IsNull(TransferReview.ReviewTarget("startup", both, restored));
            }
            finally { UnityEngine.Object.DestroyImmediate(a); UnityEngine.Object.DestroyImmediate(b); }
        }

        [Test]
        public void OneMuseMenuWithShortcut()
        {
            var items = typeof(TransferReview).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SelectMany(method => method.GetCustomAttributes<MenuItem>()).Where(item => !item.validate)
                .Select(item => item.menuItem).ToArray();
            CollectionAssert.AreEqual(new[] { "VR Vlog/転送準備をチェック（Muse用） %#&j" }, items);
        }

        [Test]
        public void ManualMenuRejectsEmptySceneAndReplacesOldSuccess()
        {
            var path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Library", "VRVlogTransfer.json");
            var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var scene = string.IsNullOrEmpty(active.path) ? active : UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Additive);
            try
            {
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);
                var old = new TransferReview.Report { status = "ready_for_review", source = "prepare_once", formOpen = true };
                TransferReview.Save(Path.GetDirectoryName(path), old);
                Assert.IsTrue(EditorApplication.ExecuteMenuItem(TransferReview.Menu));
                var result = JsonUtility.FromJson<TransferReview.Report>(File.ReadAllText(path));
                Assert.AreEqual("manual", result.source);
                Assert.AreNotEqual(old.run, result.run);
                Assert.AreEqual("no_avatar", result.status);
                Assert.IsFalse(result.formOpen);
                Assert.IsNotEmpty(result.checkedUtc);
            }
            finally
            {
                if (scene != active)
                {
                    UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);
                    UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
                }
                if (original == null) File.Delete(path);
                else File.WriteAllBytes(path, original);
            }
        }

        [Test]
        public void LauncherRejectsUnsavedOrAdditionalUserScenes()
        {
            var original = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            // Batch EditMode normally starts with an untitled scene. Unity prohibits
            // additive opens there. Never save a user's scene to make the test possible.
            if (string.IsNullOrEmpty(original.path))
            {
                Assert.IsFalse(TransferReview.SingleUserScene(original));
                return;
            }
            var extra = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Additive);
            try
            {
                Assert.IsFalse(TransferReview.SingleUserScene(extra));
                Assert.IsFalse(TransferReview.SingleUserScene(original));
            }
            finally { UnityEditor.SceneManagement.EditorSceneManager.CloseScene(extra, true); }
        }

        [Test]
        public void AutoReviewRequiresOneExplicitValidRun()
        {
            const string flag = "-vrvlogTransferReview=";
            var id = Guid.NewGuid().ToString("N");
            Assert.IsNull(TransferReview.RequestedRun(new[] { "-projectPath", "test" }));
            Assert.IsNull(TransferReview.RequestedRun(new[] { flag }));
            Assert.IsNull(TransferReview.RequestedRun(new[] { flag + Guid.Empty.ToString("N") }));
            Assert.IsNull(TransferReview.RequestedRun(new[] { flag + id + " -quit" }));
            Assert.IsNull(TransferReview.RequestedRun(new[] { flag + id, flag + id }));
            Assert.AreEqual(id, TransferReview.RequestedRun(new[] { "Unity", flag + id.ToUpperInvariant() }));
        }

        [Test]
        public void ReuseOnlyUntouchedEmptyQuickWindowBeforeOpening()
        {
            var window = ScriptableObject.CreateInstance<AppTransferWindow>();
            var target = new GameObject("Requested");
            var other = new GameObject("Other");
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var p = (AppTransferPanel)typeof(AppTransferWindow).GetField("panel", flags).GetValue(window);
                void Set(string field, object value) => typeof(AppTransferPanel).GetField(field, flags).SetValue(p, value);
                Set("avatarName", "Name persisted in the layout");
                Assert.IsTrue(p.CanReview(target, true));
                Assert.IsFalse(p.CanReview(target, false));
                Assert.IsFalse(p.CanReview(null, true));
                foreach (var field in new[] { "consented", "embedded", "detailed" })
                {
                    Set(field, true);
                    Assert.IsFalse(p.CanReview(target, true), field);
                    Set(field, false);
                }
                Set("avatar", other);
                Assert.IsFalse(p.CanReview(target, true));
                Assert.IsTrue(p.CanReview(other, false));
                Set("avatar", null);
                var api = new AppTransferExport();
                Set("exporter", api);
                Set("exporterResolved", true);
                Set("initialTerms", api.TermsKey());
                Assert.IsTrue(p.CanReview(target, true));
                Set("initialTerms", "Different author or terms");
                Assert.IsFalse(p.CanReview(target, true));
                Set("initialTerms", api.TermsKey());
                Set("unboundOnEnable", false);
                Assert.IsFalse(p.CanReview(target, true));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void SelectSingleOrExplicitRootOnly()
        {
            var first = new GameObject("First");
            var second = new GameObject("Second");
            var child = new GameObject("Child");
            child.transform.parent = second.transform;
            try
            {
                var none = Array.Empty<GameObject>();
                var both = new[] { first, second };
                Assert.IsNull(TransferReview.Choose(none, none));
                Assert.AreSame(first, TransferReview.Choose(new[] { first }, none));
                Assert.IsNull(TransferReview.Choose(both, none));
                Assert.IsNull(TransferReview.Choose(both, both));
                Assert.AreSame(second, TransferReview.Choose(both, new[] { child }));
                second.AddComponent<Animator>();
                second.SetActive(false);
                Assert.IsNull(TransferReview.Choose(new[] { first }, new[] { child }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void SnapshotHasOnlyChecksAndANewRun()
        {
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            var file = Path.Combine(root.FullName, "VRVlogTransfer.json");
            try
            {
                var previous = new TransferReview.Report { status = "ready_for_review" };
                TransferReview.Save(root.FullName, previous);
                TransferReview.Save(root.FullName, new TransferReview.Report { status = "interrupted" });
                var actual = JsonUtility.FromJson<TransferReview.Report>(File.ReadAllText(file));
                Assert.AreEqual("interrupted", actual.status);
                Assert.AreNotEqual(previous.run, actual.run);
                Assert.IsTrue(Guid.TryParseExact(actual.run, "N", out _));
                Assert.AreEqual(1, root.GetFiles().Length);
                CollectionAssert.AreEquivalent(new[] { "schema", "run", "source", "version", "status", "checkedUtc",
                    "formOpen", "authorOK", "nameOK", "defaults", "fields" },
                    typeof(TransferReview.Report).GetFields().Select(f => f.Name).ToArray());
            }
            finally { File.Delete(file); root.Delete(); }
        }

        [Test]
        public void EachTermIndependentlyChangesTheVerdict()
        {
            var api = new AppTransferExport();
            var license = typeof(AppTransferExport).GetProperty("license", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(api);
            Assert.AreEqual(12, api.CountTransferTerms(out var initial));
            Assert.IsTrue(initial);
            foreach (var field in license.GetType().GetFields())
            {
                var old = field.GetValue(license);
                object changed = field.FieldType == typeof(string) ? (object)"test" :
                    field.FieldType == typeof(bool) ? (object)true :
                    Enum.GetValues(field.FieldType).Cast<object>().First(x => !Equals(x, old));
                field.SetValue(license, changed);
                api.CountTransferTerms(out var match);
                Assert.IsFalse(match, field.Name);
                field.SetValue(license, old);
            }
        }
    }
}
