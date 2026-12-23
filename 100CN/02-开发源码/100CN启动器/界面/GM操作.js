"use strict";
// 桌面端负责连接本区服务，网页只发送明确的管理动作。所有回传文本按纯文本显示。
(() => {
  const host=window.chrome?.webview, by=id=>document.getElementById(id);
  const editor=by("editor"), review=by("review");
  const esc=v=>String(v??"").replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
  const fmt=n=>Number(n).toLocaleString("zh-CN");
  const max=2147483647, num=id=>by(id).valueAsNumber, val=id=>by(id).value;
  const valid=(n,min=1,top=max)=>Number.isSafeInteger(n)&&n>=min&&n<=top;
  const pair=(a,b)=>'<div class="two">'+a+b+'</div>';
  const field=(id,label,value="",min=1,upper=max)=>'<label>'+label+'<input id="'+id+'" type="number" inputmode="numeric" min="'+min+'" max="'+upper+'" step="1" required class="control" value="'+esc(value)+'"></label>';
  const choice=(id,label,rows,active)=>'<label>'+label+'<select id="'+id+'" class="control">'+rows.map(([key,name])=>'<option value="'+esc(key)+'"'+(String(active)===String(key)?' selected':'')+'>'+esc(name)+'</option>').join("")+'</select></label>';
  const table=rows=>'<dl>'+rows.map(([key,value])=>'<div><dt>'+esc(key)+'</dt><dd>'+esc(value)+'</dd></div>').join("")+'</dl>';
  const btn=(id,text)=>'<button type="button" id="'+id+'" class="btn">'+esc(text)+'</button>';
  const time=iso=>new Date(iso).toLocaleString("zh-CN",{hour12:false});
  const who=()=>role?role.name+" · #"+role.characterId:"";
  const tabs=new Set(["control",...Array.from(by("links").querySelectorAll("a"),a=>a.hash.slice(1))]);
  let panel="role",tab="mail",selected=0,snapshot=null,role=null,data=null,task=null,queued=false,writing=false,mode=null;
  const canSearchItems=()=>["mail","batch","control"].includes(tab);
  let serial=0,buildReview=null;
  let questOptions={awaken:false,faction:0},lastBatch=null;
  const attrs=["强化","增幅 · 力量","增幅 · 智力","增幅 · 体力","增幅 · 精神"];
  const attrChoices=attrs.map((s,i)=>[i,s]);
  const offline=()=>role.online?"请先退回选角界面，再刷新角色。":"";
  const gradeNames={epic:"主线",achievement:"成就",side:"外传",title:"称号",sub:"子任务",episode:"剧情",mission:"使命",
    daily:"日常","daily mission":"每日任务",automission:"自动任务","auto daily mission":"自动日常","common unique":"普通",
    "normaly repeat":"重复",special:"特殊",realization:"觉醒","op hope mission":"代号希望",urgent:"紧急",wedding:"婚礼",
    "special daily schedule":"活动日常",system:"系统",invisible:"隐藏"};
  const questName=id=>window.cnQuestNames[id]||("任务 #"+id);
  const eventView={id:null,query:"",filter:"all"};
  let eventPanel=null;
  function showInfo(text,error=false) {
    by("feedback").hidden=!text;
    by("feedback").textContent=text;
    by("feedback").classList.toggle("gm-problem",error);
  }
  function lock(value) {
    by("workspace").setAttribute("aria-busy",String(value));
    by("reloadGm").disabled=value;
    by("person").disabled=value||!snapshot?.people?.length||tab==="event"||tab==="records";
    editor.inert=review.inert=value;
    if(by("eventEdit"))by("eventEdit").inert=value;
    document.querySelector(".sidebar").inert=writing;
    document.querySelector(".gm-chapter .tabs").inert=writing;
  }
  function request(content) {
    if(!host)return Promise.reject(new Error("请从工作区的 100CN 启动器打开 GM 管理。"));
    if(task)return Promise.reject(new Error("上次操作尚未完成。"));
    const id=Date.now()+"-"+(++serial);
    return new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>{
        if(task?.id!==id)return;
        task=null;
        reject(new Error("未收到服务回复。请点击刷新核对实际结果，避免重复操作。"));
      },content.kind==="search"?600000:120000);
      task={id,resolve,reject,timer};
      try{host.postMessage("gm:"+JSON.stringify({...content,id}));}
      catch(e){clearTimeout(timer);task=null;reject(e);}
    });
  }
  host?.addEventListener("message",event=>{
    const msg=event.data;
    if(msg?.type!=="gm"||!task||task.id!==msg.id)return;
    const t=task;task=null;clearTimeout(t.timer);
    if(msg.error)t.reject(new Error(msg.error));else t.resolve(msg.data);
  });
  function dialog(title,html) {
    if(by("pop").open)by("pop").close();
    by("ptitle").textContent=title;
    by("pbody").innerHTML=html;
    by("pop").showModal();
  }
  function screen(title,subtitle,html) {
    editor.innerHTML="<h1>"+esc(title)+"</h1><p>"+esc(subtitle)+'</p><div class="fields">'+html+"</div>";
  }
  function full(title,message) {
    review.hidden=true;by("workspace").classList.add("gm-single");
    screen(title,message,"");
  }
  function preview({op,args,rows,warning="",action,info="",stillCurrent}) {
    if(!snapshot?.ticket)warning="请刷新数据后再操作。";
    const target=tab==="event"||(tab==="control"&&panel==="rates")?"本机全部角色":who();
    const details=[["操作对象",target],...rows];
    review.innerHTML="<h3>"+glyph("eye")+"操作核对</h3>"+table(details)+
      '<p class="'+(warning?"amber":"gm-note")+'" role="status">'+esc(warning||info)+'</p>'+
      '<button type="button" class="btn primary" id="applyGm" '+(warning?"disabled":"")+'>'+esc(action)+'</button>';
    by("applyGm").onclick=()=>{
      if(warning||task||!snapshot?.ticket)return;
      if(stillCurrent&&!stillCurrent())return;
      const command={kind:"write",ticket:snapshot.ticket,op,args,characterId:tab==="event"?0:selected};
      dialog("确认"+action+"？",table(details)+'<p class="amber">'+esc(info||"本次操作会保存到本机存档。")+
        '</p><div class="gm-actions">'+btn("goBack","返回修改")+'<button class="btn primary" type="button" id="confirmGm">确认'+esc(action)+'</button></div>');
      by("goBack").onclick=()=>by("pop").close();
      by("goBack").focus();
      by("confirmGm").onclick=()=>{
        by("confirmGm").disabled=true;by("pop").close();
        if(stillCurrent&&!stillCurrent())return;
        void submit(command);
      };
    };
  }
  async function submit(command) {
    if(task||writing||command.ticket!==snapshot?.ticket)return;
    writing=true;lock(true);showInfo("正在提交，请稍候…");
    snapshot.ticket=null;
    try{
      const result=await request(command);
      writing=false;
      if(result.batch)lastBatch=result.batch;
      if(command.op==="quest-level")questOptions={awaken:false,faction:0};
      await load(result.message,result.eventRevision);
    }catch(e){
      writing=false;lock(false);
      // 服务回复异常时强制重新读取，绝不自动再次发放。
      by("applyGm").disabled=true;
      showInfo(e.message+"　请刷新数据后再操作。",true);
      by("reloadGm").focus();
    }
  }
  async function load(success="",eventRevision=null) {
    if(!tabs.has(tab))return;
    if(task){queued=true;return;}
    queued=false;buildReview=null;clearEventPanel();
    const view=tab;
    lock(true);
    showInfo(success);
    by("workspace").scrollTop=review.scrollTop=0;
    by("connection").textContent="正在读取";
    by("connection").title="";
    if(view==="event")by("eventVersion").textContent="读取活动中…";
    full("正在读取"+(view==="records"?"操作记录":"本机数据"),view==="records"?"":"首次打开会自动准备本机服务。");
    try{
      const result=await request({kind:"load",tab:view,characterId:view==="event"?0:selected,...(view==="quest"?questOptions:view==="control"?{panel}:{})});
      if(queued||tab!==view)return;
      if(view==="records"){
        by("connection").textContent="本次会话";
        if(!snapshot)by("person").replaceChildren(new Option("全部角色","0"));
        records(result.records);return;
      }
      snapshot=result;data=result.data;
      if(view==="event"){
        role=null;
        by("person").replaceChildren(new Option("全部角色","0"));
        by("who").textContent="";
        by("connection").textContent="本地单机 · 全服";
        by("connection").title="活动设置对本机全部角色生效";
        const revision=data.revisionText??String(data.revision);
        by("eventVersion").textContent="配置版本 "+revision;
        if(eventRevision!=null){
          if(revision===eventRevision)showInfo(success+" 已重新读取。");
          else showInfo(success+" 当前已变为版本 "+revision+"，请核对最新设置。",true);
        }
        by("workspace").classList.remove("gm-single");review.hidden=false;
        eventPanel=mountGmEvents({data,view:eventView,by,esc,btn,screen,preview,review,dialog,showInfo});
        return;
      }
      selected=result.selected;
      role=result.people.find(c=>c.characterId===selected);
      by("person").replaceChildren(...result.people.map(c=>new Option(c.name+" · Lv."+c.level,String(c.characterId))));
      if(!role)by("person").add(new Option("暂无角色","0"));
      by("person").value=String(selected);
      by("who").innerHTML=role?'<span>#'+role.characterId+'</span><span class="'+(role.online?"gm-online":"")+'">'+(role.online?"角色在线":"角色离线")+'</span>':"请先进入游戏创建角色";
      by("connection").textContent="本地单机 · "+result.people.length+" 个角色";
      by("connection").title="当前存储方式　"+result.backend;
      if(!role){full("还没有角色","从首页进入游戏，创建角色后再回到这里刷新。");return;}
      by("workspace").classList.remove("gm-single");review.hidden=false;
      if(tab==="control"){
        by("workspace").scrollTop=0;
        mountGmPanel({role,panel:data.panel,data:data.data,names:result.names||{},editor,review,by,esc,num,val,fmt,valid,
          field,choice,pair,btn,screen,dialog,table,showInfo,chooseItem,preview,offline,questName,gradeNames,setReview:fn=>{buildReview=fn;}});
      }else ({mail,money,grow,quest,counter,gear,undo,batch,debug})[tab]();
      buildReview?.();
    }catch(e){
      snapshot=null;
      if(view==="event"){clearEventPanel();by("eventVersion").textContent="等待读取";}
      by("connection").textContent="读取未完成";
      by("person").replaceChildren(new Option("等待读取","0"));
      by("who").textContent="";
      full("暂时无法读取本机数据",e.message);
      if(success)showInfo(success+"　最新数据尚未读取，请点刷新核对。",true);
    }finally{
      lock(false);
      if(queued){queued=false;void load();}
      else if(document.activeElement===by("toolQuery")&&!val("toolQuery")){
        editor.querySelector("input:not(:disabled):not([type=checkbox]),select:not(:disabled)")?.focus({preventScroll:true});
      }
    }
  }
  by("person").onchange=()=>{selected=Number(val("person"));mode=null;questOptions={awaken:false,faction:0};lastBatch=null;void load();};
  by("reloadGm").onclick=()=>{
    if(eventPanel?.dirty())eventPanel.discard("刷新",()=>void load());
    else void load();
  };
  editor.addEventListener("input",()=>{if(tab!=="event")buildReview?.();});

  function chooseItem(onPick,firstText){
    dialog("从当前 PVF 选择物品",'<div class="gm-finder">'+
      '<div class="gm-filter"><input class="control" id="itemQuery" type="search" autocomplete="off" aria-label="物品中文名或编号" maxlength="60" placeholder="中文名称或编号，例如 成长秘药" value="'+esc(firstText)+'">'+
      '<select class="control" id="itemType" aria-label="物品类别"><option value="">全部类别</option><option>装备</option><option>道具</option><option>宠物</option><option>皮肤</option></select>'+
      btn("itemSearch","搜索")+'</div><div class="gm-source" role="status" id="itemStatus">按回车搜索，点选结果后会自动填入编号。</div>'+
      '<div class="gm-items" id="items"></div><div class="gm-paging" hidden id="itemPages">'+btn("itemPrev","上一页")+
      '<span id="itemCount"></span>'+btn("itemNext","下一页")+'</div></div>');
    const popup=by("pop"),input=by("itemQuery"),kind=by("itemType"),find=by("itemSearch");
    const out=by("items"),status=by("itemStatus"),pager=by("itemPages"),ticket=snapshot.ticket;
    let page=null;
    const clear=()=>{page=null;out.replaceChildren();pager.hidden=true;status.textContent="按回车或点击搜索。";};
    async function search(offset=0){
      if(task)return;
      clear();
      const query=input.value.trim();
      if(!query){input.focus();status.textContent="请输入名称、关键词或编号。";return;}
      input.disabled=kind.disabled=find.disabled=true;
      lock(true);
      status.textContent="正在读取当前 PVF，首次建立索引需要一些时间…";
      status.setAttribute("aria-busy","true");
      try{
        const result=await request({kind:"search",ticket,query,category:kind.value,offset});
        if(!input.isConnected||!popup.open||snapshot?.ticket!==ticket||!canSearchItems())return;
        page=result;
        status.textContent=result.origin+" · 已收录 "+fmt(result.size)+" 项 · 匹配 "+fmt(result.total)+" 项";
        status.title="PVF SHA-256 "+result.hash;
        if(!result.items.length){
          out.innerHTML="<p>没有找到。试试更短的关键词，或确认对应 MOD 已在客户端启用。</p>";
          return;
        }
        out.innerHTML=result.items.map((x,i)=>'<button class="gm-item" type="button" data-index="'+i+'" title="'+esc(x.path)+'">'+
          (x.icon?'<img class="gm-icon" alt="'+esc(x.kind)+'" src="'+esc(x.icon)+'">':'<span class="gm-kind">'+esc(x.kind)+'</span>')+'<span class="gm-item-name">'+esc(x.name)+(x.mod?'<small>'+esc(x.mod)+'</small>':'')+
          '</span><span class="gm-number">#'+x.id+'</span><span class="gm-choose">选用</span></button>').join("");
        out.scrollTop=0;
        const end=offset+result.items.length;
        pager.hidden=result.total<=result.pageSize;
        by("itemPrev").disabled=!offset;
        by("itemNext").disabled=end>=result.total;
        by("itemCount").textContent=fmt(offset+1)+" – "+fmt(end)+" / "+fmt(result.total);
      }catch(e){status.textContent=e.message;}
      finally{
        status.removeAttribute("aria-busy");
        input.disabled=kind.disabled=find.disabled=false;
        lock(false);
        if(queued){queued=false;void load();}
        else if(input.isConnected&&popup.open)input.focus();
        else if(by("searchItem"))showInfo("");
      }
    }
    out.onclick=e=>{
      const b=e.target.closest("button[data-index]"),item=b&&page?.items[Number(b.dataset.index)];
      if(!item||!page||task||snapshot?.ticket!==ticket)return;
      popup.close();
      onPick(item,page.hash,input.value);
    };
    popup.addEventListener("close",()=>{if(task&&input.isConnected&&canSearchItems())showInfo("正在完成物品索引，完成后可以继续操作。");},{once:true});
    by("itemPrev").onclick=()=>page&&search(Math.max(0,page.offset-page.pageSize));
    by("itemNext").onclick=()=>page&&search(page.offset+page.pageSize);
    find.onclick=()=>search();
    input.oninput=clear;
    input.onkeydown=e=>{if(e.key==="Enter"&&!e.isComposing){e.preventDefault();void search();}};
    kind.onchange=()=>{if(input.value.trim())void search();};
    input.focus();
    if(firstText.trim())void search();
  }
  function mail(){
    let chosen=null;
    screen("物品邮件","按名称搜索并选取物品，也可以直接填写编号。",
      '<div class="gm-lookup"><input class="control" type="search" id="mailQuery" maxlength="60" autocomplete="off" aria-label="物品名称" placeholder="名称或编号，含已启用的 MOD 物品">'+btn("searchItem","查找物品")+'</div>'+
      '<div id="mailPicked" role="status" hidden></div>'+
      pair(field("itemId","物品编号"),field("count","数量",1))+
      pair(field("mailGold","随信金币",0,0),'<label>邮件标题<input type="text" id="subject" class="control" maxlength="40" placeholder="GM发放"></label>')+
      '<button class="textlink" id="inbox" type="button">'+glyph("mail")+'收件箱<span>共 '+data.total+' 封 · '+data.unread+' 封未读</span>'+glyph("next")+'</button>'+
      '<div class="gc-links"><a class="gc-link" href="#batch">批量邮件</a><a class="gc-link" href="#control/send">多件赠礼</a><a class="gc-link" href="#control/post">邮件管理</a></div>');
    by("searchItem").onclick=()=>chooseItem((item,hash,query)=>{
      chosen={hash,name:item.name,path:item.path};
      const picked=by("mailPicked");
      picked.hidden=false;
      picked.innerHTML=(item.icon?'<img class="gm-icon" alt="" src="'+esc(item.icon)+'">':glyph("box"))+
        '<b>'+esc(item.name)+'</b><span>'+esc(item.kind)+' · #'+esc(item.id)+'</span>';
      by("mailQuery").value=query;by("itemId").value=item.id;
      buildReview();by("count").focus();by("count").select();
    },val("mailQuery"));
    by("mailQuery").onkeydown=e=>{if(e.key==="Enter"&&!e.isComposing){e.preventDefault();by("searchItem").click();}};
    by("itemId").oninput=()=>{chosen=null;by("mailPicked").hidden=true;};
    by("inbox").onclick=()=>{
      const html=data.mails.map(m=>{
        const state=m.claimed?"已领取":m.expired?"已过期":m.read?"已读":"未读";
        const items=m.items.map(i=>"物品 #"+i.itemId+" × "+fmt(i.count)+(i.claimed?"（已领取）":""));
        if(m.gold)items.push("金币 "+fmt(m.gold));
        if(m.cera)items.push("点券 "+fmt(m.cera));
        return '<details><summary>'+esc(m.title||"无标题")+'　<small>'+state+'</small></summary>'+
          '<p>'+esc(m.sender)+' · '+esc(time(m.createdAt*1000))+'</p><p>'+esc(m.body)+'</p><b>'+esc(items.join("　"))+'</b></details>';
      }).join("");
      dialog("收件箱 · "+role.name,'<p>共 '+data.total+' 封，最多显示最近 200 封。</p><div class="gm-scroll">'+(html||"<p>还没有邮件。</p>")+"</div>");
    };
    buildReview=()=>{
      const itemId=num("itemId"),count=num("count"),gold=num("mailGold"),text=val("subject").trim();
      const warning=!valid(itemId)?"请查找物品或填写编号。":!valid(count)?"数量必须是正整数。":!valid(gold,0)?"请填写有效的随信金币。":"";
      preview({op:"mail",args:{itemId,count,gold,text,...(chosen?{selection:chosen}:{})},action:"发送邮件",warning,
        rows:[...(chosen?[["已选名称",chosen.name]]:[]),["物品",valid(itemId)?"#"+itemId+" × "+(valid(count)?fmt(count):"—"):"待填写"],["随信金币",valid(gold,0)?fmt(gold):"—"],["标题",text||"GM发放"]],
        info:"请核对当前版本的物品编号。只发普通物品，装备无强化和增幅。"});
    };
  }
  function money(){
    screen("金币与点券","修改前请退到选角界面，再点刷新。",
      '<div class="gm-balances"><span>金币<b>'+fmt(data.gold)+'</b></span><span>点券<b>'+fmt(data.cera)+'</b></span></div>'+
      pair(choice("currency","类型",[["gold","金币"],["cera","点券"]],mode),choice("method","调整方式",[["add","增加"],["set","设置余额"]]))+
      field("balance","数量","",0));
    buildReview=()=>{
      const op=val("currency"),set=val("method")==="set",amount=num("balance"),before=data[op],after=set?amount:before+amount;
      mode=op;
      const warning=role.online?"请退到选角界面并刷新。":!valid(amount,set?0:1)?(set?"请填写目标余额，可以为 0。":"请填写增加的正整数。"):!valid(after,0)?"余额不能超过 2,147,483,647。":before===after?"余额没有变化。":"";
      preview({op,args:{amount,set},action:set?"设置余额":"增加余额",warning,
        rows:[["类型",op==="gold"?"金币":"点券"],["当前余额",fmt(before)],["调整后",valid(after,0)?fmt(after):"—"]],
        info:set?"将覆盖该角色原有余额，重新进入角色后生效。":"重新进入角色后可查看新余额。"});
    };
  }
  function grow(){
    screen("疲劳与等级","城镇或离线时可恢复疲劳，修改等级需要退出角色。",
      '<div class="gm-balances"><span>剩余疲劳<b>'+data.remaining+' / '+data.maximum+'</b></span><span>当前等级<b>Lv.'+role.level+'</b></span></div>'+
      choice("growth","操作",[["full","补满疲劳"],["amount","恢复指定点数"],["level","设置等级"]],mode)+
      '<div id="points">'+field("amount","恢复点数",1)+'</div><div id="levels">'+field("level","目标等级",role.level,1,100)+'</div>');
    buildReview=()=>{
      mode=val("growth");
      const levelMode=mode==="level",full=mode==="full";
      by("levels").hidden=!levelMode;by("points").hidden=mode!=="amount";
      if(levelMode){
        const level=num("level");
        preview({op:"level",args:{level},action:"设置等级",rows:[["等级变化",role.level+" → "+(valid(level,1,100)?level:"—")]],
          warning:role.online?"请退到选角界面并刷新。":!valid(level,1,100)?"等级范围为 1 至 100。":level===role.level?"请选择不同的目标等级。":"",
          info:"本级经验会重置为目标等级起点，SP 随等级调整。"});
      }else{
        const amount=num("amount"),after=full?data.maximum:Math.min(data.maximum,data.remaining+amount);
        preview({op:"fatigue",args:full?{full}:{full,amount},action:"恢复疲劳",rows:[["剩余疲劳",data.remaining+" → "+(full||valid(amount)?after:"—")]],
          warning:data.remaining>=data.maximum?"疲劳已满。":!full&&!valid(amount)?"恢复点数必须是正整数。":"",
          info:"副本内无法恢复。城镇中可能需要重新进入角色才会更新显示。"});
      }
    };
  }
  // 与「按等级完成」分开，副本前置使用后台按当前职业生成的固定清单。
  function dungeonAccess(){
    const plan=data.dungeons,open=by("openDungeons"),summary=by("dungeonSummary");
    if(!plan||!Array.isArray(plan.ids)||!plan.token){
      open.disabled=true;
      summary.textContent="请同步更新本机服务后再使用。";
      return;
    }
    const count=plan.ids.length,shared=new Set(plan.sharedIds),active=new Set(plan.activeIds);
    summary.textContent=count?"待补 "+count+" 项，含 "+shared.size+" 项账号共用。确认前可查看清单。":
      "本角色适用的 "+plan.total+" 项前置均已完成。";
    open.disabled=!count;
    open.onclick=()=>{
      if(!count||task||writing||!snapshot?.ticket)return;
      const ticket=snapshot.ticket,characterId=selected,blocked=offline();
      const command={kind:"write",ticket,op:"quest-dungeons",characterId,args:{token:plan.token}};
      const labels={
        12121:"根特皇宫",12126:"德洛斯矿山",12143:"记忆之地、无底坑道、暗黑神殿、痛苦地下室",
        12185:"暗黑神殿、痛苦地下室",12167:"洞察之眼",6229:"洞察之眼深渊",12312:"希洛克",
        12353:"流放者山脉",12363:"流放者山脉",12361:"流放者山脉",12385:"黑鸦之境",12395:"黑鸦之境",
        12392:"黑鸦之境",12422:"奥兹玛",12483:"终末的引导",8751:"永恒大陆",8891:"魂·异界",
        8895:"成长支援司令部",17001:"圣域",17002:"圣域",17003:"圣域"
      };
      dialog("一键解锁全部副本前置",table([["角色",who()+" · Lv."+role.level],
        ["本次补齐",count+" 项，含 "+active.size+" 项已接任务"],["账号共用",shared.size+" 项"]])+
        '<p class="amber">只标记任务完成，不发任务奖励。共用进度会同步给同账号角色。等级、名望、门票、次数、疲劳和活动开关保持不变。</p>'+
        '<label>待补任务<input type="search" class="control" id="dungeonFilter" placeholder="查编号、任务名或副本名"></label>'+
        '<div id="dungeonList" class="gm-scroll" role="list" aria-label="待补的副本前置"></div>'+
        (blocked?'<p class="amber">'+esc(blocked)+'</p>':'')+
        '<div class="gm-actions">'+btn("cancelDungeons","取消")+
        '<button type="button" class="btn primary" id="confirmDungeons" '+(blocked?"disabled":"")+'>确认解锁全部 '+count+' 项</button></div>');
      const entries=plan.ids.map(id=>{
        const name=id===8891?"魂·异界":questName(id);
        const label=labels[id]&&!name.includes(labels[id])?labels[id]+" · "+name:name;
        return {id,label,tag:[shared.has(id)?"账号共用":"",active.has(id)?"已接取":""].filter(Boolean).join(" · ")};
      });
      const draw=()=>{
        const needle=val("dungeonFilter").trim().toLowerCase();
        const visible=entries.filter(x=>("#"+x.id+" "+x.label+" "+x.tag).toLowerCase().includes(needle));
        const list=by("dungeonList");
        list.innerHTML=visible.map(x=>'<div role="listitem"><code>#'+esc(x.id)+'</code><span>'+esc(x.label)+'</span><small>'+esc(x.tag)+'</small></div>').join("")||
          "<p>没有匹配项。搜索只筛选预览，确认时仍会补齐全部。</p>";
        list.scrollTop=0;
      };
      draw();
      by("dungeonFilter").oninput=draw;
      by("cancelDungeons").onclick=()=>by("pop").close();
      by("cancelDungeons").focus({preventScroll:true});
      by("confirmDungeons").onclick=()=>{
        if(blocked||writing||task||ticket!==snapshot?.ticket||tab!=="quest"||selected!==characterId)return;
        by("confirmDungeons").disabled=true;
        by("pop").close();
        void submit(command);
      };
    };
  }
  function quest(){
    const active=data.active.map(q=>q.questId),done=data.completed;
    screen("任务进度","退到选角界面后刷新。可用空格、换行或逗号分隔多个编号。",
      '<section class="gm-dungeon-access" aria-label="副本前置">'+btn("openDungeons","一键解锁全部副本前置")+
      '<span id="dungeonSummary"></span></section>'+
      '<div class="gm-summary" id="planSummary"></div>'+
      '<button type="button" class="btn" id="browsePlan">查看完整清单与例外</button>'+
      '<label class="gm-check"><input type="checkbox" id="awaken" '+(data.awaken?"checked":"")+'>允许沿当前转职推进觉醒并学习对应技能</label>'+
      choice("faction","阵营选择",[[0,"不代选，保留原路线"],...(role.job===11?[[3872,"冒险家联盟"],[3874,"暴戾搜捕团"]]:[[3870,"联合调查团"],[3871,"冒险家联盟"],[3873,"暴戾搜捕团"]])],data.faction)+
      pair(btn("activeList","已接取 · "+active.length),btn("doneList","已完成 · "+data.completedCount))+
      choice("questType","调整方式",[["level","一键完成当前等级适用任务"],["finish","手动标记完成"],["undo","取消完成"]],mode||"level")+
      '<label>任务编号<textarea class="control" id="questIds" rows="3" maxlength="900" placeholder="填写编号，或从上方任务列表选择"></textarea></label>');
    dungeonAccess();
    const plan=data.plan;
    by("planSummary").textContent="Lv."+role.level+" · 本次可完成 "+plan.ids.length+" 项，目录共 "+plan.rows.length+" 项";
    by("browsePlan").onclick=()=>browsePlan(plan);
    by("awaken").onchange=by("faction").onchange=()=>{
      questOptions={awaken:by("awaken").checked,faction:Number(val("faction"))};
      mode="level";void load();
    };
    function choose(ids,undo){
      dialog(undo?"已完成任务":"已接取任务",'<label>筛选编号<input type="search" class="control" id="findQuest" inputmode="numeric" autocomplete="off"></label><div class="gm-scroll gm-ids" id="idList"></div>');
      const draw=()=>{
        const matches=ids.filter(id=>String(id).includes(val("findQuest").trim()));
        const list=by("idList");
        list.replaceChildren();
        for(const id of matches.slice(0,200)){
          const b=document.createElement("button");
          b.type="button";b.className="btn";b.textContent="#"+id;
          b.onclick=()=>{
            const extra=!undo&&val("questType")==="finish"&&val("questIds").trim();
            by("questIds").value=extra?extra+" "+id:String(id);
            by("questType").value=undo?"undo":"finish";
            by("pop").close();buildReview();
          };
          list.append(b);
        }
        if(!matches.length)list.textContent="没有对应的任务记录。";
        if(matches.length>200)list.append("仅显示前 200 条，请输入编号缩小范围。");
      };
      by("findQuest").oninput=draw;draw();by("findQuest").focus();
    }
    by("activeList").onclick=()=>choose(active,false);
    by("doneList").onclick=()=>choose(done,true);
    buildReview=()=>{
      mode=val("questType");
      by("questIds").parentElement.hidden=mode==="level";
      if(mode==="level"){
        const daily=plan.rows.filter(q=>q.daily&&q.reason==="本次完成").length;
        const faction=by("faction").selectedOptions[0].text;
        return preview({op:"quest-level",args:{token:plan.token},action:"完成当前等级任务",
          rows:[["角色等级",role.level],["可完成",plan.ids.length+" 项，含日常 "+daily+" 项"],["跳过",plan.rows.length-plan.ids.length+" 项"],
            ["现职业觉醒",data.awaken?"按前置条件推进":"保留"],["阵营",faction]],
          warning:offline()||(!plan.ids.length?"没有可完成的项目。":""),
          info:"只标进度并占用对应日常次数。不会发物品、金币或经验，未领任务奖励可能失去。不会转职或更改其他角色。"+(data.awaken?"已允许推进当前职业觉醒。":"")});
      }
      const undo=mode==="undo";
      const tokens=val("questIds").trim().split(/[\s,，、;；]+/).filter(Boolean);
      const ids=[...new Set(tokens.map(Number))];
      const warning=role.online?"请退到选角界面并刷新。":
        !ids.length?"请选择任务或填写编号。":
        tokens.some(t=>!/^\d+$/.test(t))||ids.some(id=>!valid(id,1,65535))?"任务编号须在 1 至 65535 之间。":
        ids.length>(undo?1:100)?(undo?"一次只可取消一项。":"一次最多标记 100 项任务。"):
        undo&&!done.includes(ids[0])?"该任务还没有完成标记。":
        !undo&&ids.every(id=>done.includes(id))?"所选任务均已完成。":"";
      preview({op:undo?"quest-uncomplete":"quest-complete",args:undo?{questId:ids[0]}:{questIds:ids},
        action:undo?"取消完成":"标记完成",warning,
        rows:[["任务数量",ids.length],["任务编号",ids.join("、")||"待填写"]],
        info:undo?"只移除完成标记，不会自动重新接取任务。":"只更新完成标记，不发放奖励，也不执行转职或觉醒。"});
    };
  }
  function browsePlan(plan){
    const grade=q=>gradeNames[q.grade]||q.grade||"其他", reasons=[...new Set(plan.rows.map(q=>q.reason))];
    dialog("全部任务 · "+who(),'<div class="gm-plan-filter"><label>任务名或编号<input id="findPlan" class="control" type="search" autocomplete="off"></label>'+
      choice("planGrade","分类",[["","所有分类"],...Array.from(new Set(plan.rows.map(grade)),g=>[g,g])])+
      choice("planReason","适用情况",[["","全部情况"],...reasons.map(r=>[r,r])])+'</div>'+
      '<div id="planList" class="gm-scroll"></div><div class="gm-paging">'+btn("planPrev","上一页")+
      '<span id="planCount"></span>'+btn("planNext","下一页")+'</div>');
    let page=0;
    const draw=()=>{
      const needle=val("findPlan").toLowerCase().trim(),kind=val("planGrade"),reason=val("planReason");
      const matches=plan.rows.filter(q=>(!kind||grade(q)===kind)&&(!reason||reason===q.reason)&&
        (q.id+" "+questName(q.id)+" "+grade(q)+" "+q.reason).toLowerCase().includes(needle));
      const start=page*50,end=Math.min(matches.length,start+50);
      by("planCount").textContent=matches.length?(start+1)+" – "+end+" / "+matches.length:"0 项";
      by("planPrev").disabled=!start;by("planNext").disabled=end===matches.length;
      by("planList").innerHTML=matches.slice(start,end).map(q=>'<button class="gm-taskline" type="button" data-quest="'+q.id+'" title="填入手动操作区">'+
        '<span>#'+q.id+'　'+esc(questName(q.id))+'</span><small>'+esc(grade(q))+' · Lv.'+q.min+(q.max>0&&q.max<100?"–"+q.max:"")+
        (q.event?' · 活动 #'+q.event:'')+'</small><span class="'+(q.reason==="本次完成"?"gm-ok":"")+'">'+esc(q.reason)+'</span></button>').join("")||"<p>没有匹配的任务。</p>";
      by("planList").scrollTop=0;
    };
    by("planList").onclick=e=>{
      const id=Number(e.target.closest("[data-quest]")?.dataset.quest);
      if(!id)return;
      by("questIds").value=String(id);
      by("questType").value=data.completed.includes(id)?"undo":"finish";
      by("pop").close();buildReview();by("questIds").focus();
    };
    for(const el of ["findPlan","planGrade","planReason"])by(el).oninput=()=>{page=0;draw();};
    by("planPrev").onclick=()=>{page--;draw();};
    by("planNext").onclick=()=>{page++;draw();};
    draw();by("findPlan").focus();
  }
  function counter(){
    const entries=data.counts;
    if(!entries.length){full("副本次数","当前版本尚未提供可用计数。");return;}
    screen("副本次数","只改所选角色这一项已用次数。设为 0 可恢复该项次数，每日和每周限制分别计算。",
      choice("counterId","副本与限制",entries.map(x=>[x.key,x.label+"　"+x.value+" / "+x.limit]))+
      field("counterUsed","调整后已用次数",0,0,entries[0].limit)+
      '<p id="counterHint" class="gm-summary"></p>');
    const current=()=>entries.find(c=>c.key===val("counterId"));
    by("counterId").oninput=()=>{by("counterUsed").value=0;};
    buildReview=()=>{
      const c=current(),value=num("counterUsed"),ok=valid(value,0,c.limit);
      by("counterUsed").max=c.limit;
      by("counterHint").textContent="当前已用 "+c.value+" 次，可用 "+Math.max(0,c.limit-c.value)+" 次，上限 "+c.limit+" 次。";
      preview({op:"gm-count-set",args:{key:c.key,value},action:"调整次数",
        rows:[["限制",c.label],["已用",c.value+" → "+(ok?value:"—")],["调整后可用",ok?c.limit-value:"—"]],
        warning:offline()||(!ok?"请填 0 到 "+c.limit+" 的整数。":value===c.value?"次数没有变化。":""),
        info:"不会补发奖励，不影响其他入场条件。"});
    };
  }
  const gearSlot=slot=>slot>=65536?"穿戴位 "+(slot-65536):"背包格 "+slot;
  const enhancement=(level,attr)=>attrs[attr]+" +"+level;
  function gear(){
    const entries=data.items;
    if(!entries.length){full("装备属性","没有可编辑的装备。请检查背包、装备栏和锁定状态。");return;}
    screen("单件装备属性","按位置区分同名装备。仅显示允许打造且未锁定的装备。",
      choice("gearSlot","选择一件装备",entries.map(x=>[x.slot,gearSlot(x.slot)+" · #"+x.item+" · "+enhancement(x.level,x.attribute)]))+
      pair(choice("gearAttr","强化或增幅",attrChoices),field("gearLevel","等级",0,0,31))+
      '<p class="gm-summary">保留锻造和其他打造信息。切换增幅属性会重置原属性的附加值。</p>');
    const current=()=>entries.find(c=>c.slot===Number(val("gearSlot")));
    by("gearSlot").oninput=()=>{
      const c=current();by("gearLevel").value=c.level;by("gearAttr").value=c.attribute;
    };
    by("gearSlot").oninput();
    buildReview=()=>{
      const c=current(),level=num("gearLevel"),attribute=Number(val("gearAttr")),ok=valid(level,0,31);
      preview({op:"gm-gear-set",args:{slot:c.slot,level,attribute},action:"修改这件装备",
        rows:[["装备",gearSlot(c.slot)+" · #"+c.item],["当前",enhancement(c.level,c.attribute)],["修改后",ok?enhancement(level,attribute):"—"],["锻造","+"+c.forge+" 不变"]],
        warning:offline()||(!ok?"请输入 0 到 31 的整数。":c.level===level&&c.attribute===attribute?"请选择要调整的属性或等级。":""),
        info:"修改后重新进入角色即可查看。请核对装备编号和位置。"});
    };
  }
  function undo(){
    const names={gold:"金币",cera:"点券",equipment_craft:"装备打造",level:"等级",exp:"经验",fatigue:"疲劳",
      completed_quests:"已完成任务",accepted_quests:"接取任务",faction_choice:"阵营",grow_type:"职业阶段",skills:"技能"};
    if(!data.items.length){full("快照撤销","此角色还没有可撤销的记录。邮件、全服活动和调试操作不支持撤销。");return;}
    screen("快照撤销","只还原该次改动的内容。最多保留 30 条，后续已变化的项目不能覆盖。",
      choice("undoId","操作记录",data.items.map(x=>[x.id,x.time+" · "+x.label+(x.conflict?"（有冲突）":"")]))+
      '<div id="undoChanges" class="gm-change-list"></div>');
    buildReview=()=>{
      const c=data.items.find(x=>x.id===val("undoId"));
      by("undoChanges").innerHTML=c.changes.map(k=>'<p>'+esc(names[k.key]||k.key)+'<b>'+esc(k.after)+' → '+esc(k.before)+'</b></p>').join("");
      preview({op:"gm-undo",args:{snapshot:c.id},action:"撤销这次操作",
        rows:[["操作",c.label],["时间",c.time],["还原字段",c.changes.length+" 项"],...(c.slot!=null?[["位置",gearSlot(c.slot)]]:[])],
        warning:offline()||c.conflict,info:"确认后按左侧所列值还原这次修改，记录随即移除。不会恢复整份存档。"});
    };
  }
  function debug(){
    screen("开发调试","请仅用于测试角色。每次确认仅在当前副本房间生效一次。",
      '<label class="gm-check"><input type="checkbox" id="developer">我确认对当前测试角色执行一次清房</label>');
    buildReview=()=>{
      const developer=by("developer").checked;
      preview({op:"test-clear-room-now",args:{developer},action:"执行一次清房",
        rows:[["范围","角色当前所在房间"],["状态",role.online?"角色在线":"角色离线"]],
        warning:!role.online?"请用测试角色进入副本并刷新。":!developer?"请先确认开发调试用途。":"",
        info:"清理当前房间的怪物。会影响击杀记录、掉落和任务进度，无法撤销。"});
    };
  }
  async function inspect(op,args,receive){
    if(task||!snapshot?.ticket)return;
    const ticket=snapshot.ticket;
    lock(true);showInfo("");
    try{
      const result=await request({kind:"inspect",op,...args,ticket});
      if(!queued&&ticket===snapshot?.ticket&&tab==="batch")receive(result);
    }catch(e){showInfo(e.message,true);}
    finally{lock(false);if(queued){queued=false;void load();}}
  }
  function batch(){
    const batches=data.batches;
    const selectedBatch=batches.find(x=>x.batch===lastBatch);
    const options=[["","新建清单"],...batches.map(x=>[x.batch,time(x.at*1000)+" · #"+x.itemId+" · "+x.delivered+"/"+x.total+" 人 · "+x.batch.slice(-6)])];
    screen("批量邮件","先保存收件清单，确认后再发送。补发时选择原批次，每人每批只发一次。",
      choice("batchId","发放批次",options,selectedBatch?.batch||"")+'<div class="gm-batch" id="batchFields"></div>');
    const refresh=()=>{
      const plan=batches.find(x=>x.batch===val("batchId"));
      lastBatch=plan?.batch;
      if(plan)batchReceipts(plan);else batchPrepare();
      buildReview();
    };
    by("batchId").oninput=refresh;
    refresh();
  }
  function batchPrepare(){
    let selection=null,options=null;
    by("batchFields").innerHTML=
      '<div class="gm-lookup"><input class="control" type="search" id="batchQuery" maxlength="60" autocomplete="off" aria-label="物品名称" placeholder="按名称或编号搜索">'+btn("searchItem","查找物品")+'</div>'+
      pair(field("itemId","物品编号"),pair(field("count","每人数量",1),field("mailGold","随信金币",0,0)))+
      '<div class="gm-lookup"><input class="control" type="text" id="subject" maxlength="40" aria-label="邮件标题" placeholder="邮件标题 · GM发放">'+btn("getOptions","查询装备选项")+'</div>'+
      '<div id="gearOptions" hidden></div><div class="gm-targets"><b>同账号收件人</b>'+snapshot.people.filter(c=>c.accountId===role.accountId).map(c=>
        '<label class="gm-check"><input type="checkbox" name="target" value="'+c.characterId+'" '+(c.characterId===selected?"checked":"")+'>'+esc(c.name)+' · #'+c.characterId+'</label>').join("")+'</div>';
    const reset=()=>{options=null;selection=null;by("gearOptions").hidden=true;by("gearOptions").replaceChildren();};
    by("itemId").oninput=reset;
    by("getOptions").onclick=()=>{
      const itemId=num("itemId");
      if(!valid(itemId)){by("itemId").focus();return;}
      void inspect("item-options",{itemId},x=>{
        if(itemId!==num("itemId")||x.itemId!==itemId)return;
        options=x;
        by("gearOptions").hidden=false;
        by("gearOptions").innerHTML=x.canEdit?
          pair(choice("batchAttr","打造属性",x.attributes.map((name,n)=>[n,n?"增幅 · "+name:name])),field("batchLevel","等级",0,0,x.maxLevel)):
          '<p class="gm-summary">普通物品，无强化或增幅选项。</p>';
        buildReview();
      });
    };
    by("searchItem").onclick=()=>chooseItem((item,hash,query)=>{
      reset();selection={hash,name:item.name,path:item.path};
      by("batchQuery").value=query;by("itemId").value=item.id;buildReview();by("getOptions").click();
    },val("batchQuery"));
    by("batchQuery").onkeydown=e=>{if(e.key==="Enter"&&!e.isComposing){e.preventDefault();by("searchItem").click();}};
    buildReview=()=>{
      const itemId=num("itemId"),count=num("count"),gold=num("mailGold"),text=val("subject").trim();
      const level=options?.canEdit?num("batchLevel"):0,attribute=options?.canEdit?Number(val("batchAttr")):0;
      const targets=Array.from(editor.querySelectorAll('input[name="target"]:checked'),el=>Number(el.value));
      const whoNames=snapshot.people.filter(c=>targets.includes(c.characterId)).map(c=>c.name).join("、");
      const warning=!valid(itemId)?"请先指定物品。":!valid(count)||options?.canEdit&&count!==1?"数量须为正整数，装备每人限一件。":
        !valid(gold,0)?"请核对金币。":!valid(level,0,options?.maxLevel||31)?"请核对打造等级。":!valid(targets.length,1,128)?"请勾选 1 至 128 名收件人。":"";
      preview({op:"full-prepare",args:{itemId,count,gold,text,level,attribute,targets,...(selection?{selection}:{})},action:"保存收件清单",warning,
        rows:[["收件人",targets.length+" 人 · "+whoNames],["每人",valid(itemId)?(selection?.name||"")+" #"+itemId+" × "+count:"待选择"],
          ["随信金币",valid(gold,0)?fmt(gold):"—"],["标题",text||"GM发放"],...(options?.canEdit?[["属性",enhancement(level,attribute)]]:[])],
        info:"这一步只保存清单。已有清单可从上方选择并继续发送。"});
    };
  }
  function batchReceipts(plan){
    const pending=plan.targets.filter(x=>x.mailId==="0");
    const status=x=>x.mailId==="0"?"待发送":"已送达 · 邮件 #"+x.mailId;
    by("batchFields").innerHTML='<p class="gm-summary">每人 #'+plan.itemId+' × '+plan.count+' · 金币 '+fmt(plan.gold)+
      ' · 标题 '+esc(plan.text)+'</p><div class="gm-change-list" id="receipts">'+plan.targets.map(x=>
      '<button class="gm-receipt" type="button" data-target="'+x.characterId+'" title="查看个人回执">'+esc(x.name)+' · #'+x.characterId+'<b>'+status(x)+'</b></button>').join("")+'</div>';
    by("receipts").onclick=e=>{
      const target=Number(e.target.closest("[data-target]")?.dataset.target);
      if(!target)return;
      void inspect("receipt",{batch:plan.batch,target},x=>{
        const r=x.targets[0];
        dialog("个人回执",table([["批次",x.batch],["收件人",r.name+" · #"+r.characterId],["状态",status(r)],["附件","#"+x.itemId+" × "+x.count],["金币",fmt(x.gold)]]));
      });
    };
    buildReview=()=>preview({op:"full-mail",args:{batch:plan.batch},action:plan.delivered?"补发未送达项":"发送本批邮件",
      rows:[["本批送达",plan.delivered+" / "+plan.total],["本次发送",pending.map(x=>x.name).join("、")||"无人待发"],
        ["每人","#"+plan.itemId+" × "+plan.count],["金币",fmt(plan.gold)],...(plan.level||plan.attribute?[["属性",enhancement(plan.level,plan.attribute)]]:[])],
      warning:pending.length?"":"已全部送达。点收件人可查个人回执。",info:"送达后不能撤销。回执记录投递结果，取件请到游戏内邮箱。"});
  }
  function clearEventPanel(){
    eventPanel?.dispose();eventPanel=null;by("eventEdit")?.remove();
  }
  // 离开整个 GM 页面时也保留一次放弃确认。分区内的返回键由 route 处理。
  document.addEventListener("click",e=>{
    const link=e.target.closest("a[href]");
    if(!link||tab!=="event"||!eventPanel?.dirty()||link.pathname===location.pathname&&link.search===location.search)return;
    e.preventDefault();
    if(!writing)eventPanel.discard("离开",()=>{location.href=link.href;});
  });
  function records(list){
    full("操作记录","保留本次打开启动器以来最近 100 条 GM 操作。关闭启动器后可在启动日志中查看记录。");
    const out=editor.querySelector(".fields");
    out.classList.add("gm-history");
    out.innerHTML=list.length?list.map(r=>'<article><div><b>'+esc(r.who)+'</b><time>'+esc(r.time)+'</time></div><p>'+esc(r.description)+'</p><p>'+esc(r.result)+'</p></article>').join(""):"暂无操作记录。";
  }
  function route(){
    if(by("pop").open)by("pop").close();
    const hash=location.hash.slice(1)||"mail";
    const [routeName,option]=hash.split("/");
    if(tab==="event"&&routeName!=="event"&&(writing||eventPanel?.dirty())){
      history.replaceState(null,"","#event");
      if(!writing)eventPanel.discard("离开",()=>{clearEventPanel();location.hash=hash;});
      return;
    }
    clearEventPanel();
    if(routeName==="control")panel=panelNames.has(option)?option:"role";
    const desk=tabs.has(routeName);
    tab=desk||routeName==="ideas"?routeName:"index";
    by("index").hidden=tab!=="index";by("desk").hidden=!desk;by("ideas").hidden=tab!=="ideas";
    by("gmContext").hidden=!desk;
    for(const a of document.querySelectorAll(".gm-chapter .tabs a")){
      const active=a.id==="toolsLink"?desk&&tab!=="control":a.id==="consoleLink"?tab==="control":a.hash==="#"+tab;
      a.setAttribute("aria-current",active?"page":"false");
    }
    const chapter=document.querySelector(".gm-chapter");
    chapter.dataset.area=tab;
    chapter.classList.toggle("gm-global",tab==="control"&&panel==="rates");
    if(desk)gmNavigation.select(tab,panel);
    if(tab==="ideas")presentIdea();
    if(tab!=="quest")questOptions={awaken:false,faction:0};
    const directMode=(tab==="money"&&["cera","gold"].includes(option))||(tab==="grow"&&["level","full"].includes(option));
    mode=directMode?option:null;
    by("reloadGm").title=tab==="records"?"刷新记录":tab==="event"?"刷新活动":"刷新角色与数据";
    by("reloadGm").setAttribute("aria-label",by("reloadGm").title);
    if(desk)void load();
    else if(tab==="index")by("query").focus();
    window.scrollTo(0,0);
  }
  window.addEventListener("hashchange",route);
  window.addEventListener("pageshow",e=>{if(e.persisted)route();});
  renderCatalog();route();
})();
