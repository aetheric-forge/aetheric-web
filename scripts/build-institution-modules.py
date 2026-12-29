#!/usr/bin/env python3
"""Build pinned Git institution plugins without referencing them from the shell project."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
shared = {"AethericForge.Runtime.Abstractions.Interfaces", "AethericForge.Runtime.Institutions.Abstractions", "AethericForge.Runtime.Models"}
specs = json.loads((root / "institution-modules.json").read_text())["Modules"]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--module", choices=[spec["Id"] for spec in specs], help="Build only the named module; omit for a full bundle build.")
args = parser.parse_args()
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
    working = root / ".module-build" / spec["Id"]
    code, assets = working / "code", working / "assets"
    outputs = [(spec["Project"], code)]
    if spec.get("AssetHost"): outputs.append((spec["AssetHost"], assets))
    builds.append((spec, source, revision, code, assets, outputs))

# Validate every selected pin before evaluating any project. Restore the selected
# entry points together so NuGet evaluates shared project references once.
build_root = root / ".module-build"
build_root.mkdir(exist_ok=True)
solution = ET.Element("Solution")
for _, source, _, _, _, outputs in builds:
    for project, _ in outputs:
        ET.SubElement(solution, "Project", Path="../" + (source / project).relative_to(root).as_posix())
restore_file = build_root / "modules.slnx"
ET.ElementTree(solution).write(restore_file, encoding="utf-8")
properties = ["-p:Configuration=Release", "-p:UseAppHost=false", "-m:1", "--nologo"]
subprocess.run(["dotnet", "restore", str(restore_file), *properties], check=True)

for spec, source, revision, code, assets, outputs in builds:
    for project, output in outputs:
        if output.exists(): shutil.rmtree(output)
        subprocess.run(["dotnet", "publish", str(source / project), "--no-restore", "--output", str(output), *properties], check=True)
    bundle = root / "AethericForge.Web" / "modules" / spec["Id"]
    if bundle.exists(): shutil.rmtree(bundle)
    shutil.copytree(code, bundle)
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
    for key in ["DefinitionPath", "BindingsPath"]:
        dest = bundle / spec[key]
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source / spec[key], dest)
    def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest()
    metadata = {key: spec[key] for key in ["Id", "Repository", "Revision", "Assembly", "DefinitionPath", "BindingsPath", "Stylesheets"]}
    metadata["Stylesheets"] = stylesheets
    metadata["ConfigurationSection"] = spec.get("ConfigurationSection", "ParallelYou")
    metadata["DefinitionHash"] = digest(bundle / spec["DefinitionPath"])
    metadata["BindingsHash"] = digest(bundle / spec["BindingsPath"])
    metadata["Files"] = {p.relative_to(bundle).as_posix(): digest(p) for p in sorted(bundle.rglob("*")) if p.is_file()}
    if not (bundle / Path(spec["Assembly"]).with_suffix(".deps.json")).exists():
        raise SystemExit("Missing plugin dependency manifest.")
    (bundle / "module.json").write_text(json.dumps(metadata, indent=2) + "\n")
    print("Built pinned institution plugin: " + spec["Id"] + " at " + revision)
