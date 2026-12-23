"""The names callers type and read, taken from the source and compared with tests/frozen/surface.json.

A missing, changed or added name fails the test. Once the change is meant, approve it with
    python tests/test_surface.py --update
so that every change is a line in the diff. No Unity is needed.

Covered: run names with their group, arguments (own, common per group, which are switches or whole numbers), the spec's
top-level arrays, spec keys and ops with their keys, CreateAsset kinds, audit rule ids, exit codes and group names, plan
Action values, wrapper options, environment variables and scripting defines, the wrapper's line prefixes, MCP tools and
Unity CLI commands.

NOT covered, so a change there goes unnoticed:
- JSON key paths of results, exports, reports and journals, and the keys and values of a plan entry except Action
- spec keys that are read but not checked against a list: value forms (colors, vectors, curves, gradients, managed
  references), maps keyed by a property or platform name, keys read only with Json.Get/Str/Has
- which block or run a key set belongs to beyond the source file that checks it
- value words a key or argument takes (enum names, -kind, -type, Blending, Mode ...)
- whether an argument is read, its default, and what a name means or does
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
FROZEN = os.path.join(ROOT, "tests", "frozen", "surface.json")
APPROVE = "python tests/test_surface.py --update"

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
}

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
            name + (", required" if rest.rstrip().endswith("Required = true") else "")
            for name, rest in re.findall(r'\[CliArg\("(\w+)",\s*"(?:\\.|[^"\\])*"([^\]]*)\)\]', body))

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


def differences(frozen, found):
    lines = []
    for category in sorted(set(frozen) | set(found)):
        old, new = frozen.get(category, {}), found.get(category, {})
        for name in sorted(set(old) | set(new)):
            if name not in new:
                lines.append("%s: missing '%s'" % (category, name))
            elif name not in old:
                lines.append("%s: added '%s'" % (category, name))
            elif old[name] != new[name]:
                was, now = old[name], new[name]
                if isinstance(was, list) and isinstance(now, list):
                    change = " ".join(["-" + v for v in was if v not in now] + ["+" + v for v in now if v not in was])
                else:
                    change = "%s -> %s" % (json.dumps(was), json.dumps(now))
                lines.append("%s: changed '%s' (%s)" % (category, name, change))
    return lines


def dump(found):
    """Sorted, one name per line."""
    categories = []
    for category in sorted(found):
        entries = ",\n".join("    %s: %s" % (json.dumps(name), json.dumps(found[category][name]))
                             for name in sorted(found[category]))
        categories.append("  %s: {\n%s\n  }" % (json.dumps(category), entries))
    return "{\n" + ",\n".join(categories) + "\n}\n"


class SurfaceTests(unittest.TestCase):
    def test_every_category_is_read(self):
        self.assertEqual(too_little(surface()), [])

    def test_names_match_the_frozen_surface(self):
        lines = differences(json.loads(read(FROZEN)), surface())
        if lines:
            self.fail("%d name(s) moved:\n  %s\nIf this is meant, approve it with: %s"
                      % (len(lines), "\n  ".join(lines), APPROVE))


def update():
    found = surface()
    problems = too_little(found)
    if problems:
        print("not written:\n  " + "\n  ".join(problems))
        return 1
    old = json.loads(read(FROZEN)) if os.path.exists(FROZEN) else {}
    os.makedirs(os.path.dirname(FROZEN), exist_ok=True)
    with open(FROZEN, "w", encoding="utf-8", newline="\n") as f:
        f.write(dump(found))
    for line in differences(old, found) if old else []:
        print(line)
    print("wrote %s, %d names" % (os.path.relpath(FROZEN, ROOT), sum(len(v) for v in found.values())))
    return 0


if __name__ == "__main__":
    if sys.argv[1:] == ["--update"]:
        sys.exit(update())
    unittest.main()
