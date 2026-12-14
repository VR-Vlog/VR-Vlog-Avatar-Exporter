using System;
using System.Threading;
using System.Threading.Tasks;

namespace VRVlog.LilToonExporter.UploadSend
{
    // Where an avatar goes after a VRChat upload: the owner's VR Vlog account storage.
    // The exporter has no account sign-in and the account service has no avatar
    // storage yet, so nothing registers one and the feature stays dormant: no question,
    // no export, nothing sent. The account client registers itself here once it exists.
    public interface IUploadSendDestination
    {
        // Sends the finished VRM. Progress is 0..1. Throws on failure; the message is shown as it is.
        Task SendAsync(string vrmPath, string avatarName, IProgress<float> progress, CancellationToken cancellation);
    }

    public static class UploadSendDestination
    {
        // Null while there is nowhere to send to.
        public static IUploadSendDestination Current { get; set; }
    }
}
