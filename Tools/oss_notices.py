#!/usr/bin/env python3
"""配布物に入っているサードパーティの物と、ライセンス表記の一覧（catalog.json）を突き合わせる。

配布物（フォルダ・zip・aab・apk・ipa・.app）の中身から、同梱されている物を機械的に拾い、次のどれかがあれば
足りない物の名前と直し方を出して終了コード 1 で終わる（リリースの流れの中で呼ぶ）。

  * どの表記にも載っていない物がある（excluded に理由付きで書いた物は除く）
  * 表記に著作権表示かライセンスの本文が無い
  * ライセンスが不明（spdx が空か、このファイルが知らない名前）
  * 配布の条件に注意が要るライセンス（GPL・LGPL・MPL・非商用・各社の規約など）なのに、扱いを決めた記録（decision）が無い
  * 扱いがまだ決まっていないと書いてある物がある（undecided。配布物を見るときだけ止め、一覧だけの確認では知らせるだけ）
  * 表記が配布物の中に入っていない（使う人が見られない）
  * 依存の一覧など、中身を知る手がかりが配布物に無い

使い方:
  python oss_notices.py check --root . --catalog ThirdPartyNotices/catalog.json [--artifact <配布物>] [--warn-only]
  python oss_notices.py list --artifact <配布物>        # 配布物から拾った物の一覧だけを出す

一緒に配る物が複数あるときは --artifact を重ねる（どれか 1 つに表記が入っていればよい）。
--artifact を省くと、配布物を見ずに一覧そのもの（本文・ライセンス名・記録）だけを確かめる。
標準ライブラリだけで動く。製品ごとの事情は catalog.json に書き、ここには書かない。
終了コード: 0 問題なし / 1 漏れがある / 2 確認を最後まで流せなかった（--warn-only なら、どれも 0）。
"""
import argparse
import fnmatch
import io
import json
import os
import plistlib
import posixpath
import re
import sys
import tarfile
import traceback
import zipfile
from pathlib import Path

# ---------------------------------------------------------------- ライセンスの決まり

# 著作権表示とみなす形。免責の文（「COPYRIGHT HOLDERS」「OF COPYRIGHT, PATENT」）と、条文の箇条書きの「(c) You must …」は当てない。
#   1. Copyright の後に (c) か年  2. 文頭だけ大文字の Copyright の後に名前（大文字で始まる語か、日本語など）
#   3. 行が Copyright と小文字の名前だけ  4. © の後に年か名前  5. (c) の後に年か「名前 … All rights reserved」
NOT_A_NAME = (r"(?!(?i:(?:holder|owner|notice|law|license|licence|and|or|statement|act|information|disclaimer|protection|treat(?:y|ie)|interest|material"
              r"|licen[cs]ing|office|term|year|section)s?\b)|[ぁ-ん]|表[示記])")
COPYRIGHT = re.compile(
    r"(?i:\bcopyrights?\b(?:\s+notice\b)?[\s:*]*(?:,\s*)?(?:by\s+)?(?:\(c\)|©|&copy;|&\#169;|\d{4}))"
    r"|\bCopyright\b[\s:*]*(?:,\s*)?(?:(?i:by|the)\s+)*" + NOT_A_NAME + r"(?:[A-Z][\w.]|[^\W\d_\x00-\x7f])"
    r"|(?m:^)[^\w\n]*Copyright[ \t]+" + NOT_A_NAME + r"[a-z]\w+[ \t\r]*(?m:$)"
    r"|(?:©|&copy;|&\#169;)\s*(?:\d{4}|[^\W\d_a-z])"
    r"|\([cC]\)\s*(?:\d{4}|[A-Z][^\n]{0,80}\b[Aa]ll [Rr]ights [Rr]eserved)")
MIT = ("permission is hereby granted, free of charge", "the software is provided")
BSD2 = ("redistribution and use in source and binary forms", "this software is provided")
APACHE_TERMS = "terms and conditions for use, reproduction, and distribution"
GPL3_TERMS = ("gnu general public license", "version 3, 29 june 2007", "how to apply these terms")

# 名前 → (本文に必ず入っているはずの文, 著作権表示が要るか)。文は空白をまとめて小文字にして探す
LICENSES = {
    "MIT": (MIT, True),
    "MIT-0": (("permission is hereby granted, free of charge",), True),
    "MIT-CMU": (("permission to use, copy, modify",), True),
    "BSD-2-Clause": (BSD2, True),
    "BSD-3-Clause": (BSD2 + ("endorse or promote",), True),
    "BSD-2-Clause-Patent": (BSD2, True),
    "BSD-3-Clause-Clear": (BSD2, True),
    "NCSA": (("university of illinois ncsa",), True),
    "MIT-Modern-Variant": (("permission is hereby granted, without written agreement",), True),
    "WTFPL": (("do what the fuck you want to",), False),
    "curl": (("permission to use, copy, modify, and distribute this software",), True),
    "BSD-Source-Code": (("redistribution and use of this software in source and binary forms",), True),
    "ISC": (("permission to use, copy, modify, and",), True),
    "0BSD": (("permission to use, copy, modify, and",), False),
    "Zlib": (("provided 'as-is', without any express or implied warranty",), True),
    "libpng-2.0": (("png reference library",), True),
    "libtiff": (("permission to use, copy, modify, distribute, and sell this software",), True),
    "IJG": (("independent jpeg group",), True),
    "FTL": (("freetype project license",), True),
    "BSL-1.0": (("boost software license",), False),
    "bzip2-1.0.6": (("redistribution and use in source and binary forms",), True),
    "JasPer-2.0": (("jasper license version 2.0",), True),
    "Unicode-3.0": (("unicode license v3",), True),
    "Unicode-DFS-2016": (("unicode",), True),
    "ICU": (("permission is hereby granted, free of charge",), True),
    "PSF-2.0": (("python software foundation license version 2",), True),
    "HPND": (("permission to use, copy, modify",), True),
    "OFL-1.1": (("sil open font license version 1.1", "permission is hereby granted, free of charge"), True),
    "Apache-2.0": ((), True),
    "Apache-2.0 WITH LLVM-exception": (("llvm exception",), False),
    # 著作権を放棄したもの・表記を求めないもの
    "CC0-1.0": ((), False),
    "Unlicense": ((), False),
    "blessing": ((), False),
    "LicenseRef-Public-Domain": ((), False),
    # 注意が要るもの（decision が要る）
    "MPL-2.0": (("mozilla public license", "exhibit a"), False),
    "LGPL-2.0-or-later": (("gnu library general public license",), False),
    "LGPL-2.1-only": (("gnu lesser general public license", "version 2.1, february 1999"), False),
    "LGPL-2.1-or-later": (("gnu lesser general public license", "version 2.1, february 1999"), False),
    "LGPL-3.0-only": (("gnu lesser general public license", "version 3, 29 june 2007") + GPL3_TERMS, False),
    "LGPL-3.0-or-later": (("gnu lesser general public license", "version 3, 29 june 2007") + GPL3_TERMS, False),
    "GPL-2.0-only": (("gnu general public license", "version 2, june 1991"), False),
    "GPL-2.0-or-later": (("gnu general public license", "version 2, june 1991"), False),
    "GPL-3.0-only": (GPL3_TERMS, False),
    "GPL-3.0-or-later": (GPL3_TERMS, False),
    "GPL-3.0-or-later WITH GCC-exception-3.1": (("gcc runtime library exception",), False),
    "AGPL-3.0-only": (("gnu affero general public license",), False),
    "AGPL-3.0-or-later": (("gnu affero general public license",), False),
    "CC-BY-3.0": ((), True),
    "CC-BY-4.0": ((), True),
    "CC-BY-SA-2.5": ((), False),
    "CC-BY-SA-3.0": ((), False),
    "CC-BY-SA-4.0": ((), False),
}
CAUTION = re.compile(r"^(?:A?GPL|LGPL|MPL|EPL|CDDL|SSPL|BUSL|EUPL|CC-BY-(?:SA|NC|ND)|LicenseRef-(?!Public-Domain))", re.I)

# ---------------------------------------------------------------- 配布物から拾う

CODE = {".dll", ".ocx", ".sys", ".so", ".dylib", ".exe", ".pyd", ".aar", ".jar", ".a", ".lib", ".node", ".wasm"}
DATA = {".ttf", ".otf", ".ttc", ".woff", ".woff2",
        ".task", ".tflite", ".onnx", ".pt", ".pth", ".safetensors", ".mlmodel", ".gguf",
        ".vrm", ".vrma", ".glb", ".gltf", ".fbx", ".wav", ".mp3", ".ogg", ".m4a", ".flac"}
DIRECTORIES = (".framework", ".xcframework", ".bundle", ".appex", ".mlmodelc")
# Unity のエンジンの部品。Unity 本体の表記・規約で扱う
ENGINE = re.compile(r"^UnityEngine(?:\.\w+Module)?$|^mscorlib$|^netstandard$|^System$|^System\.(?:Core|Data|Drawing|Xml|Runtime)$")
GRADLE = "BUNDLE-METADATA/com.android.tools.build.libraries/dependencies.pb"
# ffmpeg の configure の --enable-* のうち、外の部品ではなく作り方の指定
FFMPEG_SWITCHES = {"version3", "shared", "static", "pic", "pthreads", "w32threads", "cross-compile", "runtime-cpudetect",
                   "lto", "small", "hardcoded-tables", "optimizations", "stripping", "avx512", "asm", "x86asm", "schannel",
                   "mediafoundation", "d3d11va", "d3d12va", "dxva2", "securetransport", "videotoolbox", "audiotoolbox"}
# ソースのまま配る物（catalog.json の check に source があるときだけ見る）。外から写した所に書く決まりの文で拾う
SOURCE = {".cs", ".shader", ".hlsl", ".cginc", ".glsl", ".compute", ".c", ".cc", ".cpp", ".h", ".hpp", ".m", ".mm", ".java", ".kt",
          ".swift", ".js", ".mjs", ".ts", ".css", ".uss", ".uxml", ".xaml", ".py", ".ps1", ".sh", ".lua"}
PATCHES = {".patch", ".diff"}  # 直す先のコードの一部をそのまま含む
SOURCE_MARK = re.compile(
    r"copyright\s*(?:\(c\)|©|\d{4})|SPDX-License-Identifier|\blicensed under\b"
    r"|\b(?:MIT|BSD|ISC|Apache|zlib|MPL|L?GPL|AGPL|CC0|CC-BY)\b[\w .-]{0,12}\blicen[sc]e\b"
    r"|[(;]\s*(?:the )?(?:MIT|BSD|ISC|Apache|MPL|L?GPL|AGPL|CC0|CC-BY)\b[^)\n]{0,80}\)"
    r"|\b(?:ported|adapted|derived|copied|borrowed|taken|modified) from\b[^\n]{0,80}(?:https?://|\d+\.\d+)"
    r"|https?://(?:gist\.github\.com|(?:[\w-]+\.)?stackoverflow\.com)/", re.I)


class Tree:
    """フォルダか zip か unitypackage を、同じ呼び方で読む。名前は / 区切りの相対パス。"""

    def __init__(self, path=None, data=None):
        self.zip = self.root = None
        if data is not None:
            self.zip = zipfile.ZipFile(io.BytesIO(data))
        elif Path(path).is_dir():
            self.root = Path(path)
        elif str(path).lower().endswith(".unitypackage"):
            self.entries = self.unitypackage(path)
        else:
            self.zip = zipfile.ZipFile(path)
        if self.zip:
            self.entries = {i.filename.replace("\\", "/"): i for i in self.zip.infolist() if not i.is_dir()}
        elif self.root:
            self.entries = {}
            for folder, _, files in os.walk(self.root):
                for name in files:
                    full = Path(folder, name)
                    self.entries[full.relative_to(self.root).as_posix()] = full
        self.names = sorted(self.entries)

    @staticmethod
    def unitypackage(path):
        """中は <GUID>/pathname と <GUID>/asset の組。取り込んだ後の場所の名前にする。"""
        parts = {}
        with tarfile.open(path, "r:gz") as archive:
            for member in archive.getmembers():
                guid, _, kind = posixpath.normpath(member.name).partition("/")
                if member.isfile() and kind in ("pathname", "asset"):
                    parts.setdefault(guid, {})[kind] = archive.extractfile(member).read()
        return {part["pathname"].decode("utf-8").splitlines()[0]: part["asset"] for part in parts.values() if len(part) == 2}

    def read(self, name):
        entry = self.entries[name]
        if isinstance(entry, bytes):
            return entry
        return self.zip.read(entry) if self.zip else entry.read_bytes()

    def size(self, name):
        entry = self.entries[name]
        if isinstance(entry, bytes):
            return len(entry)
        return entry.file_size if self.zip else entry.stat().st_size


def protobuf(data):
    """(番号, 値) を順に返す。長さ付きの値だけを bytes で返す最小の読み取り。"""
    at = 0

    def varint():
        nonlocal at
        value = shift = 0
        while True:
            byte = data[at]
            at += 1
            value |= (byte & 127) << shift
            shift += 7
            if byte < 128:
                return value

    while at < len(data):
        tag = varint()
        kind = tag & 7
        if kind == 0:
            yield tag >> 3, varint()
        elif kind in (1, 5):
            size = 8 if kind == 1 else 4
            yield tag >> 3, data[at:at + size]
            at += size
        elif kind == 2:
            size = varint()
            yield tag >> 3, data[at:at + size]
            at += size
        else:
            raise ValueError("dependencies.pb を読めない（wire type %d）" % kind)


def gradle_libraries(data):
    """AAB に Gradle が書く、間接の依存まで解決した後の一覧（AppDependencies）。"""
    for number, library in protobuf(data):
        if number != 1:
            continue
        for inner, maven in protobuf(library):
            if inner != 1:
                continue
            parts = {key: value for key, value in protobuf(maven)}
            group, artifact, version = (parts.get(key, b"").decode() for key in (1, 2, 5))
            if group and version:  # 版の無いものは、プロジェクトの中のモジュールとファイル（.so は別に拾う）
                yield "gradle:%s:%s:%s" % (group, artifact, version)


def deps_json(data):
    """.NET の *.deps.json の部品と、部品に属するファイルの名前。"""
    info = json.loads(data.decode("utf-8-sig"))
    files, found = set(), set()
    kinds = {key: value.get("type") for key, value in info.get("libraries", {}).items()}
    for target in info.get("targets", {}).values():
        for key, value in target.items():
            if kinds.get(key) == "project":
                continue
            found.add("nuget:" + key.replace("/", "@", 1))
            for section in ("runtime", "native", "resources"):
                files.update(name.rsplit("/", 1)[-1].lower() for name in value.get(section, {}))
    return found, files


def ffmpeg_parts(data):
    match = re.search(rb"--(?:prefix|enable|disable|arch|cc)[^\0]{60,}", data)
    if not match:
        return set()
    flags = re.findall(r"--enable-([\w-]+)", match.group(0).decode("utf-8", "replace"))
    return {"ffmpeg:" + flag for flag in flags if flag not in FFMPEG_SWITCHES}


def spm_resolved(data):
    info = json.loads(data.decode("utf-8-sig"))
    for pin in info.get("pins") or info.get("object", {}).get("pins", []):
        name = pin.get("identity") or pin.get("package", "")
        state = pin.get("state", {})
        yield "spm:%s@%s" % (name.lower(), state.get("version") or state.get("revision") or "")


def application_prefix(tree):
    """アプリの本体があるフォルダ。ids をインストール先・まとめ方によらず同じ名前にする。"""
    if any(name.startswith("base/manifest/") for name in tree.names):
        return "android", "base/"
    if "AndroidManifest.xml" in tree.entries:
        return "android", ""
    apps = sorted({match.group(0) for match in (re.match(r"(?:Payload/)?[^/]+\.app/", name) for name in tree.names) if match})
    if len(apps) == 1:
        return "ios", apps[0]
    if tree.root is not None and tree.root.suffix == ".app" and "Info.plist" in tree.entries:
        platforms = plistlib.loads(tree.read("Info.plist")).get("CFBundleSupportedPlatforms", [])
        return ("ios" if "iPhoneOS" in platforms else "macos"), ""
    return "", ""


def source_parts(tree, settings):
    """ソースのまま入っている外の物: folders の直下のフォルダ 1 つずつと、外から写したと書いてあるファイル。"""
    for name in tree.names:
        for folder in settings.get("folders", []):
            rest = name[len(folder) + 1:].split("/") if name.startswith(folder + "/") else []
            if len(rest) > 1:
                yield "source:%s/%s" % (folder, rest[0]), name
        suffix = os.path.splitext(name)[1].lower()
        if suffix in PATCHES or suffix in SOURCE and SOURCE_MARK.search(tree.read(name).decode("utf-8-sig", "replace")):
            yield "source:" + name, name


def belongs(name, owned):
    """*.deps.json の部品のファイルか。部品のファイルは、その隣か runtimes/ か、言語ごとのフォルダ（ja/X.resources.dll）に置かれる。"""
    folder, base = posixpath.split(name)
    base = base.lower()
    if base.endswith(".resources.dll"):
        return (posixpath.dirname(folder), base) in owned or (posixpath.dirname(folder), base[:-14] + ".dll") in owned
    return (folder, base) in owned or (re.sub(r"(?:^|/)runtimes/.*$", "", folder), base) in owned


def blind_spots(tree, found, platform):
    """中身を知る手がかりが無く、入っている物を見ないまま合格になるところ。"""
    kinds = {identifier.split(":", 1)[0] for identifier in found}
    if any(name.startswith("base/manifest/") for name in tree.names) and "gradle" not in kinds:
        yield "%s（AAB に Gradle の依存の一覧が無い）" % GRADLE
    unity = any(re.search(r"(?:^|/)(?:libunity\.so|UnityPlayer\.dll|UnityFramework)$", name) for name in tree.names)
    if unity and "assembly" not in kinds:
        yield "ScriptingAssemblies.json（Unity のアセンブリの一覧が無い）"
    if any(re.search(r"(?:^|/)(?:lib)?(?:ffmpeg|avcodec)\b[^/]*\.(?:exe|dll|dylib|so)$", name, re.I) for name in tree.names) and "ffmpeg" not in kinds:
        yield "FFmpeg の configure の文字列（中の部品が分からない）"


def collect(tree, spm=(), source=None):
    """{拾った物の名前: 配布物の中の場所} と、分かれば platform。"""
    platform, prefix = application_prefix(tree)
    found, owned = {}, set()

    def add(identifier, where):
        found.setdefault(identifier, where)

    for name in tree.names:
        if name.endswith(".deps.json"):
            libraries, files = deps_json(tree.read(name))
            owned |= {(posixpath.dirname(name), file) for file in files}
            for identifier in libraries:
                add(identifier, name)
    for name in tree.names:
        if name == GRADLE:
            for identifier in gradle_libraries(tree.read(name)):
                add(identifier, name)
        if name.startswith(("BUNDLE-METADATA/", "META-INF/")):
            continue
        local = name[len(prefix):] if name.startswith(prefix) else name
        parts = local.split("/")
        base = parts[-1]
        suffix = os.path.splitext(base)[1].lower()
        if base == "ScriptingAssemblies.json":
            for assembly in json.loads(tree.read(name).decode("utf-8-sig"))["names"]:
                stem = assembly[:-4] if assembly.endswith(".dll") else assembly
                if not ENGINE.match(stem):
                    add("assembly:" + stem, name)
            continue
        folder = next((index for index, part in enumerate(parts[:-1]) if part.lower().endswith(DIRECTORIES)), None)
        if folder is not None:
            add("file:" + "/".join(parts[:folder + 1]), name)
            continue
        if suffix == ".whl":
            wheel = base.split("-", 1)[0]
            inner = Tree(data=tree.read(name))
            for member in inner.names:
                if os.path.splitext(member)[1].lower() in CODE | DATA:
                    add("wheel:%s/%s" % (wheel, member.rsplit("/", 1)[-1]), name + "!" + member)
            continue
        if re.search(r"\.so(?:\.\d+)+$", base):
            suffix = ".so"
        if suffix not in CODE | DATA or belongs(name, owned):
            continue
        add("file:" + local, name)
        if suffix in CODE and re.match(r"(?:lib)?(?:ffmpeg|ffprobe|avutil|avcodec)\b", base, re.I):
            for identifier in ffmpeg_parts(tree.read(name)):
                add(identifier, name)
    for path in spm:
        for identifier in spm_resolved(Path(path).read_bytes()):
            add(identifier, str(path))
    if source is not None:
        for identifier, where in source_parts(tree, source):
            add(identifier, where)
    return found, platform


# ---------------------------------------------------------------- 突き合わせ

def flat(text):
    # コメントの記号と引用符のゆれを消して、改行の位置によらず文を探せるようにする
    text = text.replace("’", "'").replace("‘", "'").replace("``", "'").replace("''", "'").replace("`", "'")
    return re.sub(r"[\s*#/;>|]+", " ", text).lower()


def newlines(data):
    return data.replace(b"\r\n", b"\n")


def matches(pattern, identifier):
    if pattern.endswith("*"):
        return identifier.startswith(pattern[:-1])
    if pattern == identifier:
        return True
    return pattern.startswith(("asset:", "file:")) and identifier.startswith(pattern.rstrip("/") + "/")


HOW = {
    "gradle": "Gradle の依存（間接の依存を含む）",
    "spm": "Swift Package Manager の依存",
    "nuget": "NuGet の依存",
    "assembly": "Unity のアセンブリ",
    "wheel": "同梱の wheel の中のライブラリ",
    "ffmpeg": "同梱の FFmpeg に入っている部品",
    "file": "同梱のファイル",
    "source": "ソースのまま入っている外のコード",
}


class Check:
    def __init__(self, root, catalog_path):
        self.root = Path(root)
        self.path = Path(catalog_path)
        self.catalog = json.loads((self.root / self.path).read_text(encoding="utf-8-sig"))
        self.settings = self.catalog.get("check", {})
        self.notices = self.catalog.get("notices", [])
        self.excluded = self.catalog.get("excluded", [])
        self.folder = self.root / self.settings.get("folder", self.path.parent.as_posix())
        self.place = self.folder.name if self.folder.resolve() != self.root.resolve() else "リポジトリ"
        self.problems = []
        self.bodies = {}

    def problem(self, title, names, fix):
        self.problems.append((title, sorted(names), fix))

    def files(self, notice):
        return list(notice.get("files") or [notice.get("file", "")]) + list(notice.get("includes", []))

    def title(self, notice):
        return notice.get("title") or self.files(notice)[0]

    def body(self, name):
        if name not in self.bodies:
            path = self.folder / name
            self.bodies[name] = path.read_text(encoding="utf-8-sig", errors="replace") if name and path.is_file() else None
        return self.bodies[name]

    def check_catalog(self):
        """一覧そのもの: 本文・著作権表示・ライセンスの名前・扱いを決めた記録。"""
        missing, unknown, text, credit, undecided = [], [], [], [], []
        apache = [notice for notice in self.notices
                  if any(APACHE_TERMS in flat(self.body(name) or "") for name in self.files(notice))]
        for notice in self.notices:
            title = self.title(notice)
            absent = [name for name in self.files(notice) if not (self.body(name) or "").strip()]
            if absent:
                missing.append("%s（%s）" % (title, "・".join(absent)))
                continue
            names = notice.get("spdx") or []
            if not names:
                unknown.append(title + "（spdx が空）")
                continue
            # license が "License text" の項目は、ほかの表記が参照するライセンスの全文だけなので、著作権者がいない
            body = "\n".join(self.body(name) for name in self.files(notice))
            only_text = notice.get("license") == "License text" and not notice.get("covers")
            plain = flat(body)
            for name in names:
                if name not in LICENSES and not name.startswith("LicenseRef-"):
                    unknown.append("%s（%s）" % (title, name))
                    continue
                phrases, needs_copyright = LICENSES.get(name, ((), False))
                if any(phrase not in plain for phrase in phrases):
                    text.append("%s（%s）" % (title, name))
                if name.startswith("Apache-2.0") and APACHE_TERMS not in plain and (
                        "apache license" not in plain or not any(self.reaches(other, notice) for other in apache)):
                    text.append("%s（%s）" % (title, name))
                if needs_copyright and not only_text and not COPYRIGHT.search(re.sub(r"above copyright|copyright notice", "", body, flags=re.I)):
                    credit.append("%s（%s）" % (title, name))
            cautions = [name for name in names if CAUTION.match(name)]
            if cautions and not notice.get("undecided") and not self.decided(notice):
                undecided.append("%s（%s）" % (title, "・".join(cautions)))
        for item in self.excluded:
            if not str(item.get("reason", "")).strip():
                undecided.append("%s（excluded に理由が無い）" % item.get("id"))
        where = self.path.as_posix()
        if missing:
            self.problem("表記のファイルが無いか空", missing, "%s に配布元のライセンスの文を置く" % self.place)
        if unknown:
            self.problem("ライセンスが不明", unknown,
                         "配布元で確かめて %s の spdx に SPDX の名前を書く。SPDX に無い規約は LicenseRef-<名前> と書き、decision に扱いを決めた記録を書く" % where)
        if text:
            self.problem("ライセンスの本文が抜けている", sorted(set(text)), "配布元の LICENSE の全文を表記のファイルに写す（Apache-2.0 は全文を載せた表記を 1 つ置いて名前で参照してよい）")
        if credit:
            self.problem("著作権表示が抜けている", sorted(set(credit)), "配布元の LICENSE・NOTICE の Copyright の行を表記のファイルに写す")
        if undecided:
            self.problem("配布の条件に注意が要るのに、扱いを決めた記録が無い", undecided,
                         "条件（ソースの提供・差し替え・再配布の範囲など）をどう満たすかを文書に書き、%s の decision にその文書のパスを書く" % where)

    @staticmethod
    def reaches(notice, other):
        """other が出る画面には必ず notice も出るか。"""
        return not notice.get("platforms") or set(other.get("platforms") or ["?"]) <= set(notice["platforms"])

    def decided(self, notice):
        """decision の文書の見出しか表の 1 列目に、この表記の名前が書かれている。"""
        path = self.root / str(notice.get("decision") or "")
        if not notice.get("decision") or not path.is_file():
            return False
        heads = [line.split("|")[1] if line.startswith("|") else line.lstrip("#") for line in path.read_text(encoding="utf-8-sig").splitlines()
                 if line.startswith(("|", "#"))]
        names = [self.title(notice)] + self.files(notice)
        return any(re.search(r"(?<![A-Za-z0-9_])" + re.escape(name) + r"(?![A-Za-z0-9_])", head) for head in heads for name in names)

    def check_artifact(self, trees, spm=()):
        """配布物に入っている物が、その配布物で見える表記のどれかに載っているか。"""
        trees = trees if isinstance(trees, (list, tuple)) else [trees]
        found, platform, blind = {}, "", []
        for tree in trees:
            part, kind = collect(tree, spm, self.settings.get("source"))
            blind += blind_spots(tree, part, kind)
            found, platform = {**part, **found}, platform or kind
        if platform == "ios" and not spm:
            blind.append("Package.resolved（--spm-resolved で渡す。Swift のパッケージの一覧が無い）")
        if platform == "android" and not any(name.startswith("gradle:") for name in found) and not blind:
            blind.append("Gradle の依存の一覧（APK には入らない。同じビルドの AAB を渡す）")
        if blind:
            self.problem("配布物の中身を調べきれない", blind, "ビルドの設定か、渡す配布物を確かめる")
        undecided = ["%s（%s）" % (self.title(notice), notice["undecided"]) for notice in self.notices if notice.get("undecided")]
        if undecided:
            self.problem("扱いがまだ決まっていない", undecided, "扱いを決めて文書に書き、%s の undecided を decision に替える" % (self.settings.get("edit") or self.path.as_posix()))
        missing = {}
        for identifier, where in found.items():
            if any(matches(str(item.get("id")), identifier) for item in self.excluded):
                continue
            covering = [notice for notice in self.notices
                        if any(matches(pattern, identifier) for pattern in notice.get("covers", []))]
            visible = [notice for notice in covering
                       if not platform or not notice.get("platforms") or platform in notice["platforms"]]
            if visible:
                continue
            note = "  ← %s では画面に出ない表記（%s）にだけ載っている" % (platform, self.title(covering[0])) if covering else ""
            missing.setdefault(identifier.split(":", 1)[0], []).append("%s%s" % (identifier, note))
        for kind, names in sorted(missing.items()):
            self.problem("表記が無い: " + HOW.get(kind, kind), names,
                         "%s に配布元のライセンスの文を置き、%s の covers にこの名前を書く。表記が要らない物なら excluded に理由付きで書く"
                         % (self.place, self.path.as_posix()))
        self.check_shown(trees)
        return found, platform

    def check_shown(self, trees=None):
        """表記が、配布物の中（アプリの画面が読むデータか、一緒に配るファイル）にそのまま入っているか。"""
        for shown in self.settings.get("shown", []):
            if "file" in shown:
                path = self.root / shown["file"]
                data = newlines(path.read_bytes()) if path.is_file() else b""
                held = data.decode("utf-8-sig", "replace")
                if path.suffix == ".json" and held:
                    held = "\n".join(self.strings(json.loads(held)))
                held = re.sub(r"\s+", " ", held)
                stale = [self.title(notice) for notice in self.notices for name in self.files(notice)
                         if not notice.get("hidden") and self.body(name) and re.sub(r"\s+", " ", self.body(name)).strip() not in held]
                if stale:
                    self.problem("画面に出す一覧（%s）に入っていない表記" % shown["file"], sorted(set(stale)), shown.get("fix", "一覧を作り直してコミットする"))
                if trees is None:
                    continue
                places = [(tree, name) for tree in trees for name in tree.names
                          if any(fnmatch.fnmatch(name, pattern) for pattern in shown["in"]) and tree.size(name) >= len(data)]
                if not data or not any(data in newlines(tree.read(name)) for tree, name in places):
                    self.problem("配布物から表記を見られない", ["%s の中身が %s に無い" % (shown["file"], "・".join(shown["in"]))],
                                 "ビルドの前に一覧を作り直し、配布物に入る場所に置く")
            elif trees is not None:
                absent = []
                for notice in self.notices:
                    for name in self.files(notice):
                        target = posixpath.normpath(shown["folder"] + "/" + name)
                        text = newlines((self.folder / name).read_bytes()).strip() if self.body(name) else b""
                        if text and target not in absent and not any(target in tree.entries and newlines(tree.read(target)).strip() == text for tree in trees):
                            absent.append(target)
                if absent:
                    self.problem("配布物から表記を見られない", absent, "この名前のファイルを配布物に入れる")

    def strings(self, value):
        if isinstance(value, str):
            yield value.replace("\r\n", "\n")
        elif isinstance(value, dict):
            for item in value.values():
                yield from self.strings(item)
        elif isinstance(value, list):
            for item in value:
                yield from self.strings(item)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    try:
        return run(argv)
    except Exception as error:  # 壊れた配布物など。漏れと区別し、理由を標準出力に出す
        warn = "--warn-only" in argv
        print("OSS の表記の確認: 最後まで流せなかった（%s: %s）" % (type(error).__name__, error))
        traceback.print_exc()
        if os.environ.get("GITHUB_ACTIONS") == "true":
            print("::%s title=OSS の表記の確認を流せなかった::%s" % ("warning" if warn else "error", type(error).__name__))
        return 0 if warn else 2


def run(argv):
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=("check", "list"))
    parser.add_argument("--root", type=Path, default=Path("."), help="リポジトリのルート")
    parser.add_argument("--catalog", default="ThirdPartyNotices/catalog.json", help="ルートからの相対パス")
    parser.add_argument("--artifact", type=Path, action="append", default=[],
                        help="配布物（フォルダ・zip・aab・apk・ipa・.app・unitypackage）。一緒に配る物は重ねて書く")
    parser.add_argument("--spm-resolved", type=Path, action="append", default=[], help="iOS のビルドが解決した Package.resolved")
    parser.add_argument("--warn-only", action="store_true", help="問題があっても 0 で終わる（配らないビルドで早めに知らせる）")
    args = parser.parse_args(argv)
    if args.command == "list":
        print("\n".join(sorted({name for path in args.artifact for name in collect(Tree(path), args.spm_resolved)[0]})))
        return 0
    check = Check(args.root, args.catalog)
    check.check_catalog()
    found = None
    waiting = [check.title(notice) for notice in check.notices if notice.get("undecided")]
    if waiting and not args.artifact:
        print("扱いがまだ決まっていない（配るときの確認では止まる）: " + "・".join(waiting))
    if args.artifact:
        for path in args.artifact:
            if not path.exists():
                parser.error("配布物が無い: %s" % path)
        found, _ = check.check_artifact([Tree(path) for path in args.artifact], args.spm_resolved)
    else:
        check.check_shown()
    product = check.settings.get("product", check.root.resolve().name)
    scope = "%s: 表記 %d 件" % (product, len(check.notices)) + (
        "・配布物に入っている物 %d 件（%s）" % (len(found), "・".join(path.name for path in args.artifact)) if found is not None else "")
    if found is not None and not found:
        check.problem("配布物から何も拾えない", [str(path) for path in args.artifact], "配布物の場所か形が変わっていないかを確かめる")
    if not check.problems:
        print("OSS の表記の確認: 問題なし（%s）" % scope)
        return 0
    total = sum(len(names) for _, names, _ in check.problems)
    print("OSS の表記の確認: %d 件の漏れ（%s）" % (total, scope))
    for title, names, fix in check.problems:
        print("\n■ %s（%d 件）" % (title, len(names)))
        print("\n".join("  - " + name for name in names))
        print("  直し方: " + fix)
    if os.environ.get("GITHUB_ACTIONS") == "true":
        level = "warning" if args.warn_only else "error"
        summary = " / ".join("%s: %s" % (title, "、".join(names[:5]) + ("…" if len(names) > 5 else "")) for title, names, _ in check.problems)
        print("\n::%s title=OSS の表記の漏れ::%s" % (level, summary.replace("%", "%25").replace("\n", " ")))
    return 0 if args.warn_only else 1


if __name__ == "__main__":
    sys.exit(main())
