'use strict';
(() => {
  const {links,keys,destination,nonIndexable,fromLegacy}=wikiRouting;
  const reverse=new Map();
  for(const [route,path] of Object.entries(links))if(!reverse.has(path))reverse.set(path,route);
  const syncMeta=()=>{
    const pathname=location.pathname;
    const privateView=pathname==='/view/'||pathname==='/app/'||
      nonIndexable.has(pathname);
    let entry=document.querySelector('meta[name="robots"]');
    if(false||privateView){
      if(!entry){entry=document.createElement('meta');entry.name='robots';document.head.append(entry);}
      entry.content=false?'noindex, nofollow':'noindex, follow';
    }else entry?.remove();
    let canonical=document.querySelector('link[rel="canonical"]');
    if(pathname==='/view/'||pathname==='/app/')canonical?.remove();
    else {
      if(!canonical){canonical=document.createElement('link');canonical.rel='canonical';document.head.append(canonical);}
      canonical.href=new URL(pathname,"https://melvor2wiki.github.io/");
    }
  };
  const moneyPath = path => path==='/money-making-guide/' || path==='/money-making-guide/personal/';
  let previousPath=location.pathname, lastView=wikiPageHash();
  const redraw=(oldPath,focus)=>{
    wikiPreserveScroll=moneyPath(oldPath)&&moneyPath(location.pathname);
    try { render(); } finally { wikiPreserveScroll=false; }
    if(focus) document.querySelector('nav[aria-label="Money making views"] [aria-current="page"]')?.focus({preventScroll:true});
    window.dispatchEvent(new Event('wiki:navigate'));
  };
  const navigate=(route,replace=false,redrawNow=true,focus=false,keepCampaign=false)=>{
    const dest=destination(links,route,keys);
    if(!dest)return;
    const url=new URL(dest.href,location.origin);
    if(keepCampaign){
      for(const [key,value] of new URLSearchParams(location.search))
        if(/^utm_/.test(key)||key==='gclid'||key==='fbclid')url.searchParams.set(key,value);
    }
    const before=location.pathname;
    const state=replace?{...history.state}:{};
    // Keep the exact internal route on this history entry without broadcasting it.
    state.wikiLocalRoute=route==='#'?'':route;
    if(url.href!==location.href||wikiPageHash()!==route)
      history[replace?'replaceState':'pushState'](state,'',url);
    previousPath=location.pathname;
    lastView=wikiPageHash();
    syncMeta();
    if(redrawNow)redraw(before,focus);
  };
  window.wikiCleanNavigate=navigate;
  const stripAnchor = () => {
    if (!location.href.includes('#')) return;
    if (location.hash.startsWith('#/')) {
      // The app already rendered the old route; change its address, not the document.
      navigate(location.hash,true,false,false,true);
    } else {
      if(location.hash.length>1){
        try{document.getElementById(decodeURIComponent(location.hash.slice(1)))?.scrollIntoView();}catch{}
      }
      history.replaceState(history.state,'',location.pathname+location.search);
    }
  };
  stripAnchor();
  syncMeta();
  window.addEventListener('hashchange',stripAnchor);

  const rewrite=root=>{
    if(!(root instanceof Element))return;
    const anchors=[...root.querySelectorAll('a[href]')];
    if(root.matches('a[href]'))anchors.push(root);
    for(const a of anchors){
      const href=a.getAttribute('href');
      const hash=href.startsWith('#')?href:fromLegacy(a);
      if(!hash)continue;
      const dest=destination(links,hash,keys);
      if(dest){
        // Keep private route state on the link, never in the request URL.
        if(dest.local)a.dataset.wikiLocalRoute=dest.local;
        const url=new URL(dest.href,location.origin);
        if(!href.startsWith('#'))for(const [key,value] of new URLSearchParams(a.search))
          if(/^utm_/.test(key)||key==='gclid'||key==='fbclid')url.searchParams.set(key,value);
        const clean=url.pathname+url.search;
        if(href!==clean)a.setAttribute('href',clean);
      }else if(href.startsWith('#')&&hash.length>1){
        a.dataset.wikiSection=hash.slice(1);
        a.setAttribute('href',location.pathname+location.search);
      }
    }
  };
  document.addEventListener('click',event=>{
    if(event.defaultPrevented||event.button!==0||event.metaKey||event.ctrlKey||event.shiftKey||event.altKey)return;
    const a=event.target.closest('a[href]');
    if(!a||a.origin!==location.origin||a.target||a.hasAttribute('download'))return;
    let section=a.dataset.wikiSection;
    if(!section&&a.hash&&!a.hash.startsWith('#/')&&a.pathname===location.pathname)section=a.hash.slice(1);
    // Keep existing smooth-scroll and other local controls in charge.
    if(section){
      if(a.hasAttribute('data-jump'))return;
      let id;try{id=decodeURIComponent(section);}catch{return;}
      const target=document.getElementById(id);
      if(target){event.preventDefault();target.scrollIntoView();}
      return;
    }
    const legacy=a.getAttribute('href')==='#'?'#':fromLegacy(a);
    const route=a.dataset.wikiLocalRoute||legacy||(wikiToolRoutes.has(a.pathname)&&!a.search?reverse.get(a.pathname):'');
    if(!route)return;
    event.preventDefault();
    if(route===wikiPageHash())return;
    navigate(route,false,true,!!a.closest('nav[aria-label="Money making views"]'));
  },true);
  window.addEventListener('popstate',()=>{
    const now=wikiPageHash();
    if(now===lastView&&location.pathname===previousPath)return;
    const before=previousPath;previousPath=location.pathname;lastView=now;
    if(!location.hash.startsWith('#/')){syncMeta();redraw(before,false);}
  });
  rewrite(document.body);
  new MutationObserver(records=>records.forEach(record=>record.type==='attributes'?rewrite(record.target):record.addedNodes.forEach(rewrite)))
    .observe(document.body,{childList:true,subtree:true,attributes:true,attributeFilter:['href']});
})();
