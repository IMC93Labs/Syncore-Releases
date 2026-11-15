'use strict';
const fs=require('fs'),path=require('path');
function registry(stateFile=null){
 let values=new Map(),fail=null;const calls=[];
 const read=()=>{if(stateFile&&fs.existsSync(stateFile))values=new Map(JSON.parse(fs.readFileSync(stateFile,'utf8')));return values;};
 const save=()=>{if(stateFile){fs.mkdirSync(path.dirname(stateFile),{recursive:true});const temp=stateFile+'.tmp';fs.writeFileSync(temp,JSON.stringify([...values]));fs.renameSync(temp,stateFile);}};
 const runner=async(file,args)=>{
  calls.push([file,args]);read();
  if(file==='powershell.exe')return {code:0,stdout:JSON.stringify({exists:true,values:[...values].map(([name,value])=>({name,kind:'DWord',value}))}),stderr:''};
  if(file!=='reg.exe')throw Error('Unexpected executable');
  const operation=args[0],name=args[args.indexOf('/v')+1];
  if(operation==='add')values.set(name,0);else if(operation==='delete')values.delete(name);else throw Error('Unexpected registry operation');save();
  if(fail===operation){fail=null;return {code:1,stdout:'',stderr:'controlled failure after mutation'};}
  return {code:0,stdout:'',stderr:''};
 };
 return {runner,calls,read,put:(name,value)=>{read();values.set(name,value);save();},fail:operation=>fail=operation};
}
function queue(){const pending=new Map();return async(directory,work)=>{
 const key=path.resolve(directory).toLowerCase(),before=pending.get(key)||Promise.resolve();let release;
 const held=new Promise(resolve=>release=resolve);pending.set(key,before.then(()=>held));await before;
 try{return await work(()=>{});}finally{release();}
};}
module.exports={registry,queue};
