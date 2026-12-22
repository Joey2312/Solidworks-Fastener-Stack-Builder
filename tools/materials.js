/* ======================= add-in only: material per fastener, and the extra parts =======================
   Spliced in front of bridge.js by tools\BundleSite.ps1 (the website never carries it).
   Material: every fastener of the stack has a grade and a finish ("s129|znni"). mat.def is the stack's material; a part
   changed in Modify keeps its own (it.mk / mat.bolt) until "Apply to whole stack".
   GRADES: name, short name (file names, parts list), closest material in SolidWorks' own database.
   JCMK: the JC Fasteners material code, only where the datasheets clearly name that material. */
var GRADES={ss304:["SS 304 (A2-70)","SS 304","AISI 304"],ss316:["SS 316 (A4-80)","SS 316","AISI 316 Stainless Steel Sheet (SS)"],
  ss316l:["SS 316L","SS 316L","AISI Type 316L stainless steel"],ss303:["SS 303","SS 303","AISI 304"],
  ms:["Mild steel (MS)","MS","Plain Carbon Steel"],s88:["MS 8.8 grade","MS 8.8","Alloy Steel"],s109:["MS 10.9 grade","MS 10.9","Alloy Steel"],s129:["MS 12.9 grade","MS 12.9","Alloy Steel"],
  spring:["Spring steel","Spring steel","Alloy Steel"],brass:["Brass","Brass","Brass"],al:["Aluminium","Aluminium","6061 Alloy"],
  ti2:["Titanium Gr 2","Titanium Gr 2","Titanium"],ti5:["Titanium Gr 5","Titanium Gr 5","Ti-6Al-4VSolution treated and aged (SS)"],nylon:["Nylon","Nylon","Nylon 101"]};
var FINISH={plain:["Plain, no coating",""],black:["Black oxide","Black"],zinc:["Zinc plated (Zn)","Zn"],yellow:["Yellow zinc (ZnY)","ZnY"],znni:["Zinc-nickel (Zn-Ni)","Zn-Ni"],
  flake:["Zinc flake","Zn flake"],hdg:["Hot-dip galvanized (HDG)","HDG"],nickel:["Nickel plated (Ni)","Ni"]};
var JCMK={"ss304|plain":"B4","ss316|plain":"B6","ss303|plain":"B3","ss316l|plain":"U1","ms|zinc":"A2","ms|yellow":"A3","ms|nickel":"A5","ms|black":"A6","ms|plain":"C0",
  "s88|plain":"C2","s109|plain":"C3","spring|plain":"G1","spring|flake":"G6","brass|plain":"D4","brass|nickel":"D2","al|plain":"E5","ti2|plain":"R1","ti5|plain":"R2","nylon|plain":"K3"};
function finishes(g){ return /^(ms|s88|s109|s129|spring)$/.test(g)?Object.keys(FINISH):/^ss/.test(g)?["plain","black"]:g==="brass"?["plain","nickel"]:["plain"]; }
function mkOk(k){ var p=String(k||"").split("|"); return !!(GRADES[p[0]]&&finishes(p[0]).indexOf(p[1])>=0); }
function jcCode(k,kind){ return k==="s88|plain"&&kind==="nut"?"C1":JCMK[k]||"-"; }
/* A bolt's strength grade is not a nut's or a washer's: ISO 898-2 pairs 8.8 / 10.9 / 12.9 bolts with class 8 / 10 / 12 nuts,
   and such joints take 200 HV (8.8) or 300 HV washers. */
function kindOf(t){ return t!=="bolt"&&ITEMS[t]?(ITEMS[t].nut?"nut":t.indexOf("w-")===0?"washer":"bolt"):"bolt"; }
function matInfo(k,kind){
  var p=k.split("|"), g=GRADES[p[0]], f=FINISH[p[1]], s=g[1], n={s88:["8","200 HV"],s109:["10","300 HV"],s129:["12","300 HV"]}[p[0]];
  if(n&&kind==="nut"){ s="MS class "+n[0]; } else if(n&&kind==="washer"){ s="MS "+n[1]; }
  return {grade:n&&kind!=="bolt"?s:g[0],finish:f[0],text:s+(f[1]?" "+f[1]:""),sw:g[2]};
}
var mat={def:"ss304|plain",bolt:N,find:N,vars:{}};
function mkOf(id){ var k=id==="bolt"?mat.bolt:(state.stack[idx(id)]||{}).mk; return mkOk(k)?k:mat.def; }
function typeOf(id){ return id==="bolt"?"bolt":(state.stack[idx(id)]||{}).t; }
function matOf(id){ return matInfo(mkOf(id),kindOf(typeOf(id))); }
function matAll(k){ mat.def=k; mat.bolt=N; state.stack.forEach(function(it){ delete it.mk; }); }
function matSave(){ try{ localStorage.setItem("fsb-materials",JSON.stringify({def:mat.def,bolt:mat.bolt,vars:mat.vars,items:state.stack.map(function(it){ return [it.t,it.mk||N]; })})); }catch(e){} }
function matLoad(){   /* the page gives stack items new ids on every load, so they are matched by position and type */
  try{ var o=JSON.parse(localStorage.getItem("fsb-materials")||"null"); if(!o){ return; }
    if(mkOk(o.def)){ mat.def=o.def; } if(mkOk(o.bolt)){ mat.bolt=o.bolt; } if(o.vars&&typeof o.vars==="object"){ mat.vars=o.vars; }
    (o.items||[]).forEach(function(p,n){ var it=state.stack[n]; if(it&&it.t===p[0]&&mkOk(p[1])){ it.mk=p[1]; } }); }catch(e){}
}
function matSelects(k,attr){
  var p=k.split("|"), o=function(v,t,on){ return '<option value="'+v+'"'+(on?" selected":"")+'>'+esc(t)+'</option>'; };
  return '<div class="fsbMat" '+attr+'><label class="ctl-f"><span>Material</span><select class="sel" data-g>'+Object.keys(GRADES).map(function(g){ return o(g,GRADES[g][0],g===p[0]); }).join("")
    +'</select></label><label class="ctl-f"><span>Coating</span><select class="sel" data-f>'+finishes(p[0]).map(function(f){ return o(f,FINISH[f][0],f===p[1]); }).join("")+'</select></label></div>';
}
function matRead(box){ var g=box.querySelector("[data-g]").value, f=box.querySelector("[data-f]").value; return g+"|"+(finishes(g).indexOf(f)>=0?f:"plain"); }

/* ---- the extra library (step/jcx): {family:{code,group,label,sheet,shape,opt,parts:{name:{d,L,v,pn}}}} ---- */
var FSBX=/*JCXDATA*/{};
var XG=[["rivetnuts","Rivet nuts"],["studs","Studs"],["weldstuds","Weld studs"],["standoffs","Standoffs"],["spacers","Spacers"]];
function pnFor(pns,k,kind){ var c=jcCode(k,kind); return (pns||[]).filter(function(p){ return p.indexOf(c)===0; })[0]||""; }
function xSize(n){ return n.split("x")[0].split("-")[0]; }
function xVars(f,size){ var P=FSBX[f].parts; return Object.keys(P).filter(function(n){ return xSize(n)===size; }).sort(function(a,b){ return P[a].L-P[b].L; }); }
function xName(f,i){ var l=xVars(f,SZ[i]), v=mat.vars[f+"/"+SZ[i]]; return l.indexOf(v)>=0?v:l[0]; }   /* one version per size at a time */
(function(){
  var css=document.createElement("style");
  css.textContent="#matStep{display:none!important}.fsbMat{display:grid;grid-template-columns:1fr 1fr;gap:8px;margin:6px 0}.fsbMat select{width:100%}#fsbAll{margin-top:4px}";
  document.head.appendChild(css);
  GROUPS.push(["Rivet nuts","Rivet and clinch nuts"],["Spacers","Spacers and standoffs"]);
  var NAMES={dk:"Flange diameter",k:"Flange thickness",body:"Body diameter",s:"Across flats",L:"Body length",nutd:"Outside diameter",collar:"Shank diameter",h:"Height",
    shank:"Shank length",E:"Head size",C:"Body diameter",d1:"Hole",d2:"Outside diameter",male:"Male thread length"};
  Object.keys(FSBX).forEach(function(f){   /* rivet nuts, clinch nuts, spacers and standoffs are also stack parts */
    var F=FSBX[f], sh=F.shape, riv=sh==="rivnut", cl=sh==="clinchnut", tube=sh==="tube"||F.code==="C78", tapped=!tube&&(sh==="spacer"||sh==="standoff");
    if(!(riv||cl||tube||tapped)){ return; }
    var P=function(i){ return FSBX[f].parts[xName(f,i)]; }, V=function(i){ return P(i).v; };
    var len=function(i){ return P(i).L||V(i).L; };
    var W=function(i){ var v=V(i); return riv?v.dk:cl?v.nutd:sh==="standoff"?v.E:v.s?hexW(v.s):v.d2; };
    var H=function(i){ var v=V(i); return riv?v.k:cl?v.h:len(i); }, ext=riv?len:N;
    var hole=function(i){ return sh==="tube"?V(i).d1/2:F.code==="C78"?(V(i).bore||P(i).d)/2:bore(i); };
    var bar=function(cx,y,s,w,h){ return '<rect class="fast" x="'+q(cx-w*s/2)+'" y="'+q(y)+'" width="'+q(w*s)+'" height="'+q(Math.max(h*s,1))+'"/>'; };
    var lab=/standoff|spacer|nut/i.test(F.label)?F.label:(F.group==="standoffs"?"Standoff ":F.group==="spacers"?"Spacer ":"")+F.label;
    var def=nut({label:lab,std:"JC datasheet "+F.code,src:F.sheet,ok:function(i){ return xVars(f,SZ[i]).length>0; },h:H,w:W,ext:ext,tool:function(){ return ""; },
      draw:function(cx,y,s,i){ var v=V(i); return (riv?bar(cx,y+v.k*s,s,v.s||v.body,len(i)):"")+bar(cx,y,s,W(i),H(i)); },
      cad:function(i){ var v=V(i), b=hole(i), h=H(i), R=W(i)/2, B=riv?(v.s||v.body)/2:0; return {loop:riv?[C(b,0),C(R,0),C(R,h),C(B,h),C(B,h+len(i)),C(b,h+len(i))]:[C(b,0),C(R,0),C(R,h),C(b,h)]}; },
      wl:function(i){ return fx(W(i)); }, hl:"h",
      des:function(i){ return xName(f,i)+" · "+fx(H(i)+(ext?ext(i):0))+" long"; },
      dims:function(i){ var v=V(i), r=Object.keys(NAMES).filter(function(k){ return v[k]!=N; }).map(function(k){ return [k,NAMES[k],v[k]]; }); if(P(i).L){ r.push(["L","Length",P(i).L]); } return r; }});
    def.g=riv||cl?"Rivet nuts":"Spacers"; def.x=f;
    if(tube){ def.nut=false; }
    def.z0=riv?function(i){ return V(i).k; }:N;                     /* the library file has z 0 under the flange */
    def.inv=tapped&&(sh==="standoff"||!!F.opt.male);                /* the tapped end is the file's far end: it faces the bolt */
    /* how far the bolt must reach past the drawn height: through a rivet nut's body; about one diameter into a tapped spacer */
    def.reach=riv?len:tapped?function(i){ return Math.min(D[i],H(i))-H(i)-3*PITCH[i][0]; }:N;
    var key=(tube?"w-x-":"n-x-")+f; ITEMS[key]=def; ITEM_ORDER.push(key);
  });
  /* Clinch and weld studs take the bolt's place: a clinch stud's head is pressed flush into the first plate (like a
     countersunk head, so its length counts from the plate surface), a weld stud's head sits on it. The material variants
     of one sheet share their sizes; the JC number comes from the variant in the chosen material. */
  [["clinch","Clinch stud","E15-Clinch-Stud-FH","E15-Clinch-Stud-FHS","E15-Clinch-Stud-FHA","E15-Clinch-Stud-FH4"],
   ["clinchh","Heavy clinch stud","E14-Clinch-Stud-Heavy-HFH","E14-Clinch-Stud-Heavy-HFHS"],
   ["weld","Weld stud ISO 13918","E21-ISO-13918-CD-Weld-Stud"],["weld32501","Weld stud DIN 32501","E21-DIN-32501-CD-Weld-Stud"]].forEach(function(a){
    var fams=a.slice(2).filter(function(f){ return FSBX[f]; }), F=FSBX[fams[0]], flush=a[0].indexOf("clinch")===0; if(!F){ return; }
    var names=function(i){ return Object.keys(F.parts).filter(function(n){ return n.indexOf(SZ[i]+"x")===0&&/^M[\d.]+x[\d.]+$/.test(n); }); };
    var V=function(i){ var n=names(i)[0]; return n?F.parts[n].v:{dk:D[i]*1.5,k:1}; }, k=function(i){ return V(i).k; }, dk=function(i){ return V(i).dk; };
    HEADS[a[0]]={card:a[1],label:a[1],noun:a[1].toLowerCase(),std:"JC datasheet "+F.code,src:F.sheet,x:fams,
      ok:function(i){ return names(i).length>0; }, above:flush?function(){ return 0; }:k, headIn:flush?k:N, w:dk, b:N,
      lens:function(i){ return names(i).map(function(n){ return F.parts[n].L+(flush?k(i):0); }).sort(function(p,q){ return p-q; }); },
      file:function(i,L){ return SZ[i]+"x"+fx(L-(flush?k(i):0)); },
      tool:function(){ return flush?"press (clinching tool)":"capacitor-discharge stud welder"; },
      draw:function(cx,y,s,i){ return '<rect class="fast" x="'+q(cx-dk(i)*s/2)+'" y="'+q(y)+'" width="'+q(dk(i)*s)+'" height="'+q(Math.max(k(i)*s,1))+'"/>'; },
      cad:function(i){ return [C(0,0),C(dk(i)/2,0),C(dk(i)/2,k(i)),C(D[i]/2,k(i))]; },
      dims:function(i){ return [["dk","Head diameter",dk(i)],["k","Head height",k(i)]]; }, wl:function(i){ return "dk "+fx(dk(i)); }, kl:"k"};
    HEAD_ORDER.push(a[0]);
  });
  var stocks=stockFor; stockFor=function(head,i){ var H=HEADS[head]; return H&&H.x?H.lens(i):stocks.apply(this,arguments); };
  /* the page restored its saved stack before these parts existed: read it again, then each part's material */
  try{ adopt(JSON.parse(localStorage.getItem(KEY))); }catch(e){}
  matLoad();
  /* one parts-list row per material, and the material in every row */
  var build=buildModel;
  buildModel=function(st){
    var m=build.apply(this,arguments), bom=[]; if(st!==state){ return m; }
    m.bom.forEach(function(b){
      if(b.id==="bolt"){ b.des+=" · "+matOf("bolt").text; bom.push(b); return; }
      var t=typeOf(b.id), rows={}, order=[];
      m.eff.forEach(function(r){ if(r.t!==t){ return; } var k=mkOf(r.id); if(!rows[k]){ rows[k]=[]; order.push(k); } rows[k].push(r.id); });
      order.forEach(function(k){ var c={}; Object.keys(b).forEach(function(x){ c[x]=b[x]; }); c.id=rows[k][0]; c.qty=rows[k].length; c.des=b.des+" · "+matInfo(k,kindOf(t)).text; bom.push(c); });
    });
    m.bom=bom;
    (m.eff||[]).forEach(function(r){ var x=r.def.x; if(x&&FSBX[x].shape==="rivnut"){ var v=FSBX[x].parts[xName(x,m.i)].v;
      m.specs.push(["Hole for the rivet nut",v.s?fx(v.s)+" mm across flats":"Ø"+fx(v.body)+" mm","in the plate under its flange, plus the maker's clearance"]); } });
    return m;
  };
  /* JC numbers follow each part's own material */
  var base=jcPart, linking=false;
  jcPart=function(id,L){
    if(!jcOn()){ return N; }
    var k=mkOf(id), t=typeOf(id), was=state.jcMat, x=ITEMS[t]&&ITEMS[t].x, H=HEADS[state.head], r;
    if(id==="bolt"&&H.x){ var nm=H.file(cur.i,cur.L); r=H.x.map(function(f){ return pnFor((FSBX[f].parts[nm]||{}).pn,k,"bolt"); }).filter(Boolean)[0];
      r=r?{pn:r,ltd:false,url:"https://www.jcfasteners.com/?s="+r}:{none:true}; }
    else if(x){ r=pnFor(FSBX[x].parts[xName(x,cur.i)].pn,k,kindOf(t)); r=r?{pn:r,ltd:false,url:"https://www.jcfasteners.com/?s="+r}:{none:true}; }
    else { state.jcMat=jcCode(k,kindOf(t)); try{ r=base(id,L); } finally { state.jcMat=was; } }
    return r&&r.none&&linking?{pn:""}:r;
  };
  var text=jcText; jcText=function(r){ return r&&r.none?"No JC part number in this material":text(r); };
  var link=stepLink; stepLink=function(info){
    var x=info.r&&info.r.def.x; if(x&&(info.missing||!info.r.used)){ return ""; }
    if(x){ var n=xName(x,cur.i); return '<div class="ins-sec"><a class="btn stp" href="step/jcx/'+x+'/'+n+'.step" download="'+esc(stepName(n,info.r.def.label,""))+'">Download STEP</a></div>'; }
    linking=true; try{ return link(info); } finally { linking=false; }   /* the shape is the same whatever the material */
  };
  /* Modify: material of the selected part, and the button that copies it to the rest of the stack */
  var insp=renderInspector;
  renderInspector=function(){
    var r=insp.apply(this,arguments), info=partInfo(sel), box=$("insp"), old=box.querySelector('[data-ctl="mat"]'), head=box.querySelector(".ins-head");
    if(old){ (old.closest("label")||old).remove(); }
    if(!info||!head||info.kind==="plate"||info.kind==="tapped"){ return r; }
    var x=info.r&&!info.missing&&info.r.def.x, h="", i=cur.i, vs=x?xVars(x,SZ[i]):[], k=mkOf(sel), el=document.createElement("div");
    if(vs.length>1){ h+='<label class="ctl-f"><span>Version</span><select class="sel" id="fsbVar">'+vs.map(function(n){ return '<option'+(n===xName(x,i)?" selected":"")+'>'+esc(n)+'</option>'; }).join("")+'</select></label>'; }
    var same=k===mat.def&&!(mat.bolt&&mat.bolt!==k)&&!state.stack.some(function(it){ return it.mk&&it.mk!==k; });
    h+=matSelects(k,'id="fsbPartMat"')+'<button type="button" class="btn" id="fsbAll"'+(same?" disabled":"")+'>'+(same?"The whole stack has this material":"Apply to whole stack")+'</button>';
    el.className="ins-sec"; el.innerHTML=h; head.parentNode.insertBefore(el,head.nextSibling);
    return r;
  };
  $("insp").addEventListener("change",function(e){
    var b=e.target.closest("#fsbPartMat");
    if(b){ if(sel==="bolt"){ mat.bolt=matRead(b); } else { state.stack[idx(sel)].mk=matRead(b); } refresh(); }
    else if(e.target.id==="fsbVar"){ mat.vars[ITEMS[typeOf(sel)].x+"/"+SZ[cur.i]]=e.target.value; refresh(); }
  });
  $("insp").addEventListener("click",function(e){ if(e.target.id==="fsbAll"){ matAll(mkOf(sel)); refresh(); } });
  /* Build: a search box over the "add a part" list ("standoff", "spacer M3", "nyloc") */
  var palQ="", palette=renderPalette;
  function palFilter(){
    var w=palQ.toLowerCase().split(/\s+/).filter(Boolean), g="";
    $("palette").querySelectorAll(".gl,.pal").forEach(function(e){
      if(e.classList.contains("gl")){ g=e.textContent; return; }
      var any=false;
      e.querySelectorAll(".palb").forEach(function(b){ var t=(b.textContent+" "+b.getAttribute("data-add")).toLowerCase().replace(/-/g," ");
        var on=w.every(function(x){ return t.indexOf(x)>=0; }); b.style.display=on?"":"none"; any=any||on; });
      e.style.display=e.previousElementSibling.style.display=any?"":"none";
    });
  }
  renderPalette=function(){
    var r=palette.apply(this,arguments);
    $("palette").insertAdjacentHTML("afterbegin",'<input id="fsbPalQ" class="inp" type="search" style="width:100%;margin-bottom:8px" placeholder="Search parts: standoff, spacer, rivet nut, nyloc…" aria-label="Search the parts to add" value="'+esc(palQ)+'">');
    palFilter(); return r;
  };
  $("palette").addEventListener("input",function(e){ if(e.target.id==="fsbPalQ"){ palQ=e.target.value; palFilter(); } });
  /* Build: one material for the whole stack */
  var step=document.createElement("div"); step.className="step"; step.id="fsbMatStep"; step.setAttribute("data-fsb-pane","build");
  $("matStep").parentNode.insertBefore(step,$("matStep"));
  step.addEventListener("change",function(){ matAll(matRead(step)); refresh(); });
  var out=renderOutput;
  renderOutput=function(){
    var r=out.apply(this,arguments), mixed=!!(mat.bolt&&mat.bolt!==mat.def)||state.stack.some(function(it){ return it.mk&&it.mk!==mat.def; });
    step.innerHTML='<div class="label">Material of the whole stack</div>'+matSelects(mat.def,"")
      +'<p class="hint">'+(mixed?"Mixed: some parts have their own material. Choosing one here sets every part.":"To change one part only, tap it and use Modify.")+'</p>';
    matSave(); return r;
  };
})();
