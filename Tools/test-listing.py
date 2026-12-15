"""Exercise stable/beta listing identity, package hashes and publication guards."""
import copy
import hashlib
import importlib.util
import io
import json
import unittest
import zipfile
from pathlib import Path

spec = importlib.util.spec_from_file_location("listing_check", Path(__file__).with_name("check-listing.py"))
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)


class ListingTests(unittest.TestCase):
    def setUp(self):
        self.package = {"name": check.EXPORTER, "version": "0.11.11-beta.1",
                        "vpmDependencies": {}}
        self.source = {"id": "com.vrvlog.packages", "url": "https://example.invalid/index.json"}
        self.listing = dict(self.source, packages={})
        self.zips = {}
        for name, version in [(check.EXPORTER, "0.11.11"), (check.EXPORTER, "0.11.11-beta.1")]:
            manifest = dict(self.package, version=version) if name == check.EXPORTER else {"name": name, "version": version}
            url = f"https://github.com/{check.REPOSITORY}/releases/download/v0.11.11-beta.1/{name}-{version}.zip"
            if name == check.EXPORTER:
                url = f"https://github.com/{check.REPOSITORY}/releases/download/v{version}/{name}-{version}.zip"
            data = self.archive(manifest)
            self.zips[url] = data
            entry = dict(manifest, url=url, zipSHA256=hashlib.sha256(data).hexdigest())
            self.listing["packages"].setdefault(name, {"versions": {}})["versions"][version] = entry

    @staticmethod
    def archive(manifest, root="package.json"):
        stream = io.BytesIO()
        with zipfile.ZipFile(stream, "w") as archive:
            archive.writestr(root, json.dumps(manifest))
        return stream.getvalue()

    def run_check(self, **kwargs):
        return check.validate(self.listing, self.package, self.source,
                              read_zip=self.zips.__getitem__, **kwargs)

    def current(self):
        return self.listing["packages"][check.EXPORTER]["versions"][self.package["version"]]

    def test_stable_and_beta_are_verified(self):
        result = self.run_check()
        self.assertEqual("passed", result["status"])
        self.assertEqual(2, len(result["verifiedPackages"]))
        self.assertEqual("0.11.11", result["preservedStableVersion"])

    def test_loopback_fixture_uses_the_same_hash_and_manifest_checks(self):
        for group in self.listing["packages"].values():
            for entry in group["versions"].values():
                old = entry["url"]
                entry["url"] = f"{check.FIXTURE_BASE}/{entry['name']}-{entry['version']}.zip"
                self.zips[entry["url"]] = self.zips[old]
        self.assertEqual(2, len(self.run_check(fixture_base=check.FIXTURE_BASE)["verifiedPackages"]))

    def test_missing_current_or_stable_is_rejected(self):
        for version in ("0.11.11", self.package["version"]):
            with self.subTest(version=version):
                saved = self.listing["packages"][check.EXPORTER]["versions"].pop(version)
                with self.assertRaisesRegex(ValueError, "Missing listed package"):
                    self.run_check()
                self.listing["packages"][check.EXPORTER]["versions"][version] = saved

    def test_version_key_cannot_hide_another_manifest(self):
        self.current()["version"] = "0.11.11"
        with self.assertRaisesRegex(ValueError, "version key and manifest disagree"):
            self.run_check()

    def test_missing_or_changed_zip_hash_is_rejected(self):
        for digest in (None, "", "a" * 63, "A" * 64, "a" * 64):
            with self.subTest(digest=digest):
                self.current()["zipSHA256"] = digest
                with self.assertRaises(ValueError):
                    self.run_check()

    def test_valid_hash_cannot_hide_a_different_downloaded_version(self):
        entry = self.current()
        data = self.archive(dict(self.package, version="0.11.11"))
        self.zips[entry["url"]] = data
        entry["zipSHA256"] = hashlib.sha256(data).hexdigest()
        with self.assertRaisesRegex(ValueError, "Downloaded package identity differs"):
            self.run_check()

    def test_nested_manifest_is_not_an_installable_vpm_zip(self):
        entry = self.current()
        data = self.archive(self.package, root="package/package.json")
        self.zips[entry["url"]] = data
        entry["zipSHA256"] = hashlib.sha256(data).hexdigest()
        with self.assertRaisesRegex(ValueError, "one root package.json"):
            self.run_check()

    def test_current_dependency_policy_must_match_zip_and_listing(self):
        for change_zip in (False, True):
            with self.subTest(change_zip=change_zip):
                entry = self.current()
                saved = copy.deepcopy(entry)
                if change_zip:
                    data = self.archive(dict(self.package, vpmDependencies={"other.package": "1.0.x"}))
                    self.zips[entry["url"]] = data
                    entry["zipSHA256"] = hashlib.sha256(data).hexdigest()
                else:
                    entry["vpmDependencies"] = {"other.package": "1.0.x"}
                with self.assertRaisesRegex(ValueError, "dependency policy differs"):
                    self.run_check()
                entry.update(saved)

    def test_foreign_tag_asset_host_or_query_is_rejected_before_download(self):
        entry = self.current()
        original = entry["url"]
        for url in (original.replace("github.com", "example.invalid"), original.replace("https:", "http:"),
                    original.replace("/v0.11.11-beta.1/", "/v0.11.11/"), original + "?token=private",
                    original.replace(".zip", ".unitypackage")):
            with self.subTest(url=url):
                entry["url"] = url
                with self.assertRaises(ValueError):
                    self.run_check()
        entry["url"] = original

    def test_fixture_mode_cannot_enable_arbitrary_http_downloads(self):
        with self.assertRaisesRegex(ValueError, "explicit loopback fixture"):
            self.run_check(fixture_base="http://example.invalid/release")

    def test_generated_listing_identity_is_preserved(self):
        self.listing["id"] = "another.repository"
        with self.assertRaisesRegex(ValueError, "listing identity differs"):
            self.run_check()


    def add_dependency(self, name, version, dependencies=None, repository=None):
        repository = repository or check.DEPENDENCY_REPOSITORIES[name]
        manifest = {"name": name, "version": version, "vpmDependencies": dependencies or {}}
        url = f"https://github.com/{repository}/releases/download/{version}/{name}-{version}.zip"
        data = self.archive(manifest)
        self.zips[url] = data
        entry = dict(manifest, url=url, zipSHA256=hashlib.sha256(data).hexdigest())
        self.listing["packages"].setdefault(name, {"versions": {}})["versions"][version] = entry
        return entry

    def depend_on_optimizer(self):
        aao, ndmf = check.DEPENDENCY_REPOSITORIES
        self.package["vpmDependencies"] = {aao: ">=1.7.0"}
        self.current()["vpmDependencies"] = dict(self.package["vpmDependencies"])
        data = self.archive(dict(self.package))
        self.zips[self.current()["url"]] = data
        self.current()["zipSHA256"] = hashlib.sha256(data).hexdigest()
        self.add_dependency(aao, "1.9.24", {ndmf: ">=1.8.0 <2.0.0", "com.vrchat.avatars": ">=3.7.0 <3.11.0"})
        self.add_dependency(aao, "1.9.25", {ndmf: ">=1.8.0 <2.0.0", "com.vrchat.avatars": ">=3.7.0 <3.11.0"})
        self.add_dependency(aao, "2.0.0-beta.1", {ndmf: ">=1.8.0 <2.0.0"})
        self.add_dependency(ndmf, "1.15.1")
        return aao, ndmf

    def test_dependencies_and_theirs_resolve_from_the_listing(self):
        aao, ndmf = self.depend_on_optimizer()
        verified = [(row["name"], row["version"]) for row in self.run_check()["verifiedPackages"]]
        self.assertEqual([(aao, "1.9.25"), (ndmf, "1.15.1")], verified[2:])

    def test_a_dependency_missing_from_the_listing_is_rejected(self):
        aao, ndmf = self.depend_on_optimizer()
        for name in (aao, ndmf):
            with self.subTest(name=name):
                saved = self.listing["packages"].pop(name)
                with self.assertRaisesRegex(ValueError, "No listed version satisfies"):
                    self.run_check()
                self.listing["packages"][name] = saved

    def test_only_a_prerelease_or_an_older_version_does_not_satisfy(self):
        aao, ndmf = self.depend_on_optimizer()
        self.listing["packages"][ndmf]["versions"] = {}
        self.add_dependency(ndmf, "1.7.9")
        self.add_dependency(ndmf, "2.0.0-beta.1")
        with self.assertRaisesRegex(ValueError, "No listed version satisfies"):
            self.run_check()

    def test_a_dependency_zip_comes_only_from_its_authors_releases(self):
        aao, ndmf = self.depend_on_optimizer()
        entry = self.listing["packages"][ndmf]["versions"]["1.15.1"]
        original = entry["url"]
        for url in (original.replace("bdunderscore/ndmf", check.REPOSITORY),
                    original.replace("bdunderscore/ndmf", "anatawa12/AvatarOptimizer"),
                    original.replace("github.com", "example.invalid"), original + "?x=1",
                    original.replace("/1.15.1/", "/"), original.replace("ndmf-1.15.1", "ndmf-1.15.0")):
            with self.subTest(url=url):
                entry["url"] = url
                self.zips.setdefault(url, self.zips[original])
                with self.assertRaises(ValueError):
                    self.run_check()
        entry["url"] = original

    def test_a_dependency_without_an_approved_source_is_rejected(self):
        self.depend_on_optimizer()
        self.package["vpmDependencies"]["other.package"] = ">=1.0.0"
        self.current()["vpmDependencies"] = dict(self.package["vpmDependencies"])
        data = self.archive(dict(self.package))
        self.zips[self.current()["url"]] = data
        self.current()["zipSHA256"] = hashlib.sha256(data).hexdigest()
        with self.assertRaisesRegex(ValueError, "no approved listing source"):
            self.run_check()

    def test_the_fixture_lists_only_the_exporter(self):
        self.depend_on_optimizer()
        for name in list(self.listing["packages"]):
            if name != check.EXPORTER:
                del self.listing["packages"][name]
        for entry in self.listing["packages"][check.EXPORTER]["versions"].values():
            old = entry["url"]
            entry["url"] = f"{check.FIXTURE_BASE}/{entry['name']}-{entry['version']}.zip"
            self.zips[entry["url"]] = self.zips[old]
        self.assertEqual(2, len(self.run_check(fixture_base=check.FIXTURE_BASE)["verifiedPackages"]))

    def test_version_ranges(self):
        for version, constraint, expected in (("1.9.25", ">=1.7.0", True), ("1.7.0", ">=1.7.0", True),
                                              ("1.6.9", ">=1.7.0", False), ("1.15.1", ">=1.8.0 <2.0.0", True),
                                              ("2.0.0", ">=1.8.0 <2.0.0", False), ("2.0.0-beta.1", ">=1.8.0", False),
                                              ("1.2.3", "1.2.3", True), ("1.2.4", "<=1.2.3", False)):
            with self.subTest(version=version, constraint=constraint):
                self.assertEqual(expected, check.satisfies(version, constraint))
        with self.assertRaisesRegex(ValueError, "Unsupported dependency range"):
            check.satisfies("1.0.0", "^1.0.0")

    def test_the_repository_lists_the_dependencies_from_their_authors(self):
        root = Path(__file__).resolve().parents[1]
        package = json.loads((root / "package.json").read_text(encoding="utf-8"))
        source = json.loads((root / "source.json").read_text(encoding="utf-8"))
        listed = {entry["id"]: entry["releases"] for entry in source.get("packages", [])}
        self.assertEqual(set(check.DEPENDENCY_REPOSITORIES), set(listed))
        for name, urls in listed.items():
            self.assertTrue(urls)
            for url in urls:
                version = url.rsplit("/", 2)[-2].lstrip("v")
                self.assertEqual(f"https://github.com/{check.DEPENDENCY_REPOSITORIES[name]}/releases/download/"
                                 f"{url.rsplit('/', 2)[-2]}/{name}-{version}.zip", url)
        for name, constraint in package["vpmDependencies"].items():
            self.assertTrue(any(check.satisfies(url.rsplit("/", 2)[-2].lstrip("v"), constraint) for url in listed[name]))

if __name__ == "__main__":
    unittest.main()
