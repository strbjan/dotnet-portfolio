"use strict";
const $=id=>document.getElementById(id);
const call=(path,init)=>fetch("/api/"+path,init);
const post={method:"POST",headers:{"Content-Type":"application/json"},body:"{}"};
const date=new Intl.DateTimeFormat("en-GB",{dateStyle:"medium",timeStyle:"medium",timeZone:"UTC"});
const time=new Intl.DateTimeFormat("en-GB",{timeStyle:"medium",timeZone:"UTC"});
const recording=window.LABRELAY_RECORDING;
let data={active:[],events:[]},scenarios=[],selected=null,filter="all",busy=false;

function el(tag,txt="",cls=""){
 const n=document.createElement(tag);if(txt)n.textContent=txt;if(cls)n.className=cls;return n;
}
function receiptLabel(e){return "EVT-"+String(e.sequence).padStart(3,"0");}
function sceneLabel(id){return scenarios.find(s=>s.id===id)?.title||"API submission";}
function message(text){$("status").textContent=text;}
function badge(e){return el("span",e.outcome,"badge "+e.outcome);}
function setBusy(next){
 busy=next;for(const b of document.querySelectorAll(".scenario,#walkthrough,#clear"))b.disabled=busy;
 $("scenarios").setAttribute("aria-busy",String(next));
}
function list(){
 const view=data.events.filter(e=>filter==="all"||e.outcome===filter);
 $("events").replaceChildren(...(view.length?view.map(e=>{
  const button=el("button","","event");button.type="button";button.setAttribute("aria-current",String(selected===e.sequence));
  const title=el("div");title.append(el("strong",sceneLabel(e.source)),el("small",(e.key??"No active report")+" · "+time.format(new Date(e.received))+" UTC"));
  button.append(el("span",receiptLabel(e),"token"),title,badge(e));
  button.addEventListener("click",()=>{selected=e.sequence;list();detail();$("events").children[view.findIndex(x=>x.sequence===e.sequence)]?.focus();});
  return button;
 }):[el("p","No events match this view.","empty")]));
}
function detail(){
 const box=$("detail"), e=data.events.find(x=>x.sequence===selected);
 if(!e){box.replaceChildren(el("p","Select a receipt to inspect its outcome and evidence.","empty"));return;}
 const title=el("h3",receiptLabel(e)+" · "+sceneLabel(e.source));
 const eventLine=el("p",date.format(new Date(e.received))+" UTC · ");
 eventLine.append(badge(e));box.replaceChildren(title,eventLine);
 const related=data.events.find(x=>x.sequence===e.relatedSequence);
 if(e.outcome==="duplicate"&&related){
  box.append(el("p","Matches "+receiptLabel(related)+", revision "+related.revision+". No new report version was written.","label"));
  box.append(el("p","SHA-256 "+e.fingerprint,"code label"));
 }
 if(e.issues.length){
  const issues=el("ul");
  for(const issue of e.issues){
   const item=el("li");item.append(el("strong",issue.code),el("code",issue.path,"code"),el("p",issue.detail));issues.append(item);
  }
  box.append(issues);
  if(related)box.append(el("p","Active revision unchanged. See "+receiptLabel(related)+".","label"));
 }
 if(!e.report)return;
 const r=e.report;
 box.append(el("p",r.key+" · revision "+e.revision+" · "+r.subject,"label"));
 box.append(el("p","FHIR status "+r.status+" · issued "+date.format(new Date(r.issued))+" UTC","label"));
 const table=el("table","","versions");
 const columns=related?.report?["Observation","Previous","Current"]:["Observation","Value"];
 const head=el("thead"), hr=el("tr");
 for(const col of columns){const th=el("th",col);th.scope="col";hr.append(th);}
 head.append(hr);table.append(head);
 const body=el("tbody");
 const before=new Map((related?.report?.results??[]).map(x=>[x.code,x]));
 const after=new Map(r.results.map(x=>[x.code,x]));
 for(const code of new Set([...after.keys(),...before.keys()])){
  const prior=before.get(code), result=after.get(code), tr=el("tr");
  tr.append(el("td",(result??prior).label));
  if(related?.report)tr.append(el("td",prior?prior.value+" "+prior.unit:"Not present"));
  tr.append(el("td",result?result.value+" "+result.unit:"Removed",related?.report&&prior?.value!==result?.value?"changed":""));
  body.append(tr);
 }
 table.append(body);box.append(table);
}
function apply(newData,sequence){
 data=newData;if(sequence!==undefined)selected=sequence;
 $("active-count").textContent=data.active.length;
 $("rejected-count").textContent=data.rejected;
 $("duplicate-count").textContent=data.duplicates;
 $("corrected-count").textContent=data.corrections;
 list();detail();
}
async function refresh(sequence){
 const response=await call("inbox");if(!response.ok)throw Error("Inbox request failed.");
 apply(await response.json(),sequence);
}
async function fixture(id){
 if(recording){
  const step=recording.steps.find(s=>s.id===id);
  if(!step)throw Error("Fixture not in the recorded walkthrough.");
  $("payload-json").textContent=step.payload;
  filter="all";renderFilters();apply(step.inbox,step.receipt.sequence);
  message(receiptLabel(step.receipt)+" recorded as "+step.receipt.outcome+".");
  return step.receipt;
 }
 const res=await call("fixtures/"+id,post);
 if(![200,201,422].includes(res.status))throw Error("Could not run fixture ("+res.status+").");
 const e=await res.json();
 const payload=await call("fixtures/"+id);
 if(payload.ok)$("payload-json").textContent=await payload.text();
 filter="all";renderFilters();await refresh(e.sequence);
 message(receiptLabel(e)+" recorded as "+e.outcome+".");
 return e;
}
async function operate(fn){
 if(busy)return;
 setBusy(true);
 try{await fn();}catch(e){message(e.message||"Something went wrong.");}
 finally{setBusy(false);}
}
function renderFilters(){
 for(const button of $("filters").querySelectorAll("button"))button.setAttribute("aria-pressed",String(button.dataset.filter===filter));
}
$("filters").addEventListener("click",e=>{
 const button=e.target.closest("[data-filter]");if(!button)return;
 filter=button.dataset.filter;renderFilters();list();
});
$("walkthrough").addEventListener("click",()=>operate(async()=>{
 if(!recording&&data.events.length&&!window.confirm("Clear existing demo events and run the four-step scenario?"))return;
 if(!recording){const reset=await call("demo/reset",post);if(!reset.ok)throw Error("Could not reset the inbox.");}
 for(const key of ["final","duplicate","broken","corrected"])await fixture(key);
 message("Walkthrough complete: accepted, deduplicated, quarantined, corrected.");
}));
$("clear").addEventListener("click",()=>operate(async()=>{
 if(recording){filter="all";renderFilters();$("payload-json").textContent="No fixture selected.";apply(recording.empty,null);message("Replay reset.");return;}
 if(!data.events.length||!window.confirm("Clear all synthetic inbox events?"))return;
 const reset=await call("demo/reset",post);if(!reset.ok)throw Error("Could not reset the inbox.");
 filter="all";renderFilters();$("payload-json").textContent="No fixture sent yet.";await refresh(null);message("Inbox cleared.");
}));
operate(async()=>{
 if(recording){
  $("mode-label").textContent="RECORDED .NET RUN";
  $("clear").textContent="Rewind";
  $("walkthrough").textContent="Replay full demo";
  scenarios=recording.scenarios;
 }else{
  const res=await call("fixtures");if(!res.ok)throw Error("Simulator unavailable.");
  scenarios=await res.json();
 }
 $("scenarios").replaceChildren(...scenarios.map((scene,i)=>{
  const button=el("button","","scenario");button.type="button";
  const meta=el("span");meta.append(el("strong",scene.title),el("small",scene.description));
  button.append(el("span",String(i+1).padStart(2,"0"),"num"),meta);
  button.addEventListener("click",()=>operate(()=>fixture(scene.id)));
  return button;
 }));
 if(recording)apply(recording.empty,null);else await refresh();
});
