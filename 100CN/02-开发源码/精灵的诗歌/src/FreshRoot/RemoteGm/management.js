"use strict";
let careerView=null,taskView=null;
const taskStates={available:"可接",active:"已接取",completed:"已完成",locked:"条件未满足"};
const taskGrades={epic:"主线",achievement:"成就",side:"外传",title:"称号",sub:"子任务",episode:"剧情",mission:"使命",daily:"日常",special:"特殊",realization:"觉醒",system:"系统",invisible:"隐藏",automission:"自动任务","auto daily mission":"自动日常","daily mission":"每日任务","common unique":"普通","normaly repeat":"重复","op hope mission":"代号希望","special daily schedule":"活动日常",urgent:"紧急",wedding:"婚礼"};
function options(select,rows,value){select.replaceChildren(...rows.map(x=>{const node=document.createElement("option");node.value=x.id;node.textContent=x.name;return node;}));if(value!==undefined)select.value=String(value);}
function careerBranches(){const job=careerView?.data.jobs.find(x=>x.id===Number(el("career-job").value));options(el("career-branch"),job?.branches||[]);careerStages();}
function careerStages(){const job=careerView?.data.jobs.find(x=>x.id===Number(el("career-job").value)),branch=job?.branches.find(x=>x.id===Number(el("career-branch").value));options(el("career-stage"),branch?.stages||[]);}
async function loadCareers(){
  careerView=null;
  if(!selected)return;
  const target=selected.characterId,view=await command("gm-panel",{characterId:target,panel:"careers"});
  if(selected?.characterId!==target)return;
  careerView=view;const d=view.data;
  options(el("career-job"),d.jobs,d.job);careerBranches();
  el("career-branch").value=String(d.grow&15);careerStages();el("career-stage").value=String(d.grow>>4);
  const job=d.jobs.find(x=>x.id===d.job),branch=job?.branches.find(x=>x.id===(d.grow&15));
  el("career-current").textContent=job?.name+" · "+branch?.name+" · "+["未觉醒","一觉","二觉","三觉"][d.grow>>4]+" · Lv."+d.level+" · 剩余 SP "+d.sp+" / TP "+d.tp;
  el("career-sp").value=d.sp;el("career-tp").value=d.tpBonus;
  el("career-skills").replaceChildren(...d.skills.map(s=>{const tr=document.createElement("tr");for(const value of [s.id,"Lv."+s.level,s.slot]){const td=document.createElement("td");td.textContent=value;tr.append(td);}return tr;}));
}
function careerEdit(edit){try{if(!careerView)throw new Error("请先刷新职业。");void review("gm-panel-edit",{...rolePayload(),panel:"careers",token:careerView.token,edit});}catch(error){notify(error.message,true);}}
async function loadTasks(page=1){
  taskView=null;el("task-confirm-name").value="";el("task-undo-list")?.remove();
  if(!selected)return;
  const target=selected.characterId,grade=el("task-grade").value;
  const view=await command("task-list",{characterId:target,search:el("task-search").value,state:el("task-state").value,grade,page});
  if(selected?.characterId!==target)return;
  taskView=view;options(el("task-grade"),[{id:"",name:"全部类别"},...view.grades.map(id=>({id,name:taskGrades[id]||id}))],grade);
  el("task-rows").replaceChildren(...view.rows.map(q=>{
    const tr=document.createElement("tr"),check=document.createElement("input");check.type="checkbox";check.value=q.id;check.className="task-choice";check.disabled=q.shared||(!q.canComplete&&q.state!=="completed");check.setAttribute("aria-label","选择任务 "+q.id);
    const cell=document.createElement("td");cell.append(check);tr.append(cell);
    const title=document.createElement("td"),name=document.createElement("strong"),detail=document.createElement("small");name.textContent=q.name;detail.textContent="#"+q.id+" · "+(taskGrades[q.grade]||q.grade)+" · Lv."+q.min+(q.shared?" · 账号共享":"");title.append(name,detail);tr.append(title);
    const state=document.createElement("td");state.textContent=taskStates[q.state];tr.append(state);
    const action=document.createElement("td"),button=document.createElement("button");button.textContent=q.state==="completed"?"取消完成":"完成";button.disabled=check.disabled;button.dataset.blocked=String(check.disabled);button.onclick=()=>taskEdit(q.state==="completed"?"uncomplete":"complete",[q.id]);action.append(button);tr.append(action);return tr;
  }));
  el("task-select-all").checked=false;
  el("task-prev").dataset.blocked=String(view.page<=1);el("task-next").dataset.blocked=String(view.page>=view.pages);
  el("task-page").textContent="第 "+view.page+" / "+view.pages+" 页 · 匹配 "+view.total+" 项 · 已接 "+view.activeCount+" / 已完成 "+view.completedCount;
}
function taskEdit(action,ids){try{
  if(!taskView)throw new Error("请先刷新任务。");
  const payload={...rolePayload(),token:taskView.token,action};
  if(action==="reset"||action==="clear-active"){payload.confirmName=el("task-confirm-name").value;if(payload.confirmName!==selected?.name)throw new Error("请填写当前角色名确认清空。");}
  else {payload.ids=ids||Array.from(document.querySelectorAll(".task-choice:checked"),x=>Number(x.value));if(!payload.ids.length)throw new Error("请先选择任务。");}
  void review("task-edit",payload);
}catch(error){notify(error.message,true);}}
el("career-job").onchange=careerBranches;el("career-branch").onchange=careerStages;
el("career-refresh").onclick=()=>run(loadCareers);
el("career-save").onclick=()=>careerEdit({action:"set",job:Number(el("career-job").value),branch:Number(el("career-branch").value),stage:Number(el("career-stage").value)});
el("career-sp-save").onclick=()=>careerEdit({action:"sp",value:Number(el("career-sp").value)});
el("career-tp-save").onclick=()=>careerEdit({action:"tp",value:Number(el("career-tp").value)});
el("career-reset").onclick=()=>careerEdit({action:"reset"});
el("task-search-form").onsubmit=event=>{event.preventDefault();void run(()=>loadTasks(1));};
el("task-refresh").onclick=()=>run(()=>loadTasks(taskView?.page||1));
el("task-prev").onclick=()=>run(()=>loadTasks(Math.max(1,(taskView?.page||1)-1)));
el("task-next").onclick=()=>run(()=>loadTasks(Math.min(taskView?.pages||1,(taskView?.page||1)+1)));
el("task-select-all").onchange=event=>{for(const box of document.querySelectorAll(".task-choice:not(:disabled)"))box.checked=event.target.checked;};
el("task-complete").onclick=()=>taskEdit("complete");el("task-chain").onclick=()=>taskEdit("chain");el("task-uncomplete").onclick=()=>taskEdit("uncomplete");
el("task-clear-active").onclick=()=>taskEdit("clear-active");el("task-reset").onclick=()=>taskEdit("reset");
el("task-history").onclick=()=>run(async()=>{const view=await command("gm-history",rolePayload());print(view);const target=el("task-undo-list");target?.remove();const area=document.createElement("div");area.id="task-undo-list";area.className="actions";for(const record of view.items){const button=document.createElement("button");button.textContent=record.time+" · "+record.label+(record.conflict?"（"+record.conflict+"）":" · 撤销");button.disabled=!!record.conflict;button.dataset.blocked=String(!!record.conflict);button.onclick=()=>{void review("gm-undo",{...rolePayload(),snapshot:record.id});};area.append(button);}el("task-history").parentElement.append(area);});
