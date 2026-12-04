"""Build a closed-commit, self-contained SYNCORE Setup without installing it."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
import publish_portable as portable

CONFIG = "Codigo/scripts/installer-release.json"
ISS = "Codigo/installer/SynCore.iss"
SETUP_PATTERN = "SynCore-Setup-v{version}.exe"
APP_ID = "{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}"
CONTROLLER_PROJECT = "Codigo/src/SynCore.ControllerVirtualization/SynCore.ControllerVirtualization.csproj"
BROKER_PROJECT = "Codigo/src/SynCore.ControllerBroker/SynCore.ControllerBroker.csproj"


def prepare_fresh_directory(path):
    path = Path(path)
    if path.exists():
        shutil.rmtree(path)
    path.mkdir(parents=True)
    if any(path.iterdir()):
        raise ValueError("Fresh output directory is not empty: " + str(path))
    return path


def copy_tree_contents(source, destination):
    source, destination = Path(source).resolve(), Path(destination).resolve()
    if source == destination or source in destination.parents or destination in source.parents:
        raise ValueError("Refusing recursive or overlapping product copy")
    if not source.is_dir() or not any(source.iterdir()):
        raise ValueError("Required fresh output is missing: " + str(source))
    destination.mkdir(parents=True, exist_ok=True)
    if any(destination.iterdir()):
        raise ValueError("Refusing to copy onto a non-empty product tree: " + str(destination))
    for item in source.iterdir():
        target = destination / item.name
        shutil.copytree(item, target) if item.is_dir() else shutil.copy2(item, target)


def copy_helper_dependencies(helper, client):
    """The in-game Control Center runs from the broker Client folder, so every assembly it declares must be there."""
    deps = json.loads((helper / "SynCore.ControllerVirtualization.deps.json").read_bytes())
    for target in deps["targets"].values():
        for library in target.values():
            for asset in library.get("runtime", {}):
                name = Path(asset).name
                if not (helper / name).is_file():
                    raise ValueError("Controller helper dependency missing from build: " + name)
                shutil.copy2(helper / name, client / name)


def validate_payload_shape(payload, app_file_count):
    payload = Path(payload)
    if (payload / "BrokerPackage/BrokerPackage").exists():
        raise ValueError("Nested BrokerPackage is forbidden")
    forbidden = {"bin", "obj", "publish", "staging"}
    if any(path.is_dir() and path.name.lower() in forbidden for path in payload.rglob("*")):
        raise ValueError("Build or staging tree leaked into payload")
    count = sum(path.is_file() for path in payload.rglob("*"))
    package_count = sum(path.is_file() for path in (payload / "BrokerPackage").rglob("*"))
    expected_ceiling = app_file_count + package_count + len(portable.HELPER) + 8
    if count > expected_ceiling:
        raise ValueError(f"Payload file-count sanity check failed: {count}>{expected_ceiling}")
    return count


def validate_staged_hashes(fresh_app, fresh_helper, fresh_broker, payload):
    pairs = [
        (Path(fresh_app) / "SynCore.exe", Path(payload) / "SynCore.exe"),
        (Path(fresh_app) / "SynCore.dll", Path(payload) / "SynCore.dll"),
        (Path(fresh_helper) / "SynCore.ControllerVirtualization.exe", Path(payload) / "SynCore.ControllerVirtualization.exe"),
        (Path(fresh_broker) / "SynCore.ControllerBroker.dll", Path(payload) / "BrokerPackage/SynCore.ControllerBroker.dll"),
    ]
    for source, staged in pairs:
        if not source.is_file() or not staged.is_file() or sha256(source) != sha256(staged):
            raise ValueError("Fresh-output provenance mismatch: " + str(staged))
    return {staged.name: sha256(staged) for _, staged in pairs}


def copy_controller_runtime(runtime_source, destination, controller_sdk):
    runtime_source, destination = Path(runtime_source), Path(destination)
    major = controller_sdk.split(".", 1)[0] + "."
    shutil.copy2(runtime_source / "dotnet.exe", destination / "dotnet.exe")
    fxr_versions = [path for path in (runtime_source / "host/fxr").iterdir()
                    if path.is_dir() and path.name.startswith(major)]
    if not fxr_versions:
        raise ValueError("Matching controller host/fxr runtime is missing")
    fxr = max(fxr_versions, key=lambda path: tuple(map(int, path.name.split("."))))
    shutil.copytree(fxr, destination / "host/fxr" / fxr.name)
    for framework in (runtime_source / "shared").iterdir():
        if not framework.is_dir():
            continue
        versions = [path for path in framework.iterdir() if path.is_dir() and path.name.startswith(major)]
        if versions:
            version = max(versions, key=lambda path: tuple(map(int, path.name.split("."))))
            shutil.copytree(version, destination / "shared" / framework.name / version.name)
    if not (destination / "shared/Microsoft.NETCore.App").is_dir():
        raise ValueError("Matching Microsoft.NETCore.App runtime is missing")


def canonical(value):
    return (json.dumps(value, sort_keys=True, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def sha256(path):
    with open(path, "rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args], text=True, encoding="utf-8").strip()


def validate_source(root, expected_commit):
    head = git(root, "rev-parse", "HEAD")
    if not re.fullmatch(r"[0-9a-f]{40}", expected_commit) or head != expected_commit:
        raise ValueError("SourceCommit must equal the closed HEAD")
    if git(root, "status", "--porcelain", "--untracked-files=all"):
        raise ValueError("Source tree is dirty")
    return head


def setup_name(version):
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise ValueError("Installer version must be stable semantic version")
    return SETUP_PATTERN.format(version=version)


def find_iscc(explicit=None):
    candidates = [explicit, shutil.which("ISCC.exe"),
                  r"C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
                  r"C:\Program Files\Inno Setup 6\ISCC.exe"]
    return next((Path(value) for value in candidates if value and Path(value).is_file()), None)


def update_manifest(version, setup, commit, product_version, config):
    return {"schema": config["SchemaVersion"], "channel": config["Channel"], "version": version,
            "assetName": setup.name, "size": setup.stat().st_size, "sha256": sha256(setup),
            "sourceCommit": commit, "productVersion": product_version,
            "minimumUpdaterVersion": config["MinimumUpdaterVersion"]}


def build_controller_payload(root, payload, version, commit, controller_dotnet, hidmaestro_sdk, config):
    if subprocess.check_output([controller_dotnet, "--version"], text=True).strip() != config["ControllerDotnetSdk"]:
        raise ValueError("Use the pinned controller .NET SDK")
    hidmaestro_sdk = Path(hidmaestro_sdk).resolve()
    if not hidmaestro_sdk.is_file() or sha256(hidmaestro_sdk) != config["HidMaestroSdkSha256"]:
        raise ValueError("HIDMaestro SDK does not match the pinned external component")
    build_root = payload.parent / "controller-build"
    helper = prepare_fresh_directory(build_root / "helper")
    broker = prepare_fresh_directory(build_root / "broker")
    common = ["-c", "Release", "--no-restore", "--nologo", "-warnaserror",
              "-p:ContinuousIntegrationBuild=true", "-p:Version=" + version + ".0",
              "-p:InformationalVersion=" + version, "-p:SourceRevisionId=" + commit,
              "-p:PathMap=" + str(root) + "=/_/", "-p:HIDMaestroSdkPath=" + str(hidmaestro_sdk)]
    subprocess.run([controller_dotnet, "build", str(root / CONTROLLER_PROJECT), *common, "-o", str(helper)], cwd=root, check=True)
    subprocess.run([controller_dotnet, "build", str(root / BROKER_PROJECT), *common, "-o", str(broker)], cwd=root, check=True)
    for name in portable.HELPER:
        shutil.copy2(helper / name, payload / name)
    package = prepare_fresh_directory(payload / "BrokerPackage")
    client = package / "Client"
    client.mkdir()
    for name in portable.HELPER:
        shutil.copy2(helper / name, client / name)
    copy_helper_dependencies(helper, client)
    for name in ["SynCore.ControllerBroker.dll", "SynCore.ControllerBroker.deps.json",
                 "SynCore.ControllerBroker.runtimeconfig.json", "HIDMaestro.Core.dll"]:
        shutil.copy2(broker / name, package / name)
    cpu_vendor = root / "Codigo/tools/CpuTelemetry"
    vendor = json.loads((cpu_vendor / "VENDOR.json").read_bytes())
    for name, digest in vendor["Files"].items():
        if sha256(cpu_vendor / name) != digest:
            raise ValueError("CPU vendor hash mismatch: " + name)
    for name in vendor["Files"]:
        if name.endswith(".dll"):
            if sha256(broker / name) != sha256(cpu_vendor / name):
                raise ValueError("CPU runtime does not match approved vendor: " + name)
            shutil.copy2(broker / name, package / name)
    shutil.copy2(cpu_vendor / "CpuTelemetry.version", client / "CpuTelemetry.version")
    runtime_source = Path(controller_dotnet).resolve().parent
    runtime = package / "runtime"
    runtime.mkdir()
    copy_controller_runtime(runtime_source, runtime, config["ControllerDotnetSdk"])
    files = {path.relative_to(package).as_posix(): sha256(path)
             for path in sorted(package.rglob("*")) if path.is_file()}
    (package / "BROKER-PACKAGE.json").write_bytes(canonical({"Files": files}))
    return package


def publish(root, expected_commit, dotnet="dotnet", controller_dotnet=None, hidmaestro_sdk=None, iscc=None, hidhide_setup=None, gameinput_setup=None):
    config = json.loads((root / CONFIG).read_bytes())
    if config["AppId"] != APP_ID:
        raise ValueError("Installer AppId changed")
    head = validate_source(root, expected_commit)
    if subprocess.check_output([dotnet, "--version"], text=True).strip() != config["DotnetSdk"]:
        raise ValueError("Use the pinned .NET SDK")
    compiler = find_iscc(iscc)
    if compiler is None:
        raise FileNotFoundError("ISCC.exe not found; install Inno Setup 6 or pass --iscc")
    version = config["Version"]
    hidhide_setup = Path(hidhide_setup).resolve() if hidhide_setup else None
    if not hidhide_setup or not hidhide_setup.is_file() or sha256(hidhide_setup) != config["HidHideSetupSha256"]:
        raise ValueError("Official HidHide setup does not match the pinned external component")
    gameinput_setup = Path(gameinput_setup).resolve() if gameinput_setup else None
    if not gameinput_setup or not gameinput_setup.is_file() or sha256(gameinput_setup) != config["GameInputRedistSha256"]:
        raise ValueError("Official GameInput redistributable does not match the pinned external component")
    artifact_dir = root / "Codigo/artifacts/installer" / ("v" + version)
    final_dir = root / "Versiones" / ("v" + version + "-final")
    if artifact_dir.exists() or final_dir.exists():
        raise ValueError("Installer output already exists; never overwrite")
    stage_root = root / "Codigo/artifacts/installer-staging"
    stage_root.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix="v" + version + "-", dir=stage_root))
    payload = stage / "payload"
    output = stage / "output"
    output.mkdir()
    command = [dotnet, "publish", str(root / "Codigo/src/SynCore.App/SynCore.App.csproj"),
               "-c", "Release", "-r", "win-x64", "--self-contained", "true", "--no-restore", "-o", str(payload),
               "-p:PublishSingleFile=false", "-p:IncludeAllContentForSelfExtract=false", "-p:PublishReadyToRun=true",
               "-p:ErrorOnDuplicatePublishOutputFiles=false", "-p:DebugType=none", "-p:DebugSymbols=false", "-p:ContinuousIntegrationBuild=true",
               "-p:Version=" + version + ".0", "-p:InformationalVersion=" + version,
               "-p:SourceRevisionId=" + head, "-p:PathMap=" + str(root) + "=/_/", "-warnaserror", "--nologo"]
    subprocess.run(command, cwd=root, check=True)
    if not controller_dotnet or not hidmaestro_sdk:
        raise ValueError("Official releases require explicit controller SDK and HIDMaestro SDK paths")
    build_controller_payload(root, payload, version, head, controller_dotnet, hidmaestro_sdk, config)
    licenses = payload / "Licenses"
    licenses.mkdir()
    shutil.copy2(root / "Codigo/assets/Licenses/HIDMaestro-LICENSE.txt", licenses / "HIDMaestro-LICENSE.txt")
    shutil.copy2(root / "Codigo/assets/Licenses/HidHide-LICENSE.txt", licenses / "HidHide-LICENSE.txt")
    for name in ("GameInput-LICENSE.txt", "GameInput-NOTICE.txt"):
        shutil.copy2(root / "Codigo/assets/Licenses" / name, licenses / name)
    dependencies = payload / "Dependencies"
    dependencies.mkdir()
    shutil.copy2(hidhide_setup, dependencies / "HidHide_1.5.230_x64.exe")
    shutil.copy2(gameinput_setup, dependencies / "GameInputRedist.msi")
    cpu_vendor = root / "Codigo/tools/CpuTelemetry"
    shutil.copy2(cpu_vendor / "PawnIO_setup.exe", dependencies / "PawnIO_setup.exe")
    for name in ("LICENSE-LibreHardwareMonitor.txt", "THIRD-PARTY-NOTICES.txt", "LICENSE-PawnIO.txt", "CPU-DEPENDENCIES.md"):
        shutil.copy2(cpu_vendor / name, licenses / name)
    for name in ["setup-own-telemetry.ps1", "setup-cpu-temperature.ps1", "install-controller-device-broker.ps1", "remove-controller-device-broker.ps1",
                 "provision-syncore-hidhide.ps1", "setup-controller-device-broker.ps1"]:
        shutil.copy2(root / "Codigo/scripts" / name, payload / name)
    portable.verify_versions(payload, version, head, head)
    package = {"SchemaVersion": 2, "Release": "v" + version, "Version": version, "SourceCommit": head,
               "ProductVersion": version + "+" + head, "BrokerSourceCommit": head,
               "Channel": "stable", "Deployment": "Per-machine Setup", "Files": portable.inventory(payload)}
    (payload / "package.json").write_bytes(canonical(package))
    portable.verify_folder(payload)
    iss_command = [str(compiler), "/Qp", "/DPayloadDir=" + str(payload), "/DOutputDir=" + str(output),
                   "/DAppVersion=" + version, "/DSourceCommit=" + head, str(root / ISS)]
    subprocess.run(iss_command, cwd=root, check=True)
    setup = output / setup_name(version)
    if not setup.is_file():
        raise FileNotFoundError("Inno Setup did not produce the expected asset")
    manifest = update_manifest(version, setup, head, version + "+" + head, config)
    (output / "update.json").write_bytes(canonical(manifest))
    (output / (setup.name + ".sha256")).write_text(manifest["sha256"] + "  " + setup.name + "\n", encoding="ascii")
    shutil.copy2(payload / "package.json", output / "package.json")
    validate_source(root, head)
    artifact_dir.parent.mkdir(parents=True, exist_ok=True)
    final_dir.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(output, final_dir)
    stage.rename(artifact_dir)
    print(json.dumps({"Setup": str(final_dir / setup.name), "Sha256": manifest["sha256"],
                      "SourceCommit": head, "ProductVersion": manifest["productVersion"]}, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--controller-dotnet", required=True)
    parser.add_argument("--hidmaestro-sdk", required=True)
    parser.add_argument("--iscc")
    parser.add_argument("--hidhide-setup", required=True)
    parser.add_argument("--gameinput-setup", required=True)
    args = parser.parse_args()
    publish(Path(__file__).resolve().parents[2], args.source_commit, args.dotnet,
            args.controller_dotnet, args.hidmaestro_sdk, args.iscc, args.hidhide_setup, args.gameinput_setup)
