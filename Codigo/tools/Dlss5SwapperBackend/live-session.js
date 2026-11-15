'use strict';
const path=require('path'),crypto=require('crypto');
async function assertSession(args,dir,manifest){
  if(!Number.isSafeInteger(args.pid)||args.pid<=0||!Number.isFinite(Date.parse(args.started)))throw Error('Missing session identity');
  const expected=path.resolve(dir,manifest.game.exe);
  if(!expected.toLowerCase().startsWith(path.resolve(dir).toLowerCase()+path.sep))throw Error('Invalid renderer path');
  return {pid:args.pid,started:Date.parse(args.started),executable:expected};
}
function verifyAttestation(value,expected,token){
  if(!value||value.version!==(expected.companion?2:1)||value.pid!==expected.pid||!Number.isSafeInteger(value.startedUnixMs)||Math.abs(value.startedUnixMs-expected.started)>1000||
    typeof value.executable!=='string'||path.resolve(value.executable).toLowerCase()!==expected.executable.toLowerCase()||
    typeof value.token!=='string'||!/^[a-f0-9]{32}$/.test(value.token)||!crypto.timingSafeEqual(Buffer.from(value.token),Buffer.from(token)))throw Error('Renderer session mismatch');
  let moduleRoot=path.dirname(expected.executable);
  if(expected.companion){
    const host=value.transport,wanted=expected.companion;
    if(!host||!Number.isSafeInteger(host.pid)||host.pid<=0||host.pid===expected.pid||host.parentPid!==expected.pid||
      !Number.isSafeInteger(host.startedUnixMs)||host.startedUnixMs<expected.started-1000||
      typeof host.executable!=='string'||path.resolve(host.executable).toLowerCase()!==wanted.executable.toLowerCase()||host.sha256!==wanted.sha256||
      host.gameFeeder?.sha256!==wanted.feederSha256||typeof host.gameFeeder?.path!=='string'||
      path.resolve(host.gameFeeder.path).toLowerCase()!==path.join(moduleRoot,'dlss5-feed.addon32').toLowerCase())throw Error('Companion session mismatch');
    moduleRoot=path.dirname(wanted.executable);
  }else if(value.transport)throw Error('Unexpected companion session');
  if(!Array.isArray(value.components)||value.components.length>4)throw Error('Invalid component evidence');
  const names=new Set();
  for(const component of value.components){
    const digest=expected.components?.[component.name];
    if(names.has(component.name)||!digest||component.sha256!==digest||typeof component.path!=='string'||
      path.resolve(component.path).toLowerCase()!==path.join(moduleRoot,component.name).toLowerCase())throw Error('Loaded component mismatch');
    names.add(component.name);
  }
  for(const name of ['renodx-dlss5.addon64','syncore-renodx-control.addon64'])if(!names.has(name))throw Error('Missing loaded control');
  for(const name of expected.requiredComponents||[])if(!names.has(name))throw Error('Missing required loaded component');
  for(const key of ['consumerLog','feederLog'])if(typeof value[key]!=='string'||Buffer.byteLength(value[key])>24000)throw Error('Invalid runtime evidence');
  return value;
}
module.exports={assertSession,verifyAttestation};
