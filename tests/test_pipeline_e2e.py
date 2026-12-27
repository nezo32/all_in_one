"""Run the public CLI in a disposable project. Worker records are test fixtures."""
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
SCRIPT = Path(".agents/skills/project-pipeline/scripts/records.py")


class PipelineJourney(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / SCRIPT.parent).mkdir(parents=True)
        shutil.copyfile(ROOT / SCRIPT, self.root / SCRIPT)
        shutil.copytree(ROOT / ".codex/agents", self.root / ".codex/agents")

    def cli(self, *args, reject=False):
        # A fresh interpreter for every step, including recovery after interruption.
        result = subprocess.run(
            [sys.executable, "-X", "utf8", str(SCRIPT), *args],
            cwd=self.root, capture_output=True, encoding="utf-8", timeout=20,
            env={**os.environ, "PYTHONIOENCODING": "utf-8"},
        )
        detail = f"{args}: {result.stdout} {result.stderr}"
        self.assertNotIn("Traceback", result.stderr, detail)
        self.assertEqual(result.returncode == 0, not reject, detail)
        return result.stdout.strip()

    def assert_refused_without_changes(self, *args):
        def snapshot():
            return {p: p.read_bytes() for p in (self.root / ".plan").rglob("*") if p.is_file()}

        before = snapshot()
        self.cli(*args, reject=True)
        self.assertEqual(before, snapshot())

    def test_designer_assignment_requires_local_profile(self):
        key = self.cli("task", "design", "Интерфейс", "Проверить дизайн", "веб")
        self.cli("status", key, "ACTIVE")
        attempt = self.cli("attempt", key, "U1", "designer", "Дизайн интерфейса")
        assignment = self.root / ".plan/tasks" / key / "workers/U1-1/ASSIGNMENT.md"
        content = assignment.read_text(encoding="utf-8")
        self.assertIn("# U1-1 · designer", content)
        self.assertIn("Дизайн интерфейса", content)
        self.assertIn("U1-1", attempt)
        self.cli("validate", key)

        (self.root / ".codex/agents/designer.toml").unlink()
        self.assert_refused_without_changes("attempt", key, "U2", "designer", "Проверка")

    def test_game_designer_stages_and_local_profile(self):
        key = self.cli("task", "gameplay", "Магазин", "Сохранить прогресс", "кооператив", "--standard")
        self.cli("status", key, "ACTIVE")
        workers = self.root / ".plan/tasks" / key / "workers"
        self.cli("attempt", key, "U1", "designer", "Интерфейс")
        ui = workers / "U1-1/ASSIGNMENT.md"
        original = ui.read_bytes()
        self.assertNotIn("хост", original.decode("utf-8"))

        for unit, goal in (("U2", "Сценарии игрока"), ("U3", "Независимая приёмка")):
            output = self.cli("attempt", key, unit, "game_designer", goal)
            assignment = workers / f"{unit}-1/ASSIGNMENT.md"
            self.assertEqual(self.root / output, assignment)
            content = assignment.read_text(encoding="utf-8")
            self.assertIn(f"# {unit}-1 · game_designer", content)
            self.assertIn(goal, content)
            self.assertIn("хоста и клиента", content)
            self.assertIn("OPEN или BLOCKED", content)
            self.assertIn("PROGRESS.md", content)

        (self.root / ".codex/agents/game_designer.toml").unlink()
        self.assert_refused_without_changes("attempt", key, "U3", "game_designer", "Перепроверить")
        self.cli("validate", key)
        self.assertEqual(original, ui.read_bytes())

    def test_conflicting_records(self):
        key = self.cli("task", "conflict", "Задача", "Сохранить записи", "индекс")
        self.cli("status", key, "ACTIVE")
        task = self.root / ".plan/tasks" / key
        catalog = self.root / ".plan/INDEX.md"
        original = catalog.read_text(encoding="utf-8")
        catalog.write_text(original.replace("| ACTIVE |", "| BLOCKED |"), encoding="utf-8")
        self.assert_refused_without_changes("validate", key)
        self.assert_refused_without_changes("status", key, "FAILED")
        catalog.write_text(original, encoding="utf-8")
        (task / "SUMMARY.md").write_text("Существующее резюме", encoding="utf-8")
        self.assert_refused_without_changes("promote", key)

    def test_rework_and_recovery(self):
        key = self.cli("task", "export", "Экспорт", "Сохранить café", "текст")
        task = self.root / ".plan/tasks" / key
        index = task / "INDEX.md"
        self.cli("status", key, "ACTIVE")
        self.cli("status", key, "DONE", reject=True)

        def assign(unit, role, goal):
            self.cli("attempt", key, unit, role, goal)

        def report(attempt):
            return task / "workers" / attempt / "REPORT.md"

        assign("U1", "implementer", "Экспортировать café")
        assign("U2", "qa", "Проверить точное совпадение строки")
        output = task / "export.txt"
        expected = task / "expected.txt"
        with ThreadPoolExecutor(max_workers=2) as pool:
            export = pool.submit(output.write_text, "cafe", encoding="utf-8")
            fixture = pool.submit(expected.write_text, "café", encoding="utf-8")
            export.result()
            fixture.result()
        report("U1-1").write_text("Экспортирован cafe", encoding="utf-8")
        self.assertNotEqual(output.read_bytes(), expected.read_bytes())
        report("U2-1").write_text("FAIL. Потерян акцент.", encoding="utf-8")

        def record(path, number, state, title):
            rows = []
            units = []
            for n, role in enumerate(("implementer", "qa"), 1):
                base = f"workers/U{n}-{number}"
                proof = f"[Отчёт]({base}/REPORT.md)"
                rows.append(f"| AC{n} | {title} | U{n} | UTF-8 | {proof} | {state} |")
                status = "DONE" if state == "PASS" else "CHANGES_REQUESTED"
                units.append(
                    f"| U{n} | {role} | {title} | текст | {base} | нет | AC{n} | "
                    f"UTF-8 | {status} | [Задание]({base}/ASSIGNMENT.md) {proof} |"
                )
            lines = path.read_text(encoding="utf-8").splitlines()
            data = [line for line in lines if not line.startswith(("| AC", "| U"))]
            for i, line in enumerate(data):
                if line.startswith("|---"):
                    data[i] += "\n" + "\n".join(rows if line.count("|") == 7 else units)
            path.write_text("\n".join(data) + "\n", encoding="utf-8")

        record(index, 1, "FAIL", "Сохранить café")
        self.cli("validate", key)
        self.cli("close", key, reject=True)
        history = {p: p.read_bytes() for p in (task / "workers").rglob("*.md")}
        self.cli("promote", key)
        self.assertIn("## PLAN", index.read_text(encoding="utf-8"))
        plan = task / "PLAN.md"
        self.assertIn("CHANGES_REQUESTED", plan.read_text(encoding="utf-8"))
        with plan.open("a", encoding="utf-8") as stream:
            stream.write("Уточнение после U2-1. Сохранить также кириллицу.\n")
        handoff = task / "HANDOFF.md"
        handoff.write_text("# HANDOFF\nОткрыт дефект U2-1. Проверить café и ё.\n", encoding="utf-8")
        self.cli("status", key, "BLOCKED")
        self.assertIn(key, self.cli("resume"))
        self.assertIn("Проверить café и ё", self.cli("resume", key))
        self.cli("status", key, "ACTIVE")
        assign("U1", "implementer", "Исправить экспорт café и ё")
        assign("U2", "qa", "Повторно проверить café и ё")
        for path, original in history.items():
            self.assertEqual(path.read_bytes(), original)
        output.write_text("café и ё", encoding="utf-8")
        report("U1-2").write_text("Экспорт исправлен, UTF-8.", encoding="utf-8")
        self.assertEqual(output.read_bytes(), "café и ё".encode("utf-8"))
        handoff.write_text("# HANDOFF\nU1 и U2 завершены, выпуск не запрошен.\n", encoding="utf-8")
        (task / "SUMMARY.md").write_text("# SUMMARY\nАкценты и кириллица сохранены.\n", encoding="utf-8")
        record(plan, 2, "PASS", "Сохранить café и ё")
        self.assert_refused_without_changes("verify", key)  # Last QA report is missing.
        self.assert_refused_without_changes("close", key)
        report("U2-2").write_text("PASS. café и ё совпали побайтно.", encoding="utf-8")
        latest = plan.read_text(encoding="utf-8")
        plan.write_text(latest.replace("workers/U2-2/", "workers/U2-1/", 1), encoding="utf-8")
        self.assert_refused_without_changes("verify", key)  # Only the AC cites the old report.
        plan.write_text(latest.replace("workers/U2-2/", "workers/U2-1/"), encoding="utf-8")
        self.assert_refused_without_changes("close", key)  # Existing but obsolete evidence.
        plan.write_text(latest, encoding="utf-8")
        self.cli("verify", key)
        self.cli("close", key)
        self.cli("validate", key)
        self.assertNotIn(key, self.cli("resume"))
        for path in (index, task / "STATUS.md", self.root / ".plan/INDEX.md"):
            self.assertIn("DONE", path.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
