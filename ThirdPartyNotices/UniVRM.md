# UniVRM

- 出典：[UniVRM 0.131.4](https://github.com/vrm-c/UniVRM/tree/v0.131.4)
- ライセンス：MIT

エクスポーターはUniVRM 0.131.4のUniGLTF・VRM10を `Editor/Vendor/UniVRM` に同梱しています。名前空間を `VRVlog.LilToonExporter.Vendor.*`、シェーダー名を `Hidden/VRVlog/LilToonExporter/Vendor/*` に変えているので、プロジェクトに導入済みのUniVRMとはバージョンにかかわらず衝突しません。ライセンス全文は [`Editor/Vendor/UniVRM/LICENSE.txt`](../Editor/Vendor/UniVRM/LICENSE.txt) にもあります。

```text
MIT License

Copyright (c) 2020 VRM Consortium
Copyright (c) 2018 Masataka SUMI for MToon

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

同梱しているコードのうち、次のものは上流の同じ版で著作権表示が別に付いています。

- UniGLTF（上流の [`Packages/UniGLTF/LICENSE.md`](https://github.com/vrm-c/UniVRM/blob/v0.131.4/Packages/UniGLTF/LICENSE.md)）：Copyright (c) 2018 ousttrue。MIT（本文は上と同じ）
- `UniGLTF/Runtime/UniGLTF/IO/NativeFile.cs`：[Unio](https://github.com/hadashiA/Unio) からの移植。Copyright (c) 2024 hadashiA。MIT — [ライセンス全文](Unio-LICENSE.txt)

以前のバージョンが依存パッケージとして配布した `com.vrmc.gltf`・`com.vrmc.vrm` は公式UniVRMの内容で、各配布ZIPにライセンス全文を `UPSTREAM-LICENSE.txt` として同梱しています。
