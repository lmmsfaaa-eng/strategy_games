import {readFileSync} from 'node:fs';
import assert from 'node:assert/strict';
const script=name=>readFileSync(new URL('../client/scripts/Kuzua.'+name+'.cs',import.meta.url),'utf8');
const industry=script('Industry');
const timing=industry.match(/when OreMine\(source.Type\) => source.Yard > 0 \? ([\d.]+) : ([\d.]+)/);
assert(timing,'Could not find the two mining times');
const [,expanded,ordinary]=timing.map(Number);
const handoff=0; // ideal bound; approaching the face takes additional time in Godot
const recipes=new Map([...industry.matchAll(/\[SiteType\.\w+\] = Make\(GoodsId\.(\w+), (\d+), (.*)\),/g)]
    .map(([,good,time,line])=>[good,{time:+time,inputs:[...line.matchAll(/Need\(GoodsId\.(\w+),\s*(\d+)\)/g)].map(([,name,count])=>[name,+count])}]));
function bill(good,count,out,work){
    if(!recipes.has(good)){out[good]=(out[good]??0)+count;return out;}
    work[good]=(work[good]??0)+count*recipes.get(good).time;
    for(const [input,n] of recipes.get(good).inputs) bill(input,n*count,out,work);
    return out;
}
// One face per deposit even after expansion. Travel is only the round
// trip, not time spent digging, changing places or waiting in line.
const rate=(workers,dig,trip)=>Math.min(workers/(dig+trip),1/(dig+handoff));
console.table([1,2,6,16].map(workers=>({
    workers, oneMine:+(rate(workers,ordinary,6.5)*60).toFixed(2),
    expandedMine:+(rate(workers,expanded,6.5)*60).toFixed(2),
    separateMines:+((rate(Math.ceil(workers/2),ordinary,6.5)+rate(Math.floor(workers/2),ordinary,6.5))*60).toFixed(2)
})));
assert.equal(rate(16,ordinary,6.5),rate(6,ordinary,6.5));
assert.equal(rate(16,expanded,6.5),rate(6,expanded,6.5));
assert(rate(16,expanded,6.5)>rate(16,ordinary,6.5));
assert(rate(16,expanded,6.5)<2*rate(8,ordinary,6.5));
assert.equal(recipes.size,11,'Check the regular recipes, not coal alternatives');
const mins=s=>+(s/60).toFixed(2);
console.table([1,6].map(quantity=>{
    const work={};
    const ore=bill('VehicleKit',quantity,{},work);
    const assembly=quantity*recipes.get('VehicleKit').time;
    // Steady rate without stored extraction allowance. The actual production
    // chain has startup and finite buffers. These are individual bottlenecks.
    const mineTime=(dig,mines=1)=>mins(Math.max(...['Iron','Nickel','Coal'].map(g=>ore[g]*dig/mines)));
    return {quantity, iron:ore.Iron,nickel:ore.Nickel,coal:ore.Coal,
        miningOnePerOre:mineTime(ordinary),miningExpanded:mineTime(expanded),miningTwoPerOre:mineTime(ordinary,2),
        localOneLineBound:Math.max(mineTime(ordinary),mins(Math.max(...Object.values(work)))),
        readyTrade120s:mins(120+45+assembly),readyTrade300s:mins(300+45+assembly)};
}));
