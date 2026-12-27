"""Ведение и проверка локальных записей проекта."""
from contextlib import contextmanager
from tempfile import NamedTemporaryFile
from urllib.parse import unquote

import argparse
import os
import sys
from datetime import date
from pathlib import Path
import re
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[4]
PLAN = ROOT / ".plan"
TASKS = PLAN / "tasks"
INDEX = PLAN / "INDEX.md"
TODAY = date.today().isoformat()


def create(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("x", encoding="utf-8") as stream:
        stream.write(text.rstrip() + "\n")


def init():
    catalogs = {
        INDEX: """# Задачи проекта

| ID | Название | Цель | Компоненты | Статус | Создано | Обновлено | Связи |
|---|---|---|---|---|---|---|---|""",
        PLAN / "KNOWLEDGE/INDEX.md": """# База знаний

| Вывод | Область и версия | Источник | Проверено | Заменяет / заменён |
|---|---|---|---|---|""",
    }
    for path, text in catalogs.items():
        if not path.exists():
            create(path, text)


def task(args):
    init()
    key = f"{TODAY}-{args.slug}-{uuid4().hex[:8]}"
    folder = TASKS / key
    raw = INDEX.read_bytes()
    current = decode(raw)
    catalog(current)
    changes = {}
    records = {
        "TASK": f"""Цель — {args.goal}

Компоненты — {args.tags}

Результаты, ограничения и исключения

Допущения, исходная ревизия и локальные изменения""",
        "PLAN": """## Приёмка

| ID | Результат | Единица | Проверка и ожидание | Факт и доказательство | Статус |
|---|---|---|---|---|---|

## Работы

| ID | Владелец | Цель | Входы | Выходы и область записи | Зависимости и условия | AC | Проверки | Статус | Назначение и отчёт |
|---|---|---|---|---|---|---|---|---|---|

## Решения и изменения требований""",
        "STATUS": f"""PLANNED · {TODAY}

Выпуск — NOT_REQUESTED

## Блокеры и условия снятия""",
        "HANDOFF": f"""Цель — {args.goal}

Следующий шаг — сверить исходное состояние и заполнить критерии приёмки.

## Владельцы, открытые записи и риски

## Проверенная версия, оставшиеся проверки и внешние действия""",
        "SUMMARY": "Задача зарегистрирована. Итоговая приёмка ещё не проводилась.",
    }
    index = f"# {args.title}\n\n{key} · координатор · PLANNED · {TODAY}\n\n"
    if args.standard:
        for name, body in records.items():
            changes[folder / f"{name}.md"] = f"# {name}\n\n{body}\n"
            index += f"- [{name}]({name}.md)\n"
    else:
        index += " · ".join(f"[{n}](#{n.lower()})" for n in records)
        for name, body in records.items():
            section = re.sub(r"^## ", "### ", body, flags=re.MULTILINE)
            index += f"\n\n## {name}\n\n{section}"
    changes[folder / "INDEX.md"] = index.rstrip() + "\n"
    changes[INDEX] = (current.rstrip("\n") + "\n"
                      f"| [{key}](tasks/{key}/INDEX.md) | {args.title} | {args.goal} | "
                      f"{args.tags} | PLANNED | {TODAY} | {TODAY} | — |\n")
    folder.mkdir(parents=True)
    try:
        commit({INDEX: raw}, changes)
    except Exception:
        if not any(folder.iterdir()):
            folder.rmdir()
        raise
    print(key)


def attempt(args):
    folder = TASKS / args.task_id
    if not (folder / "INDEX.md").is_file():
        raise SystemExit("Неизвестная задача")
    require(Record(args.task_id).state in OPEN, "Задача не открыта")
    workers = folder / "workers"
    workers.mkdir(exist_ok=True)
    number = max((int(p.name.split("-")[-1]) for p in workers.glob(args.unit + "-*")
                  if p.name.split("-")[-1].isdigit()), default=0) + 1
    target = workers / f"{args.unit}-{number}"
    target.mkdir()
    progress = "PROGRESS.md" if (folder / "PLAN.md").exists() else "REPORT.md"
    gameplay = ""
    if args.role == "game_designer":
        gameplay = """
Укажи этап и механики из SPEC. Для проектирования передай сценарии игрока и ожидаемые результаты до реализации. Для независимой приёмки укажи версию игры, хеш сборки и наблюдения хоста и клиента.

Проверь обратную связь, экономику, сохранение и загрузку магазина, незавершённые действия и переподключение по разделам 7 и 9 регламента. Для непроверенных в игре сценариев оставь OPEN или BLOCKED.
"""
    create(target / "ASSIGNMENT.md", f"""# {target.name} · {args.role}

[Задача {args.task_id}](../../INDEX.md)

Цель — {args.goal}

## Входы, версия, решения и зависимости

## Область записи, ограничения, инструменты и разрешения

## Результаты, AC и обязательные проверки
{gameplay}
## Условия остановки и обращения к координатору

Прогресс веди в {progress}. Результат верни в REPORT.md в этой папке по разделу 7 регламента.
""")
    print((target / "ASSIGNMENT.md").relative_to(ROOT))


def field(value):
    if not value.strip() or any(c in value for c in "|\r\n"):
        raise argparse.ArgumentTypeError("Нужно непустое однострочное значение без |")
    return value.strip()


def identifier(pattern):
    def parse(value):
        if not re.fullmatch(pattern, value):
            raise argparse.ArgumentTypeError(f"Ожидается формат {pattern}")
        return value
    return parse


TASK_ID = r"[0-9]{4}-[0-9]{2}-[0-9]{2}-[a-z0-9-]+-[a-f0-9]{8}"
OPEN = ("PLANNED", "ACTIVE", "BLOCKED")
TARGETS = ("ACTIVE", "BLOCKED", "FAILED", "CANCELLED")
STATES = {*OPEN, *TARGETS, "DONE"}
SECTIONS = ("TASK", "PLAN", "STATUS", "HANDOFF", "SUMMARY")
LINK = re.compile(r"\[[^\]\n]*\]\(([^)\n]*)\)")


def require(condition, message):
    if not condition:
        raise ValueError(message)


@contextmanager
def writer():
    PLAN.mkdir(exist_ok=True)
    lock = PLAN / ".records.lock"
    try:
        lock.touch(exist_ok=False)
    except FileExistsError:
        raise ValueError("Занято .plan/.records.lock, проверьте активные процессы и записи") from None
    try:
        yield
    finally:
        lock.unlink()


def replace(path, data):
    stream = NamedTemporaryFile(dir=path.parent, delete=False)
    temp = Path(stream.name)
    try:
        with stream:
            stream.write(data)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def commit(before, changes):
    """Atomic per file. Refuse stale snapshots and undo completed writes on failure."""
    applied = {}
    for path, data in before.items():
        require(path.read_bytes() == data, f"Изменён {path}")
    try:
        for path, text in changes.items():
            previous = before.get(path)
            data = text.encode("utf-8")
            if previous is None:
                with path.open("xb") as stream:
                    applied[path] = data
                    stream.write(data)
            else:
                require(path.read_bytes() == previous, f"Изменён {path}")
                replace(path, data)
                applied[path] = data
    except Exception:
        for path in reversed(applied):
            require(path.read_bytes() == applied[path], f"Проверьте откат вручную, изменён {path}")
            if path in before:
                replace(path, before[path])
            else:
                path.unlink()
        raise


def decode(raw):
    return raw.decode("utf-8-sig").replace("\r\n", "\n")


def cells(line):
    require(line.startswith("|") and line.endswith("|"), "Повреждена строка таблицы")
    return [item.strip() for item in line[1:-1].split("|")]


def catalog(text):
    rows = {}
    require("| ID |" in text and "|---|" in text, "Нет таблицы задач")
    for line in text.splitlines():
        if not line.startswith("|"):
            require("](tasks/" not in line, "Повреждена строка каталога")
            continue
        fields = cells(line)
        require(len(fields) == 8, "Повреждён индекс задач")
        if fields[0] == "ID" or re.fullmatch("-+", fields[0]):
            continue
        key = fields[0].split("]")[0][1:]
        require(re.fullmatch(TASK_ID, key) and fields[0] == f"[{key}](tasks/{key}/INDEX.md)"
                and key not in rows and fields[4] in STATES, "Ошибка ID, ссылки или состояния в индексе")
        rows[key] = (line, fields)
    return rows


def anchors(text):
    for heading in re.findall(r"^#+\s+(.+)$", text, re.M):
        yield re.sub(r"[^\w -]", "", heading.lower()).replace(" ", "-")


def links(text, source):
    for url in LINK.findall(text):
        if url.startswith(("https://", "http://", "mailto:")):
            continue
        name, _, fragment = unquote(url).partition("#")
        require(url and not Path(name).anchor and ":" not in name, f"Нужен относительный путь {url}")
        target = (source.parent / name).resolve() if name else source
        require(target.is_relative_to(ROOT) and target.exists(), f"Битая ссылка {url}")
        if fragment:
            require(fragment.lower() in anchors(target.read_text(encoding="utf-8-sig")),
                    f"Не найден якорь {url}")
        yield target


def table(plan, title, columns, prefix):
    parts = re.split(rf"^##+ {title}[ \t]*$", plan, flags=re.M)
    require(len(parts) == 2, f"Нужен раздел {title}")
    block = re.split(r"^##+ ", parts[1], maxsplit=1, flags=re.M)[0].strip()
    lines = block.splitlines()
    require(len(lines) >= 2 and len(cells(lines[0])) == columns and cells(lines[0])[0] == "ID"
            and len(cells(lines[1])) == columns and all(re.fullmatch(":?-{3,}:?", c) for c in cells(lines[1])),
            f"Ошибка заголовка таблицы {title}")
    rows = {}
    for line in lines[2:]:
        row = cells(line)
        require(len(row) == columns and re.fullmatch(prefix + r"[1-9]\d*", row[0])
                and row[0] not in rows, f"Некорректная строка или повтор ID в {title}")
        rows[row[0]] = row
    return rows


def single(pattern, text):
    matches = list(re.finditer(pattern, text, re.M))
    require(len(matches) == 1, f"Ожидается одна запись {pattern}")
    return matches[0]


def filled(path):
    return path.is_file() and (bool(path.read_text(encoding="utf-8-sig").strip())
                               if path.suffix.lower() == ".md" else path.stat().st_size > 0)


class Record:
    def __init__(self, key):
        self.key = key
        self.folder = TASKS / key
        self.index = self.folder / "INDEX.md"
        self.before = {}
        self.global_text = self.read(INDEX)
        rows = catalog(self.global_text)
        require(key in rows, "Неизвестная задача")
        self.row, self.fields = rows[key]
        self.state = self.fields[4]
        self.text = self.read(self.index)
        self.header = single(rf"^{key} · [^·\n]+ · (\w+) · ([0-9-]+)$", self.text)
        self.compact = "[TASK](TASK.md)" not in self.text
        self.docs = {}
        self.paths = {}
        self.matches = {}
        list(links(self.text, self.index))
        for name in SECTIONS:
            target = f"#{name.lower()}" if self.compact else f"{name}.md"
            require(f"[{name}]({target})" in self.text, f"Нужна ссылка на {name}")
            if self.compact:
                part = single(rf"^## {name}\n([\s\S]*?)(?=^## (?:{'|'.join(SECTIONS)})$|\Z)", self.text)
                require(part.start() > self.header.end(), "Разместите статус карточки до разделов")
                self.matches[name] = part
                self.paths[name] = self.index
                body = part[1]
            else:
                path = self.folder / target
                self.paths[name] = path
                body = self.read(path)
                require(body.startswith(f"# {name}\n"), f"Нужен заголовок {name}")
                body = body.split("\n", 1)[1]
                list(links(body, path))
            require(body.strip(), f"Пустой раздел {name}")
            self.docs[name] = body
        status = single(r"^(\w+) · ([0-9-]+)$", self.docs["STATUS"])
        self.status = status
        require(self.header.groups() == status.groups() == (self.state, self.fields[6]),
                "Статусы или даты не согласованы")
        date.fromisoformat(self.fields[6])
        self.ac = table(self.docs["PLAN"], "Приёмка", 6, "AC")
        self.units = table(self.docs["PLAN"], "Работы", 10, "U")
        for row in self.ac.values():
            require(row[-1] in {"OPEN", "PASS", "FAIL", "BLOCKED", "N/A"}, f"Статус {row[0]}")
        for row in self.units.values():
            require(row[-2] in {"PENDING", "READY", "IN_PROGRESS", "SUBMITTED", "VERIFYING", "DONE",
                                "CHANGES_REQUESTED", "BLOCKED", "FAILED", "CANCELLED"}, f"Статус {row[0]}")
        self.release = single(r"^Выпуск — (\w+)$", self.docs["STATUS"])[1]
        require(self.release in {"NOT_REQUESTED", "PENDING", "READY", "DEPLOYED", "VERIFIED",
                                 "FAILED", "ROLLED_BACK"}, "Неизвестный статус выпуска")

    def read(self, path):
        require(path.resolve().is_relative_to(ROOT) and not path.is_symlink(), f"Недопустимый путь {path}")
        self.before[path] = path.read_bytes()
        return decode(self.before[path])

    def verify(self):
        require(self.ac and self.units, "Пустая таблица приёмки или работ")
        require(self.release in {"NOT_REQUESTED", "VERIFIED"}, "Выпуск не подтверждён")
        require("Следующий шаг — сверить исходное состояние" not in self.docs["HANDOFF"]
                and "Итоговая приёмка ещё не проводилась" not in self.docs["SUMMARY"],
                "Обновите HANDOFF и SUMMARY")
        source = self.paths["PLAN"]
        reports = {}
        for key, row in self.ac.items():
            require(all(row), f"Незаполненный критерий {key}")
            if row[-1] == "N/A":
                require(row[-2] not in {"—", "-", "N/A", "Ожидается"}, f"Нет причины {key}")
                continue
            evidence = list(links(row[-2], source))
            require(row[-1] == "PASS" and any(
                path not in {source, self.index, INDEX} and path.name.upper() != "ASSIGNMENT.MD"
                and filled(path) for path in evidence),
                    f"Нет PASS с доказательством {key}")
            refs = set(re.findall(r"\bU\d+\b", row[2]))
            require(refs and all(unit in self.units and key in re.findall(r"\bAC\d+\b", self.units[unit][6])
                                 for unit in refs), f"Нет связи работ с {key}")
            for proof in evidence:
                if proof.name.upper() == "REPORT.MD" and proof.parent.parent.name.lower() == "workers":
                    unit = proof.parent.name.split("-")[0]
                    require(unit in refs, f"Чужой отчёт для {key}")
                    reports.setdefault(unit, set()).add(proof)
        workers = self.folder / "workers"
        for path in workers.glob("U*-*"):
            require(path.name.split("-")[0] in self.units, f"Работа вне плана {path.name}")
        for key, row in self.units.items():
            require(all(row) and row[-2] == "DONE", f"Работа {key} не завершена")
            refs = set(re.findall(r"\bAC\d+\b", row[6]))
            require(refs and all(ac in self.ac and key in re.findall(r"\bU\d+\b", self.ac[ac][2])
                                 for ac in refs), f"Нет связи критериев с {key}")
            latest = max((int(p.name.split("-")[-1]) for p in workers.glob(key + "-*")
                          if p.name.split("-")[-1].isdigit()), default=0)
            attempt_dir = workers / f"{key}-{latest}"
            require(reports.get(key, set()) <= {attempt_dir / "REPORT.md"}, f"Старый отчёт {key}")
            paths = set(links(row[-1], source))
            for name in ("ASSIGNMENT.md", "REPORT.md"):
                path = attempt_dir / name
                require(latest and path in paths and filled(path), f"Нужна ссылка на непустой {path}")

    def change(self, state):
        require(self.state in OPEN, "Задача уже завершена")
        if state == "DONE":
            require(self.state == "ACTIVE", "Перед закрытием активируйте задачу")
            self.verify()
        self.fields[4], self.fields[6] = state, TODAY
        new_row = "| " + " | ".join(self.fields) + " |"
        stamp = f"{state} · {TODAY}"
        changes = {}
        status_path = self.paths["STATUS"]
        text = self.text
        if self.compact:
            offset = self.matches["STATUS"].start(1)
            text = text[:offset + self.status.start()] + stamp + text[offset + self.status.end():]
        else:
            changes[status_path] = "# STATUS\n" + self.docs["STATUS"].replace(self.status[0], stamp, 1)
        changes[self.index] = text[:self.header.start(1)] + stamp + text[self.header.end():]
        changes[INDEX] = self.global_text.replace(self.row, new_row, 1)
        commit(self.before, changes)

    def promote(self):
        require(self.compact, "Уже Standard")
        changes = {}
        index = self.text[:min(m.start() for m in self.matches.values())]
        for name, body in self.docs.items():
            target = self.folder / f"{name}.md"
            require(not target.exists(), f"Уже существует {target}")
            body = re.sub(r"^### ", "## ", body, flags=re.M)
            # Keep cross-section links reachable via the old index.
            local = set(anchors(body))
            def redirect(match):
                url = match[1]
                if url.startswith("#") and unquote(url[1:]).lower() not in local:
                    return match[0].replace("](#", "](INDEX.md#")
                return match[0]
            changes[target] = f"# {name}\n\n" + LINK.sub(redirect, body.lstrip("\n"))
            index += f"## {name}\n\n[{name}]({name}.md)\n\n"
            for heading in re.findall(r"^#+[ \t]+(.+)$", body, re.M):
                index += f"### {heading}\n\n[Перейти]({name}.md)\n\n"
        changes[self.index] = index
        commit(self.before, changes)


def manage(args):
    if not args.task_id:
        rows = catalog(INDEX.read_text(encoding="utf-8-sig"))
        for key, (_, fields) in rows.items():
            index = (TASKS / key / "INDEX.md").read_text(encoding="utf-8-sig")
            header = single(rf"^{key} · [^·\n]+ · (\w+) · ([0-9-]+)$", index)
            require(header.groups() == (fields[4], fields[6]), f"Проверьте состояние {key}")
            if fields[4] in OPEN:
                print(key, fields[4], *fields[1:4])
        for path in TASKS.glob("*/INDEX.md"):
            require(path.parent.name in rows, f"Нет записи в индексе для {path.parent.name}")
        return
    record = Record(args.task_id)
    if args.command == "resume":
        print(record.key, record.state, record.index.relative_to(ROOT))
        print("HANDOFF", record.docs["HANDOFF"].strip(), sep="\n")
        return
    if args.command == "verify":
        record.verify()
    elif args.command == "status":
        record.change(args.state)
    elif args.command == "close":
        record.change("DONE")
    elif args.command == "promote":
        record.promote()
    print(args.command, record.key, "OK")


if __name__ == "__main__":
    if not os.environ.get("PYTHONIOENCODING"):
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stderr.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True, dest="command")
    commands.add_parser("init").set_defaults(run=lambda args: init())
    new = commands.add_parser("task")
    new.set_defaults(run=task)
    new.add_argument("slug", type=identifier("[a-z0-9]+(-[a-z0-9]+)*"))
    for name in ("title", "goal", "tags"):
        new.add_argument(name, type=field)
    new.add_argument("--standard", action="store_true")
    assign = commands.add_parser("attempt")
    assign.set_defaults(run=attempt)
    assign.add_argument("task_id", type=identifier(TASK_ID))
    assign.add_argument("unit", type=identifier("U[1-9][0-9]*"))
    assign.add_argument("role", choices=sorted(p.stem for p in (ROOT / ".codex/agents").glob("*.toml")))
    assign.add_argument("goal", type=field)
    for name in ("validate", "status", "resume", "verify", "close", "promote"):
        action = commands.add_parser(name)
        action.set_defaults(run=manage)
        action.add_argument("task_id", type=identifier(TASK_ID), **({"nargs": "?"} if name == "resume" else {}))
        if name == "status":
            action.add_argument("state", choices=TARGETS)
    options = parser.parse_args()
    try:
        if options.command in {"validate", "verify", "resume"}:
            options.run(options)
        else:
            with writer():
                options.run(options)
    except (OSError, ValueError) as error:
        raise SystemExit(str(error)) from None
