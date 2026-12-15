import {readFileSync} from 'node:fs';
import assert from 'node:assert/strict';
const script=name=>readFileSync(new URL('../client/scripts/Kuzua.'+name+'.cs',import.meta.url),'utf8');
const industry=script('Industry');
const unitSeconds=Number(industry.match(/OreSlotSeconds=([\d.]+)/)[1]);
const recipes=new Map([...industry.matchAll(/\[SiteType\.\w+\] = Make\(GoodsId\.(\w+), (\d+), (.*)\),/g)]
    .map(([,good,time,line])=>[good,{time:+time,inputs:[...line.matchAll(/Need\(GoodsId\.(\w+),\s*(\d+)\)/g)].map(([,name,count])=>[name,+count])}]));
function bill(good,count,out,work){
    if(!recipes.has(good)){out[good]=(out[good]??0)+count;return out;}
    work[good]=(work[good]??0)+count*recipes.get(good).time;
    for(const [input,n] of recipes.get(good).inputs) bill(input,n*count,out,work);
    return out;
}
const rate=(workers,slots,trip)=>Math.min(workers/trip,slots/unitSeconds);
console.table([1,2,6,16].map(workers=>({
    workers, oneMine:+(rate(workers,2,6.5)*60).toFixed(2),
    expandedMine:+(rate(workers,3,6.5)*60).toFixed(2),
    separateMines:+(2*rate(workers/2,2,6.5)*60).toFixed(2)
})));
assert.equal(rate(16,2,6.5),rate(2,2,6.5));
assert.equal(rate(16,3,6.5)/rate(16,2,6.5),1.5);
const mins=s=>+(s/60).toFixed(2);
console.table([1,6].map(quantity=>{
    const work={};
    const ore=bill('VehicleKit',quantity,{},work);
    const assembly=quantity*recipes.get('VehicleKit').time;
    // Steady rate without stored extraction allowance. The actual production
    // chain has startup and finite buffers. These are individual bottlenecks.
    const mineTime=slots=>mins(Math.max(...['Iron','Nickel','Coal'].map(g=>ore[g]*unitSeconds/slots)));
    return {quantity, iron:ore.Iron,nickel:ore.Nickel,coal:ore.Coal,
        miningOnePerOre:mineTime(2),miningExpanded:mineTime(3),miningTwoPerOre:mineTime(4),
        localOneLineBound:Math.max(mineTime(2),mins(Math.max(...Object.values(work)))),
        readyTrade120s:mins(120+45+assembly),readyTrade300s:mins(300+45+assembly)};
}));
