import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
const code=readFileSync(new URL('../packages/hedge/lib/guest-session.js',import.meta.url),'utf8');
function fixture(fetch,{locks}={}) {
  const store=new Map(),events=new Map();let cleared=0;
  const context={Promise,Math,Date,JSON,encodeURIComponent,fetch,navigator:locks?{locks}:{},
    CustomEvent:class {constructor(type){this.type=type}},
    localStorage:{getItem:k=>store.get(k)||null,setItem:(k,v)=>store.set(k,v)},
    window:{BASE_PATH:'/guide',addEventListener:(k,fn)=>events.set(k,fn),dispatchEvent:()=>{cleared++}}};
  vm.runInNewContext(code,context);
  return {api:context.window.HedgeGuest,store,events,cleared:()=>cleared};
}
const response=()=>({ok:true,json:async()=>({guest:{guestId:'guest',identity:{id:'id',provider:'google',name:'Researcher',picture:''}}})});
const turn=()=>new Promise(resolve=>setImmediate(resolve));
// signIn does an async sha256 (crypto.subtle.digest) before opening the browser + registering the
// appUrlOpen listener, so a single `await turn()` can run before c.opened/c.urlFn are set. Poll instead.
const settle=async(cond)=>{for(let i=0;i<100&&!cond();i++)await turn();};
test('bootstrap is single-flight and a failure can be retried',async()=>{
  let calls=0;const f=fixture(async()=>{calls++;return calls===1?{ok:false}:response()});
  assert.equal(f.api.ensureSession(),f.api.ensureSession());
  assert.equal((await f.api.ensureSession()).ready,false);
  assert.equal((await f.api.ensureSession()).ready,true);assert.equal(calls,2);
});
test('logout waits for renewing reads and discards their identity before clearing the cookie',async()=>{
  let release;const calls=[];
  const f=fixture(async(url,options)=>{calls.push([url,options]);if(url.endsWith('/me'))return new Promise(resolve=>{release=resolve});return {ok:true}});
  const read=f.api.refreshSession();await turn();
  const logout=f.api.signOut();assert.equal(f.api.signOut(),logout);await turn();
  assert.equal(calls.length,1);release(response());assert.equal((await read).ready,false);
  assert.equal(await logout,true);assert.ok(f.api.getSession().identity == null);
  assert.equal(calls[1][0],'/guide/api/auth/logout');assert.equal(calls[1][1].method,'POST');assert.ok(f.cleared()>=2);
});
test('invalidation rejects a late read; a subsequent refresh gets current identity',async()=>{
  let release;let count=0;const f=fixture(async()=>++count===1?new Promise(r=>{release=r}):response());
  const old=f.api.refreshSession();await turn();f.api.invalidateSession();release(response());
  assert.equal((await old).ready,false);assert.equal((await f.api.refreshSession()).session.identity.name,'Researcher');
});
test('cross-tab logout clears display state and prevents bootstrap during logout',async()=>{
  let calls=0;const f=fixture(async()=>{calls++;return response()});await f.api.refreshSession();
  f.events.get('storage')({key:'hedge_session_logout',newValue:'{"phase":"begin"}'});
  assert.ok(f.api.getSession().identity == null);assert.equal((await f.api.refreshSession()).ready,false);assert.equal(calls,1);
  f.events.get('storage')({key:'hedge_session_logout',newValue:'{"phase":"end"}'});
  await f.api.refreshSession();assert.equal(calls,2);
});
test('Web Locks coordinate cookie-changing requests using one shared lock name',async()=>{
  const names=[];const f=fixture(async()=>response(),{locks:{request:async(name,task)=>{names.push(name);return task()}}});
  await f.api.refreshSession();await f.api.signOut();assert.deepEqual(names,['hedge-session-cookie','hedge-session-cookie']);
});
test('logout failure is explicit and can be retried',async()=>{
  let calls=0;const f=fixture(async()=>({ok:++calls>1}));
  assert.equal(await f.api.signOut(),false);assert.equal(await f.api.signOut(),true);
});

test('a browser lock failure fails closed and does not strand logout retries',async()=>{
  let blocked=true;
  const f=fixture(async()=>response(),{locks:{request:async(name,task)=>{if(blocked)throw new Error('Lock unavailable');return task()}}});
  assert.equal((await f.api.refreshSession()).ready,false);
  assert.equal(await f.api.signOut(),false);
  blocked=false;assert.equal(await f.api.signOut(),true);
});


test('protected operations finish before logout clears cookies, but their late results are rejected',async()=>{
  let release;const calls=[];const f=fixture(async(url)=>{calls.push(url);return url.endsWith('/me')?response():{ok:true}});
  await f.api.ensureSession();
  const pending=f.api.withSessionRequest(()=>new Promise(resolve=>{release=resolve}));
  const rejected=assert.rejects(pending,/session changed/);await turn();
  const logout=f.api.signOut();await turn();assert.equal(calls.length,1);
  release({private:'data'});await rejected;assert.equal(await logout,true);assert.equal(calls.length,2);
});
test('protected writes queued before logout are cancelled rather than sent with a different session',async()=>{
  let release,writes=0;const f=fixture(async()=>response());await f.api.ensureSession();
  const first=f.api.withSessionRequest(()=>new Promise(resolve=>{release=resolve}));const rejected=assert.rejects(first,/session changed/);await turn();
  const second=f.api.withSessionRequest(()=>{writes++;return 'sent'});const cancelled=assert.rejects(second,/session changed/);await turn();
  const logout=f.api.signOut();release('old response');await Promise.all([rejected,cancelled,logout]);assert.equal(writes,0);
});

// --- Mobile (Capacitor) bearer session ---
// `returnTo` is the address the app's sign-in comes back to, which the shell names; null leaves it unnamed.
function mobileFixture(fetch,caps,seed,sharedStore,returnTo='app://auth',uploadPath) {
  const store=sharedStore||new Map();               // pass a shared store to simulate an app restart
  if(seed) store.set('hedge_mobile_bearer',seed);   // pre-seed before boot (secure-store load reads it)
  const context={Promise,Math,Date,JSON,Array,Uint8Array,TextEncoder,URL,encodeURIComponent,fetch,setTimeout,
    crypto:globalThis.crypto,navigator:{},
    CustomEvent:class {constructor(t){this.type=t}},
    localStorage:{getItem:k=>store.get(k)||null,setItem:(k,v)=>store.set(k,String(v)),removeItem:k=>store.delete(k)},
    window:{API_ORIGIN:'https://wt.fail',...(returnTo?{HEDGE_MOBILE_RETURN_URL:returnTo}:{}),...(uploadPath?{HEDGE_MOBILE_UPLOAD_PATH:uploadPath}:{}),addEventListener(){},dispatchEvent(){},Capacitor:{Plugins:caps}}};
  vm.runInNewContext(code,context);
  return {api:context.window.HedgeGuest,store};
}
// Capacitor Browser/App plugin mock: captures the appUrlOpen + browserFinished listeners + the opened URL.
function mkCaps() {
  const c={opened:null,urlFn:null,finFn:null,closed:0};
  c.plugins={
    Browser:{ open:async o=>{c.opened=o}, close:async()=>{c.closed++},
      addListener:async(ev,fn)=>{ if(ev==='browserFinished') c.finFn=fn; return {remove(){}}; } },
    App:{ addListener:async(ev,fn)=>{ if(ev==='appUrlOpen') c.urlFn=fn; return {remove(){}}; } }
  };
  return c;
}
test('mobile session bootstraps an anonymous bearer then browser-OAuth exchanges for a verified one',async()=>{
  const calls=[];
  const fetch=async(url,opts)=>{
    calls.push([url,opts]);
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-bearer'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:{guestId:'g',identity:null}})};
    if(url.endsWith('/api/mobile/exchange')) return {ok:true,json:async()=>({token:'verified-bearer'})};
    return {ok:false};
  };
  const c=mkCaps(); const f=mobileFixture(fetch,c.plugins);
  const s=await f.api.ensureSession();
  assert.equal(s.ready,true);assert.equal(f.store.get('hedge_mobile_bearer'),'anon-bearer');
  assert.ok(calls.some(x=>x[0].endsWith('/api/mobile/bootstrap')));
  const done=f.api.signIn('google');await settle(()=>c.opened&&c.urlFn);
  assert.ok(c.opened.url.includes('/api/auth/google/login?returnTo='));assert.ok(c.opened.url.includes('challenge%3D'));
  c.urlFn({url:'app://auth?code=abc123'});
  await done;
  assert.equal(f.store.get('hedge_mobile_bearer'),'verified-bearer');   // rotated to the verified one
  const ex=calls.find(x=>x[0].endsWith('/api/mobile/exchange'));
  assert.equal(JSON.parse(ex[1].body).code,'abc123');assert.ok(JSON.parse(ex[1].body).verifier);
  assert.equal(ex[1].headers.Authorization,'Bearer anon-bearer');       // old anon bearer presented for the merge
});
test('mobile sign-out revokes the bearer server-side and falls back to a fresh anon session (#1)',async()=>{
  let n=0;const calls=[];
  const fetch=async(url,opts)=>{ calls.push([url,opts]);
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-'+(++n)})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:null})};
    if(url.endsWith('/api/mobile/signout')) return {ok:true,json:async()=>({ok:true})};
    return {ok:false}; };
  const f=mobileFixture(fetch,{});
  await f.api.ensureSession();assert.equal(f.store.get('hedge_mobile_bearer'),'anon-1');
  assert.equal(await f.api.signOut(),true);
  const revoke=calls.find(x=>x[0].endsWith('/api/mobile/signout'));
  assert.ok(revoke,'revoked server-side');assert.equal(revoke[1].headers.Authorization,'Bearer anon-1');
  assert.equal(f.store.get('hedge_mobile_bearer'),'anon-2');            // NEW anon bearer, not the old one
});
test('a dead bearer (401 from /me) is cleared and re-bootstrapped (#5)',async()=>{
  let n=0;
  const fetch=async(url,opts)=>{
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-'+(++n)})};
    if(url.endsWith('/api/mobile/me'))
      return opts.headers.Authorization==='Bearer stale' ? {ok:false,status:401}
                                                          : {ok:true,json:async()=>({guest:null})};
    return {ok:false}; };
  const f=mobileFixture(fetch,{},'stale');            // boot with a dead bearer
  const s=await f.api.ensureSession();
  assert.equal(s.ready,true);                          // recovered instead of wedging
  assert.equal(f.store.get('hedge_mobile_bearer'),'anon-1');
});
test('a sign-out during login supersedes it: the verified bearer is discarded + revoked (#2)',async()=>{
  let releaseExchange;const calls=[];
  const fetch=async(url,opts)=>{ calls.push([url,opts]);
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-1'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:null})};
    if(url.endsWith('/api/mobile/signout')) return {ok:true,json:async()=>({ok:true})};
    if(url.endsWith('/api/mobile/exchange')) return new Promise(r=>{releaseExchange=()=>r({ok:true,json:async()=>({token:'verified'})})});
    return {ok:false}; };
  const c=mkCaps();const f=mobileFixture(fetch,c.plugins);
  await f.api.ensureSession();
  const login=f.api.signIn('google');await settle(()=>c.urlFn);
  c.urlFn({url:'app://auth?code=abc'});await turn();   // exchange now pending on releaseExchange
  await f.api.signOut();                                  // sign out mid-exchange -> generation bumped
  releaseExchange();
  await assert.rejects(login,/superseded/);
  assert.notEqual(f.store.get('hedge_mobile_bearer'),'verified');   // verified bearer NOT adopted
  assert.ok(calls.some(x=>x[0].endsWith('/api/mobile/signout')&&x[1].headers.Authorization==='Bearer verified'),
            'the superseded verified bearer was revoked');
});
test('sign-out reports a failed revoke and retries it on next boot (#1)',async()=>{
  const store=new Map();let signoutOk=false;const revoked=[];
  const fetch=async(url,opts)=>{
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-x'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:null})};
    if(url.endsWith('/api/mobile/signout')){ revoked.push(opts.headers.Authorization); return {ok:signoutOk}; }
    return {ok:false}; };
  const f=mobileFixture(fetch,{},undefined,store);
  await f.api.ensureSession();
  assert.equal(await f.api.signOut(),false);                       // revoke failed -> reported as false
  assert.equal(JSON.parse(store.get('hedge_pending_revoke'))[0],'anon-x');  // token persisted for retry
  // "restart" with the same secure store; revoke now succeeds -> boot retry clears the pending set
  signoutOk=true;
  const f2=mobileFixture(fetch,{},undefined,store);
  await f2.api.ensureSession(); await turn(); await turn();
  assert.ok(revoked.includes('Bearer anon-x'));
  assert.ok(!store.get('hedge_pending_revoke'));                   // pending cleared
});
test('a stale /me 401 for an old token does not clear the bearer replaced by login (#2)',async()=>{
  let releaseStale,meAnon=0;
  const fetch=async(url,opts)=>{
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-1'})};
    if(url.endsWith('/api/mobile/exchange')) return {ok:true,json:async()=>({token:'verified'})};
    if(url.endsWith('/api/mobile/signout')) return {ok:true};
    if(url.endsWith('/api/mobile/me')){
      if(opts.headers.Authorization==='Bearer anon-1'){ meAnon++; if(meAnon>=2) return new Promise(r=>{releaseStale=()=>r({ok:false,status:401})}); return {ok:true,json:async()=>({guest:null})}; }
      return {ok:true,json:async()=>({guest:{guestId:'g',identity:null}})}; }
    return {ok:false}; };
  const c=mkCaps();const f=mobileFixture(fetch,c.plugins);
  await f.api.ensureSession();                    // anon-1 (/me #1 ok)
  const stale=f.api.refreshSession();await turn();// /me #2 (anon-1) held
  const login=f.api.signIn('google');await settle(()=>c.urlFn);c.urlFn({url:'app://auth?code=abc'});await login;
  assert.equal(f.store.get('hedge_mobile_bearer'),'verified');
  releaseStale();await stale;                      // stale 401 (anon-1) arrives after login
  assert.equal(f.store.get('hedge_mobile_bearer'),'verified');  // NOT cleared (token guard)
});
// A Keychain/Keystore-backed store whose bearer read can be HELD, to simulate a sign-out that races the
// initial secure-store load. get({key})->{value} / set / remove mirrors capacitor-secure-storage-plugin.
function mkSecureStore(initial){
  const m=new Map(Object.entries(initial||{}));let gate=null;
  return {
    plugin:{
      get:async({key})=>{ if(gate&&key==='hedge_mobile_bearer') await gate; return {value:m.get(key)}; },
      set:async({key,value})=>{ m.set(key,value); return {value:true}; },
      remove:async({key})=>{ m.delete(key); return {value:true}; }
    },
    m, hold(){ let r; gate=new Promise(res=>{r=res;}); return ()=>{ gate=null; r(); }; }
  };
}
test('mobile sign-out before the initial secure-store load still revokes the stored bearer (#3-round3)',async()=>{
  const ss=mkSecureStore({hedge_mobile_bearer:'stored-bearer'});
  const release=ss.hold();                          // hold the boot-time bearer load so getBearer() is empty
  const revoked=[];
  const fetch=async(url,opts)=>{
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'fresh-anon'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:null})};
    if(url.endsWith('/api/mobile/signout')){ revoked.push(opts.headers.Authorization); return {ok:true,json:async()=>({ok:true})}; }
    return {ok:false}; };
  const f=mobileFixture(fetch,{SecureStoragePlugin:ss.plugin});
  const out=f.api.signOut();                        // sign out BEFORE the load resolves
  await turn();
  release();                                        // now the stored bearer loads
  assert.equal(await out,true);
  assert.ok(revoked.includes('Bearer stored-bearer'),'revoked the ACTUAL stored bearer, not the empty cache');
  assert.equal(ss.m.get('hedge_mobile_bearer'),'fresh-anon');   // rotated to a fresh anon afterwards
});
test('a sign-out failure queued during a boot-time revoke retry is not lost (#3-queue)',async()=>{
  const store=new Map();
  store.set('hedge_pending_revoke',JSON.stringify(['old-tok']));   // one leftover to retry on boot
  let releaseOldRevoke;const revoked=[];
  const fetch=async(url,opts)=>{
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'cur'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:null})};
    if(url.endsWith('/api/mobile/signout')){
      const auth=opts.headers.Authorization;revoked.push(auth);
      if(auth==='Bearer old-tok') return new Promise(r=>{releaseOldRevoke=()=>r({ok:true})});  // retry HANGS
      return {ok:false};                                           // the live sign-out's revoke FAILS -> queued
    }
    return {ok:false}; };
  const f=mobileFixture(fetch,{},undefined,store);
  await f.api.ensureSession();await turn();          // boot: retry starts + holds the lock on old-tok revoke
  const out=f.api.signOut();await turn();            // revoke('cur') fails -> addPending('cur') waits on the lock
  releaseOldRevoke();await out;await turn();await turn();
  const pending=JSON.parse(store.get('hedge_pending_revoke')||'[]');
  assert.ok(pending.includes('cur'),'the sign-out failure queued during the retry survived');
  assert.ok(!pending.includes('old-tok'),'the confirmed-revoked token was removed');
});

test('mobile sign-in waits for the address the app named, and no other',async()=>{
  const calls=[];
  const fetch=async(url,opts)=>{
    calls.push([url,opts]);
    if(url.endsWith('/api/mobile/bootstrap')) return {ok:true,json:async()=>({token:'anon-bearer'})};
    if(url.endsWith('/api/mobile/me')) return {ok:true,json:async()=>({guest:{guestId:'g',identity:null}})};
    if(url.endsWith('/api/mobile/exchange')) return {ok:true,json:async()=>({token:'verified-bearer'})};
    return {ok:false};
  };
  const exchanges=()=>calls.filter(x=>x[0].endsWith('/api/mobile/exchange')).length;
  const c=mkCaps(); const f=mobileFixture(fetch,c.plugins,null,null,'plants://auth');
  await f.api.ensureSession();
  const done=f.api.signIn('google');await settle(()=>c.opened&&c.urlFn);
  // Another app's address, this app's scheme on another host, and the old built-in default: none is ours.
  c.urlFn({url:'app://auth?code=other-app'});c.urlFn({url:'plants://elsewhere?code=x'});c.urlFn({url:'wtfail://auth?code=old-default'});
  await turn();assert.equal(exchanges(),0);
  c.urlFn({url:'plants://auth?code=mine'});await done;
  assert.equal(exchanges(),1);
  assert.equal(JSON.parse(calls.find(x=>x[0].endsWith('/api/mobile/exchange'))[1].body).code,'mine');
});
test('mobile sign-in with no return address named is refused before a browser opens',async()=>{
  const fetch=async url=>url.endsWith('/api/mobile/bootstrap')?{ok:true,json:async()=>({token:'anon-bearer'})}
    :url.endsWith('/api/mobile/me')?{ok:true,json:async()=>({guest:{guestId:'g',identity:null}})}:{ok:false};
  const c=mkCaps(); const f=mobileFixture(fetch,c.plugins,null,null,null);
  await f.api.ensureSession();
  // Raced against a timer: a sign-in that went ahead would wait on the browser for ever, and that must
  // be a failure here, not a test run that never ends.
  const outcome=await Promise.race([f.api.signIn('google').then(()=>'signed in',e=>e.message),
    new Promise(resolve=>setTimeout(()=>resolve('went ahead and is waiting on the browser'),200))]);
  assert.match(outcome,/return address \(HEDGE_MOBILE_RETURN_URL\)/);
  assert.equal(c.opened,null);assert.equal(c.urlFn,null);
});

// --- where a guest's upload goes ---
// The library runs in its own context, so what it returns is compared as plain data.
const plain=value=>JSON.parse(JSON.stringify(value));
test('a guest upload in a browser goes to the endpoint it was given, with nothing added, once the session is ready',async()=>{
  let calls=0;const f=fixture(async()=>{calls++;return response()});
  assert.deepEqual(plain(await f.api.guestUpload('/guide/api/blobs/guest')),{url:'/guide/api/blobs/guest',headers:{}});
  assert.equal(calls,1);   // the session was bootstrapped first
  const down=fixture(async()=>({ok:false}));
  assert.equal(await down.api.guestUpload('/guide/api/blobs/guest'),null);   // no session: nowhere to send it
});
test('a guest upload in a phone shell goes to the route the shell names, with the bearer',async()=>{
  const fetch=async url=>url.endsWith('/api/mobile/bootstrap')?{ok:true,json:async()=>({token:'anon-bearer'})}
    :url.endsWith('/api/mobile/me')?{ok:true,json:async()=>({guest:{guestId:'g',identity:null}})}:{ok:false};
  const named=mobileFixture(fetch,mkCaps().plugins,null,null,'app://auth','/api/app/upload');
  assert.deepEqual(plain(await named.api.guestUpload('/api/blobs/guest')),
    {url:'https://wt.fail/api/app/upload',headers:{Authorization:'Bearer anon-bearer'}});
  // A shell that names no route has no guest upload: the framework's own route reads only a cookie.
  const unnamed=mobileFixture(fetch,mkCaps().plugins);
  assert.equal(await unnamed.api.guestUpload('/api/blobs/guest'),null);
  for(const bad of ['api/app/upload','https://elsewhere.test/upload']) {
    const f=mobileFixture(fetch,mkCaps().plugins,null,null,'app://auth',bad);
    assert.equal(await f.api.guestUpload('/api/blobs/guest'),null);
  }
});
