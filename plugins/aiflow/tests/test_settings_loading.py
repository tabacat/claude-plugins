"""Вкладка настроек панели: проверка обновления сама и загрузка настроек проекта (проверки текста страницы)."""
from __future__ import annotations

import re
import unittest
from pathlib import Path

PAGE = Path(__file__).resolve().parent.parent / "scripts" / "ui.html"


class SettingsLoading(unittest.TestCase):
    html = PAGE.read_text(encoding="utf-8")

    def body(self, signature: str) -> str:
        start = self.html.index(signature)
        return self.html[start:start + 900]

    def test_auto_check_is_gated_by_mode_and_once_per_page(self):
        gate = self.body("function maybeAutoCheck()")
        for part in ("SERVER", "autoChecked", "verCan", 'tab !== "settings"', "runVerAction(true)"):
            self.assertIn(part, gate)
        self.assertIn("verCan = !SERVER && !!v.can_update", self.html)

    def test_show_tab_loads_settings_and_starts_the_check(self):
        self.assertIn('if (name === "settings") { ensureSettings(true); maybeAutoCheck(); }', self.html)

    def test_settings_load_when_the_project_list_arrives(self):
        self.assertRegex(self.body("function renderSettingsProjects()"), r'tab === "settings"\) ensureSettings\(false\)')

    def test_version_state_survives_settings_reload(self):
        shown = self.body("function showVersion(v)")
        self.assertIn("const first = !t.dataset.loaded", shown)
        self.assertIn("if (first) {", shown)
        self.assertIn("paintVerHint();", shown)
        self.assertIn("function paintVerHint()", self.html)
        self.assertIn("paintVerHint();\n}", self.body("function setVerMode("))  # смена языка перерисовывает подсказку

    def test_empty_project_list_still_loads_the_version(self):
        self.assertNotIn("if (!key ||", self.body("function ensureSettings("))
        self.assertIn("settingsTried = key;\n    st.className = \"hint err\"", self.html)

    def test_loaders_are_muted(self):
        self.assertTrue(re.search(r"\.hint \.ld\s*\{\s*color: var\(--muted\)", self.html))
        self.assertIn('st.className = "hint busy"', self.html)


if __name__ == "__main__":
    unittest.main()
