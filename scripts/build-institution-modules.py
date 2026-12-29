#!/usr/bin/env python3
"""Build pinned Git institution plugins without referencing them from the shell project."""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
shared = {"AethericForge.Runtime.Abstractions.Interfaces", "AethericForge.Runtime.Institutions.Abstractions", "AethericForge.Runtime.Models"}
specs = json.loads((root / "institution-modules.json").read_text())["Modules"]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--module", choices=[spec["Id"] for spec in specs], help="Build only the named module; omit for a full bundle build.")
parser.add_argument("--rebuild", action="store_true", help="Ignore cached bundles and refresh the selected modules.")
args = parser.parse_args()
cache = root / ".module-build" / "bundles"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def fingerprint(spec, sdk):
    inputs = {p.name: digest(p) for p in root.iterdir()
              if p.is_file() and (p.suffix in (".props", ".targets") or p.name.lower() in ("global.json", "nuget.config"))}
    data = [spec, sdk, platform.system(), platform.machine(), digest(Path(__file__)), inputs]
    return hashlib.sha256(json.dumps(data, sort_keys=True).encode()).hexdigest()


def clean(source):
    # Untracked sources and dirty nested submodules are not described by the pin.
    return not subprocess.check_output(["git", "-C", str(source), "status", "--porcelain",
                                        "--ignore-submodules=none", "--untracked-files=normal"])


def reusable(entry, key):
    bundle = entry / "bundle"
    try:
        if entry.is_symlink() or bundle.is_symlink() or not bundle.is_dir():
            return False
        manifest = bundle / "module.json"
        stamp = (entry / "stamp").read_text()
        if stamp != key + ":" + digest(manifest):
            return False
        files = json.loads(manifest.read_text())["Files"]
        actual = {}
        for path in bundle.rglob("*"):
            if path.is_symlink():
                return False
            if path.is_file() and path != manifest:
                actual[path.relative_to(bundle).as_posix()] = digest(path)
        return actual == files
    except (OSError, ValueError, KeyError, TypeError):
        return False


def replace_bundle(source, destination):
    if destination.is_symlink() or destination.is_file():
        destination.unlink()
    elif destination.exists():
        shutil.rmtree(destination)
    shutil.copytree(source, destination)


sdk = subprocess.check_output(["dotnet", "--version"], text=True, cwd=root).strip()
builds = []
for spec in specs:
    if args.module is not None and spec["Id"] != args.module:
        continue
    assert re.fullmatch(r"[a-z0-9-]+", spec["Id"])
    source = (root / spec["SourcePath"]).resolve()
    assert source.is_relative_to(root)
    revision = subprocess.check_output(["git", "-C", str(source), "rev-parse", "HEAD"], text=True).strip()
    if revision != spec["Revision"]:
        raise SystemExit("Institution source differs from its pinned revision: " + spec["Id"])
    subprocess.run(["git", "-C", str(source), "diff", "--quiet", "HEAD"], check=True)
    submodules = subprocess.check_output(["git", "-C", str(source), "submodule", "status", "--recursive"], text=True)
    if any(line and line[0] != " " for line in submodules.splitlines()):
        raise SystemExit("Initialize the institution's pinned submodules before building.")
    entry = cache / spec["Id"]
    bundle = root / "AethericForge.Web" / "modules" / spec["Id"]
    key = fingerprint(spec, sdk) if clean(source) else None
    if key and not args.rebuild and reusable(entry, key):
        replace_bundle(entry / "bundle", bundle)
        print("Reused pinned institution plugin: " + spec["Id"] + " at " + revision)
        continue
    working = root / ".module-build" / spec["Id"]
    code, assets = working / "code", working / "assets"
    outputs = [(spec["Project"], code)]
    if spec.get("AssetHost"): outputs.append((spec["AssetHost"], assets))
    builds.append((spec, source, revision, code, assets, outputs, key))

if not builds:
    raise SystemExit(0)

# Validate every selected pin before evaluating any project. Restore the selected
# entry points together so NuGet evaluates shared project references once.
build_root = root / ".module-build"
build_root.mkdir(exist_ok=True)
solution = ET.Element("Solution")
for _, source, _, _, _, outputs, _ in builds:
    for project, _ in outputs:
        ET.SubElement(solution, "Project", Path="../" + (source / project).relative_to(root).as_posix())
restore_file = build_root / "modules.slnx"
ET.ElementTree(solution).write(restore_file, encoding="utf-8")
properties = ["-p:Configuration=Release", "-p:UseAppHost=false", "-m:1", "--nologo"]
subprocess.run(["dotnet", "restore", str(restore_file), *properties], check=True)

for spec, source, revision, code, assets, outputs, key in builds:
    for project, output in outputs:
        if output.exists(): shutil.rmtree(output)
        subprocess.run(["dotnet", "publish", str(source / project), "--no-restore", "--output", str(output), *properties], check=True)
    bundle = root / "AethericForge.Web" / "modules" / spec["Id"]
    replace_bundle(code, bundle)
    # Framework and institution contract assemblies bind to the shell's copies. Implementation
    # dependencies (including Mongo/Redis providers) remain private to the plugin load context.
    for path in bundle.rglob("*.dll"):
        if path.stem in shared.union(spec.get("SharedAssemblies", [])) or path.name.startswith(("Microsoft.", "System.")):
            path.unlink()
    if (bundle / "wwwroot").exists(): shutil.rmtree(bundle / "wwwroot")
    if spec.get("AssetHost"):
        content = assets / "wwwroot" / "_content"
        shutil.copytree(content, bundle / "wwwroot" / "_content", dirs_exist_ok=True)
    else:
        project = source / spec["Project"]
        content = bundle / "wwwroot" / "_content" / project.stem
        if (project.parent / "wwwroot").exists():
            shutil.copytree(project.parent / "wwwroot", content, dirs_exist_ok=True)
        scoped = project.parent / "obj" / "Release" / "net10.0" / "scopedcss" / "projectbundle" / (project.stem + ".bundle.scp.css")
        if scoped.exists():
            content.mkdir(parents=True, exist_ok=True)
            shutil.copy2(scoped, content / scoped.name)
    stylesheets = []
    for stylesheet in spec["Stylesheets"]:
        asset = bundle / "wwwroot" / stylesheet
        if not asset.is_file() and stylesheet.endswith(".bundle.scp.css"):
            matches = list(asset.parent.glob(asset.name.replace(".bundle.scp.css", ".*.bundle.scp.css")))
            if len(matches) == 1: asset = matches[0]
        if not asset.is_file(): raise SystemExit("Missing module stylesheet: " + stylesheet)
        stylesheets.append(asset.relative_to(bundle / "wwwroot").as_posix())
    for field in ["DefinitionPath", "BindingsPath"]:
        dest = bundle / spec[field]
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source / spec[field], dest)
    metadata = {key: spec[key] for key in ["Id", "Repository", "Revision", "Assembly", "DefinitionPath", "BindingsPath", "Stylesheets"]}
    metadata["Stylesheets"] = stylesheets
    metadata["ConfigurationSection"] = spec.get("ConfigurationSection", "ParallelYou")
    metadata["DefinitionHash"] = digest(bundle / spec["DefinitionPath"])
    metadata["BindingsHash"] = digest(bundle / spec["BindingsPath"])
    metadata["Files"] = {p.relative_to(bundle).as_posix(): digest(p) for p in sorted(bundle.rglob("*")) if p.is_file()}
    if not (bundle / Path(spec["Assembly"]).with_suffix(".deps.json")).exists():
        raise SystemExit("Missing plugin dependency manifest.")
    (bundle / "module.json").write_text(json.dumps(metadata, indent=2) + "\n")
    if key and clean(source):
        entry = cache / spec["Id"]
        if entry.is_symlink() or entry.is_file():
            entry.unlink()
        elif entry.exists():
            shutil.rmtree(entry)
        shutil.copytree(bundle, entry / "bundle")
        # Write last so interrupted copies cannot become hits.
        (entry / "stamp").write_text(key + ":" + digest(bundle / "module.json"))
    print("Built pinned institution plugin: " + spec["Id"] + " at " + revision)
