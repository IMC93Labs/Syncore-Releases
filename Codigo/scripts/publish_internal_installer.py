"""Build a clean, closed-commit internal SYNCORE installer with the production pipeline."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

import publish_installer as publisher


def publish(root, commit, version, label, visible_name, setup_name, dotnet,
            controller_dotnet, hidmaestro_sdk, iscc=None, artifact_label=None):
    config = json.loads((root / publisher.CONFIG).read_bytes())
    if config["AppId"] != publisher.APP_ID:
        raise ValueError("Installer AppId changed")
    head = publisher.validate_source(root, commit)
    if subprocess.check_output([dotnet, "--version"], text=True).strip() != config["DotnetSdk"]:
        raise ValueError("Use the pinned .NET SDK")
    compiler = publisher.find_iscc(iscc)
    if compiler is None:
        raise FileNotFoundError("ISCC.exe not found")
    slug = f"v{version}-{label}"
    artifact_dir = root / "Codigo/artifacts/installer" / (artifact_label or slug)
    final_dir = root / "Versiones" / slug
    if artifact_dir.exists() or final_dir.exists():
        raise ValueError("Internal installer output already exists; never overwrite")
    staging = root / "Codigo/artifacts/installer-staging"
    staging.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix=slug + "-", dir=staging))
    fresh_app = publisher.prepare_fresh_directory(stage / "fresh-app")
    payload = publisher.prepare_fresh_directory(stage / "payload")
    output = publisher.prepare_fresh_directory(stage / "output")
    product_version = f"{version}+{head}"
    app_project = root / "Codigo/src/SynCore.App/SynCore.App.csproj"
    controller_projects = [root / publisher.CONTROLLER_PROJECT, root / publisher.BROKER_PROJECT]
    subprocess.run([dotnet, "clean", str(app_project), "-c", "Release", "--nologo"], cwd=root, check=True)
    subprocess.run([dotnet, "restore", str(app_project), "-p:NuGetAudit=false", "--nologo"], cwd=root, check=True)
    for project in controller_projects:
        subprocess.run([controller_dotnet, "clean", str(project), "-c", "Release", "--nologo",
                        "-p:HIDMaestroSdkPath=" + str(hidmaestro_sdk)], cwd=root, check=True)
        subprocess.run([controller_dotnet, "restore", str(project), "--nologo", "-p:NuGetAudit=false",
                        "-p:HIDMaestroSdkPath=" + str(hidmaestro_sdk)], cwd=root, check=True)
    command = [dotnet, "publish", str(root / "Codigo/src/SynCore.App/SynCore.App.csproj"),
               "-c", "Release", "-r", "win-x64", "--self-contained", "true", "--no-restore", "-o", str(fresh_app),
               "-p:PublishSingleFile=false", "-p:IncludeAllContentForSelfExtract=false", "-p:PublishReadyToRun=true",
               "-p:DebugType=none", "-p:DebugSymbols=false", "-p:ContinuousIntegrationBuild=true",
               "-p:Version=" + version + ".0", "-p:InformationalVersion=" + version,
               "-p:SourceRevisionId=" + head, "-p:PathMap=" + str(root) + "=/_/", "-warnaserror", "--nologo"]
    subprocess.run(command, cwd=root, check=True)
    app_file_count = sum(path.is_file() for path in fresh_app.rglob("*"))
    publisher.copy_tree_contents(fresh_app, payload)
    publisher.build_controller_payload(root, payload, version, head, controller_dotnet, hidmaestro_sdk, config)
    for name in ["install-controller-device-broker.ps1", "remove-controller-device-broker.ps1",
                 "provision-syncore-hidhide.ps1", "setup-controller-device-broker.ps1"]:
        shutil.copy2(root / "Codigo/scripts" / name, payload / name)
    publisher.validate_staged_hashes(fresh_app, stage / "controller-build/helper",
                                     stage / "controller-build/broker", payload)
    publisher.validate_payload_shape(payload, app_file_count)
    publisher.portable.verify_versions(payload, version, head, head)
    package = {"SchemaVersion": 2, "Release": slug, "Version": version, "VisibleVersion": visible_name,
               "SourceCommit": head, "ProductVersion": product_version, "BrokerSourceCommit": head,
               "Channel": "internal", "Deployment": "Per-machine Setup", "Files": publisher.portable.inventory(payload)}
    (payload / "package.json").write_bytes(publisher.canonical(package))
    publisher.portable.verify_folder(payload)
    command = [str(compiler), "/Qp", "/DPayloadDir=" + str(payload), "/DOutputDir=" + str(output),
               "/DAppVersion=" + version, "/DSourceCommit=" + head,
               "/DVisibleAppName=" + visible_name, "/DSetupBaseName=" + Path(setup_name).stem,
               str(root / publisher.ISS)]
    subprocess.run(command, cwd=root, check=True)
    setup = output / setup_name
    if not setup.is_file():
        raise FileNotFoundError("Inno Setup did not produce the expected internal installer")
    manifest = publisher.update_manifest(version, setup, head, product_version,
                                         {**config, "Channel": "internal"})
    manifest["visibleVersion"] = visible_name
    (output / "update.json").write_bytes(publisher.canonical(manifest))
    shutil.copy2(payload / "package.json", output / "package.json")
    publisher.validate_source(root, head)
    setup_size = setup.stat().st_size
    shutil.copytree(output, final_dir)
    stage.rename(artifact_dir)
    print(json.dumps({"Setup": str(final_dir / setup.name), "Sha256": manifest["sha256"],
                      "Bytes": setup_size, "SourceCommit": head}, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-commit", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--label", required=True)
    parser.add_argument("--visible-name", required=True)
    parser.add_argument("--setup-name", required=True)
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--controller-dotnet", required=True)
    parser.add_argument("--hidmaestro-sdk", required=True)
    parser.add_argument("--iscc")
    parser.add_argument("--artifact-label")
    args = parser.parse_args()
    publish(Path(__file__).resolve().parents[2], args.source_commit, args.version, args.label,
            args.visible_name, args.setup_name, args.dotnet, args.controller_dotnet,
            args.hidmaestro_sdk, args.iscc, args.artifact_label)
