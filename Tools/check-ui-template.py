"""Find the places where an Editor window writes a look of its own instead of using the UI template.

The exporter's IMGUI windows take their text styles, button sizes, padding and colours from
`ExporterUi` and `ExporterColors` (Editor/Compatibility; the list of parts is Documentation~/UiTemplate.md).
This check reads the C# files that draw UI and finds, line by line:

  style   `new GUIStyle(` or `new GUIStyle {` (a style a window builds itself)
  colour  `new Color(` / `new Color32(` / a named colour such as `Color.red` / `isProSkin` / `ExporterColors.Hex(`
  button  `GUILayout.Button(..., GUILayout.Height(<number>))` (a button height written in place)

A place that has to keep its own write is listed in Tools/ui-template-allowed.json with its file, rule, the
number of lines and the reason. The counts must match exactly, so a new write fails the check, and an entry
whose place was fixed has to be removed.
"""
import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ALLOWED = Path(__file__).with_name("ui-template-allowed.json")

# The files that are the template itself.
TEMPLATE = {
    "Editor/Compatibility/ExporterUi.cs",
    "Editor/Compatibility/ExporterColors.cs",
    "Editor/Compatibility/ExporterWindowHeader.cs",
}
SKIPPED_PREFIXES = ("Editor/Vendor/", "Editor/ShaderApprox/")
DRAWS_UI = re.compile(r"\b(OnGUI|EditorGUILayout|GUILayout|EditorGUI\.|VisualElement|PopupWindowContent)\b|\bGUI\.(Label|Button|Box|Toggle)\(")
RULES = (
    ("style", re.compile(r"\bnew GUIStyle\s*[({]")),
    ("colour", re.compile(r"\bnew Color(32)?\(|\bColor\.(red|green|blue|yellow|gray|grey|cyan|magenta)\b|\bisProSkin\b|\bExporterColors\.(Hex|Skin)\(")),
    ("button", re.compile(r"GUILayout\.Button\(.*GUILayout\.Height\(\d")),
)
COMMENT = re.compile(r"^\s*//")
TRAILING_COMMENT = re.compile(r"\s//\s.*$")


def ui_files(root=ROOT):
    names = subprocess.check_output(["git", "-C", str(root), "ls-files", "Editor/*.cs"], text=True, encoding="utf-8").split("\n")
    return [n for n in names if n and n not in TEMPLATE and not n.startswith(SKIPPED_PREFIXES)]


def count_findings(text):
    """{rule: number of lines} for one file's text."""
    if not DRAWS_UI.search(text):
        return {}
    counts = {}
    for line in text.splitlines():
        if COMMENT.match(line):
            continue
        line = TRAILING_COMMENT.sub("", line)
        for rule, pattern in RULES:
            if pattern.search(line):
                counts[rule] = counts.get(rule, 0) + 1
    return counts


def load_allowed(path=ALLOWED):
    entries = json.loads(path.read_text(encoding="utf-8"))
    allowed = {}
    for entry in entries:
        if not entry.get("reason"):
            raise SystemExit("Every entry of ui-template-allowed.json needs a reason: " + entry.get("file", "?"))
        allowed[(entry["file"], entry["rule"])] = entry["count"]
    return allowed


def findings(root=ROOT, allowed=None):
    allowed = load_allowed() if allowed is None else allowed
    found = []
    seen = set()
    for name in ui_files(root):
        text = (root / name).read_text(encoding="utf-8-sig")
        for rule, count in count_findings(text).items():
            seen.add((name, rule))
            expected = allowed.get((name, rule), 0)
            if count > expected:
                found.append(f"{name}: {count} line(s) write a {rule} of their own, {expected} allowed. "
                             "Use ExporterUi / ExporterColors, or add the reason to Tools/ui-template-allowed.json.")
            elif count < expected:
                found.append(f"{name}: {expected} {rule} line(s) allowed but {count} found. Lower the count in Tools/ui-template-allowed.json.")
    for (name, rule), expected in allowed.items():
        if (name, rule) not in seen:
            found.append(f"{name}: {expected} {rule} line(s) allowed but none found. Remove the entry from Tools/ui-template-allowed.json.")
    return found


if __name__ == "__main__":
    problems = findings()
    for problem in problems:
        print(problem)
    if problems:
        sys.exit(1)
    print("UI template check passed (windows take styles, button sizes and colours from ExporterUi and ExporterColors).")
