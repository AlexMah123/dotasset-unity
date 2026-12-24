#!/usr/bin/env python3
"""Runs a command while a test project installs the package of this checkout, one caller per project at a time.

The test projects name the main checkout's Package/ in Packages/manifest.json. From a worktree this points them at
the worktree's Package/ for one command, then writes manifest.json and packages-lock.json back byte for byte.
Library/DotAssetAgent.lock holds the holder's pid and both original files, written before the manifest changes, so
a killed tool can be undone: by the next caller, or with --restore. The lock is cooperative, every Unity test run,
from the main checkout too, goes through this tool.
Usage: python tools/on_project.py --project <dir> [--wait SECONDS] -- <command...>
       python tools/on_project.py --project <dir> --restore
Exits with the command's code, 2 when the project cannot be taken, 1 when Unity would not let go of it afterwards.
"""
import argparse
import base64
import json
import os
import re
import subprocess
import sys
import time

from compile_check import main_checkout

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCRIPTS = os.path.join(REPO, "Package", "Scripts~")
WRAPPER = os.path.join(SCRIPTS, "dotasset.py")
sys.path.insert(0, SCRIPTS)
import dotasset  # noqa: E402

LOCK = os.path.join("Library", "DotAssetAgent.lock")
NAME = "com.alexmah.dotasset"
ENTRY = re.compile(rb'("' + re.escape(NAME.encode()) + rb'"\s*:\s*")((?:[^"\\]|\\.)*)(")')


class Refused(Exception):
    pass


def log(text):
    print("on_project: " + text, file=sys.stderr, flush=True)


def files(project):
    return [os.path.join(project, "Packages", n) for n in ("manifest.json", "packages-lock.json")]


def read_bytes(path):
    try:
        with open(path, "rb") as f:
            return f.read()
    except FileNotFoundError:
        return None


def write_bytes(path, data):
    """Whole or not at all. None removes the file."""
    if read_bytes(path) == data:
        return
    if data is None:
        os.remove(path)
        return
    with open(path + ".tmp", "wb") as f:
        f.write(data)
        f.flush()
        os.fsync(f.fileno())
    os.replace(path + ".tmp", path)


def read_record(project):
    try:
        data = read_bytes(os.path.join(project, LOCK))
        return None if data is None else json.loads(data.decode("utf-8"))
    except ValueError:
        # Killed while writing it, so before the manifest changed. check_manifest catches anything else.
        return {"Pid": 0}


def restore(project, record):
    """Writes the originals of a record back and removes the lock."""
    if record.get("Repointed"):
        for path, key in zip(files(project), ("Manifest", "PackagesLock")):
            write_bytes(path, None if record[key] is None else base64.b64decode(record[key]))
    os.remove(os.path.join(project, LOCK))


def check_manifest(project):
    """Without a lock the manifest must name the main checkout's package. Anything else was not left by this tool."""
    data = read_bytes(files(project)[0])
    found = ENTRY.search(data or b"")
    if not found:
        raise Refused("%s does not name %s" % (files(project)[0], NAME))
    value = json.loads('"%s"' % found.group(2).decode("utf-8"))
    expected = os.path.join(main_checkout(REPO), "Package")
    target = os.path.join(project, "Packages", value[len("file:"):])
    if not value.startswith("file:") or os.path.normcase(os.path.realpath(target)) != os.path.normcase(os.path.realpath(expected)):
        raise Refused("the manifest names %s, not the main checkout's package, and there is no %s to restore it from. "
                      "Set it back by hand" % (value, LOCK.replace(os.sep, "/")))


def take(project, restore_only):
    """One attempt, under the guard. True when done, or the pid that holds the project."""
    record = read_record(project)
    if record is not None:
        pid = record.get("Pid", 0)
        if dotasset.pid_alive(pid):
            return pid
        if dotasset.project_locked(project):
            raise Refused("its holder (pid %d) is gone but Unity still has the project, close it first: "
                          "python %s --project %s --quit" % (pid, WRAPPER, project))
        restore(project, record)
        log("restored what pid %d left behind" % pid)
    check_manifest(project)
    if restore_only:
        return True
    if dotasset.project_locked(project):
        raise Refused("Unity has the project open and nobody holds it through this tool, close it first")
    repointed = os.path.normcase(os.path.realpath(REPO)) != os.path.normcase(os.path.realpath(main_checkout(REPO)))
    package = os.path.join(REPO, "Package").replace(os.sep, "/")
    originals = [read_bytes(p) for p in files(project)]
    record = {"Pid": os.getpid(), "Package": package, "Started": time.time(), "Repointed": repointed}
    for key, data in zip(("Manifest", "PackagesLock"), originals):
        record[key] = None if data is None else base64.b64encode(data).decode("ascii")
    fd = os.open(os.path.join(project, LOCK), os.O_WRONLY | os.O_CREAT | os.O_EXCL)
    with os.fdopen(fd, "wb") as f:
        f.write(json.dumps(record).encode("utf-8"))
        f.flush()
        os.fsync(f.fileno())
    if repointed:
        value = json.dumps("file:" + package, ensure_ascii=False)[1:-1].encode("utf-8")
        write_bytes(files(project)[0], ENTRY.sub(lambda m: m.group(1) + value + m.group(3), originals[0]))
    return True


def acquire(project, wait, restore_only=False):
    # Two callers that both find a dead holder must not both restore, the second would delete the first one's lock.
    # The guard is an OS lock, so it never goes stale.
    guard = dotasset.BatchLock(os.path.join(project, "Library"))
    guard.path = os.path.join(project, LOCK + ".guard")
    deadline = time.time() + wait
    while True:
        holder = None
        if guard.try_acquire():
            try:
                holder = take(project, restore_only)
            finally:
                guard.release()
            if holder is True:
                return
        if time.time() >= deadline:
            raise Refused("held by %s" % ("pid %d, lock %s" % (holder, os.path.join(project, LOCK)) if holder
                                          else "another caller that is taking it"))
        time.sleep(0.5)


def release(project):
    """False when Unity still has the project: the lock stays, the manifest under an open editor too."""
    if dotasset.project_locked(project):
        log("Unity still has the project, asking it to quit")
        subprocess.call([sys.executable, WRAPPER, "--project", project, "--quit"], stdin=subprocess.DEVNULL)
        if dotasset.project_locked(project):
            log("Unity did not let go, the lock stays. Close it, then run --restore --project %s" % project)
            return False
    restore(project, read_record(project))
    return True


def main(argv=None):
    argv = list(sys.argv[1:] if argv is None else argv)
    command = []
    if "--" in argv:
        split = argv.index("--")
        argv, command = argv[:split], argv[split + 1:]
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--project", required=True, help="test project path")
    parser.add_argument("--wait", type=int, default=0, help="seconds to wait while another caller holds the project")
    parser.add_argument("--restore", action="store_true", help="only undo what a killed run left behind")
    args = parser.parse_args(argv)
    project = os.path.abspath(args.project)
    if args.restore == bool(command):
        parser.error("give either --restore or a command after --")
    if not os.path.isdir(os.path.join(project, "Packages")):
        log("error: no Unity project at %s" % project)
        return 2
    os.makedirs(os.path.join(project, "Library"), exist_ok=True)
    try:
        acquire(project, args.wait, args.restore)
    except Refused as e:
        log("error: %s: %s" % (project, e))
        return 2
    if args.restore:
        return 0
    code = 1
    try:
        code = subprocess.call(command, stdin=subprocess.DEVNULL)
    except OSError as e:
        log("error: cannot run %s: %s" % (command[0], e))
    finally:
        if not release(project):
            code = 1
    return code


if __name__ == "__main__":
    sys.exit(main())
