using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRVlog.LilToonExporter.UploadSend.Tests
{
    // Sending an avatar to VR Vlog after a VRChat upload, without the SDK: the bridge's calls are made directly.
    public sealed class UploadSendTests
    {
        double now;
        bool sdkBusy;
        readonly List<GameObject> asked = new List<GameObject>(), sent = new List<GameObject>();
        readonly List<GameObject> created = new List<GameObject>();
        string choicesPath, temporaryRoot;
        IUploadSendDestination previousDestination;
        Func<double> previousNow;
        Func<bool> previousSdkBusy, previousEditorBusy, previousScreenBusy;
        Func<int> previousTarget;
        int target;
        Action<GameObject> previousAsk, previousSend;
        Func<IAppTransferExport> previousExport;
        double previousQuiet;

        [SetUp]
        public void Isolate()
        {
            previousDestination = UploadSendDestination.Current;
            previousNow = UploadSendCoordinator.Now;
            previousSdkBusy = UploadSendCoordinator.SdkBusy;
            previousEditorBusy = UploadSendCoordinator.EditorBusy;
            previousScreenBusy = UploadSendCoordinator.ScreenBusy;
            previousAsk = UploadSendCoordinator.Ask;
            previousSend = UploadSendCoordinator.Send;
            previousExport = UploadSendWindow.NewExport;
            previousQuiet = UploadSendCoordinator.QuietSeconds;
            previousTarget = UploadSendCoordinator.BuildTarget;
            UploadSendCoordinator.Clear();
            // NUnit keeps one instance for the fixture.
            asked.Clear();
            sent.Clear();
            created.Clear();
            target = 1;
            UploadSendCoordinator.BuildTarget = () => target;
            now = 1000d;
            sdkBusy = false;
            UploadSendCoordinator.Now = () => now;
            UploadSendCoordinator.SdkBusy = () => sdkBusy;
            UploadSendCoordinator.EditorBusy = () => false;
            UploadSendCoordinator.ScreenBusy = () => false;
            UploadSendCoordinator.Ask = asked.Add;
            UploadSendCoordinator.Send = sent.Add;
            UploadSendCoordinator.QuietSeconds = 20d;
            UploadSendWindow.NewExport = () => new FakeExport { Author = "author" };
            choicesPath = Path.Combine(Path.GetTempPath(), "vrvlog-upload-send-" + Guid.NewGuid().ToString("N") + ".json");
            UploadSendChoices.PathOverride = choicesPath;
            temporaryRoot = Path.Combine(Path.GetTempPath(), "vrvlog-upload-send-" + Guid.NewGuid().ToString("N"));
            UploadSendJob.TemporaryRootOverride = temporaryRoot;
            UploadSendDestination.Current = new FakeDestination();
        }

        [TearDown]
        public void Restore()
        {
            UploadSendCoordinator.Clear();
            UploadSendDestination.Current = previousDestination;
            UploadSendCoordinator.Now = previousNow;
            UploadSendCoordinator.SdkBusy = previousSdkBusy;
            UploadSendCoordinator.EditorBusy = previousEditorBusy;
            UploadSendCoordinator.ScreenBusy = previousScreenBusy;
            UploadSendCoordinator.Ask = previousAsk;
            UploadSendCoordinator.Send = previousSend;
            UploadSendCoordinator.QuietSeconds = previousQuiet;
            UploadSendCoordinator.BuildTarget = previousTarget;
            UploadSendWindow.NewExport = previousExport;
            UploadSendChoices.PathOverride = null;
            UploadSendJob.TemporaryRootOverride = null;
            foreach (var item in created) if (item != null) Object.DestroyImmediate(item);
            if (File.Exists(choicesPath)) File.Delete(choicesPath);
            if (Directory.Exists(temporaryRoot)) Directory.Delete(temporaryRoot, true);
        }

        GameObject Avatar()
        {
            var avatar = new GameObject("Avatar A");
            created.Add(avatar);
            return avatar;
        }

        [Test]
        public void WithoutADestinationNothingIsQueued()
        {
            UploadSendDestination.Current = null;
            UploadSendCoordinator.UploadSucceeded(Avatar());
            now += 60d;
            Assert.IsNull(UploadSendCoordinator.Tick());
            Assert.AreEqual(0, UploadSendCoordinator.PendingUnnamedCount);
            CollectionAssert.IsEmpty(asked);
            CollectionAssert.IsEmpty(sent);
        }

        [Test]
        public void WaitsUntilTheSdkAndEditorAreQuiet()
        {
            var avatar = Avatar();
            UploadSendCoordinator.UploadSucceeded(avatar);
            now += 5d;
            Assert.IsNull(UploadSendCoordinator.Tick(), "before the quiet time");
            now += 30d;
            sdkBusy = true;
            Assert.IsNull(UploadSendCoordinator.Tick(), "while the SDK builds or uploads");
            sdkBusy = false;
            now += 10d;
            Assert.IsNull(UploadSendCoordinator.Tick(), "the quiet time starts again after the SDK was busy");
            now += 15d;
            Assert.AreSame(avatar, UploadSendCoordinator.Tick());
            CollectionAssert.AreEqual(new[] { avatar }, asked);
            CollectionAssert.IsEmpty(sent);
        }

        [Test]
        public void SuccessesOfOneMultiPlatformUploadAskOnce()
        {
            var avatar = Avatar();
            UploadSendCoordinator.UploadSucceeded(avatar);
            now += 8d;
            UploadSendCoordinator.Activity();
            UploadSendCoordinator.UploadSucceeded(avatar);
            now += 21d;
            Assert.AreSame(avatar, UploadSendCoordinator.Tick());
            now += 60d;
            Assert.IsNull(UploadSendCoordinator.Tick());
            Assert.AreEqual(1, asked.Count);
        }

        [Test]
        public void WaitsWhileTheBuildTargetIsSwitchedAfterASuccess()
        {
            var avatar = Avatar();
            UploadSendCoordinator.UploadSucceeded(avatar);
            target = 2;
            now += 60d;
            Assert.IsNull(UploadSendCoordinator.Tick(), "the next platform of a multi-platform upload may still come");
            UploadSendCoordinator.UploadSucceeded(avatar);
            now += 21d;
            Assert.AreSame(avatar, UploadSendCoordinator.Tick(), "the success on the new target ends the wait");
        }

        [Test]
        public void GivesUpWaitingForASwitchedTargetAfterAWhile()
        {
            var avatar = Avatar();
            UploadSendCoordinator.UploadSucceeded(avatar);
            target = 2;
            now += UploadSendCoordinator.SwitchedTargetSeconds + 1d;
            Assert.AreSame(avatar, UploadSendCoordinator.Tick());
        }

        [Test]
        public void ChoicesAreKeptPerAvatarAndSurviveAnUnreadableFile()
        {
            Assert.AreEqual(UploadSendChoice.Unset, UploadSendChoices.Load("a"));
            Assert.IsTrue(UploadSendChoices.Save("a", UploadSendChoice.Always));
            Assert.IsTrue(UploadSendChoices.Save("b", UploadSendChoice.Never));
            Assert.AreEqual(UploadSendChoice.Always, UploadSendChoices.Load("a"));
            Assert.AreEqual(UploadSendChoice.Never, UploadSendChoices.Load("b"));
            Assert.IsTrue(UploadSendChoices.Save("a", UploadSendChoice.Unset));
            Assert.AreEqual(UploadSendChoice.Unset, UploadSendChoices.Load("a"));
            Assert.IsFalse(UploadSendChoices.Save(null, UploadSendChoice.Always), "no identity, nothing remembered");
            File.WriteAllText(choicesPath, "{ not json");
            Assert.AreEqual(UploadSendChoice.Unset, UploadSendChoices.Load("b"), "an unreadable file sends nothing on its own");
            Assert.IsFalse(UploadSendChoices.Save("c", UploadSendChoice.Always));
            Assert.AreEqual("{ not json", File.ReadAllText(choicesPath), "the unreadable file is left as it was");
        }

        [Test]
        public void ExportedFileIsSentAndRemoved()
        {
            var destination = new FakeDestination();
            var export = new FakeExport { Author = "author" };
            var job = UploadSendJob.Start(Avatar(), export, "Avatar A", destination);
            Assert.AreEqual(UploadSendJob.Stage.Sent, job.Current);
            Assert.AreEqual("Avatar A", destination.Name);
            Assert.AreEqual("vrm", destination.Content);
            Assert.IsFalse(File.Exists(export.Path), "the temporary VRM is removed after the send");
        }

        [Test]
        public void SendFailureIsShownWithItsReason()
        {
            var destination = new FakeDestination { Failure = "offline" };
            var job = UploadSendJob.Start(Avatar(), new FakeExport { Author = "author" }, "Avatar A", destination);
            Assert.AreEqual(UploadSendJob.Stage.Failed, job.Current);
            Assert.AreEqual("offline", job.Failure);
        }

        [Test]
        public void ExportFailureSendsNothingUntilTheRecoveryWindowSaves()
        {
            var destination = new FakeDestination();
            var export = new FakeExport { Author = "author", Failure = "stage failed" };
            var job = UploadSendJob.Start(Avatar(), export, "Avatar A", destination);
            Assert.AreEqual(UploadSendJob.Stage.Failed, job.Current);
            Assert.AreEqual("stage failed", job.Failure);
            Assert.IsNull(destination.Name);
            export.SaveFromRecovery();
            Assert.AreEqual(UploadSendJob.Stage.Sent, job.Current, "saving from the recovery window goes on to send, as the quick transfer does");
        }

        [Test]
        public void ClosedScreenSendsNothingEvenWhenTheRecoveryWindowSavesLater()
        {
            var destination = new FakeDestination();
            var export = new FakeExport { Author = "author", Failure = "stage failed" };
            var job = UploadSendJob.Start(Avatar(), export, "Avatar A", destination);
            job.Cancel();
            export.SaveFromRecovery();
            Assert.AreEqual(UploadSendJob.Stage.Canceled, job.Current);
            Assert.IsNull(destination.Name);
        }

        [Test]
        public void CanceledExportSendsNothing()
        {
            var destination = new FakeDestination();
            var job = UploadSendJob.Start(Avatar(), new FakeExport { Author = "author", Cancel = true }, "Avatar A", destination);
            Assert.AreEqual(UploadSendJob.Stage.Canceled, job.Current);
            Assert.IsNull(destination.Name);
        }

        [Test]
        public void SendsOnItsOwnOnlyWithAnAuthor()
        {
            UploadSendWindow.NewExport = () => new FakeExport { Author = "" };
            Assert.IsFalse(UploadSendWindow.CanSendWithoutAsking(Avatar()));
            UploadSendWindow.NewExport = () => new FakeExport { Author = "author" };
            Assert.IsTrue(UploadSendWindow.CanSendWithoutAsking(Avatar()));
        }

        sealed class FakeDestination : IUploadSendDestination
        {
            internal string Failure, Name, Content;

            public Task SendAsync(string vrmPath, string avatarName, IProgress<float> progress, CancellationToken cancellation)
            {
                if (Failure != null) throw new InvalidOperationException(Failure);
                Name = avatarName;
                Content = File.ReadAllText(vrmPath);
                return Task.CompletedTask;
            }
        }

        // The quick transfer's export, as far as the send uses it.
        sealed class FakeExport : IAppTransferExport
        {
            internal string Author, Failure, Path;
            internal bool Cancel;
            Action saved;

            internal void SaveFromRecovery()
            {
                File.WriteAllText(Path, "vrm");
                saved();
            }

            public void SelectAvatar(GameObject avatar) { }
            public bool HasAuthor() => !string.IsNullOrWhiteSpace(Author);
            public string RememberedName(GameObject avatar) => null;

            public string Export(GameObject avatar, string name, string destination, Action saved)
            {
                Path = destination;
                this.saved = saved;
                if (Cancel) return null;
                if (Failure != null) return Failure;
                File.WriteAllText(destination, "vrm");
                saved();
                return null;
            }

            public int LastMissingShaderCount() => 0;
            public int LastOmittedStageCount() => 0;
            public string[] LastNotes() => Array.Empty<string>();
            public Func<string> LastDiagnostics() => null;
            public Func<string> LastNamedDiagnostics() => null;
            public Action<string, string> LastResult() => null;
            public string SettingsSummary(GameObject avatar, bool detailed) => "";
            public string DetailedProblem(GameObject avatar) => null;
            public bool DetailedNeedsFix(GameObject avatar) => false;
            public bool EditDetails(GameObject avatar) => false;
            public void DrawTerms(bool markAuthor) { }
            public string LightweightNote(GameObject avatar) => "";
            public void DrawLightweight(GameObject avatar, Rect rect) { }
            public string ExportDetailed(GameObject avatar, string name, string destination, Action saved) => throw new NotSupportedException();
            public string SaveCopy(GameObject avatar, string name, bool detailed, Action<string, int> saved) => throw new NotSupportedException();
            public string SaveFileName(GameObject avatar) => "";
            public string TermsKey() => "";
            public void RememberTransferName(GameObject avatar, string name) { }
            public object SourceStamp(GameObject avatar, bool detailed) => null;
            public bool SourceUnchanged(object stamp, GameObject avatar) => false;
            public bool ChoicesUnchanged(object stamp) => false;
            public bool DrawQuickPreview(GameObject avatar, Rect rect) => false;
            public bool QuickPreviewChanged(GameObject avatar) => false;
            public bool QuickPreviewFailed() => false;
            public void ReleaseQuickPreview() { }
        }
    }
}
