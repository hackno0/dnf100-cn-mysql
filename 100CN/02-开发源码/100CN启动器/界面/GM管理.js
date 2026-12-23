"use strict";
// 常用操作和控制台共用一份分组表，窄窗口、搜索与直接跳转保持相同名称。
const el=id=>document.getElementById(id);
const groups={core:"常用功能",other:"管理工具",dev:"开发调试"};
const normalGroups=[
 ["邮件",["mail","物品邮件","mail"],["batch","批量邮件","gift"]],
 ["角色",["money","金币与点券","coin"],["grow","疲劳与等级","user"],["quest","任务进度","task"],["counter","副本次数","map"],["gear","装备属性","layers"]],
 ["管理",["event","全服活动","calendar"],["undo","快照撤销","undo"],["records","操作记录","clock"]]
];
const panelGroups=[
 ["角色",["role","角色进阶","user"],["bag","背包与装备","box"],["affix","词条自定义","diamond"],["cargo","仓库与金库","layers"],["jobs","任务批处理","task"]],
 ["发放",["send","装备与物品","gift"],["jade","未央幻境","gm"],["closet","装扮搭配","grid"],["post","邮件管理","mail"]],
 ["账号",["team","冒险团与佣兵","map"],["guild","公会管理","shield"],["perks","网吧特权","view"]],
 ["副本",["challenges","攻坚与周常","calendar"],["maps","副本查询","book"],["rates","掉落与疲劳","coin"]]
];
const panelNames=new Map(panelGroups.flatMap(g=>g.slice(1)));
function menuMarkup(list,prefix=""){
 return list.map(([name,...tools])=>'<section><h2>'+name+'</h2>'+tools.map(([key,label,icon])=>
  '<a href="#'+prefix+key+'">'+glyph(icon)+label+'</a>').join("")+'</section>').join("");
}
el("links").innerHTML=menuMarkup(normalGroups)+'<a href="#debug" hidden>开发调试</a>';
el("gcBar").innerHTML=menuMarkup(panelGroups,"control/");
const toolLabels=new Map([...document.querySelectorAll(".gm-menu a")].map(a=>[a.hash.slice(1),a.textContent]));
const entries=[
 ...[["role","角色进阶","经验、转职觉醒、特殊槽、洗点、副职业、SP、TP 和契约"],
 ["bag","背包与装备","按名称和格位找物品，核对数量后删除"],
 ["affix","装备词条","改造、锻造、黑鸦遴选、神话、残香及奥兹玛"],
 ["cargo","仓库和金库","物品移入移出、金币存取、整理、免费扩容"],
 ["send","多件赠礼","检索本区物品，为不同装备设置属性并分封寄送"],
 ["closet","装扮搭配","查看穿戴、按部位组合，发到邮箱或装扮栏"],
 ["jade","未央幻境","司南、辟邪玉、玉荣，按来源阶随机或选词条"],
 ["jobs","任务批处理","筛选任务、接取、标记可交和无奖励完成"],
 ["post","邮件管理","最近 100 封邮件，保护收藏和待领取附件"],
 ["guild","公会管理","公会经验、资金、结晶体、贡献和大厅升级"],
 ["team","冒险团与佣兵","查看冒险团、讨伐和佣兵编队"],
 ["challenges","攻坚与周常","分组刷新入场、结算与每日特奖"],
 ["maps","副本查询","查询地图、迷宫、难度和任务门槛"],
 ["perks","网吧特权","额外疲劳、登录礼盒和租赁礼盒"],
 ["rates","掉落与疲劳","四项掉率、疲劳倍率、入场费用和次数"]].map(([id,name,note])=>["other",name,note+"。",id==="rates"?"本机全部角色":id==="maps"||id==="team"?"仅查看":"修改前退到选角界面","gm-panel","GM 控制台 · "+panelNames.get(id),"control/"+id]),
 ["core","服务与角色","查服务状态、存储方式、角色列表与在线情况。","本机服务运行中","status · characters","切换本机角色后可查看等级和在线状态。","mail"],
 ["core","物品邮件","按中文名或编号查询当前 PVF，选取后发到角色邮箱。","含已合并到客户端的 MOD 物品","mail · inbox","查找时预览客户端物品图标。带强化或增幅的装备请用批量邮件，可只选一人。","mail"],
 ["core","金币","查询、增加或指定角色余额。","修改前退到选角界面","gold-status · gold","可以指定为零。增加时要填正整数，余额不能超过 2,147,483,647。","money","gold"],
 ["core","点券","查询、增加或指定角色点券。","修改前退到选角界面","cera-status · cera","当前接口按角色处理。切换角色后可查看对应余额。","money","cera"],
 ["core","疲劳值","查看剩余疲劳，恢复指定点数或直接补满。","离开副本后可操作","fatigue-status · fatigue","在城镇也能恢复。若填入的点数超过所缺点数，只会补到上限。","grow","full"],
 ["core","等级","指定角色等级，服务端随等级计算 SP。","角色离线，等级 1–100","level","修改后本级经验重置为该等级起点。","grow","level"],
 ["core","任务进度","一键解锁全部副本前置，也可按等级完成或手填任务。","修改前退到选角界面","quest-dungeons · quests · quest-complete · quest-uncomplete","副本前置独立确认，保留门票、次数及疲劳，包含账号共用任务。手填每批至多 100 项。","quest"],
 ["core","全服活动","按名称或编号查活动，切换总开关或单项开关。","影响本机服务的全部角色","events-status · events-update","开启后全天开放。保存前会列出受影响的项目，参加和领奖条件见各活动说明。","event"],
 ["other","副本次数","调整一个角色的副本入场、翻牌或首领奖励已用次数。","角色离线","gm-counts · gm-count-set","洞察之眼、魔界大战、流放者山脉和黑鸦之境共用实际结算计数。","counter"],
 ["other","任务检索","按中文名、编号、类型或跳过原因检索全表。","可预览适用范围","quest-preview · quest-level","一键完成前先核对角色、等级、觉醒及互斥分支。","quest"],
 ["other","发放清单与回执","查装备选项，准备批次、按人发信、查看个人和整批回执。","已送达项不会重发","item-options · full-prepare · full-mail · receipt · full-receipt","准备清单不会发信。确认发送后，重开启动器可以继续补发。","batch"],
 ["other","单件装备属性","分别调整背包或身上装备的强化、增幅属性和等级。","角色离线","gm-gear · gm-gear-set","按物品所在位置核对，保留同名其他装备。","gear"],
 ["other","操作前快照与撤销","按角色查看变更记录，在没有冲突时撤销。","角色离线","gm-history · gm-undo","只保留最近 30 次相关修改，不撤销已寄出的邮件或全服设置。","undo"],
 ["other","操作记录","查看最近的操作对象、时间和回执。","本次打开启动器期间","records","保留最近 100 条，关闭后可在启动日志中查看。","records"],
 ["dev","开发调试","对指定在线角色所在房间发起一次开发清房。","仅供主动测试","test-clear-room-now","进入副本后明确勾选并确认。按正常击杀流程结算，会改变测试角色进度。","debug"]
];
const destination=([,,,,,,target,option])=>"#"+target+(option?"/"+option:"");
function matchingTools(query,filter){
 const rank=e=>e[1]===query?0:e[1].includes(query)?1:toolLabels.get(e[6]).includes(query)?2:3;
 return entries.filter(e=>filter(e)&&(groups[e[0]]+" "+toolLabels.get(e[6])+" "+e.join(" ")).toLowerCase().includes(query))
  .sort((a,b)=>rank(a)-rank(b));
}
let category="all";
function renderCatalog(){
 const query=el("query").value.toLowerCase().trim();
 el("catalog").scrollTop=0;
 el("catalog").innerHTML=matchingTools(query,e=>category==="all"||category===e[0]).map(entry=>{
  const [group,name,scope,limit]=entry;
  const i=entries.indexOf(entry);
  const cls=group==="core"?"":group==="other"?"amber":"red";
  return '<article class="entry"><div><h3><a href="'+destination(entry)+'">'+name+glyph("arrow")+'</a></h3><span class="tag '+cls+'">'+groups[group]+'</span></div><p>'+scope+'</p><span>'+limit+'</span><button class="textlink" aria-label="查看'+name+'" data-row="'+i+'">详情'+glyph("next")+'</button></article>';
 }).join("")||'<p class="empty">没有找到对应功能。可以换个关键词或选择「全部」。</p>';
}
el("query").oninput=renderCatalog;
el("categories").onclick=e=>{
 const b=e.target.closest("button");if(!b)return;
 category=b.dataset.kind;
 for(const t of el("categories").children)t.setAttribute("aria-pressed",String(t===b));
 renderCatalog();
};
el("cancel").onclick=()=>el("pop").close();
el("catalog").onclick=e=>{
 const b=e.target.closest("button");if(!b)return;
 const entry=entries[b.dataset.row], [group,name,scope,limit,ops,note,target]=entry;
 el("ptitle").textContent=name;
 el("pbody").innerHTML='<p>'+scope+'</p><p class="amber">'+limit+'</p><p>'+note+'</p><p class="hint">'+groups[group]+'</p><code>'+ops+'</code><button class="btn primary" id="openTool">打开'+toolLabels.get(target)+'</button>';
 el("openTool").onclick=()=>{
  el("pop").close();
  location.hash=destination(entry);
 };
 el("pop").showModal();
};

const ideas=[
 ["物品图标预览","在搜索结果里对照本版物品图标和编号。","mail","mail"],
 ["批量邮件防重","保存收件清单，查看回执，补发尚未送达的邮件。","batch","gift"],
 ["单角色次数管理","按副本调整所选角色的实际已用次数。","counter","map"],
 ["操作前快照与撤销","核对变动前后数值与后续进度。","undo","undo"],
 ["装备属性编辑","选择指定格子的装备，调整强化或增幅。","gear","layers"]
];
function presentIdea(){
 el("ideaList").innerHTML=ideas.map(([name,note,tool,icon])=>'<a class="gm-tool" href="#'+tool+'">'+glyph(icon)+'<strong>'+name+'</strong><span>'+note+'</span>'+glyph("next")+'</a>').join("");
}

// 快速查找只改变菜单，保留正在填写的内容。回车和鼠标共用普通链接及离页核对。
const gmNavigation=(()=>{
 const input=el("toolQuery"),out=el("toolResults"),compact=el("toolMenu");
 const controls=el("gcBar"),regular=el("links");
 let current="";
 const isPanel=()=>current.startsWith("control/");
 function find(){
  const text=input.value.trim().toLowerCase();
  regular.hidden=!!text||isPanel();
  controls.hidden=!!text||!isPanel();
  compact.hidden=!!text;
  out.hidden=!text;
  if(!text){out.replaceChildren();return;}
  const hits=matchingTools(text,e=>e[0]!=="dev");
  out.innerHTML='<h2 role="status">'+(hits.length?"找到 "+hits.length+" 项":"没有匹配的功能")+'</h2>'+
    (hits.map(entry=>'<a href="'+destination(entry)+'">'+entry[1]+glyph("next")+'</a>').join("")||
    '<p>试试「疲劳」或「装备」。按 Esc 返回菜单。</p>');
  out.scrollTop=0;
 }
 function select(tab,panel){
  current=tab==="control"?"control/"+panel:tab;
  for(const nav of [regular,controls]){
   for(const a of nav.querySelectorAll("a")){
    if(a.hash==="#"+current)a.setAttribute("aria-current","page");else a.removeAttribute("aria-current");
   }
  }
  // 两组入口各自记住本次打开的工具，不记录角色或参数。
  if(tab!=="debug")el(isPanel()?"consoleLink":"toolsLink").hash=current;
  compact.innerHTML=(isPanel()?panelGroups:normalGroups).map(([name,...tools])=>'<optgroup label="'+name+'">'+tools.map(([key,label])=>
    '<option value="'+(isPanel()?"control/":"")+key+'">'+label+'</option>').join("")+'</optgroup>').join("");
  if(tab==="debug")compact.add(new Option("开发调试","debug"));
  compact.value=current;
  input.value="";find();
  const menu=isPanel()?controls:regular;
  menu.querySelector("[aria-current=page]")?.scrollIntoView({block:"nearest"});
 }
 compact.onchange=()=>{
  const target=compact.value;
  compact.value=current;
  location.hash=target;
 };
 input.oninput=find;
 out.onclick=e=>{
  const link=e.target.closest("a");
  if(!link||link.hash!==location.hash)return;
  // 同一页改过下拉选项后，再用搜索切回原选项时不会触发 hashchange。
  e.preventDefault();
  input.value="";find();
  const option=link.hash.split("/")[1];
  const field=current==="money"?el("currency"):current==="grow"?el("growth"):null;
  if(field&&option&&field.value!==option){
   field.value=option;
   field.dispatchEvent(new Event("input",{bubbles:true}));
  }
  (field||input).focus();
 };
 function jump(e,field,first){
  if(e.isComposing)return;
  if(e.key==="Escape"&&field===input){e.preventDefault();input.value="";find();input.focus();}
  if(e.key==="Enter"&&field.value.trim()&&first){e.preventDefault();first.click();}
  if(e.key==="ArrowDown"&&first){e.preventDefault();first.focus();}
 }
 input.onkeydown=e=>jump(e,input,out.querySelector("a"));
 el("query").onkeydown=e=>jump(e,el("query"),el("catalog").querySelector("a"));
 out.onkeydown=e=>{
  if(e.key==="Escape")jump(e,input,null);
  if(!["ArrowUp","ArrowDown"].includes(e.key))return;
  e.preventDefault();
  const next=e.key==="ArrowDown"?e.target.nextElementSibling:e.target.previousElementSibling;
  (next?.matches("a")?next:input).focus();
 };
 addEventListener("keydown",e=>{
  if(e.isComposing||e.altKey||e.shiftKey||!e.ctrlKey||e.key.toLowerCase()!=="k"||document.querySelector("dialog[open]"))return;
  e.preventDefault();
  if(!el("ideas").hidden){location.hash="index";return;}
  const field=el("desk").hidden?el("query"):input;
  field.focus();field.select();
 });
 return {select};
})();
