// Run with node tests/GoogleMail.test.cjs. No external requests or real email.
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
let now = Date.now(), remaining = 100, fail = false;
const mail = [], store = new Map();
const context = vm.createContext({
  ContentService: { MimeType: {JSON:'json'}, createTextOutput: data => ({setMimeType:()=> JSON.parse(data)}) },
  LockService: {getScriptLock:()=>({tryLock:()=>true,releaseLock(){}})},
  PropertiesService: {getScriptProperties:()=>({
    getProperties:()=>Object.fromEntries(store), getProperty:k=>store.get(k),
    setProperty:(k,v)=>store.set(k,v),deleteProperty:k=>store.delete(k)
  })},
  Date: {now:()=>now},
  Utilities: {getUuid:()=>crypto.randomUUID(), DigestAlgorithm:{}, Charset:{},
    computeDigest:(_,value)=>[...crypto.createHash('sha256').update(value).digest()].map(x=>x>127?x-256:x)},
  MailApp:{getRemainingDailyQuota:()=>remaining,sendEmail:body=>{if(fail) throw Error();mail.push(body);}}
});
vm.runInContext(fs.readFileSync('MailService/Google/Code.gs','utf8'),context);
const post = data => context.doPost({postData:{contents:JSON.stringify(data)}});
const send = (email='demo.test@gmail.com')=>post({action:'request',email});
const code = ()=>mail.at(-1).body.match(/\b[0-9]{6}\b/)[0];
const verify = (challenge,otp)=>post({action:'verify',challenge,code:otp}).status;
assert.equal(context.doGet().service,'fileguard-recovery-v1');
assert.equal(send('other@example.com').status,400);
let first=send();
assert.equal(first.status,200);
assert.match(first.challenge,/^[a-f0-9]{64}$/);
assert.equal(mail[0].to,'demo.test@gmail.com');
assert.equal(send('demotest+alias@gmail.com').status,429);
assert.equal(verify(first.challenge,code()),204);
assert.equal(verify(first.challenge,code()),400);
now+=61000;
let next=send();
for(let i=0;i<5;i++)assert.equal(verify(next.challenge,code()==='123456'?'654321':'123456'),400);
assert.equal(verify(next.challenge,code()),400);
now+=61000;
next=send();now+=300000;
assert.equal(verify(next.challenge,code()),400);
remaining=0;assert.equal(send().status,429);
remaining=1;fail=true;assert.equal(send().status,503);
assert.equal(mail.length,3);
console.log('PASS Apps Script mock: fixed Gmail recipient, rate limit, OTP, replay, attempts, expiry, quota and mail failure');
