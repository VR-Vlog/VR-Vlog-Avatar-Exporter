using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.Tests
{
    // The command line entry writes the VRM of each job and one result line per
    // event, and finds the avatar of a job the way a caller names it: a prefab
    // asset, or the local file id of an object in a scene.
    public sealed class BatchExportTests
    {
        string folder, assets, settingsPath, previousSettingsPath, presetPath, previousPresetPath;

        [SetUp]
        public void UseTemporaryStores()
        {
            previousSettingsPath = ExportSettingsStore.PathOverride;
            settingsPath = Path.Combine(Path.GetTempPath(), "vrvlog-batch-settings-" + Guid.NewGuid().ToString("N") + ".json");
            ExportSettingsStore.PathOverride = settingsPath;
            previousPresetPath = ExpressionPresetStore.PathOverride;
            presetPath = Path.Combine(Path.GetTempPath(), "vrvlog-batch-presets-" + Guid.NewGuid().ToString("N") + ".json");
            ExpressionPresetStore.PathOverride = presetPath;
            folder = Path.Combine(Path.GetTempPath(), "vrvlog-batch-" + Guid.NewGuid().ToString("N"));
            assets = "Assets/BatchExport-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(assets));
        }

        [TearDown]
        public void RestoreStores()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(assets);
            ExportSettingsStore.PathOverride = previousSettingsPath;
            ExpressionPresetStore.PathOverride = previousPresetPath;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
            if (File.Exists(presetPath)) File.Delete(presetPath);
        }

        List<BatchExport.Line> Run(string author, params BatchExport.Job[] jobs)
            => Run(new BatchExport.Request { version = 1, author = author, jobs = jobs });

        List<BatchExport.Line> Run(BatchExport.Request request)
        {
            request.output = folder;
            BatchExport.Run(request);
            return File.ReadAllLines(Path.Combine(folder, BatchExport.ResultsName))
                .Select(ParseLine).ToList();
        }

        static BatchExport.Line ParseLine(string json)
        {
            var line = JsonUtility.FromJson<BatchExport.Line>(json);
            return line.state == "metadata" ? JsonUtility.FromJson<BatchExport.MetadataLine>(json) : line;
        }

        // The fixture avatar with its mesh, material and rig saved as assets, so
        // that a prefab of it keeps them.
        string SavePrefab(AttachmentConnectionTests.Fixture fixture, Action<GameObject> mark = null)
        {
            var mesh = Object.Instantiate(fixture.Mesh);
            mesh.name = fixture.Mesh.name;
            AssetDatabase.CreateAsset(mesh, assets + "/mesh.asset");
            var material = new Material(Shader.Find("lilToon"));
            AssetDatabase.CreateAsset(material, assets + "/material.mat");
            var copy = Object.Instantiate(fixture.Source);
            try
            {
                copy.name = fixture.Source.name;
                foreach (var skin in copy.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    skin.sharedMesh = mesh;
                    skin.sharedMaterials = new[] { material };
                }
                var animator = copy.GetComponent<Animator>();
                var rig = Object.Instantiate(animator.avatar);
                AssetDatabase.CreateAsset(rig, assets + "/rig.asset");
                animator.avatar = rig;
                mark?.Invoke(copy);
                var path = assets + "/Avatar.prefab";
                Assert.That(PrefabUtility.SaveAsPrefabAsset(copy, path), Is.Not.Null);
                return path;
            }
            finally
            {
                Object.DestroyImmediate(copy);
            }
        }

        static Dictionary<string, object> Meta(string path)
        {
            var extensions = (Dictionary<string, object>)GlbDocument.Read(File.ReadAllBytes(path)).Json["extensions"];
            return (Dictionary<string, object>)((Dictionary<string, object>)extensions["VRMC_vrm"])["meta"];
        }

        static void AssertWritten(BatchExport.Line line, string name, string author)
        {
            Assert.That(line.state, Is.EqualTo("done"), line.code + " " + line.error);
            Assert.That(File.Exists(line.file), Is.True);
            var meta = Meta(line.file);
            Assert.That(meta["name"], Is.EqualTo(name));
            Assert.That(((List<object>)meta["authors"]).Single(), Is.EqualTo(author));
        }

        [Test]
        public void UnsupportedRequestIsRefused()
        {
            var jobs = new BatchExport.Job[0];
            Assert.Throws<ArgumentException>(() => BatchExport.Run(new BatchExport.Request { version = 3, output = folder, jobs = jobs }));
            Assert.Throws<ArgumentException>(() => BatchExport.Run(new BatchExport.Request { version = 1, output = "", jobs = jobs }));
            Assert.Throws<ArgumentException>(() => BatchExport.Run(new BatchExport.Request { version = 1, output = folder }));
            Assert.That(Directory.Exists(folder), Is.False);
        }

        [Test]
        public void PrefabJobsAreWrittenAndFailuresDoNotStopTheRun()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var prefab = SavePrefab(fixture);

            var lines = Run("",
                new BatchExport.Job { key = "gone", asset = assets + "/Gone.prefab", author = "A" },
                new BatchExport.Job { key = "nobody", asset = prefab },
                new BatchExport.Job { key = "one", asset = prefab, author = "SampleAuthor" },
                new BatchExport.Job { key = "two", asset = prefab, author = "Other", name = "Renamed" });

            Assert.That(lines.Select(line => line.key + " " + line.state), Is.EqualTo(new[]
            {
                "gone started", "gone failed", "nobody started", "nobody failed",
                "one started", "one done", "two started", "two done", " finished",
            }));
            Assert.That(lines[1].code, Is.EqualTo(BatchExport.NotFound));
            Assert.That(lines[3].code, Is.EqualTo(BatchExport.NoAuthor));
            AssertWritten(lines[5], "Avatar", "SampleAuthor");
            AssertWritten(lines[7], "Renamed", "Other");
            Assert.That(lines[5].file, Is.Not.EqualTo(lines[7].file));
        }

        [Test]
        public void TheRequestAuthorIsUsedForJobsWithoutOne()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var lines = Run("RequestAuthor", new BatchExport.Job { key = "a", asset = SavePrefab(fixture) });
            AssertWritten(lines[1], "Avatar", "RequestAuthor");
        }

        [Test]
        public void MetadataInspectionReadsSavedPrefabFieldsWithoutExporting()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var path = SavePrefab(fixture);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var identity = ExportAuthor.Identity(prefab);
            var authorKey = ExportAuthor.PreferencePrefix + identity;
            bool hadAuthor = EditorPrefs.HasKey(authorKey);
            string previousAuthor = EditorPrefs.GetString(authorKey);
            try
            {
                ExportAuthor.Remember(identity, "StoredAuthor");
                var settings = ExportSettingsStore.Load(prefab);
                settings.License.OtherLicenseUrl = "https://example.org/terms";
                ExportSettingsStore.Save(prefab, settings);
                ExportSettingsStore.SaveTransferName(prefab, "StoredName");
                var result = (BatchExport.MetadataLine)Run(new BatchExport.Request
                {
                    version = 2, inspectMetadata = true, jobs = new[] { new BatchExport.Job { asset = path } },
                })[1];
                Assert.That(result.state, Is.EqualTo("metadata"));
                Assert.That(result.name, Is.EqualTo("StoredName"));
                Assert.That(result.author, Is.EqualTo("StoredAuthor"));
                Assert.That(result.license.OtherLicenseUrl, Is.EqualTo("https://example.org/terms"));
                Assert.That(result.consentVersion, Is.EqualTo(BatchExport.LocalConsentVersion));
                Assert.That(Directory.GetFiles(folder, "*.vrm"), Is.Empty);
            }
            finally
            {
                if (hadAuthor) EditorPrefs.SetString(authorKey, previousAuthor);
                else EditorPrefs.DeleteKey(authorKey);
            }
        }

        [Test]
        public void ReviewedMetadataIsWrittenOnlyAfterExplicitConsent()
        {
            using var fixture = new AttachmentConnectionTests.Fixture();
            var path = SavePrefab(fixture);
            var options = new AvatarLicenseOptions
            {
                AllowRedistribution = true, CopyrightInformation = "Copyright example",
                OtherLicenseUrl = "https://example.org/terms",
            };
            var lines = Run(new BatchExport.Request
            {
                version = 2,
                jobs = new[]
                {
                    new BatchExport.Job
                    {
                        asset = path, author = "Author", name = "Name", license = options,
                        consentVersion = BatchExport.LocalConsentVersion,
                    },
                    new BatchExport.Job { asset = path, author = "Author", name = "Name", license = options, acceptedLocalTerms = true },
                    new BatchExport.Job
                    {
                        asset = path, author = "Author", name = "Name", license = options,
                        consentVersion = BatchExport.LocalConsentVersion + 1, acceptedLocalTerms = true,
                    },
                    new BatchExport.Job
                    {
                        asset = path, author = "Author", name = "Name", license = options,
                        consentVersion = BatchExport.LocalConsentVersion, acceptedLocalTerms = true,
                    },
                },
            });
            Assert.That(lines[1].code, Is.EqualTo(BatchExport.InvalidMetadata));
            Assert.That(lines[3].code, Is.EqualTo(BatchExport.InvalidMetadata));
            Assert.That(lines[5].code, Is.EqualTo(BatchExport.InvalidMetadata));
            Assert.That(Directory.GetFiles(folder, "*.vrm").Length, Is.EqualTo(1));
            AssertWritten(lines[7], "Name", "Author");
            var meta = Meta(lines[7].file);
            Assert.That(meta["allowRedistribution"], Is.EqualTo(true));
            Assert.That(meta["copyrightInformation"], Is.EqualTo("Copyright example"));
            Assert.That(meta["otherLicenseUrl"], Is.EqualTo("https://example.org/terms"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SceneAvatarIsFoundByItsLocalFileId(bool prefabInstance)
        {
            var descriptor = OptionalTools.Require(BatchExport.DescriptorType, "VRChat SDK is required to find avatars in a scene.");
            using var fixture = new AttachmentConnectionTests.Fixture();
            var prefab = SavePrefab(fixture, copy => copy.AddComponent(descriptor));

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // Two of them, so that the id decides which one is written.
            var objects = Enumerable.Range(0, 2).Select(index =>
            {
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                var avatar = (GameObject)PrefabUtility.InstantiatePrefab(source, scene);
                if (!prefabInstance) PrefabUtility.UnpackPrefabInstance(avatar, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                avatar.name = "Placed " + index;
                return avatar;
            }).ToArray();
            var path = assets + "/Scene.unity";
            Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
            var second = prefabInstance
                ? GlobalObjectId.GetGlobalObjectIdSlow(PrefabUtility.GetPrefabInstanceHandle(objects[1])).targetObjectId
                : GlobalObjectId.GetGlobalObjectIdSlow(objects[1]).targetObjectId;

            // What the user had remembered for the avatar stays as it was: the
            // preference is shared with the avatar's own project.
            var identity = ExportAuthor.Identity(objects[1]);
            ExportAuthor.Remember(identity, "KeptAuthor");
            var chosen = ExportSettingsStore.Load(objects[1]);
            chosen.Lightweight = LightweightLevel.Standard;
            ExportSettingsStore.Save(objects[1], chosen);
            try
            {
                var lines = Run("SampleAuthor", new BatchExport.Job { key = "a", asset = path, fileId = unchecked((long)second).ToString(), author = "SampleAuthor" });

                AssertWritten(lines[1], "Placed 1", "SampleAuthor");
                Assert.That(ExportAuthor.Remembered(identity), Is.EqualTo("KeptAuthor"));
                // The run writes without lightening and leaves the saved level.
                Assert.That(ExportSettingsStore.Load(GameObject.Find("Placed 1")).Lightweight, Is.EqualTo(LightweightLevel.Standard));
            }
            finally
            {
                EditorPrefs.DeleteKey(ExportAuthor.PreferencePrefix + identity);
            }
        }
    }
}
