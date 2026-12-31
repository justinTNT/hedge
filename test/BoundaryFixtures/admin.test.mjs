import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync,writeFileSync} from 'node:fs';
const app=new URL('../../apps/articles/dist/boundary-admin/App.js',import.meta.url);
const compiled=readFileSync(app,'utf8');
// Exercise the compiled state machine without booting React into a browser DOM.
const bootstrap=/^ProgramModule_run\(Program_withReactSynchronous.*\);$/m;
assert.ok(bootstrap.test(compiled));
const fixture=new URL('App.state-fixture.js',app);writeFileSync(fixture,compiled.replace(bootstrap,''));
const storage=new Map();
globalThis.localStorage={getItem:k=>storage.get(k)||null,setItem:(k,v)=>storage.set(k,v),removeItem:k=>storage.delete(k)};
globalThis.window={location:{pathname:'/admin',hash:'',search:''},dispatchEvent(){},addEventListener(){},removeEventListener(){}};
const {init,update,Msg,Msg_$reflection}=await import(fixture.href);
const msg=(name,...fields)=>new Msg(new Msg(0,[]).cases().indexOf(name),fields);
const result=value=>({tag:0,fields:[value]});
test('applied owner-key change clears private admin state and rejects every older completion',()=>{
  storage.set('adminKey','first');let [model]=init();
  model.Types=['old-types'];model.Records=['old-records'];model.EditRecord={secret:true};
  const epoch=model.CredentialEpoch,seq=model.FormSeq;
  storage.set('adminKey','second');[model]=update(msg('CredentialChanged'),model);
  assert.equal(model.Key,'second');assert.equal(model.Types,undefined);assert.equal(model.Records,undefined);assert.equal(model.EditRecord,undefined);assert.ok(model.FormSeq>seq);
  for(const completion of ['GotTypes','GotRecords','GotEditRecord','GotSave','GotDelete']) {
    const [next,commands]=update(msg('CredentialResult',epoch,msg(completion,result(['old-private-data']))),model);
    assert.equal(next,model);assert.equal([...commands].length,0);
  }
  const [late]=update(msg('ImageUploaded',seq,'picture','old-private-image'),model);
  assert.equal(late,model);
});
test('a changed stored key rejects a completion even before its notification is dispatched',()=>{
  storage.set('adminKey','first');const [model]=init();storage.delete('adminKey');
  const [next]=update(msg('CredentialResult',model.CredentialEpoch,msg('GotTypes',result(['old']))),model);
  assert.equal(next,model);assert.equal(next.Types,undefined);
});
test('editing a draft key does not apply it; submitting an empty key clears owner access',()=>{
  storage.set('adminKey','owner');let [model]=init();
  [model]=update(msg('KeyChanged','draft'),model);assert.equal(model.Key,'owner');assert.equal(storage.get('adminKey'),'owner');
  model.Types=['confirmed'];[model]=update(msg('KeyChanged',''),model);[model]=update(msg('SubmitKey'),model);
  assert.equal(model.Key,'');assert.equal(model.Types,undefined);assert.equal(storage.has('adminKey'),false);
});
test('storage failures do not confirm access and invalidate in-flight results',()=>{
  storage.set('adminKey','owner');let [model]=init();model.KeyDraft='new';model.Types=['confirmed'];
  const previous=localStorage.setItem;localStorage.setItem=()=>{throw Error('blocked')};
  try {
    const epoch=model.CredentialEpoch;[model]=update(msg('SubmitKey'),model);
    assert.equal(model.Types,undefined);assert.equal(model.EditRecord,undefined);assert.ok(model.Error.includes('could not be saved'));assert.ok(model.CredentialEpoch>epoch);
  }finally{localStorage.setItem=previous}
});
test('a read, save or delete that answers a screen since left is dropped',async()=>{
  const {ofArray}=await import(new URL(compiled.match(/from "(\.\/fable_modules\/fable-library-js[^"]*\/List\.js)"/)[1],app).href);
  storage.set('adminKey','owner');let [model]=init();
  const open=id=>{[model]=update(msg('UrlChanged',ofArray(['Editable',id])),model);[model]=update(msg('EditRecord','Editable',id),model)};
  const answer=(nav,inner)=>msg('CredentialResult',model.CredentialEpoch,msg('ScreenResult',nav,inner));
  // Record a is opened, then record b before a's read has come back.
  open('a');const left=model.Nav;open('b');
  for(const completion of ['GotRecords','GotEditRecord','GotSave','GotDelete']) {
    const [next,commands]=update(answer(left,msg(completion,result({id:'a',title:'A'}))),model);
    assert.equal(next,model,completion);assert.equal([...commands].length,0,completion);
  }
  // The read that answers the record now open is taken.
  const [taken]=update(answer(model.Nav,msg('GotEditRecord',result({id:'b',title:'B'}))),model);
  assert.equal(taken.EditingId,'b');assert.deepEqual(taken.EditRecord,{id:'b',title:'B'});
  // Leaving a screen drops its spinner along with its request; discovery's spinner is not a screen's.
  assert.equal(model.IsLoading,true);
  const [waiting]=update(msg('UrlChanged',ofArray([])),model);assert.equal(waiting.IsLoading,true);
  model.Types=['confirmed'];const [home]=update(msg('UrlChanged',ofArray([])),model);assert.equal(home.IsLoading,false);
});
test('a resource layered over the schema of another is listed, opened and created under its own name',async()=>{
  // The real server's discovery, for a "Queue" resource that shares Editable's schema (see Runtime.fs).
  const runtime=await import('./dist/Runtime.js');
  const rows=[{id:'x',title:'t'}];
  const db={prepare(){return {bind(){return this},async all(){return {results:rows}}}}};
  const discovery=await (await runtime.admin(new Request('https://test/api/admin/types',{headers:{'X-Test-Access':'owner'}}),db)).text();
  // The client decodes it as it would in a browser.
  const api=await import(new URL('Api.js',app).href);
  const {ofArray}=await import(new URL(compiled.match(/from "(\.\/fable_modules\/fable-library-js[^"]*\/List\.js)"/)[1],app).href);
  const previous=globalThis.fetch;globalThis.fetch=async()=>new Response(discovery);
  let types;try{types=(await api.getTypes('k')).fields[0]}finally{globalThis.fetch=previous}
  const {View_app}=await import(fixture.href);
  // The router pushes the new address, then announces it: record the one, stub the other.
  const pushed=[];globalThis.history={pushState:(_s,_t,url)=>pushed.push(url),replaceState(){}};
  globalThis.document={createEvent:()=>({initEvent(){}})};
  const find=(node,pred,out=[])=>{
    if(Array.isArray(node)) node.forEach(n=>find(n,pred,out));
    else if(node&&node.props){if(pred(node))out.push(node);find(node.props.children,pred,out)}
    return out;
  };
  storage.set('adminKey','k');let [model]=init();
  model.Types=types;model.IsLoading=false;model.CurrentType='Queue';model.Route=ofArray(['Queue']);model.Records=ofArray(rows);
  const list=View_app(model,()=>{});
  const row=find(list,n=>n.props.className==='admin-row');
  assert.equal(row.length,1);row[0].props.onClick({});
  assert.equal(pushed.length,1);assert.ok(pushed[0].endsWith('/Queue/x'),pushed[0]);
  assert.deepEqual(find(list,n=>n.type==='h2').map(n=>n.props.children),['Queues']);
  // Queue's ceiling has no create, so its list offers no "+"; Editable's does, under its own name.
  assert.equal(find(list,n=>String(n.props.className).includes('admin-btn-add')).length,0);
  model.CurrentType='Editable';model.Route=ofArray(['Editable']);
  const add=find(View_app(model,()=>{}),n=>String(n.props.className).includes('admin-btn-add'));
  assert.equal(add.length,1);add[0].props.onClick({});assert.ok(pushed[1].endsWith('/Editable/new'),pushed[1]);
});
