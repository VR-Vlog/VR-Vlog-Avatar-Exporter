using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace VRVlog.LilToonExporter.Tests
{
    public class ExporterUpdateNoticeTests
    {
        [TestCase("2.0.2", "2.0.1", true)]
        [TestCase("2.0.1", "2.0.2", false)]
        [TestCase("2.0.2", "2.0.2", false)]
        [TestCase("2.10.0", "2.9.9", true)]
        [TestCase("3.0.0", "2.99.99", true)]
        [TestCase("2.0.0", "2.0.0-beta.3", true)]
        [TestCase("2.0.0-beta.3", "2.0.0", false)]
        [TestCase("2.0.0-beta.4", "2.0.0-beta.3", true)]
        [TestCase("2.0.2+build.1", "2.0.1", true)]
        [TestCase("", "2.0.1", false)]
        [TestCase("2.0.2", "", false)]
        [TestCase("2.0", "1.0.0", false)]
        [TestCase("v2.0.2", "2.0.1", false)]
        public void NewerComparesVersionNumbersNotText(string candidate, string installed, bool expected)
        {
            Assert.That(ExporterUpdateNotice.Newer(candidate, installed), Is.EqualTo(expected));
        }

        [Test]
        public void LatestReleaseSkipsPreReleasesAndOtherPackages()
        {
            const string listing = "{\"name\":\"VR Vlog\",\"packages\":{" +
                "\"com.example.other\":{\"versions\":{\"9.0.0\":{}}}," +
                "\"com.vrvlog.liltoon-vrm-exporter\":{\"versions\":{" +
                "\"1.0.0\":{\"version\":\"1.0.0\"},\"2.0.2\":{\"version\":\"2.0.2\"},\"2.0.10\":{\"version\":\"2.0.10\"}," +
                "\"2.1.0-beta.1\":{\"version\":\"2.1.0-beta.1\",\"url\":\"https://example.com/a.zip\"}}}}}";
            Assert.That(ExporterUpdateNotice.LatestRelease(listing), Is.EqualTo("2.0.10"));
        }

        [TestCase("")]
        [TestCase("not json")]
        [TestCase("{\"packages\":{}}")]
        [TestCase("{\"packages\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"versions\":{\"2.1.0-beta.1\":{}}}}}")]
        [TestCase("{\"packages\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"versions\":[\"2.0.2\"]}}}")]
        public void LatestReleaseIsEmptyWithoutARelease(string listing)
        {
            Assert.That(ExporterUpdateNotice.LatestRelease(listing), Is.EqualTo(""));
        }

        [Test]
        public void OnlyALockedPackageCountsAsManagedByVpm()
        {
            Assert.That(ExporterUpdateNotice.LockedInVpmManifest(
                "{\"dependencies\":{},\"locked\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"version\":\"2.0.1\",\"dependencies\":{}}}}"), Is.True);
            // A ZIP in Packages leaves the manifest without it; a project without VPM has no manifest.
            Assert.That(ExporterUpdateNotice.LockedInVpmManifest("{\"dependencies\":{},\"locked\":{\"com.vrchat.base\":{\"version\":\"3.7.0\"}}}"), Is.False);
            Assert.That(ExporterUpdateNotice.LockedInVpmManifest("{\"dependencies\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"version\":\"2.0.1\"}}}"), Is.False);
            Assert.That(ExporterUpdateNotice.LockedInVpmManifest("{"), Is.False);
        }

        [Test]
        public void StepsOpenTheSectionForTheWayOfInstalling()
        {
            Assert.That(ExporterUpdateNotice.StepsUrl("ja", true), Does.EndWith("/blob/main/README.md#vcc%E3%81%8Balcom%E3%81%A7%E5%85%A5%E3%82%8C%E3%81%9F%E5%A0%B4%E5%90%88"));
            Assert.That(ExporterUpdateNotice.StepsUrl("ja", false), Does.EndWith("/blob/main/README.md#zip%E3%81%A7%E5%85%A5%E3%82%8C%E3%81%9F%E5%A0%B4%E5%90%88"));
            Assert.That(ExporterUpdateNotice.StepsUrl("en", true), Does.EndWith("/blob/main/README.en.md#installed-with-vcc-or-alcom"));
            Assert.That(ExporterUpdateNotice.StepsUrl("zh-Hans", false), Does.EndWith("/blob/main/README.en.md#installed-from-a-zip"));
        }

        [Test]
        public void JsonReadsTheShapesOfTheListing()
        {
            var parsed = ExporterUpdateNotice.Json.Parse("{\"a\":[1,-2.5e1,true,false,null],\"b\":\"\\u3042\\n\\\"x\\\"\",\"c\":{}}") as Dictionary<string, object>;
            Assert.That(parsed, Is.Not.Null);
            var list = parsed["a"] as List<object>;
            Assert.That(list, Is.EqualTo(new object[] { 1d, -25d, true, false, null }));
            Assert.That(parsed["b"], Is.EqualTo("あ\n\"x\""));
            Assert.That(parsed["c"], Is.InstanceOf<Dictionary<string, object>>());
        }

        [TestCase("{\"a\":1")]
        [TestCase("{\"a\":1} x")]
        [TestCase("[1,]")]
        [TestCase("\"\\uZZZZ\"")]
        public void JsonIsNullWhenBroken(string text)
        {
            Assert.That(ExporterUpdateNotice.Json.Parse(text), Is.Null);
        }

        // vpm-resolver removes the old version and its entries in vpm-manifest.json before the
        // download: a failed download is put back from the copy.
        [Test]
        public void RestorePutsBackThePackageAndTheManifest()
        {
            var project = MakeProject();
            try
            {
                ExporterUpdateNotice.Backup(project, "2.0.1");
                Directory.Delete(Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId, "Editor"), true);
                File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"), "{\"dependencies\":{},\"locked\":{}}");

                Assert.That(ExporterUpdateNotice.Restore(project), Is.True);

                Assert.That(File.ReadAllText(PackageFile(project, "Editor", "A.cs")), Is.EqualTo("old"));
                Assert.That(ExporterUpdateNotice.LockedVersion(project), Is.EqualTo("2.0.1"));
                Assert.That(Directory.Exists(BackupPath(project)), Is.False);
            }
            finally { Directory.Delete(project, true); }
        }

        // vpm-resolver deleted the folder and failed before it wrote anything, or it unpacked
        // part of the new version: the folder ends up as the copy, without the new files.
        [Test]
        public void RestorePutsBackAPackageThatIsGoneOrHalfReplaced()
        {
            var project = MakeProject();
            try
            {
                ExporterUpdateNotice.Backup(project, "2.0.1");
                Directory.Delete(Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId), true);

                Assert.That(ExporterUpdateNotice.Restore(project), Is.True);
                Assert.That(File.ReadAllText(PackageFile(project, "Editor", "A.cs")), Is.EqualTo("old"));

                ExporterUpdateNotice.Backup(project, "2.0.1");
                File.WriteAllText(PackageFile(project, "Editor", "A.cs"), "new");
                File.WriteAllText(PackageFile(project, "Editor", "B.cs"), "new");
                Directory.CreateDirectory(Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId, "Runtime"));

                Assert.That(ExporterUpdateNotice.Restore(project), Is.True);
                Assert.That(File.ReadAllText(PackageFile(project, "Editor", "A.cs")), Is.EqualTo("old"));
                Assert.That(File.Exists(PackageFile(project, "Editor", "B.cs")), Is.False);
                Assert.That(Directory.Exists(Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId, "Runtime")), Is.False);
            }
            finally { Directory.Delete(project, true); }
        }

        // A file held open is not written; the others are, and the copy stays in Library so
        // that a second try, or the user, can finish.
        [Test]
        public void RestoreKeepsTheCopyWhenAFileCannotBeWritten()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor) Assert.Ignore("Open files block a write only on Windows.");
            var project = MakeProject();
            try
            {
                File.WriteAllText(PackageFile(project, "Editor", "B.cs"), "old");
                ExporterUpdateNotice.Backup(project, "2.0.1");
                File.Delete(PackageFile(project, "Editor", "B.cs"));
                File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"), "{\"dependencies\":{},\"locked\":{}}");
                bool restored;
                using (new FileStream(PackageFile(project, "Editor", "A.cs"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    LogAssert.Expect(LogType.Error, new Regex("Could not put back"));
                    restored = ExporterUpdateNotice.Restore(project);
                }

                Assert.That(restored, Is.False);
                Assert.That(File.ReadAllText(PackageFile(project, "Editor", "B.cs")), Is.EqualTo("old"));
                Assert.That(ExporterUpdateNotice.LockedVersion(project), Is.EqualTo("2.0.1"));
                Assert.That(File.ReadAllText(Path.Combine(BackupPath(project), "package", "Editor", "A.cs")), Is.EqualTo("old"));

                Assert.That(ExporterUpdateNotice.Restore(project), Is.True);
                Assert.That(Directory.Exists(BackupPath(project)), Is.False);
            }
            finally { Directory.Delete(project, true); }
        }

        // After a restore that failed, the folder may be damaged: the next update keeps the copy
        // it already has instead of copying the damaged folder over it.
        [Test]
        public void BackupKeepsACopyOfTheLoadedVersion()
        {
            var project = MakeProject();
            try
            {
                ExporterUpdateNotice.Backup(project, "2.0.1");
                File.WriteAllText(PackageFile(project, "Editor", "A.cs"), "damaged");

                // The manifest is taken again: another package was added since the first copy.
                var manifest = "{\"dependencies\":{},\"locked\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"version\":\"2.0.1\"},\"com.example.other\":{\"version\":\"1.0.0\"}}}";
                File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"), manifest);
                ExporterUpdateNotice.Backup(project, "2.0.1");
                Assert.That(File.ReadAllText(Path.Combine(BackupPath(project), "package", "Editor", "A.cs")), Is.EqualTo("old"));
                Assert.That(File.ReadAllText(Path.Combine(BackupPath(project), "vpm-manifest.json")), Is.EqualTo(manifest));

                // A manifest without this version, as a failed update leaves it, is not taken.
                File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"), "{\"dependencies\":{},\"locked\":{}}");
                ExporterUpdateNotice.Backup(project, "2.0.1");
                Assert.That(File.ReadAllText(Path.Combine(BackupPath(project), "vpm-manifest.json")), Is.EqualTo(manifest));

                // A copy of another version, left from an earlier session, is replaced.
                ExporterUpdateNotice.Backup(project, "2.0.0");
                Assert.That(File.ReadAllText(Path.Combine(BackupPath(project), "package", "Editor", "A.cs")), Is.EqualTo("damaged"));
            }
            finally { Directory.Delete(project, true); }
        }

        [Test]
        public void LockedVersionReadsTheManifest()
        {
            var project = MakeProject();
            try
            {
                Assert.That(ExporterUpdateNotice.LockedVersion(project), Is.EqualTo("2.0.1"));
                File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"), "{\"locked\":{}}");
                Assert.That(ExporterUpdateNotice.LockedVersion(project), Is.EqualTo(""));
                File.Delete(Path.Combine(project, "Packages", "vpm-manifest.json"));
                Assert.That(ExporterUpdateNotice.LockedVersion(project), Is.EqualTo(""));
            }
            finally { Directory.Delete(project, true); }
        }

        [Test]
        public void DeleteBackupLeavesTheUpdatedPackage()
        {
            var project = MakeProject();
            try
            {
                ExporterUpdateNotice.Backup(project, "2.0.1");
                File.WriteAllText(PackageFile(project, "Editor", "A.cs"), "new");

                ExporterUpdateNotice.DeleteBackup(project);

                Assert.That(File.ReadAllText(PackageFile(project, "Editor", "A.cs")), Is.EqualTo("new"));
                Assert.That(Directory.Exists(BackupPath(project)), Is.False);
            }
            finally { Directory.Delete(project, true); }
        }

        // Pins the blue button's style: no overflow and the same padding above and below its text. With the skin's
        // overflow (1 in at the top, 2 out at the bottom) the colour was painted lower than the text. The style is made
        // from a skin button whose overflow and padding differ above and below, so the test does not pass merely because
        // the installed skin happens to be even.
        [Test]
        public void PrimaryButtonPaintsItsColourOnTheRectOfItsText()
        {
            var primary = BandStyle("accentButton", uneven: true);
            Assert.That(new[] { primary.overflow.left, primary.overflow.right, primary.overflow.top, primary.overflow.bottom }, Is.All.Zero);
            Assert.That(primary.padding.top, Is.EqualTo(primary.padding.bottom));
            Assert.That(primary.alignment, Is.EqualTo(TextAnchor.MiddleCenter));
        }

        // The two lines of the × cross at the centre of its rect, the same size up and down, left and right.
        [Test]
        public void CloseMarkCrossesAtTheCentreOfItsRect()
        {
            var rect = new Rect(10f, 20f, 22f, 32f);
            var mark = ExporterUpdateNotice.CloseMark(rect);
            Assert.That(mark, Has.Length.EqualTo(4));
            Assert.That((Vector2)((mark[0] + mark[1]) / 2f), Is.EqualTo(rect.center));
            Assert.That((Vector2)((mark[2] + mark[3]) / 2f), Is.EqualTo(rect.center));
            Assert.That(rect.center.y - mark[0].y, Is.EqualTo(mark[1].y - rect.center.y));
            Assert.That(mark[3].x - mark[2].x, Is.EqualTo(mark[1].y - mark[0].y));
            foreach (var end in mark) Assert.That(rect.Contains(end), Is.True);
        }

        // The filled button's style (ExporterUi.AccentButton, which the band's blue button uses) is made from the skin, which
        // can only be read in OnGUI. With uneven, it is made while the
        // skin's button has a different overflow and padding above and below; the skin and the styles are put back after.
        static GUIStyle BandStyle(string name, bool uneven = false)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Without a graphics device a window has no view, and its events do not reach OnGUI.");
            var field = typeof(ExporterUi).GetField(name, StyleFlags);
            Assert.That(field, Is.Not.Null, name);
            var window = ScriptableObject.CreateInstance<StyleWindow>();
            window.Field = field;
            window.Uneven = uneven;
            try
            {
                window.Show();
                window.SendEvent(new Event { type = EventType.Repaint });
            }
            finally { window.Close(); }
            Assert.That(window.Style, Is.Not.Null, "OnGUI did not run");
            return window.Style;
        }

        const BindingFlags StyleFlags = BindingFlags.Static | BindingFlags.NonPublic;

        class StyleWindow : EditorWindow
        {
            public FieldInfo Field;
            public bool Uneven;
            public GUIStyle Style;

            void OnGUI()
            {
                if (Style != null) return;
                var ensure = typeof(ExporterUi).GetMethod("Ensure", StyleFlags);
                var built = typeof(ExporterUi).GetField("body", StyleFlags);
                Assert.That(ensure, Is.Not.Null, "Ensure");
                Assert.That(built, Is.Not.Null, "body");
                var button = GUI.skin.button;
                var overflow = new RectOffset(button.overflow.left, button.overflow.right, button.overflow.top, button.overflow.bottom);
                var padding = new RectOffset(button.padding.left, button.padding.right, button.padding.top, button.padding.bottom);
                try
                {
                    if (Uneven)
                    {
                        // Taken from the top, so the bottom differs from it on any skin.
                        button.overflow = new RectOffset(overflow.left, overflow.right, overflow.top - 1, overflow.top + 2);
                        button.padding = new RectOffset(padding.left, padding.right, padding.top + 1, padding.top + 4);
                        built.SetValue(null, null);
                    }
                    ensure.Invoke(null, null);
                    Style = new GUIStyle((GUIStyle)Field.GetValue(null));
                }
                finally
                {
                    button.overflow = overflow;
                    button.padding = padding;
                    // Made again from the skin as it is when the band is next drawn.
                    if (Uneven) built.SetValue(null, null);
                }
            }
        }

        static string PackageFile(string project, params string[] path) =>
            Path.Combine(Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId), Path.Combine(path));

        static string BackupPath(string project) => Path.Combine(project, "Library", "VRVlogExporterUpdate");

        static string MakeProject()
        {
            var project = Path.Combine(Path.GetTempPath(), "VRVlogUpdateNoticeTests_" + System.Guid.NewGuid().ToString("N"));
            var package = Path.Combine(project, "Packages", ExporterUpdateNotice.PackageId);
            Directory.CreateDirectory(Path.Combine(package, "Editor"));
            File.WriteAllText(Path.Combine(package, "package.json"), "{\"version\":\"2.0.1\"}");
            File.WriteAllText(Path.Combine(package, "Editor", "A.cs"), "old");
            File.WriteAllText(Path.Combine(project, "Packages", "vpm-manifest.json"),
                "{\"dependencies\":{},\"locked\":{\"com.vrvlog.liltoon-vrm-exporter\":{\"version\":\"2.0.1\",\"dependencies\":{}}}}");
            return project;
        }
    }
}
