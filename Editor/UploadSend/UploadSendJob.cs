using System;
using System.IO;
using System.Threading;
using UnityEngine;

namespace VRVlog.LilToonExporter.UploadSend
{
    // One send: the VRM "アプリに転送（かんたん）" writes for the avatar, then the destination.
    // The export is that of the quick transfer, unchanged; a failure opens the same recovery
    // window, and saving from there goes on to send, as it does for the quick transfer.
    internal sealed class UploadSendJob
    {
        internal enum Stage
        {
            Exporting,
            Sending,
            Sent,
            Failed,
            Canceled,
        }

        // Tests point the temporary folder elsewhere.
        internal static string TemporaryRootOverride;
        static string TemporaryRoot => TemporaryRootOverride ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Temp", "VRVlogUploadSend"));

        readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        readonly IUploadSendDestination destination;
        readonly string name;
        string path;

        internal Stage Current { get; private set; } = Stage.Exporting;
        internal float Progress { get; private set; }
        internal string Failure { get; private set; }
        internal event Action Changed;

        UploadSendJob(IUploadSendDestination destination, string name)
        {
            this.destination = destination;
            this.name = name;
        }

        // Runs the export on the calling (main) thread, then sends without blocking it.
        internal static UploadSendJob Start(GameObject avatar, IAppTransferExport export, string name, IUploadSendDestination destination)
        {
            var job = new UploadSendJob(destination, name);
            job.Export(avatar, export);
            return job;
        }

        // Also after a failure: the recovery window may still save, and nothing is sent once the screen is gone.
        internal void Cancel()
        {
            if (Current == Stage.Sent || Current == Stage.Canceled) return;
            cancellation.Cancel();
            Finish(Stage.Canceled, null);
        }

        void Export(GameObject avatar, IAppTransferExport export)
        {
            if (destination == null)
            {
                Finish(Stage.Failed, ExporterLocalization.T("送り先がありません"));
                return;
            }
            string failure;
            try
            {
                Directory.CreateDirectory(TemporaryRoot);
                // One send at a time: anything left here is from a send that a reload or a crash cut off.
                foreach (var stale in Directory.GetFiles(TemporaryRoot, "*.vrm")) TryDelete(stale);
                path = Path.Combine(TemporaryRoot, Guid.NewGuid().ToString("N") + ".vrm");
                failure = export.Export(avatar, name, path, Exported);
            }
            catch (Exception error)
            {
                failure = error.Message;
            }
            // Exported has run, or the recovery window is open and may still save later.
            if (Current != Stage.Exporting) return;
            if (failure == null) Finish(Stage.Canceled, null);
            else Finish(Stage.Failed, failure.Length > 0 ? failure : ExporterLocalization.T("書き出しに失敗しました"));
        }

        // Also called later by the recovery window, after the job already showed the failure.
        async void Exported()
        {
            if (cancellation.IsCancellationRequested || Current == Stage.Sending || Current == Stage.Sent) return;
            Current = Stage.Sending;
            Failure = null;
            Progress = 0f;
            Changed?.Invoke();
            try
            {
                var progress = new Progress<float>(value =>
                {
                    if (Current != Stage.Sending) return;
                    Progress = Mathf.Clamp01(value);
                    Changed?.Invoke();
                });
                await destination.SendAsync(path, name, progress, cancellation.Token);
                if (!cancellation.IsCancellationRequested) Finish(Stage.Sent, null);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                Finish(Stage.Canceled, null);
            }
            catch (Exception error)
            {
                Finish(Stage.Failed, string.IsNullOrEmpty(error.Message) ? ExporterLocalization.T("送れませんでした") : error.Message);
            }
            finally
            {
                TryDelete(path);
            }
        }

        void Finish(Stage stage, string failure)
        {
            if (Current == Stage.Canceled) return;
            Current = stage;
            Failure = failure;
            // After a failure the recovery window may still write the file; the next send clears it.
            if (stage == Stage.Sent || stage == Stage.Canceled) TryDelete(path);
            Changed?.Invoke();
        }

        static void TryDelete(string file)
        {
            try { if (!string.IsNullOrEmpty(file) && File.Exists(file)) File.Delete(file); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
        }
    }
}
