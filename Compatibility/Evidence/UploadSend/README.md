# Send to VR Vlog after a VRChat upload: native Editor captures

Captured from Unity 2022.3.62f3 on macOS at 100% Editor UI scale, in a scratch project that holds only this branch. The real `UploadSendWindow` was opened by an Editor script with a stand-in destination, because no destination exists yet: while sending it stops at 40%, and the failure returns "サーバーに接続できませんでした". The avatar is an empty GameObject named "Avatar A"; no user avatar is shown.

The pictures are native window captures (560 px wide; the question is 250 px high, the send 120 px), placed side by side without changing their pixels.

![Upload send window](upload-send.png)

Left: Japanese. Right: English. Top: the first-time question, with the terms not yet agreed, so **今回だけ送る / Send this time** and **毎回送る / Always send** are disabled. Middle: sending. Bottom: a failed send with its reason and **もう一度 / Try again**.

The failure reason is shown as the destination returned it, so it stays Japanese in the English capture; only the window's own text is localized. A second model judged the six captures: no clipping, overlap or capture fault.
