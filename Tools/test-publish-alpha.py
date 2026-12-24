"""Exercise the alpha publication gates without contacting GitHub."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path
from unittest import mock

spec = importlib.util.spec_from_file_location("publish_alpha", Path(__file__).with_name("publish-alpha.py"))
alpha = importlib.util.module_from_spec(spec)
spec.loader.exec_module(alpha)

COMMIT = "a" * 40
VERSION = "3.0.0-alpha.1"


class FakeGitHub:
    """Answers the few gh calls the tool makes and records them."""
    def __init__(self, tip=COMMIT, tags=(), releases=(), corrupt=False, prerelease=True, moves_latest=False):
        self.tip, self.tags, self.releases = tip, tags, releases
        self.corrupt, self.prerelease, self.moves_latest = corrupt, prerelease, moves_latest
        self.calls, self.assets, self.public = [], {}, False

    def __call__(self, *arguments):
        self.calls.append(arguments)
        if arguments[0] == "api":
            path = arguments[1]
            if "/git/ref/heads/" in path:
                assert path.endswith("/alpha/3.0.0")
                return json.dumps({"object": {"sha": self.tip}})
            if "/git/matching-refs/" in path:
                return json.dumps([{"ref": "refs/tags/" + tag} for tag in self.tags])
            if path.endswith("/releases/latest"):
                return json.dumps({"tag_name": "v" + VERSION if self.public and self.moves_latest else "v2.3.1"})
            if "/releases?" in path:
                return json.dumps([{"tag_name": tag} for tag in self.releases])
            return json.dumps({"sha": self.tip})
        action = arguments[1]
        if action == "create":
            self.assets = {Path(name).name: Path(name).read_bytes() for name in arguments[3:5]}
        elif action == "download":
            folder = Path(arguments[arguments.index("--dir") + 1])
            folder.mkdir()
            for name, data in self.assets.items():
                (folder / name).write_bytes(b"broken" if self.corrupt else data)
        elif action == "edit":
            self.public = True
        elif action == "view":
            return json.dumps({"isDraft": not self.public, "isPrerelease": self.prerelease})
        return ""


class PublishAlphaTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.assets = [Path(temporary.name) / name for name in ("package.zip", "installer.unitypackage")]
        for path in self.assets:
            path.write_bytes(path.name.encode())

    def test_accepts_only_alpha_versions(self):
        self.assertEqual("alpha/3.0.0", alpha.alpha_branch(VERSION))
        for version in ("3.0.0", "3.0.0-beta.1", "3.0.0-alpha.01", "3.0.0-alpha", "3.0.0-alpha.1+x", "v3.0.0-alpha.1"):
            with self.assertRaises(ValueError, msg=version):
                alpha.alpha_branch(version)

    def test_reads_only_the_notes_of_the_version(self):
        self.assertEqual("- a", alpha.release_notes(f"# log\n\n## {VERSION}\n\n- a\n\n## 2.3.1\n\n- b\n", VERSION))
        for text in ("# log\n\n## 2.3.1\n\n- b\n", f"## {VERSION}\n\n## 2.3.1\n\n- b\n", f"## {VERSION}0\n\n- c\n"):
            with self.assertRaises(ValueError):
                alpha.release_notes(text, VERSION)

    def test_rejects_a_moved_branch_and_used_versions(self):
        alpha.check_remote(VERSION, COMMIT, FakeGitHub(tags=("v3.0.0-alpha.10",)))
        for github in (FakeGitHub(tip="b" * 40), FakeGitHub(tags=("v" + VERSION,)), FakeGitHub(releases=("v" + VERSION,))):
            with self.assertRaises(ValueError):
                alpha.check_remote(VERSION, COMMIT, github)

    def test_publishes_a_prerelease_after_comparing_the_draft(self):
        github = FakeGitHub()
        self.assertEqual("v2.3.1", alpha.publish(VERSION, COMMIT, "- a", self.assets, github))
        actions = [call[1] for call in github.calls if call[0] == "release"]
        self.assertEqual(["create", "download", "edit", "view"], actions)
        create, edit = (next(call for call in github.calls if call[1] == name) for name in ("create", "edit"))
        for flag in ("--draft", "--prerelease", "--latest=false", COMMIT):
            self.assertIn(flag, create)
        for flag in ("--draft=false", "--prerelease", "--latest=false"):
            self.assertIn(flag, edit)

    def test_keeps_the_draft_when_the_upload_differs(self):
        github = FakeGitHub(corrupt=True)
        with self.assertRaises(ValueError):
            alpha.publish(VERSION, COMMIT, "- a", self.assets, github)
        self.assertFalse(github.public)

    def test_reports_a_wrong_result_after_publication(self):
        for github in (FakeGitHub(prerelease=False), FakeGitHub(moves_latest=True), FakeGitHub(tip="b" * 40)):
            with self.assertRaises(ValueError):
                alpha.publish(VERSION, COMMIT, "- a", self.assets, github)

    def test_publishes_only_the_checked_files_and_only_when_asked(self):
        root = self.assets[0].parent
        (root / "CHANGELOG.md").write_text(f"## {VERSION}\n\n- a\n", encoding="utf-8")
        (root / "report.json").write_text("{}", encoding="utf-8")
        common = ["--source", str(root), "--commit", COMMIT, "--report", str(root / "report.json")]
        package, installer = (alpha.sha256(path) for path in self.assets)
        hashes = ["--package-sha256", package, "--installer-sha256", installer]
        with mock.patch.object(alpha, "build", return_value=(VERSION, self.assets)), \
                mock.patch.object(alpha, "check_remote"), \
                mock.patch.object(alpha, "publish", return_value="v2.3.1") as publish:
            alpha.main(common)
            for wrong in (["--publish"], ["--publish", *hashes[:2]],
                          ["--publish", *hashes[:3], "0" * 64], ["--publish", "--package-sha256", "0" * 64, *hashes[2:]]):
                with self.assertRaises(SystemExit, msg=wrong):
                    alpha.main([*common, *wrong])
            publish.assert_not_called()
            alpha.main([*common, *hashes, "--publish"])
            publish.assert_called_once_with(VERSION, COMMIT, "- a", self.assets)


if __name__ == "__main__":
    unittest.main()
