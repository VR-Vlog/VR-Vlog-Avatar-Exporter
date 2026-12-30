# 試験版（alpha）の公開をスクリプトにする

- 日付: 2026-12-24
- 対象: `Tools/publish-alpha.py`・`Tools/test-publish-alpha.py`・`Tools/run-validation.py`・`Documentation~/DevelopmentPipeline.md`

## 背景

試験版はmainにもdevelopにも入れないブランチから出すので、mainのbeta・stableだけを受け付ける **Release VPM Packages** では公開できず、手作業だった。公開した版は取り下げもZIPの差し替えもできないため、手順の抜けがそのまま利用者に届く。

## 決定

- 手元で動かすスクリプトにする。workflowにすると、main以外のブランチからリリースを書ける権限が増えるため。
- 候補の作成と検査は、既存の `build-release-candidate.py` と `build-installer.py` をそのまま使う。
- 下書きに上げ、取り直したファイルのSHA-256を突き合わせてから公開する。常に `--prerelease --latest=false` を付け、公開のあとに最新の安定版が変わっていないことを確かめる。
- alphaのタグからのサイトの配置は許可しない。alphaのブランチの `Website/` が公式サイトに出るのを避けるため。一覧はmainから更新する。
- 既定では作って検査するだけにし、`--publish` と、確かめたZIPとインストーラーのSHA-256を渡したときだけ公開する。
