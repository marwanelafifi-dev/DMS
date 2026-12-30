// Headless Chromium smoke on the loopback validation UI, using a synthetic DMS session.
import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {existsSync,mkdtempSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {basename,dirname,join,resolve} from 'node:path';
import {setTimeout as pause} from 'node:timers/promises';
import {account} from './validation-dms.mjs';

const base='http://127.0.0.1:18151';
const executable=[process.env.CHROME_BIN,'C:/Program Files/Google/Chrome/Application/chrome.exe','/usr/bin/chromium'].find(p=>p&&existsSync(p));
assert.ok(executable,'Set CHROME_BIN to the test browser.');
const user=await account('Full Access');
const profile=mkdtempSync(join(tmpdir(),'dms-cr-browser-'));
const browser=spawn(executable,['--headless=new','--disable-gpu','--no-first-run','--disable-background-networking','--proxy-server=direct://',
  '--host-resolver-rules=MAP * 127.0.0.1, EXCLUDE localhost','--remote-debugging-port=0','--user-data-dir='+profile,'about:blank'],{stdio:'ignore',windowsHide:true});
async function until(check,label){
  for(let i=0;i<120;i++){try{const value=await check();if(value)return value}catch{}await pause(200)}
  throw Error('Browser check failed: '+label);
}
let socket;
try{
  const path=join(profile,'DevToolsActivePort');await until(()=>existsSync(path),'startup');
  const port=readFileSync(path,'utf8').split(/\r?\n/)[0];
  const targets=await (await fetch('http://127.0.0.1:'+port+'/json/list')).json();
  const page=targets.find(t=>t.type==='page');
  socket=new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{socket.onopen=resolve;socket.onerror=reject});
  let sequence=0;const pending=new Map();
  socket.onmessage=e=>{const r=JSON.parse(e.data);if(pending.has(r.id)){pending.get(r.id)(r);pending.delete(r.id)}};
  const command=(method,params={})=>new Promise(resolve=>{const id=++sequence;pending.set(id,resolve);socket.send(JSON.stringify({id,method,params}))});
  const evaluate=async expression=>(await command('Runtime.evaluate',{expression,returnByValue:true})).result?.result?.value;
  await command('Page.enable');
  await command('Network.enable');
  await command('Page.navigate',{url:base+'/login'});
  await until(()=>evaluate("location.pathname==='/login' && document.readyState==='complete'"),'login screen');
  await evaluate("localStorage.setItem('dms_session_token',"+JSON.stringify(user.token)+")");
  const safeDiagnostics=async()=>console.log('Browser state',await evaluate("({path:location.pathname,heading:document.querySelector('h1')?.textContent,links:document.querySelectorAll('tbody a').length,root:!!document.querySelector('#root')?.firstChild})"));
  const open=async path=>command('Page.navigate',{url:base+path});
  await open('/changes');await pause(1200);await safeDiagnostics();await until(()=>evaluate("!!document.querySelector('tbody a[href^=\"/changes/\"]')"),'populated register');
  const row=await evaluate("document.querySelector('tbody a[href^=\"/changes/\"]').pathname");
  await open(row);await until(()=>evaluate("document.body.innerText.includes('Evidence and attachments') && document.body.innerText.includes('History')"),'detail with evidence and history');
  await open('/changes/new');await until(()=>evaluate("Array.from(document.querySelectorAll('select option')).some(o=>o.text==='IT')"),'department list');
  await evaluate("const opt=Array.from(document.querySelectorAll('select option')).find(o=>o.text==='IT');opt.parentElement.value=opt.value;opt.parentElement.dispatchEvent(new Event('change',{bubbles:true}));");
  await until(()=>evaluate("document.body.innerText.includes('IT infrastructure changes are recorded in SolarWinds Service Desk') && !!document.querySelector('input[required]')"),'external-system notice');
  console.log('Headless test-copy browser passed: register, detail, planning form and IT reference notice.');
} finally {
  if (socket?.readyState === 1) {
    socket.send(JSON.stringify({id:100000,method:'Browser.close'}));
    socket.close();
  } else browser.kill();
  await until(() => browser.exitCode !== null || browser.signalCode !== null, 'browser shutdown');
  const directory = resolve(profile);
  assert.equal(dirname(directory),resolve(tmpdir()));
  assert.ok(basename(directory).startsWith('dms-cr-browser-'));
  rmSync(directory,{recursive:true,force:true,maxRetries:5,retryDelay:250});
}
