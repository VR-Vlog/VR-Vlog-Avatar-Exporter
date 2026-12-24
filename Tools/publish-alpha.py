"""Publish one X.Y.Z-alpha.N test version as a GitHub prerelease, without moving the stable latest release.

Alpha versions live on their own alpha/X.Y.Z branch, never on main or develop, so the main-only
"Release VPM Packages" workflow does not publish them. Without --publish this only builds and checks
the ZIP and the installer. A published version cannot be withdrawn or replaced; fix it in the next alpha.
"""
import argparse
import hashlib
import importlib.util
import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
REPOSITORY = "VR-Vlog/VR-Vlog-Avatar-Exporter"
NUMBER = r"(?:0|[1-9][0-9]*)"
ALPHA = re.compile(rf"({NUMBER}\.{NUMBER}\.{NUMBER})-alpha\.{NUMBER}")
NAME = "com.vrvlog.liltoon-vrm-exporter"


def gh(*arguments):
    result = subprocess.run(["gh", *arguments], stdout=subprocess.PIPE, text=True, encoding="utf-8", timeout=300)
    result.check_returncode()  # gh has already written the reason to stderr
    return result.stdout


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def load_tool(root, name):
    spec = importlib.util.spec_from_file_location(name, root / "Tools" / (name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def alpha_branch(version):
    match = ALPHA.fullmatch(version)
    if not match:
        raise ValueError("Only X.Y.Z-alpha.N versions are published here: " + version)
    return "alpha/" + match[1]


def release_notes(changelog, version):
    parts = changelog.split("## " + version + "\n", 1)
    notes = parts[1].split("\n## ", 1)[0].strip() if len(parts) == 2 else ""
    if not notes:
        raise ValueError("CHANGELOG.md has no notes for " + version)
    return notes


def check_remote(version, commit, call=gh):
    """The reviewed commit must be the tip of the alpha branch, and the version must be unused."""
    tip = json.loads(call("api", f"repos/{REPOSITORY}/git/ref/heads/{alpha_branch(version)}"))["object"]["sha"]
    if tip != commit:
        raise ValueError("The alpha branch has moved: " + tip)
    tags = json.loads(call("api", f"repos/{REPOSITORY}/git/matching-refs/tags/v{version}"))
    if any(tag["ref"] == "refs/tags/v" + version for tag in tags):
        raise ValueError("The tag already exists: v" + version)
    # Tags do not show drafts, so an unfinished earlier attempt is looked up by its name.
    releases = json.loads(call("api", f"repos/{REPOSITORY}/releases?per_page=100"))
    if any(release["tag_name"] == "v" + version for release in releases):
        raise ValueError("A release or draft already exists: v" + version)


def latest(call=gh):
    return json.loads(call("api", f"repos/{REPOSITORY}/releases/latest"))["tag_name"]


def build(root, output, report, commit):
    """The candidate builder checks the commit, a clean tree, the host checks, the links and the notices."""
    metadata = load_tool(root, "build-release-candidate").build(root, output, report, commit)
    version = metadata["version"]
    alpha_branch(version)
    installer = output / f"{NAME}-installer-{version}.unitypackage"
    package = json.loads((root / "package.json").read_text(encoding="utf-8"))
    load_tool(root, "build-installer").build(package, installer)
    assets = [output / metadata["package"], installer]
    subprocess.run([sys.executable, str(root / "Tools/oss_notices.py"), "check", "--root", str(root),
                    *(part for path in assets for part in ("--artifact", str(path)))], check=True)
    return version, assets


def publish(version, commit, notes, assets, call=gh):
    """Upload to a draft, compare the uploaded bytes, and only then make it public."""
    tag, repo = "v" + version, ["--repo", REPOSITORY]
    stable = latest(call)
    with tempfile.TemporaryDirectory(prefix="exporter-alpha-") as directory:
        notes_file = Path(directory) / "notes.md"
        notes_file.write_text(notes, encoding="utf-8")
        call("release", "create", tag, *map(str, assets), *repo, "--draft", "--prerelease", "--latest=false",
             "--target", commit, "--title", "VR Vlog lilToon VRM Exporter " + version,
             "--notes-file", str(notes_file))
        uploaded = Path(directory) / "uploaded"
        call("release", "download", tag, *repo, "--dir", str(uploaded))
        if {path.name: sha256(path) for path in uploaded.iterdir()} != {path.name: sha256(path) for path in assets}:
            raise ValueError("The uploaded files differ; the release is still a draft and nothing was published")
    print("Publishing the checked draft; if anything fails from here on, look at the release before retrying")
    call("release", "edit", tag, *repo, "--draft=false", "--prerelease", "--latest=false")
    release = json.loads(call("release", "view", tag, *repo, "--json", "isDraft,isPrerelease"))
    target = json.loads(call("api", f"repos/{REPOSITORY}/commits/{tag}"))["sha"]
    if release["isDraft"] or not release["isPrerelease"] or target != commit or latest(call) != stable:
        raise ValueError("Published, but the prerelease flag, the tag commit or the stable latest release is wrong")
    return stable


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=ROOT, help="clean checkout of the alpha commit")
    parser.add_argument("--commit", required=True, help="full reviewed commit SHA")
    parser.add_argument("--report", type=Path, required=True, help="receipt of Tools/run-validation.py for that commit")
    parser.add_argument("--output", type=Path, default=Path("work/alpha"), help="empty folder under the source's work/")
    parser.add_argument("--package-sha256", help="SHA-256 of the ZIP that was tested; required with --publish")
    parser.add_argument("--installer-sha256", help="SHA-256 of the installer that was checked; required with --publish")
    parser.add_argument("--publish", action="store_true")
    args = parser.parse_args(argv)
    if args.publish and not (args.package_sha256 and args.installer_sha256):
        parser.error("--publish needs --package-sha256 and --installer-sha256")
    source = args.source.resolve()
    version, assets = build(source, args.output, json.loads(args.report.read_text(encoding="utf-8")), args.commit)
    for path, expected in zip(assets, (args.package_sha256, args.installer_sha256)):
        if expected and sha256(path) != expected:
            raise SystemExit(f"The built file differs from the checked one: {path.name} {sha256(path)}")
    notes = release_notes((source / "CHANGELOG.md").read_text(encoding="utf-8"), version)
    for path in assets:
        print(sha256(path), path)
    check_remote(version, args.commit)
    if not args.publish:
        print("Checked v" + version + "; nothing was published. Add --publish to publish it.")
        return
    stable = publish(version, args.commit, notes, assets)
    print("Published v" + version + " as a prerelease; the latest stable release is still " + stable)
    print("Now run Build VPM Listing from main; the run started by the release cannot deploy from an alpha tag")


if __name__ == "__main__":
    main()
