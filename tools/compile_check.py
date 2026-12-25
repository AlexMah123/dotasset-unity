#!/usr/bin/env python3
"""Compiles Package/Editor with the exact compiler, references and defines each test project's Unity uses.

A Unity project records how it compiled DotAsset.Editor in Library/Bee/1900b0aE.dag.json and its .rsp files.
This reuses that command with the current sources (new files included) and C# 7.3, writes the dll to a
temporary folder, and touches nothing in the project. Each project must have opened once with the package.
Two more passes swap Unity's base class library for .NET Standard 2.1 and for Microsoft's .NET Framework 4.8
reference assemblies, which refuse what Unity's own profile lets through, e.g. string.Contains(char).
Warnings about obsolete APIs in the package fail the check, as the code rules forbid them.
Usage: python tools/compile_check.py [project ...]   (default: every DotAssetTest-* next to the main checkout that uses this package)
"""
import glob
import json
import os
import re
import shlex
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EDITOR = os.path.join(REPO, "Package", "Editor")
DAG = os.path.join("Library", "Bee", "1900b0aE.dag.json")
NET48 = os.path.join(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"),
                     "Reference Assemblies", "Microsoft", "Framework", ".NETFramework", "v4.8")
# Unity 6.7 adds this analyzer. Its source generator writes C# 9 code, which the 7.3 check cannot compile, and the
# package needs none of it. It also raises UAL0010 and UAL0013, so only Unity's own log lists those.
GENERATOR = "/Unity.Analyzers.Common.dll"
OBSOLETE = ("CS0612", "CS0618", "CS0619", "CS0672")
DIAGNOSTIC = re.compile(r"^(.*?)\((\d+),(\d+)\): (error|warning) (CS\d+|\w+): (.*)$")


def own_assembly(folder):
    return any(f.endswith(".asmdef") for f in os.listdir(folder))


def sources(root=EDITOR):
    """The .cs files of the assembly whose .asmdef is in root. A subfolder with an .asmdef of its own is another one."""
    found = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = sorted(d for d in dirnames if not d.endswith("~") and not d.startswith(".")
                             and not own_assembly(os.path.join(dirpath, d)))
        found += [os.path.join(dirpath, f).replace(os.sep, "/") for f in sorted(filenames) if f.endswith(".cs")]
    return found


# Assemblies inside the package that compile only in some projects: (name, folder). A project that compiled one has
# its command in the DAG, and the check builds it against the DotAsset.Editor.dll it just made.
OPTIONAL = [("DotAsset.Editor.UnityCli", os.path.join(EDITOR, "UnityCli")),
            ("DotAsset.Editor.TextMeshPro", os.path.join(EDITOR, "TextMeshPro"))]


def main_checkout(repo):
    """The folder of the main checkout that repo is a worktree of, repo itself for the main checkout or without git."""
    try:
        r = subprocess.run(["git", "-C", repo, "rev-parse", "--git-common-dir"], stdin=subprocess.DEVNULL, capture_output=True, text=True,
                           encoding="utf-8", errors="replace")
    except OSError:
        return repo
    if r.returncode != 0:
        return repo
    return os.path.dirname(os.path.abspath(os.path.join(repo, r.stdout.strip())))


def installs_package(project):
    try:
        with open(os.path.join(project, "Packages", "manifest.json"), encoding="utf-8-sig") as f:
            return "com.alexmah.dotasset" in json.load(f).get("dependencies", {})
    except (OSError, ValueError):
        return False


def default_projects():
    """DotAssetTest-* projects next to the main checkout that install this package, one per Unity version."""
    seen, picked = set(), []
    for project in sorted(glob.glob(os.path.join(os.path.dirname(main_checkout(REPO)), "DotAssetTest-*"))):
        if not installs_package(project):
            continue
        version = unity_version(project)
        if version not in seen:
            seen.add(version)
            picked.append(project)
    return picked


def unity_version(project):
    try:
        with open(os.path.join(project, "ProjectSettings", "ProjectVersion.txt"), encoding="utf-8") as f:
            return f.readline().split(":", 1)[1].strip()
    except (OSError, IndexError):
        return "?"


def compile_command(project, assembly="DotAsset.Editor"):
    """The csc argv Unity runs for assembly, with the .rsp paths it names. None when not found."""
    path = os.path.join(project, DAG)
    if not os.path.isfile(path):
        return None
    with open(path, encoding="utf-8") as f:
        dag = json.load(f)
    for n in dag.get("Nodes", []):
        action = n.get("Action", "")
        if "/%s.rsp" % assembly in action.replace("\\", "/") and "csc" in action:
            return shlex.split(action, posix=False)
    return None


def swap_framework(lines, profile):
    """Unity's 4.8 API profile accepts more than .NET Framework 4.8 or .NET Standard 2.1 do, string.Contains(char)
    for one. These replace its base class references with Microsoft's 4.8 reference assemblies, or with
    netstandard.dll and the shims that let Unity's own dlls resolve against it."""
    if profile == "unity":
        return lines
    kept, unity_api = [], None
    for l in lines:
        m = re.match(r'^-r:"(.*/UnityReferenceAssemblies/unity-4\.8-api/)(.*)"$', l)
        if not m:
            kept.append(l)
            continue
        unity_api = m.group(1)
        if profile == "net48":
            ref = os.path.join(NET48, *m.group(2).split("/"))
            if m.group(2) == "Facades/netstandard.dll":
                kept.append(l)  # Unity's dlls need netstandard 2.1, its facade only forwards to the 4.8 types
            elif os.path.isfile(ref):
                kept.append('-r:"%s"' % ref)
    if unity_api and profile == "netstandard2.1":
        data = os.path.dirname(os.path.dirname(os.path.dirname(unity_api)))
        kept.append('-r:"%s/NetStandard/ref/2.1.0/netstandard.dll"' % data)
        kept += ['-r:"%s"' % s.replace(os.sep, "/") for s in
                 sorted(glob.glob(os.path.join(data, "NetStandard", "compat", "2.1.0", "shims", "netfx", "*.dll")))]
    return kept


def check(project, profile="unity"):
    """(project, version, profile, problems, warnings, optional assemblies built) for one project. The optional
    assemblies are built on Unity's own profile only."""
    version = unity_version(project)
    argv = compile_command(project)
    if not argv:
        return project, version, profile, ["no DotAsset.Editor compile recorded in %s, open the project once" % DAG], [], []
    out = tempfile.mkdtemp(prefix="dotasset_compile_")
    problems, warnings = build(project, argv, "DotAsset.Editor", sources(), profile, out, None)
    extras = []
    if not problems and profile == "unity":
        for assembly, folder in OPTIONAL:
            extra = compile_command(project, assembly)
            if extra:
                p, w = build(project, extra, assembly, sources(folder), profile, out, os.path.join(out, "DotAsset.Editor.dll"))
                problems += p
                warnings += w
                extras.append(assembly)
    for name in os.listdir(out):
        os.remove(os.path.join(out, name))
    os.rmdir(out)
    return project, version, profile, sorted(set(problems)), sorted(set(warnings)), extras


def build(project, argv, assembly, files, profile, out, editor_dll):
    """Runs Unity's compile of assembly with files instead of its recorded sources, into out. editor_dll replaces the
    project's own DotAsset.Editor reference. Returns (problems, warnings)."""
    rsp = os.path.join(out, assembly + ".rsp")
    command = []
    for a in argv:
        a = a.strip('"')
        if a == "/shared":
            continue  # the compiler server outlives the check
        if a.startswith("@") and a.endswith(assembly + ".rsp"):
            with open(os.path.join(project, a[1:]), encoding="utf-8-sig") as f:
                lines = [l.strip() for l in f if l.strip()]
            keep = swap_framework([l for l in lines if not l.startswith(("-out:", "-refout:", "-langversion:"))
                                   and not (l.startswith("-analyzer:") and l.rstrip('"').endswith(GENERATOR))
                                   and not (l.startswith('"') and l.endswith('.cs"'))], profile)
            if editor_dll:
                keep = ['-r:"%s"' % editor_dll if re.match(r'^-r:".*[/\\]DotAsset\.Editor(\.ref)?\.dll"$', l) else l
                        for l in keep]
            keep += ['-out:"%s"' % os.path.join(out, assembly + ".dll"), "-langversion:7.3"]
            keep += ['"%s"' % s for s in files]
            with open(rsp, "w", encoding="utf-8") as f:
                f.write("\n".join(keep) + "\n")
            command.append("@" + rsp)
        else:
            command.append(a)
    r = subprocess.run(command, cwd=project, stdin=subprocess.DEVNULL, capture_output=True, text=True, encoding="utf-8", errors="replace")
    problems, warnings = [], []
    editor = os.path.normcase(os.path.normpath(EDITOR))
    for line in (r.stdout + r.stderr).splitlines():
        m = DIAGNOSTIC.match(line.strip())
        if not m:
            continue
        where = os.path.normcase(os.path.normpath(m.group(1)))
        text = "%s(%s): %s %s: %s" % (os.path.relpath(m.group(1), REPO).replace(os.sep, "/") if where.startswith(editor)
                                      else m.group(1), m.group(2), m.group(4), m.group(5), m.group(6))
        if m.group(4) == "error" or (where.startswith(editor) and m.group(5) in OBSOLETE):
            problems.append(text)
        elif where.startswith(editor):
            warnings.append(text)
    if r.returncode != 0 and not problems:
        problems.append("%s: csc exit %d\n%s" % (assembly, r.returncode, (r.stdout + r.stderr).strip()[-2000:]))
    return problems, warnings


def main():
    projects = sys.argv[1:] or default_projects()
    if not projects:
        print("no test projects found, name them: python tools/compile_check.py <project> ...")
        return 2
    # Every Unity with its own profile, then the stricter base class libraries: .NET Standard 2.1 on the newest,
    # .NET Framework 4.8 on the oldest (newer Unity APIs add Span overloads, Microsoft's 4.8 set has no Span).
    by_version = sorted(projects, key=lambda p: [int(x) for x in re.findall(r"\d+", unity_version(p))[:3]] or [0])
    jobs = [(p, "unity") for p in projects] + [(by_version[-1], "netstandard2.1")]
    if os.path.isdir(NET48):
        jobs.append((by_version[0], "net48"))
    else:
        print("skip .NET Framework 4.8 pass, no reference assemblies at %s" % NET48)
    failed = 0
    with ThreadPoolExecutor(max_workers=len(jobs)) as pool:
        for project, version, profile, problems, warnings, extras in pool.map(lambda j: check(*j), jobs):
            failed += 1 if problems else 0
            print("%-4s Unity %-12s %-15s %s%s" % ("FAIL" if problems else "ok", version,
                                                   "" if profile == "unity" else profile,
                                                   os.path.basename(os.path.normpath(project)),
                                                   "".join("  +" + e for e in extras)))
            for p in problems:
                print("     " + p.replace("\n", "\n     "))
            for w in warnings:
                print("     " + w)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
