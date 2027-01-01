#!/usr/bin/env python3
"""Validate an app's hand-written SQL against its schema truth(s).

Shared across apps (each has a thin check-sql.sh wrapper). It covers the app's own
src/Server/Sql.fs (app glue, plain-literal SQL; optional — an app composing the
shared identity module may keep none), the shared identity module's plain-literal
SQL (packages/modules/identity: one file for each of its slices the app composes),
AND the SQL of every content module the app composes. What an app composes is read
from its manifest: gen-modules.json, or the one --manifest names for an app built
in more than one composition (each composition is checked against its own schema).
An app with no manifest composes nothing, and only its own Sql.fs is checked.
Module SQL is Tables-driven — `sprintf "... %s ..." Tables.item` — so it is resolved
through the generated Server.Db.Tables constants before EXPLAIN, exactly as it runs.

An app's Sql.fs is read as text: each binding that is one string literal is a
statement. Where a Sql.fs computes its statements instead (fragments joined, a
list of statements), --evaluate has the F# interpreter evaluate the module, and
every public string it defines, and each string of a public list, is a statement.
That needs a Sql.fs that stands alone (it opens nothing of the app's), and does
not reach a function that builds a statement from arguments: those are named in
the result line as not prepared.

Every statement must EXPLAIN-prepare cleanly on the fresh schema (schema.sql).
With --migrations, a second "migrated" schema is built by replaying the
migrations in order and every statement must prepare on it too, and the two
schemas must agree on table + column-name sets (that equivalence only holds for
apps whose DB is actually built by replaying migrations from scratch).

Usage (from the app directory):
  python3 <hedge>/tools/check_sql.py [--migrations 'migrations/*.sql'] \
      [--schema schema.sql] [--manifest gen-modules.json] [--evaluate] \
      [--allow-extra-migrated table:col ...]
"""
import argparse, re, sqlite3, sys, glob, json, os, shutil, subprocess, tempfile


# The shared identity module's server code, and the file that holds the SQL of each of its slices
# (a manifest names a slice by its models assembly). A slice added to the module is added here: a
# manifest that names one this table lacks fails the check.
IDENTITY_MODULE = "../../packages/modules/identity"
IDENTITY_SERVER = IDENTITY_MODULE + "/src/Server"
IDENTITY_SQL = {
    "IdentityModels": ("Sql.fs", "Identity.Sql"),
    "GrantModels": ("Grants.fs", "Identity.Grants"),
    "MobileModels": ("Mobile.fs", "Identity.Mobile"),
}


def build(path_sqls):
    con = sqlite3.connect(":memory:")
    for p in path_sqls:
        con.executescript(open(p).read())
    return con


def parse_tables(path):
    """Resolve the generated Server.Db.Tables constants (Tables.item -> blog_items)."""
    if not os.path.exists(path):
        return {}
    src = open(path).read()
    m = re.search(r'module Tables\s*=\s*((?:\n\s+let \w+\s*=\s*"[^"]*")+)', src)
    return dict(re.findall(r'let (\w+)\s*=\s*"([^"]*)"', m.group(1))) if m else {}


def extract_plain(path, label):
    """Plain string-literal statements: let name = "..." | \"\"\"...\"\"\"."""
    src = open(path).read()
    pairs = re.findall(r'let (\w+) =\s*(?:"""(.*?)"""|"([^"\n]*)")', src, re.DOTALL)
    return [(f"{label}.{n}", tq if tq else sq) for n, tq, sq in pairs]


EVALUATE_FSX = """#load "%s"
open System
open System.Reflection
open Microsoft.FSharp.Reflection
let say (kind: string) (name: string) (value: string) =
    printfn "%%s\t%%s\t%%s" kind name (Text.Json.JsonSerializer.Serialize value)
for t in AppDomain.CurrentDomain.GetAssemblies() |> Array.collect (fun a -> try a.GetTypes() with _ -> [||]) do
    if FSharpType.IsModule t && t.Name = "Sql" then
        for p in t.GetProperties(BindingFlags.Public ||| BindingFlags.Static) do
            match p.GetValue(null) with
            | :? string as s -> say "statement" p.Name s
            | :? (string list) as ss -> ss |> List.iteri (fun i s -> say "statement" (sprintf "%%s[%%d]" p.Name i) s)
            | _ -> say "other" p.Name ""
        for m in t.GetMethods(BindingFlags.Public ||| BindingFlags.Static ||| BindingFlags.DeclaredOnly) do
            if not m.IsSpecialName then say "function" m.Name ""
"""


def evaluate(path, label):
    """The statements a Sql.fs computes: the module evaluated by the F# interpreter.

    Returns (statements, names of what it defines that is not a statement: functions
    that take arguments, and values that are neither a string nor a list of them).
    """
    work = tempfile.mkdtemp(prefix="check-sql-")
    try:
        script = os.path.join(work, "evaluate.fsx")
        open(script, "w").write(EVALUATE_FSX % os.path.abspath(path).replace("\\", "/"))
        run = subprocess.run(["dotnet", "fsi", "--quiet", "--exec", script], capture_output=True, text=True)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    if run.returncode != 0:
        print(f"FAIL: {path} could not be evaluated (--evaluate needs a Sql.fs that stands alone):")
        print("  " + (run.stderr or run.stdout).strip().replace("\n", "\n  ")[:2000])
        return [(f"{label}.(evaluate)", None)], []
    stmts, rest = [], []
    for line in run.stdout.splitlines():
        kind, name, value = line.split("\t", 2)
        if kind == "statement":
            stmts.append((f"{label}.{name}", json.loads(value)))
        else:
            rest.append(name)
    return stmts, rest


def extract_module(path, label, tables):
    """Module statements: sprintf "template" Tables.a Tables.b ..., %s-resolved.

    The Tables arguments follow the template on its line or on the lines after it.
    """
    src = open(path).read()
    out = []
    for m in re.finditer(r'let (\w+)\s*=\s*sprintf\s+"([^"\n]*)"((?:\s+Tables\.\w+)*)', src):
        name, template, argstr = m.group(1), m.group(2), m.group(3)
        args = re.findall(r'Tables\.(\w+)', argstr)
        if template.count("%s") != len(args):
            print(f"FAIL: {label}.{name}: {template.count('%s')} %s but {len(args)} Tables args")
            out.append((f"{label}.{name}", None)); continue
        sql, ok = template, True
        for a in args:
            if a not in tables:
                print(f"FAIL: {label}.{name}: unknown Tables.{a} (not in generated Db.fs)")
                ok = False; break
            sql = sql.replace("%s", tables[a], 1)
        out.append((f"{label}.{name}", sql if ok else None))
    out += extract_plain(path, label)  # a module could also carry plain literals
    return out


def lint_inline_sql(server_dir, failures):
    """Raw SQL strings must live in Sql.fs, not scattered through server code."""
    for root, _, files in os.walk(server_dir):
        if "generated" in root:
            continue
        for f in files:
            if f.endswith(".fs") and f != "Sql.fs":
                p = os.path.join(root, f)
                if 'prepare("' in open(p).read():
                    print(f"FAIL: inline SQL in {p} (belongs in Sql.fs)")
                    failures[0] += 1


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--schema", default="schema.sql")
    ap.add_argument("--manifest", default=None, help="the composition to check: which modules and identity slices (default gen-modules.json; an app with none composes nothing)")
    ap.add_argument("--evaluate", action="store_true", help="the app's Sql.fs computes its statements: evaluate it with the F# interpreter")
    ap.add_argument("--migrations", default=None, help="glob; when set, also check migrated schema + equivalence")
    ap.add_argument("--allow-extra-migrated", action="append", default=[], help="table:col permitted only in migrated schema")
    args = ap.parse_args()

    failures = [0]  # boxed so helpers can mutate

    fresh = build([args.schema])
    worlds = [("fresh", fresh)]
    migrated = None
    if args.migrations:
        migrated = build(sorted(glob.glob(args.migrations)))
        worlds.append(("migrated", migrated))

    # Composed content modules, from gen-modules.json. Two manifest shapes:
    #   {"module": "../../packages/modules/blog"}  -> read its module.json for the namespace
    #   {"namespace": "...", "tablePrefix": "..."}  -> legacy inline entry
    # (an {"identity": true} / prefix-less entry is the shared base, not a content module)
    manifest_path = args.manifest or "gen-modules.json"
    if os.path.exists(manifest_path):
        manifest = json.load(open(manifest_path))
    elif args.manifest:
        print(f"FAIL: no manifest {args.manifest}"); sys.exit(1)
    else:
        manifest = []   # an app that composes no module and no shared identity
    modules = []  # each: (namespace, module_dir)
    # The shared identity module's slices this app composes ({"identity": true, "assembly": ...}):
    # each is (file, label) in IDENTITY_SERVER. An app with its own, older identity composes none.
    identity_files = []
    for m in manifest:
        if m.get("module"):
            d = m["module"]
            ns = json.load(open(os.path.join(d, "module.json"))).get("namespace", "")
            modules.append((ns, d))
        elif m.get("identity") and m.get("assembly") in IDENTITY_SQL:
            identity_files.append(IDENTITY_SQL[m["assembly"]])
        elif m.get("identity") and glob.glob(os.path.join(IDENTITY_MODULE, "src", "*", f"{m.get('assembly')}.fsproj")):
            # A slice of the shared module (its models project is there) that this checker has no
            # file for: say so, not skip it. An app's own identity models are not the module's.
            print(f"FAIL: identity slice {m['assembly']} in {manifest_path} has no entry in IDENTITY_SQL (check_sql.py)")
            failures[0] += 1
        elif m.get("tablePrefix"):
            modules.append((m["namespace"], f"../../packages/modules/{m['namespace'].lower()}"))
    module_dirs = [d for _, d in modules]

    # Resolve Tables.* names: the app's Server.Db (identity) + each owned module's own
    # Db surface (Blog.Db.Tables etc., now committed with the module, not in the app).
    tables = parse_tables("src/Server/generated/Db.fs")
    for _, d in modules:
        tables.update(parse_tables(os.path.join(d, "generated/Db.fs")))

    # Lint app + composed-module server code for inline SQL.
    lint_inline_sql("src/Server", failures)
    if identity_files:
        lint_inline_sql(IDENTITY_SERVER, failures)
    for d in module_dirs:
        lint_inline_sql(os.path.join(d, "src/Server"), failures)

    # Extract statements: app plain literals (Sql.fs is optional — an app that composes the shared
    # identity module may keep no app-level Sql.fs at all) + the shared identity module's plain-literal
    # SQL + each content module's Tables-resolved SQL.
    unprepared = []   # with --evaluate: what the app's Sql.fs defines that is not a statement
    if not os.path.exists("src/Server/Sql.fs"):
        stmts = []
    elif args.evaluate:
        stmts, unprepared = evaluate("src/Server/Sql.fs", "Sql")
    else:
        stmts = extract_plain("src/Server/Sql.fs", "Sql")
    for file, label in identity_files:
        stmts += extract_plain(os.path.join(IDENTITY_SERVER, file), label)
    for ns, d in modules:
        stmts += extract_module(os.path.join(d, "src/Server/Sql.fs"), f"{ns}.Sql", tables)
    if not stmts:
        print("FAIL: no statements extracted"); sys.exit(1)

    # EXPLAIN-prepare each statement against every schema world.
    for name, sql in stmts:
        if sql is None:      # extraction already failed + reported
            failures[0] += 1; continue
        for world, con in worlds:
            try:
                con.execute("EXPLAIN " + sql, tuple(None for _ in range(sql.count("?"))))
            except sqlite3.Error as e:
                print(f"FAIL [{world}] {name}: {e}")
                failures[0] += 1

    # Schema equivalence (only meaningful when migrations build the DB from scratch).
    if migrated is not None:
        allow = {tuple(x.split(":", 1)) for x in args.allow_extra_migrated}

        def tbls(con):
            return {r[0] for r in con.execute(
                "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")}

        tf, tm = tbls(fresh), tbls(migrated)
        for missing in tf - tm:
            print(f"FAIL: table {missing} in schema.sql but not produced by migrations"); failures[0] += 1
        for extra in tm - tf:
            print(f"FAIL: table {extra} produced by migrations but absent from schema.sql"); failures[0] += 1

        def cols(con, t):
            return {r[1] for r in con.execute(f"PRAGMA table_info({t})")}

        for t in sorted(tf & tm):
            cf, cm = cols(fresh, t), cols(migrated, t)
            for c in cf - cm:
                print(f"FAIL: {t}.{c} in schema.sql but not in migrated schema"); failures[0] += 1
            for c in cm - cf:
                if (t, c) not in allow:
                    print(f"FAIL: {t}.{c} in migrated schema but not in schema.sql"); failures[0] += 1

    if failures[0]:
        print(f"check-sql: {failures[0]} failure(s)"); sys.exit(1)
    mods = ", ".join(ns for ns, _ in modules) or "none"
    scope = "fresh + migrated" if migrated is not None else "fresh"
    slices = ", ".join(label for _, label in identity_files) or "none"
    print(f"check-sql: {len(stmts)} statements OK against {scope} (app + modules: {mods}; identity: {slices})"
          + ("; schemas agree" if migrated is not None else "")
          + (f"; not prepared (built from arguments): {', '.join(unprepared)}" if unprepared else ""))


if __name__ == "__main__":
    main()
