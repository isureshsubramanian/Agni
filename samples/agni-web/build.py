"""Build the checked-out compiler, framework and samples without installing tools."""
import os
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
BIN = ROOT / "artifacts" / "bin"
CLI = BIN / "Agni.Cli/release/agni.dll"
WATCH = BIN / "AgniWatch.Tool/release/agniwatch.dll"
SWITCH = BIN / "AgniWeb.Tool/release/agniweb.dll"
REVIEW = BIN / "Agni.WebReview/release/Agni.WebReview.dll"


def run(folder, *args, timeout=300):
    subprocess.run(["dotnet", *args], cwd=folder, check=True, timeout=timeout)


def prepare(work):
    for name in list(os.environ):
        if name.upper().startswith(("AGNIWEB_", "AGNI_WEB_")):
            del os.environ[name]
    os.environ.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
                      DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1")
    feed = work / "feed"
    feed.mkdir()
    print("Building the compiler, Agni.Web and Agni.Watch from this checkout…", flush=True)
    for project in ("src/Agni.Cli", "web/wire", "web/tool", "web/watch-tool", HERE / "review"):
        run(ROOT, "build", project, "-c", "Release", "-m:1", "-v:q", "--source", feed,
            "--disable-build-servers", "-p:UseSharedCompilation=false")
    for project in ("src/Agni.Runtime", "web/wire"):
        run(ROOT, "pack", project, "-c", "Release", "--no-build", "--no-restore",
            "-o", feed, "-v:q")
    os.environ.update(NUGET_PACKAGES=str(work / "packages"),
                      NUGET_HTTP_CACHE_PATH=str(work / "http"), NUGET_FALLBACK_PACKAGES="")
    config = ET.fromstring("<configuration><packageSources><clear/></packageSources></configuration>")
    ET.SubElement(config[0], "add", key="sample", value=str(feed))
    for name in ("library", "quickstart", "permissions", "services"):
        source = ROOT / "web/library" if name == "library" else HERE / name
        folder = work / name
        folder.mkdir()
        for file in ("agni.toml", "web.agni" if name == "library" else "main.agni"):
            shutil.copyfile(source / file, folder / file)
        ET.ElementTree(config).write(folder / "nuget.config", encoding="utf-8")
        os.environ["AGNI_NUGET_CONFIG"] = str(folder / "nuget.config")
        run(folder, CLI, "add")
        if name == "library":
            run(folder, CLI, "build", "web.agni", "--pack")
            for package in (folder / "bin").glob("*.nupkg"):
                shutil.copyfile(package, feed / package.name)
        else:
            run(folder, CLI, "build", "main.agni", "--msbuild", "--assembly-name", "Example")
    shutil.copyfile(HERE / "quickstart/web.settings", work / "quickstart/web.settings")
