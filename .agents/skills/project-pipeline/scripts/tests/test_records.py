"""Run all record operations against a private copy of the CLI."""
import contextlib
import importlib.util
import io
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock


class RecordsTest(unittest.TestCase):
    def setUp(self):
        sandbox = tempfile.TemporaryDirectory()
        self.addCleanup(sandbox.cleanup)
        script = Path(sandbox.name) / ".agents/skills/project-pipeline/scripts/records.py"
        script.parent.mkdir(parents=True)
        shutil.copyfile(Path(__file__).resolve().parents[1] / "records.py", script)
        spec = importlib.util.spec_from_file_location("records", script)
        self.cli = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.cli)
        self.cli.init()
        output = contextlib.redirect_stdout(io.StringIO())
        output.__enter__()
        self.addCleanup(output.__exit__, None, None, None)

    def task(self, standard=False):
        self.cli.task(SimpleNamespace(standard=standard, slug="sample", title="Тест",
                                      goal="Проверить CLI", tags="records"))
        self.key = list(self.cli.catalog(self.cli.INDEX.read_text(encoding="utf-8")))[-1]
        self.folder = self.cli.TASKS / self.key
        return self.load()

    def load(self):
        return self.cli.Record(self.key)

    def assign(self):
        self.cli.attempt(SimpleNamespace(task_id=self.key, unit="U1", role="qa", goal="Проверка"))

    def snapshot(self):
        return {p: p.read_bytes() for p in self.cli.PLAN.rglob("*") if p.is_file()}

    def test_utf8_pipe(self):
        self.task()
        env = os.environ.copy()
        env.pop("PYTHONIOENCODING", None)
        cmd = [sys.executable, self.cli.__file__, "resume", self.key]
        output = subprocess.check_output(cmd, env=env)
        self.assertIn("Проверить CLI", output.decode("utf-8"))
        env["PYTHONIOENCODING"] = "utf-16"
        self.assertIn("Проверить CLI", subprocess.check_output(cmd, env=env).decode("utf-16-le"))

    def test_lock_init_and_missing_newline(self):
        self.task()
        catalog = self.cli.INDEX
        catalog.write_bytes(catalog.read_bytes().rstrip())
        before = self.snapshot()
        self.cli.init()
        self.assertEqual(before, self.snapshot())
        with self.cli.writer():
            with self.assertRaises(ValueError), self.cli.writer():
                self.fail("Second writer got the lock")
        self.task(True)
        self.assertEqual(len(self.cli.catalog(catalog.read_text(encoding="utf-8"))), 2)

    def test_rollback(self):
        record = self.task(True)
        before = self.snapshot()
        original = self.cli.replace

        def fail_index(path, data):
            if path == self.cli.INDEX:
                raise OSError("Injected catalog failure")
            original(path, data)

        with mock.patch.object(self.cli, "replace", fail_index):
            for change in (lambda: record.change("ACTIVE"), lambda: self.task(True)):
                with self.assertRaises(OSError):
                    change()
                self.assertEqual(before, self.snapshot())
        self.assertEqual(list(self.cli.TASKS.iterdir()), [self.folder])

    def test_conflicting_edit(self):
        record = self.task()
        self.cli.INDEX.write_bytes(self.cli.INDEX.read_bytes() + b"\n")
        before = self.snapshot()
        with self.assertRaises(ValueError):
            record.change("ACTIVE")
        self.assertEqual(before, self.snapshot())

    def test_promotion_keeps_fragments_and_history(self):
        record = self.task()
        self.assign()
        self.assign()
        self.assertEqual(len(list((self.folder / "workers").glob("*/ASSIGNMENT.md"))), 2)
        with record.index.open("a", encoding="utf-8") as stream:
            stream.write("[План](#plan)\n")
        self.load().promote()
        self.assertIn("(INDEX.md#plan)", self.load().docs["SUMMARY"])
        with self.assertRaises(ValueError):
            self.load().promote()

    def test_status_and_broken_links(self):
        for standard in (False, True):
            record = self.task(standard)
            with self.assertRaises(ValueError):
                record.change("DONE")
            for state in ("ACTIVE", "BLOCKED", "ACTIVE", "FAILED"):
                self.load().change(state)
                self.assertEqual(self.load().state, state)
            with self.assertRaises(ValueError):
                self.load().change("ACTIVE")
            with record.index.open("a", encoding="utf-8") as stream:
                stream.write("[битый](#missing)\n")
            with self.assertRaises(ValueError):
                self.load()

    def ready(self, standard):
        record = self.task(standard)
        record.change("ACTIVE")
        self.assign()
        self.report = self.folder / "workers/U1-1/REPORT.md"
        self.report.write_text("Проверено", encoding="utf-8")
        for path in set(record.paths.values()):
            body = path.read_text(encoding="utf-8")
            body = body.replace("Следующий шаг — сверить исходное состояние", "Проверено")
            body = body.replace("Итоговая приёмка ещё не проводилась", "Принято")
            proof = "[R](workers/U1-1/REPORT.md)"
            separator = "|---" * 6 + "|\n"
            body = body.replace(separator, separator + f"| AC1 | Итог | U1 | Тест | {proof} | PASS |\n", 1)
            divider = "|---" * 10 + "|\n"
            body = body.replace(divider, divider + "| U1 | qa | Тест | x | y | нет | AC1 | ok | DONE | "
                                f"[A](workers/U1-1/ASSIGNMENT.md) {proof} |\n")
            path.write_text(body, encoding="utf-8")
        self.load().verify()

    def test_release_and_applicability(self):
        self.ready(True)
        status = self.folder / "STATUS.md"
        plan = self.folder / "PLAN.md"
        status.write_text(status.read_text(encoding="utf-8").replace("NOT_REQUESTED", "DEPLOYED"),
                          encoding="utf-8")
        with self.assertRaises(ValueError):
            self.load().verify()
        status.write_text(status.read_text(encoding="utf-8").replace("DEPLOYED", "VERIFIED"),
                          encoding="utf-8")
        original = plan.read_text(encoding="utf-8")
        plan.write_text(original.replace("[R](workers/U1-1/REPORT.md) | PASS", "— | N/A"), encoding="utf-8")
        with self.assertRaises(ValueError):
            self.load().verify()
        plan.write_text(original.replace("[R](workers/U1-1/REPORT.md) | PASS", "Нет UI | N/A"), encoding="utf-8")
        self.load().verify()

    def test_closing_both_formats(self):
        for standard in (False, True):
            self.ready(standard)
            self.load().change("DONE")
            self.assertEqual(self.load().state, "DONE")
            with self.assertRaises(ValueError):
                self.assign()

    def test_reject_incomplete_or_stale_evidence(self):
        self.ready(True)
        plan = self.folder / "PLAN.md"
        original = plan.read_text(encoding="utf-8")
        for old, bad in [("PASS", "OPEN"), ("PASS", "UNKNOWN"), ("AC1", "AC8"),
                         ("REPORT.md", "ASSIGNMENT.md"), ("workers/U1-1/REPORT.md", "PLAN.md"),
                         ("workers/U1-1/REPORT.md", "https://example.org")]:
            plan.write_text(original.replace(old, bad, 1), encoding="utf-8")
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.load().change("DONE")
        plan.write_text(original, encoding="utf-8")
        self.report.write_text("   ", encoding="utf-8")
        with self.assertRaises(ValueError):
            self.load().verify()
        self.report.write_text("История", encoding="utf-8")
        self.assign()
        with self.assertRaises(ValueError):
            self.load().verify()
        (self.folder / "workers/U1-2/REPORT.md").write_text("Новый", encoding="utf-8")
        plan.write_text(original.replace("U1-1", "U1-2").replace("U1-2", "U1-1", 1), encoding="utf-8")
        with self.assertRaises(ValueError):
            self.load().verify()

