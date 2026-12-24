"""What callers type and read, frozen in tests/frozen. A name that changed fails the test, named in the message.

BREAK: gone, another type, a new required argument. From 1.0.0 on only a major release may bring it.
ADDED: a new run, key, op or argument. Any release may bring it.

Both are approved the same way, so that every change is a line in the diff (a BREAK also needs --breaking):
    python tests/test_surface.py --update
    python tests/test_surface.py --update --project <test project>
The second also takes what the last EditMode run of the Frozen...Tests found in that project.

surface.json, read from the source here, no Unity needed: run names with their group, arguments and their defaults, the
keys, ops, kinds and words of a spec, audit rule ids, exit codes, plan Action values, wrapper options, environment
variables, line prefixes, MCP tools, Unity CLI commands.
api.json, read from the stable table of Own-Runs.md here. OwnRunTests compares the table with the code.
formats.json, from FrozenFormatTests in Unity: each key of the exports, reports, plans, results and journals with its
JSON type. The tests here only check that the source still writes these keys.
forms.json, from FrozenFormTests in Unity: how values, references and paths are written in a spec and read back.
journal/, for FrozenJournalTests in Unity: journals of older versions that UndoRun has to restore. Never regenerated.

NOT covered, so a change there goes unnoticed:
- which run a spec key belongs to beyond the source file that checks it, and whether an argument is still read
- a default that is no plain literal, and what a name means or does
- the members of Unity's own enums, only which enum a key takes
- the text of messages, hints and summaries, and file and folder locations (Library/DotAsset/...)
- commands a project adds in its own assemblies
"""

import argparse
import ast
import importlib.util
import json
import os
import re
import sys
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EDITOR = os.path.join(ROOT, "Package", "Editor")
WRAPPER = os.path.join(ROOT, "Package", "Scripts~", "dotasset.py")
FROZEN = os.path.join(ROOT, "tests", "frozen")
APPROVE = "python tests/test_surface.py --update"

# Categories whose value is a text that may grow at its end: one more choice, or an asset list taken now.
OPEN_ENDED = ("runs", "wrapper-options")

SPEC = importlib.util.spec_from_file_location("dotasset_surface", WRAPPER)
ops = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ops)

# Each category must hold at least this many names and these members. A reader that lost its source, because a helper
# was renamed, then fails instead of freezing an empty list.
REQUIRED = {
    "runs": (30, ["EditProjectSettings", "ShaderExport", "DuplicateAsset", "CreateAsset"]),
    "arguments": (60, ["AuditMaterial -dropkeywords", "ShaderExport -shader", "MoveAsset -spec"]),
    "common-arguments": (12, ["Export -outdir", "Edit -apply", "Audit -report"]),
    "argument-types": (2, ["switches", "integers"]),
    "spec-top-keys": (8, ["MoveAssetCommand Moves", "DuplicateAssetCommand Copies", "CreateAssetCommand Assets"]),
    "spec-keys": (20, ["MaterialWriter.Keys", "EditImporterCommand.TextureKeys", "SpriteSheet {Grid, Name, Pivot}",
                       "EditAnimatorControllerCommand {Mode, Parameter, Threshold}", "EditProjectSettingsCommand.TypedKeys"]),
    "kinds": (8, ["Native", "Material", "Scene"]),
    "ops": (30, ["HierarchyEditor Duplicate", "EditAnimationClipCommand SetCurve", "EditAnimatorControllerCommand AddState"]),
    "audit-rules": (15, ["M1"]),
    "exit-codes": (10, ["ExitCode IssuesFound", "wrapper EXIT_UNKNOWN", "group Migrate"]),
    "plan-actions": (8, ["op", "delete", "add to build", "rewrite"]),
    "wrapper-options": (20, ["--project", "--mcp", "--args", "run"]),
    "environment": (3, ["DOTASSET_PROJECT", "DOTASSET_UNITY", "DOTASSET_NO_QUEUE"]),
    "line-prefixes": (8, ["error:", "plan:", "missing output:", "[dotasset]"]),
    "mcp-tools": (2, ["dotasset_run", "dotasset_list"]),
    "unity-cli": (2, ["dotasset run", "dotasset list"]),
    "spec-reads": (100, ["Op", "Properties", "$type", "Guid", "Append"]),
    "defaults": (30, ["HierarchyEditor Active", "AuditTextureCommand -maxsize"]),
    "words": (10, ["ValueCodec WeightedMode", "TypeCatalogExportCommand -kind"]),
    "wrapper-report": (5, ["FormatVersion", "Outcome"]),
}

# These read the queue's own files, which only the package and its wrapper write.
QUEUE_FILES = ("HostRefresh", "TaskQueue")

# Allowed-key arguments that are not a list in themselves, with the category that reads what they stand for.
READ_ELSEWHERE = {
    ("AssetScan", "key"): "spec-top-keys",
    ("HierarchyEditor", "keys"): "ops",
    ("EditAnimationClipCommand", "keys"): "ops",
    ("EditAnimatorControllerCommand", "keys"): "ops",
    ("EditAnimatorControllerCommand", "allowed"): "the helper's own parameter",
    ("AssetScan", "allowed"): "the helper's own parameter",
    ("HierarchyEditor", "allowed"): "the helper's own parameter",
    ("CreateAssetCommand", "AllowedKeys(kind)"): "kinds",
    ("EditMaterialCommand", "allowed.ToArray()"): "spec-keys MaterialWriter.Keys, plus the literal beside the list",
    ("EditProjectSettingsCommand", "allowed"): "spec-keys EditProjectSettingsCommand.TypedKeys",
}

TOKEN = re.compile(r'@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])+\'|//[^\n]*|/\*.*?\*/', re.S)
LITERAL = re.compile(r'"((?:\\.|[^"\\\n])*)"')


class Unreadable(Exception):
    pass


def read(path):
    with open(path, encoding="utf-8-sig") as f:
        return f.read()


def sources():
    """Every C# file of the package without its comments, by file name without extension."""
    found = {}
    for folder, dirs, files in os.walk(EDITOR):
        dirs.sort()
        for name in sorted(files):
            if name.endswith(".cs"):
                text = read(os.path.join(folder, name))
                found[name[:-3]] = TOKEN.sub(lambda m: "" if m.group(0).startswith("/") else m.group(0), text)
    return found


def split(text, start):
    """The comma-separated parts inside the bracket that opens at text[start]."""
    depth, parts, last, i = 0, [], start + 1, start
    while i < len(text):
        m = TOKEN.match(text, i)
        if m:
            i = m.end()
            continue
        c = text[i]
        if c in "([{":
            depth += 1
        elif c in ")]}":
            depth -= 1
            if depth == 0:
                parts.append(text[last:i].strip())
                return [p for p in parts if p]
        elif c == "," and depth == 1:
            parts.append(text[last:i].strip())
            last = i + 1
        i += 1
    raise Unreadable("unbalanced bracket: " + text[start:start + 80])


def statement(text, start):
    """text from start up to the ; that ends the statement."""
    depth, i = 0, start
    while i < len(text):
        m = TOKEN.match(text, i)
        if m:
            i = m.end()
            continue
        if text[i] in "([{":
            depth += 1
        elif text[i] in ")]}":
            depth -= 1
        elif text[i] == ";" and depth <= 0:
            return text[start:i]
        i += 1
    raise Unreadable("no end of statement: " + text[start:start + 80])


def constants(src):
    """(file, name) of every string array field, with the expression that fills it."""
    found = {}
    for stem, text in src.items():
        for m in re.finditer(r"\bstatic\s+(?:readonly\s+)?string\[\]\s+(\w+)\s*=(?!>)", text):
            found[(stem, m.group(1))] = statement(text, m.end())
    return found


def strings(expr, stem, arrays):
    """The strings an array expression holds. Raises when any part of it cannot be followed."""
    expr = re.sub(r'[\w.]+\s*[=!]=\s*"[^"]*"\s*\?', "", expr)
    values = LITERAL.findall(expr)
    rest = LITERAL.sub("", expr)
    for m in re.finditer(r"(?:(\w+)\.)?\b([A-Za-z_]\w*)\b", rest):
        owner, name = m.group(1), m.group(2)
        key = (owner, name) if (owner, name) in arrays else (stem, name)
        if key in arrays:
            values += strings(arrays[key], key[0], arrays)
            if owner and key[0] != owner:
                values += strings(arrays[(stem, owner)], stem, arrays)
        elif owner and (stem, owner) in arrays and name in ("Concat", "ToArray"):
            values += strings(arrays[(stem, owner)], stem, arrays)
        elif name not in ("new", "string", "Concat", "ToArray", "With"):
            raise Unreadable("%s: cannot follow '%s' in %s" % (stem, name, expr.strip()))
    return values


def names(values):
    return sorted(set(values))


def run_surface(src, arrays, out):
    commands = 0
    for stem, text in src.items():
        for m in re.finditer(r"\bclass\s+(\w+)Command\s*:\s*DotAssetCommand\b", text):
            run = m.group(1)
            commands += 1
            if re.search(r"override\s+string\s+Name\b", text):
                raise Unreadable(stem + " overrides Name, the run name is no longer the class name")
            asset_list = re.search(r"TakesAssetList\s*\{\s*get\s*\{\s*return\s+false", text) is None
            out["runs"][run] = ops.resolve_group(run) + (", takes an asset list" if asset_list else "")
            if re.search(r"override\s+IEnumerable<string>\s+Arguments\b", text):
                got = re.search(r"IEnumerable<string>\s+Arguments\s*\{\s*get\s*\{\s*return\s+", text)
                if not got:
                    raise Unreadable(stem + ": the Arguments override is not 'get { return ...; }'")
                expr = statement(text, got.end()).replace("string[0]", "string")
                for argument in strings(expr, stem, arrays):
                    out["arguments"]["%s -%s" % (run, argument)] = True
    total = sum(len(re.findall(r":\s*DotAssetCommand\b", t)) for t in src.values())
    if total != commands:
        raise Unreadable("%d classes derive from DotAssetCommand, %d are named <Run>Command" % (total, commands))

    text = src["DotAssetCommand"]
    body = text[text.index("CommonArguments(CommandGroup group)"):]
    labels = []
    for m in re.finditer(r"case CommandGroup\.(\w+):|(default):|return new\[\]\s*(?=\{)", body):
        if m.group(1) or m.group(2):
            labels.append(m.group(1) or "Import")
            continue
        for argument in LITERAL.findall(statement(body, m.end())):
            for group in labels:
                out["common-arguments"]["%s -%s" % (group, argument)] = True
        labels = []
    out["argument-types"]["switches"] = names(strings(arrays[("RunArgs", "Switches")], "RunArgs", arrays))
    out["argument-types"]["integers"] = names(strings(arrays[("RunArgs", "Integers")], "RunArgs", arrays))


def spec_surface(src, arrays, out):
    blocks = {}
    for stem, text in src.items():
        for m in re.finditer(r"(?<![\w])(Spec\.CheckKeys|CheckKeys|UnknownKeys|(?<!\.)Keys)\(", text):
            if re.search(r"\b(bool|string)\s+$", text[:m.start()]):
                continue  # the helper's declaration
            args = split(text, m.end() - 1)
            call = m.group(1)
            if call == "Keys" and not re.search(r"\bbool\s+Keys\(JToken", text):
                continue  # not the key check, another method of that name
            allowed = args[3:] if call == "Spec.CheckKeys" else args[1:] if call == "UnknownKeys" else args[1:2]
            if not allowed:
                raise Unreadable("%s: %s without allowed keys" % (stem, call))
            expr = ", ".join(allowed)
            if (stem, expr) in READ_ELSEWHERE:
                continue
            values = names(strings(expr, stem, arrays))
            if re.match(r"^(\w+\.)?[A-Za-z_]\w*$", expr):
                owner, _, name = expr.rpartition(".")
                out["spec-keys"]["%s.%s" % (owner or stem, name)] = values
            else:
                label = "%s {%s}" % (stem, ", ".join(values))
                blocks[label] = blocks.get(label, 0) + 1

        for m in re.finditer(r"Dictionary<string,\s*string\[\]>\s+(\w+)\s*=\s*new\s+Dictionary<string,\s*string\[\]>\s*(?=\{)",
                             text):
            for entry in split(text, m.end()):
                pair = split(entry, 0)
                op = LITERAL.match(pair[0]).group(1)
                out["ops"]["%s %s" % (stem, op)] = names(strings(", ".join(pair[1:]), stem, arrays))

        for m in re.finditer(r"(?:Spec\.LoadTargets|MoveAssetCommand\.Pairs|(?<![\w.])Pairs)\(ctx\b", text):
            if re.search(r"\bbool\s+$", text[:m.start()]):
                continue
            args = split(text, text.index("(", m.start()))
            key = args[1] if len(args) > 1 else '"Targets"'
            if LITERAL.match(key):
                out["spec-top-keys"]["%s %s" % (stem, LITERAL.match(key).group(1))] = True
            elif key != "specKey":
                raise Unreadable("%s: the spec's top-level key is '%s'" % (stem, key))
        for m in re.finditer(r'UnknownKeys\(spec,\s*"(\w+)"\)', text):
            out["spec-top-keys"]["%s %s" % (stem, m.group(1))] = True
        for m in re.finditer(r'\.Rule\("(\w+)",', text):
            out["audit-rules"][m.group(1)] = stem
    out["spec-keys"].update(blocks)
    # Passed on through a local list (EditMaterial) and AddRange (CreateAsset), so read from where it is declared.
    out["spec-keys"]["MaterialWriter.Keys"] = names(strings(arrays[("MaterialWriter", "Keys")], "MaterialWriter", arrays))

    # A few fixed keys beside a table, which also says what file each key belongs to.
    text = src["EditProjectSettingsCommand"]
    fixed = re.search(r"\ballowed = new\[\] \{([^}]*)\}\.Concat\(TypedKeys\b", text)
    typed = re.findall(r'new TypedKey\("(\w+)"', text)
    if not fixed or not typed:
        raise Unreadable("EditProjectSettingsCommand: cannot find the keys of a target")
    out["spec-keys"]["EditProjectSettingsCommand.TypedKeys"] = names(LITERAL.findall(fixed.group(1)) + typed)

    text = src["CreateAssetCommand"]
    body = statement_block(text, text.index("static string[] AllowedKeys("))
    base = LITERAL.findall(re.search(r"new List<string>\s*\{(.*?)\}", body, re.S).group(1))
    labels = []
    for m in re.finditer(r'case "(\w+)":|keys\.AddRange(?=\()', body):
        if m.group(1):
            labels.append(m.group(1))
            continue
        keys = strings(", ".join(split(body, m.end())), "CreateAssetCommand", arrays)
        for kind in labels:
            out["kinds"][kind] = names(base + keys)
        labels = []
    # A Kind the run handles but AllowedKeys does not list still has the two base keys.
    for kind in re.findall(r'case "(\w+)":', text):
        out["kinds"].setdefault(kind, names(base))


def read_surface(src, out):
    """Keys that are read one by one, their defaults, and the enums whose names a key or argument takes."""
    literal = re.compile(r'^(?:"[^"]*"|-?[\d.]+f?|true|false)$')
    for stem, text in src.items():
        if stem in QUEUE_FILES:
            continue
        defaults = {}
        for m in re.finditer(r"\b(Json|Args|args)\.(Get|Has|Str|Bool|Int|Obj|Arr|LooseBool|LooseInt|GetInt|GetFloat|GetList)\(", text):
            parts = split(text, m.end() - 1)
            if m.group(1) != "Json":
                parts.insert(0, None)
            got = LITERAL.match(parts[1]) if len(parts) > 1 else None
            if not got:
                continue
            if m.group(1) == "Json":
                out["spec-reads"][got.group(1)] = True
            if len(parts) > 2 and literal.match(parts[2]):
                defaults.setdefault(("" if m.group(1) == "Json" else "-") + got.group(1), set()).add(parts[2].strip('"'))
        for key, values in defaults.items():
            out["defaults"]["%s %s" % (stem, key)] = ", ".join(sorted(values))
        for m in re.finditer(r"\bEnumNames\.TryParse\(", text):
            variable = split(text, m.end() - 1)[-1].split(" ")[-1]
            types = re.findall(r"^\s*([A-Z]\w*) %s;" % variable, text[:m.start()], re.M)
            if types and types[-1] != "T":
                out["words"]["%s %s" % (stem, types[-1])] = True
        for name in re.findall(r"\w*Enum<(\w\w+)>\(", text):
            out["words"]["%s %s" % (stem, name)] = True
        if 'Args.Get("kind"' in text:
            out["words"][stem + " -kind"] = names(re.findall(r'\bkind [!=]= "(\w+)"', text))


def statement_block(text, start):
    """The method from start to the brace that closes its body."""
    depth, i = 0, text.index("{", start)
    while i < len(text):
        m = TOKEN.match(text, i)
        if m:
            i = m.end()
            continue
        depth += {"{": 1, "}": -1}.get(text[i], 0)
        if depth == 0:
            return text[start:i + 1]
        i += 1
    raise Unreadable("unbalanced method: " + text[start:start + 80])


def plan_surface(src, out):
    for stem, text in src.items():
        found = []
        for m in re.finditer(r"\bPlanFile\(", text):
            if not re.search(r"\bvoid\s+$", text[:m.start()]):
                found.append(split(text, m.end() - 1)[0])
        found += re.findall(r'\["Action"\]\s*=(?!=)\s*([^,;}]+)', text)
        for expr in found:
            expr = expr.strip()
            if expr == "action" and stem == "RunContext":
                continue  # PlanFile's own parameter
            if re.match(r"^\w+$", expr):
                made = re.search(r"\bstring\s+%s\s*=\s*" % expr, text)
                if not made:
                    raise Unreadable("%s: cannot find where the plan action '%s' is made" % (stem, expr))
                expr = statement(text, made.end())
            values = LITERAL.findall(re.sub(r'[=!]=\s*"[^"]*"', "", expr))
            if not values:
                raise Unreadable("%s: plan action '%s' holds no literal" % (stem, expr))
            for value in values:
                out["plan-actions"][value] = True


class Built(Exception):
    def __init__(self, parser):
        Exception.__init__(self)
        self.parser = parser


def wrapper_parser():
    """The wrapper's argparse parser, taken just before it would parse."""
    def stop(parser, *args, **kwargs):
        raise Built(parser)
    original = argparse.ArgumentParser.parse_known_args
    argparse.ArgumentParser.parse_known_args = stop
    try:
        ops.run_command_line([])
    except Built as built:
        return built.parser
    finally:
        argparse.ArgumentParser.parse_known_args = original
    raise Unreadable("run_command_line no longer parses with parse_known_args")


def wrapper_surface(src, out):
    for action in wrapper_parser()._actions:
        if isinstance(action, argparse._HelpAction):
            continue
        takes = "switch" if action.nargs == 0 else "value"
        if action.type is not None:
            takes += " (%s)" % action.type.__name__
        if action.choices:
            takes += ": " + ", ".join(str(c) for c in action.choices)
        for name in action.option_strings or [action.dest]:
            out["wrapper-options"][name] = takes

    wrapper = read(WRAPPER)
    for name in re.findall(r"""environ(?:\.get\(|\[)\s*["'](DOTASSET_\w+)""", wrapper):
        out["environment"][name] = "wrapper"
    for text in src.values():
        for name in re.findall(r'GetEnvironmentVariable\("(\w+)"', text):
            out["environment"][name] = "editor"
        for name in re.findall(r"^\s*#(?:el)?if\s+!?(DOTASSET_\w+)", text, re.M):
            out["environment"][name] = "scripting define"

    for node in ast.walk(ast.parse(wrapper)):
        if not isinstance(node, ast.Call) or not node.args:
            continue
        called = getattr(node.func, "id", getattr(node.func, "attr", None))
        if called not in ("print", "log", "capped", "write"):
            continue
        for part in ast.walk(node.args[0]):
            if isinstance(part, ast.Constant) and isinstance(part.value, str):
                got = re.match(r"(\[\w+\]|[a-z]+(?: [a-z]+)?:|exit(?= %d))", part.value)
                if got:
                    out["line-prefixes"][got.group(1)] = True
    for prefix in ops.AGENT_KEEP:
        out["line-prefixes"][prefix] = "kept under --agent"

    # The report --json prints when the wrapper lost sight of the run.
    for node in ast.walk(ast.parse(wrapper)):
        if isinstance(node, ast.FunctionDef) and node.name == "unknown_outcome":
            for key in re.findall(r'"([A-Z]\w+)"(?=:|\])', ast.get_source_segment(wrapper, node)):
                out["wrapper-report"][key] = True

    for name in dir(ops):
        if name.startswith("EXIT_"):
            out["exit-codes"]["wrapper " + name] = getattr(ops, name)
    for tool in ops.MCP_TOOLS:
        schema = tool["inputSchema"]
        out["mcp-tools"][tool["name"]] = sorted(
            "%s: %s%s" % (key, value["type"], ", required" if key in schema.get("required", []) else "")
            for key, value in schema["properties"].items())


def cli_surface(src, out):
    text = src["UnityCliCommands"]
    group = re.search(r'const string Group = "(\w+)"', text).group(1)
    commands = list(re.finditer(r'\[CliCommand\(Group,\s*"(\w+)"', text))
    for i, m in enumerate(commands):
        body = text[m.end():commands[i + 1].start() if i + 1 < len(commands) else len(text)]
        out["unity-cli"]["%s %s" % (group, m.group(1))] = sorted(
            "%s: %s%s" % (name, kind, ", required" if rest.rstrip().endswith("Required = true") else "")
            for name, rest, kind in re.findall(r'\[CliArg\("(\w+)",\s*"(?:\\.|[^"\\])*"([^\]]*)\)\]\s*(\w+)', body))

    text = src["ExitCodes"]
    for enum, prefix in (("ExitCode", "ExitCode "), ("CommandGroup", "group ")):
        body = statement_block(text, text.index("public enum " + enum))
        for name, number in re.findall(r"^\s*(\w+)\s*(?:=\s*(\d+))?,", body, re.M):
            out["exit-codes"][prefix + name] = int(number) if number else True


def surface():
    src = sources()
    arrays = constants(src)
    out = {category: {} for category in REQUIRED}
    run_surface(src, arrays, out)
    spec_surface(src, arrays, out)
    plan_surface(src, out)
    read_surface(src, out)
    wrapper_surface(src, out)
    cli_surface(src, out)
    return out


def too_little(found):
    problems = []
    for category, (minimum, known) in sorted(REQUIRED.items()):
        have = found.get(category, {})
        lost = [name for name in known if name not in have]
        if len(have) < minimum or lost:
            problems.append("%s: the reader found %d names (at least %d expected), without %s"
                            % (category, len(have), minimum, ", ".join(lost) or "none of the known ones lost"))
    return problems


def changes(category, was, now):
    """What turned was into now, as (breaks, additions)."""
    if category == "spec-keys" and isinstance(was, int) and isinstance(now, int):
        return ([], []) if was == now else (["read in %d place(s), was %d" % (now, was)], []) if now < was else ([], ["read in %d places, was %d" % (now, was)])
    if isinstance(was, list) and isinstance(now, list):
        return ["-" + v for v in was if v not in now], ["+" + v for v in now if v not in was]
    if isinstance(was, str) and isinstance(now, str) and category in OPEN_ENDED and now.startswith(was + ", "):
        return [], ["+" + now[len(was) + 2:]]
    return ["%s -> %s" % (json.dumps(was), json.dumps(now))], []


def key_set(label):
    """Stem {A, B}, the label of a key list without a name, as (stem, keys)."""
    got = re.match(r"^(\w+) \{(.*)\}$", label)
    return (got.group(1), set(got.group(2).split(", "))) if got else None


def grown(old, new):
    """An unnamed key list is labelled by its keys, so one more key changes the label. {old label: new label} for
    each list that only got longer."""
    pairs = {}
    for label in sorted(set(old) - set(new)):
        was = key_set(label)
        for other in sorted(set(new) - set(old) - set(pairs.values())):
            now = key_set(other)
            if was and now and was[0] == now[0] and was[1] < now[1] and new[other] >= old[label]:
                pairs[label] = other
                break
    return pairs


def differences(was, found):
    """One line per name that differs. BREAK: a caller that worked stops working, or may. ADDED: nobody notices."""
    lines = []
    for category in sorted(set(was) | set(found)):
        old, new = was.get(category, {}), found.get(category, {})
        longer = grown(old, new) if category == "spec-keys" else {}
        for name in sorted(set(old) | set(new)):
            if name in longer:
                lines.append("ADDED %s '%s' is now '%s'" % (category, name, longer[name]))
            elif name in longer.values():
                continue
            elif name not in new:
                lines.append("BREAK %s: removed '%s'" % (category, name))
            elif name not in old:
                lines.append("ADDED %s: '%s'" % (category, name))
            elif old[name] != new[name]:
                broken, added = changes(category, old[name], new[name])
                if category == "argument-types":
                    # A new switch is an addition, an argument that took a value before is not.
                    known = {a.split(" -")[1] for c in ("arguments", "common-arguments") for a in was.get(c, {})}
                    broken += [a for a in added if a[1:] in known]
                    added = [a for a in added if a not in broken]
                broken += [a for a in added if a.endswith(", required")]
                lines.append("%s %s: changed '%s' (%s)" % ("BREAK" if broken else "ADDED", category, name,
                                                          " ".join(broken + [a for a in added if a not in broken])))
    return sorted(lines, key=lambda line: line.startswith("ADDED"))


def verdict(lines):
    """The failure message, or None."""
    if not lines:
        return None
    breaks = [line for line in lines if line.startswith("BREAK")]
    head = ("%d break(s), which need a major release from 1.0.0 on" % len(breaks) if breaks
            else "only additions, which any release may bring")
    return "%s:\n  %s\nIf this is meant, approve it with: %s%s" % (
        head, "\n  ".join(lines), APPROVE, " --breaking" if breaks else "")


def dump(found):
    """Sorted, one name per line."""
    categories = []
    for category in sorted(found):
        entries = ",\n".join("    %s: %s" % (json.dumps(name), json.dumps(found[category][name]))
                             for name in sorted(found[category]))
        categories.append("  %s: {\n%s\n  }" % (json.dumps(category), entries))
    return "{\n" + ",\n".join(categories) + "\n}\n"


def written_keys():
    """Every JSON key the package writes, with the files that write it."""
    found = {}
    for stem, text in sources().items():
        for key in re.findall(r'\[(?:"([^"]+)")\]\s*=(?!=)', text) + re.findall(r'new JProperty\("([^"]+)"', text):
            found.setdefault(key, set()).add(stem)
    return found


PAGE = os.path.join(ROOT, "Package", "Documentation~", "Own-Runs.md")
SAMPLE = os.path.join(ROOT, "tests", "editmode", "package", "OwnRuns", "StableNamesCommand.cs")


def api():
    """{class: {member: signature}} of the stable table in Own-Runs.md. A second overload is named "Member 2"."""
    found = {}
    for cls, row in re.findall(r"^\| `(\w+)` \| (`.*) \|\s*$", read(PAGE), re.M):
        found[cls] = {}
        for signature in re.findall(r"`([^`]+)`", row):
            name = signature.split("(")[0].split(" ")[-1]
            overloads = sum(1 for other in found[cls] if other.split(" ")[0] == name)
            found[cls][name if not overloads else "%s %d" % (name, overloads + 1)] = signature
    return found


def frozen(name):
    return json.loads(read(FILES[name]))


def last_keys(formats):
    """The name at the end of every frozen key path: Hierarchy[].Path is Path."""
    return {re.split(r"[.:] ?", path)[-1].replace("[]", "") for group in formats.values() for path in group}


# Keys the source writes that no EditMode run shows, with the reason.
NOT_SHOWN = {
    "$unsupported": "a kind of property no field of a script has",
    "Enabled": "a build scene, inside the Before and After of a plan or journal",
    "Op": "a spec the run makes for itself",
    "Ops": "a spec the run makes for itself",
    "Override": "a spec the run makes for itself",
    "m_Controller": "a spec the run makes for itself",
    "RollbackIncomplete": "a journal whose rollback failed, JournalPruneTests",
    "Scale": "a texture inside Properties, whose content is a value",
    "State": "an op the run makes for itself",
    "ShaderSupported": "only with a graphics device, a test run has none",
}
NOT_SHOWN.update({key: "the queue's own files" for key in (
    "Opened", "Pid", "Previous", "PreviousActive", "ProjectPath", "Quit", "Served", "UpdatedUtc")})
# Frozen keys the source does not write as a plain ["Key"], with the text that makes them.
MADE_BY = {
    "Backup": "public string Backup;",
    "Existed": "public bool Existed;",
    "Folder": "public bool Folder;",
    "HadMeta": "public bool HadMeta;",
    "MetaOnly": "public bool MetaOnly;",
}
MADE_BY.update({name[0].upper() + name[1:]: '"%s"' % name for name in (
    "easeInDuration", "easeOutDuration", "blendInDuration", "blendOutDuration", "preExtrapolationMode",
    "postExtrapolationMode", "retroactive", "emitOnce")})


class FormatTests(unittest.TestCase):
    """formats.json and forms.json come from Unity. Checked here is that the source still fits them."""

    def test_the_source_still_writes_every_frozen_key(self):
        text = "\n".join(sources().values())
        made = {key for key, code in MADE_BY.items() if code in text}
        # A * stands for a key that is content.
        gone = sorted(last_keys(frozen("formats")) - set(written_keys()) - made - {"*"})
        self.assertEqual(gone, [], "BREAK: no source file writes these keys of tests/frozen/formats.json any more. "
                                   "If this is meant, run the Frozen tests in Unity and approve what they say")

    def test_the_marker_no_field_can_produce_is_still_written(self):
        # tests/frozen/forms.json cannot hold it, no field of a script has a kind of property Unity cannot read.
        self.assertIn("$unsupported", written_keys(), "BREAK: the value form {\"$unsupported\": kind} is gone")

    def test_every_written_key_is_frozen(self):
        forms = json.dumps(frozen("forms"))
        shown = last_keys(frozen("formats")) | set(NOT_SHOWN) | set(re.findall(r'\\"([$\w]+)\\":', forms))
        new = {key: sorted(files) for key, files in written_keys().items() if key not in shown}
        self.assertEqual(new, {}, "ADDED: the source writes these keys and tests/frozen/formats.json does not know them. Make "
                                  "FrozenFormatTests bring them out, run it in Unity and approve what it says")

    def test_every_export_and_audit_is_frozen(self):
        groups = {name.split(" ")[0].split("-")[0] for name in frozen("formats")}
        runs = {run for run, group in frozen("surface")["runs"].items() if group.split(",")[0] in ("Export", "Audit")}
        self.assertEqual(sorted(runs - groups), [], "ADDED: these runs have no test in FrozenFormatTests")

    def test_the_excuses_are_still_needed(self):
        written, formats = set(written_keys()), last_keys(frozen("formats"))
        self.assertEqual(sorted(k for k in NOT_SHOWN if k not in written or k in formats), [])
        self.assertEqual(sorted(k for k in MADE_BY if k in written or k not in formats), [])


class ApiTests(unittest.TestCase):
    """The C# a project's own run may use. OwnRunTests in Unity compares the page's table with the real code."""

    def test_the_stable_table_matches_the_frozen_one(self):
        lines = text_differences(frozen("api"), api())
        if lines:
            self.fail("the stable table of Own-Runs.md: " + verdict(lines))

    def test_the_sample_command_uses_every_stable_name(self):
        code = TOKEN.sub(lambda m: "" if m.group(0).startswith("/") else m.group(0), read(SAMPLE))
        unused = [cls + "." + name for cls, members in api().items() for name in members
                  if not re.search(r"\b(?:\w+\.|override [\w<>]+ )%s\b|= %s;|, %s," % ((name.split(" ")[0],) * 3), code)]
        self.assertEqual(unused, [], "add them to " + os.path.basename(SAMPLE))


class SurfaceTests(unittest.TestCase):
    maxDiff = None

    def test_every_category_is_read(self):
        self.assertEqual(too_little(surface()), [])

    def test_names_match_the_frozen_surface(self):
        message = verdict(differences(frozen("surface"), surface()))
        if message:
            self.fail(message)

    def test_a_break_is_told_from_an_addition(self):
        def first(category, was, now):
            return [line.split(" ")[0] for line in differences({category: was}, {category: now})]
        self.assertEqual(first("arguments", {"A -x": True}, {}), ["BREAK"])
        self.assertEqual(first("arguments", {"A -x": True}, {"A -x": True, "A -y": True}), ["ADDED"])
        self.assertEqual(first("ops", {"E Set": ["Op", "Path"]}, {"E Set": ["Op"]}), ["BREAK"])
        self.assertEqual(first("ops", {"E Set": ["Op"]}, {"E Set": ["Op", "Path"]}), ["ADDED"])
        self.assertEqual(first("spec-keys", {"E {A, B}": 1}, {"E {A, B, C}": 1}), ["ADDED"])
        self.assertEqual(first("spec-keys", {"E {A, B}": 1}, {"E {A, C}": 1}), ["BREAK", "ADDED"])
        self.assertEqual(first("mcp-tools", {"run": ["name: string"]}, {"run": ["name: string", "x: string, required"]}), ["BREAK"])
        self.assertEqual(first("mcp-tools", {"run": ["name: string"]}, {"run": ["name: string", "x: string"]}), ["ADDED"])
        self.assertEqual(first("wrapper-options", {"--r": "value: a, b"}, {"--r": "value: a, b, c"}), ["ADDED"])
        self.assertEqual(first("wrapper-options", {"--r": "value"}, {"--r": "value: a, b"}), ["BREAK"])
        self.assertEqual(first("exit-codes", {"F": 1}, {"F": 2}), ["BREAK"])
        old = {"arguments": {"A -x": True}, "argument-types": {"switches": []}}
        self.assertTrue(differences(old, dict(old, **{"argument-types": {"switches": ["x"]}}))[0].startswith("BREAK"))
        self.assertTrue(differences(old, dict(old, **{"argument-types": {"switches": ["new"]}}))[0].startswith("ADDED"))


def write(path, found):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(dump(found))


def found_by_unity(project):
    """{file: {group: {name: value}}} of what the last EditMode run in the project found."""
    folder = os.path.join(project, "Library", "DotAssetTests", "frozen")
    found = {}
    for name in sorted(os.listdir(folder)) if os.path.isdir(folder) else []:
        if name.endswith(".json"):
            found.setdefault(name.split(".")[0], {}).update(json.loads(read(os.path.join(folder, name))))
    return found


def update(argv):
    parser = argparse.ArgumentParser(description="Approves what changed in tests/frozen")
    parser.add_argument("--update", action="store_true", required=True)
    parser.add_argument("--breaking", action="store_true", help="approve breaks too")
    parser.add_argument("--project", help="also approve what the last EditMode run in this test project found")
    args = parser.parse_args(argv)
    found = surface()
    problems = too_little(found)
    if problems:
        print("not written:\n  " + "\n  ".join(problems))
        return 1
    was = {name: frozen(name) if os.path.exists(path) else {} for name, path in FILES.items()}
    new = {"surface": found, "api": api()}
    if args.project:
        unity = found_by_unity(args.project)
        if not unity:
            print("error: no EditMode run of the Frozen...Tests in " + args.project)
            return 1
        # A project without a package skips its groups, they stay as they are.
        for name, groups in unity.items():
            new[name] = dict(was[name], **groups)
    lines = [line for name in sorted(new) if was[name] for line in DIFFERENCES[name](was[name], new[name])]
    print("\n".join(lines) or "nothing changed")
    if any(line.startswith("BREAK") for line in lines) and not args.breaking:
        print("not written: a BREAK needs a major release from 1.0.0 on, add --breaking if it is meant")
        return 1
    for name in new:
        write(FILES[name], new[name])
        print("wrote tests/frozen/%s.json, %d names" % (name, sum(len(v) for v in new[name].values())))
    return 0


# The other files hold one text per name, only an optional key that is always there now is no break.
def text_differences(was, found):
    lines = []
    for group in sorted(set(was) | set(found)):
        old, new = was.get(group, {}), found.get(group, {})
        for name in sorted(set(old) | set(new)):
            if name not in new:
                lines.append("BREAK %s: removed '%s'" % (group, name))
            elif name not in old:
                lines.append("ADDED %s: '%s'" % (group, name))
            elif old[name] != new[name]:
                kind = "ADDED" if old[name] == new[name] + ", optional" else "BREAK"
                lines.append("%s %s: changed '%s' (%s -> %s)" % (kind, group, name, old[name], new[name]))
    return sorted(lines, key=lambda line: line.startswith("ADDED"))


FILES = {name: os.path.join(FROZEN, name + ".json") for name in ("surface", "api", "formats", "forms")}
DIFFERENCES = {"surface": differences, "api": text_differences, "formats": text_differences, "forms": text_differences}


if __name__ == "__main__":
    if "--update" in sys.argv[1:]:
        sys.exit(update(sys.argv[1:]))
    unittest.main()
