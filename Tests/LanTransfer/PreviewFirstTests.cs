using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VRVlog.LilToonExporter.Compatibility;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.LanTransfer.Tests
{
    // The prototype layout of the quick window (AppTransferPanel.PreviewFirst.cs).
    public sealed class PreviewFirstTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly List<Object> made = new List<Object>();
        private bool hadPreference, savedPreference;
        private AppTransferWindow window;

        [SetUp]
        public void KeepPreference()
        {
            hadPreference = EditorPrefs.HasKey(AppTransferWindow.PreviewFirstPreference);
            savedPreference = AppTransferWindow.PreviewFirst;
            EditorPrefs.DeleteKey(AppTransferWindow.PreviewFirstPreference);
        }

        [TearDown]
        public void Clean()
        {
            if (window != null && window.rootVisualElement.panel != null) window.Close();
            if (window != null) Object.DestroyImmediate(window);
            foreach (var item in made) if (item != null) Object.DestroyImmediate(item);
            made.Clear();
            if (hadPreference) AppTransferWindow.PreviewFirst = savedPreference;
            else EditorPrefs.DeleteKey(AppTransferWindow.PreviewFirstPreference);
        }

        // A window that is never shown: its panel builds into the window's own root.
        private AppTransferPanel Panel(GameObject avatar)
        {
            window = ScriptableObject.CreateInstance<AppTransferWindow>();
            var panel = (AppTransferPanel)typeof(AppTransferWindow).GetProperty("Panel", Instance).GetValue(window);
            panel.Build(window.rootVisualElement);
            panel.Select(avatar, true);
            return panel;
        }

        private GameObject Avatar(out Material material)
        {
            var avatar = new GameObject("vrvlog-preview-first", typeof(Animator));
            made.Add(avatar);
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = "Item_Bag";
            part.transform.SetParent(avatar.transform);
            material = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "M_Bag" };
            made.Add(material);
            part.GetComponent<Renderer>().sharedMaterial = material;
            return avatar;
        }

        private static void RequireExporter()
        {
            if (DependencyDiagnostics.Error(DependencyDiagnostics.Installed()) != null) Assert.Ignore("Requires the exporter's dependencies.");
        }

        private bool Shown(string name) => window.rootVisualElement.Q(name).style.display != DisplayStyle.None;
        private string Text(string name) => window.rootVisualElement.Q<TextElement>(name).text;

        [Test]
        public void TheCurrentLayoutStaysUntilTheOtherIsChosenAndComesBack()
        {
            var avatar = Avatar(out _);
            var panel = Panel(avatar);
            Assert.That(AppTransferWindow.PreviewFirst, Is.False);
            Assert.That(window.rootVisualElement.Q("pf-top"), Is.Null);

            AppTransferWindow.PreviewFirst = true;
            panel.Refresh();
            Assert.That(window.rootVisualElement.Q("pf-top"), Is.Not.Null);
            Assert.That(Text("pf-avatar"), Is.EqualTo(avatar.name));

            AppTransferWindow.PreviewFirst = false;
            panel.Refresh();
            Assert.That(window.rootVisualElement.Q("pf-top"), Is.Null);
            Assert.That(Text("create"), Is.EqualTo(ExporterLocalization.T(AppTransferText.Create)));
        }

        // Sizing the window while it was still being made broke opening it in this layout.
        [Test]
        public void ANewWindowOpensInTheChosenLayout()
        {
            NoGraphicsDevice.AllowErrorLogs();
            AppTransferWindow.PreviewFirst = true;
            window = ScriptableObject.CreateInstance<AppTransferWindow>();
            window.Show();
            try
            {
                Assert.That(window.rootVisualElement.panel, Is.Not.Null);
                Assert.That(window.rootVisualElement.Q("pf-top"), Is.Not.Null);
            }
            // Closed here, where the errors of a missing graphics device are allowed.
            finally { window.Close(); }
        }

        [Test]
        public void TheDetailedTransferKeepsItsLayout()
        {
            AppTransferWindow.PreviewFirst = true;
            var panel = Panel(Avatar(out _));
            panel.Detailed = true;
            panel.Refresh();
            Assert.That(window.rootVisualElement.Q("pf-top"), Is.Null);
        }

        [Test]
        public void AnAvatarWithoutAHumanoidIsStoppedBeforeTheExport()
        {
            RequireExporter();
            AppTransferWindow.PreviewFirst = true;
            Panel(Avatar(out _));
            Assert.That(Shown("pf-alert"), Is.True);
            Assert.That(Text("pf-alert-title"), Is.EqualTo(ExporterLocalization.T(PreviewFirstText.NotHumanoid)));
            Assert.That(window.rootVisualElement.Q<Button>("create").enabledSelf, Is.False);
        }

        [Test]
        public void AMissingShaderIsFoundOnTheAvatarAndGoneOnceTheMaterialHasOne()
        {
            var avatar = Avatar(out var material);
            var export = new AppTransferExport();
            try
            {
                var found = export.Problems(avatar);
                Assert.That(found.Select(problem => problem.Kind), Is.EqualTo(new[] { TransferProblemKind.NotHumanoid, TransferProblemKind.MissingShader }));
                Assert.That(found[1].Material, Is.SameAs(material));
                Assert.That(found[1].Renderer.name, Is.EqualTo("Item_Bag"));
                Assert.That(found[1].Name, Is.EqualTo("Item_Bag"));
                Assert.That(export.LacksShader(material), Is.True);
                Assert.That(export.MadeForLilToon(material), Is.False);

                material.shader = Shader.Find("Standard");
                Assert.That(export.Problems(avatar).Select(problem => problem.Kind), Is.EqualTo(new[] { TransferProblemKind.NotHumanoid }));
            }
            finally { export.ReleaseQuickPreview(); }
        }

        // The list of problems is read again only twice a second, and not at all while a transfer runs.
        [Test]
        public void DeletingThePartWithTheProblemKeepsTheWindowWorking()
        {
            RequireExporter();
            AppTransferWindow.PreviewFirst = true;
            var avatar = Avatar(out _);
            var panel = Panel(avatar);
            Object.DestroyImmediate(avatar.transform.GetChild(0).gameObject);
            Assert.DoesNotThrow(panel.Refresh);
            Assert.That(Shown("pf-alert"), Is.True);
        }

        [Test]
        public void TheProblemPageClosesWhenItsPartIsDeletedAndSaysLoadedOnlyWithAShader()
        {
            RequireExporter();
            AppTransferWindow.PreviewFirst = true;
            var avatar = Avatar(out var material);
            var panel = Panel(avatar);
            var part = avatar.transform.GetChild(0).gameObject;
            var type = typeof(AppTransferPanel);
            type.GetField("problemRenderer", Instance).SetValue(panel, part.GetComponent<Renderer>());
            type.GetField("problemMaterial", Instance).SetValue(panel, material);
            type.GetField("problemName", Instance).SetValue(panel, part.name);
            type.GetMethod("Turn", Instance).Invoke(panel, new object[] { AppTransferPanel.PreviewFirstPage.Fix });
            Assert.That(Shown("pf-problem"), Is.True);
            Assert.That(Shown("pf-fixed"), Is.False);

            material.shader = Shader.Find("Standard");
            panel.Refresh();
            Assert.That(Shown("pf-fixed"), Is.True);

            Object.DestroyImmediate(part);
            panel.Refresh();
            Assert.That(Shown("pf-problem"), Is.False);
            Assert.That(Shown("form"), Is.True);
        }

        [Test]
        public void EveryTextExistsInEveryLocale()
        {
            var guid = AssetDatabase.FindAssets("ExporterLocale_en t:TextAsset").Single();
            var directory = Path.GetDirectoryName(AssetDatabase.GUIDToAssetPath(guid));
            foreach (var locale in new[] { "en", "ko", "zh-Hans", "zh-Hant" })
            {
                var table = JsonUtility.FromJson<LocaleFile>(File.ReadAllText(Path.Combine(directory, "ExporterLocale_" + locale + ".json")));
                var sources = new HashSet<string>(table.entries.Select(entry => entry.source));
                Assert.That(PreviewFirstText.All.Where(text => !sources.Contains(text)), Is.Empty, locale);
            }
        }

        [System.Serializable] private class LocaleFile { public LocaleEntry[] entries; }
        [System.Serializable] private class LocaleEntry { public string source; }
    }
}
