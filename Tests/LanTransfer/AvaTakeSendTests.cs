using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace VRVlog.LilToonExporter.LanTransfer.Tests
{
    // No test of this assembly looks for, starts or writes to the AvaTake of the computer it runs on.
    [SetUpFixture]
    public sealed class AvaTakeNotUsedByTests
    {
        private Func<AvaTakeInstall> locate;
        private Func<string> root;

        [OneTimeSetUp]
        public void SetUp()
        {
            locate = AvaTakeLink.Locate;
            root = AvaTakeLink.Root;
            var nothing = Path.Combine(Path.GetTempPath(), "vrvlog-avatake-test-none-" + Guid.NewGuid().ToString("N"));
            AvaTakeLink.Locate = () => new AvaTakeInstall(AvaTakeState.NotInstalled, null);
            AvaTakeLink.Root = () => nothing;
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            AvaTakeLink.Locate = locate;
            AvaTakeLink.Root = root;
        }
    }

    public sealed class AvaTakeSendTests
    {
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;

        private string temporary, handoff, vrm;
        private Func<AvaTakeInstall> locate;
        private Func<string> rootFolder;
        private Func<bool> isRunning;
        private Action<string> launch;
        private int launched;
        private bool running, hadChoice, choice;

        [SetUp]
        public void SetUp()
        {
            temporary = Path.Combine(Path.GetTempPath(), "vrvlog-avatake-test-" + Guid.NewGuid().ToString("N"));
            handoff = Path.Combine(temporary, "handoff");
            Directory.CreateDirectory(temporary);
            vrm = Path.Combine(temporary, "Sample Avatar.vrm");
            File.WriteAllBytes(vrm, new byte[] { 1, 2, 3, 4 });
            locate = AvaTakeLink.Locate;
            rootFolder = AvaTakeLink.Root;
            isRunning = AvaTakeLink.IsRunning;
            launch = AvaTakeLink.Launch;
            launched = 0;
            running = false;
            AvaTakeLink.Root = () => handoff;
            AvaTakeLink.IsRunning = () => running;
            AvaTakeLink.Launch = app => launched++;
            hadChoice = EditorPrefs.HasKey(AppTransferPanel.SendToAvaTakeKey);
            choice = AppTransferPanel.SendToAvaTake;
            EditorPrefs.DeleteKey(AppTransferPanel.SendToAvaTakeKey);
        }

        [TearDown]
        public void TearDown()
        {
            AvaTakeLink.Locate = locate;
            AvaTakeLink.Root = rootFolder;
            AvaTakeLink.IsRunning = isRunning;
            AvaTakeLink.Launch = launch;
            if (hadChoice) AppTransferPanel.SendToAvaTake = choice;
            else EditorPrefs.DeleteKey(AppTransferPanel.SendToAvaTakeKey);
            Directory.Delete(temporary, true);
        }

        private static AvaTakeInstall Ready => new AvaTakeInstall(AvaTakeState.Ready, "AvaTake.exe");

        [Test]
        public void AnInstalledAvaTakeIsReadyOnlyWithItsHandoffMarker()
        {
            var app = Path.Combine(temporary, "AvaTake.exe");
            var data = Path.Combine(temporary, "AvaTake_Data");
            Assert.That(AvaTakeLink.Look(app, data).State, Is.EqualTo(AvaTakeState.NotInstalled));
            File.WriteAllText(app, "");
            var older = AvaTakeLink.Look(app, data);
            Assert.That(older.State, Is.EqualTo(AvaTakeState.NeedsUpdate));
            Assert.That(older.App, Is.EqualTo(app));
            Directory.CreateDirectory(Path.Combine(data, "StreamingAssets"));
            File.WriteAllText(Path.Combine(data, "StreamingAssets", AvaTakeLink.MarkerName), "{\"version\":1}");
            var ready = AvaTakeLink.Look(app, data);
            Assert.That(ready.State, Is.EqualTo(AvaTakeState.Ready));
            // Of two installed copies, the one that can take a file.
            Assert.That(AvaTakeLink.Better(older, ready).State, Is.EqualTo(AvaTakeState.Ready));
            Assert.That(AvaTakeLink.Better(ready, older).State, Is.EqualTo(AvaTakeState.Ready));
        }

        [Test]
        public void TheSavedFileIsHandedOverAndRemovedOnceAvaTakeAnswers()
        {
            var send = AvaTakeSend.Start(vrm, "Sample Avatar", Ready, 0);
            Assert.That(send.Result, Is.EqualTo(AvaTakeResult.Sending));
            Assert.That(launched, Is.EqualTo(1), "AvaTake was not running.");
            Assert.That(Path.GetDirectoryName(send.Folder), Is.EqualTo(handoff));
            CollectionAssert.AreEqual(File.ReadAllBytes(vrm), File.ReadAllBytes(Path.Combine(send.Folder, "Sample Avatar.vrm")));
            var request = File.ReadAllText(Path.Combine(send.Folder, AvaTakeLink.RequestName));
            StringAssert.Contains("\"version\":1", request);
            StringAssert.Contains("\"file\":\"Sample Avatar.vrm\"", request);
            StringAssert.Contains("\"name\":\"Sample Avatar\"", request);
            send.Tick(1);
            Assert.That(send.Result, Is.EqualTo(AvaTakeResult.Sending));
            File.WriteAllText(Path.Combine(send.Folder, AvaTakeLink.ResultName), "{\"version\":1,\"ok\":true}");
            send.Tick(2);
            Assert.That(send.Result, Is.EqualTo(AvaTakeResult.Sent));
            Assert.That(Directory.Exists(send.Folder), Is.False);
            Assert.That(File.Exists(vrm), "The saved file stays.");
        }

        [TestCase("{\"ok\":false,\"error\":\"folder\"}", "FolderNotWritable")]
        [TestCase("{\"ok\":false,\"error\":\"not_vrm\"}", "UnreadableVrm")]
        [TestCase("{\"ok\":false,\"error\":\"failed\"}", "Failed")]
        [TestCase("{\"ok\":false}", "Failed")]
        public void AFailureAvaTakeReportsIsKeptAndTheCopyRemoved(string answer, string expected)
        {
            running = true;
            var send = AvaTakeSend.Start(vrm, "name", Ready, 0);
            Assert.That(launched, Is.Zero);
            File.WriteAllText(Path.Combine(send.Folder, AvaTakeLink.ResultName), answer);
            send.Tick(1);
            Assert.That(send.Result.ToString(), Is.EqualTo(expected));
            Assert.That(Directory.Exists(send.Folder), Is.False);
            Assert.That(File.Exists(vrm), "The saved file stays.");
        }

        [Test]
        public void WithoutAnAnswerTheSendEndsAndTakesLongerOnceAvaTakeHasIt()
        {
            var unanswered = AvaTakeSend.Start(vrm, "name", Ready, 0);
            unanswered.Tick(AvaTakeLink.AnswerSeconds + 1);
            Assert.That(unanswered.Result, Is.EqualTo(AvaTakeResult.NoResponse));
            Assert.That(Directory.Exists(unanswered.Folder), Is.False);

            var taken = AvaTakeSend.Start(vrm, "name", Ready, 0);
            File.Move(Path.Combine(taken.Folder, AvaTakeLink.RequestName), Path.Combine(taken.Folder, AvaTakeLink.ClaimedName));
            taken.Tick(AvaTakeLink.AnswerSeconds + 1);
            Assert.That(taken.Result, Is.EqualTo(AvaTakeResult.Sending));
            taken.Tick(AvaTakeLink.ClaimedSeconds + 1);
            Assert.That(taken.Result, Is.EqualTo(AvaTakeResult.NoResponse));
            Assert.That(Directory.Exists(taken.Folder), Is.False);
        }

        [Test]
        public void AProgramThatCannotStartLeavesNothingBehind()
        {
            AvaTakeLink.Launch = app => throw new System.ComponentModel.Win32Exception("fixture");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, "VR Vlog: AvaTake could not be started: fixture");
            var send = AvaTakeSend.Start(vrm, "name", Ready, 0);
            Assert.That(send.Result, Is.EqualTo(AvaTakeResult.NotStarted));
            Assert.That(Directory.GetDirectories(handoff), Is.Empty);
        }

        [Test]
        public void AFileThatCannotBeHandedOverDoesNotStartAvaTake()
        {
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("could not be handed to AvaTake"));
            var send = AvaTakeSend.Start(Path.Combine(temporary, "missing.vrm"), "name", Ready, 0);
            Assert.That(send.Result, Is.EqualTo(AvaTakeResult.NoHandoffFile));
            Assert.That(launched, Is.Zero);
            Assert.That(Directory.GetDirectories(handoff), Is.Empty);
        }

        [Test]
        public void OnlyOldRequestFoldersAreCleared()
        {
            var old = Path.Combine(handoff, Guid.NewGuid().ToString("N"));
            var recent = Path.Combine(handoff, Guid.NewGuid().ToString("N"));
            var other = Path.Combine(handoff, "not-a-request");
            foreach (var folder in new[] { old, recent, other }) Directory.CreateDirectory(folder);
            var now = DateTime.UtcNow;
            Directory.SetLastWriteTimeUtc(old, now.AddHours(-2));
            Directory.SetLastWriteTimeUtc(other, now.AddHours(-2));
            AvaTakeLink.DeleteStale(handoff, now);
            Assert.That(Directory.Exists(old), Is.False);
            Assert.That(Directory.Exists(recent));
            Assert.That(Directory.Exists(other));
        }

        [Test]
        public void OpeningTheFormClearsWhatAClosedEditorLeft()
        {
            var left = Path.Combine(handoff, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(left);
            File.WriteAllText(Path.Combine(left, "avatar.vrm"), "");
            Directory.SetLastWriteTimeUtc(left, DateTime.UtcNow.AddHours(-2));
            var panel = new AppTransferPanel();
            try
            {
                Set(panel, "detailed", true);
                panel.Build(new VisualElement());
                Assert.That(Directory.Exists(left), Is.False);
            }
            finally { panel.Disable(); }
        }

        [Test]
        public void TheFormOffersSendingOnlyWithAnAvaTakeThatCanTakeTheFile()
        {
            var state = AvaTakeState.NotInstalled;
            AvaTakeLink.Locate = () => new AvaTakeInstall(state, state == AvaTakeState.NotInstalled ? null : "AvaTake.exe");
            var avatar = new GameObject("vrvlog-avatake-form");
            var panel = new AppTransferPanel();
            var root = new VisualElement();
            try
            {
                Set(panel, "detailed", true);
                Set(panel, "exporter", Exporter());
                Set(panel, "exporterResolved", true);
                panel.Build(root);
                panel.Select(avatar, true);
                var box = root.Q("avatake");
                var toggle = box.Q<Toggle>("avatake-toggle");
                var save = root.Q<Button>("save");

                Assert.That(toggle.enabledSelf, Is.False);
                Assert.That(toggle.value, Is.False);
                Assert.That(box.tooltip, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.AvaTakeInstallText)));
                Assert.That(toggle.pickingMode, Is.EqualTo(PickingMode.Ignore), "The pointer reaches the box, which has the tooltip.");
                Assert.That(save.text, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.SaveCopyText)));
                Assert.That(AppTransferPanel.SendToAvaTake, "The choice stays on.");

                state = AvaTakeState.NeedsUpdate;
                Look(panel);
                Assert.That(toggle.enabledSelf, Is.False);
                Assert.That(box.tooltip, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.AvaTakeUpdateText)));

                // Installed while the Editor is open: on, as chosen.
                state = AvaTakeState.Ready;
                Look(panel);
                Assert.That(toggle.enabledSelf);
                Assert.That(toggle.value);
                Assert.That(box.tooltip, Is.Empty);
                Assert.That(toggle.pickingMode, Is.EqualTo(PickingMode.Position));
                Assert.That(save.text, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.SaveAndSendText)));

                AppTransferPanel.SendToAvaTake = false;
                panel.Refresh();
                Assert.That(toggle.value, Is.False);
                Assert.That(save.text, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.SaveCopyText)));
                state = AvaTakeState.NotInstalled;
                Look(panel);
                state = AvaTakeState.Ready;
                Look(panel);
                Assert.That(toggle.value, Is.False, "Turned off stays off.");
            }
            finally { panel.Disable(); UnityEngine.Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void TheQuickTransferHasNoChoice()
        {
            AvaTakeLink.Locate = () => Ready;
            var avatar = new GameObject("vrvlog-avatake-quick");
            var panel = new AppTransferPanel();
            var root = new VisualElement();
            try
            {
                Set(panel, "exporter", Exporter());
                Set(panel, "exporterResolved", true);
                panel.Build(root);
                panel.Select(avatar, true);
                Assert.That(root.Q("avatake"), Is.Null);
                Assert.That(root.Q<Button>("save").text, Is.EqualTo(ExporterLocalization.T(AppTransferPanel.SaveCopyText)));
            }
            finally { panel.Disable(); UnityEngine.Object.DestroyImmediate(avatar); }
        }

        [Test]
        public void SavingSendsTheSavedFileAndAFailedSendKeepsTheSave()
        {
            AvaTakeLink.Locate = () => Ready;
            running = true;
            var avatar = new GameObject("vrvlog-avatake-save");
            var panel = new AppTransferPanel();
            var root = new VisualElement();
            try
            {
                var exporter = Exporter();
                exporter.SaveCopy = (target, name, detailed, saved) => { saved(vrm, 0); return null; };
                Set(panel, "detailed", true);
                Set(panel, "exporter", exporter);
                Set(panel, "exporterResolved", true);
                panel.Build(root);
                panel.Select(avatar, true);
                var save = typeof(AppTransferPanel).GetMethod("SaveCopy", Instance);
                var line = root.Q<Label>("save-result");
                var saved = string.Format(ExporterLocalization.T(AppTransferPanel.SavedCopyText), "Sample Avatar.vrm");

                save.Invoke(panel, null);
                var folder = Directory.GetDirectories(handoff).Single();
                Assert.That(line.text, Is.EqualTo(string.Format(ExporterLocalization.T(AppTransferPanel.AvaTakeSendingText), saved)));
                File.WriteAllText(Path.Combine(folder, AvaTakeLink.ResultName), "{\"ok\":false,\"error\":\"folder\"}");
                var send = (AvaTakeSend)typeof(AppTransferPanel).GetField("avaTakeSend", Instance).GetValue(panel);
                send.Tick(double.MaxValue);
                panel.Refresh();
                Assert.That(line.text, Is.EqualTo(string.Format(ExporterLocalization.T(AppTransferPanel.AvaTakeFailedText), saved,
                    ExporterLocalization.T(AppTransferPanel.AvaTakeReason(AvaTakeResult.FolderNotWritable)))));
                Assert.That(typeof(AppTransferPanel).GetField("savedCopy", Instance).GetValue(panel), Is.EqualTo(vrm));
                Assert.That(typeof(AppTransferPanel).GetField("saveProblem", Instance).GetValue(panel), Is.Null);

                // A save dialog cancelled leaves the line about the last file as it was.
                var before = line.text;
                exporter.SaveCopy = (target, name, detailed, saved) => null;
                save.Invoke(panel, null);
                Assert.That(line.text, Is.EqualTo(before));

                // The recovery window saves after the panel moved to another avatar: still sent.
                Action<string, int> later = null;
                exporter.SaveCopy = (target, name, detailed, saved) => { later = saved; return null; };
                save.Invoke(panel, null);
                var other = new GameObject("vrvlog-avatake-other");
                try
                {
                    panel.Select(other, false);
                    later(vrm, 0);
                    Assert.That(Directory.GetDirectories(handoff).Length, Is.EqualTo(1));
                    Assert.That(typeof(AppTransferPanel).GetField("avaTakeSend", Instance).GetValue(panel), Is.Null);
                }
                finally { UnityEngine.Object.DestroyImmediate(other); }
                foreach (var left in Directory.GetDirectories(handoff)) Directory.Delete(left, true);
                panel.Select(avatar, false);

                exporter.SaveCopy = (target, name, detailed, saved) => { saved(vrm, 0); return null; };
                AppTransferPanel.SendToAvaTake = false;
                save.Invoke(panel, null);
                Assert.That(Directory.GetDirectories(handoff), Is.Empty, "Off: nothing is sent.");
                Assert.That(typeof(AppTransferPanel).GetField("avaTakeSend", Instance).GetValue(panel), Is.Null);
            }
            finally { panel.Disable(); UnityEngine.Object.DestroyImmediate(avatar); }
        }

        private static StubAppTransferExport Exporter() => new StubAppTransferExport
        {
            SelectAvatar = avatar => { },
            HasAuthor = () => true,
            RememberedName = avatar => null,
            SettingsSummary = (avatar, detailed) => "",
            DetailedProblem = avatar => null,
            DetailedNeedsFix = avatar => false,
            DrawTerms = mark => { },
            LastNotes = () => new string[0],
            TermsKey = () => "terms",
            SourceStamp = (avatar, detailed) => new object(),
            SourceUnchanged = (stamp, avatar) => true,
            ChoicesUnchanged = stamp => true,
            QuickPreviewChanged = avatar => false,
            QuickPreviewFailed = () => false,
            DrawQuickPreview = (avatar, rect) => false,
            ReleaseQuickPreview = () => { },
        };

        private static void Set(AppTransferPanel panel, string field, object value) =>
            typeof(AppTransferPanel).GetField(field, Instance).SetValue(panel, value);

        // What the panel does every two seconds.
        private static void Look(AppTransferPanel panel)
        {
            typeof(AppTransferPanel).GetMethod("LookForAvaTake", Instance).Invoke(panel, null);
            panel.Refresh();
        }
    }
}
