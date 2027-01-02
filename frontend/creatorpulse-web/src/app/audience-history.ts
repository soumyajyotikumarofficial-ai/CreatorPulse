export type Reading={at:number;value:number};

// Keep only aggregate counts. A changed account group starts a fresh series.
export function recordVisit(key:string,group:string,value:number): Reading[] {
  const now=Date.now();
  try {
    const raw=JSON.parse(localStorage.getItem(key)??'null');
    const rows:Reading[]=raw?.group===group && Array.isArray(raw.rows)
      ? raw.rows.filter((r:Reading)=>Number.isFinite(r?.at) && r.at<=now &&
          r.at>now-30*86400000 && Number.isSafeInteger(r.value) && r.value>=0)
      : [];
    const today={at:now,value};
    const previous=rows.at(-1);
    if(previous?.value!==value || previous.at<now-86400000){
      rows.push(today);
      localStorage.setItem(key,JSON.stringify({group,rows:rows.slice(-30)}));
    }
    return rows.slice(-30);
  } catch {return [];}
}

export function trendLine(rows:Reading[],label:string){
  if(rows.length<3)return null;
  const ordered=[...rows].sort((a,b)=>a.at-b.at);
  const start=ordered[0].at;
  const duration=ordered.at(-1)!.at-start;
  if(!duration || new Set(rows.map(r=>r.at)).size<3)return null;
  const min=Math.min(...rows.map(r=>r.value)),max=Math.max(...rows.map(r=>r.value));
  const points=ordered.map(r=>{
    const x=2+96*(r.at-start)/duration;
    const y=min===max?14:25-22*(r.value-min)/(max-min);
    return x.toFixed(1)+','+y.toFixed(1);
  }).join(' ');
  const describe=(r:Reading)=>r.value.toLocaleString()+' on '+new Date(r.at).toLocaleDateString();
  return {points,label:label+' · '+describe(ordered[0])+' to '+describe(ordered.at(-1)!)};
}
