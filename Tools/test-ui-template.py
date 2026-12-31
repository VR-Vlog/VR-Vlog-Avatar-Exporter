"""Tests for Tools/check-ui-template.py."""
import importlib.util
import json
import subprocess
import tempfile
import unittest
from pathlib import Path

spec = importlib.util.spec_from_file_location("check_ui_template", Path(__file__).with_name("check-ui-template.py"))
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)

WINDOW = """
class W : EditorWindow {
    void OnGUI() {
        var a = new GUIStyle(EditorStyles.label);
        var padded = new GUIStyle { padding = new RectOffset(16, 16, 12, 12) };
        var c2 = ExporterColors.Hex(0xffffff); // new Color( here is a comment
        // new GUIStyle( in a comment is not a write
        var b = new Color(1f, 0f, 0f);
        var c = EditorGUIUtility.isProSkin;
        if (GUILayout.Button("x", GUILayout.Height(32))) { }
        if (GUILayout.Button("x")) { }
    }
}
"""


class CountTests(unittest.TestCase):
    def test_each_kind_of_write_is_counted_once_per_line(self):
        self.assertEqual({"style": 2, "colour": 3, "button": 1}, check.count_findings(WINDOW))

    def test_a_file_that_draws_no_ui_is_not_read(self):
        self.assertEqual({}, check.count_findings("var c = new Color(1f, 0f, 0f);"))

    def test_the_template_passes_through_its_own_parts(self):
        text = "void OnGUI() { GUI.Label(r, t, ExporterUi.Muted); var c = ExporterColors.Warning; ExporterUi.Button(t); }"
        self.assertEqual({}, check.count_findings(text))


class FindingsTests(unittest.TestCase):
    def run_in_repo(self, allowed):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "Editor").mkdir()
            (root / "Editor" / "W.cs").write_text(WINDOW, encoding="utf-8")
            subprocess.run(["git", "init", "-q"], cwd=root, check=True)
            subprocess.run(["git", "add", "."], cwd=root, check=True)
            return check.findings(root, allowed)

    def test_a_new_write_fails(self):
        found = self.run_in_repo({})
        self.assertEqual(3, len(found))

    def test_a_listed_write_passes_only_at_its_count(self):
        allowed = {("Editor/W.cs", "style"): 2, ("Editor/W.cs", "colour"): 3, ("Editor/W.cs", "button"): 1}
        self.assertEqual([], self.run_in_repo(allowed))
        allowed[("Editor/W.cs", "colour")] = 4
        self.assertEqual(1, len(self.run_in_repo(allowed)))

    def test_an_entry_for_a_place_that_was_fixed_fails(self):
        allowed = {("Editor/W.cs", "style"): 2, ("Editor/W.cs", "colour"): 3, ("Editor/W.cs", "button"): 1, ("Editor/Gone.cs", "style"): 1}
        self.assertEqual(1, len(self.run_in_repo(allowed)))

    def test_every_entry_of_the_list_has_a_count_and_a_reason(self):
        entries = json.loads(check.ALLOWED.read_text(encoding="utf-8"))
        self.assertTrue(entries)
        for entry in entries:
            self.assertTrue(entry["count"] > 0, entry["file"])
            self.assertTrue(entry["reason"].strip(), entry["file"])


if __name__ == "__main__":
    unittest.main()
