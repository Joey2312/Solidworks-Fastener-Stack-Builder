/* ======================= SolidWorks add-in bridge =======================
   Spliced into the add-in's own copy of the page by tools\BundleSite.ps1, just before the boot block, so it can read
   the page's private state (cur, state, STEPIDX). The website itself never carries this code.

   fsbExport() lists the fasteners of the current stack with the STEP file the page would offer for each, and where
   each one sits on the bolt axis. Plates and the tapped part are left out: they are the user's own parts.
   Positions are mm in the page's frame: z runs down the bolt axis from the underside of the bolt head, which is also
   the frame of the STEP library (a bolt file has its head above z = 0, a nut or washer file spans z = 0..h).
   A flipped part (a directional washer or nut above the first plate) is turned over: it spans z..z+h face down.

   fsbPost() tells the add-in about every change of the stack and of the theme (message "fsb-state"), so the native
   strip under the page can suggest a sub-assembly name and use the page's colours. */
function fsbStepMissing(r){   /* the reason the page offers no STEP for an item, or "" when it does */
  var i=cur.i, pl=STEPIDX.part&&STEPIDX.part[r.t];
  if(r.def.x){ return ""; }
  if(!pl||pl.indexOf(SZ[i])<0){ return "no STEP file in the library"; }
  return "";
}
/* The name the page gives the file in its "Download STEP" link, e.g. "M6x35.Allen bolt partly threaded-B6A0206035"
   (size.type-JC part number; no part number outside JC mode). The add-in names the imported part the same. */
function fsbFile(dim,type,pn){ return stepName(dim,type,pn).replace(/\.step$/,""); }
function fsbMat(m,pn){ return {text:m.text,grade:m.grade,finish:m.finish,sw:m.sw,pn:pn||""}; }
window.fsbExport=function(){
  var m=cur;
  if(!m){ return {error:"The stack is not ready yet."}; }
  if(!STEPIDX){ return {error:"The STEP catalogue (step/index.json) has not loaded yet. Check the internet connection and try again."}; }
  var jc=jcOn(), i=m.i, cat=jc?"jc":"std", key=m.rivet?"rivet":state.head, H=HEADS[key];
  /* seat: the top surface of the first plate (the add-in mates the part sitting on it to an edge picked in SolidWorks) */
  var plates=(m.eff||[]).filter(function(r){ return r.t==="plate"||r.t==="tapped"; });
  var out={title:m.title,noun:m.noun,jc:jc,warnings:m.warnings.slice(),parts:[],missing:[],
    seat:plates.length?Math.min.apply(null,plates.map(function(r){ return r.y; })):null,
    plates:plates.map(function(r){ return r.t+" "+r.h; })};   /* "plate 10": part of what makes two stacks the same */
  var size=m.rivet?m.key:SZ[i], name=H.card+" "+m.title, ls=H.x?H.lens(i):((STEPIDX[cat]||{})[key]||{})[size], jr=jc||H.x?jcPart("bolt"):N;
  if(m.rod){ out.missing.push(name+": threaded rod is cut to length, and the library only holds the 1000 mm stock bar"); }
  else if(!m.rivet&&Math.abs(m.p-PITCH[i][0])>1e-9){ out.missing.push(name+": the STEP library has coarse-pitch screws only"); }
  else if(!m.isStock||!ls||ls.indexOf(m.L)<0){ out.missing.push(name+": "+m.L+" mm is not a stock length in the STEP library"); }
  else if(jc&&(!jr||jr.custom)){ out.missing.push(name+": not in the JC Fasteners datasheets"); }
  else if(H.x){   /* a stud's file has its origin under the head, which a clinch stud has pressed into the plate */
    var sf=H.file(i,m.L), spn=jr&&jr.pn||"", sx=H.x.filter(function(f){ return FSBX[f].parts[sf]&&(!spn||FSBX[f].parts[sf].pn.indexOf(spn)>=0); })[0]||H.x[0];
    out.parts.push({path:"jcx/"+sx+"/"+sf+".step",file:fsbFile(sf,H.card+" "+matOf("bolt").text,spn),mat:fsbMat(matOf("bolt"),spn),name:name,z:m.under+m.headIn,h:0,flip:false,bolt:true,top:m.under-m.above,tip:m.tip});
  }
  else {
    /* Bolt and rivet files have their origin on the underside of the head (a rivet's pull mandrel sticks up above it).
       top: where the page draws the top of the head, for the self-check of the library frame */
    out.parts.push({path:cat+"/"+key+"/"+size+"x"+m.L+".step",file:fsbFile(size+"x"+m.L,H.card+" "+matOf("bolt").text,jc&&jr.pn||""),mat:fsbMat(matOf("bolt"),jc&&jr.pn),name:name,z:m.rivet?0:m.under,h:0,flip:false,bolt:true,
      top:m.rivet?-m.R.hk:m.under-m.above,tip:m.rivet?N:m.tip});
  }
  (m.eff||[]).forEach(function(r){
    if(m.rivet||r.t==="plate"||r.t==="tapped"){ return; }   /* a rivet stack is plates only */
    var nm=r.def.label+" "+SZ[i], why=fsbStepMissing(r), ext=r.ext||0;
    if(why){ out.missing.push(nm+": "+why); return; }
    var pn=jc?(jcPart(r.id)||{}).pn:"";
    var x=r.def.x, dim=x?xName(x,i):SZ[i], z0=r.def.z0?r.def.z0(i):0, mo=matOf(r.id);
    /* z0: how far the file's origin lies below the part's top; inv: the file's far end faces the bolt, so it is turned over
       exactly when the others are not */
    out.parts.push({path:x?"jcx/"+x+"/"+dim+".step":"part/"+r.t+"/"+SZ[i]+".step",file:fsbFile(dim,ITEMS[r.t].label+" "+mo.text,pn||""),mat:fsbMat(mo,pn),name:nm,
      z:r.flip?r.y-ext-z0:r.y+z0,h:r.h+ext,flip:r.def.inv?!r.flip:!!r.flip,bolt:false});
  });
  return out;
};
function fsbPost(){
  try{
    if(!window.chrome||!chrome.webview){ return; }
    var cs=getComputedStyle(document.documentElement), v=function(n){ return cs.getPropertyValue(n).trim(); };
    chrome.webview.postMessage({type:"fsb-state",title:cur?cur.title:"",noun:cur?cur.noun:"",
      colors:{paper:v("--paper"),panel:v("--panel"),ink:v("--ink"),muted:v("--muted"),line:v("--line"),fill:v("--fill"),accent:v("--accent")}});
  }catch(e){}
}
/* Tabs for the narrow task pane (UI spec PDF): Build | Parts & holes | Search | Modify. They only show and hide blocks
   the page already has: Build = drawing, thickness to fasten, add parts, material; Parts & holes = parts to buy, holes
   and tools; Search = catalogue; Modify = the selected-part inspector, with a chip per part of the stack. Tapping a
   part (drawing or parts list) opens Modify. The tab is remembered. */
var fsbTab=null;
(function(){
  var TABS=[["build","Build"],["parts","Parts & holes"],["search","Search"],["modify","Modify"]], main=document.querySelector("main.grid");
  var css="#fsbTabs{display:grid;grid-template-columns:repeat(4,1fr);gap:3px;margin:0 12px 8px;padding:3px;border-radius:11px;background:var(--fill);border:1px solid var(--line)}"
    +"#fsbTabs button{font:inherit;font-size:12px;line-height:1.15;padding:7px 2px;border:0;border-radius:8px;background:none;color:var(--muted);cursor:pointer}"
    +"#fsbTabs button[aria-selected=true]{background:var(--panel);color:var(--ink);font-weight:600;box-shadow:0 1px 2px rgba(0,0,0,.25)}"
    +"#fsbTabs button:focus-visible{outline:2px solid var(--accent);outline-offset:1px}"
    +"#fsbChips{grid-column:1/-1;display:flex;flex-wrap:wrap;gap:6px}#fsbChips button{font:inherit;font-size:12px;padding:5px 10px 5px 5px;border-radius:99px;border:1px solid var(--line);background:var(--panel);color:var(--ink);cursor:pointer;display:flex;align-items:center;gap:6px}"
    +"#fsbChips button b{display:inline-grid;place-items:center;min-width:18px;height:18px;border-radius:99px;background:var(--accent);color:#fff;font-size:11px}"
    +"#fsbChips button[aria-pressed=true]{border-color:var(--accent)}#fsbChips p{margin:0;color:var(--muted);font-size:12px}"
    +"#more>summary{display:none}"
    +"body[data-fsb-tab] main.grid{display:flex;flex-direction:column}"
    /* the narrow page pins the inspector as a bottom sheet; on its own tab it is a normal card */
    +"body[data-fsb-tab=modify] .insp{position:static;max-height:none;overflow:visible;box-shadow:none;border-width:1px;border-radius:14px}";   /* the page's grid areas leave empty rows for hidden blocks */
  TABS.forEach(function(t){ css+="body[data-fsb-tab="+t[0]+"] [data-fsb-pane]:not([data-fsb-pane="+t[0]+"]){display:none!important}"; });
  var st=document.createElement("style"); st.textContent=css; document.head.appendChild(st);
  function pane(el,t){ if(el){ el.setAttribute("data-fsb-pane",t); } }
  pane(document.querySelector("section.sheet"),"build");
  Array.prototype.forEach.call(document.querySelectorAll(".steps>*"),function(el){ pane(el,el.id==="catStep"?"search":el.id==="more"?"parts":"build"); });
  $("more").open=true;
  pane($("insp"),"modify");
  var chips=document.createElement("div"); chips.id="fsbChips"; pane(chips,"modify"); main.insertBefore(chips,$("insp"));
  var bar=document.createElement("div"); bar.id="fsbTabs"; bar.setAttribute("role","tablist"); bar.setAttribute("aria-label","Pages");
  bar.innerHTML=TABS.map(function(t){ return '<button type="button" role="tab" data-t="'+t[0]+'">'+t[1]+'</button>'; }).join("");
  document.querySelector("header.top").appendChild(bar);
  fsbTab=function(t){
    document.body.setAttribute("data-fsb-tab",t);
    Array.prototype.forEach.call(bar.children,function(b){ var on=b.dataset.t===t; b.setAttribute("aria-selected",on); b.tabIndex=on?0:-1; });
    if(t==="modify"&&$("insp").classList.contains("min")){ $("insp").classList.remove("min"); if(cur){ renderInspector(); } }   /* no stack yet while the page loads */
    try{ localStorage.setItem("fsb-tab",t); }catch(e){}
    window.scrollTo(0,0);
  };
  window.fsbTab=fsbTab;
  bar.addEventListener("click",function(e){ var b=e.target.closest("button"); if(b){ fsbTab(b.dataset.t); } });
  bar.addEventListener("keydown",function(e){   /* arrow keys move between tabs, as a tablist should */
    var d=e.key==="ArrowRight"?1:e.key==="ArrowLeft"?-1:0; if(!d){ return; }
    var ids=TABS.map(function(t){ return t[0]; }), n=ids[(ids.indexOf(document.body.getAttribute("data-fsb-tab"))+d+ids.length)%ids.length];
    fsbTab(n); bar.querySelector('[data-t="'+n+'"]').focus(); e.preventDefault();
  });
  chips.addEventListener("click",function(e){ var b=e.target.closest("button[data-id]"); if(b){ select(b.dataset.id); } });
  var t0="build"; try{ t0=localStorage.getItem("fsb-tab")||t0; }catch(e){}
  fsbTab(TABS.some(function(t){ return t[0]===t0; })?t0:"build");
})();
/* Find one part (Search tab): searches the STEP library (step/index.json) of the catalogue the page is in, JC Fasteners
   or All standards, by size and words, e.g. "M8x25 allen", "M10 nyloc", "washer m6". Filter chips narrow it to screws
   and bolts, nuts or washers. Insert sends just that file to the add-in ("fsb-insert-part"), which adds it on its own
   to the open assembly, named like the page's Download STEP. */
var fsbFindCat="all", fsbFindRefresh=null;
function fsbFindRun(q,cat){
  var fk=mat.find||mat.def, out=[], words=[], size=N, len=N, jc=jcOn(), lib=STEPIDX&&STEPIDX[jc?"jc":"std"]||{}, parts=STEPIDX&&STEPIDX.part||{};
  q=(q||"").toLowerCase().replace(/×/g,"x").replace(/\b(m\d+(?:\.\d+)?)\s*x\s*(\d+(?:\.\d+)?)\b/g,"$1x$2");
  q.split(/[\s,]+/).forEach(function(w){
    var m=/^m(\d+(?:\.\d+)?)(?:x(\d+(?:\.\d+)?))?$/.exec(w);
    if(m){ size="M"+m[1]; if(m[2]){ len=+m[2]; } }
    else if(/^x?\d+(?:\.\d+)?$/.test(w)&&size&&len==N){ len=+w.replace("x",""); }
    else if(w&&w!=="x"){ words.push(w); }
  });
  if(!size&&!words.length&&cat==="all"){ return out; }
  function has(t){ t=t.toLowerCase(); return words.every(function(w){ return t.indexOf(w)>=0; }); }
  if(cat==="all"||cat==="bolts"){
    Object.keys(lib).forEach(function(key){
      var H=HEADS[key]||HEADS[JCONLY[key]]||{card:key,label:key,std:""};
      if(!has([key,H.card,H.label,H.std,H.noun,"bolt screw"].join(" "))){ return; }
      Object.keys(lib[key]).forEach(function(sz){
        if(size&&sz!==size){ return; }
        lib[key][sz].forEach(function(L){
          if(len!=N&&Math.abs(L-len)>1e-9){ return; }
          var pn=jc?((jcRec(key,sz,L,jcCode(fk,"bolt"))||{}).pn||""):"";
          out.push({path:(jc?"jc":"std")+"/"+key+"/"+sz+"x"+L+".step",file:fsbFile(sz+"x"+L,H.card+" "+matInfo(fk,"bolt").text,pn),pn:pn,kind:"bolt",name:H.card+" "+sz+" × "+L,sub:H.std+(pn?" · JC "+pn:"")});
        });
      });
    });
  }
  if(len==N){ Object.keys(parts).forEach(function(t){
    var it=ITEMS[t], g=t.charAt(0)==="n"?"nuts":"washers";
    if(!it||(cat!=="all"&&cat!==g)||!has([t,it.label,it.std||"",g].join(" "))){ return; }
    parts[t].forEach(function(sz){
      if(size&&sz!==size){ return; }
      if(jc&&!jcAny(t,sz)){ return; }                  /* JC mode lists what the JC datasheets sell, in any material */
      var pn=jc?((jcRec(t,sz,N,jcCode(fk,kindOf(t)))||{}).pn||""):"";
      out.push({path:"part/"+t+"/"+sz+".step",file:fsbFile(sz,it.label+" "+matInfo(fk,kindOf(t)).text,pn),pn:pn,kind:kindOf(t),name:it.label+" "+sz,sub:(it.std||"")+(pn?" · JC "+pn:"")});
    });
  }); }
  Object.keys(FSBX).forEach(function(f){   /* the extra library, in both catalogues */
    var F=FSBX[f], g=F.group; if(cat!=="all"&&cat!==g){ return; }
    var kind=g==="nuts"||g==="rivetnuts"?"nut":g==="washers"?"washer":"bolt";
    var hay=[f,F.label,{bolts:"bolt screw",nuts:"nut",washers:"washer",rivetnuts:"rivet nut blind nut rivnut",studs:"stud",weldstuds:"weld stud",standoffs:"standoff stand off",spacers:"spacer"}[g]].join(" ").replace(/-/g," ")+" "+f;
    Object.keys(F.parts).forEach(function(n){
      var P=F.parts[n]; if((size&&xSize(n)!==size)||(len!=N&&!(P.L!=N&&Math.abs(P.L-len)<1e-9))||!has(hay+" "+n)){ return; }
      var pn=pnFor(P.pn,fk,kind);
      out.push({path:"jcx/"+f+"/"+n+".step",file:fsbFile(n,F.label+" "+matInfo(fk,kind).text,pn),pn:pn,kind:kind,name:F.label+" "+n.replace("x"," × "),sub:"Datasheet "+F.code+(pn?" · JC "+pn:"")});
    });
  });
  return out;
}
(function(){
  var box=document.createElement("div"); box.className="step"; box.id="fsbFind"; box.setAttribute("data-fsb-pane","search");
  box.innerHTML='<div class="label">Find a part</div>'
    +'<input type="search" id="fsbQ" placeholder="e.g. M8x25 allen, M10 nyloc, washer M6" aria-label="Find a part in the library" autocomplete="off">'
    +'<div class="chips" id="fsbCats" role="group" aria-label="Show">'+[["all","All"],["bolts","Screws & bolts"],["nuts","Nuts"],["washers","Washers"]].concat(XG).map(function(c){
      return '<button type="button" class="chip" data-c="'+c[0]+'" aria-pressed="'+(c[0]==="all")+'">'+c[1]+'</button>'; }).join("")+'</div>'
    +'<div id="fsbFindMat"></div>'
    +'<label class="fsbPl"><input type="checkbox" id="fsbPlace"> Place with the mouse (as Insert Component does)</label>'
    +'<p class="hint" id="fsbCount"></p><div id="fsbRes"></div>';
  $("catStep").parentNode.insertBefore(box,$("catStep"));
  var st=document.createElement("style");
  st.textContent="#fsbQ{width:100%;box-sizing:border-box;font:inherit;padding:9px 11px;border-radius:10px;border:1px solid var(--line);background:var(--fill);color:var(--ink);margin:6px 0 8px}"
    +"#fsbCats{margin-bottom:6px}.fsbPl{display:flex;align-items:center;gap:6px;font-size:12px;color:var(--muted);margin:2px 0 4px}"
    +".fsbR{display:flex;align-items:center;gap:8px;padding:8px 0;border-top:1px solid var(--line)}.fsbR span{flex:1;min-width:0}"
    +".fsbR b{display:block;font-size:13px}.fsbR small{color:var(--muted);font-size:11px}"
    +".fsbR button{font:inherit;font-size:12px;font-weight:600;padding:6px 12px;border-radius:8px;border:0;background:var(--accent);color:#fff;cursor:pointer}";
  document.head.appendChild(st);
  var shown=[];
  function run(){
    $("fsbFindMat").innerHTML=matSelects(mat.find||mat.def,"");
    shown=fsbFindRun($("fsbQ").value,fsbFindCat);
    var n=shown.length, list=shown.slice(0,60);
    $("fsbCount").textContent=!$("fsbQ").value.trim()&&fsbFindCat==="all"?"Type a size and a name, or pick a group.":
      n+" part"+(n===1?"":"s")+" in "+(jcOn()?"the JC Fasteners library":"the standards library")+(n>60?", first 60 shown: add a size or a word":"");
    $("fsbRes").innerHTML=list.map(function(r,i){ return '<div class="fsbR"><span><b>'+esc(r.name)+'</b><small>'+esc(r.sub)+'</small></span><button type="button" data-i="'+i+'">Insert</button></div>'; }).join("");
  }
  $("fsbQ").addEventListener("input",run);
  $("fsbFindMat").addEventListener("change",function(){ mat.find=matRead(this); run(); });
  $("fsbCats").addEventListener("click",function(e){ var b=e.target.closest("[data-c]"); if(!b){ return; } fsbFindCat=b.dataset.c;
    Array.prototype.forEach.call(this.children,function(c){ c.setAttribute("aria-pressed",c===b); }); run(); });
  $("fsbRes").addEventListener("click",function(e){ var b=e.target.closest("button[data-i]"); if(!b){ return; } var r=shown[+b.dataset.i];
    try{ chrome.webview.postMessage({type:"fsb-insert-part",path:r.path,file:r.file,name:r.name,place:$("fsbPlace").checked,mat:fsbMat(matInfo(mat.find||mat.def,r.kind),r.pn)}); }catch(err){} });
  /* on by default (the user asked for it); the choice is remembered */
  try{ $("fsbPlace").checked=localStorage.getItem("fsb-place")!=="0"; }catch(e){ $("fsbPlace").checked=true; }
  $("fsbPlace").addEventListener("change",function(){ try{ localStorage.setItem("fsb-place",this.checked?"1":"0"); }catch(e){} });
  window.fsbFind=function(q,cat){ $("fsbQ").value=q; fsbFindCat=cat||"all"; run(); return shown; };
  fsbFindRefresh=run;
  run();
})();
function fsbChips(){
  var c=$("fsbChips"); if(!c){ return; }
  /* one chip per fastener of the stack, so one of two equal washers can get its own material */
  var items=cur&&cur.bom&&cur.bom.length?[cur.bom[0]].concat((cur.eff||[]).filter(function(r){ return r.def.nut||r.t.indexOf("w-")===0; }).map(function(r){ return {id:r.id,n:r.n,name:r.def.label}; })):[];
  c.innerHTML=items.length?items.map(function(it){ return '<button type="button" data-id="'+esc(it.id)+'" aria-pressed="'+(it.id===sel)+'"><b>'+esc(String(it.n))+'</b>'+esc(it.name)+' · '+esc(matOf(it.id).text)+'</button>'; }).join("")
    +(sel==null?'<p>Pick a part to see its dimensions and change it.</p>':''):'<p>Build a stack first.</p>';
}
(function(){
  var base=renderOutput;
  renderOutput=function(){ var r=base.apply(this,arguments); fsbPost(); fsbChips(); if(fsbFindRefresh){ fsbFindRefresh(); } return r; };
  var baseSel=select;
  select=function(id){   /* a tapped part opens Modify; "+ Tapped plate" selects its new plate but stays on Build */
    var ev=window.event, t=ev&&ev.target, r=baseSel.apply(this,arguments);
    if(!(t&&t.closest&&t.closest("#addTapped"))){ fsbTab("modify"); }
    fsbChips(); return r;
  };
  new MutationObserver(fsbPost).observe(document.documentElement,{attributes:true,attributeFilter:["data-theme"]});
  matchMedia("(prefers-color-scheme:dark)").addEventListener("change",fsbPost);
})();

