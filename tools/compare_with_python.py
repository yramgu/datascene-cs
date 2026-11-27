"""Run the Python and the C# command-line tools on the same projects and compare what they produce.

    python tools/compare_with_python.py PROJECT.dplot [PROJECT.dplot ...]
        [--python-app E:/Perso/datascene] [--cs-exe src/DataScene.Cli/bin/Release/net10.0/datascene-cli.exe]

Use a Python environment with the Python app's requirements (pandas). For each project it compares:
  info     the printed listing, exactly (paths aside)
  pivot    every plot's pivot table as CSV: text exactly, numbers to 1e-9 relative
  export   every plot's HTML (html-cdn): the page exactly, the figure JSON structurally (numbers to 1e-9)
Exit code 0 when everything matches, 1 otherwise.
"""

from __future__ import annotations

import argparse
import json
import math
import re
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
FIG = re.compile(r"(?<=const fig = )(\{.*?\})(?=;\n)", re.S)


def run(cmd: list[str], cwd: Path | None = None) -> tuple[int, str, str]:
    p = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding="utf-8")
    return p.returncode, p.stdout.replace("\r\n", "\n"), p.stderr.replace("\r\n", "\n")


def close(a, b) -> bool:
    if isinstance(a, bool) or isinstance(b, bool):
        return a == b
    if isinstance(a, (int, float)) and isinstance(b, (int, float)):
        if math.isnan(a) or math.isnan(b):
            return math.isnan(a) and math.isnan(b)
        return a == b or abs(a - b) <= 1e-9 * max(abs(a), abs(b)) or abs(a - b) < 1e-12
    return a == b


def diff_json(e, a, path="$", out=None, limit=10):
    out = [] if out is None else out
    if len(out) >= limit:
        return out
    if isinstance(e, dict) and isinstance(a, dict):
        for k in e.keys() | a.keys():
            if k not in a or k not in e:
                out.append(f"{path}.{k}: only in {'Python' if k in e else 'C#'}")
            else:
                diff_json(e[k], a[k], f"{path}.{k}", out, limit)
    elif isinstance(e, list) and isinstance(a, list):
        if len(e) != len(a):
            out.append(f"{path}: {len(e)} items in Python, {len(a)} in C#")
        for i, (x, y) in enumerate(zip(e, a)):
            diff_json(x, y, f"{path}[{i}]", out, limit)
    elif not close(e, a):
        out.append(f"{path}: Python {json.dumps(e)[:80]}, C# {json.dumps(a)[:80]}")
    return out


def diff_csv(e: str, a: str) -> list[str]:
    el, al = e.splitlines(), a.splitlines()
    if len(el) != len(al):
        return [f"{len(el)} lines in Python, {len(al)} in C#"]
    out = []
    for n, (x, y) in enumerate(zip(el, al), 1):
        if x == y:
            continue
        xs, ys = x.split(","), y.split(",")
        def num(s):
            try:
                return float(s)
            except ValueError:
                return None
        if len(xs) != len(ys) or any(p != q and not (num(p) is not None and num(q) is not None and close(num(p), num(q)))
                                     for p, q in zip(xs, ys)):
            out.append(f"line {n}: Python {x[:100]!r}\n          C#     {y[:100]!r}")
    return out


def compare(project: Path, py_app: Path, cs_exe: Path, tmp: Path) -> list[str]:
    problems: list[str] = []
    py = [sys.executable, "-m", "datascene.cli"]
    cs = [str(cs_exe)]

    code_p, out_p, err_p = run(py + ["info", str(project)], cwd=py_app)
    code_c, out_c, err_c = run(cs + ["info", str(project)])
    if (code_p, out_p, err_p) != (code_c, out_c, err_c):
        problems.append(f"info differs:\n--- Python ({code_p})\n{out_p}{err_p}\n--- C# ({code_c})\n{out_c}{err_c}")
    if code_p != 0:
        return problems

    plots = re.findall(r"^  (\S+)\s+(?:scatter|line|bar|box|heatmap|contour) ", out_p, re.M)
    for pid in plots:
        files = {}
        for name, cmd, cwd in (("py", py, py_app), ("cs", cs, None)):
            f = tmp / f"{name}_{pid}.csv"
            code, _, err = run(cmd + ["pivot", str(project), "--plot", pid, "-o", str(f)], cwd=cwd)
            files[name] = (code, f.read_text(encoding="utf-8") if f.exists() else err.strip())
        if files["py"][0] != files["cs"][0]:
            problems.append(f"pivot {pid}: Python exit {files['py'][0]} ({files['py'][1]}), C# exit {files['cs'][0]} ({files['cs'][1]})")
        elif files["py"][0] == 0:
            problems += [f"pivot {pid} CSV {d}" for d in diff_csv(files["py"][1], files["cs"][1])]
        elif files["py"][1] != files["cs"][1]:
            problems.append(f"pivot {pid} error: Python {files['py'][1]!r}, C# {files['cs'][1]!r}")

    dirs = {"py": tmp / "html_py", "cs": tmp / "html_cs"}
    code_p, _, err_p = run(py + ["export", str(project), "--format", "html-cdn", "--out", str(dirs["py"])], cwd=py_app)
    code_c, _, err_c = run(cs + ["export", str(project), "--format", "html-cdn", "--out", str(dirs["cs"])])
    if (code_p, err_p) != (code_c, err_c):
        problems.append(f"export: Python exit {code_p} {err_p.strip()!r}, C# exit {code_c} {err_c.strip()!r}")
    elif code_p == 0:
        names_p = sorted(p.name for p in dirs["py"].iterdir())
        names_c = sorted(p.name for p in dirs["cs"].iterdir())
        if names_p != names_c:
            problems.append(f"export file names: Python {names_p}, C# {names_c}")
        for name in set(names_p) & set(names_c):
            hp = (dirs["py"] / name).read_text(encoding="utf-8")
            hc = (dirs["cs"] / name).read_text(encoding="utf-8")
            fp, fc = FIG.search(hp), FIG.search(hc)
            if FIG.sub("FIG", hp) != FIG.sub("FIG", hc):
                problems.append(f"export {name}: the page around the figure differs")
            if fp and fc:
                d = diff_json(json.loads(fp.group(1).replace("<\\/", "</")), json.loads(fc.group(1).replace("<\\/", "</")))
                problems += [f"export {name} figure {x}" for x in d]
    return problems


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("projects", nargs="+", type=Path)
    ap.add_argument("--python-app", type=Path, default=Path("E:/Perso/datascene"))
    ap.add_argument("--cs-exe", type=Path, default=REPO / "src/DataScene.Cli/bin/Release/net10.0/datascene-cli.exe")
    args = ap.parse_args()
    if not args.cs_exe.exists():
        print(f"C# CLI not found at {args.cs_exe}: build it with  dotnet build src/DataScene.Cli -c Release")
        return 2
    failed = 0
    for project in args.projects:
        with tempfile.TemporaryDirectory(prefix="ds_compare_") as tmp:
            problems = compare(project.resolve(), args.python_app, args.cs_exe, Path(tmp))
        print(f"{'SAME' if not problems else 'DIFFERENT'}  {project}")
        for p in problems[:30]:
            print("    " + p.replace("\n", "\n    "))
        failed += bool(problems)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
