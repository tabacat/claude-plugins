"""Язык интерфейса: lang(), L(), выбор для прежних и новых установок."""
from __future__ import annotations

import os
import unittest

from helpers import ProjectCase, aiflow


class Language(ProjectCase):
    def setUp(self):
        super().setUp()
        self.addCleanup(os.environ.__setitem__, "AIFLOW_LANG", os.environ.get("AIFLOW_LANG", "ru"))
        os.environ.pop("AIFLOW_LANG", None)

    def home_config(self) -> dict:
        return aiflow.read_json(aiflow.aiflow_home() / "config.json", {}) or {}

    def test_english_by_default_and_the_setting_switches(self):
        self.assertEqual(aiflow.lang(), "en")
        self.assertEqual(aiflow.L("план", "plan"), "plan")
        import aiflow_service as svc
        svc.set_lang("ru")
        self.assertEqual(aiflow.L("план", "plan"), "план")
        svc.set_lang("en")
        self.assertEqual(aiflow.lang(), "en")
        with self.assertRaises(aiflow.AiflowError):
            svc.set_lang("de")

    def test_env_overrides(self):
        os.environ["AIFLOW_LANG"] = "ru"
        self.assertEqual(aiflow.L("план", "plan"), "план")

    def test_installation_from_before_the_choice_stays_russian(self):
        import aiflow_service as svc
        svc.register(self.root)
        self.assertEqual(svc.settle_lang(), "ru")
        self.assertEqual(self.home_config()["lang"], "ru")
        svc.set_lang("en")
        self.assertEqual(svc.settle_lang(), "en")  # выбор пользователя не трогается

    def test_new_installation_is_english(self):
        import aiflow_service as svc
        self.assertEqual(svc.settle_lang(), "en")
        self.assertEqual(self.home_config()["lang"], "en")


if __name__ == "__main__":
    unittest.main()
