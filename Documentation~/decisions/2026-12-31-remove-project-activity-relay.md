# 開発管理Projectへの変更通知を外し、同期だけで更新する

- 日付: 2026-12-31
- 対象: `.github/workflows/project-activity-relay.yml`・`Tools/check-pipeline.py`・`Tools/test-pipeline.py`

## 背景

Issue・PR・リリースが変わるたびに、中央のリポジトリへ開発管理Projectの再照合を頼む通知のワークフローがあった。この通知は使っておらず、開発管理Projectは中央の同期がExporterの分もまとめて読み直して更新している。

## 決定

- 通知のワークフローと、それ専用の検査（`check-pipeline.py` の通知用の検査）・テスト（`test-pipeline.py` の通知用のテスト）を外す。ほかのワークフローの検査・テストは変えない。
- 開発管理Projectは、中央の同期だけで更新する。変更がProjectに出るまで時間が空き、数時間かかることもある。
- 戻すときは、この変更を取り消す。

## 確かめたこと

- `Tools/check-pipeline.py`・`Tools/test-pipeline.py` が通る。
- 外したファイル名・通知用の変数名への参照が、ワークフローと検査・テストに残っていない。
