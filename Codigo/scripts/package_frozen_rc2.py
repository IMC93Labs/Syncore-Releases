"""Package approved RC2 with the existing Inno installer; never build application code."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess

import publish_installer as installer

APPROVED_MANIFEST = '1D56D3F27BD6C72DFA35C733392F6F0DCC2322168F3C8E3C74AEFD17BF319BCA'


def verify_frozen(source, expected_manifest=APPROVED_MANIFEST):
    source = Path(source).resolve()
    manifest = source / 'SHA256.json'
    if installer.sha256(manifest) != expected_manifest.upper():
        raise ValueError('Frozen manifest differs from approved RC2')
    entries = json.loads(manifest.read_bytes())
    names = set()
    for entry in entries:
        name = entry['Path']
        target = (source / name).resolve()
        if source not in target.parents or name.casefold() in names:
            raise ValueError('Invalid or duplicate frozen path: ' + name)
        names.add(name.casefold())
        if target.stat().st_size != entry['Bytes'] or installer.sha256(target) != entry['SHA256'].upper():
            raise ValueError('Frozen file mismatch: ' + name)
    actual = {p.relative_to(source).as_posix().casefold() for p in source.rglob('*') if p.is_file()}
    if actual != names | {'sha256.json'}:
        raise ValueError('Unexpected or missing files in frozen release')
    return entries


def stage_payload(root, source, destination, expected_manifest=APPROVED_MANIFEST, version='2.1.0'):
    installer.setup_name(version)
    entries = verify_frozen(source, expected_manifest)
    installer.copy_tree_contents(source, destination)
    # Installed paths remain those used by the existing installer and broker.
    client = destination / 'BrokerPackage/Client'
    for name in installer.portable.HELPER:
        shutil.copy2(client / name, destination / name)
    for name in ('install-controller-device-broker.ps1', 'remove-controller-device-broker.ps1',
                 'provision-syncore-hidhide.ps1', 'setup-controller-device-broker.ps1'):
        shutil.copy2(root / 'Codigo/scripts' / name, destination / name)
    config = json.loads((root / installer.CONFIG).read_bytes())
    dependency = root / 'Codigo/artifacts/external/HidHide_1.5.230_x64.exe'
    if installer.sha256(dependency) != config['HidHideSetupSha256']:
        raise ValueError('Official HidHide dependency hash mismatch')
    (destination / 'Dependencies').mkdir()
    shutil.copy2(dependency, destination / 'Dependencies' / dependency.name)
    for name in ('HIDMaestro-LICENSE.txt', 'HidHide-LICENSE.txt'):
        target = destination / 'Licenses' / name
        if not target.exists():
            shutil.copy2(root / 'Codigo/assets/Licenses' / name, target)
    package = {'SchemaVersion': 2, 'Release': 'v' + version, 'Version': version,
               'Channel': 'candidate', 'Deployment': 'Per-machine Setup',
               'FrozenManifestSha256': expected_manifest.upper(),
               'SourceProvenance': json.loads((source / 'SOURCE-PROVENANCE.json').read_bytes()),
               'Files': installer.portable.inventory(destination)}
    (destination / 'package.json').write_bytes(installer.canonical(package))
    for entry in entries:
        if installer.sha256(destination / entry['Path']) != entry['SHA256'].upper():
            raise ValueError('Staging changed approved bytes: ' + entry['Path'])
    return package


def package(root, source, output, expected_manifest=APPROVED_MANIFEST, version='2.1.0'):
    installer.setup_name(version)
    source, output = Path(source).resolve(), Path(output).resolve()
    if output.exists() or source == output or source in output.parents or output in source.parents:
        raise ValueError('Output must be new and independent from RC2')
    compiler = installer.find_iscc()
    if compiler is None:
        raise FileNotFoundError('Inno Setup compiler unavailable')
    verify_frozen(source, expected_manifest)
    output.mkdir(parents=True)
    payload = output / 'payload'
    metadata = stage_payload(root, source, payload, expected_manifest, version)
    command = [str(compiler), '/Qp', '/DPayloadDir=' + str(payload),
               '/DOutputDir=' + str(output), '/DAppVersion=' + version,
               '/DSourceCommit=' + metadata['SourceProvenance']['head'],
               str(root / installer.ISS)]
    with (output / 'compile.log').open('w', encoding='utf-8') as log:
        subprocess.run(command, cwd=root, stdout=log, stderr=subprocess.STDOUT, check=True)
    setup = output / installer.setup_name(version)
    verify_frozen(source, expected_manifest)
    result = {'Installer': str(setup), 'SHA256': installer.sha256(setup),
              'Bytes': setup.stat().st_size, 'FrozenFilesVerified': len(verify_frozen(source, expected_manifest)),
              'FrozenManifestSHA256': expected_manifest.upper(), 'Rebuilt': False, 'Published': False,
              'PackagingFiles': installer.portable.inventory(payload)}
    (output / 'INTEGRIDAD.json').write_bytes(installer.canonical(result))
    (output / (setup.name + '.sha256')).write_text(result['SHA256'] + '  ' + setup.name + '\n', encoding='ascii')
    provenance = metadata['SourceProvenance']
    if provenance['publishedVersion'] == version:
        config = json.loads((root / installer.CONFIG).read_bytes())
        manifest = installer.update_manifest(version, setup, provenance['head'],
                                             version+'+' + provenance['head'], config)
        (output / 'update.json').write_bytes(installer.canonical(manifest))
    print(json.dumps({key: value for key, value in result.items() if key != 'PackagingFiles'}, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--version', default='2.1.0', help='Explicit frozen product version; no application rebuild')
    parser.add_argument('--manifest-sha256', default=APPROVED_MANIFEST,
                        help='Explicit approved hash of a new freeze; RC2 remains the default')
    args = parser.parse_args()
    package(Path(__file__).resolve().parents[2], args.source, args.output, args.manifest_sha256, args.version)
