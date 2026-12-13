"""Рабочая копия законченной задачи удаляется (.claude/worktrees/<id>): очередь и сама команда drop-worktree."""
from __future__ import annotations

import argparse
import contextlib
import io
import os
import subprocess
import unittest
from pathlib import Path

from helpers import ProjectCase, aiflow, ago


class Queue(ProjectCase):
    """Когда очередь запускает удаление. Так было: 76 смерженных задач держали 95 ГБ рабочих копий."""

    def finished(self, tid: str = "a", state: str = "merged", minutes_ago: float = 90, **more) -> Path:
        self.add(tid, state=state, state_at=ago(minutes_ago), pr=1, **more)
        wt = self.root / ".claude" / "worktrees" / tid
        wt.mkdir(parents=True)
        return wt

    def test_worktree_of_a_finished_task_is_removed_after_the_pause(self):
        wt = self.finished(minutes_ago=30)
        self.tick()
        self.assertEqual(self.drops, [])  # час после конца ещё не прошёл: копию могут смотреть
        self.patch("a", state_at=ago(61))
        self.tick()
        self.assertEqual(self.drops, [{"task": "a", "dir": str(wt)}])
        self.assertIn("worktree_drop", self.task("a"))
        aiflow.write_json(self.root / ".aiflow" / "a" / "worktree.json", {"status": "done", "at": aiflow.iso(), "freed": 10})
        self.tick()
        t = self.task("a")
        self.assertIn("worktree_dropped", t)
        self.assertNotIn("worktree_drop", t)
        self.tick()
        self.assertEqual(len(self.drops), 1)  # второй раз не запускается

    def test_cancelled_and_done_tasks_and_old_cleaned_ones_are_included(self):
        # снятая задача сразу отмечена cleaned, а копия у неё оставалась навсегда
        self.finished("a", state="cancelled", cleaned=True)
        self.tick()
        self.assertEqual([d["task"] for d in self.drops], ["a"])
        aiflow.write_json(self.root / ".aiflow" / "a" / "worktree.json", {"status": "done", "at": aiflow.iso()})
        self.finished("b", state="done", cleaned=True)
        self.tick()
        self.tick()
        self.assertEqual([d["task"] for d in self.drops], ["a", "b"])

    def test_one_removal_at_a_time(self):
        for tid in ("a", "b", "c"):
            self.finished(tid)
        self.tick()
        self.tick()
        self.assertEqual(len(self.drops), 1)
        first = self.drops[0]["task"]
        aiflow.write_json(self.root / ".aiflow" / first / "worktree.json", {"status": "done", "at": aiflow.iso()})
        self.tick()  # итог первой разобран — следующая начинается в этот же проход, а не в следующий
        self.assertEqual(len(self.drops), 2)

    def test_working_session_or_running_review_holds_the_worktree(self):
        self.finished(sessions={"worker": [{"id": "w-a", "name": "worker: a", "started_at": ago(200)}]})
        self.claude.sessions["w-a"] = {"id": "w-a", "state": "working", "name": "worker: a"}
        self.tick()
        self.assertEqual(self.drops, [])
        self.claude.sessions["w-a"]["state"] = "done"
        aiflow.write_json(self.root / ".aiflow" / "a" / "phase.json", {"phase": "merge", "pid": os.getpid(), "at": aiflow.iso()})
        self.tick()
        self.assertEqual(self.drops, [])  # aiflow review ещё дописывает итог из этой копии
        (self.root / ".aiflow" / "a" / "phase.json").unlink()
        self.tick()
        self.assertEqual(len(self.drops), 1)

    def test_idle_live_sessions_in_the_worktree_are_stopped_before_removal(self):
        # Так было: планировщик смерженной задачи простаивал, но его процесс жил с папкой в копии, и форк его
        # разговора тоже — удаление падало с «файл занят» трижды, задача уходила в «удалите сами»
        wt = self.finished(sessions={"planner": [{"id": "p-a", "name": "planner: a", "started_at": ago(200)}]})
        self.claude.sessions["p-a"] = {"id": "p-a", "state": "done", "pid": 101, "cwd": str(self.root)}
        self.claude.sessions["fork"] = {"id": "fork", "state": "done", "pid": 102, "cwd": str(wt)}
        self.claude.sessions["other"] = {"id": "other", "state": "done", "pid": 103, "cwd": str(self.root)}
        self.claude.sessions["gone"] = {"id": "gone", "state": "stopped", "cwd": str(wt)}
        self.tick()
        self.assertEqual(sorted(self.claude.stopped), ["fork", "p-a"])  # чужую сессию в корне не трогаем
        self.assertEqual(self.drops, [])  # процессы ещё выходят: удаление — в следующий проход
        self.tick()
        self.assertEqual(self.drops, [{"task": "a", "dir": str(wt)}])

    def test_working_fork_in_the_worktree_holds_it(self):
        wt = self.finished()
        self.claude.sessions["fork"] = {"id": "fork", "state": "working", "pid": 102, "cwd": str(wt / "src")}
        self.tick()
        self.assertEqual((self.drops, self.claude.stopped), ([], []))  # человек работает в форке
        self.claude.sessions["fork"]["state"] = "done"
        self.tick()
        self.assertEqual(self.claude.stopped, ["fork"])

    def test_task_without_a_worktree_is_marked_and_left(self):
        self.add("a", state="merged", state_at=ago(500), pr=1)
        self.tick()
        self.assertIn("worktree_dropped", self.task("a"))
        self.assertEqual(self.drops, [])

    def test_setting_keeps_the_worktree_or_removes_it_at_once(self):
        self.finished(minutes_ago=1)
        self.set_config(worktree_keep_hours=-1)
        self.tick()
        self.assertEqual(self.drops, [])
        self.set_config(worktree_keep_hours=0)
        self.tick()
        self.assertEqual(len(self.drops), 1)

    def test_failed_removal_is_retried_later_and_then_left_with_a_note(self):
        self.finished()
        self.tick()
        for n in range(aiflow.DROP_TRIES):
            aiflow.write_json(self.root / ".aiflow" / "a" / "worktree.json",
                              {"status": "failed", "at": aiflow.iso(), "error": "The process cannot access the file"})
            events = self.tick()
            job = self.task("a").get("worktree_drop")
            if n + 1 < aiflow.DROP_TRIES:
                self.assertEqual(job["tries"], n + 1)
                self.assertNotIn("at", job)
                self.tick()
                self.assertEqual(len(self.drops), n + 1)  # следующая попытка — через полчаса, не сразу
                self.patch("a", worktree_drop={**self.task("a")["worktree_drop"], "next_at": ago(1)})
                self.tick()
                self.assertEqual(len(self.drops), n + 2)
        self.assertEqual(self.task("a")["worktree_dropped"], "kept")
        text = " ".join(e["text"] for e in events)
        self.assertIn("удалить не удалось", text)
        self.assertIn("git worktree remove --force .claude/worktrees/a", text)


class OpenChat(ProjectCase):
    """«Открыть чат» у задачи, чью рабочую копию удалили: разговор продолжается по полному id из корня репозитория."""

    def test_chat_of_a_task_without_a_worktree_is_resumed_from_the_repository(self):
        import aiflow_ui
        sessions = {"worker": [{"id": "w1", "name": "worker: a", "started_at": ago(90), "session_id": "uuid-w1"}]}
        self.add("a", state="merged", sessions=sessions)
        self.assertIsNone(aiflow_ui._resume_id(self.task("a"), "w1"))  # копия есть: claude attach, как раньше
        self.patch("a", worktree_dropped=aiflow.iso())
        self.assertEqual(aiflow_ui._resume_id(self.task("a"), "w1"), "uuid-w1")
        self.patch("a", worktree_dropped="kept")  # удалить не удалось: копия на месте
        self.assertIsNone(aiflow_ui._resume_id(self.task("a"), "w1"))

    def test_resume_command_is_built_for_the_terminal(self):
        import aiflow_ui
        seen = []
        real = aiflow_ui._open_tab
        aiflow_ui._open_tab = lambda root, command, title, manual, exact=False, focus=True, reuse=True: seen.append((command[1:], manual)) or "tab"
        self.addCleanup(setattr, aiflow_ui, "_open_tab", real)
        aiflow_ui.open_terminal(self.root, "uuid-w1", "t", tool="resume")
        aiflow_ui.open_terminal(self.root, "w1", "t")
        self.assertEqual(seen, [(["--resume", "uuid-w1"], "claude --resume uuid-w1"), (["attach", "w1"], "claude attach w1")])


def git(*args, cwd):
    return subprocess.run(["git", *args], cwd=cwd, capture_output=True, text=True, encoding="utf-8", check=True).stdout


class Command(ProjectCase):
    """Сама команда: удаляет только папку задачи в .claude/worktrees, сохраняет незакоммиченное, ветку не трогает."""

    def setUp(self):
        super().setUp()
        git("init", "-q", "-b", "master", cwd=self.root)
        git("-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "--allow-empty", "-m", "init", cwd=self.root)
        self.wt = self.root / ".claude" / "worktrees" / "a"
        git("worktree", "add", "-q", "-b", "ai/a", str(self.wt), cwd=self.root)
        (self.wt / "src").mkdir()
        (self.wt / "src" / "big.bin").write_bytes(b"x" * 5000)
        git("add", "src", cwd=self.wt)
        git("-c", "user.email=a@b", "-c", "user.name=t", "commit", "-q", "-m", "work", cwd=self.wt)

    def drop(self, path: Path | None = None, tid: str = "a") -> dict:
        with contextlib.redirect_stdout(io.StringIO()):
            aiflow.cmd_drop_worktree(argparse.Namespace(id=tid, dir=str(path or self.wt)), self.root)
        return aiflow.read_json(self.root / ".aiflow" / tid / "worktree.json")

    def test_worktree_is_removed_and_the_branch_stays(self):
        res = self.drop()
        self.assertEqual(res["status"], "done")
        self.assertGreaterEqual(res["freed"], 5000)
        self.assertFalse(self.wt.exists())
        self.assertEqual(len(git("worktree", "list", "--porcelain", cwd=self.root).split("worktree ")) - 1, 1)  # git забыл копию
        self.assertIn("ai/a", git("branch", "--list", "ai/a", cwd=self.root))  # коммиты задачи остаются в ветке

    def test_uncommitted_work_goes_to_the_stash(self):
        (self.wt / "src" / "big.bin").write_bytes(b"changed")
        (self.wt / "src" / "new.txt").write_text("new file", encoding="utf-8")
        res = self.drop()
        self.assertEqual(res["status"], "done")
        self.assertIn("незакоммиченное", res["stashed"])
        stash = git("stash", "list", cwd=self.root)
        self.assertIn("aiflow: a", stash)
        self.assertIn("new.txt", git("show", "--name-only", "--format=", "stash@{0}^3", cwd=self.root))

    def test_junction_is_removed_without_what_it_points_to(self):
        outside = self.tmp / "outside"
        outside.mkdir()
        (outside / "keep.txt").write_text("keep", encoding="utf-8")
        link = self.wt / "node_modules"
        if os.name == "nt":
            made = subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(outside)], capture_output=True).returncode == 0
        else:
            os.symlink(outside, link, target_is_directory=True)
            made = True
        if not made:
            self.skipTest("junction не создаётся")
        (self.root / ".git" / "info").mkdir(exist_ok=True)
        (self.root / ".git" / "info" / "exclude").write_text("node_modules\n", encoding="utf-8")
        self.assertEqual(self.drop()["status"], "done")
        self.assertTrue((outside / "keep.txt").is_file())

    def test_only_the_task_folder_in_worktrees_can_be_removed(self):
        for path, tid in ((self.root, "a"), (self.root / ".claude" / "worktrees", "worktrees"), (self.wt, "b")):
            with self.subTest(str(path)):
                res = self.drop(path, tid)
                self.assertEqual(res["status"], "failed")
                self.assertIn("не рабочая копия задачи", res["error"])
        self.assertTrue(self.wt.is_dir())
        self.assertTrue((self.root / ".git").is_dir())

    def test_folder_without_git_does_not_stash_the_project(self):
        # копию уже убрали, осталась пустая папка: git status в ней видел бы основную папку проекта
        (self.root / ".aiflow" / "config.json").write_text("{}", encoding="utf-8")
        (self.root / "notes.txt").write_text("untracked in the project", encoding="utf-8")
        git("worktree", "remove", "--force", str(self.wt), cwd=self.root)
        self.wt.mkdir()
        res = self.drop()
        self.assertEqual(res["status"], "done")
        self.assertTrue(res.get("not_a_worktree"))
        self.assertEqual(git("stash", "list", cwd=self.root), "")
        self.assertTrue((self.root / ".aiflow" / "config.json").is_file())
        self.assertTrue((self.root / "notes.txt").is_file())
        self.assertFalse(self.wt.exists())

    def test_missing_folder_is_done(self):
        self.assertEqual(self.drop(self.root / ".claude" / "worktrees" / "gone", "gone")["status"], "done")

    def test_retry_after_a_partial_removal_does_not_stash_the_deletions(self):
        aiflow.write_json(self.root / ".aiflow" / "a" / "worktree.json",
                          {"status": "failed", "started": True, "dir": str(self.wt), "freed": 100})
        (self.wt / "src" / "big.bin").unlink()  # прошлая попытка успела удалить файл
        res = self.drop()
        self.assertEqual(res["status"], "done")
        self.assertEqual(git("stash", "list", cwd=self.root), "")
        self.assertGreaterEqual(res["freed"], 100)


if __name__ == "__main__":
    unittest.main()
