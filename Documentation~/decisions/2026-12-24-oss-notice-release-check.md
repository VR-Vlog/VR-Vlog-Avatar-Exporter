# リリースのときに第三者の表記の漏れを確かめる

- 日付: 2026-12-24
- 対象: `Tools/oss_notices.py`（新規）・`ThirdPartyNotices/`・`Tools/build-release-candidate.py`・`.github/workflows/release-vpm.yml`・`Tools/check-pipeline.py`

## 背景

第三者のコードの表記は `ThirdPartyNotices/` に手で書いていて、配布するZIPとインストーラーに入っている物が全部載っているかを確かめる仕組みが無かった。実際に、UniVRMの中に移植されているUnioと、UniGLTFの著作権表示、インストーラーのunitypackageに入っているVPMPackageAutoInstallerの表記が抜けていた。

## 決定

- 第三者の物の一覧を `ThirdPartyNotices/catalog.json` の1か所に置く。表記のファイル・ライセンスの名前・配布物の中のどれに当たるか（`covers`）を書く。一覧そのものはパッケージに入れない。
- `Tools/oss_notices.py` が、できた配布物の中身と一覧を突き合わせる。拾うのは、DLL、`Editor/Vendor` の下のフォルダ、パッチ、外から写したことや第三者のライセンスを書いたソース。一覧に無い物、本文か著作権表示の抜け、配布物に入っていない表記が1つでもあれば終了コード1で止まる。
- 候補の作成（`Tools/build-release-candidate.py`）でZIPを確かめる。公開の前（`release-vpm.yml` の「Check third-party notices」）にZIPとインストーラーを一緒に確かめる。`Tools/check-pipeline.py` が、この段が消えたり弱められたりしていないかを見る。
- PRごとの検査（`Validate`）には足さない。

## 第三者の物を足すとき

1. 配布元のその版のLICENSE（あればNOTICEも）を `ThirdPartyNotices/` に `.txt` か `.md` で置く。
2. `ThirdPartyNotices/catalog.json` の `notices` に足す。`spdx` はSPDXの名前で書く。
3. 写したソースには、先頭のコメントに出典とライセンスを書く（例: `// Adapted from <名前> <版> (MIT, <作者>); see ThirdPartyNotices/<ファイル>.`）。書かれていないと機械では見つけられない。
4. 確かめる: `python3 Tools/build-package.py --output work/check.zip` のあと `python3 Tools/oss_notices.py check --artifact work/check.zip`

## 影響

- ZIPに `ThirdPartyNotices/Unio-LICENSE.txt` と `ThirdPartyNotices/VPMPackageAutoInstaller.txt` が増える。書き出しの動きは変わらない。
- インストーラーのunitypackageの中には表記を入れていない。上流の作成ツールの出力をそのまま配っていて、読み込みのあと自分のフォルダを消す作りのため、ファイルを足すとフォルダが残る。表記は同じReleaseのZIPと、インストーラーが入れるパッケージの中で見られる。
