# Update notice: native Editor evidence

Captured from Unity 2022.3.22f1 on Windows at 300% Editor UI scale, in two isolated projects that hold only vpm-resolver 0.1.29 and this branch installed as 2.0.1. One project locks the Exporter in `vpm-manifest.json` the way VCC, ALCOM and the installer leave it; the other has it unpacked into `Packages` with no lock, as the ZIP steps leave it. A local listing served 2.0.2 built from this branch. The windows contain no user avatar.

The pictures are native window captures (the quick transfer window at 620 px wide), placed side by side without changing their pixels. Red outlines mark the band under the header.

![Native Unity comparison](before-after.png)

Top left: before this PR, no notice. Top right: the listing has 2.0.2. Bottom left: the update failed with the listing's package unreachable; the project kept 2.0.1 and its `vpm-manifest.json` entries. Bottom right: after **Try again** with the package reachable, the domain reload brought 2.0.2 in, and the band says so.

![Design mock and implementation](mock-vs-implementation.png)

Left: the design mock. Right: the implementation at the same scale. The band height, the colours and the fixed 110 px button match. The × is drawn smaller than in the mock.

Also checked with captures: English and Japanese at 420 px and 620 px wide in every state (English at 420 px falls back to "v2.0.2 available"), the dismissed header link "v2.0.1 → v2.0.2", the one-time confirm dialog, and **How to update** in the ZIP project.
