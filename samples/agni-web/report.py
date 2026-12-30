"""A self-contained, script-free snapshot. Only this run's sample data is included."""
from datetime import datetime
from html import escape
from pathlib import Path
import tempfile

from build import HERE, ROOT


def details(label, body):
    return f"<details><summary>{escape(label)}</summary><pre>{escape(body)}</pre></details>"


def save(requests, reports, permissions, services, commands, monitored, checks):
    rows = []
    for title, who, address, status, number in requests:
        outcome = "allowed" if status == 200 else "paused" if status == 503 else "refused"
        rows.append(f'<tr><td><span class="{outcome}">{status}</span></td><td>{escape(who)}</td>'
                    f'<td><code>{escape(address)}</code></td><td>{escape(title)}</td><td><code>{escape(number)}</code></td></tr>')
    trace = next(key for key in reports if key.startswith("number "))
    views = "".join(details("agniwatch " + key, text) for key, text in reports.items() if key != trace)
    sets = []
    for provider, groups in commands.items():
        name = {"Sqlite": "SQLite", "Postgres": "PostgreSQL", "SqlServer": "SQL Server"}[provider]
        summary = "\n\n".join(group + "\n" + ", ".join(names) for group, names in groups.items())
        sets.append(details(name + " · proposed command names", summary))
    now = datetime.now().astimezone().strftime("%d %b %Y · %H:%M:%S %Z")
    html = (HERE / "report.html").read_text(encoding="utf-8")
    groups = "".join(details(f"{title} · {len(cases)} passed", "\n".join(cases)) for title, cases in checks.items())
    values = {"groups": "<section><h2>Component checks</h2>" + groups + "</section>" if checks else "","time": escape(now), "count": str(len(rows)), "rows": "".join(rows),
              "trace": escape(trace), "evidence": escape(reports[trace]), "views": views,
              "monitor": "The alarm watcher ran during this visit." if monitored else
                         "Alarm monitoring was off. Add --monitor to start it during the visit.",
              "records": details("Record permissions and public addresses", permissions),
              "services": details("Files, repeat submissions and outside services", services),
              "providers": "".join(sets)}
    for key, text in values.items():
        html = html.replace("{{" + key + "}}", text)
    folder = ROOT / "artifacts" / "web-evaluation"
    folder.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=folder,
                                     prefix="visit-", suffix=".html", delete=False) as output:
        output.write(html)
    return Path(output.name)
