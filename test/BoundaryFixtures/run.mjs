import { test } from 'node:test';
import assert from 'node:assert/strict';
const events=new Map(),store=new Map();
globalThis.window={BASE_PATH:'/st',addEventListener:(k,f)=>{if(!events.has(k))events.set(k,new Set());events.get(k).add(f)},removeEventListener:(k,f)=>events.get(k)?.delete(f),dispatchEvent:e=>{for(const f of events.get(e.type)||[])f(e)}};
globalThis.localStorage={getItem:k=>store.get(k)||null,setItem:(k,v)=>store.set(k,v),removeItem:k=>store.delete(k)};
const runtime=await import('./dist/Runtime.js');
const credentials=await import('./dist/packages/hedge/src/Client/AdminCredential.js');
const api=await import('./dist/packages/hedge/src/Client/Api.js');
const sessions=await import('./dist/packages/hedge/src/Client/GuestSession.js');
const {createClient}=await import('./dist/generated/ClientGen.js');

test('a generated GET binding preserves request, environment, context and parameters, through the site dispatch and on the contract alone',async()=>{
  for(const dispatch of [runtime.site,runtime.contract]) {
    for(const [path,value] of [['/public','fixture'],['/private','signed:fixture:ctx'],['/by/plant','plant:signed:fixture:ctx'],['/query?q=red%20flower','red flower:signed:fixture:ctx'],['/both/plant?q=red','plant:red:signed:fixture:ctx']]) {
      const result=await dispatch(new Request('https://test'+path,{headers:{Cookie:'signed'}}),{marker:'ctx'});
      assert.equal((await result.json()).value,value);
    }
  }
});
test('a path argument reaches its handler as the value the client was given, whatever characters it holds',async()=>{
  let captured=null;
  const client=createClient(async req=>{captured=req;return {tag:0,fields:[{Status:200,Headers:[],Body:JSON.stringify({value:'ok'})}]};});
  const query=await import('./dist/packages/hedge/src/Client/Api.js');
  for(const value of ['plant','lucas heights','C#','50%','rock/pop','why?','a&b=c','%41','café','v1.2','...']) {
    for(const dispatch of [runtime.site,runtime.contract]) {
      await client.by(value);
      assert.equal(captured.Path.split('/').length,3,'one path part: '+captured.Path);
      const by=await dispatch(new Request('https://test'+captured.Path,{headers:{Cookie:'signed'}}),{marker:'ctx'});
      assert.equal((await by.json()).value,value+':signed:fixture:ctx');
      await client.both(value,{Q:'red'});
      const both=await dispatch(new Request('https://test'+captured.Path+query.buildQuery(captured.Query),{headers:{Cookie:'signed'}}),{marker:'ctx'});
      assert.equal((await both.json()).value,value+':red:signed:fixture:ctx');
    }
  }
});
test('a path part that is not a valid encoding is a 400, not the handler\'s to trip over',async()=>{
  for(const dispatch of [runtime.site,runtime.contract]) {
    for(const path of ['/by/50%','/both/%E0%A4%A?q=red']) {
      const result=await dispatch(new Request('https://test'+path,{headers:{Cookie:'signed'}}),{marker:'ctx'});
      assert.equal(result.status,400);
      assert.deepEqual(await result.json(),{error:'Malformed path'});
    }
  }
});
test('generated POST decodes a body; parameterless POST dispatches with no body (absent and {})',async()=>{
  for(const dispatch of [runtime.site,runtime.contract]) {
    const sub=await dispatch(new Request('https://test/submit',{method:'POST',headers:{Cookie:'signed'},body:JSON.stringify({note:'hi'})}),{marker:'ctx'});
    assert.equal((await sub.json()).value,'hi:signed:fixture:ctx');
    // No body at all, and an empty {} — both must work (proves PostEmpty dispatch never requires/decodes a body).
    const p1=await dispatch(new Request('https://test/ping',{method:'POST',headers:{Cookie:'signed'}}),{marker:'ctx'});
    assert.equal((await p1.json()).value,'pong:signed:fixture:ctx');
    const p2=await dispatch(new Request('https://test/ping',{method:'POST',headers:{Cookie:'signed'},body:'{}'}),{marker:'ctx'});
    assert.equal((await p2.json()).value,'pong:signed:fixture:ctx');
  }
});
test('a request is held to the rules its fields declare, and a request that declares none to none',async()=>{
  for(const dispatch of [runtime.site,runtime.contract]) {
    const post=(path,body)=>dispatch(new Request('https://test'+path,{method:'POST',headers:{Cookie:'signed'},body:JSON.stringify(body)}),{marker:'ctx'});
    // Within the rules: the handler is given the trimmed values.
    const ok=await post('/rules',{note:'  hi  ',tag:' ab ',labels:['x'],count:3});
    assert.equal(ok.status,200);
    assert.equal((await ok.json()).value,'hi|ab|1|3');
    // An optional field left out is not held to its rules; a field with no rule is left alone.
    const bare=await post('/rules',{note:'twelve chars',labels:['x','y'],count:0});
    assert.equal(bare.status,200);
    assert.equal((await bare.json()).value,'twelve chars|-|2|0');
    // Nothing but white space is empty once trimmed; an empty list is empty.
    const empty=await post('/rules',{note:'   ',labels:[],count:0});
    assert.equal(empty.status,422);
    assert.deepEqual(await empty.json(),{errors:[{field:'Note',message:'is required'},{field:'Labels',message:'is required'}]});
    // Every rule broken is reported, by field.
    const long=await post('/rules',{note:'thirteen char',tag:' a ',labels:['x','y','z'],count:0});
    assert.equal(long.status,422);
    assert.deepEqual(await long.json(),{errors:[
      {field:'Note',message:'must be at most 12 characters'},
      {field:'Tag',message:'must be at least 2 characters'},
      {field:'Labels',message:'must have at most 2 items'}]});
    // Submit declares no rule, so nothing is asked of its note: empty goes through, untrimmed.
    const none=await post('/submit',{note:'  '});
    assert.equal(none.status,200);
    assert.equal((await none.json()).value,'  :signed:fixture:ctx');
  }
});
test('generated client emits POST+body for Post and POST+no-body for parameterless POST',async()=>{
  let captured=null;
  const client=createClient(async req=>{captured=req;return {tag:0,fields:[{Status:200,Headers:[],Body:JSON.stringify({value:'ok'})}]};});
  const s=await client.submit({Note:'hi'});
  assert.equal(s.tag,0);assert.equal(captured.Method,'POST');assert.equal(captured.Path,'/submit');assert.ok(captured.Body&&captured.Body.includes('hi'));
  const p=await client.ping();   // unit argument, no request DTO
  assert.equal(p.tag,0);assert.equal(captured.Method,'POST');assert.equal(captured.Path,'/ping');assert.equal(captured.Body,undefined);
});
test('generated client decodes nested records/lists and distinguishes invalid success from rejection',async()=>{
  const client=createClient(async req=>({tag:0,fields:[{Status:200,Headers:[],Body:JSON.stringify({value:'ok',identity:{provider:'google',roles:['curator']}})}]}));
  const good=await client.readPrivate();assert.equal(good.tag,0);assert.equal(good.fields[0].Identity.Provider,'google');assert.deepEqual([...good.fields[0].Identity.Roles],['curator']);
  const bad=createClient(async()=>({tag:0,fields:[{Status:200,Headers:[],Body:'{"value":true}'}]}));
  assert.equal((await bad.readPrivate()).fields[0].tag,3);
  const denied=createClient(async()=>({tag:0,fields:[{Status:403,Headers:[],Body:'{"error":"Denied"}'}]}));
  assert.equal((await denied.readPrivate()).fields[0].tag,1);
});
test('resource operation ceiling bounds owner and subject in discovery and direct CRUD',async()=>{
  let writes=0;
  const statement={bind(){return this},async all(){return {results:[{id:'x'}]}},async first(){return {id:'x'}},async run(){writes++;throw Error('Forbidden write')}};
  const db={prepare(){return statement}};
  const call=(path,access,method='GET')=>runtime.admin(new Request('https://test/api/admin/'+path,{method,headers:{'X-Test-Access':access}}),db);
  for(const access of ['owner','reader']) {
    const response=await call('types',access);const types=(await response.json()).types;
    assert.deepEqual(types.map(t=>t.name),['Protected','Editable','Queue']);
    assert.deepEqual(types[0].ops,access==='owner'?['list','read']:['list']);
    for(const method of ['POST','PUT','DELETE']) assert.equal((await call(method==='POST'?'Protected':'Protected/x',access,method)).status,403);
  }
  assert.equal((await call('Protected/x','owner')).status,200);
  assert.equal((await call('Protected/x','reader')).status,403);
  assert.equal((await call('Hidden','owner')).status,403);
  assert.equal((await call('Protected','anonymous')).status,401);
  assert.equal((await call('Protected','reader')).headers.get('set-cookie'),'renewed-cookie');assert.equal(writes,0);
});
test('a failed admin write answers with an error status, never a 200 carrying an error as the record',async()=>{
  let rows=[],writes=0;
  const statement={bind(){return this},async all(){return {results:rows}},async run(){writes++;return {}}};
  const db={prepare(){return statement}};
  const call=(path,method,body)=>runtime.admin(new Request('https://test/api/admin/'+path,{method,body,headers:{'X-Test-Access':'owner'}}),db);
  // A body that is not JSON: refused before anything is written, and the reason is itself valid JSON.
  for(const [path,method] of [['Editable','POST'],['Editable/x','PUT']]) {
    const response=await call(path,method,'{"title": "unterminated');
    assert.equal(response.status,400);assert.equal(typeof (await response.json()).error,'string');
  }
  assert.equal(writes,0);
  // An update of an id nothing has: the statement runs, changes no row, and there is nothing to read back.
  const missing=await call('Editable/nothing','PUT','{"title":"t"}');
  assert.equal(missing.status,404);assert.equal((await missing.json()).record,undefined);
  // A create whose row cannot be read back is the server's failure, not a saved record.
  const lost=await call('Editable','POST','{"title":"t"}');
  assert.equal(lost.status,500);assert.equal((await lost.json()).record,undefined);
  // And a write that worked still answers 200 with the record.
  rows=[{id:'x',title:'t'}];
  for(const [path,method] of [['Editable','POST'],['Editable/x','PUT']]) {
    const response=await call(path,method,'{"title":"t"}');
    assert.equal(response.status,200);assert.deepEqual((await response.json()).record,{id:'x',title:'t'});
  }
});
test('an unregistered admin resource is not found, and only a caller who may ask is told so',async()=>{
  // Each of these used to be no answer from the admin API: the request went on to the app's routes.
  const db={prepare(){throw Error('nothing here reaches the database')}};
  const ask=(method,path,access)=>runtime.admin(new Request('https://test/api/admin/'+path,{method,headers:{'X-Test-Access':access},body:method==='POST'||method==='PUT'?'{}':undefined}),db);
  const absent=[['GET','Nothing'],['GET','Nothing/1'],['GET','Protected/1/extra'],['POST','Nothing'],['POST','Protected/1'],
    ['PUT','Nothing/1'],['PUT','Protected'],['DELETE','Nothing/1'],['DELETE','Protected']];
  for(const [method,path] of absent) {
    const label=method+' '+path;
    const owner=await ask(method,path,'owner');assert.equal(owner.status,404,label);assert.deepEqual(await owner.json(),{error:'Not found'},label);
    const reader=await ask(method,path,'reader');assert.equal(reader.status,404,label);assert.equal(reader.headers.get('set-cookie'),'renewed-cookie',label);
    assert.equal((await ask(method,path,'anonymous')).status,401,label);
  }
});
// A POST whose body is a stream that counts how often it is asked for more, so a test can tell
// whether any of it was read.
const posted=(headers,text)=>{
  let asked=0;const bytes=new TextEncoder().encode(text);
  const body=new ReadableStream({pull(c){asked++;c.enqueue(bytes);c.close();}},{highWaterMark:0});
  return {request:new Request('https://test/bound',{method:'POST',headers,body,duplex:'half'}),asked:()=>asked};
};
const good=JSON.stringify({note:'hi'}),big=JSON.stringify({note:'x'.repeat(40)}),bad='{"note":';
const blank=JSON.stringify({note:'   '}),padded=JSON.stringify({note:'  hi  '});
test('a bound POST asks its rule before reading any body, then measures, decodes, validates and runs',async()=>{
  // Refused: answered from the headers alone. Not one byte of the body is asked for.
  for(const [headers,status] of [[{'X-Test-Rule':'guest'},401],[{'X-Test-Rule':'role'},401],[{'X-Test-Rule':'role','X-Test-Says':'lacks'},403],
      [{'X-Test-Rule':'owner','X-Test-Says':'k1'},401],[{'X-Test-Rule':'owner','X-Test-Says':'k1','X-Admin-Key':'k2'},401],
      [{'X-Test-Rule':'owner','X-Test-Says':'','X-Admin-Key':''},401]]) {
    for(const text of [good,big,bad,blank]) {
      const p=posted(headers,text);const r=await runtime.access(p.request);
      assert.equal(r.status,status,JSON.stringify(headers));assert.equal(p.asked(),0,'the body was read for a refused caller');
      assert.equal(p.request.bodyUsed,false);
    }
  }
  // Admitted: the handler is handed who the rule admitted, the decoded body, and the request as it came.
  for(const [headers,who] of [[{'X-Test-Rule':'anyone'},'anyone'],[{'X-Test-Rule':'guest','X-Test-Says':'accepted'},'guest g1'],
      [{'X-Test-Rule':'role','X-Test-Says':'holds'},'curator u1'],[{'X-Test-Rule':'owner','X-Test-Says':'k1','X-Admin-Key':'k1'},'owner']]) {
    const ok=await runtime.access(posted(headers,good).request);
    assert.equal(ok.status,200);assert.deepEqual(await ok.json(),{who,note:'hi',rule:headers['X-Test-Rule']});
    // Over the limit is a 413 and the handler never runs; a body that does not decode is a 400.
    const over=await runtime.access(posted(headers,big).request);
    assert.equal(over.status,413);assert.deepEqual(await over.json(),{error:'Request body too large'});
    assert.equal((await runtime.access(posted(headers,bad).request)).status,400);
    // A body that decodes and breaks a rule is a 422 naming the field, and the handler never runs;
    // one within the rules reaches the handler as the rules left it (trimmed).
    const broken=await runtime.access(posted(headers,blank).request);
    assert.equal(broken.status,422);assert.deepEqual(await broken.json(),{errors:[{field:'Note',message:'is required'}]});
    const trimmed=await runtime.access(posted(headers,padded).request);
    assert.equal(trimmed.status,200);assert.equal((await trimmed.json()).note,'hi');
    // A body exactly at the limit is read (32 bytes).
    const edge=JSON.stringify({note:'x'.repeat(21)});assert.equal(new TextEncoder().encode(edge).length,32);
    assert.equal((await runtime.access(posted(headers,edge).request)).status,200);
  }
});
test('a session the rule renewed rides every answer: the handler\'s, the 413, the 400, the 422, and a refusal',async()=>{
  for(const headers of [{'X-Test-Rule':'guest','X-Test-Says':'renewed'},{'X-Test-Rule':'role','X-Test-Says':'holds'}]) {
    for(const [text,status] of [[good,200],[big,413],[bad,400],[blank,422]]) {
      const r=await runtime.access(posted(headers,text).request);
      assert.equal(r.status,status);assert.equal(r.headers.get('Set-Cookie'),'session=renewed');
    }
  }
  const lacks=await runtime.access(posted({'X-Test-Rule':'role','X-Test-Says':'lacks'},good).request);
  assert.equal(lacks.status,403);assert.equal(lacks.headers.get('Set-Cookie'),'session=renewed');
  const nobody=await runtime.access(posted({'X-Test-Rule':'role'},good).request);
  assert.equal(nobody.status,401);assert.equal(nobody.headers.get('Set-Cookie'),'asked=curator');
  // No session to renew, no cookie.
  const plain=await runtime.access(posted({'X-Test-Rule':'guest','X-Test-Says':'accepted'},good).request);
  assert.equal(plain.headers.get('Set-Cookie'),null);
});
test('the rule is asked again once the body is in: a right that went while it arrived is not acted on',async()=>{
  const lapsed=await runtime.access(posted({'X-Test-Rule':'lapsed'},good).request);
  assert.equal(lapsed.status,401);assert.deepEqual(await lapsed.json(),{error:'Unauthorized'});
  // What is wrong with a body is said before the rule is asked again: a body that breaks a rule is
  // a 422 even from a caller whose right went while it arrived.
  assert.equal((await runtime.access(posted({'X-Test-Rule':'lapsed'},blank).request)).status,422);
  // Asked twice of a request that is acted on, once of one that is not (too large, not decodable,
  // against its rules).
  for(const [text,status,asks] of [[good,200,2],[big,413,1],[bad,400,1],[blank,422,1]]) {
    runtime.accessReset();
    assert.equal((await runtime.access(posted({'X-Test-Rule':'counted'},text).request)).status,status);
    assert.equal(runtime.accessAsked(),asks);
  }
});
test('a body whose stream fails is a 400 that still carries the renewed session',async()=>{
  const body=new ReadableStream({pull(c){c.error(new Error('gone'));}},{highWaterMark:0});
  const r=await runtime.access(new Request('https://test/bound',{method:'POST',headers:{'X-Test-Rule':'guest','X-Test-Says':'renewed'},body,duplex:'half'}));
  assert.equal(r.status,400);assert.equal(r.headers.get('Set-Cookie'),'session=renewed');
  assert.deepEqual(await r.json(),{error:'The request body could not be read'});
});
test('the events route does not exist on an app that binds no event hub',async()=>{
  const upgrade=(query='topic=x')=>new Request('https://test/api/events?'+query,{headers:{Upgrade:'websocket'}});
  assert.equal((await runtime.bare(upgrade(),{})).status,404);
  // With a hub bound the request reaches it, by its topic.
  let asked;const hub={idFromName:n=>(asked=n,'id'),get:()=>({fetch:async()=>new Response('hub')})};
  const response=await runtime.bare(upgrade(),{EVENTS:hub});
  assert.equal(await response.text(),'hub');assert.equal(asked,'x');
});
test('the events route is asked for a topic; a client already out may still call it itemId',async()=>{
  const upgrade=query=>new Request('https://test/api/events?'+query,{headers:{Upgrade:'websocket'}});
  let asked;const hub={idFromName:n=>(asked=n,'id'),get:()=>({fetch:async()=>new Response('hub')})};
  const reach=async query=>{asked=undefined;const r=await runtime.bare(upgrade(query),{EVENTS:hub});return [r.status,asked];};
  assert.deepEqual(await reach('topic=a'),[200,'a']);
  assert.deepEqual(await reach('itemId=b'),[200,'b']);           // the earlier name
  assert.deepEqual(await reach('topic=a&itemId=b'),[200,'a']);   // the topic wins
  assert.deepEqual(await reach('topic=&itemId=b'),[200,'b']);
  for(const query of ['','topic=','itemId=','other=x']) {
    const r=await runtime.bare(upgrade(query),{EVENTS:hub});
    assert.equal(r.status,400);assert.deepEqual(await r.json(),{error:'Missing topic query parameter'});
  }
});
test('credential changes notify this document and other tabs without exposing the key; disposal and storage failures work',()=>{
  let changed=0;const dispose=runtime.subscribeCredentials(()=>changed++);
  assert.equal(credentials.write('owner').tag,0);assert.equal(credentials.read(),'owner');assert.equal(changed,1);
  window.dispatchEvent({type:'storage',key:'adminKey'});assert.equal(changed,2);
  window.dispatchEvent({type:'storage',key:'else'});assert.equal(changed,2);
  assert.equal(credentials.clear().tag,0);assert.equal(credentials.read(),'');assert.equal(changed,3);
  dispose();credentials.write('other');assert.equal(changed,3);
  const set=localStorage.setItem;localStorage.setItem=()=>{throw Error('blocked')};
  assert.equal(credentials.write('not-stored').tag,1);assert.equal(credentials.read(),'other');localStorage.setItem=set;
});
test('private browser adapter applies base, headers and no-store once and preserves HTTP failure status',async()=>{
  let locked=0,request;
  window.HedgeGuest={withSessionRequest:async f=>{locked++;return f()}};
  const fetch=globalThis.fetch;globalThis.fetch=async(url,options)=>{request={url,options};return new Response('{"error":"revoked"}',{status:403})};
  try {
    const {Request}=await import('./dist/packages/hedge/src/Hedge/Http.js');
    const {ofArray,empty}=await import('./dist/fable_modules/fable-library-js.4.29.0/List.js');
    const result=await sessions.transport(api.uncachedBrowserTransport,new Request('POST','/private',empty(),ofArray([['X-Admin-Key','captured']]),'{}'));
    assert.equal(result.tag,0);assert.equal(result.fields[0].Status,403);assert.equal(locked,1);
    assert.equal(request.url,'/st/private');assert.equal(request.options.cache,'no-store');assert.equal(new Headers(request.options.headers).get('Content-Type'),'application/json');assert.equal(new Headers(request.options.headers).get('X-Admin-Key'),'captured');
  } finally {globalThis.fetch=fetch}
});
test('mobile bearer resolution is fail-closed and shares the role policy with cookies',async()=>{
  const bearer=token=>new Request('https://test/x',{headers:{Authorization:'Bearer '+token}});
  const noHeader=new Request('https://test/x');
  // resolve: valid hash -> guest, present-but-wrong -> invalid, absent -> no-bearer
  assert.equal(await runtime.mobileResolve(bearer('good-token'),'good-token','g1'),'valid:g1');
  assert.equal(await runtime.mobileResolve(bearer('wrong-token'),'good-token','g1'),'invalid');
  assert.equal(await runtime.mobileResolve(noHeader,'good-token','g1'),'no-bearer');
  // requireGuestOrBearer: bearer wins; an INVALID bearer rejects WITHOUT the cookie fallback; a
  // missing bearer falls through to the cookie (which here always accepts COOKIE-GID)
  assert.equal(await runtime.mobileRequire(bearer('good-token'),'good-token','g1'),'accepted:g1');
  assert.equal(await runtime.mobileRequire(bearer('wrong-token'),'good-token','g1'),'rejected');
  assert.equal(await runtime.mobileRequire(noHeader,'good-token','g1'),'accepted:COOKIE-GID');
  // shared role tail via a bearer-resolved session: same outcomes the cookie path would give
  assert.equal(await runtime.mobileRole(bearer('good-token'),'good-token','g1','google','curator'),'authorized');
  assert.equal(await runtime.mobileRole(bearer('good-token'),'good-token','g1','google','editor'),'forbidden');
  assert.equal(await runtime.mobileRole(bearer('good-token'),'good-token','g1','anonymous','curator'),'auth-required');
  assert.equal(await runtime.mobileRole(bearer('good-token'),'good-token','g1','','curator'),'auth-required');
  assert.equal(await runtime.mobileRole(bearer('wrong-token'),'good-token','g1','google','curator'),'auth-required');
});
test('capacitor transport resolves the API origin, attaches the bearer, and maps a completed response',async()=>{
  // Uses plain fetch (the CapacitorHttp plugin patches it to native on device); here we mock fetch.
  let captured;const realFetch=globalThis.fetch;
  globalThis.fetch=async(url,options)=>{captured={url,options};return new Response('{"ok":true}',{status:200})};
  try {
    const {Request}=await import('./dist/packages/hedge/src/Hedge/Http.js');
    const {ofArray,empty}=await import('./dist/fable_modules/fable-library-js.4.29.0/List.js');
    const post=await api.capacitorTransport('https://wt.fail',()=>'tok123',new Request('POST','/api/mobile/exchange',empty(),empty(),'{"code":"c"}'));
    assert.equal(post.tag,0);assert.equal(post.fields[0].Status,200);assert.equal(post.fields[0].Body,'{"ok":true}');
    assert.equal(captured.url,'https://wt.fail/api/mobile/exchange');assert.equal(captured.options.method,'POST');
    assert.equal(captured.options.cache,'no-store');
    const ph=new Headers(captured.options.headers);assert.equal(ph.get('Authorization'),'Bearer tok123');assert.equal(ph.get('Content-Type'),'application/json');
    // no bearer -> no Authorization; query folded onto the absolute URL; no body -> no Content-Type
    await api.capacitorTransport('https://wt.fail',()=>'',new Request('GET','/api/mobile/me',ofArray([['q','red flower']]),empty(),undefined));
    assert.equal(captured.url,'https://wt.fail/api/mobile/me?q=red%20flower');
    assert.ok(!new Headers(captured.options.headers).get('Authorization'));assert.ok(!new Headers(captured.options.headers).get('Content-Type'));
  } finally { globalThis.fetch=realFetch }
});
test('selectTransport picks the native transport for a mobile origin and reads the bearer live',async()=>{
  let captured;const realFetch=globalThis.fetch;
  globalThis.fetch=async(url,options)=>{captured={url,options};return new Response('{}',{status:200})};
  try {
    const {Request}=await import('./dist/packages/hedge/src/Hedge/Http.js');
    const {empty}=await import('./dist/fable_modules/fable-library-js.4.29.0/List.js');
    let tok='tokA';                       // a live bearer thunk (the store is Emit-inlined; tested on-device)
    const t=api.selectTransport('https://wt.fail',()=>tok);   // selectTransport returns the transport
    await t(new Request('GET','/api/mobile/me',empty(),empty(),undefined));
    assert.equal(captured.url,'https://wt.fail/api/mobile/me');
    assert.equal(new Headers(captured.options.headers).get('Authorization'),'Bearer tokA');
    tok='';                               // cleared -> next request omits it (read per request)
    await t(new Request('GET','/api/mobile/me',empty(),empty(),undefined));
    assert.ok(!new Headers(captured.options.headers).get('Authorization'));
  } finally { globalThis.fetch=realFetch }
});
