"use strict";
const $=id=>document.getElementById(id);
const recording=window.LABRELAY_TRANSPORT_RECORDING;
const fmt=new Intl.DateTimeFormat("en-GB",{timeStyle:"medium",timeZone:"UTC"});
const labels={queued:"Queued",sending:"Sending",retry:"Retry scheduled",dead:"Needs review",delivered:"Delivered",
 applied:"Applied", "already-applied":"Duplicate ACK","ack-timeout":"ACK timed out",unavailable:"Offline / 5xx",
 "connection-error":"Connection failed","rejected-by-practice":"Rejected","lease-expired":"Lease expired","bad-ack":"Invalid ACK"};
const faultLabels={offline:"Offline · HTTP 503","drop-next-ack":"Next ACK will be lost",reject:"Rejecting · HTTP 422",online:"Online",unreachable:"Not reachable"};
let state={lab:{messages:[],attempts:[]},practice:null},selected=null,busy=false,stage=-1,replayIndex=-1,signature="";

function element(tag,txt="",cls=""){const n=document.createElement(tag);if(txt)n.textContent=txt;if(cls)n.className=cls;return n;}
function badge(code,text=labels[code]??code){return element("span",text,"badge "+code);}
function label(text){$("run-status").textContent=text;}
function button(text,onClick,cls=""){const b=element("button",text,cls);b.type="button";b.addEventListener("click",onClick);return b;}
function facts(row){return row.reportKey+" · r"+row.revision;}
function selectedMessage(){return state.lab.messages.find(m=>m.messageId===selected);}
function setBusy(next){
 busy=next;
 for(const b of document.querySelectorAll("#faults button,#walkthrough"))b.disabled=busy;
 $("retry").disabled=busy||!!recording||!["queued","retry","dead"].includes(selectedMessage()?.state);
}
function setSteps(next){
 stage=next;
 const deck=recording?recording.map(s=>s.label):[
  "01 · Queue with practice offline",
  "02 · Recover and deliver the original",
  "03 · Commit the correction without an ACK",
  "04 · Retry; no second application"
 ];
 $("walk-steps").hidden=next<0&&!recording;
 const nodes=deck.map((step,i)=>{
  const li=element("li",recording?"":step,i<next?"done":i===next?"current":"");
  if(recording)li.append(button(step,()=>showReplay(i)));
  if(i===next)li.setAttribute("aria-current","step");
  return li;
 });
 $("walk-steps").replaceChildren(...nodes);
}
function render(force=false){
 const nextSignature=JSON.stringify([state,selected]);
 if(!force&&signature===nextSignature)return;
 signature=nextSignature;
 const {messages,attempts}=state.lab, practice=state.practice;
 if(!selectedMessage())selected=messages[0]?.messageId??null;
 const focus=document.activeElement?.dataset?.message;
 const picked=selectedMessage();
 const fault=practice?.fault??"unreachable",pending=messages.filter(m=>["queued","sending","retry"].includes(m.state)).length;
 $("route-queue").textContent=pending+" awaiting delivery";
 $("route-attempts").textContent=attempts.length+" logged attempts";
 $("route-practice").textContent=faultLabels[fault];$("practice-status").dataset.fault=fault;
 for(const b of document.querySelectorAll("[data-fault]"))if(b.tagName==="BUTTON")b.setAttribute("aria-pressed",String(b.dataset.fault===fault));
 $("outbox-totals").replaceChildren(badge("queued",pending+" pending"),
    badge("delivered",messages.filter(m=>m.state==="delivered").length+" delivered"),
    badge("dead",messages.filter(m=>m.state==="dead").length+" need review"));
 $("queue").replaceChildren(...(messages.length?messages.map(m=>{
  const b=button("",()=>{selected=m.messageId;render(true);},"queue-row");b.dataset.message=m.messageId;
  b.setAttribute("aria-current",String(m.messageId===selected));const text=element("div");
  text.append(element("strong",facts(m)),element("small",m.attempts+(m.attempts===1?" attempt · ":" attempts · ")+m.messageId));b.append(text,badge(m.state));return b;
 }):[element("p","No deliveries yet. Queue a sample or run the demo.","empty")]));
 if(focus)Array.from($("queue").children).find(n=>n.dataset.message===focus)?.focus();
 const trace=$("trace");trace.replaceChildren();
 if(!picked)trace.append(element("p","Select a message to inspect its delivery attempts.","empty"));
 else{
  const header=element("div","","trace-meta");
  const receiverRecord=practice?.applications.find(a=>a.messageId===picked.messageId);
  header.append(element("strong",facts(picked)),element("p",picked.messageId,"trace-id"));
  if(receiverRecord)header.append(element("div",receiverRecord.correlationId,"trace-id"));
  if(picked.state==="retry")header.append(element("p","Next attempt due "+fmt.format(new Date(picked.due))+(recording?" UTC.":" UTC. Retry now makes it eligible immediately.")));
  if(picked.state==="dead")header.append(element("p","Automatic retries stopped. Fix the issue, then use Retry now to replay the same message."));
  trace.append(header);
  for(const a of attempts.filter(a=>a.messageId===picked.messageId)){
   const row=element("div","","attempt-row"),left=element("div"),right=element("div");
   left.append(element("strong","#"+a.number,"trace-id"),element("time",fmt.format(new Date(a.at))));
   right.append(badge(a.outcome),element("p",a.detail));row.append(left,right);trace.append(row);
  }
  if(!attempts.some(a=>a.messageId===picked.messageId))trace.append(element("p","Not attempted yet. An earlier revision of this report may still be pending.","empty"));
 }
 const list=practice?.applications??[];
 $("receiver").replaceChildren(...(list.length?list.map(a=>{
   const row=element("div","","receipt-row"),heading=element("div");
   heading.append(element("strong",facts(a)),badge("applied","Applied once"));
   row.append(heading,element("div",a.messageId+" · "+a.correlationId,"trace-id"),
   element("p",fmt.format(new Date(a.applied))+" UTC · "+a.duplicateAcks+" duplicate ACK"+(a.duplicateAcks===1?"":"s")+", no additional application"),
   element("p",a.report.results.map(v=>v.label+": "+v.value+" "+v.unit).join(" · ")));
   return row;
 }):[element("p",practice?"No report has been applied by the practice yet.":"Receiver unavailable. Lab messages stay in the outbox.","empty")]));
 setBusy(busy);
}
async function request(path,post=false){
 const res=await fetch("/api/transport"+path,post?{method:"POST",headers:{"Content-Type":"application/json"},body:"{}"}:undefined);
 if(!res.ok)throw Error("Request failed (HTTP "+res.status+"). Check that both local services are running.");
 return res.status===204?null:res.json();
}
async function fetchState(){const next=await request("");state=next;render();return next;}
async function fresh(action){
 if(busy)return;
 setBusy(true);
 try{await action();}
 catch(error){label(error.message||"Something went wrong.");}
 finally{setBusy(false);}
}
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function waitFor(test,ms=12000){
 const deadline=Date.now()+ms;
 do{
  await fetchState();
  const result=test();if(result)return result;
  await delay(165);
 }while(Date.now()<deadline);
 throw Error("The expected delivery state did not arrive in time. Inspect the event trace.");
}
function token(){return Array.from(window.crypto.getRandomValues(new Uint8Array(4)),x=>x.toString(16).padStart(2,"0")).join("");}
function byKey(key,revision){return state.lab.messages.find(m=>m.reportKey===key&&m.revision===revision);}
function choose(message){selected=message.messageId;render(true);}
function showReplay(i){
 replayIndex=i;const frame=recording[i];state=frame.state;
 selected=frame.focus??state.lab.messages[0]?.messageId??null;
 setSteps(i);render(true);label(frame.label);
}

$("walkthrough").addEventListener("click",()=>fresh(async()=>{
 if(recording){showReplay((replayIndex+1)%recording.length);return;}
 const batch=token(),key="demo-lab-"+batch;
 await fetchState();
 if(state.lab.messages.some(m=>["queued","retry","sending"].includes(m.state)))
  throw Error("Wait for existing deliveries to finish before changing the practice for this walkthrough.");
 let changed=false;
 try{
  setSteps(0);label("Setting the practice offline and submitting a final report…");
  await request("/fault/offline",true);changed=true;await request("/scenarios/"+batch+"/final",true);
  const waiting=await waitFor(()=>{const m=byKey(key,1);return m?.state==="retry"?m:null;});choose(waiting);
  label("Lab saved the report. Practice returned 503. The message is retained.");await delay(850);

  setSteps(1);await request("/fault/online",true);
  try{await request("/retry/"+waiting.messageId,true);}catch{ /* Worker may already have it. */ }
  await waitFor(()=>byKey(key,1)?.state==="delivered");
  label("Practice received the original. Next, the correction is saved but the ACK is lost.");await delay(850);

  setSteps(2);await request("/fault/drop-next-ack",true);await request("/scenarios/"+batch+"/corrected",true);
  const uncertain=await waitFor(()=>{
   const m=byKey(key,2);
   return m&&state.lab.attempts.some(a=>a.messageId===m.messageId&&a.outcome==="ack-timeout")?m:null;
  });choose(uncertain);
  label("The sender timed out, but the practice had already saved revision 2.");await delay(700);

  setSteps(3);
  const applied=await waitFor(()=>{
   const m=byKey(key,2);
   const p=state.practice?.applications.filter(x=>x.messageId===m?.messageId)??[];
   return m?.state==="delivered"&&p.length===1&&p[0].duplicateAcks>0?m:null;
  });
  choose(applied);setSteps(4);label("Verified: acknowledgement lost, message retried, correction applied only once.");
 }finally{
  if(changed)try{await request("/fault/online",true);}catch{/* Surface the failure already shown by the walkthrough. */}
 }
}));
$("faults").addEventListener("click",event=>{
 const mode=event.target.closest("[data-fault]")?.dataset.fault;
 if(mode)void fresh(async()=>{await request("/fault/"+mode,true);await fetchState();label("Practice mode: "+faultLabels[mode]+".");});
});
$("queue-sample").addEventListener("click",()=>fresh(async()=>{
 const batch=token();await request("/scenarios/"+batch+"/final",true);await fetchState();
 const row=byKey("demo-lab-"+batch,1);if(row)choose(row);label("Synthetic report recorded; delivery starts automatically.");
}));
$("retry").addEventListener("click",()=>fresh(async()=>{
 const m=selectedMessage();if(!m)return;
 await request("/retry/"+m.messageId,true);await fetchState();label("Same message ID queued for retry.");
}));
if(recording){
 $("mode-label").textContent="RECORDED · TWO SERVICES";
 $("scenario-title").textContent="Replay the fault timeline";
 $("controls-help").textContent="Snapshots from a real local run. Select a step to inspect its outbox, attempts and practice receipts.";
 $("faults").hidden=true;$("retry").hidden=true;$("walkthrough").textContent="Next recorded step";
 showReplay(0);
}else{
 void fetchState().then(()=>label("Ready. Start with the guided demo or choose a fault.")).catch(e=>label(e.message));
 window.setInterval(()=>{if(!busy&&!document.hidden)void fetchState().catch(e=>label(e.message));},1600);
}
