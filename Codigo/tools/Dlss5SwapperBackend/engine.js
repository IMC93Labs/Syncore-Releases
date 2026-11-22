'use strict';
// SYNCORE boundary only. Scanning, route policy and transactions remain upstream.
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const scan = require('./upstream/src/core/scan');
const routes = require('./upstream/src/shared/install-routes');
const compatibility = require('./upstream/src/core/compatibility');
const backend = require('./upstream/src/core/backend-manager');
const core = require('./upstream/src/core/apply');
const journal = require('./upstream/src/core/file-journal');
const protocol = require('./upstream/src/overlay-protocol');
const ini = require('./upstream/src/core/feeder-config');
const diagnostics = require('./upstream/src/core/diagnostics');
const payloadProvider=require('./payload');
const liveControl=require('./live-control');
const bridgePin=JSON.parse(fs.readFileSync(path.join(__dirname,'native/pin.json'),'utf8').replace(/^\uFEFF/,''));
const inputDiagnostics=require('./input-diagnostics');
const nativeMirror=require('./native-mirror');
const unityDepth=require('./unity-depth-config');
const pin = JSON.parse(fs.readFileSync(path.join(__dirname, 'upstream/pin.json'), 'utf8').replace(/^\uFEFF/, ''));
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
let backendHash;
function installedHash(){
  if(backendHash)return backendHash;
  const files=['index.js','server.js','engine.js','payload.js','component-payload.js','component-sources.json','live-control.js','live-session.js','package-lock.json','runtime/node.exe','runtime/7zip/7z.exe','runtime/7zip/7z.dll'];
  for(const folder of ['upstream/src/core','upstream/src/shared'])for(const name of fs.readdirSync(path.join(__dirname,folder)))if(name.endsWith('.js'))files.push(folder+'/'+name);
  files.push('upstream/src/overlay-protocol.js','native/pin.json', 'native/'+bridgePin.file);
  files.push('input-diagnostics.js','native/diagnostics-pin.json','native/syncore-input-diagnostics.addon64');
  files.push('unity-depth-config.js','native-mirror.js','launch-environment.js','native/dlss5-bridge.addon64');
  return backendHash=crypto.createHash('sha256').update(files.sort().map(file=>file+':'+hash(path.join(__dirname,file))).join('\n')).digest('hex');
}
const fail = (code, message = code) => { throw Object.assign(new Error(message), { code }); };
const methods = ['GetVersion','AnalyzeGame','GetCompatibility','PrepareGame','ValidatePreparation','RepairGame','UpdatePreparation','RestoreOriginals','GetInstalledRoute','GetRuntimeStatus','SetNeuralRendering','GetNeuralRenderingState','GetDiagnostics','OpenRuntimeSession','CloseRuntimeSession','GetPreparationState','GetLaunchEnvironment','FinishRuntimeVerification','RecoverPreparation'];
function createEngine(options = {}) {
  const bridges=new Map();
  const phases=new Map();
  const layer=require('./upstream/src/core/vulkan-layer');
  const layerDirectory=dir=>options.vulkanDirectory||path.join(options.assertSandbox?path.dirname(dir):payloadProvider.defaultRoot(),'ReShade-Vulkan');
  const layerOptions=dir=>({registryRunner:options.registryRunner,vulkanLock:options.vulkanLock,vulkanDirectory:layerDirectory(dir)});
  const externalRecovery=dir=>layer.recovery({targetDir:layerDirectory(dir),runner:options.registryRunner,lock:options.vulkanLock});
  const consumerDirectory=(dir,m)=>path.join(path.dirname(path.join(dir,m.game.exe)),m.game.bitness===32?'host64':'');
  const receiptFile = dir => journal.safePath(dir, '_DLSS5_Backup/syncore-receipt.json');
  const transaction = (dir, work) => journal.transaction(dir, work, { join: true });
  async function saveReceipt(dir, receipt) { await journal.capture(dir, receiptFile(dir)); await journal.atomicJson(receiptFile(dir), receipt); }
  function game(args) {
    if (!args || typeof args.gameDir !== 'string' || !path.isAbsolute(args.gameDir)) fail('InvalidPath');
    const dir = fs.realpathSync(args.gameDir);
    if (options.assertSandbox) options.assertSandbox(dir);
    return dir;
  }
  async function analyze(args) {
    const dir = game(args), result = await scan.scanGame(dir, {
      apiCacheRoot: path.join(options.assertSandbox ? path.dirname(dir) : payloadProvider.defaultRoot(), 'ApiEvidence')
    });
    // Prefer an already resolved executable only if it is one of the original scanner candidates.
    if (args.executable) {
      const candidate = result.exeCandidates.find(c => path.resolve(c.path).toLowerCase() === path.resolve(args.executable).toLowerCase());
      if (candidate?.api && !/launcher/i.test(candidate.name)) result.chosen = candidate;
    }
    const target = result.chosen;
    // A DLL added by us is not evidence of a native-DLSS game.
    if(nativeMirror.applicable(result))target.hasNativeDlss=true;
    const antiCheat = compatibility.hasAntiCheat(dir, target?.path || dir) || extraProtection(dir);
    const offered=target?routes.routesFor(target):[];
    const automatic=(target?.bitness===64&&((target?.api==='dxgi'&&['DirectX 11','DirectX 12'].includes(target?.apiLabel))||['opengl','d3d9','vulkan'].includes(target?.api)))||
      (target?.bitness===32&&((target.api==='dxgi'&&target.apiLabel==='DirectX 11')||['opengl','d3d9','vulkan'].includes(target.api)));
    const capabilities=Object.fromEntries(['native','feeder','optiscaler','renodx'].map(route=>{const supported=automatic&&offered.includes(route)&&['native','feeder'].includes(route);return [route,{supportsPreparation:supported,supportsHotToggle:supported,supportsRuntimeReadback:supported,physicalNRVerified:false,bitness:target?.bitness||null}];}));
    // Only routes already allowed by upstream guards; prefer the reviewed live consumer.
    return { ...result, routeCapabilities:capabilities, antiCheat: !!antiCheat, routes: offered,
      recommendedRoute: target && !antiCheat ? nativeMirror.applicable(result)?'native':routes.recommendedRoute(result) : null,
      compatibility: antiCheat ? 'BlockedAntiCheat' : !target ? 'NoExecutable' : !target.api ? 'UnsupportedApi' : 'Analyzed',
      conflict: target ? compatibility.targetIssue(dir, target.path) : null,
      session: { store: typeof args.store === 'string' ? args.store : null, pid: Number.isInteger(args.pid) && args.pid > 0 ? args.pid : null },
      preparation: validate(dir), needsPreparation: !validate(dir).valid,
      hardwareChecked:false, requiresGpu:'GeForce RTX50 / RTX40 Experimental',
      productionPreparationAvailable: automatic&&!antiCheat&&!compatibility.targetIssue(dir,target?.path||dir)&&!!capabilities[routes.recommendedRoute(result)]?.supportsPreparation, simulated: !!options.assertSandbox };
  }
  function validate(dir) {
    const manifest = backend.readManifest(dir);
    if (!manifest) return { state: 'NotPrepared', valid: false };
    if (!fs.existsSync(receiptFile(dir))) return { state: 'NeedsRepair', reason:'MissingReceipt', valid: false };
    const receipt = JSON.parse(fs.readFileSync(receiptFile(dir), 'utf8'));
    const changes = [];
    if(manifest.vulkanLayer&&!layer.validateAssets(manifest.vulkanLayer,layerDirectory(dir))) changes.push('VulkanLayerAssets');
    if (receipt.version !== 1 || receipt.commit !== pin.commit || receipt.backendHash!==installedHash() || (['feeder','native'].includes(manifest.route)&&receipt.bridgeSha256!==bridgePin.sha256)) changes.push('BackendVersion');
    if (hash(journal.safePath(dir, '_DLSS5_Backup/manifest.json')) !== receipt.manifestHash) changes.push('Manifest');
    for (const [rel, expected] of Object.entries(receipt.files)) {
      const file = journal.safePath(dir, rel);
      const mutable=['feeder','native'].includes(manifest.route)&&[path.join(path.dirname(manifest.game.exe),'ReShade.ini'),path.relative(dir,path.join(consumerDirectory(dir,manifest),'ReShade.ini'))].includes(rel)&&(receipt.mutableConfigs||[]).includes(rel);
      if (!fs.existsSync(file) || !fs.statSync(file).isFile() || (hash(file) !== expected && !mutable)) changes.push(rel);
    }
    return { state: changes.length ? 'NeedsRepair' : 'Ready', valid: !changes.length,
      integrityValid:changes.every(change=>change==='BackendVersion'), changes, route: manifest.route, simulated: !!options.assertSandbox };
  }
  async function requireWrites() {
    if (options.assertSandbox && options.configuration) return;
    await payloadProvider.assertGpu(); // Never accepts fake GPU/authorization from JSON.
  }
  async function prepare(args, update=false) {
    await requireWrites();
    const dir=game(args);
    if(!options.assertSandbox)await require('./upstream/src/core/install-guards').assertGameClosed(dir,path.join(dir,backend.readManifest(dir)?.game.exe||'unknown.exe'));
    await journal.recover(dir,{externalRecovery:externalRecovery(dir)});
    return journal.transaction(dir,()=>prepareCore(args,update),{externalRecovery:externalRecovery(dir)});
  }
  async function prepareCore(args, update=false) {
    const dir = game(args), analysis = await analyze(args);
    phases.set(dir,'Analyzing');
    if (analysis.antiCheat) fail('BlockedAntiCheat');
    if(!analysis.productionPreparationAvailable)fail('Unsupported','Automatic ON/OFF requires x64 DX11/DX12 Native/Feeder, OpenGL Feeder or DX9 translated through dgVoodoo, or Vulkan Feeder');
    if (backend.readManifest(dir)) {
      const previous = validate(dir);
      if(previous.valid&&!update){
        const m=backend.readManifest(dir);
        if(m.route==='feeder'){
          const exeDir=path.dirname(path.join(dir,m.game.exe));
          const priorReceipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));
          await liveControl.finishFeederVerification(dir,m,priorReceipt);
          await transaction(dir,async()=>{
            const cfg=path.join(exeDir,'dlss5-feed.cfg');
            await core.writeTracked(m,dir,cfg,ini.configureFeed(ini.readText(cfg)).replace(/^mode\s*=.*$/m,m.game.bitness===32?'mode=1':'mode=0'),{kind:'config'});
            const iniFile=path.join(consumerDirectory(dir,m),'ReShade.ini');
            const reset=ini.setIni(ini.readText(iniFile),'RenoDX.DLSS5','NeuralUplift','0');
            await core.writeTracked(m,dir,iniFile,m.game.bitness===32?reset:unityDepth.configure(reset,analysis.chosen),{kind:'config'});
            await core.saveActiveManifest(dir,m);
          });
          const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));
          receipt.manifestHash=hash(journal.safePath(dir,'_DLSS5_Backup/manifest.json'));
          receipt.files[path.join(path.dirname(m.game.exe),'dlss5-feed.cfg')]=hash(path.join(exeDir,'dlss5-feed.cfg'));
          await saveReceipt(dir,receipt);
        }
        if(m.route==='native')await transaction(dir,async()=>{
          const iniFile=path.join(path.dirname(path.join(dir,m.game.exe)),'ReShade.ini');
          await core.writeTracked(m,dir,iniFile,ini.setIni(ini.readText(iniFile),'RenoDX.DLSS5','NeuralUplift','0'),{kind:'config'});
          await core.saveActiveManifest(dir,m);
          const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));
          receipt.manifestHash=hash(journal.safePath(dir,'_DLSS5_Backup/manifest.json'));
          if(m.nativeMirror)await nativeMirror.setSource(dir,m,receipt,false);
          await saveReceipt(dir,receipt);
        });
        return { ...validate(dir), reused: true };
      }
      if(!previous.valid){
        const manifest=backend.readManifest(dir);
        if(previous.changes?.length===1&&previous.changes[0]===manifest.game.exe&&analysis.chosen?.api===manifest.game.api){
          // The original exe is never deployed by Swapper. Accept a same-API game update only when all managed bytes/backups remain intact.
          const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));receipt.files[manifest.game.exe]=hash(journal.safePath(dir,manifest.game.exe));
          await saveReceipt(dir,receipt);return {...validate(dir),repaired:true};
        }
        if(!previous.integrityValid)fail('ExternalChange',JSON.stringify(previous.changes||previous.state));
      }
    }
    if(analysis.conflict||!analysis.recommendedRoute)fail('Unsupported',analysis.conflict||'No compatible route');
    phases.set(dir,'Preparing');
    const config = options.configuration ? await options.configuration(dir, analysis) : await payloadProvider.configuration(dir,analysis);
    if(config.api==='vulkan'){
      if(path.resolve(config.vulkanLayerTarget||'').toLowerCase()!==path.resolve(layerDirectory(dir)).toLowerCase())fail('UnsafeVulkanLayer');
      Object.assign(config,layerOptions(dir));
    }
    if(!options.configuration&&['feeder','native'].includes(config.route)&&hash(config.route==='native'?config.source.addon:config.source.feeder.hostAddon)!==bridgePin.consumerSha256)fail('IncompatibleConsumer');
    if(config.route==='feeder'&&![32,64].includes(config.bitness))fail('Unsupported','No verified architecture');
    if(hash(path.join(__dirname,'native',bridgePin.file))!==bridgePin.sha256)fail('IncompatibleBridge');
    const manifest = await backend.install({...config,joinTransaction:true});
    if(manifest.route==='native'&&nativeMirror.applicable(analysis)){
      const mirrorFile=options.nativeMirrorFile||await nativeMirror.acquire(payloadProvider.defaultRoot());
      await transaction(dir,()=>nativeMirror.install(manifest,dir,config.exePath,mirrorFile));
    }
    if (manifest.route === 'feeder') {
      const cfg = path.join(path.dirname(config.exePath), 'dlss5-feed.cfg');
      await transaction(dir, async () => {
        const consumer=path.join(consumerDirectory(dir,manifest),'renodx-dlss5.addon64');
        if(!options.configuration&&hash(consumer)!==bridgePin.consumerSha256)fail('IncompatibleConsumer');
        const depthIni=path.join(path.dirname(config.exePath),'ReShade.ini');
        const depthText=ini.readText(depthIni),preservedDepth=unityDepth.configure(depthText,analysis.chosen);
        if(preservedDepth!==depthText)await core.writeTracked(manifest,dir,depthIni,preservedDepth,{kind:'config'});
        if(options.inputDiagnostics ?? process.env.SYNCORE_DLSS5_INPUT_DIAGNOSTICS==='1')
          await inputDiagnostics.install(manifest,dir,path.dirname(config.exePath),{preserveDepth:options.preserveDepthDiagnostics ?? process.env.SYNCORE_DLSS5_PRESERVE_DEPTH==='1'});
        // Keep infrastructure enabled; start with NR processing OFF, before launching.
        const text = ini.configureFeed(ini.readText(cfg)).replace(/^mode\s*=.*$/m, config.bitness===32?'mode=1':'mode=0').replace(/^host_window\s*=.*$/m,config.bitness===32?'host_window=2':'host_window=0');
        await core.writeTracked(manifest, dir, cfg, text, { kind: 'config' });
        await core.saveActiveManifest(dir, manifest);
      });
    } else {
      const file=path.join(path.dirname(config.exePath),manifest.route==='optiscaler'?'OptiScaler.ini':'ReShade.ini');
      await transaction(dir,async()=>{
        const text=manifest.route==='optiscaler'?ini.setIni(ini.readText(file),'DlssNr','Enabled','false'):
          ini.setIni(ini.readText(file),'RenoDX.DLSS5','NeuralUplift','0');
        await core.writeTracked(manifest,dir,file,text,{kind:'config'});await core.saveActiveManifest(dir,manifest);
      });
    }
    if(['native','feeder'].includes(manifest.route))await transaction(dir,async()=>{
      const exeDir=consumerDirectory(dir,manifest);
      if(!options.configuration&&hash(path.join(exeDir,'renodx-dlss5.addon64'))!==bridgePin.consumerSha256)fail('IncompatibleConsumer');
      await core.copyTracked(manifest,dir,path.join(__dirname,'native',bridgePin.file),path.join(exeDir,bridgePin.file));
      await core.enableAddonInIni(exeDir,bridgePin.file,()=>{},dir,manifest);
      const sessionDir=path.join(options.assertSandbox?path.dirname(dir):payloadProvider.defaultRoot(),'Sessions',hash(config.exePath).slice(0,24));
      await core.writeTracked(manifest,dir,path.join(exeDir,'syncore-renodx-bridge.ini'),'[SYNCORE]\nEndpoint='+path.join(sessionDir,'overlay-bridge.endpoint')+'\n',{kind:'config'});
      await core.saveActiveManifest(dir,manifest);
    });
    if(manifest.route!=='optiscaler')await transaction(dir,async()=>{
      const file=path.join(consumerDirectory(dir,manifest),'ReShade.ini');let text=ini.readText(file);
      text=ini.setIni(text,'INPUT','KeyOverlay','0,0,0,0');
      for(const [key,value] of Object.entries({TutorialProgress:'4',ShowFPS:'0',ShowClock:'0',ShowFrameTime:'0',ShowPresetName:'0',ShowPresetTransitionMessage:'0'}))text=ini.setIni(text,'OVERLAY',key,value);
      text=ini.setIni(text,'RenoDX.DLSS5','NRToggleKey','0');
      text=ini.setIni(text,'RenoDX.DLSS5','NRScreenshotKey','0');
      if(manifest.route==='feeder')text=ini.setIni(text,'RenoDX.DLSS5','NeuralUplift','0');
      await core.writeTracked(manifest,dir,file,text,{kind:'config'});await core.saveActiveManifest(dir,manifest);
    });
    const rels = new Set([...manifest.added, ...manifest.replaced.map(r => r.rel), manifest.game.exe]);
    const exeDir = path.dirname(manifest.game.exe);
    for (const rel of manifest.reshade?.filesAdded || []) rels.add(path.join(exeDir, rel));
    if (manifest.reshade?.installedByUs && manifest.reshade.file) rels.add(path.join(exeDir, manifest.reshade.file));
    for (const row of manifest.replaced) rels.add(path.relative(dir, core.originalPath(dir, manifest, row.rel)));
    const files = {};
    for (const rel of rels) {
      const file = journal.safePath(dir, rel);
      if (fs.existsSync(file) && fs.statSync(file).isFile()) files[rel] = hash(file);
    }
    await saveReceipt(dir, { version: 1, commit: pin.commit, backendHash:installedHash(), upstream: pin.version, route:manifest.route, api:config.apiLabel||config.api,
      manifestHash: hash(journal.safePath(dir, '_DLSS5_Backup/manifest.json')), files,bridgeSha256:['feeder','native'].includes(manifest.route)?bridgePin.sha256:null,
      mutableConfigs:['feeder','native'].includes(manifest.route)?[...new Set([path.join(exeDir,'ReShade.ini'),path.relative(dir,path.join(consumerDirectory(dir,manifest),'ReShade.ini'))])]:[] });
    phases.set(dir,'Ready');return validate(dir);
  }
  async function runtime(args, enabled) {
    if (!options.live) {
      if(!args.gameDir)return {available:false,active:false,confirmed:false,reason:'NoVerifiedRuntime',simulated:false};
      const dir=game(args),manifest=backend.readManifest(dir),check=validate(dir);
      if(!manifest||!check.valid)return {available:false,active:false,confirmed:false,reason:'NotPrepared',simulated:false};
      let bridge=bridges.get(args.pid+'|'+args.started);
      if(enabled===undefined){const field=bridge?.client&&Date.now()-bridge.lastStatusAt<3000?bridge.status?.nrTools?.find(t=>t.id===103):null;return {available:!!field?.available,commandAccepted:false,settingEnabled:field?field.value===1:null,runtimeActive:false,active:false,confirmed:false,reason:'NoVerifiedRuntime',route:manifest.route,controlReadback:!!field?.available,controlSerial:field?bridge.serial:null,sessionVerified:!!field?.available&&!!bridge?.proof,session:field?bridge?.evidence():null,simulated:false};}
      await require('./live-session').assertSession(args,dir,manifest);
      if(enabled)await payloadProvider.assertGpu();
      const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));
      if(['feeder','native'].includes(manifest.route)){
        if(!bridge)bridge=await openBridge(args,dir,manifest);
        const until=Date.now()+4000;while(!bridge.status&&Date.now()<until)await new Promise(r=>setTimeout(r,50));
        if(!bridge.proof||!bridge.client||Date.now()-bridge.lastStatusAt>=3000)fail('UnverifiedRendererSession');
        // Enable feed before consumer; disable consumer before suspending feed.
        if(enabled&&manifest.route==='feeder')await liveControl.setFeeder(dir,manifest,receipt,true);
        if(enabled&&manifest.nativeMirror)await nativeMirror.setSource(dir,manifest,receipt,true);
        let status;try{status=await bridge.set(enabled,10000,{freshWait:enabled?15000:3000});}catch(e){if(enabled&&manifest.route==='feeder')try{await liveControl.setFeeder(dir,manifest,receipt,false);}catch{}if(manifest.nativeMirror)try{await nativeMirror.setSource(dir,manifest,receipt,false);await bridge.set(false);}catch{}throw e;}
        if(!enabled&&manifest.route==='feeder')await liveControl.setFeeder(dir,manifest,receipt,false);
        if(!enabled&&manifest.nativeMirror)await nativeMirror.setSource(dir,manifest,receipt,false);
        return {commandAccepted:true,settingEnabled:status.nrTools.find(t=>t.id===103).value===1,runtimeActive:false,requested:enabled,controlReadback:true,controlSerial:bridge.serial,sessionVerified:!!bridge.proof,session:bridge.evidence(),active:false,confirmed:false,simulated:false};
      }
      fail('NoVerifiedLiveChannel',manifest.route==='optiscaler'?'No documented live NR readback':'Consumer bridge not attached');
    }
    game(args);
    let status = protocol.status(await options.live.read());
    if (enabled !== undefined) {
      if (typeof enabled !== 'boolean') fail('InvalidEnabled');
      const packet = protocol.command(status, { epoch: status.epoch, id: 103, kind: 1, value: enabled ? 1 : 0 });
      await options.live.send(packet);
      status = protocol.status(await options.live.read());
      if (status.nrTools.find(t=>t.id===103)?.value !== (enabled?1:0)) fail('ReadbackMismatch');
    }
    // A readback is not proof of CreateFeature/evaluations/frames. Never promote it to real NR.
    return { available: status.nrAvailable, requested: status.nrTools.find(t=>t.id===103)?.value===1, active: false,
      confirmed: false, controlReadback: true, simulated: true, epoch: status.epoch };
  }
  async function openBridge(args,dir,manifest){
    const session=await require('./live-session').assertSession(args,dir,manifest);
    const key=args.pid+'|'+args.started;let bridge=bridges.get(key);if(bridge)return bridge;
    const controlDir=consumerDirectory(dir,manifest),config=path.join(controlDir,'syncore-renodx-bridge.ini');
    const endpoint=ini.readText(config).match(/^Endpoint=(.+)$/m)?.[1]?.trim();
    if(!endpoint||!path.isAbsolute(endpoint))fail('MissingBridgeEndpoint');
    const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));session.components={};
    for(const name of ['renodx-dlss5.addon64','syncore-renodx-control.addon64','nvngx_dlssnr.dll','dlss5-feed.addon64','dlss5-bridge.addon64']){
      const digest=receipt.files[path.relative(dir,path.join(controlDir,name))];if(digest)session.components[name]=digest;
    }
    if(manifest.game.bitness===32){
      const host=path.join(controlDir,'dlss5-feed-host64.exe');
      session.companion={executable:host,sha256:receipt.files[path.relative(dir,host)],feederSha256:receipt.files[path.join(path.dirname(manifest.game.exe),'dlss5-feed.addon32')]};
      if(!session.companion.sha256||!session.companion.feederSha256)fail('UnverifiedCompanion');
    }
    if(manifest.nativeMirror)session.requiredComponents=['dlss5-bridge.addon64'];
    bridge=await new liveControl.HeadlessBridge({pid:args.pid,strict:true,session}).open(path.dirname(endpoint),'SynCoreNR');bridges.set(key,bridge);return bridge;
  }
  return async (method, args = {}) => {
   try {
    switch (method) {
      case 'GetVersion': return { ...pin, adapterRevision:7,consumerVersion:bridgePin.consumerVersion,consumerSha256:bridgePin.consumerSha256,bridgeProtocol:bridgePin.protocol,bridgeSha256:bridgePin.sha256, hash:installedHash(), methods, simulated: !!options.assertSandbox, electron: false };
      case 'RecoverPreparation': {
        const dir=game(args);
        if(!options.assertSandbox)await require('./upstream/src/core/install-guards').assertGameClosed(dir,path.join(dir,backend.readManifest(dir)?.game.exe||'unknown.exe'));
        return {recovered:await journal.recover(dir,{externalRecovery:externalRecovery(dir)})};
      }
      case 'OpenRuntimeSession': {
        const dir=game(args),manifest=backend.readManifest(dir);if(!manifest||!validate(dir).valid)fail('NotPrepared');
        await require('./live-session').assertSession(args,dir,manifest);
        const bridge=await openBridge(args,dir,manifest);
        const deadline=Date.now()+2500;while(!bridge.proof&&Date.now()<deadline)await new Promise(r=>setTimeout(r,50));
        return {pipeName:bridge.pipeName,endpoint:bridge.endpoint,active:false,confirmed:false};
      }
      case 'CloseRuntimeSession': {const key=args.pid+'|'+args.started,bridge=bridges.get(key);if(bridge){await bridge.close();bridges.delete(key);}return {closed:true};}
      case 'FinishRuntimeVerification': {
        const dir=game(args),manifest=backend.readManifest(dir);if(!manifest||!['feeder','native'].includes(manifest.route)||!validate(dir).valid)fail('NotPrepared');
        await require('./live-session').assertSession(args,dir,manifest);
        if(manifest.route==='native')return {completed:true};
        const receipt=JSON.parse(fs.readFileSync(receiptFile(dir),'utf8'));await liveControl.finishFeederVerification(dir,manifest,receipt);return {completed:true};
      }
      case 'AnalyzeGame': case 'GetCompatibility': return analyze(args);
      case 'PrepareGame': case 'RepairGame': return prepare(args);
      case 'UpdatePreparation': return prepare(args,true);
      case 'ValidatePreparation': return validate(game(args));
      case 'GetLaunchEnvironment': {
        const dir=game(args),manifest=backend.readManifest(dir);if(!manifest||!validate(dir).valid)fail('NotPrepared');
        return {plan:require('./launch-environment').plan(dir,manifest,JSON.parse(fs.readFileSync(receiptFile(dir),'utf8')))};
      }
      case 'GetPreparationState': {const dir=game(args);return {state:phases.get(dir)||validate(dir).state};}
      case 'GetInstalledRoute': { const dir=game(args),m = backend.readManifest(dir); return { route: m?.route || null, manifest: m,
        receipt: fs.existsSync(receiptFile(dir)) ? JSON.parse(fs.readFileSync(receiptFile(dir),'utf8')) : null }; }
      case 'RestoreOriginals': {
        const dir = game(args);
        // Original restoration does not require an RTX50; it must remain possible after hardware changes.
        if(!options.assertSandbox)await require('./upstream/src/core/install-guards').assertGameClosed(dir,path.join(dir,backend.readManifest(dir)?.game.exe||'unknown.exe'));
        await journal.recover(dir,{externalRecovery:externalRecovery(dir)});
        const check=validate(dir);
        if (check.state === 'NotPrepared') return { restored: true, unchanged: true };
        if (!check.valid&&!check.integrityValid) fail('ExternalChange', JSON.stringify(check.changes || check.state));
        await journal.transaction(dir,()=>backend.restore(dir,()=>{},layerOptions(dir)),{externalRecovery:externalRecovery(dir)}); return { restored: !backend.readManifest(dir), simulated: !!options.assertSandbox };
      }
      case 'SetNeuralRendering': if (typeof args.enabled !== 'boolean') fail('InvalidEnabled'); return runtime(args, args.enabled);
      case 'GetRuntimeStatus': case 'GetNeuralRenderingState': return runtime(args);
      case 'GetDiagnostics': { const dir = game(args), analysis = await analyze(args); return { version: pin, analysis,
        preparation: validate(dir), runtime: await runtime(args), report: diagnostics.report({ gameDir: dir,
          exeDir: path.dirname(analysis.chosen?.path || path.join(dir, 'unknown.exe')), userData: dir, facts: { upstream: pin.version } }) }; }
      default: fail('UnknownMethod');
    }
   }catch(e){if(args.gameDir&&['PrepareGame','RepairGame','UpdatePreparation'].includes(method))phases.set(path.resolve(args.gameDir),['UnavailableGpu','Unsupported','BlockedAntiCheat'].includes(e.code)?'Unsupported':'Failed');throw e;}
  };
}
// Additional safety markers absent in upstream's current EAC/BattlEye guard.
function extraProtection(dir, depth = 0, budget = { remaining: 2000 }) {
  if (depth > 2) return false;
  const entries = fs.readdirSync(dir, { withFileTypes: true });
  budget.remaining -= entries.length;
  if (budget.remaining < 0) fail('ProtectionScanLimit');
  return entries.some(e => /vanguard|vgk\.sys|vgc\.exe|ricochet|codlauncher|eaanticheat/i.test(e.name) ||
    (e.isDirectory() && !e.isSymbolicLink() && extraProtection(path.join(dir, e.name), depth + 1, budget)));
}
module.exports = { createEngine, hash, pin };
