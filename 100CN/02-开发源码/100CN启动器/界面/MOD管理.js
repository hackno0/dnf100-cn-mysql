"use strict";

// 开关反映下次启动的选择，applied 反映当前游戏资源。两者都由宿主返回。
function mountModPanel(confirmDialog) {
  const get = id => document.getElementById(id);
  const list = get("modList"), details = get("modInspector"), search = get("modFind");
  const tabs = [...get("modTabs").children], rowSwitches = new Map();
  const send = action => window.launchAction("mods:" + action);
  let entries = [], selectedId = null, filter = "all", loaded = false, pending = false;
  let host = null, unavailable = false, revision = "";
  const apply=get("applyMods");
  const changes=()=>entries.filter(item=>item.changed);
  const canApply=()=>Boolean(canEdit() && revision && host.canApply && changes().length);
  const make = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text != null) node.textContent = text;
    return node;
  };
  const icon = key => {
    const node = make("i");
    node.innerHTML = glyph(key);
    return node.firstElementChild;
  };
  function button(text, className, onClick) {
    const node = make("button", className, text);
    node.type = "button";
    node.onclick = onClick;
    return node;
  }
  const selection = () => entries.find(item => item.id === selectedId);
  const priority = item => Number.isInteger(item.priority) ? item.priority : 100;
  const media = item => [[item.npkCount,"NPK"],[item.spriteCount,"散图"],
    [item.audioCount,"音效登记"],[item.videoCount,"视频"]].filter(([n]) => n > 0);
  const kind = item => [...media(item).map(([,name])=>name), ...(item.hasPvf ? ["PVF"] : [])].join(" + ") || "作品";
  const statusText = item => item.removeOnPlay ? "待移除" : item.changed ?
    (item.enabled ? "待启用" : "待停用") : item.applied ? "已启用" : "已停用";
  const canEdit = () => loaded && host && !host.busy && !pending;
  const canSelect = item => Boolean(canEdit() && host.canNpk && (!item.hasPvf || host.canPvf));
  const canChange = item => canSelect(item) && !item.removeOnPlay &&
    (!item.issue || item.enabled || item.applied);
  const canRemove = item => item.applied ? canSelect(item) : Boolean(canEdit());
  const canRecover = () => pending && !host?.busy && host?.canPvf;
  const limit = item => {
    if (!host || !loaded) return "正在读取作品";
    if (host.busy) return host.label || "正在处理，请稍候。";
    if (pending) return "上次操作未完成，请先恢复。";
    if (item.removeOnPlay) return "请先点「取消移除」。";
    if (item.issue && !item.enabled && !item.applied) return item.issue;
    if (!host.canNpk) return "请先退出游戏，等待客户端关闭后再操作。";
    if (item.hasPvf && !host.canPvf) return "请等待存档写入完成后再切换 PVF。";
    return "";
  };

  function toggle(item) {
    if (!canChange(item)) return;
    send((item.enabled ? "disable:" : "enable:") + item.id);
  }
  function confirmRemoval(item) {
    if (!canRemove(item)) return;
    if (item.removeOnPlay) {send("undoRemove:" + item.id);return;}
    const when = item.applied ? "应用改动时才会撤下，之前可以取消移除。\n" : "尚未生效的副本会立即移除。\n";
    confirmDialog("移除作品", "确定移除「" + item.name + "」吗？\n" + when +
      "移除只会清理已导入的副本，保留你添加时选择的源文件。", "移除作品", () => {
        const current = entries.find(x => x.id === item.id);
        if (current && canRemove(current) && !current.removeOnPlay && current.applied === item.applied)
          send("remove:" + current.id);
      });
  }

  function updateControls() {
    const active = entries.filter(item => item.enabled);
    const chosen = selection();
    const blocked = active.find(item => !canChange(item));
    const count=changes().length;
    apply.hidden=!count || pending || !loaded;
    get("mods").classList.toggle("can-commit",!apply.hidden);
    apply.disabled=!canApply();
    apply.querySelector("span").textContent="立即应用（"+count+"）";
    apply.title=apply.disabled?"请等游戏和本机服务退出后操作":"只应用改动，不启动游戏";
    get("import").className=apply.hidden?"gold":"btn";
    get("import").disabled = !canEdit();
    get("openMods").disabled = get("refreshMods").disabled = Boolean(host?.busy);
    get("disableAll").disabled = !active.length || Boolean(blocked);
    get("disableAll").title = blocked ? limit(blocked) : "";
    get("modRecovery").hidden = !pending;
    get("recoverMods").disabled = !canRecover();
    get("recoveryNote").textContent = pending
      ? "上次切换未完成。" + (canRecover() ? "请先恢复，再管理作品。" : "请退出游戏并等待存档写入完成。") : "";
    for (const [item, sw] of rowSwitches) {
      sw.disabled = !canChange(item);
      sw.title = sw.disabled ? limit(item) : sw.getAttribute("aria-label");
    }
    if (chosen && get("toggleMod")) {
      get("toggleMod").disabled = !canChange(chosen);
      for(const cb of details.querySelectorAll("[data-option]"))cb.disabled=!canChange(chosen)||!chosen.enabled;
      get("toggleMod").title = limit(chosen);
      get("removeMod").disabled = !canRemove(chosen);
      get("removeMod").title = get("removeMod").disabled ? limit(chosen) : "";
    }
    const status = get("modStatus");
    let message = "";
    if (host?.busy) message = host.tip || host.label || "正在处理，请稍候。";
    else if (pending) message = "恢复前暂停更改作品。";
    else if (unavailable) message = "无法读取作品清单，已暂停更改。请核对提示后刷新。";
    else if (!loaded || !host) message = "正在读取作品清单…";
    else if (!host.canNpk) message = "请先退出游戏，再切换作品。";
    else if (!host.canPvf) message = "本机服务正在忙，请稍后再切换 PVF。";
    else if (chosen?.issue) message = "请查看右侧的作品说明。";
    else message = entries.some(x=>x.changed) ?
      (host.canApply?"可立即应用，也可等下次开始游戏时统一应用。":"本机服务仍在使用资源。下次开始游戏时统一应用。") :
      "这里只管理拓展。原版修复自动应用，活动请在「GM 管理 → 全服活动」中设置。";
    status.textContent = message;
    status.classList.toggle("warning",Boolean(pending || chosen?.issue));
    get("mods").setAttribute("aria-busy",String(Boolean(host?.busy)));
  }

  function clearFilter() {
    filter = "all";
    search.value = "";
    list.scrollTop = 0;
  }
  function showEmpty() {
    const empty = make("div","vacant");
    if (unavailable) empty.append(icon("box"),make("h2","","作品清单暂不可用"));
    else if (!loaded) empty.append(icon("clock"),make("h2","","正在读取作品"));
    else if (!entries.length) empty.append(icon("box"),make("h2","","还没有添加作品"),
      make("p","","直接添加 NPK 或 ZIP，也可以选择作者提供的作品目录。"));
    else empty.append(icon("search"),make("h2","","没有匹配的作品"),
      button("清除筛选","simple",()=>{clearFilter();render();}));
    list.append(empty);
  }

  function guide() {
    const heading = make("div","work-print");
    const copy = make("div","print-copy");
    copy.append(make("h2","","如何添加作品"));
    heading.append(make("div","print-bg mod-scenery"),copy);
    const content = make("div","work-info mod-guide");
    content.append(make("h3","","NPK 或作品包"),
      make("p","","可直接添加 NPK。散图、音效登记、视频、PVF 脚本和合并表可用作品目录或 ZIP 一起添加。"),
      make("h3","","选择生效的作品"),
      make("p","","拓展默认停用，勾选后可立即应用或等下次开始游戏。停用全部拓展也会保留原版修复。"),
      make("p","","优先级默认是 100。两件作品修改同一处且无法合并时，采用数字较大的作品。"));
    details.append(heading,content);
  }

  function fileList(files) {
    const wrap = make("div","mod-files");
    const paths = make("ul");
    paths.tabIndex = 0;
    paths.setAttribute("aria-label","作品文件");
    let start = 0;
    const more = button("显示更多","simple",appendPaths);
    function appendPaths() {
      const end = Math.min(files.length,start+80);
      for (;start<end;start++) paths.append(make("li","",files[start]));
      more.hidden = start===files.length;
    }
    appendPaths();
    wrap.append(make("h3","","作品文件"),paths,more);
    return wrap;
  }

  function inspect(item) {
    details.replaceChildren();
    if (!item) {
      if (!entries.length) guide();
      else {
        const blank=make("div","vacant");
        blank.append(icon("layers"),make("h2","","作品详情"),make("p","","在作品列表中选择一项。"));
        details.append(blank);
      }
      return;
    }
    const heading = make("div","work-print");
    const copy = make("div","print-copy");
    const title = make("h2","",item.name);
    title.title = item.name;
    copy.append(title,make("p","",[item.author,item.version].filter(Boolean).join("　/　")||kind(item)));
    heading.append(make("div","print-bg mod-scenery"),copy);
    const info = make("div","work-info");
    if (item.issue) info.append(make("p","mod-issue warning",item.issue));
    if (item.description) info.append(make("p","mod-description",item.description));
    const facts = make("dl");
    const sums = [...media(item),[item.pvfCount,"脚本"],[item.mergeCount,"合并表"]]
      .filter(([n])=>n>0).map(([n,t])=>t+" × "+n).join("　");
    const state = statusText(item) + (item.changed ? (item.applied ? "（当前启用）" : "（当前停用）") : "");
    for (const [k,v] of [["内容",sums||kind(item)],["优先级",priority(item)+"（冲突时数字大的优先）"],["大小",item.size],["状态",state]]) {
      const row=make("div");
      row.append(make("dt","",k),make("dd",k==="状态"&&item.enabled?"enabled":"",v));
      facts.append(row);
    }
    info.append(facts);
    if (item.features) {
      const box=make("div","mod-description");
      box.style.cssText="max-height:none;flex-shrink:0;font-size:14px;line-height:1.6";
      const options=[["Gallery","选角背景全开"],["Storm","风暴航路周挑战"]];
      for (const [key,title] of options) {
        const label=make("label","");
        label.style.cssText="display:inline-flex;gap:6px;align-items:center;margin:3px 15px 5px 0";
        const check=make("input","");
        check.type="checkbox";check.checked=Boolean(item.features[key]);check.dataset.option=key;
        check.style.cssText="accent-color:#b58643;width:16px;height:16px";
        check.onchange=()=>{
          const enabled=check.checked;
          check.checked=!enabled;
          if(canChange(item)&&item.enabled)send(key.toLowerCase()+(enabled?"On:":"Off:")+item.id);
        };
        label.append(check,document.createTextNode(title));box.append(label);
      }
      box.append(make("div","","更改会自动保存，下次启动单机时生效。"));
      info.append(box);
    }
    if (item.files?.length) info.append(fileList(item.files));
    const tools=make("div","work-actions");
    const remove=button(item.removeOnPlay?"取消移除":"移除作品","simple",()=>confirmRemoval(item));
    const change=button(item.removeOnPlay?"待移除":item.changed?"撤销切换":item.enabled?"停用作品":"启用作品","gold",()=>toggle(item));
    remove.id="removeMod";change.id="toggleMod";
    tools.append(remove,change);
    info.append(tools);
    details.append(heading,info);
  }

  function render() {
    const query=search.value.toLowerCase().trim();
    const shown=entries.filter(item=>
      (filter==="all" || (filter==="npk" ? item.npkCount > 0 : item.hasPvf)) &&
      [item.name,item.author].some(v=>(v||"").toLowerCase().includes(query)));
    const current=shown.find(item=>item.id===selectedId)||shown[0];
    selectedId=current?.id;
    const count=entries.filter(x=>x.changed).length;
    get("count").textContent=unavailable?"请刷新清单":loaded?"已选 "+entries.filter(x=>x.enabled).length+" / "+entries.length+
      (count?"　·　待应用 "+count+" 件":""):"正在读取作品";
    for(const b of tabs)b.setAttribute("aria-pressed",String(filter===b.dataset.kind));
    const oldScroll=list.scrollTop;
    list.replaceChildren();rowSwitches.clear();
    if (!shown.length)showEmpty();
    for(const item of shown) {
      const row=make("div","work-line");
      const select=button("","work-link",()=>{
        selectedId=item.id;
        for (const other of list.querySelectorAll(".work-link"))
          other.setAttribute("aria-pressed",String(other===select));
        inspect(item);updateControls();
      });
      select.setAttribute("aria-pressed",String(item===current));
      const badge=make("span","mini-art mod-type");
      badge.append(icon(item.hasPvf?media(item).length?"layers":"book":"box"));
      const identity=make("span","work-ident");
      const meta = ["优先级 "+priority(item),kind(item),item.author,item.version].filter(Boolean).join("　·　");
      identity.append(make("b","",item.name),make("small","",meta));
      select.append(badge,identity);
      select.title=item.name+"　"+meta;
      const status=make("span",item.issue?"bad-state":item.enabled?"on-state":"off-state",
        item.issue&&!item.changed?"需处理":statusText(item));
      const sw=button("","work-switch",()=>{ select.click();toggle(item); });
      sw.setAttribute("role","switch");
      sw.setAttribute("aria-checked",String(item.enabled));
      sw.setAttribute("aria-label",(item.enabled?"停用":"启用")+item.name);
      rowSwitches.set(item,sw);
      row.append(select,status,sw);
      list.append(row);
    }
    list.scrollTop=oldScroll;
    inspect(current);updateControls();
  }

  for (const btn of tabs) btn.onclick=()=>{
    filter=btn.dataset.kind;
    list.scrollTop=0;render();
  };
  search.oninput=()=>{list.scrollTop=0;render();};
  get("import").onclick=()=>send("add");
  get("openMods").onclick=()=>send("open");
  get("refreshMods").onclick=()=>send("list");
  get("recoverMods").onclick=()=>{
    if(canRecover())send("recover");
  };
  apply.onclick=()=>{
    if(!canApply())return;
    const expected=revision;
    const pendingChanges=changes();
    const lines=pendingChanges.map(item=>[item.removeOnPlay?"移除":item.enabled?"启用":"停用",item.name,item.version].join("　"));
    confirmDialog("应用 "+lines.length+" 项改动",
      "应用全部待处理的选择，游戏不会启动。\n\n"+lines.join("\n")+
      (pendingChanges.some(x=>x.removeOnPlay)?"\n\n已标记移除的作品将从管理目录撤下，保留最初的导入来源。":""),
      "确认应用",()=>{
        if(canApply()&&expected===revision)send("apply:"+expected);
        else confirmDialog("选择已变化","请刷新列表后重新确认。");
      });
  };
  get("disableAll").onclick=()=>{
    const enabled=entries.filter(x=>x.enabled);
    if(!enabled.length || enabled.some(item=>!canChange(item)))return;
    confirmDialog("停用全部拓展","将停用全部 "+enabled.length+" 件拓展，包括筛选后未显示的作品。确认后可以立即应用或等下次开始游戏。原版修复和 GM 活动设置会保留。","全部停用",()=>{
      if(enabled.every(canChange))send("disableAll");
    });
  };
  return {
    open(){
      render();send("list");
    },
    state(data){
      host=data;pending=data.modPending===true;updateControls();
    },
    receive(data){
      const next=Array.isArray(data.entries)?data.entries:[];
      if(loaded){
        const existing=new Set(entries.map(x=>x.id));
        const added=next.find(item=>!existing.has(item.id));
        if(added){clearFilter();selectedId=added.id;}
      }
      revision=typeof data.revision==="string"?data.revision:"";
      entries=next;
      unavailable=data.unavailable===true;
      loaded=!unavailable;
      pending=data.pending===true || host?.modPending===true;
      render();
    }
  };
}
