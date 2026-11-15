"""Closed-commit portable publisher. Python standard library + .NET SDK, no installation changes."""
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile


CONFIG = "Codigo/scripts/rc10-release.json"
ASSET = "GameSyncHub-win-x64.zip"
HELPER = ["SynCore.ControllerVirtualization.exe", "SynCore.ControllerVirtualization.dll",
          "SynCore.ControllerVirtualization.deps.json", "SynCore.ControllerVirtualization.runtimeconfig.json",
          "HIDMaestro.Core.dll", "SDL3.dll", "SDL3-LICENSE.txt"]


def sha(path):
    with open(path, "rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def canonical(value):
    return (json.dumps(value, sort_keys=True, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args], text=True, encoding="utf-8").strip()


def check_source(root, release, expected, config):
    if release != config["Release"] or not re.fullmatch(r"v" + re.escape(config["Version"]) + r"(?:-rc[1-9][0-9]*)?", release):
        raise ValueError("Release does not match committed release configuration")
    head = git(root, "rev-parse", "HEAD")
    if head != expected or head == config["BrokerSourceCommit"]:
        raise ValueError("SourceCommit must be the new closed HEAD, never the protected prior commit")
    if git(root, "log", "-1", "--format=%H", "--", CONFIG) != head:
        raise ValueError("The release configuration must be closed in the source commit being published")
    if git(root, "diff", "HEAD", "--name-only"):
        raise ValueError("Tracked source tree is dirty")
    untracked = git(root, "ls-files", "--others", "--exclude-standard").splitlines()
    if set(untracked) - set(config["ExcludedUntracked"]):
        raise ValueError("Untracked source inputs: " + repr(untracked))
    return head


def product_version(path):
    """Read PE string version resources without loading or executing the assembly."""
    api = ctypes.WinDLL("version", use_last_error=True)
    api.GetFileVersionInfoSizeW.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(wintypes.DWORD)]
    api.GetFileVersionInfoSizeW.restype = wintypes.DWORD
    api.GetFileVersionInfoW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
    api.VerQueryValueW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR, ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(wintypes.UINT)]
    size = api.GetFileVersionInfoSizeW(str(path), None)
    if not size:
        raise ValueError("Missing PE version: " + str(path))
    data = ctypes.create_string_buffer(size)
    if not api.GetFileVersionInfoW(str(path), 0, size, data):
        raise ctypes.WinError(ctypes.get_last_error())
    pointer, length = ctypes.c_void_p(), wintypes.UINT()
    if not api.VerQueryValueW(data, "\\VarFileInfo\\Translation", ctypes.byref(pointer), ctypes.byref(length)):
        raise ValueError("Missing version translation")
    language, codepage = ctypes.cast(pointer, ctypes.POINTER(ctypes.c_ushort))[:2]
    key = f"\\StringFileInfo\\{language:04x}{codepage:04x}\\ProductVersion"
    if not api.VerQueryValueW(data, key, ctypes.byref(pointer), ctypes.byref(length)):
        raise ValueError("Missing ProductVersion")
    return ctypes.wstring_at(pointer.value)


def verify_versions(folder, version, commit, broker_commit, reader=product_version):
    expected = version + "+" + commit
    for name in ["SynCore.exe", "SynCore.dll", "SynCore.Core.dll", "SynCore.Infrastructure.dll", "SynCore.LegacyImport.dll"]:
        if reader(folder / name) != expected:
            raise ValueError("Embedded version/commit mismatch: " + name)
    for name in ["SynCore.ControllerVirtualization.exe", "SynCore.ControllerVirtualization.dll",
                 "BrokerPackage/SynCore.ControllerBroker.dll", "BrokerPackage/Client/SynCore.ControllerVirtualization.dll"]:
        if reader(folder / name) != version + "+" + broker_commit:
            raise ValueError("Helper/broker release provenance mismatch: " + name)


def inventory(folder):
    result = []
    for path in sorted(folder.rglob("*"), key=lambda p: p.relative_to(folder).as_posix()):
        if path.is_symlink():
            raise ValueError("Links are not publishable")
        if path.is_file() and path.name != "package.json":
            result.append({"Path": path.relative_to(folder).as_posix(), "Sha256": sha(path), "Size": path.stat().st_size})
    return result


def deterministic_zip(folder, target):
    with zipfile.ZipFile(target, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in sorted(folder.rglob("*")):
            if not path.is_file():
                continue
            info = zipfile.ZipInfo(path.relative_to(folder).as_posix(), (2000, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            with path.open("rb") as source, archive.open(info, "w", force_zip64=True) as output:
                shutil.copyfileobj(source, output, 1024 * 1024)


def verify_folder(folder, reader=product_version):
    manifest = json.loads((folder / "package.json").read_bytes())
    if inventory(folder) != manifest["Files"]:
        raise ValueError("Published inventory/hash mismatch")
    verify_versions(folder, manifest["Version"], manifest["SourceCommit"], manifest["BrokerSourceCommit"], reader)
    deps = json.loads((folder / "SynCore.deps.json").read_bytes())
    names = {entry["Path"] for entry in manifest["Files"]}
    for target in deps["targets"].values():
        for library in target.values():
            for section in ["runtime", "native", "resources"]:
                for name, details in library.get(section, {}).items():
                    filename = name.split("/")[-1]
                    relative = details.get("locale", "") + "/" + filename if section == "resources" else filename
                    if filename != "_._" and name not in names and relative not in names:
                        raise ValueError("Missing published dependency: " + name)
    return manifest


def publish(root, release, expected, dotnet="dotnet"):
    config = json.loads((root / CONFIG).read_bytes())
    head = check_source(root, release, expected, config)
    if subprocess.check_output([dotnet, "--version"], text=True).strip() != config["DotnetSdk"]:
        raise ValueError("Use the SDK pinned by the release configuration")
    target = root / "Versiones" / release
    artifacts = root / "Codigo/artifacts/releases" / release
    if target.exists() or artifacts.exists():
        raise ValueError("Release already exists; never overwrite")
    baseline = root / "Versiones/v1.1.0-rc9"
    if sha(baseline / "BrokerPackage/BROKER-PACKAGE.json") != config["BrokerInventorySha256"]:
        raise ValueError("Protected broker inventory changed")
    broker = json.loads((baseline / "BrokerPackage/BROKER-PACKAGE.json").read_bytes())
    for name, digest in broker["Files"].items():
        if sha(baseline / "BrokerPackage" / name) != digest:
            raise ValueError("Protected broker file changed: " + name)
    for name in HELPER:
        if sha(baseline / name) != sha(baseline / "BrokerPackage/Client" / name):
            raise ValueError("Root helper differs from pinned protected client")
    staging_root = root / "Codigo/artifacts/publish-staging"
    staging_root.mkdir(parents=True, exist_ok=True)
    # Failed output remains isolated for inspection, never appears under Versiones/<release>.
    staging = Path(tempfile.mkdtemp(prefix=release + "-", dir=staging_root))
    folder = staging / "app"
    command = [dotnet, "publish", str(root / "Codigo/src/SynCore.App/SynCore.App.csproj"),
               "-c", "Release", "-r", "win-x64", "--self-contained", "true", "--no-restore", "-o", str(folder),
               "-p:PublishSingleFile=false", "-p:IncludeAllContentForSelfExtract=false", "-p:PublishReadyToRun=true",
               "-p:DebugType=none", "-p:DebugSymbols=false", "-p:ContinuousIntegrationBuild=true",
               "-p:Version=" + config["Version"] + ".0", "-p:InformationalVersion=" + config["Version"],
               "-p:SourceRevisionId=" + head, "-p:PathMap=" + str(root) + "=/_/", "-warnaserror", "--nologo"]
    with (staging / "publish.log").open("w", encoding="utf-8") as log:
        subprocess.run(command, cwd=root, stdout=log, stderr=subprocess.STDOUT, check=True)
    shutil.copytree(baseline / "BrokerPackage", folder / "BrokerPackage")
    for name in HELPER:
        shutil.copy2(baseline / name, folder / name)
    for name in ["install-controller-device-broker.ps1", "remove-controller-device-broker.ps1", "provision-syncore-hidhide.ps1"]:
        shutil.copy2(root / "Codigo/scripts" / name, folder / name)
    verify_versions(folder, config["Version"], head, config["BrokerSourceCommit"])
    manifest = {"SchemaVersion": 2, "Release": release, "Version": config["Version"], "SourceCommit": head,
                "ProductVersion": config["Version"] + "+" + head, "BrokerSourceCommit": config["BrokerSourceCommit"],
                "PublishedAt": git(root, "show", "-s", "--format=%cI", head), "Channel": config["Channel"], "DotnetSdk": config["DotnetSdk"],
                "Deployment": "Self-contained win-x64 folder; broker pinned to RC9; administrative changes require Setup",
                "ExcludedUntracked": config["ExcludedUntracked"], "Files": inventory(folder)}
    (folder / "package.json").write_bytes(canonical(manifest))
    verify_folder(folder)
    deterministic_zip(folder, staging / ASSET)
    update = {"schemaVersion": 2, "version": config["Version"], "channel": config["Channel"], "asset": ASSET,
              "sha256": sha(staging / ASSET), "sourceCommit": head, "publishedAt": manifest["PublishedAt"],
              "minimumUpdaterVersion": "1.1.0"}
    (staging / "update.json").write_bytes(canonical(update))
    check_source(root, release, head, config)
    artifacts.parent.mkdir(parents=True, exist_ok=True)
    target.parent.mkdir(parents=True, exist_ok=True)
    folder.rename(target)
    staging.rename(artifacts)
    print(json.dumps({"Exe": str(target / "SynCore.exe"), "Bytes": (target / "SynCore.exe").stat().st_size,
                      "Sha256": sha(target / "SynCore.exe"), "SourceCommit": head,
                      "ProductVersion": product_version(target / "SynCore.exe"), "Artifacts": str(artifacts)}, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--release", required=True)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--dotnet", default="dotnet")
    options = parser.parse_args()
    publish(Path(__file__).resolve().parents[2], options.release, options.source_commit, options.dotnet)
