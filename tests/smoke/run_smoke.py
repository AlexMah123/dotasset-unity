#!/usr/bin/env python3
"""End-to-end smoke test in a real Unity project. Exercises every group through dotasset.py.

Creates everything under Assets/DotAssetSmoke and deletes it at the end. Run it once with the editor closed
(headless route) and once with the editor open (queue route):

  python tests/smoke/run_smoke.py --project /path/to/UnityProject [--unity /path/to/Unity] [--clean] [--keep]

--only "edit asset,delete" runs create and the matching steps, to prove one change before a full run.

With the editor open, save or close any Untitled scene first: Unity cannot open a scene next to one.
Steps that change assets read the result back through an export, dry runs and failed targets must leave files as
they were, and the audits get seeded issues to find and fix. Prints one line per step and exits 1 if any step
failed. Steps that write files to disk restart the host, or with the editor open refresh it through the smoke
helper and wait for the scripts to compile.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import time
import uuid
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
PACKAGE = os.path.join(HERE, "..", "..", "Package")
WRAPPER = os.path.join(PACKAGE, "Scripts~", "dotasset.py")
HELPER = os.path.join(HERE, "helper")
with open(os.path.join(PACKAGE, "package.json"), encoding="utf-8") as _f:
    VERSION = json.load(_f)["version"]
# Every run this repo defines, from the class files: <Group>/<RunName>Command.cs
RUNS = sorted(n[:-len("Command.cs")] for g in ("Export", "Import", "Edit", "Migrate", "Audit")
              for n in os.listdir(os.path.join(PACKAGE, "Editor", g)) if n.endswith("Command.cs"))
ROOT = "Assets/DotAssetSmoke"
BASE = []   # the wrapper command line, set by main
SPECS = {}  # spec files shared between steps, set by main
JOURNALED = {}  # run name: whether any of its -apply runs kept a journal


def spec(name, data, tmp):
    path = os.path.join(tmp, name + ".json")
    with open(path, "w") as f:
        json.dump(data, f, indent=2)
    return path.replace("\\", "/")


def export_of(run, base, asset=None, args=None):
    """Runs an export and returns the parsed export file, or raises with the run's output. The header must name
    the run and this repo's version: an older DotAsset installed in the project would test the wrong code."""
    argv = [run] + ([asset] if asset else []) + (["--args", args] if args else [])
    r = subprocess.run(base + ["--json"] + argv, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        raise RuntimeError("%s exit %s\n%s" % (run, r.returncode, r.stdout + r.stderr))
    outputs = json.loads(r.stdout).get("Outputs") or []
    if not outputs:
        raise RuntimeError(run + " wrote no output")
    with open(outputs[-1], encoding="utf-8") as f:
        export = json.load(f)
    if export.get("ExportType") != run or export.get("ExporterVersion") != VERSION:
        raise RuntimeError("%s wrote ExportType %s, ExporterVersion %s, expected %s %s" % (
            run, export.get("ExportType"), export.get("ExporterVersion"), run, VERSION))
    return export


def node(export, path):
    return next((n for n in export.get("Hierarchy", []) if n.get("Path") == path), None)


def component(export, path, kind):
    n = node(export, path) or {}
    return next((c for c in n.get("Components", []) if c.get("Type") == kind), None)


def override(export, path, prop):
    """The value of a prefab instance override, or None."""
    inst = (node(export, path) or {}).get("PrefabInstance", {})
    return next((o.get("Value") for o in inst.get("Overrides", []) if o.get("Property") == prop), None)


def call(base, argv):
    """Runs the wrapper with --json and returns the process and the parsed result ({} when there is none)."""
    r = subprocess.run(base + ["--json"] + argv, capture_output=True, text=True, encoding="utf-8", errors="replace")
    try:
        res = json.loads(r.stdout)
    except ValueError:
        res = {}
    args = argv[argv.index("--args") + 1] if "--args" in argv[:-1] else ""
    if r.returncode == 0 and re.search(r"(^|\s)-apply(\s|$)", args):
        JOURNALED[argv[0]] = JOURNALED.get(argv[0], False) or bool(journal_of(res))
    return r, res


def drop_kept_log(r):
    """The wrapper keeps the Unity log of a run that did not succeed. When the failure was the expected one, the
    log is noise that piles up in Library/DotAsset/Queue/batch, so it goes."""
    for line in (r.stdout + r.stderr).splitlines():
        if "Unity log: " in line:
            path = line.split("Unity log: ", 1)[1].strip()
            if path.endswith(".unity.log") and os.path.isfile(path):
                try:
                    os.remove(path)
                except OSError:
                    # Still held by Unity's licensing client: the wrapper's next headless run sweeps what is listed.
                    try:
                        with open(os.path.join(os.path.dirname(path), "logs-to-delete.txt"), "a", encoding="utf-8") as f:
                            f.write(os.path.basename(path) + "\n")
                    except OSError:
                        pass


def expect(base, label, argv, code):
    """Runs a step that must exit with code. Returns a problem or None."""
    r, _ = call(base, argv)
    if r.returncode != code:
        return "%s exit %s, expected %s\n%s" % (label, r.returncode, code, (r.stdout + r.stderr)[-2000:])
    if code != 0:
        drop_kept_log(r)
    return None


def on_disk(base, asset):
    return os.path.exists(os.path.join(project_of(base), *asset.split("/")))


def crate():
    return export_of("PrefabExport", BASE, ROOT + "/Crate.prefab")


def crate_materials():
    return ((component(crate(), "Crate/Mesh", "MeshRenderer") or {}).get("Properties") or {}).get("m_Materials")


def check_catalog(base, tmp):
    # The project must run this repo's DotAsset (export_of checks the version), with every run registered.
    commands = export_of("CommandCatalogExport", base).get("Commands", [])
    registered = {c.get("RunName"): c.get("Group") for c in commands}
    missing = [r for r in RUNS if r not in registered]
    if missing:
        return "runs not registered: %s" % ", ".join(missing)
    wrong = ["%s is in %s" % (r, registered[r]) for r in RUNS if not group_folder_has(registered[r], r)]
    if wrong:
        return "runs in the wrong group: %s" % ", ".join(wrong)
    return None


def group_folder_has(group, run):
    return os.path.isfile(os.path.join(PACKAGE, "Editor", group or "?", run + "Command.cs"))


def check_type_catalog(base, tmp):
    exp = export_of("TypeCatalogExport", base, args="-filter=Rigidbody")
    rigidbody = next((t for t in exp.get("Types", []) if t.get("FullName") == "UnityEngine.Rigidbody"), None)
    mass = next((p for p in (rigidbody or {}).get("Properties", []) if p.get("Path") == "m_Mass"), None)
    if mass is None or mass.get("Default") != 1:
        return "TypeCatalogExport does not list Rigidbody.m_Mass with default 1"
    return None


def check_resave(base, tmp):
    # A resave rewrites the files but must not change what they hold. The dry run must not write at all.
    before = fingerprint(base)
    exports = lambda: (crate().get("Hierarchy"), export_of("SceneExport", base, ROOT + "/Smoke.unity").get("Hierarchy"))
    content = exports()
    r, res = call(base, ["ResaveAsset", ROOT])
    if r.returncode != 0:
        return run_failed("ResaveAsset dry run", r)
    planned = [p.get("Path") for p in res.get("Plan") or [] if p.get("Action") == "resave"]
    if ROOT + "/Crate.prefab" not in planned:
        return "the ResaveAsset dry run's plan does not list Crate.prefab: %s" % res.get("Plan")
    after = fingerprint(base)
    changed = sorted(k for k in set(before) | set(after) if before.get(k) != after.get(k))
    if changed:
        return "the ResaveAsset dry run changed %s" % ", ".join(changed)
    problem = expect(base, "ResaveAsset -apply", ["ResaveAsset", ROOT, "--args", "-apply"], 0)
    if problem:
        return problem
    if exports() != content:
        return "ResaveAsset changed what Crate.prefab or Smoke.unity hold"
    return None


GHOST_GUID = "d07a55e7d07a55e7d07a55e7d07a55e7"


def plant_ghost(path, name):
    """Writes a component whose script GUID no script has onto the GameObject called name in a prefab or scene file.
    Returns a problem or None. Unity only reads the edited file when it starts or refreshes, call fresh_host after."""
    with open(path, encoding="utf-8", newline="") as f:
        text = f.read()
    nl = "\r\n" if "\r\n" in text else "\n"
    docs = re.split(r"(?m)^(?=--- !u!)", text)
    anchor = "m_Component:" + nl
    for i, doc in enumerate(docs):
        if doc.startswith("--- !u!1 &") and re.search(r"(?m)^  m_Name: %s\s*$" % re.escape(name), doc) and anchor in doc:
            go_id = re.match(r"--- !u!1 &(-?\d+)", doc).group(1)
            docs[i] = doc.replace(anchor, anchor + "  - component: {fileID: 7373737373}" + nl, 1)
            break
    else:
        return "%s has no GameObject %s with an m_Component list to add the component to" % (os.path.basename(path), name)
    text = "".join(docs) + nl.join([
        "--- !u!114 &7373737373", "MonoBehaviour:", "  m_ObjectHideFlags: 0", "  m_CorrespondingSourceObject: {fileID: 0}",
        "  m_PrefabInstance: {fileID: 0}", "  m_PrefabAsset: {fileID: 0}", "  m_GameObject: {fileID: %s}" % go_id,
        "  m_Enabled: 1", "  m_EditorHideFlags: 0", "  m_Script: {fileID: 11500000, guid: %s, type: 3}" % GHOST_GUID,
        "  m_Name: ", "  m_EditorClassIdentifier: ", ""])
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)
    return None


def check_missing_script(base, tmp):
    # Seed an R2: a component whose script GUID no script has, written into a prefab's YAML.
    ghost = ROOT + "/Ghost.prefab"
    seed = spec("seed_r2", {"Assets": [{"Kind": "Prefab", "Path": ghost, "Root": "Ghost", "Components": ["BoxCollider"]}]}, tmp)
    problem = expect(base, "CreateAsset Ghost.prefab", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    path = os.path.join(project_of(base), *ghost.split("/"))
    problem = plant_ghost(path, "Ghost") or fresh_host(base)
    if problem:
        return problem
    code, report, fix = audit(base, "AuditMissingReference", ROOT)
    if code != 3 or not issues(report, "R2", ghost) or not fix:
        return "AuditMissingReference exit %s did not report R2 on Ghost.prefab with a fix spec: %s" % (code, report.get("Counts"))
    if report.get("FixRun") != "RemoveMissingScripts":
        return "the R2 fix spec is for %s, expected RemoveMissingScripts" % report.get("FixRun")
    problem = expect(base, "RemoveMissingScripts dry run", ["RemoveMissingScripts", "--args", '-spec="%s"' % fix], 0)
    if problem:
        return problem
    if GHOST_GUID not in open(path, encoding="utf-8").read():
        return "the RemoveMissingScripts dry run removed the component"
    problem = expect(base, "RemoveMissingScripts -apply", ["RemoveMissingScripts", "--args", '-spec="%s" -apply' % fix], 0)
    if problem:
        return problem
    if GHOST_GUID in open(path, encoding="utf-8").read():
        return "RemoveMissingScripts left the Missing Script in Ghost.prefab"
    if component(export_of("PrefabExport", base, ghost), "Ghost", "BoxCollider") is None:
        return "RemoveMissingScripts took the BoxCollider along"
    code, report, _ = audit(base, "AuditMissingReference", ROOT)
    if code != 0:
        return "AuditMissingReference still reports %s after the fix" % report.get("Counts")
    return None


def check_create(base, tmp):
    # Read every created asset back, the exit code alone says nothing about what was written.
    exp = crate()
    if ((component(exp, "Crate", "Rigidbody") or {}).get("Properties") or {}).get("m_Mass") != 5:
        return "Crate's Rigidbody mass is not 5"
    if component(exp, "Crate", "BoxCollider") is None:
        return "Crate has no BoxCollider"
    if crate_materials() != [ROOT + "/Red.mat"]:
        return "Crate/Mesh materials are %s, expected Red.mat" % crate_materials()
    heavy = export_of("PrefabExport", base, ROOT + "/HeavyCrate.prefab")
    if heavy.get("VariantOf") != ROOT + "/Crate.prefab":
        return "HeavyCrate is not a variant of Crate"
    if override(heavy, "HeavyCrate", "m_Mass") != "50":
        return "HeavyCrate does not override the mass to 50"
    door = export_of("AnimatorControllerExport", base, ROOT + "/Door.controller")
    if [p["Name"] for p in door.get("Parameters", [])] != ["Open"]:
        return "Door's parameters are not [Open]"
    sm = door["Layers"][0]["StateMachine"]
    if sm.get("DefaultState") != "Closed" or [s["Path"] for s in sm.get("States", [])] != ["Closed", "Opened"]:
        return "Door's states are not Closed (default) and Opened"
    scene = export_of("SceneExport", base, ROOT + "/Smoke.unity")
    if (node(scene, "Crate") or {}).get("PrefabInstance", {}).get("Source") != ROOT + "/Crate.prefab":
        return "the scene has no Crate prefab instance"
    return None


def check_create_again(base, tmp):
    # A second CreateAsset with the same spec skips what exists, it must not rebuild Crate.
    before = crate()
    problem = expect(base, "CreateAsset again", ["CreateAsset", "--args", '-spec="%s"' % SPECS["create"]], 0)
    if problem:
        return problem
    if before.get("Hierarchy") != crate().get("Hierarchy"):
        return "the second CreateAsset changed Crate"
    return None


def fingerprint(base):
    """Bytes of every file under ROOT, .meta files included."""
    top = os.path.join(project_of(base), *ROOT.split("/"))
    files = {}
    for folder, _, names in os.walk(top):
        for n in names:
            path = os.path.join(folder, n)
            with open(path, "rb") as f:
                files[os.path.relpath(path, top)] = f.read()
    return files


def check_exports_read_only(base, tmp):
    # Every export over the edited assets, then not one byte under ROOT may differ. Red.mat gets a custom render
    # queue first: Unity resets it when the material is validated, and an export that let that happen would save it.
    queue = spec("queue", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "Properties": {"m_CustomRenderQueue": 2460}}]}, tmp)
    problem = expect(base, "EditAsset render queue", ["EditAsset", "--args", '-spec="%s" -apply' % queue], 0)
    if problem:
        return problem
    before = fingerprint(base)
    for argv in (["PrefabExport", ROOT], ["SceneExport", ROOT], ["MaterialExport", ROOT],
                 ["AnimatorControllerExport", ROOT], ["AssetExport", ROOT + "/Red.mat"],
                 ["AssetReferenceExport", ROOT + "/Red.mat", "--args", "-scandir=" + ROOT]):
        problem = expect(base, argv[0], argv, 0)
        if problem:
            return problem
        after = fingerprint(base)
        changed = sorted(k for k in set(before) | set(after) if before.get(k) != after.get(k))
        if changed:
            return "%s changed %s" % (argv[0], ", ".join(changed))
    return None


def check_reference_export(base, tmp):
    exp = export_of("AssetReferenceExport", base, ROOT + "/Red.mat")
    if (ROOT + "/Crate.prefab") not in json.dumps(exp):
        return "AssetReferenceExport does not list Crate.prefab as a user of Red.mat"
    return None


def check_dry_run_left_prefab(base, tmp):
    # The dry run of edit_prefab adds Crate/Lid and removes the BoxCollider, none of which may reach disk.
    exp = export_of("PrefabExport", base, ROOT + "/Crate.prefab")
    if node(exp, "Crate/Lid") is not None:
        return "the dry run saved Crate/Lid"
    types = [c.get("Type") for c in node(exp, "Crate").get("Components", [])]
    if "BoxCollider" not in types:
        return "the dry run removed the BoxCollider"
    return None


def check_edit_prefab(base, tmp):
    problem = expect(base, "EditPrefab -apply", ["EditPrefab", "--args", '-spec="%s" -apply' % SPECS["edit_prefab"]], 0)
    if problem:
        return problem
    exp = crate()
    lid = component(exp, "Crate/Lid", "Transform")
    if lid is None or lid.get("Properties", {}).get("m_LocalPosition") != [0, 1, 0]:
        return "Crate/Lid is missing or not at (0, 1, 0)"
    if component(exp, "Crate", "BoxCollider") is not None:
        return "the BoxCollider is still on Crate"
    return None


def check_cold_migrate(base, tmp):
    # The one Migrate run that writes in a Unity started for it alone. No later step uses HeavyCrate.prefab.
    old, new = ROOT + "/HeavyCrate.prefab", ROOT + "/Cold/HeavyCrate.prefab"

    def meta(asset):
        with open(os.path.join(project_of(base), *(asset + ".meta").split("/")), "rb") as f:
            return re.search(rb"guid: \w+", f.read()).group(0)

    guid = meta(old)
    r, res = call(base, ["MoveAsset", "--args", "-from=%s -to=%s -apply" % (old, new)])
    if r.returncode != 0 or not journal_of(res):
        return run_failed("MoveAsset -apply, journal %s," % journal_of(res), r)
    if on_disk(base, old) or not on_disk(base, new) or meta(new) != guid:
        return "HeavyCrate.prefab was not moved with its GUID"
    return None


def check_array_ops(base, tmp):
    # ArrayOps Append, Insert and Remove on Crate/Mesh's m_Materials, the dry run first.
    def ops(*entries):
        return spec("array_ops", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": [
            {"Op": "Set", "Path": "Crate/Mesh", "Component": "MeshRenderer", "ArrayOps": list(entries)}]}]}, tmp)
    red = ROOT + "/Red.mat"
    path = ops({"Property": "m_Materials", "Append": red})
    problem = expect(base, "ArrayOps dry run", ["EditPrefab", "--args", '-spec="%s"' % path], 0)
    if problem:
        return problem
    if crate_materials() != [red]:
        return "the ArrayOps dry run saved %s" % crate_materials()
    problem = expect(base, "ArrayOps Append", ["EditPrefab", "--args", '-spec="%s" -apply' % path], 0)
    if problem:
        return problem
    if crate_materials() != [red, red]:
        return "after Append the materials are %s, expected two Red.mat" % crate_materials()
    path = ops({"Property": "m_Materials", "Insert": 0, "Value": None}, {"Property": "m_Materials", "Remove": 2})
    problem = expect(base, "ArrayOps Insert and Remove", ["EditPrefab", "--args", '-spec="%s" -apply' % path], 0)
    if problem:
        return problem
    if crate_materials() != [None, red]:
        return "after Insert 0 and Remove 2 the materials are %s, expected [null, Red.mat]" % crate_materials()
    path = ops({"Property": "m_Materials", "Remove": 0})
    problem = expect(base, "ArrayOps Remove", ["EditPrefab", "--args", '-spec="%s" -apply' % path], 0)
    if problem:
        return problem
    if crate_materials() != [red]:
        return "after Remove 0 the materials are %s, expected [Red.mat]" % crate_materials()
    return None


def check_edit_scene(base, tmp):
    argv = ["EditScene", "--args", '-spec="%s"' % SPECS["edit_scene"]]
    problem = expect(base, "EditScene dry run", argv, 0)
    if problem:
        return problem
    if node(export_of("SceneExport", base, ROOT + "/Smoke.unity"), "Light") is not None:
        return "the EditScene dry run saved the Light"
    argv[-1] += " -apply"
    problem = expect(base, "EditScene -apply", argv, 0)
    if problem:
        return problem
    scene = export_of("SceneExport", base, ROOT + "/Smoke.unity")
    light = component(scene, "Light", "Light")
    if light is None or light.get("Properties", {}).get("m_Intensity") != 2:
        return "the scene has no Light with intensity 2"
    if override(scene, "Crate", "m_Mass") != "9":
        return "the scene's Crate does not override the mass to 9"
    return None


def open_scenes(base, scenes, force=False):
    """--open-scene in the editor. Returns (problem, the scenes that were open before)."""
    r = subprocess.run(base + ["--open-scene", ",".join(scenes)] + (["--force"] if force else []), capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        return "--open-scene %s exit %s\n%s" % (",".join(scenes), r.returncode, (r.stdout + r.stderr).strip()), []
    last = [l for l in r.stdout.splitlines() if "previously open:" in l]
    previous = last[-1].split("previously open:", 1)[1].strip() if last else ""
    return None, [s for s in previous.split(",") if s]


def check_open_scene_edit(base, tmp):
    # A scene open in the editor is edited on one undo group: a dry run reverts the group, -apply saves the scene.
    # Either way the scene must not be left dirty, which the plain (unforced) restore of your scenes would refuse.
    if not editor_open(base):
        return "skip: needs the editor open, the scene is opened in it"
    scene = ROOT + "/Smoke.unity"
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    try:
        problem = edit_open_scene(base, tmp, scene)
    except Exception as e:
        problem = "%s: %s" % (type(e).__name__, e)
    # Put back what you had open. Refused only if the run left the scene dirty, which is a failure in itself.
    if previous:
        restore, _ = open_scenes(base, previous)
        if restore:
            open_scenes(base, previous, force=True)
            problem = (problem + "\n" if problem else "") + "the edit left the open scene dirty, restoring your scenes needed --force:\n" + restore
    elif not problem:
        problem = "the editor had no saved scene open, %s stays open until cleanup deletes it" % scene
    return problem


def check_open_scene_missing_script(base, tmp):
    # RemoveMissingScripts on a scene open in the editor. The dry run leaves the file as it was, -apply saves it
    # without the Missing Script and keeps the BoxCollider, and neither leaves the scene dirty, which the plain
    # (unforced) restore of your scenes would refuse.
    if not editor_open(base):
        return "skip: needs the editor open, the scene is opened in it"
    scene = ROOT + "/Haunted.unity"
    seed = spec("haunted", {"Assets": [{"Kind": "Scene", "Path": scene}]}, tmp)
    box = spec("haunted_box", {"Targets": [{"AssetPath": scene, "Ops": [
        {"Op": "AddGameObject", "Name": "Haunted", "Components": ["BoxCollider"]}]}]}, tmp)
    problem = (expect(base, "CreateAsset Haunted.unity", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
               or expect(base, "EditScene adds Haunted", ["EditScene", "--args", '-spec="%s" -apply' % box], 0))
    if problem:
        return problem
    path = os.path.join(project_of(base), *scene.split("/"))
    problem = plant_ghost(path, "Haunted") or fresh_host(base)
    if problem:
        return problem
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    try:
        problem = expect(base, "RemoveMissingScripts dry run on the open scene", ["RemoveMissingScripts", scene], 0)
        if not problem and GHOST_GUID not in open(path, encoding="utf-8").read():
            problem = "the RemoveMissingScripts dry run on the open scene wrote the file"
        problem = problem or expect(base, "RemoveMissingScripts -apply on the open scene", ["RemoveMissingScripts", scene, "--args", "-apply"], 0)
        if not problem and GHOST_GUID in open(path, encoding="utf-8").read():
            problem = "RemoveMissingScripts left the Missing Script in the open scene's file"
        if not problem and component(export_of("SceneExport", base, scene), "Haunted", "BoxCollider") is None:
            problem = "RemoveMissingScripts took the BoxCollider along in the open scene"
    except Exception as e:
        problem = "%s: %s" % (type(e).__name__, e)
    if previous:
        restore, _ = open_scenes(base, previous)
        if restore:
            open_scenes(base, previous, force=True)
            problem = (problem + "\n" if problem else "") + "the run left the open scene dirty, restoring your scenes needed --force:\n" + restore
    elif not problem:
        problem = "the editor had no saved scene open, %s stays open until cleanup deletes it" % scene
    return problem


def edit_open_scene(base, tmp, scene):
    lamp = spec("open_scene", {"Targets": [{"AssetPath": scene, "Ops": [
        {"Op": "AddGameObject", "Name": "Lamp", "Components": [{"Type": "Light", "Properties": {"m_Intensity": 3}}]}]}]}, tmp)
    path = os.path.join(project_of(base), *scene.split("/"))
    with open(path, "rb") as f:
        before = f.read()
    problem = expect(base, "EditScene dry run on the open scene", ["EditScene", "--args", '-spec="%s"' % lamp], 0)
    if problem:
        return problem
    with open(path, "rb") as f:
        if f.read() != before:
            return "the dry run on the open scene wrote the file"
    problem = expect(base, "EditScene -apply on the open scene", ["EditScene", "--args", '-spec="%s" -apply' % lamp], 0)
    if problem:
        return problem
    light = component(export_of("SceneExport", base, scene), "Lamp", "Light")
    if light is None or light.get("Properties", {}).get("m_Intensity") != 3:
        return "the open scene has no saved Lamp with intensity 3"
    return None


def check_open_scene_duplicate(base, tmp):
    # Duplicate on a scene open in the editor, where 2022.3 works through the Selection. The dry run must leave the
    # scene clean, or the -apply that follows would be refused. The single undo step is an EditMode test.
    if not editor_open(base):
        return "skip: needs the editor open, the scene is opened in it"
    scene = ROOT + "/Smoke.unity"
    copy = spec("open_duplicate", {"Targets": [{"AssetPath": scene, "Ops": [
        {"Op": "Duplicate", "Path": "Crate", "Name": "CrateCopy", "Position": [3, 0, 0]}]}]}, tmp)
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    try:
        problem = (expect(base, "Duplicate dry run on the open scene", ["EditScene", "--args", '-spec="%s"' % copy], 0)
                   or expect(base, "Duplicate -apply on the open scene", ["EditScene", "--args", '-spec="%s" -apply' % copy], 0))
        if not problem and not node(export_of("SceneExport", base, scene), "CrateCopy"):
            problem = "the open scene has no saved CrateCopy"
    except Exception as e:
        problem = "%s: %s" % (type(e).__name__, e)
    if previous:
        restore, _ = open_scenes(base, previous)
        if restore:
            open_scenes(base, previous, force=True)
            problem = (problem + "\n" if problem else "") + "the run left the open scene dirty, restoring your scenes needed --force:\n" + restore
    elif not problem:
        problem = "the editor had no saved scene open, %s stays open until cleanup deletes it" % scene
    return problem


def check_settle(base, tmp):
    # After a run saves an open scene the queue waits for Unity to settle before it reports. Someone editing the
    # scene in that window keeps their edit unsaved, and a script reload in it still reports the run's result.
    if not editor_open(base):
        return "skip: needs the editor open, the queue settles there"
    scene = ROOT + "/Smoke.unity"
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    try:
        problem = settle_edit_and_reload(base, tmp, scene)
    except Exception as e:
        problem = "%s: %s" % (type(e).__name__, e)
    # The edit made while settling is meant to stay unsaved, so it is discarded here.
    restore, _ = open_scenes(base, previous or [scene], force=True)
    return problem or restore


def settle_edit_and_reload(base, tmp, scene):
    path = os.path.join(project_of(base), *scene.split("/"))
    for mode, lamp, said in (("edit", "Lamp2", "edited in the editor right after the run saved it"),
                             ("reload", "Lamp3", "reloaded before the run settled")):
        r, _ = call(base, ["SmokeAfterSave", scene, "--args", "-" + mode])
        if r.returncode == 2 and "unknown run 'SmokeAfterSave'" in r.stdout + r.stderr:
            drop_kept_log(r)
            return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
        if r.returncode != 0:
            return run_failed("SmokeAfterSave -" + mode, r)
        add = spec("settle_" + mode, {"Targets": [{"AssetPath": scene, "Ops": [
            {"Op": "AddGameObject", "Name": lamp, "Components": [{"Type": "Light"}]}]}]}, tmp)
        r, _ = call(base, ["EditScene", "--args", '-spec="%s" -apply' % add])
        if r.returncode != 0:
            return run_failed("EditScene -apply, then -%s while it settles" % mode, r)
        if said not in r.stdout + r.stderr:
            return "EditScene, then -%s while it settles, does not say \"%s\"\n%s" % (mode, said, (r.stdout + r.stderr)[-2000:])
        with open(path, "rb") as f:
            saved = f.read()
        if ("m_Name: " + lamp).encode() not in saved:
            return "the run's %s is not in the saved scene after -%s" % (lamp, mode)
        if b"SmokeEdited" in saved:
            return "the rename made while the run settled was saved, it should stay unsaved"
        if mode == "edit":
            # Discard the rename, the next run would refuse the scene for it.
            problem, _ = open_scenes(base, [scene], force=True)
            if problem:
                return problem
    return None


def dig(props, dotted):
    """A property from an export, whether it is written as one dotted key or as nested objects."""
    if dotted in props:
        return props[dotted]
    for part in dotted.split("."):
        if not isinstance(props, dict) or part not in props:
            return None
        props = props[part]
    return props


def check_particles(base, tmp):
    # A Particle System keeps its settings in modules, nested structs several levels deep: one is set by its dotted
    # path through EditPrefab and read back through PrefabExport.
    sparks = ROOT + "/Sparks.prefab"
    make = spec("particles_create", {"Assets": [{"Kind": "Prefab", "Path": sparks, "Root": "Sparks", "Components": ["ParticleSystem"]}]}, tmp)
    problem = expect(base, "CreateAsset with a ParticleSystem", ["CreateAsset", "--args", '-spec="%s"' % make], 0)
    if problem:
        return problem
    edit = spec("particles_edit", {"Targets": [{"AssetPath": sparks, "Ops": [
        {"Op": "Set", "Path": "Sparks", "Component": "ParticleSystem",
         "Properties": {"InitialModule.startLifetime.scalar": 2.5, "EmissionModule.rateOverTime.scalar": 33}}]}]}, tmp)
    problem = expect(base, "EditPrefab on a ParticleSystem", ["EditPrefab", "--args", '-spec="%s" -apply' % edit], 0)
    if problem:
        return problem
    ps = component(export_of("PrefabExport", base, sparks, "-full"), "Sparks", "ParticleSystem")
    props = (ps or {}).get("Properties") or {}
    got = (dig(props, "InitialModule.startLifetime.scalar"), dig(props, "EmissionModule.rateOverTime.scalar"))
    if got != (2.5, 33):
        return "after EditPrefab the ParticleSystem's start lifetime and rate are %s and %s, expected 2.5 and 33" % got
    return None


def check_edit_material(base, tmp):
    argv = ["EditMaterial", "--args", '-spec="%s"' % SPECS["edit_mat"]]
    r, res = call(base, argv)
    if r.returncode != 0:
        return run_failed("EditMaterial dry run", r)
    # The dry run's plan names each file it would write.
    if not any(p.get("Action") == "write" and p.get("Path") == ROOT + "/Red.mat" for p in res.get("Plan") or []):
        return "the EditMaterial dry run's plan does not list Red.mat: %s" % res.get("Plan")
    if export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue") == 2450:
        return "the EditMaterial dry run saved the render queue"
    argv[-1] += " -apply"
    problem = expect(base, "EditMaterial -apply", argv, 0)
    if problem:
        return problem
    mat = export_of("MaterialExport", base, ROOT + "/Red.mat")
    if mat.get("RenderQueue") != 2450 or mat.get("EnableInstancing") is not True:
        return "after EditMaterial -apply RenderQueue is %s and EnableInstancing %s" % (mat.get("RenderQueue"), mat.get("EnableInstancing"))
    return None


def unity_cli(base, *argv, tail=("--result-only",)):
    """Runs `unity command` against the project's open editor or warm host. The process and the parsed result
    (None when the output is not JSON)."""
    r = subprocess.run([shutil.which("unity"), "command", "--project-path", project_of(base)] + list(argv) + list(tail),
                       capture_output=True, text=True)
    try:
        return r, json.loads(r.stdout)
    except ValueError:
        return r, None


def check_unity_cli(base, tmp):
    # The adapter compiles only with com.unity.pipeline, which the 6.3 and 6.7 projects have: the others keep testing
    # the plain path. A dry run leaves the files as they were, confirm writes, a refused run fails the CLI with the
    # run's lines, and a batch refuses the run (async), so no transactional batch claims to revert its writes.
    with open(os.path.join(project_of(base), "Packages", "manifest.json"), encoding="utf-8") as f:
        if "com.unity.pipeline" not in json.load(f).get("dependencies", {}):
            return "skip: no com.unity.pipeline in this project"
    if not shutil.which("unity"):
        return "com.unity.pipeline is installed but the unity CLI is not on PATH"
    r, catalog = unity_cli(base, "dotasset", "list")
    if r.returncode != 0 or not isinstance(catalog, list):
        return run_failed("unity command dotasset list", r)
    missing = sorted(set(RUNS) - set(c.get("RunName") for c in catalog))
    if missing:
        return "dotasset list misses " + ", ".join(missing)
    path = spec("cli_mat", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "RenderQueue": 2455}]}, tmp)
    run = ["dotasset", "run", "--name", "EditMaterial", "--args", '-spec="%s"' % path]
    before = fingerprint(base)
    r, res = unity_cli(base, *run)
    if r.returncode != 0 or not res or res.get("DryRun") is not True:
        return run_failed("unity command dotasset run EditMaterial, a dry run", r)
    if fingerprint(base) != before:
        return "the dry run through the CLI changed files under " + ROOT
    r, res = unity_cli(base, *(run + ["--confirm", "true"]))
    if r.returncode != 0 or not res or res.get("DryRun") is not False:
        return run_failed("unity command dotasset run EditMaterial --confirm true", r)
    queue = export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue")
    if queue != 2455:
        return "after the CLI run with confirm the render queue is %s, expected 2455" % queue
    before = fingerprint(base)
    r, res = unity_cli(base, "dotasset", "run", "--name", "EditPrefab", "--args", '-spec="%s"' % SPECS["bad_prefab"], "--confirm", "true")
    message = " ".join(e.get("message", "") for e in (res or {}).get("errors") or [])
    if r.returncode != 6 or "exit 1, EditPrefab" not in message:
        return "a failed EditPrefab through the CLI: exit %s, expected 6 with \"exit 1, EditPrefab\" in the message\n%s" % (
            r.returncode, (r.stdout + r.stderr)[-2000:])
    ops = [{"command": "dotasset run", "params": {"name": "EditMaterial", "args": '-spec="%s"' % path, "confirm": True}}]
    # Pipeline 0.9 exits 0 with the results in an envelope, 1.2 exits 6 and prints them bare. With --result-only 1.2
    # drops them and only says "Unknown error".
    r, _ = unity_cli(base, "job", "batch", "--operations", json.dumps(ops), tail=("--format", "json"))
    if not re.search(r'"applied":\s*0\b', r.stdout) or "not_batchable" not in r.stdout:
        return "job batch did not refuse dotasset run\n" + (r.stdout + r.stderr)[-2000:]
    if fingerprint(base) != before:
        return "the failed run or the refused batch changed files under " + ROOT
    # An audit that finds issues worked: the CLI exits 0 and the JSON says 3. Red.mat gets a stray keyword for it.
    keyword = "_DOTASSET_CLI"
    for key, value in (("EnableKeywords", 3), ("DisableKeywords", None)):
        seed = spec("cli_" + key, {"Targets": [{"AssetPath": ROOT + "/Red.mat", key: [keyword]}]}, tmp)
        problem = expect(base, "EditMaterial " + key, ["EditMaterial", "--args", '-spec="%s" -apply' % seed], 0)
        if problem:
            return problem
        if value is None:
            break
        r, res = unity_cli(base, "dotasset", "run", "--name", "AuditMaterial", "--assets", ROOT + "/Red.mat")
        if r.returncode != 0 or not res or res.get("ExitCode") != 3:
            return "an AuditMaterial with issues through the CLI: exit %s, expected 0 with \"ExitCode\": 3\n%s" % (
                r.returncode, (r.stdout + r.stderr)[-2000:])
        reports = [os.path.join(project_of(base), o) for o in res.get("Outputs") or [] if not o.endswith(".fix.json")]
        if not reports or not os.path.isfile(reports[-1]):
            return "the CLI audit names no report file that exists: %s" % res.get("Outputs")
    return None


def door():
    exp = export_of("AnimatorControllerExport", BASE, ROOT + "/Door.controller")
    sm = exp["Layers"][0]["StateMachine"]
    states = {s["Path"]: s for s in sm.get("States", [])}
    return [p["Name"] for p in exp.get("Parameters", [])], states


def check_edit_controller(base, tmp):
    # The dry run adds a state too. In the editor every run shares one process, so a dry run whose undo revert
    # missed something would show up in the -apply that follows.
    dry = spec("edit_anim_dry", {"Targets": [{"AssetPath": ROOT + "/Door.controller", "Ops":
        json.load(open(SPECS["edit_anim"]))["Targets"][0]["Ops"] + [{"Op": "AddState", "Path": "Ghost"}]}]}, tmp)
    problem = expect(base, "EditAnimatorController dry run", ["EditAnimatorController", "--args", '-spec="%s"' % dry], 0)
    if problem:
        return problem
    params, states = door()
    if params != ["Open"] or "Ghost" in states or states["Opened"].get("Transitions"):
        return "the EditAnimatorController dry run saved changes"
    problem = expect(base, "EditAnimatorController -apply",
                     ["EditAnimatorController", "--args", '-spec="%s" -apply' % SPECS["edit_anim"]], 0)
    if problem:
        return problem
    params, states = door()
    if params != ["IsOpen"]:
        return "the parameters are %s, expected [IsOpen]" % params
    if "Ghost" in states:
        return "the dry run's Ghost state leaked into the -apply"
    back = [t for t in states["Opened"].get("Transitions", []) if t.get("To") == "Closed"]
    if not back or [c["Mode"] for c in back[0].get("Conditions", [])] != ["IfNot"]:
        return "Opened has no IfNot transition to Closed"
    used = [c["Parameter"] for s in states.values() for t in s.get("Transitions", []) for c in t.get("Conditions", [])]
    if set(used) != {"IsOpen"}:
        return "RenameParameter left conditions on %s" % sorted(set(used))
    return None


ODD = ROOT + "/Sub Folder ü"


def check_odd_paths(base, tmp):
    # A space and a non-ASCII letter in a folder and an asset name: wrapper quoting, the base64 hand-off to Unity,
    # and paths in specs, results and exports all have to carry them.
    mat = ODD + "/Grün Mat.mat"
    create = spec("odd_create", {"Assets": [{"Kind": "Folder", "Path": ODD}, {"Kind": "Material", "Path": mat, "Properties": {}}]}, tmp)
    problem = expect(base, "CreateAsset with an odd path", ["CreateAsset", "--args", '-spec="%s"' % create], 0)
    if problem:
        return problem
    if not on_disk(base, mat):
        return "%s was not created" % mat
    edit = spec("odd_edit", {"Targets": [{"AssetPath": mat, "EnableInstancing": True}]}, tmp)
    problem = expect(base, "EditMaterial with an odd path", ["EditMaterial", "--args", '-spec="%s" -apply' % edit], 0)
    if problem:
        return problem
    exp = export_of("MaterialExport", base, mat)
    if exp.get("AssetPath") != mat or exp.get("EnableInstancing") is not True:
        return "MaterialExport of %s reads AssetPath %r, EnableInstancing %r" % (mat, exp.get("AssetPath"), exp.get("EnableInstancing"))
    moved = ODD + "/Grün Mat 2.mat"
    problem = expect(base, "MoveAsset with an odd path", ["MoveAsset", "--args", '-from="%s" -to="%s" -apply' % (mat, moved)], 0)
    if problem:
        return problem
    if on_disk(base, mat) or not on_disk(base, moved):
        return "MoveAsset did not move %s" % mat
    return None


READ_ONLY = "Packages/com.unity.nuget.newtonsoft-json/package.json"  # a registry package DotAsset depends on


def check_read_only_package(base, tmp):
    # A registry package is immutable: a write must be refused before anything is touched.
    target = spec("read_only", {"Targets": [{"AssetPath": READ_ONLY, "Properties": {"m_Name": "changed"}}]}, tmp)
    r, _ = call(base, ["EditAsset", "--args", '-spec="%s" -apply' % target])
    if r.returncode != 1 or "read-only" not in (r.stdout + r.stderr):
        return "EditAsset on %s exit %s, expected a read-only refusal\n%s" % (READ_ONLY, r.returncode, (r.stdout + r.stderr)[-1500:])
    drop_kept_log(r)
    return None


def check_output_options(base, tmp):
    # -outdir and -report put files where the caller says, and pruning never touches them. The -outdir folder is
    # filled past the cap with older stamped files first, so one export shows whether pruning reached in.
    outdir = os.path.join(tmp, "my exports")
    folder = os.path.join(outdir, *ROOT.split("/"))
    os.makedirs(folder)
    for i in range(KEEP_EXPORTS + 1):
        with open(os.path.join(folder, "Red.mat_20200101-0000%02d.json" % i), "w") as f:
            f.write("{}")
    export_of("MaterialExport", base, ROOT + "/Red.mat", args='-outdir="%s"' % outdir.replace("\\", "/"))
    files = [f for f in os.listdir(folder) if f.startswith("Red.mat_")]
    if len(files) != KEEP_EXPORTS + 2:
        return "-outdir holds %d Red.mat exports, expected all %d: pruning must leave the caller's folder alone" % (len(files), KEEP_EXPORTS + 2)
    report = os.path.join(tmp, "my report.json").replace("\\", "/")
    r, _ = call(base, ["AuditMaterial", ROOT, "--args", '-report="%s"' % report])
    if r.returncode not in (0, 3) or not os.path.isfile(report):
        return "AuditMaterial -report did not write %s, exit %s" % (report, r.returncode)
    return None


def check_duplicate(base, tmp):
    problem = expect(base, "DuplicateAsset", ["DuplicateAsset", "--args", "-from=%s/Red.mat -to=%s/Blue.mat -apply" % (ROOT, ROOT)], 0)
    if problem:
        return problem
    red = export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue")
    blue = export_of("MaterialExport", base, ROOT + "/Blue.mat").get("RenderQueue")
    if red != 2460 or blue != red:
        return "Blue.mat is not a copy of Red.mat: render queue %s, Red.mat %s" % (blue, red)
    return None


def install_helper(project):
    """Copies tests/smoke/helper into the project as an embedded package, outside Assets/. Its SmokeDirtyAsset run
    leaves unsaved changes in the editor. Unity compiles it at its next start, the headless run starts one.
    Returns True when the files were already in place."""
    target = os.path.join(project, "Packages", "com.alexmah.dotasset.smoke")
    current = True
    for name in sorted(os.listdir(HELPER)):
        with open(os.path.join(HELPER, name), "rb") as f:
            data = f.read()
        dest = os.path.join(target, name)
        if os.path.isfile(dest):
            with open(dest, "rb") as f:
                if f.read() == data:
                    continue
        os.makedirs(target, exist_ok=True)
        with open(dest, "wb") as f:
            f.write(data)
        current = False
    return current


def check_dry_run_writes(base, tmp):
    # The helper's SmokeDryWrite ignores the dry run and saves, creates, moves, deletes and rewrites assets. Each write
    # must be refused with an error, the run must fail, and the files must be as they were.
    red = os.path.join(project_of(base), *(ROOT + "/Red.mat").split("/"))
    with open(red, "rb") as f:
        before = f.read()
    r, _ = call(base, ["SmokeDryWrite", "--args", "-folder=" + ROOT])
    out = r.stdout + r.stderr
    if r.returncode == 2 and "unknown run 'SmokeDryWrite'" in out:
        drop_kept_log(r)
        return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
    if r.returncode != 1:
        return "SmokeDryWrite exit %s, expected 1\n%s" % (r.returncode, out[-1500:])
    missing = [a for a in ("write", "create", "move", "delete") if "the dry run tried to %s " % a not in out]
    if missing:
        return "the dry run's %s not refused\n%s" % (", ".join(missing), out[-1500:])
    with open(red, "rb") as f:
        if f.read() != before:
            return "a dry run changed Red.mat on disk"
    if not on_disk(base, ROOT + "/Red.mat") or on_disk(base, ROOT + "/DryMoved.mat"):
        return "a dry run moved or deleted Red.mat"
    if on_disk(base, ROOT + "/DryWrite.mat"):
        return "the asset a dry run created is still there"
    return None


def check_undeclared_import(base, tmp):
    # A command named like an Import run must declare that it writes without -apply. The helper's CreateSmokeUndeclared
    # does not: it is left out of the registry, listed under Rejected, and refused by name.
    catalog = export_of("CommandCatalogExport", base)
    if not any(c.get("RunName") == "CreateAsset" and c.get("WritesWithoutApply") is True for c in catalog.get("Commands", [])):
        return "the catalog does not mark CreateAsset as WritesWithoutApply"
    if any(c.get("WritesWithoutApply") and c.get("Group") != "Import" for c in catalog.get("Commands", [])):
        return "a run outside Import is marked WritesWithoutApply"
    r, _ = call(base, ["CreateSmokeUndeclared"])
    out = r.stdout + r.stderr
    if r.returncode == 2 and "unknown run 'CreateSmokeUndeclared'" in out:
        drop_kept_log(r)
        return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
    if r.returncode != 2 or "not registered" not in out or "WritesWithoutApply" not in out:
        return "CreateSmokeUndeclared exit %s, expected 2 with \"not registered\"\n%s" % (r.returncode, out[-1500:])
    drop_kept_log(r)
    if not any(x.get("RunName") == "CreateSmokeUndeclared" for x in catalog.get("Rejected", [])):
        return "the catalog does not list CreateSmokeUndeclared under Rejected"
    return None


def check_unsaved_kept(base, tmp):
    # Assets with unsaved changes in the editor, as after editing in the Inspector: every run that writes must refuse
    # them and leave the files as they were, and the changes must still be there to save afterwards.
    if not editor_open(base):
        return "skip: needs the editor open, the unsaved changes live in it"
    targets = [ROOT + "/Red.mat", ROOT + "/Door.controller", ROOT + "/Crate.prefab"]
    files = {t: os.path.join(project_of(base), *t.split("/")) for t in targets}
    before = {}
    for t, path in files.items():
        with open(path, "rb") as f:
            before[t] = f.read()
    r, _ = call(base, ["SmokeDirtyAsset", ",".join(targets)])
    if r.returncode == 2 and "unknown run 'SmokeDirtyAsset'" in r.stdout + r.stderr:
        drop_kept_log(r)
        return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
    if r.returncode != 0:
        return run_failed("SmokeDirtyAsset", r)
    mat = spec("unsaved_mat", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "RenderQueue": 2470}]}, tmp)
    asset = spec("unsaved_asset", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "Properties": {"m_CustomRenderQueue": 2480}}]}, tmp)
    anim = spec("unsaved_anim", {"Targets": [{"AssetPath": ROOT + "/Door.controller", "Ops": [
        {"Op": "AddParameter", "Name": "Spare", "Type": "Bool"}]}]}, tmp)
    prefab = spec("unsaved_prefab", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": [
        {"Op": "Set", "Path": "Crate", "Component": "Rigidbody", "Properties": {"m_Mass": 6}}]}]}, tmp)
    runs = [
        ("EditMaterial", ["EditMaterial", "--args", '-spec="%s" -apply' % mat]),
        ("EditAsset", ["EditAsset", "--args", '-spec="%s" -apply' % asset]),
        ("EditAnimatorController", ["EditAnimatorController", "--args", '-spec="%s" -apply' % anim]),
        ("EditPrefab", ["EditPrefab", "--args", '-spec="%s" -apply' % prefab]),
        ("RemapReference", ["RemapReference", "--args", "-from=%s/Red.mat -to=%s/Blue.mat -scandir=%s -apply" % (ROOT, ROOT, ROOT)]),
        ("ResaveAsset", ["ResaveAsset", ROOT + "/Red.mat", "--args", "-apply"]),
        ("DeleteAsset", ["DeleteAsset", ROOT + "/Red.mat", "--args", "-force -apply"]),
        ("MoveAsset", ["MoveAsset", "--args", "-from=%s/Red.mat -to=%s/Unsaved/Red.mat -apply" % (ROOT, ROOT)]),
    ]
    problems = []
    for label, argv in runs:
        r, _ = call(base, argv)
        out = r.stdout + r.stderr
        if r.returncode != 1 or "unsaved changes" not in out:
            problems.append("%s exit %s, expected 1 with \"unsaved changes\"\n%s" % (label, r.returncode, out[-1500:]))
        else:
            drop_kept_log(r)
    for t, path in files.items():
        if not os.path.isfile(path):
            problems.append("%s is gone" % t)
            continue
        with open(path, "rb") as f:
            if f.read() != before[t]:
                problems.append("%s changed on disk although it held unsaved changes" % t)
    if problems:
        return "\n".join(problems)
    # The changes are still in the editor: saving them now writes each file.
    r, _ = call(base, ["SmokeDirtyAsset", ",".join(targets), "--args", "-save -apply"])
    if r.returncode != 0:
        return run_failed("SmokeDirtyAsset -save", r)
    for t, path in files.items():
        with open(path, "rb") as f:
            if f.read() == before[t]:
                problems.append("%s lost its unsaved changes, saving them changed nothing" % t)
    return "\n".join(problems) or None


def check_remap(base, tmp):
    argv = ["RemapReference", "--args", "-from=%s/Red.mat -to=%s/Blue.mat -scandir=%s" % (ROOT, ROOT, ROOT)]
    problem = expect(base, "RemapReference dry run", argv, 0)
    if problem:
        return problem
    if crate_materials() != [ROOT + "/Red.mat"]:
        return "the RemapReference dry run saved %s" % crate_materials()
    argv[-1] += " -apply"
    problem = expect(base, "RemapReference -apply", argv, 0)
    if problem:
        return problem
    if crate_materials() != [ROOT + "/Blue.mat"]:
        return "after RemapReference Crate uses %s, expected Blue.mat" % crate_materials()
    return None


def check_move(base, tmp):
    problem = expect(base, "MoveAsset", ["MoveAsset", "--args", "-from=%s/Blue.mat -to=%s/Materials/Blue.mat -apply" % (ROOT, ROOT)], 0)
    if problem:
        return problem
    if on_disk(base, ROOT + "/Blue.mat") or not on_disk(base, ROOT + "/Materials/Blue.mat"):
        return "Blue.mat was not moved"
    if crate_materials() != [ROOT + "/Materials/Blue.mat"]:
        return "after the move Crate uses %s, the reference broke" % crate_materials()
    return None


def check_delete(base, tmp):
    problem = expect(base, "DeleteAsset unreferenced", ["DeleteAsset", ROOT + "/Red.mat", "--args", "-scandir=%s -permanent -apply" % ROOT], 0)
    if problem:
        return problem
    if on_disk(base, ROOT + "/Red.mat"):
        return "Red.mat is still there"
    problem = expect(base, "DeleteAsset referenced", ["DeleteAsset", ROOT + "/Materials/Blue.mat", "--args", "-scandir=%s -apply" % ROOT], 1)
    if problem:
        return problem
    if not on_disk(base, ROOT + "/Materials/Blue.mat"):
        return "the refused DeleteAsset deleted Blue.mat"
    return None


def audit(base, run, target, args=None):
    """Runs an audit and returns (exit code, report, fix spec path or None)."""
    r, res = call(base, [run] + ([target] if target else []) + (["--args", args] if args else []))
    if r.returncode not in (0, 3):
        raise RuntimeError(run_failed(run, r))
    reports = [o for o in res.get("Outputs") or [] if not o.endswith(".fix.json")]
    if not reports:
        raise RuntimeError(run + " wrote no report")
    with open(reports[-1], encoding="utf-8") as f:
        report = json.load(f)
    fix = report.get("FixSpec")
    if fix and not os.path.isabs(fix):
        fix = os.path.join(project_of(base), fix)
    return r.returncode, report, fix and fix.replace("\\", "/")


def issues(report, rule, asset):
    return [i for i in report.get("Issues", []) if i.get("Rule") == rule and i.get("Asset") == asset]


def check_audit_missing_reference(base, tmp):
    # Seed an R1: a prefab whose material is deleted behind its back. The audit must find it.
    broken = ROOT + "/Broken.prefab"
    seed = spec("seed_r1", {"Assets": [
        {"Kind": "Material", "Path": ROOT + "/Green.mat", "Properties": {}},
        {"Kind": "Prefab", "Path": broken, "Root": "Broken",
         "Components": ["MeshFilter", {"Type": "MeshRenderer", "Properties": {"m_Materials": [ROOT + "/Green.mat"]}}]}]}, tmp)
    problem = expect(base, "CreateAsset seed", ["CreateAsset", "--args", '-spec="%s"' % seed], 0) or \
        expect(base, "DeleteAsset Green.mat", ["DeleteAsset", ROOT + "/Green.mat", "--args", "-force -permanent -apply"], 0)
    if problem:
        return problem
    code, report, _ = audit(base, "AuditMissingReference", ROOT)
    if code != 3 or not issues(report, "R1", broken):
        return "AuditMissingReference exit %s did not report R1 on Broken.prefab: %s" % (code, report.get("Counts"))
    problem = expect(base, "DeleteAsset Broken.prefab", ["DeleteAsset", broken, "--args", "-force -permanent -apply"], 0)
    if problem:
        return problem
    code, report, _ = audit(base, "AuditMissingReference", ROOT)
    if code != 0:
        return "AuditMissingReference still reports %s after the seed was removed" % report.get("Counts")
    return None


def check_audit_material(base, tmp):
    # Seed an M5: a keyword the shader does not declare. Audit, then fix it with the fix spec the audit wrote.
    blue = ROOT + "/Materials/Blue.mat"
    keyword = "_DOTASSET_STRAY"
    seed = spec("seed_m5", {"Targets": [{"AssetPath": blue, "EnableKeywords": [keyword]}]}, tmp)
    problem = expect(base, "EditMaterial seed", ["EditMaterial", "--args", '-spec="%s" -apply' % seed], 0)
    if problem:
        return problem
    if keyword not in export_of("MaterialExport", base, blue).get("Keywords", []):
        return "EditMaterial did not enable %s" % keyword
    code, report, fix = audit(base, "AuditMaterial", ROOT, "-dropkeywords")
    if code != 3 or not issues(report, "M5", blue) or not fix:
        return "AuditMaterial exit %s did not report M5 on Blue.mat with a fix spec: %s" % (code, report.get("Counts"))
    problem = expect(base, "EditMaterial fix dry run", ["EditMaterial", "--args", '-spec="%s"' % fix], 0)
    if problem:
        return problem
    if keyword not in export_of("MaterialExport", base, blue).get("Keywords", []):
        return "the fix spec dry run removed the keyword"
    problem = expect(base, "EditMaterial fix -apply", ["EditMaterial", "--args", '-spec="%s" -apply' % fix], 0)
    if problem:
        return problem
    if keyword in export_of("MaterialExport", base, blue).get("Keywords", []):
        return "the fix spec left %s enabled" % keyword
    _, report, _ = audit(base, "AuditMaterial", ROOT)
    if issues(report, "M5", blue):
        return "AuditMaterial still reports M5 after the fix"
    return None


def check_read_back(base, tmp):
    # The smoke helper's SmokeClamped clamps a negative amount to 0 in OnValidate. Writing -5 must fail the target
    # with the value Unity made of it, and save nothing.
    path = ROOT + "/Clamped.asset"
    seed = spec("clamped", {"Assets": [{"Kind": "ScriptableObject", "Type": "DotAsset.Smoke.SmokeClamped", "Path": path,
                                        "Properties": {"amount": 3}}]}, tmp)
    problem = expect(base, "CreateAsset Clamped.asset", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    amount = lambda: next((o.get("Properties") or {} for o in export_of("AssetExport", base, path).get("Objects", []) if o.get("Main")), {}).get("amount")
    edit = spec("clamped_edit", {"Targets": [{"AssetPath": path, "Properties": {"amount": -5}}]}, tmp)
    r, _ = call(base, ["EditAsset", "--args", '-spec="%s" -apply' % edit])
    if r.returncode != 1 or "Unity changed" not in r.stdout + r.stderr:
        return "EditAsset with an amount of -5 exit %s, expected 1 with 'Unity changed'\n%s" % (r.returncode, (r.stdout + r.stderr)[-1500:])
    drop_kept_log(r)
    if amount() != 3:
        return "the refused edit changed the amount from 3 to %s" % amount()
    return None


def check_cleanup(base, tmp):
    problem = expect(base, "DeleteAsset " + ROOT, ["DeleteAsset", ROOT, "--args", "-force -permanent -apply"], 0)
    if problem:
        return problem
    if on_disk(base, ROOT):
        return ROOT + " is still there"
    return None


def check_round_trip(base, tmp):
    # Every exported Properties block must write back as is, and leave the export unchanged.
    before = export_of("PrefabExport", base, ROOT + "/Crate.prefab")
    ops = []
    for n in before.get("Hierarchy", []):
        if "PrefabInstance" in n:
            continue
        for c in n.get("Components", []):
            if c.get("Properties"):
                ops.append({"Op": "Set", "Path": n["Path"], "Component": c["Type"], "Properties": c["Properties"]})
    if not ops:
        return "the export has no properties to write back"
    path = spec("round_trip", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": ops}]}, tmp)
    r = subprocess.run(base + ["EditPrefab", "--args", '-spec="%s" -apply' % path], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        return "writing the export back failed, exit %s\n%s" % (r.returncode, (r.stdout + r.stderr)[-3000:])
    after = export_of("PrefabExport", base, ROOT + "/Crate.prefab")
    if before.get("Hierarchy") != after.get("Hierarchy"):
        return "the export changed after writing it back"
    return None


def check_rename_shader_property(base, tmp):
    # _Color goes to a name no shader declares, so MaterialExport lists it as stale, then back, where the color must
    # still be the one saved before. Unlit/Color, because URP Lit overwrites its hidden _Color with _BaseColor
    # whenever Unity validates the material.
    tint = ROOT + "/Tint.mat"
    color = [0.25, 0.5, 0.75, 1]
    seed = spec("tint", {"Assets": [{"Kind": "Material", "Path": tint, "Shader": "Unlit/Color", "Properties": {"_Color": color}}]}, tmp)
    problem = expect(base, "CreateAsset Tint.mat", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    argv = ["RenameShaderProperty", tint, "--args", "-from=_Color -to=_SmokeTint"]
    r, res = call(base, argv)
    if r.returncode != 0:
        return run_failed("RenameShaderProperty dry run", r)
    if not any(p.get("Target") == tint for p in res.get("Plan") or []):
        return "the RenameShaderProperty dry run's plan does not list Tint.mat: %s" % res.get("Plan")
    if "_SmokeTint" in (export_of("MaterialExport", base, tint).get("StaleProperties") or []):
        return "the RenameShaderProperty dry run renamed _Color"
    argv[-1] += " -apply"
    problem = expect(base, "RenameShaderProperty -apply", argv, 0)
    if problem:
        return problem
    if "_SmokeTint" not in (export_of("MaterialExport", base, tint).get("StaleProperties") or []):
        return "after RenameShaderProperty -apply Tint.mat does not save _SmokeTint"
    problem = expect(base, "RenameShaderProperty back", ["RenameShaderProperty", tint, "--args", "-from=_SmokeTint -to=_Color -apply"], 0)
    if problem:
        return problem
    saved = export_of("MaterialExport", base, tint, "-full").get("Properties", {}).get("_Color")
    if saved is None or [round(v, 3) for v in saved] != color:
        return "after renaming _Color away and back Tint.mat's _Color is %s, expected %s" % (saved, color)

    # Migrate runs are atomic by default: a missing second target fails the run and Tint.mat is renamed back.
    # -atomic=false keeps the target that worked written.
    stale = lambda: "_SmokeTint" in (export_of("MaterialExport", base, tint).get("StaleProperties") or [])
    pair = ["RenameShaderProperty", tint + "," + ROOT + "/Missing.mat", "--args", "-from=_Color -to=_SmokeTint -apply"]
    problem = expect(base, "RenameShaderProperty with a missing target", pair, 1)
    if problem:
        return problem
    if stale():
        return "a failed Migrate run left Tint.mat renamed, it is atomic by default"
    pair[-1] += " -atomic=false"
    problem = expect(base, "RenameShaderProperty -atomic=false", pair, 1)
    if problem:
        return problem
    if not stale():
        return "with -atomic=false the target that worked was not written"
    return expect(base, "RenameShaderProperty back again", ["RenameShaderProperty", tint, "--args", "-from=_SmokeTint -to=_Color -apply"], 0)


def anim_curve(path, nl):
    keys = []
    for t in (0, 1):
        keys += ["      - serializedVersion: 3", "        time: %d" % t, "        value: %d" % t, "        inSlope: 0",
                 "        outSlope: 0", "        tangentMode: 0", "        weightedMode: 0", "        inWeight: 0.33333334",
                 "        outWeight: 0.33333334"]
    return nl.join(["  - curve:", "      serializedVersion: 2", "      m_Curve:"] + keys + [
        "      m_PreInfinity: 2", "      m_PostInfinity: 2", "      m_RotationOrder: 4",
        "    attribute: m_IsActive", "    path: " + path, "    classID: 1", "    script: {fileID: 0}"])


def check_rebind_animation(base, tmp):
    # A clip written as YAML, curves on Body/Arm, its child and a sibling. Unity only imports the new file when it
    # starts or refreshes, so fresh_host restarts the host or refreshes the editor.
    clip = ROOT + "/Wave.anim"
    nl = "\n"
    curves = nl.join(anim_curve(p, nl) for p in ("Body/Arm", "Body/Arm/Hand", "Body/Leg"))
    text = nl.join(["%YAML 1.1", "%TAG !u! tag:unity3d.com,2011:", "--- !u!74 &7400000", "AnimationClip:",
                    "  m_ObjectHideFlags: 0", "  m_Name: Wave", "  serializedVersion: 7", "  m_Legacy: 0",
                    "  m_FloatCurves:", curves, "  m_PPtrCurves: []", "  m_SampleRate: 60",
                    "  m_EditorCurves:", curves, "  m_Events: []", ""])
    with open(os.path.join(project_of(base), *clip.split("/")), "w", encoding="utf-8", newline="") as f:
        f.write(text)
    problem = fresh_host(base)
    if problem:
        return problem

    def paths():
        dump = json.dumps(export_of("AssetExport", base, clip))
        return set(re.findall(r'"(Body/[A-Za-z/]+)"', dump))

    argv = ["RebindAnimation", "--args", "-from=Body/Arm -to=Body/ArmL -scandir=" + ROOT]
    r, res = call(base, argv)
    if r.returncode != 0:
        return run_failed("RebindAnimation dry run", r)
    if not any(p.get("Target") == clip and p.get("Before") == "Body/Arm" for p in res.get("Plan") or []):
        return "the RebindAnimation dry run's plan does not list Wave.anim: %s" % res.get("Plan")
    before = paths()
    if before != {"Body/Arm", "Body/Arm/Hand", "Body/Leg"}:
        return "after the RebindAnimation dry run Wave.anim animates %s" % sorted(before)
    argv[-1] += " -apply"
    problem = expect(base, "RebindAnimation -apply", argv, 0)
    if problem:
        return problem
    after = paths()
    if after != {"Body/ArmL", "Body/ArmL/Hand", "Body/Leg"}:
        return "after RebindAnimation -apply Wave.anim animates %s" % sorted(after)
    return None


def check_animation_clip(base, tmp):
    # CreateAsset makes a clip with a curve and Loop Time, EditAnimationClip adds a key and an event. Each state is
    # read back through AnimationClipExport, and the dry run must leave the clip as it was.
    clip = ROOT + "/Swing.anim"
    curve = {"Path": "Lid", "Type": "Transform", "Property": "m_LocalPosition.y"}
    seed = spec("clip", {"Assets": [{"Kind": "AnimationClip", "Path": clip, "FrameRate": 30, "Settings": {"LoopTime": True},
                                     "Ops": [dict(curve, Op="SetCurve", Keys=[{"Time": 0, "Value": 0}, {"Time": 1, "Value": 1}])]}]}, tmp)
    problem = expect(base, "CreateAsset Swing.anim", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem

    def state():
        c = export_of("AnimationClipExport", base, clip)["Clips"][0]
        keys = next((k.get("Keys", []) for k in c.get("Curves", []) if all(k.get(f) == v for f, v in curve.items())), [])
        return (c.get("FrameRate"), (c.get("Settings") or {}).get("LoopTime"), [(k.get("Time"), k.get("Value")) for k in keys],
                [e.get("Function") for e in c.get("Events", [])])

    made = state()
    if made != (30, True, [(0, 0), (1, 1)], []):
        return "CreateAsset made Swing.anim with (FrameRate, LoopTime, keys, events) %s" % (made,)
    edit = spec("edit_clip", {"Targets": [{"AssetPath": clip, "Ops": [
        dict(curve, Op="SetKeys", Keys=[{"Time": 0.5, "Value": 2}]),
        {"Op": "SetEvent", "Time": 0.25, "Function": "Creak"}]}]}, tmp)
    problem = expect(base, "EditAnimationClip dry run", ["EditAnimationClip", "--args", '-spec="%s"' % edit], 0)
    if problem:
        return problem
    dry = state()
    if dry != made:
        return "the EditAnimationClip dry run changed Swing.anim to %s" % (dry,)
    problem = expect(base, "EditAnimationClip -apply", ["EditAnimationClip", "--args", '-spec="%s" -apply' % edit], 0)
    if problem:
        return problem
    edited = state()
    if edited != (30, True, [(0, 0), (0.5, 2), (1, 1)], ["Creak"]):
        return "after EditAnimationClip -apply Swing.anim has (FrameRate, LoopTime, keys, events) %s" % (edited,)
    return expect(base, "DeleteAsset Swing.anim", ["DeleteAsset", clip, "--args", "-force -permanent -apply"], 0)


def has_package(base, name):
    """Whether the project resolves the package, from its lock file or, without one, its manifest."""
    for f in ("packages-lock.json", "manifest.json"):
        path = os.path.join(project_of(base), "Packages", f)
        if os.path.isfile(path):
            with open(path, encoding="utf-8") as fh:
                return '"%s"' % name in fh.read()
    return False


def check_timeline(base, tmp):
    # TimelineExport reaches Timeline by reflection, so it must refuse in a project without com.unity.timeline. In
    # one with it, a timeline CreateAsset made with a fixed duration is read back.
    if not has_package(base, "com.unity.timeline"):
        return expect(base, "TimelineExport without Timeline", ["TimelineExport", ROOT], 2)
    timeline = ROOT + "/Intro.playable"
    seed = spec("timeline", {"Assets": [{"Kind": "ScriptableObject", "Type": "TimelineAsset", "Path": timeline,
                                         "Properties": {"m_DurationMode": "FixedLength", "m_FixedDuration": 4}}]}, tmp)
    problem = expect(base, "CreateAsset Intro.playable", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    export = export_of("TimelineExport", base, timeline)
    got = (export.get("DurationMode"), export.get("FixedDuration"), export.get("Duration"), export.get("Tracks"))
    if got != ("FixedLength", 4, 4, []):
        return "TimelineExport read Intro.playable as (DurationMode, FixedDuration, Duration, Tracks) %s" % (got,)
    return expect(base, "DeleteAsset Intro.playable", ["DeleteAsset", timeline, "--args", "-force -permanent -apply"], 0)


def check_native_material(base, tmp):
    # A physics material CreateAsset made is read back from the collider that holds it, in a later run.
    ice = ROOT + "/Ice.physicMaterial"
    block = ROOT + "/IceBlock.prefab"
    seed = spec("native", {"Assets": [
        {"Kind": "Native", "Type": "PhysicsMaterial", "Path": ice, "Properties": {"dynamicFriction": 0.02}},
        {"Kind": "Prefab", "Path": block, "Root": "IceBlock",
         "Components": [{"Type": "BoxCollider", "Properties": {"m_Material": ice}}]}]}, tmp)
    problem = expect(base, "CreateAsset Ice.physicMaterial", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    collider = component(export_of("PrefabExport", base, block), "IceBlock", "BoxCollider")
    held = ((collider or {}).get("Properties") or {}).get("m_Material")
    if ice not in json.dumps(held):
        return "the BoxCollider's material is %s, expected %s" % (held, ice)
    return None


def check_shader_by_name(base, tmp):
    # -shader reaches Unity through the wrapper's --args on both routes, the built-in Standard has no asset file.
    export = export_of("ShaderExport", base, None, '-shader="Standard"')
    gloss = export.get("Properties", {}).get("_Glossiness", {})
    if len(gloss.get("Range", [])) != 2 or "AssetPath" in export:
        return "ShaderExport of Standard gave _Glossiness %s, AssetPath %s" % (gloss, export.get("AssetPath"))
    return None


def check_audit_mesh(base, tmp):
    # A one-triangle OBJ goes through a real import, ImporterExport lists its mesh. A prefab draws it with an empty
    # material slot and has a non-convex MeshCollider under its Rigidbody, a scene holds an instance of it. AuditMesh
    # must report G1, G3 (with -triangles=0) and G4 on the prefab only, then nothing once EditPrefab fixes it.
    folder = ROOT + "/Meshes"
    tri, cart, yard = folder + "/Tri.obj", folder + "/Cart.prefab", folder + "/Yard.unity"
    os.makedirs(os.path.join(project_of(base), *folder.split("/")), exist_ok=True)
    with open(os.path.join(project_of(base), *tri.split("/")), "w", encoding="utf-8", newline="") as f:
        f.write("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n")
    problem = fresh_host(base)
    if problem:
        return problem
    meshes = (export_of("ImporterExport", base, tri).get("Summary") or {}).get("Meshes") or []
    if [(m.get("Vertices"), m.get("Triangles"), m.get("SubMeshes")) for m in meshes] != [(3, 1, 1)]:
        return "ImporterExport lists the meshes of Tri.obj as %s" % meshes
    mesh = {"Asset": tri, "Sub": meshes[0]["Name"], "Type": "Mesh"}
    seed = spec("mesh_seed", {"Assets": [
        {"Kind": "Material", "Path": folder + "/Paint.mat", "Properties": {}},
        {"Kind": "Prefab", "Path": cart, "Root": "Cart", "Components": ["Rigidbody"],
         "Ops": [{"Op": "AddGameObject", "Parent": "Cart", "Name": "Body", "Components": [
                     {"Type": "MeshFilter", "Properties": {"m_Mesh": mesh}},
                     {"Type": "MeshRenderer", "Properties": {"m_Materials": [None]}}]},
                 {"Op": "AddGameObject", "Parent": "Cart", "Name": "Hull", "Components": ["MeshCollider"]}]},
        {"Kind": "Scene", "Path": yard, "Ops": [{"Op": "AddPrefabInstance", "Prefab": cart, "Name": "Cart"}]}]}, tmp)
    problem = expect(base, "CreateAsset Cart.prefab, Yard.unity", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    code, report, _ = audit(base, "AuditMesh", folder, "-triangles=0")
    found = sorted((i.get("Rule"), i.get("Object")) for i in report.get("Issues", []) if i.get("Asset") == cart)
    large = issues(report, "G3", cart)
    moving = issues(report, "G4", cart)
    on_yard = [i for i in report.get("Issues", []) if i.get("Asset") == yard]
    if code != 3 or found != [("G1", "Cart/Body"), ("G3", "Cart/Body"), ("G4", "Cart/Hull")] or on_yard \
            or (large[0].get("Mesh"), large[0].get("Triangles")) != (meshes[0]["Name"], 1) or moving[0].get("Rigidbody") != "Cart":
        return "AuditMesh exit %s, issues %s" % (code, report.get("Issues"))
    fix = spec("mesh_fix", {"Targets": [{"AssetPath": cart, "Ops": [
        {"Op": "Set", "Path": "Cart/Body", "Component": "MeshRenderer", "Properties": {"m_Materials": [folder + "/Paint.mat"]}},
        {"Op": "Set", "Path": "Cart/Hull", "Component": "MeshCollider", "Properties": {"m_Convex": True}}]}]}, tmp)
    problem = expect(base, "EditPrefab the fix -apply", ["EditPrefab", "--args", '-spec="%s" -apply' % fix], 0)
    if problem:
        return problem
    code, report, _ = audit(base, "AuditMesh", folder)
    if code != 0:
        return "AuditMesh still reports %s after the fix: %s" % (report.get("Counts"), report.get("Issues"))
    return expect(base, "DeleteAsset Meshes", ["DeleteAsset", folder, "--args", "-force -permanent -apply"], 0)


def check_audit_audio(base, tmp):
    # An AudioSource with no output group. Without an AudioMixer in the project A1 does not apply, the audit is clean
    # and lists no mixers. With one, it must report the source.
    folder = ROOT + "/Audio"
    speaker = folder + "/Speaker.prefab"
    seed = spec("audio_seed", {"Assets": [{"Kind": "Prefab", "Path": speaker, "Root": "Speaker", "Components": ["AudioSource"]}]}, tmp)
    problem = expect(base, "CreateAsset Speaker.prefab", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    code, report, _ = audit(base, "AuditAudio", folder)
    mixers = report.get("Mixers")
    if mixers == []:
        if code != 0 or report.get("Issues"):
            return "AuditAudio in a project with no AudioMixer exit %s, issues %s" % (code, report.get("Issues"))
    elif not mixers or code != 3 or [i.get("Object") for i in issues(report, "A1", speaker)] != ["Speaker"]:
        return "AuditAudio exit %s, Mixers %s, issues %s" % (code, mixers, report.get("Issues"))
    return expect(base, "DeleteAsset Audio", ["DeleteAsset", folder, "--args", "-force -permanent -apply"], 0)


SCRIPT_GUIDS = {"DotAssetSmokeOld": "5c0a7e01d07a55e75c0a7e01d07a55e7", "DotAssetSmokeNew": "5c0a7e02d07a55e75c0a7e02d07a55e7"}


def check_remap_script(base, tmp):
    # Two scripts with known GUIDs and the same field, a prefab using the old one, then RemapScript by GUID. The
    # component must become the new script with its field value kept.
    for name, guid in SCRIPT_GUIDS.items():
        write_script(base, name, guid, "public int hp = 3;")
    problem = fresh_host(base)
    if problem:
        return problem
    unit = ROOT + "/Unit.prefab"
    seed = spec("unit", {"Assets": [{"Kind": "Prefab", "Path": unit, "Root": "Unit",
                                     "Components": [{"Type": "DotAssetSmokeOld", "Properties": {"hp": 7}}]}]}, tmp)
    problem = expect(base, "CreateAsset Unit.prefab", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    argv = ["RemapScript", "--args", "-from=%s -to=%s/DotAssetSmokeNew.cs -scandir=%s" % (SCRIPT_GUIDS["DotAssetSmokeOld"], ROOT, ROOT)]
    r, res = call(base, argv)
    if r.returncode != 0:
        return run_failed("RemapScript dry run", r)
    if not any(p.get("Action") == "rewrite" and p.get("Path") == unit for p in res.get("Plan") or []):
        return "the RemapScript dry run's plan does not list Unit.prefab: %s" % res.get("Plan")
    if component(export_of("PrefabExport", base, unit), "Unit", "DotAssetSmokeOld") is None:
        return "the RemapScript dry run changed Unit.prefab's script"
    argv[-1] += " -apply"
    problem = expect(base, "RemapScript -apply", argv, 0)
    if problem:
        return problem
    export = export_of("PrefabExport", base, unit)
    moved = component(export, "Unit", "DotAssetSmokeNew")
    if moved is None or component(export, "Unit", "DotAssetSmokeOld") is not None:
        return "after RemapScript -apply Unit.prefab's components are %s" % [c.get("Type") for c in (node(export, "Unit") or {}).get("Components", [])]
    if (moved.get("Properties") or {}).get("hp") != 7:
        return "after RemapScript -apply hp is %s, expected 7" % (moved.get("Properties") or {}).get("hp")
    return None


def write_script(base, name, guid, body, source=None):
    """A MonoBehaviour script under ROOT with a known GUID, or the given source. It compiles at the next Unity start."""
    path = os.path.join(project_of(base), *(ROOT + "/" + name + ".cs").split("/"))
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(source or "using UnityEngine;\n\npublic class %s : MonoBehaviour\n{\n    %s\n}\n" % (name, body))
    with open(path + ".meta", "w", encoding="utf-8", newline="\n") as f:
        f.write("fileFormatVersion: 2\nguid: %s\nMonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n"
                "  defaultReferences: []\n  executionOrder: 0\n  icon: {instanceID: 0}\n  userData: \n"
                "  assetBundleName: \n  assetBundleVariant: \n" % guid)


FIELD_GUID = "d07a55e7f1e1d0000000000000000f1e"
FIELD_CHILD_GUID = "d07a55e7f1e1d0000000000000000f1c"


def check_rename_field(base, tmp):
    # A component with a field, overridden by a variant, a prefab nesting it and a scene holding that prefab. The
    # files are set back to the old key on disk, as if saved before the C# rename, then RenameField renames it back.
    # The YAML on disk and the exported values must both show the new name with every value kept.
    # A subclass inherits the field and must be renamed with it.
    write_script(base, "DotAssetSmokeField", FIELD_GUID, "public int health = 1;")
    write_script(base, "DotAssetSmokeFieldChild", FIELD_CHILD_GUID, None,
                 "using UnityEngine;\n\npublic class DotAssetSmokeFieldChild : DotAssetSmokeField\n{\n}\n")
    problem = fresh_host(base)
    if problem:
        return problem
    field, variant, holder, scene, child = (ROOT + "/" + n for n in ("Field.prefab", "FieldVariant.prefab", "FieldHolder.prefab", "FieldScene.unity", "FieldChild.prefab"))
    comp = "DotAssetSmokeField"
    seed = spec("field", {"Assets": [
        {"Kind": "Prefab", "Path": field, "Root": "Field", "Components": [{"Type": comp, "Properties": {"health": 7}}]},
        {"Kind": "Prefab", "Path": child, "Root": "FieldChild", "Components": [{"Type": comp + "Child", "Properties": {"health": 5}}]},
        {"Kind": "PrefabVariant", "Path": variant, "Base": field,
         "Ops": [{"Op": "Set", "Path": "FieldVariant", "Component": comp, "Properties": {"health": 9}}]},
        {"Kind": "Prefab", "Path": holder, "Root": "Holder",
         "Ops": [{"Op": "AddPrefabInstance", "Parent": "Holder", "Prefab": field, "Name": "Field"},
                 {"Op": "Set", "Path": "Holder/Field", "Component": comp, "Properties": {"health": 11}}]},
        {"Kind": "Scene", "Path": scene,
         "Ops": [{"Op": "AddPrefabInstance", "Prefab": holder, "Name": "Holder"},
                 {"Op": "Set", "Path": "Holder/Field", "Component": comp, "Properties": {"health": 13}}]},
    ]}, tmp)
    problem = expect(base, "CreateAsset the field assets", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    files = [field, variant, holder, scene, child]
    text = lambda p: open(os.path.join(project_of(base), *p.split("/")), encoding="utf-8").read()
    for p in files:
        t = text(p)
        if "health" not in t:
            return "%s has no health key or override after CreateAsset" % p
        with open(os.path.join(project_of(base), *p.split("/")), "w", encoding="utf-8", newline="\n") as f:
            f.write(re.sub(r"(?m)^  health:", "  hp:", t).replace("propertyPath: health", "propertyPath: hp"))
    problem = fresh_host(base)
    if problem:
        return problem
    problem = expect(base, "RenameField while the class has the field", ["RenameField", "--args",
                     "-script=%s/%s.cs -from=health -to=hp -scandir=%s" % (ROOT, comp, ROOT)], 2)
    if problem:
        return problem
    argv = ["RenameField", "--args", "-script=%s -from=hp -to=health -scandir=%s" % (FIELD_GUID, ROOT)]
    r, res = call(base, argv)
    planned = sorted(p.get("Path") for p in res.get("Plan") or [] if p.get("Action") == "rewrite")
    if r.returncode != 0 or planned != sorted(files):
        return "the RenameField dry run exit %s, planned %s, expected %s" % (r.returncode, planned, sorted(files))
    if "health" in text(field):
        return "the RenameField dry run changed Field.prefab"
    # One migration -apply keeps the cold batch route, the steps above it run through the host.
    hosted = HOSTED[0]
    argv[-1] += " -apply"
    problem = host(base, HOSTED, False) or expect(base, "RenameField -apply", argv, 0) or host(base, HOSTED, hosted)
    if problem:
        return problem
    left = [p for p in files if re.search(r"(?m)^  hp:|propertyPath: hp\b", text(p))]
    if left:
        return "after RenameField -apply the old key is still in %s" % left
    # A prefab exports the value on its component, the others as an instance override.
    got = {}
    for label, run, asset in (("prefab", "PrefabExport", field), ("variant", "PrefabExport", variant),
                              ("nested", "PrefabExport", holder), ("scene", "SceneExport", scene), ("subclass", "PrefabExport", child)):
        values = []
        for n in export_of(run, base, asset).get("Hierarchy", []):
            values += [(c.get("Properties") or {}).get("health") for c in n.get("Components", []) if c.get("Type") in (comp, comp + "Child")]
            values += [o.get("Value") for o in (n.get("PrefabInstance") or {}).get("Overrides", [])
                       if o.get("Component") == comp and o.get("Property") == "health"]
        got[label] = [str(v) for v in values if v is not None]
    want = {"prefab": ["7"], "variant": ["9"], "nested": ["11"], "scene": ["13"], "subclass": ["5"]}
    if got != want:
        return "after RenameField -apply health is %s, expected %s" % (got, want)
    return None


BUNDLED = ROOT + "/Bundled.mat"


def project_named(base):
    """Assets outside ROOT the project names in its text settings: the first enabled Build Settings scene and the
    assets GraphicsSettings references (the URP global settings in the Medium project)."""
    root = project_of(base)
    read = lambda name: open(os.path.join(root, "ProjectSettings", name), encoding="utf-8", errors="replace").read()
    found = [m for m in re.findall(r"enabled: 1\s+path: (Assets/\S+\.unity)", read("EditorBuildSettings.asset"))[:1]]
    guids = set(g for g in re.findall(r"guid: ([0-9a-f]{32})", read("GraphicsSettings.asset")) if not g.startswith("0" * 16))
    for folder, _, names in os.walk(os.path.join(root, "Assets")):
        for n in names:
            path = os.path.join(folder, n)
            if n.endswith(".meta") and os.path.isfile(path[:-5]):
                m = re.search(r"(?m)^guid: ([0-9a-f]{32})", open(path, encoding="utf-8", errors="replace").read())
                if m and m.group(1) in guids:
                    found.append(os.path.relpath(path[:-5], root).replace("\\", "/"))
    return [p for p in found if on_disk(base, p) and not p.startswith(ROOT + "/")]


def check_project_named(base, tmp):
    # DeleteAsset must refuse what the project names outside any asset, wherever -scandir points: a Build Settings
    # scene (the project's first and one of the step's own), what GraphicsSettings references, and (editor closed) an
    # AssetBundle-tagged material. Dry runs only. "unused assets" checks the audit keeps the material.
    targets = project_named(base)
    if not editor_open(base):
        seed = spec("bundled", {"Assets": [{"Kind": "Material", "Path": BUNDLED, "Properties": {}}]}, tmp)
        problem = expect(base, "CreateAsset Bundled.mat", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
        if problem:
            return problem
        meta = os.path.join(project_of(base), *(BUNDLED + ".meta").split("/"))
        text = open(meta, encoding="utf-8").read()
        if not re.search(r"(?m)^  assetBundleName:", text):
            return "Bundled.mat.meta has no assetBundleName line"
        with open(meta, "w", encoding="utf-8", newline="\n") as f:
            f.write(re.sub(r"(?m)^  assetBundleName:.*$", "  assetBundleName: dotassetsmoke", text))
        problem = fresh_host(base)
        if problem:
            return problem
        targets.append(BUNDLED)
    # A Build Settings scene of the step's own, so it runs with the editor open too, where a project may name nothing
    # else and the AssetBundle case needs a restart. Nothing in the folder uses a scene, the list is the only reason.
    # The CreateAsset run is undone afterwards, which takes the scene out of the list again.
    scene = ROOT + "/NamedBuild.unity"
    seed = spec("named_scene", {"Assets": [{"Kind": "Scene", "Path": scene, "AddToBuild": True}]}, tmp)
    r, res = call(base, ["CreateAsset", "--args", '-spec="%s"' % seed])
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return "CreateAsset of a build scene exit %s, journal %s" % (r.returncode, run_id)
    problem = None
    for p in targets + [scene]:
        r, res = call(base, ["DeleteAsset", p, "--args", "-scandir=" + ROOT])
        if "nothing at that path" in r.stderr and on_disk(base, p):
            # Its script is not compiled here, as for template URP assets without the URP package: no asset to test.
            continue
        # The reason must be the reference, not an unsaved open scene.
        if r.returncode != 1 or res.get("Plan") or not on_disk(base, p) or "reference(s) remain" not in r.stderr:
            problem = "DeleteAsset of %s, which the project names, exit %s, planned %s" % (p, r.returncode, res.get("Plan"))
            break
    undone = expect(base, "UndoRun of the build scene", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if not problem and not undone and on_disk(base, scene):
        undone = "after UndoRun %s is still on disk" % scene
    return problem or undone


def check_unused_asset(base, tmp):
    # An orphan prefab with its own material, a lone material, and materials kept by a Resources and an Editor folder.
    # The audit must list the first three only, and its fix spec must delete them through DeleteAsset. It runs last:
    # the fix spec also takes whatever earlier steps left unused in the folder.
    names = {n: ROOT + "/" + n for n in ("Unused.mat", "Orphan.mat", "Orphan.prefab", "Resources/Keep.mat", "Editor/Tool.mat")}
    seed = spec("unused", {"Assets": [
        {"Kind": "Folder", "Path": ROOT + "/Resources"}, {"Kind": "Folder", "Path": ROOT + "/Editor"},
        {"Kind": "Material", "Path": names["Unused.mat"], "Properties": {}},
        {"Kind": "Material", "Path": names["Orphan.mat"], "Properties": {}},
        {"Kind": "Material", "Path": names["Resources/Keep.mat"], "Properties": {}},
        {"Kind": "Material", "Path": names["Editor/Tool.mat"], "Properties": {}},
        {"Kind": "Prefab", "Path": names["Orphan.prefab"], "Root": "Orphan",
         "Components": ["MeshFilter", {"Type": "MeshRenderer", "Properties": {"m_Materials": [names["Orphan.mat"]]}}]}]}, tmp)
    problem = expect(base, "CreateAsset the unused assets", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    code, report, fix = audit(base, "AuditUnusedAsset", None, "-scandir=" + ROOT)
    listed = set(i.get("Asset") for i in report.get("Issues", []) if i.get("Rule") == "U1")
    gone = [names[n] for n in ("Unused.mat", "Orphan.mat", "Orphan.prefab")]
    kept = [names["Resources/Keep.mat"], names["Editor/Tool.mat"], ROOT + "/Crate.prefab", ROOT + "/Smoke.unity"]
    kept += [p for p in (BUNDLED,) if on_disk(base, p)]  # AssetBundle-tagged by "delete refuses project-named"
    if code != 3 or not fix or not set(gone) <= listed or listed & set(kept):
        return "AuditUnusedAsset exit %s, fix spec %s, listed %s" % (code, fix, sorted(listed))
    _, report, _ = audit(base, "AuditUnusedAsset", None, "-scandir=%s -buildonly -rules=U2" % ROOT)
    if not issues(report, "U2", ROOT + "/Smoke.unity"):
        return "AuditUnusedAsset -buildonly did not list Smoke.unity as outside Build Settings: %s" % report.get("Counts")
    r, res = call(base, ["DeleteAsset", "--args", '-spec="%s" -permanent' % fix])
    planned = set(p.get("Path") for p in res.get("Plan") or [] if p.get("Action") == "delete")
    if r.returncode != 0 or not set(gone) <= planned or not all(on_disk(base, p) for p in gone):
        return "the DeleteAsset dry run of the fix spec exit %s, planned %s" % (r.returncode, sorted(planned))
    problem = expect(base, "DeleteAsset the fix spec -apply", ["DeleteAsset", "--args", '-spec="%s" -permanent -apply' % fix], 0)
    if problem:
        return problem
    left = [p for p in gone if on_disk(base, p)] + ["missing " + p for p in kept if not on_disk(base, p)]
    if left:
        return "after DeleteAsset of the fix spec: %s" % left
    return None


REF_GUID = "d07a55e7f1e1d0000000000000000aef"
REF_SOURCE = ("using System;\nusing UnityEngine;\n\n"
              "[Serializable] public abstract class DotAssetSmokeRefBase { public int x; }\n"
              "%s[Serializable] public class DotAssetSmokeRefItem : DotAssetSmokeRefBase { }%s\n"
              "public class DotAssetSmokeRef : ScriptableObject { [SerializeReference] public DotAssetSmokeRefBase item = new %sDotAssetSmokeRefItem(); }\n")


NEXT_GUID = "d07a55e7f1e1d0000000000000000ae7"
BROKEN_GUID = "d07a55e7f1e1d0000000000000000b0c"


def check_files_on_disk(base, tmp):
    # A script and a PNG written by another program, used by the very next run: the queue refreshes, compiles, reloads
    # and then takes the task. No restart and no SmokeRefresh here.
    asset, icon = ROOT + "/Next.asset", ROOT + "/Next.png"
    write_script(base, "DotAssetSmokeNext", NEXT_GUID, None,
                 "using UnityEngine;\n\npublic class DotAssetSmokeNext : ScriptableObject\n{\n    public int damage;\n    public Texture2D icon;\n}\n")
    write_png(os.path.join(project_of(base), *icon.split("/")))
    seed = spec("next", {"Assets": [{"Kind": "ScriptableObject", "Type": "DotAssetSmokeNext", "Path": asset,
                                     "Properties": {"damage": 12, "icon": icon}}]}, tmp)
    problem = expect(base, "CreateAsset with a script and a PNG just written", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    props = next((o.get("Properties") or {} for o in export_of("AssetExport", base, asset).get("Objects", []) if o.get("Main")), {})
    if props.get("damage") != 12 or icon not in json.dumps(props.get("icon")):
        return "Next.asset holds %s, expected damage 12 and %s" % (props, icon)
    return None


def check_compile_error(base, tmp):
    # A script that does not compile: the last good build keeps running, and every run says so with the first error.
    # Once the script is fixed the warning is gone. However the step ends, the script goes and that is compiled too.
    path = os.path.join(project_of(base), *(ROOT + "/DotAssetSmokeBroken.cs").split("/"))
    source = "public static class DotAssetSmokeBroken\n{\n    public static int Value = %s;\n}\n"
    said = "warning: the scripts do not compile, this run used the last good build: "

    def warned(label):
        r = subprocess.run(base + ["--agent", "MaterialExport", ROOT + "/Red.mat"], capture_output=True, text=True, encoding="utf-8", errors="replace")
        lines = [l for l in r.stdout.splitlines() if l.startswith(said)]
        if r.returncode != 0:
            raise RuntimeError(run_failed(label, r))
        return lines[0] if lines else ""

    problem = None
    try:
        write_script(base, "DotAssetSmokeBroken", BROKEN_GUID, None, source % "NoSuchName")
        line = warned("MaterialExport next to a broken script")
        if "DotAssetSmokeBroken.cs" not in line or "error CS0103" not in line:
            problem = "MaterialExport next to a broken script does not name its error: \"%s\"" % line
        else:
            # Unity compiles only what changed, the error must still be named by a run that causes no compile.
            line = warned("MaterialExport again")
            problem = None if "error CS0103" in line else "the second run no longer names the error: \"%s\"" % line
        if not problem:
            write_script(base, "DotAssetSmokeBroken", BROKEN_GUID, None, source % "1")
            line = warned("MaterialExport after the fix")
            problem = "the script is fixed, the warning is still there: " + line if line else None
    finally:
        for file in (path, path + ".meta"):
            if os.path.isfile(file):
                os.remove(file)
        line = warned("MaterialExport after the script was removed")
    return problem or ("the script is gone, the warning is still there: " + line if line else None)


def check_open_scene_changed(base, tmp):
    # Another program changes the scene open in the editor. A refresh would show a modal dialog nobody answers, so a
    # writing run is refused at once, an export goes on with a warning, and --open-scene loads the disk version.
    if not editor_open(base):
        return "skip: needs the editor open, the scene is opened in it"
    scene = ROOT + "/OnDisk.unity"
    seed = spec("on_disk", {"Assets": [{"Kind": "Scene", "Path": scene, "Ops": [{"Op": "AddGameObject", "Name": "Before"}]}]}, tmp)
    problem = expect(base, "CreateAsset OnDisk.unity", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    try:
        problem = change_open_scene(base, tmp, scene)
    except Exception as e:
        problem = "%s: %s" % (type(e).__name__, e)
    restore, _ = open_scenes(base, previous or [scene], force=True)
    return problem or restore


def change_open_scene(base, tmp, scene):
    path = os.path.join(project_of(base), *scene.split("/"))
    mat = spec("on_disk_mat", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "RenderQueue": 2460}]}, tmp)
    # A dialog blocks the editor until somebody answers it, so no call may take the default timeout.
    quick = base + ["--timeout", "60"]
    for old, new, force in (("Before", "Middle", False), ("Middle", "After", True)):
        if force:
            # Unsaved changes in the same scene, as a person would leave them.
            r, _ = call(quick, ["SmokeEditorState", "--args", "-dirtyscene"])
            if r.returncode == 2 and "unknown run 'SmokeEditorState'" in r.stdout + r.stderr:
                drop_kept_log(r)
                return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
            if r.returncode != 0:
                return run_failed("SmokeEditorState -dirtyscene", r)
        with open(path, encoding="utf-8") as f:
            text = f.read()
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(text.replace("m_Name: " + old, "m_Name: " + new))
        started = time.time()
        r, _ = call(quick, ["EditMaterial", "--args", '-spec="%s" -apply' % mat])
        out = r.stdout + r.stderr
        if r.returncode != 2 or scene + " is open and was changed on disk" not in out:
            return "EditMaterial next to the changed scene, expected exit 2 naming it\n" + run_failed("EditMaterial", r)
        if time.time() - started > 15:
            return "the refusal took %.0f s" % (time.time() - started)
        r, _ = call(quick, ["MaterialExport", ROOT + "/Red.mat"])
        if r.returncode != 0 or "were not imported before this run" not in r.stdout + r.stderr:
            return "MaterialExport next to the changed scene, expected a warning\n" + run_failed("MaterialExport", r)
        problem, _ = open_scenes(quick, [scene], force=force)
        if problem:
            return problem
        if node(export_of("SceneExport", quick, scene), new) is None:
            return "--open-scene did not load %s from disk" % new
        problem = expect(quick, "EditMaterial once the scene is loaded again", ["EditMaterial", "--args", '-spec="%s" -apply' % mat], 0)
        if problem:
            return problem
    return None


def check_serialize_reference_type(base, tmp):
    # [SerializeReference] data saved under DotAssetSmokeRefItem, then the class moves into a namespace. The audit must
    # report R5 with the moved class as a candidate, and the rename must bring the data back under it, x kept.
    asset = ROOT + "/Ref.asset"
    write_script(base, "DotAssetSmokeRef", REF_GUID, None, REF_SOURCE % ("", "", ""))
    problem = fresh_host(base)
    if problem:
        return problem
    seed = spec("ref", {"Assets": [{"Kind": "ScriptableObject", "Type": "DotAssetSmokeRef", "Path": asset,
                                    "Properties": {"item": {"x": 7}}}]}, tmp)
    problem = expect(base, "CreateAsset Ref.asset", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    write_script(base, "DotAssetSmokeRef", REF_GUID, None, REF_SOURCE % ("namespace DotAssetSmokeNs { ", " }", "DotAssetSmokeNs."))
    problem = fresh_host(base)
    if problem:
        return problem
    old, new = "Assembly-CSharp DotAssetSmokeRefItem", "Assembly-CSharp DotAssetSmokeNs.DotAssetSmokeRefItem"
    code, report, _ = audit(base, "AuditMissingReference", ROOT)
    groups = [g for g in report.get("MissingTypes") or [] if g.get("Type") == old]
    if code != 3 or not issues(report, "R5", asset) or not groups or new not in groups[0].get("Candidates", []):
        return "AuditMissingReference exit %s, R5 %s, MissingTypes %s" % (code, issues(report, "R5", asset), report.get("MissingTypes"))
    argv = ["RenameSerializeReferenceType", "--args", '-from="%s" -to=DotAssetSmokeNs.DotAssetSmokeRefItem -scandir=%s' % (old, ROOT)]
    r, res = call(base, argv)
    if r.returncode != 0 or not any(p.get("Action") == "rewrite" and p.get("Path") == asset for p in res.get("Plan") or []):
        return "the RenameSerializeReferenceType dry run exit %s, plan %s" % (r.returncode, res.get("Plan"))
    argv[-1] += " -apply"
    problem = expect(base, "RenameSerializeReferenceType -apply", argv, 0)
    if problem:
        return problem
    item = next((o.get("Properties") or {} for o in export_of("AssetExport", base, asset).get("Objects", []) if o.get("Main")), {}).get("item")
    if not item or item.get("$type") != new or item.get("x") != 7:
        return "after the rename item is %s, expected %s with x 7" % (item, new)
    _, report, _ = audit(base, "AuditMissingReference", ROOT)
    if issues(report, "R5", asset):
        return "AuditMissingReference still reports R5 after the rename"
    return None


def journal_of(res):
    """The journal id a writing run printed as an output, or None."""
    for out in res.get("Outputs") or []:
        if out.replace("\\", "/").endswith("/journal.json"):
            return out.replace("\\", "/").split("/")[-2]
    return None


class held_open:
    """Holds a file open the way another program can: others may read it, nobody may write it, and it is not
    read-only, so nothing finds out before the write itself."""

    def __init__(self, path):
        self.path = path

    def __enter__(self):
        import ctypes
        from ctypes import wintypes
        self.kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        self.kernel.CreateFileW.restype = wintypes.HANDLE
        self.kernel.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                                            wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        self.kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        # GENERIC_READ, FILE_SHARE_READ, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL
        self.handle = self.kernel.CreateFileW(self.path, 0x80000000, 1, None, 3, 0x80, None)
        if self.handle in (None, wintypes.HANDLE(-1).value):
            raise OSError(ctypes.get_last_error(), "could not hold " + self.path)
        return self

    def __exit__(self, *exc):
        self.kernel.CloseHandle(self.handle)


def check_journal_undo(base, tmp):
    # A material edited, undone, moved and moved back by UndoRun with its GUID, then -atomic across two targets.
    mat = ROOT + "/Journal.mat"
    seed = spec("journal_mat", {"Assets": [{"Kind": "Material", "Path": mat, "Properties": {}}]}, tmp)
    problem = expect(base, "CreateAsset Journal.mat", ["CreateAsset", "--args", '-spec="%s"' % seed], 0)
    if problem:
        return problem
    queue = lambda: export_of("MaterialExport", base, mat).get("RenderQueue")
    before = queue()

    def edit(value, extra=""):
        path = spec("journal_edit_%d" % value, {"Targets": [{"AssetPath": mat, "RenderQueue": value}]}, tmp)
        return call(base, ["EditMaterial", "--args", '-spec="%s" -apply%s' % (path, extra)])

    r, res = edit(2470)
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return "EditMaterial -apply exit %s, journal %s: %s" % (r.returncode, run_id, res.get("Outputs"))
    r, res = call(base, ["UndoRun", "--args", "-run=" + run_id])
    if r.returncode != 0 or not any(p.get("Path") == mat and p.get("Action") == "rewrite" for p in res.get("Plan") or []):
        return "the UndoRun dry run exit %s, plan %s" % (r.returncode, res.get("Plan"))
    if queue() != 2470:
        return "the UndoRun dry run changed Journal.mat"
    problem = expect(base, "UndoRun -apply", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    if queue() != before:
        return "after UndoRun the render queue is %s, expected %s" % (queue(), before)
    problem = expect(base, "UndoRun twice", ["UndoRun", "--args", "-run=%s -apply" % run_id], 2)
    if problem:
        return problem

    # A read-only file, as a VCS checkout leaves one, refuses the undo without marking the run undone. Once it is
    # writable the same undo goes through, and only then counts as done.
    r, res = edit(2475)
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return "EditMaterial -apply exit %s, journal %s: %s" % (r.returncode, run_id, res.get("Outputs"))
    mat_file = os.path.join(project_of(base), *mat.split("/"))
    os.chmod(mat_file, stat.S_IREAD)
    try:
        problem = expect(base, "UndoRun of a read-only file", ["UndoRun", "--args", "-run=%s -apply" % run_id], 1)
    finally:
        os.chmod(mat_file, stat.S_IREAD | stat.S_IWRITE)
    if problem:
        return problem
    if queue() != 2475:
        return "a refused UndoRun of a read-only file changed Journal.mat"
    problem = expect(base, "UndoRun once writable", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    if queue() != before:
        return "after UndoRun once writable the render queue is %s, expected %s" % (queue(), before)
    problem = expect(base, "UndoRun of the read-only case twice", ["UndoRun", "--args", "-run=%s -apply" % run_id], 2)
    if problem:
        return problem

    # A file another program holds open passes every check before the restore and fails at its copy. That failed
    # undo must stay open too, so the same undo goes through once the file is free.
    r, res = edit(2480)
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return "EditMaterial -apply exit %s, journal %s: %s" % (r.returncode, run_id, res.get("Outputs"))
    with held_open(mat_file):
        problem = expect(base, "UndoRun of a held file", ["UndoRun", "--args", "-run=%s -apply" % run_id], 1)
    if problem:
        return problem
    if queue() != 2480:
        return "a failed UndoRun of a held file changed Journal.mat"
    problem = expect(base, "UndoRun once free", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    if queue() != before:
        return "after UndoRun once free the render queue is %s, expected %s" % (queue(), before)
    problem = expect(base, "UndoRun of the held case twice", ["UndoRun", "--args", "-run=%s -apply" % run_id], 2)
    if problem:
        return problem

    # A move undone: the file returns to its path with its GUID, the folder the move created goes.
    meta = os.path.join(project_of(base), *(mat + ".meta").split("/"))
    with open(meta, encoding="utf-8") as f:
        guid = re.search(r"guid: (\w+)", f.read()).group(1)
    moved = ROOT + "/Moved/Journal.mat"
    problem = expect(base, "MoveAsset -apply", ["MoveAsset", "--args", "-from=%s -to=%s -apply" % (mat, moved), "--caller", "smoke-a"], 0)
    if problem:
        return problem
    # A journal from before 0.9.5 (no Seq) whose name sorts last must not count as the newest run.
    legacy = os.path.join(project_of(base), "Library", "DotAsset", "Journal", "99991231-235959-999")
    os.makedirs(legacy, exist_ok=True)
    with open(os.path.join(legacy, "journal.json"), "w", encoding="utf-8") as f:
        json.dump({"Id": "99991231-235959-999", "RunName": "MoveAsset", "Entries": []}, f)
    # -run=last refuses another caller's run (B5), the caller reaching the journal through the wrapper.
    problem = expect(base, "UndoRun last, another caller", ["UndoRun", "--args", "-run=last -apply", "--caller", "smoke-b"], 2)
    problem = problem or expect(base, "UndoRun last", ["UndoRun", "--args", "-run=last -apply", "--caller", "smoke-a"], 0)
    shutil.rmtree(legacy, ignore_errors=True)
    if problem:
        return problem
    if not on_disk(base, mat) or on_disk(base, ROOT + "/Moved"):
        return "after undoing the move Journal.mat is %s at its old path and Moved/ %s" % (
            "back" if on_disk(base, mat) else "not", "is left" if on_disk(base, ROOT + "/Moved") else "is gone")
    with open(meta, encoding="utf-8") as f:
        if guid not in f.read():
            return "undoing the move gave Journal.mat a new GUID"

    # A file added to a folder the run created refuses the undo, which would delete it with the folder. Once the file
    # is gone the undo goes through.
    held = ROOT + "/Held/Journal.mat"
    r, res = call(base, ["MoveAsset", "--args", "-from=%s -to=%s -apply" % (mat, held)])
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return run_failed("MoveAsset into a new folder", r)
    later = os.path.join(project_of(base), *(ROOT + "/Held/Later.txt").split("/"))
    with open(later, "w", encoding="utf-8") as f:
        f.write("added after the move")
    problem = expect(base, "UndoRun with a file added to the folder", ["UndoRun", "--args", "-run=%s -apply" % run_id], 1)
    if problem:
        return problem
    if not os.path.exists(later) or not on_disk(base, held):
        return "a refused UndoRun removed the folder the move created or what is in it"
    for p in (later, later + ".meta"):
        if os.path.exists(p):
            os.remove(p)
    problem = expect(base, "UndoRun once the added file is gone", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    if not on_disk(base, mat) or on_disk(base, ROOT + "/Held"):
        return "after undoing the move into Held/ Journal.mat is %s at its old path and Held/ %s" % (
            "back" if on_disk(base, mat) else "not", "is left" if on_disk(base, ROOT + "/Held") else "is gone")

    # -atomic: the second target fails, the first one is restored. Without it the first stays written.
    both = spec("journal_atomic", {"Targets": [{"AssetPath": mat, "RenderQueue": 2480},
                                                 {"AssetPath": ROOT + "/Missing.mat", "RenderQueue": 2480}]}, tmp)
    problem = expect(base, "EditMaterial -atomic", ["EditMaterial", "--args", '-spec="%s" -apply -atomic' % both], 1)
    if problem:
        return problem
    if queue() != before:
        return "after a failed -atomic run the render queue is %s, expected %s" % (queue(), before)
    problem = expect(base, "EditMaterial without -atomic", ["EditMaterial", "--args", '-spec="%s" -apply' % both], 1)
    if problem:
        return problem
    if queue() != 2480:
        return "without -atomic the target that worked was not written"

    # A later change refuses the undo of the earlier run, nothing restored.
    r, res = edit(2490)
    first = journal_of(res)
    edit(2491)
    problem = expect(base, "UndoRun after a later change", ["UndoRun", "--args", "-run=%s -apply" % first], 1)
    if problem:
        return problem
    if queue() != 2491:
        return "a refused UndoRun changed Journal.mat"

    # A run that died before it closed its journal: only journal.log is left, its last line cut off. Any run, a
    # MaterialExport here, finalizes it before anyone edits, so an edit by hand afterwards refuses the undo.
    r, res = edit(2500)
    cut = journal_of(res)
    problem = plant_cut_log(base, cut)
    if problem:
        return problem
    if queue() != 2500:
        return "the export that recovers the interrupted run reads render queue %s, expected 2500" % queue()
    problem = undo_interrupted(base, mat, cut, queue)
    if problem:
        return problem

    # The same with the log there before the editor or the warm host starts: the queue finalizes it as it starts,
    # before any run. The run was a queue task the editor died in: the sweep reports it as an unknown outcome
    # naming its journal. Another task whose result was written just before the editor died keeps that result.
    r, res = edit(2500)
    cut = journal_of(res)
    died, finished = uuid.uuid4().hex, uuid.uuid4().hex
    problem = restart_with(base, lambda: plant_cut_log(base, cut, died) or plant_stale_tasks(base, mat, died, finished))
    if problem:
        return problem
    r, _ = call(base, ["--result", finished])
    if r.returncode != 3 or "planted result" not in r.stderr:
        return run_failed("--result of a task whose result was written before the editor stopped, expected exit 3", r)
    r, _ = call(base, ["--result", died])
    if r.returncode != 4 or "editor stopped" not in r.stderr or "its journal %s was recovered" % cut not in r.stderr:
        return run_failed("--result of a task the editor died in, expected exit 4 naming journal " + cut, r)
    problem = undo_interrupted(base, mat, cut, queue)
    if problem:
        return "after a restart: " + problem
    return None


def check_project_settings(base, tmp):
    """EditProjectSettings reaches the file, a new Unity process and the exports, and its undo gives the bytes back. A
    layer it names is one EditScene can then put an object on."""
    player, physics = "ProjectSettings/ProjectSettings.asset", "ProjectSettings/DynamicsManager.asset"
    tags, layer = "ProjectSettings/TagManager.asset", "SmokeLayer"

    def disk():
        out = []
        for name in (player, physics, tags):
            with open(os.path.join(project_of(base), *name.split("/")), "rb") as f:
                out.append(f.read())
        return out

    def values():
        props = [export_of("AssetExport", base, n)["Objects"][0]["Properties"] for n in (player, physics)]
        ids = {e["first"]: e["second"] for e in props[0]["applicationIdentifier"]}
        return [props[0]["productName"], ids.get("Android"), props[1]["m_Gravity"]]

    wanted = ["Smoke Game", "com.example.smoke", [0, -20, 0]]
    before, were = disk(), values()
    path = spec("project_settings", {"Targets": [
        {"AssetPath": player, "Properties": {"productName": wanted[0]},
         "ArrayOps": [{"Property": "applicationIdentifier", "Append": {"first": "Android", "second": wanted[1]}}]},
        {"AssetPath": tags, "Layers": {"8": layer}},
        {"AssetPath": physics, "Properties": {"m_Gravity": wanted[2]},
         "Collisions": [{"A": layer, "B": layer, "Collide": False}]}]}, tmp)
    on_layer = spec("project_settings_layer", {"Targets": [
        {"AssetPath": ROOT + "/Smoke.unity", "Ops": [{"Op": "SetGameObject", "Path": "Crate", "Layer": layer}]}]}, tmp)
    problem = expect(base, "EditProjectSettings dry run", ["EditProjectSettings", "--args", '-spec="%s"' % path], 0)
    if problem or disk() != before:
        return problem or "the EditProjectSettings dry run changed a settings file"
    r, res = call(base, ["EditProjectSettings", "--args", '-spec="%s" -apply' % path])
    run_id = journal_of(res)
    if r.returncode != 0 or not run_id:
        return run_failed("EditProjectSettings -apply, journal %s," % run_id, r)
    problem = None
    now = values()
    if now != wanted or disk() == before:
        problem = "after EditProjectSettings the settings are %s, expected %s" % (now, wanted)
    if not problem:
        written = disk()
        problem = restart_with(base, lambda: None if disk() == written else "Unity changed a settings file when it closed")
        now = values()
        if not problem and now != wanted:
            problem = "after a restart the settings are %s, expected %s" % (now, wanted)
    if not problem:
        r, res = call(base, ["EditScene", "--args", '-spec="%s" -apply' % on_layer])
        scene_run = journal_of(res)
        if r.returncode != 0 or not scene_run:
            problem = run_failed("EditScene onto the new layer", r)
        else:
            crate = node(export_of("SceneExport", base, ROOT + "/Smoke.unity"), "Crate") or {}
            if crate.get("Layer") != layer:
                problem = "the scene's Crate is on layer %s, expected %s" % (crate.get("Layer"), layer)
            problem = expect(base, "UndoRun of EditScene", ["UndoRun", "--args", "-run=%s -apply" % scene_run], 0) or problem
    undone = expect(base, "UndoRun of EditProjectSettings", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if not undone and (disk() != before or values() != were):
        undone = "UndoRun did not give the settings files their bytes and values back"
    return problem or undone


def plant_cut_log(base, run_id, task=None):
    """Turns a closed journal back into what a run that died leaves: journal.log only, its last line cut off. task is
    the queue task the run belonged to."""
    folder = os.path.join(project_of(base), "Library", "DotAsset", "Journal", run_id or "?")
    try:
        with open(os.path.join(folder, "journal.json"), encoding="utf-8") as f:
            closed = json.load(f)
    except (OSError, ValueError) as e:
        return "no journal.json for run %s: %s" % (run_id, e)
    header = {"Id": closed["Id"], "RunName": closed["RunName"]}
    if task:
        header["Task"] = task
    lines = [json.dumps(header)]
    lines += [json.dumps({k: v for k, v in e.items() if k != "After"}) for e in closed["Entries"]]
    with open(os.path.join(folder, "journal.log"), "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + '\n{"Path": "Assets/cut off')
    os.remove(os.path.join(folder, "journal.json"))
    return None


def plant_stale_tasks(base, mat, died, finished):
    """What an editor that died leaves in the queue: died still in processing/, finished in processing/ with its
    result already in done/."""
    queue_dir = os.path.join(project_of(base), "Library", "DotAsset", "Queue")
    for folder in ("processing", "done"):
        os.makedirs(os.path.join(queue_dir, folder), exist_ok=True)
    for task in (died, finished):
        with open(os.path.join(queue_dir, "processing", task + ".json"), "w", encoding="utf-8") as f:
            json.dump({"Id": task, "RunName": "EditMaterial", "Assets": [], "ExtraArgs": '-spec="%s.json" -apply' % mat}, f)
    with open(os.path.join(queue_dir, "done", finished + ".json"), "w", encoding="utf-8") as f:
        json.dump({"RunName": "AuditMaterial", "ExitCode": 3, "Summary": "planted result", "Lines": [], "Outputs": []}, f)
    return None


def undo_interrupted(base, mat, run_id, queue):
    """mat edited by hand after its interrupted run was recovered refuses the undo. With the edit taken back the undo
    restores the render queue from before the run. A problem or None."""
    path = os.path.join(project_of(base), *mat.split("/"))
    with open(path, "rb") as f:
        recovered = f.read()
    edited = recovered.replace(b"m_CustomRenderQueue: 2500", b"m_CustomRenderQueue: 2505")
    if edited == recovered:
        return "no m_CustomRenderQueue: 2500 in %s to edit by hand" % mat
    with open(path, "wb") as f:
        f.write(edited)
    try:
        r, _ = call(base, ["UndoRun", "--args", "-run=%s -apply" % run_id])
    finally:
        with open(path, "wb") as f:
            f.write(recovered)
    if r.returncode != 1 or "changed after" not in r.stdout + r.stderr:
        return run_failed("UndoRun after an edit by hand, expected exit 1 and 'changed after'", r)
    r, _ = call(base, ["UndoRun", "--args", "-run=%s -apply" % run_id])
    if r.returncode != 0 or "stopped before it finished" not in r.stdout + r.stderr:
        return run_failed("UndoRun of an interrupted run", r)
    if queue() != 2491:
        return "after undoing the interrupted run the render queue is %s, expected 2491" % queue()
    return None


def restart_with(base, between):
    """Stops the Unity that serves the queue (the editor, or the warm host on the headless route), calls between
    while nothing has the project open, and starts it again. A problem or None."""
    editor = editor_open(base)
    if editor:
        r = subprocess.run(base + ["--quit"], capture_output=True, text=True, encoding="utf-8", errors="replace")
        if r.returncode != 0:
            return run_failed("--quit", r)
    else:
        HOSTED[0] = True
        problem = host(base, HOSTED, False)
        if problem:
            return problem
    problem = between()
    if editor:
        r = subprocess.run(base + ["--launch"], capture_output=True, text=True, encoding="utf-8", errors="replace")
        if r.returncode != 0:
            return problem or run_failed("--launch", r)
    else:
        started = host(base, HOSTED, True)
        problem = problem or started
    return problem


def check_expired_task(base, tmp):
    # A task left in pending/ by a wrapper that was killed while waiting: past its ExpiresUnix the editor or warm host
    # refuses it instead of running it with nobody watching.
    mat = ROOT + "/Materials/Blue.mat"
    before = export_of("MaterialExport", base, mat).get("RenderQueue")
    path = spec("expired_edit", {"Targets": [{"AssetPath": mat, "RenderQueue": 2999}]}, tmp)
    task = uuid.uuid4().hex
    queue_dir = os.path.join(project_of(base), "Library", "DotAsset", "Queue")
    with open(os.path.join(queue_dir, "pending", task + ".json"), "w", encoding="utf-8") as f:
        json.dump({"Id": task, "RunName": "EditMaterial", "Assets": [], "ExtraArgs": '-spec="%s" -apply' % path,
                   "ExpiresUnix": time.time() - 60}, f)
    done = os.path.join(queue_dir, "done", task + ".json")
    deadline = time.time() + 60
    while not os.path.exists(done) and time.time() < deadline:
        time.sleep(0.2)
    r, _ = call(base, ["--result", task])
    if r.returncode != 2 or "expired" not in r.stderr:
        return run_failed("--result of an expired task, expected exit 2 and 'expired'", r)
    if export_of("MaterialExport", base, mat).get("RenderQueue") != before:
        return "the expired EditMaterial task changed Blue.mat"
    return None


def check_rollback_blocked(base, tmp):
    # An -atomic rollback with a scene among its paths open in the editor restores nothing and keeps its journal.
    # Once the scene is closed, the UndoRun it printed finishes the rollback.
    if not editor_open(base):
        return "skip: needs the editor open, the scene is opened in it"
    scene = ROOT + "/Smoke.unity"
    problem, previous = open_scenes(base, [scene])
    if problem:
        return problem
    held = spec("rollback_blocked", {"Targets": [
        {"AssetPath": scene, "Ops": [{"Op": "AddGameObject", "Name": "Held"}]},
        {"AssetPath": ROOT + "/Missing.unity", "Ops": [{"Op": "AddGameObject", "Name": "Held"}]}]}, tmp)
    r, res = call(base, ["EditScene", "--args", '-spec="%s" -apply -atomic' % held])
    run_id = journal_of(res)
    restore = open_scenes(base, previous)[0] if previous else "the editor had no saved scene open, %s stays open" % scene
    out = r.stdout + r.stderr
    if r.returncode != 1 or "the journal is kept" not in out or not run_id:
        return "EditScene -atomic with the scene open exit %s, journal %s, expected 1 with the journal kept\n%s" % (
            r.returncode, run_id, out[-2000:])
    drop_kept_log(r)
    if node(export_of("SceneExport", base, scene), "Held") is None:
        return "the blocked rollback restored the open scene anyway"
    if restore:
        return restore
    problem = expect(base, "UndoRun after the blocked rollback", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    if node(export_of("SceneExport", base, scene), "Held") is not None:
        return "after UndoRun the scene still holds Held"
    return None


def check_editor_states(base, tmp):
    # A paused queue refuses a run and withdraws its task, a compile and play mode make a run wait and then go through.
    if not editor_open(base):
        return "skip: needs the editor open, these are states of the editor"
    # A compile of one small script can end before the run lands, then the run goes straight through: up to 3 tries.
    states = [("pause", 6, "queue is paused", 2)] + [("compile", 0, "editor is ", 0)] * 3 + [("play", 12, "playmode", 0)]
    compiled = False
    tries = 0
    for state, seconds, said, code in states:
        if state == "compile" and compiled:
            continue
        r, _ = call(base, ["SmokeEditorState", "--args", "-%s -seconds=%d%s" % (state, seconds, " -apply" if state == "compile" else "")])
        if r.returncode == 2 and "unknown run 'SmokeEditorState'" in r.stdout + r.stderr:
            drop_kept_log(r)
            return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
        if r.returncode != 0:
            return run_failed("SmokeEditorState -" + state, r)
        if state != "pause":
            # Unity enters play mode, or starts the compile, a frame or more after the request. A run sent sooner
            # goes through first.
            busy = ("state playmode",) if state == "play" else ("state compiling", "state reloading", "state importing")
            deadline = time.time() + 8
            while not any(b in subprocess.run(base + ["--status"], capture_output=True, text=True, encoding="utf-8", errors="replace").stdout for b in busy):
                if time.time() > deadline:
                    return "the editor did not start %s within 8 s of SmokeEditorState -%s" % (state, state)
                time.sleep(0.5)
        r, _ = call(base, ["CommandCatalogExport"])
        if state == "compile":
            tries += 1
            compiled = r.returncode == 0 and said in r.stdout + r.stderr
            if r.returncode == 0 and not compiled and tries < 3:
                continue
        if r.returncode != code or said not in r.stdout + r.stderr:
            return "a run during -%s exit %s, expected %s with \"%s\"\n%s" % (state, r.returncode, code, said, (r.stdout + r.stderr)[-2000:])
        if code != 0:
            drop_kept_log(r)
            time.sleep(seconds + 2)
        if not export_of("CommandCatalogExport", base).get("Commands"):
            return "after -%s the catalog lists no runs" % state
    return None


def project_of(base):
    return base[base.index("--project") + 1]


def editor_open(base):
    r = subprocess.run(base + ["--status"], capture_output=True, text=True, encoding="utf-8", errors="replace")
    return "editor pid" in r.stdout


def write_png(path, size=4, height=None):
    """A size x size (or size x height) grey RGBA PNG, enough for Unity to import a texture."""
    height = height or size
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    rows = b"".join(b"\x00" + b"\x80\x80\x80\xff" * size for _ in range(height))
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, height, 8, 6, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(png)


def run_failed(label, r):
    return "%s exit %s\n%s" % (label, r.returncode, (r.stdout + r.stderr)[-2000:])


def check_edit_asset(base, tmp):
    # EditAsset on a native asset: the material's render queue, read back through MaterialExport.
    path = spec("edit_asset", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "Properties": {"m_CustomRenderQueue": 2460}}]}, tmp)
    r, res = call(base, ["EditAsset", "--args", '-spec="%s"' % path])
    if r.returncode != 0:
        return run_failed("EditAsset dry run", r)
    # The dry run's plan names each value it would change, before and after.
    if not any(p.get("Property") == "m_CustomRenderQueue" and p.get("After") == 2460 and p.get("Before") != 2460 for p in res.get("Plan") or []):
        return "the EditAsset dry run's plan has no render queue change to 2460: %s" % res.get("Plan")
    if export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue") == 2460:
        return "the EditAsset dry run saved the render queue"
    r, _ = call(base, ["EditAsset", "--args", '-spec="%s" -apply' % path])
    if r.returncode != 0:
        return run_failed("EditAsset -apply", r)
    queue = export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue")
    if queue != 2460:
        return "after EditAsset -apply the render queue is %s, expected 2460" % queue
    return None


def check_no_op_edit(base, tmp):
    # An -apply whose values are already there must leave the files alone, bytes and modification time, or every
    # rerun of a spec rewrites the project and shows up in version control.
    mass = ((component(crate(), "Crate", "Rigidbody") or {}).get("Properties") or {}).get("m_Mass")
    queue = export_of("MaterialExport", base, ROOT + "/Red.mat").get("RenderQueue")
    runs = [
        ("EditPrefab", ROOT + "/Crate.prefab", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": [
            {"Op": "Set", "Path": "Crate", "Component": "Rigidbody", "Properties": {"m_Mass": mass}}]}]}),
        ("EditAsset", ROOT + "/Red.mat", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "Properties": {"m_CustomRenderQueue": queue}}]}),
    ]
    for run, asset, data in runs:
        path = os.path.join(project_of(base), *asset.split("/"))
        before = (open(path, "rb").read(), os.path.getmtime(path))
        problem = expect(base, run + " with no change -apply", [run, "--args", '-spec="%s" -apply' % spec("noop", data, tmp)], 0)
        if problem:
            return problem
        if (open(path, "rb").read(), os.path.getmtime(path)) != before:
            return "%s -apply with the values already there rewrote %s" % (run, asset)
    return None


def texture_type(base, texture):
    return export_of("ImporterExport", base, texture).get("Summary", {}).get("TextureType")


def check_importer(base, tmp):
    # ImporterExport, AuditTexture and EditImporter on a texture the test writes itself, named like a normal map so
    # the audit reports T1 and writes the fix. A new file is only imported when Unity starts, or when an editor with
    # focus refreshes, so fresh_host restarts the host or refreshes the editor.
    texture = ROOT + "/Rock_n.png"
    write_png(os.path.join(project_of(base), *texture.split("/")))
    problem = fresh_host(base)
    if problem:
        return problem
    kind = texture_type(base, texture)
    if kind != "Default":
        return "a fresh texture exports TextureType %s, expected Default" % kind
    code, report, fix = audit(base, "AuditTexture", ROOT)
    if code != 3 or not issues(report, "T1", texture) or not fix:
        return "AuditTexture exit %s did not report T1 on Rock_n.png with a fix spec: %s" % (code, report.get("Counts"))
    r, res = call(base, ["EditImporter", "--args", '-spec="%s"' % fix])
    if r.returncode != 0:
        return run_failed("EditImporter dry run", r)
    want = {"Target": texture, "Property": "Texture.TextureType", "Before": "Default", "After": "NormalMap"}
    if not any(all(p.get(k) == v for k, v in want.items()) for p in res.get("Plan") or []):
        return "the EditImporter dry run did not plan TextureType Default -> NormalMap: %s" % res.get("Plan")
    if texture_type(base, texture) != "Default":
        return "the EditImporter dry run changed the import settings"
    r, res = call(base, ["EditImporter", "--args", '-spec="%s" -apply' % fix])
    if r.returncode != 0:
        return run_failed("EditImporter -apply", r)
    kind = texture_type(base, texture)
    if kind != "NormalMap":
        return "after EditImporter -apply the texture is %s, expected NormalMap" % kind
    _, report, _ = audit(base, "AuditTexture", ROOT)
    if issues(report, "T1", texture):
        return "AuditTexture still reports T1 after the fix"

    # The journal keeps only the .meta, a rerun leaves the texture alone, and the undo restores the old settings.
    run_id = journal_of(res)
    folder = os.path.join(project_of(base), "Library", "DotAsset", "Journal", run_id or "?")
    try:
        with open(os.path.join(folder, "journal.json"), encoding="utf-8") as f:
            entry = [e for e in json.load(f)["Entries"] if e["Path"] == texture]
    except (OSError, ValueError) as e:
        return "no journal for the EditImporter run %s: %s" % (run_id, e)
    if not entry or not entry[0].get("MetaOnly") or os.path.exists(os.path.join(folder, entry[0]["Backup"])) \
            or not os.path.exists(os.path.join(folder, entry[0]["Backup"] + ".meta")):
        return "the EditImporter journal does not keep the .meta alone: %s" % entry
    meta = os.path.join(project_of(base), *(texture + ".meta").split("/"))
    stamp = os.path.getmtime(meta)
    r, res = call(base, ["EditImporter", "--args", '-spec="%s" -apply' % fix])
    if r.returncode != 0 or "already has these settings" not in "\n".join(res.get("Lines") or []) or journal_of(res) \
            or os.path.getmtime(meta) != stamp:
        return "an EditImporter rerun with nothing to change wrote the texture again, exit %s, journal %s" % (
            r.returncode, journal_of(res))
    problem = expect(base, "UndoRun of EditImporter", ["UndoRun", "--args", "-run=%s -apply" % run_id], 0)
    if problem:
        return problem
    kind = texture_type(base, texture)
    if kind != "Default":
        return "after undoing EditImporter the texture is %s, expected Default" % kind
    return resave_journals_meta(base, texture)


def check_sprite_sheet(base, tmp):
    # A sheet sliced, a sprite of it in a prefab, the image grown by a row by another program and sliced again after a
    # real refresh: the prefab still names the same sprite.
    sheet = ROOT + "/Walk.png"
    prefab = ROOT + "/Walker.prefab"
    image = os.path.join(project_of(base), *sheet.split("/"))
    path = spec("sprite_sheet", {"Targets": [{"AssetPath": sheet, "Texture": {
        "TextureType": "Sprite", "SpriteMode": "Multiple",
        "Sprites": {"Grid": {"CellSize": [32, 32]}, "Name": "walk_{0}", "Pivot": [0.5, 0]}}}]}, tmp)

    def slice_sheet(height, names):
        write_png(image, 64, height)
        problem = fresh_host(base) or expect(base, "EditImporter -apply", ["EditImporter", "--args", '-spec="%s" -apply' % path], 0)
        if problem:
            return problem
        got = [s["Name"] for s in export_of("ImporterExport", base, sheet).get("Summary", {}).get("Sprites") or []]
        return None if got == names else "a sheet of 64 x %d has the sprites %s, expected %s" % (height, got, names)

    def shown():
        renderer = component(export_of("PrefabExport", base, prefab), "Walker", "SpriteRenderer") or {}
        return (renderer.get("Properties") or {}).get("m_Sprite")

    problem = slice_sheet(64, ["walk_%d" % i for i in range(4)])
    if problem:
        return problem
    create = spec("walker", {"Assets": [{"Kind": "Prefab", "Path": prefab, "Root": "Walker", "Components": [
        {"Type": "SpriteRenderer", "Properties": {"m_Sprite": {"Asset": sheet, "Sub": "walk_1"}}}]}]}, tmp)
    problem = expect(base, "CreateAsset Walker.prefab", ["CreateAsset", "--args", '-spec="%s"' % create], 0)
    if problem:
        return problem

    def text():
        with open(os.path.join(project_of(base), *prefab.split("/")), "rb") as f:
            return f.read()

    before, saved = shown(), text()
    if "walk_1" not in json.dumps(before):
        return "the prefab shows %s, expected walk_1" % before
    problem = slice_sheet(96, ["walk_%d" % i for i in range(6)])
    if problem:
        return problem
    if shown() != before or text() != saved:
        return "after slicing again the prefab shows %s, expected %s" % (shown(), before)
    return None


def resave_journals_meta(base, texture):
    # A resave writes only the .meta of an imported texture and with -metaonly, so its journal copies only the .meta.
    # A native material, prefab or scene resaved in full still gets its whole file copied.
    mat = ROOT + "/Materials/Blue.mat"
    native = [mat, ROOT + "/Crate.prefab", ROOT + "/Smoke.unity"]

    def disk(asset):
        with open(os.path.join(project_of(base), *asset.split("/")), "rb") as f:
            return f.read()

    def resave(assets, args):
        r, res = call(base, ["ResaveAsset", ",".join(assets), "--args", args])
        run_id = journal_of(res)
        folder = os.path.join(project_of(base), "Library", "DotAsset", "Journal", run_id or "?")
        try:
            with open(os.path.join(folder, "journal.json"), encoding="utf-8") as f:
                entries = {e["Path"]: e for e in json.load(f)["Entries"]}
        except (OSError, ValueError) as e:
            return "ResaveAsset %s exit %s, no journal %s: %s" % (args, r.returncode, run_id, e), None, None
        if r.returncode != 0:
            return run_failed("ResaveAsset " + args, r), None, None
        return None, folder, entries

    def kept(folder, entry, whole):
        return entry is not None and bool(entry.get("MetaOnly")) != whole \
            and os.path.exists(os.path.join(folder, entry["Backup"])) == whole \
            and os.path.exists(os.path.join(folder, entry["Backup"] + ".meta"))

    source = disk(texture)
    problem, folder, entries = resave([texture] + native, "-apply")
    if problem:
        return problem
    if not kept(folder, entries.get(texture), False):
        return "the ResaveAsset journal copies more than the texture's .meta: %s" % entries.get(texture)
    for asset in native:
        if not kept(folder, entries.get(asset), True):
            return "the ResaveAsset journal does not copy the whole %s: %s" % (asset, entries.get(asset))
    if disk(texture) != source:
        return "ResaveAsset changed the texture file itself"
    source = disk(mat)
    problem, folder, entries = resave([mat], "-metaonly -apply")
    if problem:
        return problem
    if not kept(folder, entries.get(mat), False):
        return "the ResaveAsset -metaonly journal copies more than the material's .meta: %s" % entries.get(mat)
    if disk(mat) != source:
        return "ResaveAsset -metaonly changed the material file itself"
    return None


def main():
    sys.stdout.reconfigure(errors="replace")  # a name in the output may not exist in the console's code page
    p = argparse.ArgumentParser()
    p.add_argument("--project")
    p.add_argument("--unity")
    p.add_argument("--keep", action="store_true", help="leave Assets/DotAssetSmoke in place")
    p.add_argument("--clean", action="store_true", help="delete a leftover Assets/DotAssetSmoke before starting")
    p.add_argument("--timeout", type=int, default=1200, help="per step, headless starts of a big project are slow (default 1200)")
    p.add_argument("--keep-going", action="store_true",
                   help="run every step after a failure too. Later steps build on earlier ones, so they mostly fail along")
    p.add_argument("--only", metavar="NAMES",
                   help="comma-separated parts of step names, e.g. \"edit asset,delete\": runs create and the matching "
                        "steps in their usual order. A step that builds on an earlier one needs that one named too. "
                        "--only list prints the step names")
    args = p.parse_args()
    if args.only is not None and args.only.strip() == "list":
        for name, _, _ in steps_of(None):
            print(name)
        return 0
    if not args.project:
        p.error("--project is required")
    args.project = os.path.abspath(args.project)
    if not os.path.isdir(os.path.join(args.project, "Assets")):
        print("%s is not a Unity project (no Assets folder)" % args.project)
        return 2
    tmp = tempfile.mkdtemp(prefix="dotasset_smoke_")
    try:
        return run(args, tmp)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def run(args, tmp):

    create = spec("create", {"Assets": [
        {"Kind": "Folder", "Path": ROOT},
        {"Kind": "Material", "Path": ROOT + "/Red.mat", "Properties": {}},
        {"Kind": "Prefab", "Path": ROOT + "/Crate.prefab", "Root": "Crate",
         "Components": ["BoxCollider", {"Type": "Rigidbody", "Properties": {"m_Mass": 5}}],
         "Ops": [{"Op": "AddGameObject", "Parent": "Crate", "Name": "Mesh", "Components": ["MeshFilter", "MeshRenderer"]},
                 {"Op": "Set", "Path": "Crate/Mesh", "Component": "MeshRenderer", "Properties": {"m_Materials": [ROOT + "/Red.mat"]}}]},
        {"Kind": "PrefabVariant", "Path": ROOT + "/HeavyCrate.prefab", "Base": ROOT + "/Crate.prefab",
         "Ops": [{"Op": "Set", "Path": "HeavyCrate", "Component": "Rigidbody", "Properties": {"m_Mass": 50}}]},
        {"Kind": "AnimatorController", "Path": ROOT + "/Door.controller",
         "Ops": [{"Op": "AddParameter", "Name": "Open", "Type": "Bool"},
                 {"Op": "AddState", "Path": "Closed", "Default": True},
                 {"Op": "AddState", "Path": "Opened"},
                 {"Op": "AddTransition", "From": "Closed", "To": "Opened", "Conditions": [{"Parameter": "Open", "Mode": "If"}]}]},
        {"Kind": "Scene", "Path": ROOT + "/Smoke.unity",
         "Ops": [{"Op": "AddPrefabInstance", "Prefab": ROOT + "/Crate.prefab", "Name": "Crate"}]},
    ]}, tmp)
    edit_prefab = spec("edit_prefab", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": [
        {"Op": "AddGameObject", "Parent": "Crate", "Name": "Lid"},
        {"Op": "Set", "Path": "Crate/Lid", "Component": "Transform", "Properties": {"m_LocalPosition": [0, 1, 0]}},
        {"Op": "RemoveComponent", "Path": "Crate", "Type": "BoxCollider"}]}]}, tmp)
    bad_prefab = spec("bad_prefab", {"Targets": [{"AssetPath": ROOT + "/Crate.prefab", "Ops": [
        {"Op": "Rename", "Path": "Crate/DoesNotExist", "NewName": "X"}]}]}, tmp)
    edit_scene = spec("edit_scene", {"Targets": [{"AssetPath": ROOT + "/Smoke.unity", "Ops": [
        {"Op": "AddGameObject", "Name": "Light", "Components": [{"Type": "Light", "Properties": {"m_Intensity": 2}}]},
        {"Op": "Set", "Path": "Crate", "Component": "Rigidbody", "Properties": {"m_Mass": 9}}]}]}, tmp)
    edit_mat = spec("edit_mat", {"Targets": [{"AssetPath": ROOT + "/Red.mat", "RenderQueue": 2450, "EnableInstancing": True}]}, tmp)
    edit_anim = spec("edit_anim", {"Targets": [{"AssetPath": ROOT + "/Door.controller", "Ops": [
        {"Op": "AddTransition", "From": "Opened", "To": "Closed", "Conditions": [{"Parameter": "Open", "Mode": "IfNot"}]},
        {"Op": "RenameParameter", "Name": "Open", "NewName": "IsOpen"}]}]}, tmp)

    SPECS.update(create=create, edit_prefab=edit_prefab, bad_prefab=bad_prefab, edit_scene=edit_scene,
                 edit_mat=edit_mat, edit_anim=edit_anim)

    steps = steps_of(SPECS)
    if args.only is not None:
        wanted = [w.strip().lower() for w in args.only.split(",") if w.strip()]
        unmatched = [w for w in wanted if not any(w in name.lower() for name, _, _ in steps)]
        if not wanted or unmatched:
            print("--only: no step matches %s. --only list prints the step names" % ", ".join(unmatched or ["nothing"]))
            return 2
        steps = [s for s in steps if s[0] == "create" or any(w in s[0].lower() for w in wanted)]

    base =[sys.executable, WRAPPER, "--project", args.project, "--quiet", "--timeout", str(args.timeout)]
    if args.unity:
        base += ["--unity", args.unity]
    BASE.extend(base)
    started = time.time()
    print("DotAsset smoke test: %s, %s, Unity %s" % (
        args.project, "editor open (queue route)" if editor_open(base) else "editor closed (headless route)",
        unity_version(args.project)), flush=True)

    # The steps assume a fresh folder: a second run on leftovers adds a second Lid and finds Red.mat gone.
    if os.path.isdir(os.path.join(args.project, *ROOT.split("/"))):
        if not args.clean:
            print("%s already exists, from a --keep or interrupted run. Delete it, or rerun with --clean" % ROOT)
            return 2
        problem = check_cleanup(base, tmp)
        print("%-4s %-28s" % ("FAIL" if problem else "ok", "clean leftovers"), flush=True)
        if problem:
            print(indent(problem))
            return 1

    install_helper(args.project)
    outside_before = outside_state(args.project)
    failed, skipped, not_run = 0, 0, 0
    # Headless route: a warm --serve host takes most steps, the COLD ones still launch Unity per run.
    headless = not editor_open(base)
    hosted = HOSTED
    try:
        for name, argv, expected in steps:
            if failed and not args.keep_going:
                not_run += 1
                continue
            if headless:
                problem = host(base, hosted, name not in COLD)
                if problem:
                    failed += 1
                    print("%-4s %-28s\n%s" % ("FAIL", "warm host for " + name, indent(problem)), flush=True)
                    continue
            t0 = time.time()
            problem = run_step(base, tmp, argv, expected)
            took = "%5.1fs" % (time.time() - t0)
            if problem and problem.startswith("skip:"):
                skipped += 1
                print("%-4s %-28s %s  %s" % ("skip", name, took, problem[len("skip:"):].strip()), flush=True)
                continue
            failed += 1 if problem else 0
            print("%-4s %-28s %s" % ("FAIL" if problem else "ok", name, took), flush=True)
            if problem:
                print(indent(problem))
    except KeyboardInterrupt:
        print("interrupted, cleaning up. If this is interrupted too, rerun with --clean to remove %s" % ROOT, flush=True)
        return 130
    finally:
        # Whatever happened above, the project gets its folder back unless --keep asked otherwise.
        if not args.keep and os.path.isdir(os.path.join(args.project, *ROOT.split("/"))):
            problem = check_cleanup(base, tmp)
            print("%-4s %-28s" % ("FAIL" if problem else "ok", "cleanup"), flush=True)
            if problem:
                failed += 1
                print(indent(problem))
        if hosted[0]:
            problem = host(base, hosted, False)
            print("%-4s %-28s" % ("FAIL" if problem else "ok", "warm host quits"), flush=True)
            if problem:
                failed += 1
                print(indent(problem))

    # The package promises to write only its targets. Anything else under Assets/, ProjectSettings/ or Packages/ that
    # changed is a leak.
    leaks = outside_changes(outside_before, outside_state(args.project))
    print("%-4s %-28s" % ("FAIL" if leaks else "ok", "nothing else in the project"), flush=True)
    if leaks:
        failed += 1
        print(indent(leaks))

    # Every run that wrote with -apply must keep a journal at least once in the whole test, or UndoRun cannot undo it.
    # Once, not every time: an -apply that finds nothing to change keeps none.
    unjournaled = sorted(n for n, kept in JOURNALED.items() if not kept)
    print("%-4s %-28s %d run(s)" % ("FAIL" if unjournaled else "ok", "every -apply run journaled", len(JOURNALED)), flush=True)
    if unjournaled:
        failed += 1
        print(indent("no journal from: " + ", ".join(unjournaled)))

    # Every headless run leaves a Unity log. The wrapper deletes it, or lists it while Unity's licensing client still
    # holds it, and the smoke test does the same for failures it expected. A log that is neither piles up for good.
    stray = stray_logs(args.project, started)
    print("%-4s %-28s" % ("FAIL" if stray else "ok", "no Unity logs left behind"), flush=True)
    if stray:
        failed += 1
        print(indent("\n".join(stray)))
    capped = over_cap(args.project, started)
    print("%-4s %-28s" % ("FAIL" if capped else "ok", "exports and reports capped"), flush=True)
    if capped:
        failed += 1
        print(indent("\n".join(capped)))

    summary = "all steps passed" if not failed else "%d step(s) failed" % failed
    if not_run:
        summary += ", %d not run after the first failure (--keep-going runs them)" % not_run
    if skipped:
        summary += ", %d skipped" % skipped
    print("%s in %.0fs" % (summary, time.time() - started))
    return 1 if failed else 0


# A step needs smoke only for what one process cannot show: "routes", "editor open", "real import", "file held",
# "restart", "outside process". Any other check is an EditMode test.
NEEDS = {
    # "step name": "reason: one sentence",
    "files on disk, next run": "restart: the script compiles and reloads the domain while the task waits in the queue.",
    "script that does not compile": "restart: a real compile fails, no reload follows, and the fix reloads the domain.",
    "open scene changed on disk": "editor open: only the editor's window shows the modal dialog a refresh must not cause.",
    "unity cli: list, run, batch": "outside process: the Unity CLI calls the adapter in the editor or the warm host.",
    "duplicate in the open scene": "editor open: 2022.3 duplicates through the editor's Selection, on a loaded scene.",
    "sprite sheet: slice again": "real import: another program grows the image, and Unity finds it by a refresh.",
    "native asset on a collider": "real import: the physics material is written by one Unity and loaded from disk by another.",
    "shader export by name": "routes: a quoted -shader value travels the batch command line and the task queue.",
    "project settings, restart": "restart: Unity could write its old settings back when it closes, or not load the new ones.",
    "bad op fails": "routes: the exit code of a failed run, from a Unity started for it alone.",
    "migrate apply": "routes: the one Migrate run that writes in a Unity started for it alone.",
}
# The steps from before this rule. It only shrinks: a task that touches one moves the check into an EditMode test and
# deletes the step, or moves the name to NEEDS.
OLDER = frozenset([
    "catalog: every run, this repo", "create", "create wrote the assets", "create again skips", "prefab export",
    "scene export", "material export", "controller export", "asset export", "reference export", "type catalog",
    "unknown arg refused", "bad number refused", "edit prefab dry", "dry run left it unchanged", "edit prefab apply",
    "Unity changed it, saves nothing", "array ops", "particle system",
    "export round trip", "edit scene dry and apply", "edit the open scene", "missing script, open scene",
    "settle: edit, reload", "edit material dry and apply", "edit asset dry and apply",
    "no change, no write", "edit controller dry, apply", "exports leave assets as is", "-outdir and -report",
    "odd paths: spaces, ü", "read-only package refused", "duplicate", "dry run writes refused",
    "undeclared Import refused", "unsaved changes kept", "remap dry and apply", "move keeps references",
    "resave keeps content", "delete, refused if used", "delete refuses project-named", "audit missing refs clean",
    "audit missing refs seeded", "audit material and fix", "missing script, audit, fix", "texture audit, export, fix",
    "rename shader property", "rebind animation", "remap script by guid", "rename field", "serialize reference type",
    "journal, undo, -atomic", "rollback blocked by an open scene", "expired task refused",
    "editor states: pause, compile, play", "animation clip: create, edit", "timeline export",
    "model meshes, mesh audit", "audio audit", "unused assets, audit and delete",
])


def steps_of(specs):
    """The steps in order: (name, wrapper argv or check function, expected exit code). specs is None for names only."""
    create = specs["create"] if specs else ""
    edit_prefab = specs["edit_prefab"] if specs else ""
    bad_prefab = specs["bad_prefab"] if specs else ""
    # Steps that change assets read the result back through an export, the exit code alone is not enough.
    return [
        ("catalog: every run, this repo", check_catalog, None),
        ("create", ["CreateAsset", "--args", '-spec="%s"' % create], 0),
        ("create wrote the assets", check_create, None),
        ("create again skips", check_create_again, None),
        ("prefab export", ["PrefabExport", ROOT], 0),
        ("scene export", ["SceneExport", ROOT + "/Smoke.unity"], 0),
        ("material export", ["MaterialExport", ROOT + "/Red.mat"], 0),
        ("controller export", ["AnimatorControllerExport", ROOT + "/Door.controller"], 0),
        ("asset export", ["AssetExport", ROOT + "/Red.mat"], 0),
        ("reference export", check_reference_export, None),
        ("type catalog", check_type_catalog, None),
        ("unknown arg refused", ["EditPrefab", "--args", '-spec="%s" -aply' % edit_prefab], 2),
        ("bad number refused", ["MaterialExport", ROOT + "/Red.mat", "--args", "-maxarray=lots"], 2),
        ("edit prefab dry", ["EditPrefab", "--args", '-spec="%s"' % edit_prefab], 0),
        ("dry run left it unchanged", check_dry_run_left_prefab, None),
        ("edit prefab apply", check_edit_prefab, None),
        ("bad op fails", ["EditPrefab", "--args", '-spec="%s" -apply' % bad_prefab], 1),
        ("migrate apply", check_cold_migrate, None),
        ("Unity changed it, saves nothing", check_read_back, None),
        ("array ops", check_array_ops, None),
        ("particle system", check_particles, None),
        ("export round trip", check_round_trip, None),
        ("edit scene dry and apply", check_edit_scene, None),
        ("edit the open scene", check_open_scene_edit, None),
        ("missing script, open scene", check_open_scene_missing_script, None),
        ("duplicate in the open scene", check_open_scene_duplicate, None),
        ("settle: edit, reload", check_settle, None),
        ("files on disk, next run", check_files_on_disk, None),
        ("script that does not compile", check_compile_error, None),
        ("open scene changed on disk", check_open_scene_changed, None),
        ("edit material dry and apply", check_edit_material, None),
        ("unity cli: list, run, batch", check_unity_cli, None),
        ("edit asset dry and apply", check_edit_asset, None),
        ("no change, no write", check_no_op_edit, None),
        ("project settings, restart", check_project_settings, None),
        ("edit controller dry, apply", check_edit_controller, None),
        ("exports leave assets as is", check_exports_read_only, None),
        ("-outdir and -report", check_output_options, None),
        ("odd paths: spaces, ü", check_odd_paths, None),
        ("read-only package refused", check_read_only_package, None),
        ("duplicate", check_duplicate, None),
        ("dry run writes refused", check_dry_run_writes, None),
        ("undeclared Import refused", check_undeclared_import, None),
        ("unsaved changes kept", check_unsaved_kept, None),
        ("remap dry and apply", check_remap, None),
        ("move keeps references", check_move, None),
        ("resave keeps content", check_resave, None),
        ("delete, refused if used", check_delete, None),
        ("delete refuses project-named", check_project_named, None),
        ("audit missing refs clean", ["AuditMissingReference", ROOT], 0),
        ("audit missing refs seeded", check_audit_missing_reference, None),
        ("audit material and fix", check_audit_material, None),
        ("missing script, audit, fix", check_missing_script, None),
        ("texture audit, export, fix", check_importer, None),
        ("sprite sheet: slice again", check_sprite_sheet, None),
        ("rename shader property", check_rename_shader_property, None),
        ("rebind animation", check_rebind_animation, None),
        ("remap script by guid", check_remap_script, None),
        ("rename field", check_rename_field, None),
        ("serialize reference type", check_serialize_reference_type, None),
        ("journal, undo, -atomic", check_journal_undo, None),
        ("rollback blocked by an open scene", check_rollback_blocked, None),
        ("expired task refused", check_expired_task, None),
        ("editor states: pause, compile, play", check_editor_states, None),
        ("animation clip: create, edit", check_animation_clip, None),
        ("timeline export", check_timeline, None),
        ("model meshes, mesh audit", check_audit_mesh, None),
        ("audio audit", check_audit_audio, None),
        ("native asset on a collider", check_native_material, None),
        ("shader export by name", check_shader_by_name, None),
        ("unused assets, audit and delete", check_unused_asset, None),
    ]


# Headless steps that launch Unity per run even with a warm host, so the batch route stays tested: create, an
# export, an edit with -apply, a failing run and a Migrate run with -apply. Steps that write files restart the host
# instead (fresh_host).
COLD = ("catalog: every run, this repo", "create", "prefab export", "edit prefab apply", "bad op fails", "migrate apply")


HOSTED = [False]


def fresh_host(base):
    """Restarts the warm host after a step wrote files to disk, Unity imports and compiles them when it starts.
    Without a host the next call launches Unity anyway. With the editor open, the smoke helper refreshes it and
    waits until the scripts under ROOT have compiled. A problem, a skip, or None."""
    if editor_open(base):
        r, _ = call(base, ["SmokeRefresh"])
        if r.returncode == 2 and "unknown run 'SmokeRefresh'" in r.stdout + r.stderr:
            return "skip: the smoke helper compiles at the next Unity start, the headless run starts one"
        if r.returncode != 0:
            return run_failed("SmokeRefresh", r)
        # A compile starts a frame or more after the refresh, and each check waits in the queue while it runs.
        deadline = time.time() + 120
        while True:
            r, _ = call(base, ["SmokeRefresh", "--args", "-check -folder=" + ROOT])
            if r.returncode == 0:
                return None
            if time.time() > deadline:
                return run_failed("SmokeRefresh -check, scripts still not compiled after 120 s", r)
            time.sleep(1)
    if not HOSTED[0]:
        return None
    return host(base, HOSTED, False) or host(base, HOSTED, True)


def host(base, hosted, want):
    """Starts (--serve) or stops (--quit) the warm headless host so it matches want. A problem or None."""
    if hosted[0] == want:
        return None
    r = subprocess.run(base + (["--serve"] if want else ["--quit"]), capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        return run_failed("--serve" if want else "--quit", r)
    hosted[0] = want
    if not want:
        # Only a real host shows whether Unity's search index stayed off, see HostSearchIndex.cs.
        with open(os.path.join(project_of(base), "Library", "DotAsset", "Queue", "batch", "serve.unity.log"), encoding="utf-8", errors="replace") as f:
            if "Start Indexing on Editor startup" in f.read():
                return "Unity started its search index in the host, a script reload can hang on it"
    return None


def run_step(base, tmp, argv, expected):
    """One step: a check function, or a wrapper call with its expected exit code (None: 0 or 3). A problem or None."""
    if callable(argv):
        try:
            return argv(base, tmp)
        except Exception as e:  # a failed export inside the check, or an export shaped unlike the check expects
            return "%s: %s" % (type(e).__name__, e)
    r = subprocess.run(base + argv, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if expected is None and r.returncode in (0, 3) or r.returncode == expected:
        if r.returncode not in (0, 3):
            drop_kept_log(r)
        return None
    return "exit %s, expected %s\n%s" % (r.returncode, "0 or 3" if expected is None else expected, (r.stdout + r.stderr).strip())


SMOKE_PACKAGE = "Packages/com.alexmah.dotasset.smoke"  # install_helper's embedded package, Unity adds its .meta files
OUTSIDE_SKIP = {SMOKE_PACKAGE, "Packages/packages-lock.json"}  # the lock file is Unity's to rewrite


def outside_state(project):
    """Every file the run must not touch: under Assets/ except the smoke folder by size and modification time, cheap
    enough for a big project, and under ProjectSettings/ and Packages/ by content, since Unity rewrites some of those
    with the same bytes. Any write that leaks out of the smoke folder changes one of them."""
    skip = {os.path.normcase(os.path.join(project, *p.split("/"))) for p in OUTSIDE_SKIP | {ROOT, ROOT + ".meta"}}
    state = {}
    for top, by_content in (("Assets", False), ("ProjectSettings", True), ("Packages", True)):
        for folder, dirs, names in os.walk(os.path.join(project, top)):
            dirs[:] = [d for d in dirs if os.path.normcase(os.path.join(folder, d)) not in skip]
            for n in names:
                path = os.path.join(folder, n)
                if os.path.normcase(path) in skip:
                    continue
                try:
                    if by_content:
                        with open(path, "rb") as f:
                            value = hashlib.sha1(f.read()).hexdigest()
                    else:
                        st = os.stat(path)
                        value = (st.st_size, st.st_mtime_ns)
                except OSError:
                    continue
                state[os.path.relpath(path, project).replace("\\", "/")] = value
    return state


def outside_changes(before, after):
    added = sorted(set(after) - set(before))
    removed = sorted(set(before) - set(after))
    changed = sorted(k for k in set(before) & set(after) if before[k] != after[k])
    lines = ["%s %s" % (what, p) for what, paths in (("added", added), ("removed", removed), ("changed", changed)) for p in paths]
    return "\n".join(lines[:20] + (["... %d more" % (len(lines) - 20)] if len(lines) > 20 else []))


KEEP_EXPORTS, KEEP_REPORTS = 10, 20  # DotAssetPaths.KeepExportsPerAsset, KeepReportsPerAudit


def over_cap(project, since):
    """Exports and audit reports beyond what DotAssetPaths keeps, for what this run wrote (pruning happens when an
    asset is exported again, older leftovers of other assets are not this run's). The run exports Crate.prefab about
    20 times, so pruning that stopped working shows up here."""
    stamped = re.compile(r"^(.*)_\d{8}-\d{6}(-\d+)?\.json$")
    problems = []
    for folder, keep in ((os.path.join(project, "Library", "DotAsset", "Export", *ROOT.split("/")), KEEP_EXPORTS),
                         (os.path.join(project, "Library", "DotAsset", "Audit"), KEEP_REPORTS)):
        counts, fresh = {}, set()
        for name in os.listdir(folder) if os.path.isdir(folder) else []:
            m = stamped.match(name)
            if m:
                counts[m.group(1)] = counts.get(m.group(1), 0) + 1
                if os.path.getmtime(os.path.join(folder, name)) >= since:
                    fresh.add(m.group(1))
        problems += ["%s: %d files, keeps %d" % (stem, n, keep) for stem, n in sorted(counts.items()) if n > keep and stem in fresh]
    return problems


def stray_logs(project, since):
    batch = os.path.join(project, "Library", "DotAsset", "Queue", "batch")
    try:
        with open(os.path.join(batch, "logs-to-delete.txt"), encoding="utf-8") as f:
            listed = {n.strip() for n in f}
    except OSError:
        listed = set()
    try:
        names = os.listdir(batch)
    except OSError:
        return []
    # serve.unity.log is the warm host's, overwritten by the next --serve, so it never piles up.
    return sorted(n for n in names if n.endswith(".unity.log") and n not in listed and n != "serve.unity.log"
                  and os.path.getmtime(os.path.join(batch, n)) >= since)


def indent(problem):
    return "\n".join("     " + l for l in problem.strip().splitlines()[-25:])


def unity_version(project):
    try:
        with open(os.path.join(project, "ProjectSettings", "ProjectVersion.txt"), encoding="utf-8") as f:
            for line in f:
                if line.startswith("m_EditorVersion:"):
                    return line.split(":", 1)[1].strip()
    except OSError:
        pass
    return "?"


if __name__ == "__main__":
    sys.exit(main())
