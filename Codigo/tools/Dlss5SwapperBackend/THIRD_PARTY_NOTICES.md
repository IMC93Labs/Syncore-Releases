# SYNCORE headless Swapper backend

DLSS5-Swapper 2.2.9, commit `9fb0b7c3563d350aa46eaa01d3e5ca4cbab4a7cb`.
Copyright (c) 2026 Rakan Alkhaldi. MIT.
Project: https://github.com/rakanki911/DLSS5-Swapper
The complete original license is included in `upstream/LICENSE`.
Original sources are retained under `upstream/src`; localized compatibility and
transaction changes are listed in `upstream/pin.json`. SYNCORE's wrappers are separate.

Node.js 24.19.0 is redistributed with its complete license and third-party
notices in `runtime/NODE-LICENSE.txt`. The official Windows archive was checked
against Node's published SHASUMS256.txt (SHA256
`57f71ab3652e797d84acddc79c81cc9ff1c6ddb2a1974cdb83f00fee9bff4c73`).

The exact npm dependency tree and registry integrity digests are recorded in
`package-lock.json`. extract-zip 2.0.1 and its transitive packages retain their
LICENSE files in node_modules. MIT/BSD notices remain with each package.
No npm lifecycle scripts or Electron installation are required.

7-Zip 26.03 is a separate, unmodified extraction process used only to read the
verified upstream distribution and ReShade installer archives as data, never to execute them. Copyright 1999-2026
Igor Pavlov; LGPL with the separately listed BSD/unRAR terms. Its full notices
are in `runtime/7zip/License.txt`; the exact corresponding source archive and
official URL/digest are included in `runtime/7zip/7z2603-src.tar.xz` and SOURCE.json.
Installer archive SHA256: `0859c524b8a63551848f0c246abddcb1d0b7b656b0fbfe879f8d85e61a9e6edd`.
No LGPL implementation is copied or linked into SYNCORE's code.

## External rendering components

No Feeder, RenoDX, ReShade, OptiScaler, NVIDIA NR binary, dgVoodoo or Lumenite
runtime is bundled in the SYNCORE publication. On eligible GPUs, payload data
is extracted from a verified original Swapper distribution when already cached.
On a cold installation it is reconstructed from the fixed URLs and archive/file
hashes in component-sources.json, retaining the existing consumer/Feeder versions.
RTX 40 and RTX 50 models have separate cache identities; the RTX 40 model is a
community-modified runtime, not official NVIDIA RTX 40 support.
ReShade is read with 7-Zip as an archive during acquisition, not run.
The ReShade framework headers are CC0-1.0; VORT shaders are MIT, Copyright
(c) 2023 vortigern11. Their source notices and VORT-LICENSE.txt are retained.
Lumenite remains downloaded directly from its author under its own terms.
yauzl 2.10.0 was already part of the locked dependency tree and is now declared
explicitly because component acquisition reads selected ZIP members through it.
The integration sandbox used genuine components without loading them in a game.
Test fixtures are excluded from the application publication.

Their independent terms are documented by the original project in
`upstream/THIRD_PARTY_NOTICES.md`. Swapper's MIT license does not relicense
these components. Real route deployment must preserve each download's
license, notices, pinned digest and distribution conditions, including GPL
conditions where applicable. No consumer or NVIDIA runtime code is copied into SYNCORE.

## Invisible control add-on

`native/control.cpp` derives its bounded pipe transport from Swapper's MIT
overlay.cpp; the three original adapter headers and license accompany it.
It includes no Chromium surface, overlay renderer, hotkeys or input capture.
The exact-build callback adapter is experimental, not a public RenoDX API.
Only consumer 6.5.3 with its pinned SHA256 is accepted.
The RenoDX project is MIT (Carlos Lopez Jr.); its original license is included
in `native/LICENSE-RenoDX.txt`: https://github.com/clshortfuse/renodx.
This does not relicense NVIDIA binaries or imply official NVIDIA support.
ReShade SDK 6.8.0 (revision 18deaa52de0c425a78b329e9cb3c497281cd00ec,
BSD-3-Clause OR MIT) and ImGui 1.92.5 (revision
3912b3d9a9c1b3f17431aebafd86d2f40ee6e59c, MIT) are build dependencies.
Their full licenses accompany the add-on. The current control bridge was rebuilt
with Zig 0.15.2, official Windows archive SHA256
3a0ed1e8799a2f8ce2a6e6290a9ff22e6906f8227865911fb7ddedc3cc14cb0c.

Native DX11 mirror: DLSS 5 Bridge v1.4.12, Copyright (c) 2026 NIGos, MIT.
Source/release: https://github.com/NIGos/dlss5-bridge/releases/tag/v1.4.12.
The unmodified addon is bundled as `native/dlss5-bridge.addon64`, SHA256
4f2acecc1026ae89ac0b92767be66ceea2662ad0ef88710b89c7da7840d548d4.
Its full MIT notice accompanies it in `native/LICENSE-NativeMirror.txt`.
SYNCORE configures `ngx_loader=1` to leave NVIDIA's loader unmodified;
the consumer's original callback remains the NR control authority.

Future About entry: **DLSS5-Swapper — Rakan Alkhaldi — MIT**, with the project
link and these local notices. This phase adds the notices, not another About UI.
