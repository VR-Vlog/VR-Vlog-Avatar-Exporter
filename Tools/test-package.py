"""Exercise package isolation and diagnostic redaction with synthetic inputs."""
import importlib.util
import ast
import json
import os
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock


def load(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


package = load("build-package")
public = load("check-public-content")
unity_meta = load("unity_meta")


class UnityMetaTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.meta = self.root / "Example.cs.meta"

    def test_valid_guid_and_bom_are_accepted(self):
        self.meta.write_text("fileFormatVersion: 2\nguid: 0123456789ABCDEF0123456789abcdef\n", encoding="utf-8-sig")
        unity_meta.validate_meta_guids(self.root)

    def test_malformed_guid_reports_ignored_asset(self):
        # The first fixture reproduced Unity omitting NeutralShapeSampler.cs.
        for value in ("720af334c68d4a34b80e68321e35ff148", "a" * 31, "g" * 32, "", "a" * 32 + "\nguid: " + "b" * 32):
            with self.subTest(value=value):
                self.meta.write_text("fileFormatVersion: 2\nguid: " + value + "\n", encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "Invalid Unity GUID in Example.cs.meta"):
                    unity_meta.validate_meta_guids(self.root)
        self.meta.write_text("fileFormatVersion: 2\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Invalid Unity GUID in Example.cs.meta"):
            unity_meta.validate_meta_guids(self.root)

    def test_duplicate_guid_reports_both_assets(self):
        self.meta.write_text("guid: " + "a" * 32 + "\n", encoding="utf-8")
        (self.root / "Other.cs.meta").write_text("guid: " + "A" * 32 + "\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Duplicate Unity GUID: Example.cs.meta and Other.cs.meta"):
            unity_meta.validate_meta_guids(self.root)


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.git("init", "--quiet")
        for name in package.ROOT_FILES | package.LOCALE_FILES | package.DATA_FILES | package.VENDOR_FILES | {"Editor/Vendor/UniVRM/Shaders/Example.hlsl", "Editor/Example.cs", "Editor/Example.cs.meta", "Editor/Test.asmdef", "Editor/Example.shader", "Runtime.meta", "Runtime/Tracking.cs", "Runtime/Tracking.cs.meta", "Runtime/Tracking.asmdef", "ThirdPartyNotices/Example.md"}:
            self.write(name, name)
        self.version("0.11.12-beta.1")
        self.write("Documentation~/CloudTransfer.md", "prerelease cloud transfer guide")
        repository = Path(__file__).resolve().parents[1]
        for name in package.DEPENDENCY_PATCH_FILES | package.TRANSFER_DLL_PATHS:
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes((repository / name).read_bytes())
        self.git("add", ".")
        self.commit("2026-10-23T05:00:00Z")

    def test_preview_archive_pins_origin_without_changing_release_inputs(self):
        protocol = "Editor/LanTransfer/CloudTransferProtocol.cs"
        self.write(protocol, "// fixed service selection\n")
        self.write(protocol + ".meta", "fileFormatVersion: 2\n")
        manifest = json.loads((self.root / "package.json").read_text())
        manifest["displayName"] = "Test Exporter"
        self.write("package.json", json.dumps(manifest))
        self.git("add", ".")
        preview = self.root / "preview.zip"
        package.build(self.root, preview, qr_preview=True)
        with zipfile.ZipFile(preview) as archive:
            preview_time = archive.getinfo(protocol).date_time
            self.assertTrue(archive.read(protocol).startswith(b"#define VRVLOG_CLOUD_TRANSFER_PREVIEW\n"))
            self.assertEqual(archive.read("package.json"), (self.root / "package.json").read_bytes())
        self.assertEqual((self.root / protocol).read_text(), "// fixed service selection\n")
        release = self.root / "release.zip"
        package.build(self.root, release)
        with zipfile.ZipFile(release) as archive:
            self.assertFalse(archive.read(protocol).startswith(b"#define VRVLOG_CLOUD_TRANSFER_PREVIEW"))
            self.assertNotEqual(archive.getinfo(protocol).date_time, preview_time)
            self.assertEqual(json.loads(archive.read("package.json"))["version"], "0.11.12-beta.1")

    def git(self, *args):
        subprocess.run(["git", "-C", str(self.root), *args], check=True, capture_output=True)

    def commit(self, date):
        subprocess.run(["git", "-C", str(self.root), "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid",
                        "-c", "core.hooksPath=" + os.devnull,
                        "commit", "--quiet", "--allow-empty", "-m", "fixture"],
                       check=True, capture_output=True, env={**os.environ, "GIT_COMMITTER_DATE": date, "GIT_AUTHOR_DATE": date})

    def write(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def version(self, version):
        self.write("package.json", json.dumps({"name": "com.vrvlog.liltoon-vrm-exporter", "version": version}))

    def test_channel_policy_distinguishes_prerelease_from_build_metadata(self):
        for version, expected in [("0.11.12", False), ("0.11.12+beta.1", False),
                                  ("0.11.12-beta.1", True), ("0.11.13-rc.1+build.2", True)]:
            with self.subTest(version=version):
                self.version(version)
                names = set(package.build(self.root, self.root / "channel.zip"))
                self.assertEqual(package.prerelease(version), expected)
                self.assertEqual(package.TRANSFER_DLL_PATHS <= names, expected)
                self.assertEqual("Documentation~/CloudTransfer.md" in names, expected)
        for version in (None, "", "0.11.12 beta", "not-a-beta"):
            with self.subTest(invalid=version), self.assertRaisesRegex(ValueError, "semantic version"):
                package.prerelease(version)

    def test_export_only_beta_excludes_transfer_without_changing_its_channel(self):
        self.write("package.json", json.dumps({"name": "com.vrvlog.liltoon-vrm-exporter",
                                             "version": "0.11.15-beta.1", "vrvlogCloudTransfer": False}))
        names = set(package.build(self.root, self.root / "export-only-beta.zip"))
        self.assertTrue(package.prerelease("0.11.15-beta.1"))
        self.assertFalse(package.TRANSFER_DLL_PATHS & names)
        self.assertNotIn("Documentation~/CloudTransfer.md", names)

    def test_stable_from_one_zero_keeps_transfer_and_honors_opt_out(self):
        for version, enabled, expected in [("0.11.15", True, True), ("0.11.15", False, False),
                                           ("0.11.14", True, False), ("0.11.16", True, False), ("0.12.0", True, False),
                                           ("1.0.0", True, True), ("1.0.0", False, False), ("1.0.1", True, True),
                                           ("1.0.1", False, False), ("1.1.0", True, True), ("2.0.0", True, True),
                                           ("1.0.1+build.1", True, False)]:
            with self.subTest(version=version, enabled=enabled):
                self.write("package.json", json.dumps({"name": "com.vrvlog.liltoon-vrm-exporter",
                                                     "version": version, "vrvlogCloudTransfer": enabled}))
                names = set(package.build(self.root, self.root / "adoption.zip"))
                self.assertFalse(package.prerelease(version))
                self.assertEqual(package.TRANSFER_DLL_PATHS <= names, expected)
                self.assertEqual("Documentation~/CloudTransfer.md" in names, expected)

    def test_transfer_metadata_rejects_non_boolean_values(self):
        for value in (None, "false", 0, 1, []):
            with self.subTest(value=value):
                self.write("package.json", json.dumps({"name": "com.vrvlog.liltoon-vrm-exporter",
                                                     "version": "0.11.15-beta.1", "vrvlogCloudTransfer": value}))
                with self.assertRaisesRegex(ValueError, "must be a boolean"):
                    package.build(self.root, self.root / "invalid-transfer.zip")

    def test_stable_excludes_transfer_sources_dlls_guides_and_development_define(self):
        self.version("0.11.12")
        excluded = package.TRANSFER_FILES | {name + ".meta" for name in package.TRANSFER_FILES} | package.TRANSFER_DLL_PATHS | {
            "Editor/LanTransfer/CloudVrmTransferWindow.cs", "Editor/LanTransfer/CloudVrmTransferWindow.cs.meta",
            "Editor/LanTransfer/VRVlog.LanTransfer.Editor.asmdef", "Editor/LanTransfer/VRVlog.LanTransfer.Editor.asmdef.meta",
            "Editor/LanTransfer/AppTransferWindow.uxml", "Editor/LanTransfer/AppTransferWindow.uxml.meta",
            "Editor/LanTransfer/AppTransferWindow.uss", "Editor/LanTransfer/AppTransferWindow.uss.meta",
        } | {name + ".meta" for name in package.TRANSFER_DLL_PATHS}
        for name in excluded - package.TRANSFER_DLL_PATHS:
            self.write(name, "#if VRVLOG_CLOUD_TRANSFER_DEVELOPMENT\nCloudVrmTransferSession\n#endif")
        self.git("add", ".")
        names = set(package.build(self.root, self.root / "stable.zip"))
        self.assertFalse(names & excluded)
        self.assertTrue(package.ROOT_FILES <= names)

    def test_stable_editor_names_no_transfer_type_in_any_file(self):
        self.version("0.11.12")
        name = "Editor/LilToonExporterWindow.cs"
        self.write(name, "ordinary exporter")
        self.git("add", name)
        self.assertIn(name, package.build(self.root, self.root / "plain.zip"))
        literal = '"VRVlog.LilToonExporter.LanTransfer.CloudVrmTransferWindow, VRVlog.LanTransfer.Editor"'
        for text in (literal, "CloudVrmTransferSession", '"VRVlog.LanTransfer.Editor"',
                     r"Cloud\u0056rmTransferSession", "GUID:b15e228f27f843bdbdd4c2335be4354b"):
            for path in (name, "Editor/Elsewhere.cs"):
                with self.subTest(text=text, path=path):
                    self.write(name, "ordinary exporter")
                    self.write(path, text)
                    self.git("add", ".")
                    with self.assertRaisesRegex(ValueError, "QR transfer dependency"):
                        package.build(self.root, self.root / "rejected.zip")

    def test_repository_editor_without_transfer_names_no_transfer_type(self):
        repository = Path(__file__).resolve().parents[1]
        names = [name for name in package.tracked_files(repository) if package.included(name, transfer=False)]
        self.assertIn("Editor/AppTransferBoardPage.cs", names)
        self.assertFalse([name for name in names if name.startswith("Editor/LanTransfer/")])
        package.verify_no_transfer_dependencies({name: (repository / name).read_bytes() for name in names})

    def test_repository_zip_links_resolve(self):
        # The candidate build checks these only after main; 1.16.0 stopped there on a decision-record link.
        repository = Path(__file__).resolve().parents[1]
        archive = self.root / "repository.zip"
        package.build(repository, archive)
        load("build-release-candidate").check_zip_links(archive)

    def test_excludes_tracked_development_and_untracked_inputs(self):
        excluded = ["work/report.md", ".env", ".github/workflows/example.yml", "Tools/debug.py", "Tools/test-aao-vertex-buffer-patch.py", "Tools/test-aao-vertex-buffer-patch.py.meta", "Documentation~/DependencyPatches/debug.patch", "Tests/Editor/Test.cs", "Docs/ReleaseVerification.md", "Editor/private.vrm", "Editor/error.log", "Editor/private.cs.disabled", "Editor/Locales/private.json"]
        for name in excluded:
            self.write(name, "private example")
        self.git("add", ".")
        self.write("Editor/Untracked.cs", "not reviewed")
        archive = self.root / "package.zip"
        names = package.build(self.root, archive)
        self.assertTrue(package.ROOT_FILES <= set(names))
        self.assertTrue(package.LOCALE_FILES <= set(names))
        self.assertTrue(package.DATA_FILES <= set(names))
        self.assertTrue(package.DEPENDENCY_PATCH_FILES <= set(names))
        self.assertIn("Editor/Example.cs.meta", names)
        self.assertIn("Editor/Example.shader", names)
        self.assertIn("Runtime.meta", names)
        self.assertIn("Runtime/Tracking.cs", names)
        self.assertIn("Runtime/Tracking.cs.meta", names)
        self.assertIn("Runtime/Tracking.asmdef", names)
        self.assertIn("ThirdPartyNotices/Example.md", names)
        self.assertFalse(set(excluded) & set(names))
        self.assertNotIn("Editor/Untracked.cs", names)
        with zipfile.ZipFile(archive) as built:
            self.assertEqual(names, built.namelist())
            self.assertEqual(built.read("Editor/Example.cs"), b"Editor/Example.cs")
            for locale in package.LOCALE_ASSETS | package.DATA_ASSETS:
                self.assertEqual(built.read(locale), locale.encode("utf-8"))
        second = self.root / "second.zip"
        package.build(self.root, second)
        self.assertEqual(archive.read_bytes(), second.read_bytes())

    def test_each_commit_gives_its_entries_a_new_time(self):
        # Unity keeps an assembly's old DLL when its sources keep their times, so an update
        # that only changes content must not reuse the previous release's entry times.
        first = self.root / "first.zip"
        package.build(self.root, first)
        self.write("Editor/Example.cs", "changed content")
        self.git("add", ".")
        # ZIP times have two-second resolution, so the fixture uses even seconds.
        self.commit("2026-10-24T09:30:12Z")
        second = self.root / "second.zip"
        package.build(self.root, second)
        with zipfile.ZipFile(first) as before, zipfile.ZipFile(second) as after:
            self.assertEqual({entry.date_time for entry in before.infolist()}, {(2026, 10, 23, 5, 0, 0)})
            self.assertEqual({entry.date_time for entry in after.infolist()}, {(2026, 10, 24, 9, 30, 12)})

    def test_formats_sources_ship_without_their_nested_manifest(self):
        shipped = ["Formats.meta", "Formats/README.md", "Formats/README.md.meta", "Formats/Runtime.meta",
                   "Formats/Runtime/Format.cs", "Formats/Runtime/Format.cs.meta",
                   "Formats/Runtime/Formats.asmdef", "Formats/Runtime/Formats.asmdef.meta"]
        excluded = ["Formats/package.json", "Formats/package.json.meta", "Formats/Tools/debug.py", "Formats/notes.txt"]
        for name in shipped + excluded:
            self.write(name, name)
        self.git("add", ".")
        names = package.build(self.root, self.root / "package.zip")
        self.assertTrue(set(shipped) <= set(names))
        self.assertFalse(set(excluded) & set(names))
        self.assertEqual([name for name in names if name.endswith("package.json")], ["package.json"])

    def test_missing_required_file_fails(self):
        self.git("rm", "--cached", "LICENSE")
        with self.assertRaisesRegex(ValueError, "Required package files"):
            package.build(self.root, self.root / "invalid.zip")

    def test_archive_bytes_are_independent_of_host_os_and_zlib(self):
        # Include a UTF-8 filename and exact mixed-newline/binary payloads.
        # No checkout conversion or compressor may rewrite these bytes.
        inputs = {
            "Editor/Example.cs": b"first\r\nsecond\nthird\r\n",
            "Editor/Unicode_\u00e9.cs": "exact UTF-8 payload: \u8868\u60c5\n".encode("utf-8"),
            "Editor/Binary.shader": bytes(range(256)) * 32,
        }
        for name, content in inputs.items():
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        self.git("add", ".")
        native_zip_info = zipfile.ZipInfo
        native_zlib = zipfile.zlib
        reference = None
        for creator_system in (0, 3):
            for has_zlib in (True, False):
                with self.subTest(creator_system=creator_system, has_zlib=has_zlib):
                    class HostZipInfo(native_zip_info):
                        def __init__(self, *args, **kwargs):
                            super().__init__(*args, **kwargs)
                            self.create_system = creator_system

                    output = self.root / f"portable-{creator_system}-{has_zlib}.zip"
                    with mock.patch.object(zipfile, "ZipInfo", HostZipInfo), \
                            mock.patch.object(zipfile, "zlib", native_zlib if has_zlib else None):
                        names = package.build(self.root, output)
                    data = output.read_bytes()
                    if reference is None:
                        reference = data
                    self.assertEqual(data, reference)
                    with zipfile.ZipFile(output) as archive:
                        self.assertEqual(archive.namelist(), sorted(names))
                        self.assertEqual(archive.comment, b"")
                        for entry in archive.infolist():
                            self.assertEqual(entry.create_system, 3)
                            self.assertEqual(entry.compress_type, zipfile.ZIP_STORED)
                            self.assertEqual(entry.compress_size, entry.file_size)
                            self.assertEqual(entry.date_time, (2026, 10, 23, 5, 0, 0))
                            self.assertEqual(entry.external_attr, 0o100644 << 16)
                            self.assertEqual(entry.extra, b"")
                            self.assertEqual(entry.comment, b"")
                            self.assertEqual(archive.read(entry), (self.root / entry.filename).read_bytes())
                        for name, expected in inputs.items():
                            self.assertEqual(archive.read(name), expected)

    def test_cloud_transfer_and_exact_pinned_dlls_are_distributed(self):
        inputs = {
            "Editor/LanTransfer/CloudVrmTransferWindow.cs",
            "Editor/LanTransfer/CloudVrmTransferWindow.cs.meta",
            "Editor/LanTransfer/VRVlog.LanTransfer.Editor.asmdef",
            "Editor/LanTransfer/VRVlog.LanTransfer.Editor.asmdef.meta",
            "Editor/LanTransfer/AppTransferWindow.uxml", "Editor/LanTransfer/AppTransferWindow.uxml.meta",
            "Editor/LanTransfer/AppTransferWindow.uss", "Editor/LanTransfer/AppTransferWindow.uss.meta",
            "Editor/LanTransfer.meta",
        } | package.TRANSFER_DLL_PATHS | {name + ".meta" for name in package.TRANSFER_DLL_PATHS}
        for name in inputs:
            if name not in package.TRANSFER_DLL_PATHS:
                self.write(name, "reviewed cloud transfer input")
        self.git("add", ".")
        names = package.build(self.root, self.root / "cloud.zip")
        self.assertTrue(inputs <= set(names))
        with zipfile.ZipFile(self.root / "cloud.zip") as built:
            for name in inputs:
                self.assertEqual(built.read(name), (self.root / name).read_bytes())

    def test_repository_window_layout_ships_only_with_transfer(self):
        repository = Path(__file__).resolve().parents[1]
        layout = {"Editor/LanTransfer/AppTransferWindow.uxml", "Editor/LanTransfer/AppTransferWindow.uxml.meta",
                  "Editor/LanTransfer/AppTransferWindow.uss", "Editor/LanTransfer/AppTransferWindow.uss.meta",
                  "Editor/LanTransfer/AppTransferPreviewFirst.uxml", "Editor/LanTransfer/AppTransferPreviewFirst.uxml.meta",
                  "Editor/LanTransfer/AppTransferPreviewFirst.uss", "Editor/LanTransfer/AppTransferPreviewFirst.uss.meta"}
        for name in layout:
            self.assertTrue((repository / name).is_file(), name)
            self.assertTrue(package.included(name, transfer=True), name)
            self.assertFalse(package.included(name, transfer=False), name)

    def test_copied_and_arbitrary_dlls_cannot_be_distributed(self):
        excluded = {
            "Editor/Other/zxing.dll", "Editor/Other/zxing.dll.meta",
            "Runtime/Plugins/BouncyCastle.Cryptography.dll",
            "Runtime/Plugins/BouncyCastle.Cryptography.dll.meta",
            "Editor/arbitrary.dll", "Runtime/Plugins/renamed-transfer.dll",
        }
        for name in excluded:
            self.write(name, "synthetic DLL")
        self.git("add", ".")
        self.assertFalse(excluded & set(package.build(self.root, self.root / "isolated.zip")))

    def test_partial_transfer_dependency_set_is_rejected(self):
        name = sorted(package.TRANSFER_DLL_PATHS)[0]
        self.git("rm", "--cached", name)
        with self.assertRaisesRegex(ValueError, "All pinned transfer DLLs"):
            package.build(self.root, self.root / "invalid.zip")

    def test_both_missing_or_modified_transfer_dlls_are_rejected(self):
        for name in package.TRANSFER_DLL_PATHS:
            original = (self.root / name).read_bytes()
            self.write(name, "unexpected executable bytes")
            with self.assertRaisesRegex(ValueError, "Pinned transfer DLL hash mismatch"):
                package.build(self.root, self.root / "modified.zip")
            (self.root / name).write_bytes(original)
        for name in package.TRANSFER_DLL_PATHS:
            self.git("rm", "--cached", name)
        with self.assertRaisesRegex(ValueError, "All pinned transfer DLLs"):
            package.build(self.root, self.root / "missing.zip")

    def test_unreadable_shipped_source_cannot_bypass_transfer_verification(self):
        name = "Editor/Unexpected.cs"
        (self.root / name).write_bytes(b"\xff\xfe" + "CloudVrmTransferSession".encode("utf-16-le"))
        self.git("add", name)
        with self.assertRaisesRegex(ValueError, "Package source must be UTF-8"):
            package.build(self.root, self.root / "invalid-encoding.zip")

    def test_bundled_univrm_ships_whole_without_widening_other_folders(self):
        vendored = ["Editor/Vendor/UniVRM/Shaders/Example.hlsl", "Editor/Vendor/UniVRM/Shaders/Example.hlsl.meta",
                    "Editor/Vendor/UniVRM/Resources/Pose.asset", "Editor/Vendor/UniVRM/Resources/Pose.asset.meta",
                    "Editor/Vendor/UniVRM/LICENSE.txt.meta", "Editor/Vendor/UniVRM/VERSION.json.meta"]
        outside = ["Editor/Example.hlsl", "Editor/Pose.asset", "Editor/notes.txt", "Editor/data.json",
                   "Runtime/Example.hlsl", "Tools/Vendor/UniVRM/LICENSE.txt"]
        for name in vendored + outside:
            self.write(name, name)
        self.git("add", ".")
        archive = self.root / "package.zip"
        names = package.build(self.root, archive)
        self.assertTrue(package.VENDOR_FILES <= set(names))
        self.assertTrue(set(vendored) <= set(names))
        self.assertFalse(set(outside) & set(names))
        with zipfile.ZipFile(archive) as built:
            self.assertEqual(built.read("Editor/Vendor/UniVRM/LICENSE.txt"), b"Editor/Vendor/UniVRM/LICENSE.txt")
            self.assertIn("Editor/Vendor/UniVRM/Shaders/Example.hlsl", built.namelist())

    def test_missing_bundled_univrm_license_or_shader_include_fails(self):
        for name in ["Editor/Vendor/UniVRM/LICENSE.txt", "Editor/Vendor/UniVRM/Shaders/Example.hlsl"]:
            with self.subTest(name=name):
                self.git("rm", "--cached", name)
                with self.assertRaisesRegex(ValueError, "Required package files"):
                    package.build(self.root, self.root / "invalid.zip")
                self.git("add", name)

    def test_repository_bundles_the_univrm_license_and_shader_includes(self):
        repository = Path(__file__).resolve().parents[1]
        self.assertTrue(package.included("Editor/Vendor/UniVRM/LICENSE.txt"))
        self.assertIn("Permission is hereby granted",
                      (repository / "Editor/Vendor/UniVRM/LICENSE.txt").read_text(encoding="utf-8"))
        shaders = sorted((repository / "Editor/Vendor/UniVRM").rglob("*.hlsl"))
        self.assertTrue(shaders)
        self.assertTrue(all(package.included(path.relative_to(repository).as_posix()) for path in shaders))

    def test_missing_locale_asset_fails(self):
        self.git("rm", "--cached", "Editor/Locales/ExporterLocale_ko.json")
        with self.assertRaisesRegex(ValueError, "Required package files"):
            package.build(self.root, self.root / "invalid.zip")

    def test_shipped_patch_tool_provenance_and_exact_allowlist(self):
        archive = self.root / "package.zip"
        names = package.build(self.root, archive)
        self.assertEqual({name for name in names if name.startswith("Tools/")},
                         {"Tools/patch-aao-vertex-buffer.py", "Tools/patch-aao-vertex-buffer.py.meta"})
        with zipfile.ZipFile(archive) as built:
            for name in package.DEPENDENCY_PATCH_FILES:
                self.assertEqual(built.read(name), (self.root / name).read_bytes())
            tree = ast.parse(built.read("Tools/patch-aao-vertex-buffer.py").decode("utf-8"))
            expected = {
                "PACKAGE_NAME": "com.anatawa12.avatar-optimizer", "PACKAGE_VERSION": "1.9.20",
                "PATCH_ID": "vrvlog.aao-1.9.20.vertex-buffer-dispose.1",
                "UPSTREAM_COMMIT": "439a56aae2cc744c2a1590e79067353879496b8e",
                "ORIGINAL_SHA256": "fc6d349153753d83b9e588727ce3328ef3db6c4f185668d8a6a73218a4a3a4af",
                "PATCHED_SHA256": "7c002a439e4a19f83f47f8db1f43db16ec1016cbad933f691004f114671516d2",
            }
            actual = {node.targets[0].id: ast.literal_eval(node.value) for node in tree.body
                      if isinstance(node, ast.Assign) and isinstance(node.targets[0], ast.Name)
                      and node.targets[0].id in expected}
            self.assertEqual(actual, expected)
            readme = built.read("Documentation~/DependencyPatches/README.md").decode("utf-8")
            for key in ["PACKAGE_VERSION", "PATCH_ID", "UPSTREAM_COMMIT", "ORIGINAL_SHA256", "PATCHED_SHA256"]:
                self.assertIn(expected[key], readme)
            diff = built.read("Documentation~/DependencyPatches/aao-1.9.20-dispose-vertex-buffer.patch").decode("utf-8")
            self.assertIn("-                var vertexBuffer = mesh.GetVertexBuffer(i);", diff)
            self.assertIn("+                using var vertexBuffer = mesh.GetVertexBuffer(i);", diff)
            self.assertIn("Copyright (c) 2022 anatawa12", built.read("Documentation~/DependencyPatches/AAO-LICENSE.txt").decode("utf-8"))

    def test_missing_required_dependency_patch_file_fails(self):
        for name in ["Tools/patch-aao-vertex-buffer.py", "Documentation~/DependencyPatches/AAO-LICENSE.txt"]:
            with self.subTest(name=name):
                self.git("rm", "--cached", name)
                with self.assertRaisesRegex(ValueError, "Required package files"):
                    package.build(self.root, self.root / "invalid.zip")
                self.git("add", name)

    def test_content_check_labels_without_values(self):
        token = "ghp_" + "a" * 36
        findings = public.inspect("Editor/Example.cs", ("credential=" + token).encode())
        self.assertEqual(findings, [(1, "access token")])
        self.assertNotIn(token, repr(findings))
        self.assertEqual(public.inspect("work/sample.vrm", b"\0data"), [(0, "private/local input type")])
        self.assertEqual(public.inspect("README.md", b"https://example.com/guide"), [])

    def test_symlink_is_not_packaged(self):
        self.write("private-input.txt", "private fixture")
        link = self.root / "Editor/Linked.cs"
        try:
            link.symlink_to(self.root / "private-input.txt")
        except OSError:
            self.skipTest("Host does not permit creating symlinks")
        self.git("add", "Editor/Linked.cs")
        with self.assertRaisesRegex(ValueError, "Symlinks"):
            package.build(self.root, self.root / "invalid.zip")

    def test_nul_and_unicode_text_cannot_bypass_content_checks(self):
        token = "ghp_" + "a" * 36
        content = "example\ncredential=" + token
        for encoding in ["utf-8-sig", "utf-16", "utf-16-le", "utf-16-be", "utf-32", "utf-32-le", "utf-32-be"]:
            with self.subTest(encoding=encoding):
                findings = public.inspect("example.txt", content.encode(encoding))
                self.assertIn((2, "access token"), findings)
                self.assertNotIn(token, repr(findings))
        self.assertIn((1, "access token"), public.inspect("example.bin", b"\0" + token.encode()))
        for encoding in ["utf-16", "utf-32"]:
            with self.subTest(nul_prefix=encoding):
                self.assertIn((1, "access token"), public.inspect("example.txt", ("\0credential=" + token).encode(encoding)))


if __name__ == "__main__":
    unittest.main()
