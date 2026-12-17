// Run with node tools/council-model.mjs. Only built-ins. Decision analysis,
// not a prediction of human play or a full simulation of the map.
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
const read = file => readFileSync(new URL('../' + file, import.meta.url), 'utf8');
const rules = JSON.parse(read('client/data/council.json'));
const shops = read('client/scripts/Kuzua.Industry.cs');
const seconds = pattern => Number(shops.match(pattern)[1]);
const stone = seconds(/SiteType\.Quarry => ([\d.]+),/);
const board = seconds(/Make\(GoodsId\.Boards, ([\d.]+),/);
const { TermSeconds: term, RoadPublic: rp, RoadSponsor: rs, GuildPublic: gp, GuildSponsor: gs } = rules;
const variants = {
    equal: [[rp, rp], [gp, gp]],
    exclusive: [[0, rs], [0, gs]],
    mixed: [[rp, rs], [gp, gs]]
};
// All proxy costs and values below are assumptions. A working plant-second,
// a delivery-second saved and a builder-second are weighted equally.
// Compare 0 (abstain), 1 (road), 2 (guild) for every fixed profile of four others.
const action = ['pass', 'road', 'guild'];
const duration = [0, .30, .75, 1, 1.6, 2.4, 3.6].map(k => term*k);
const loads = duration.flatMap(trips => duration.map(busy => [trips,busy]));
function winner(ballots) {
    return [1,2].find(option => ballots.filter(x=>x===option).length > ballots.length/2) ?? 0;
}
function utility(choice, voters, [trips,busy], variant, logistics=2, route=0, lock=0) {
    const project = winner([choice,...voters]);
    const holding = choice ? lock : 0; // opportunity cost only, no permanent fee if rejected
    if (!project) return -holding;
    const paying = choice===project;
    const benefit = variant[project-1][Number(paying)] / 100;
    if (project===1) return -holding + trips * benefit/(1+route+benefit) -
        (paying ? rules.RoadStone * (stone+logistics) : 0);
    return -holding + busy * benefit - (paying ? rules.GuildBoards * (board+logistics) : 0);
}
const profiles = Array.from({length:81}, (_,p)=>[0,1,2,3].map(j=>Math.floor(p/3**j)%3));
const best = values => values.map((v,i)=>v>=Math.max(...values)-1e-8?i:-1).filter(i=>i>=0);
const response = (neighbors,load,variant,logistics,route,lock) =>
    best(action.map((_,i)=>utility(i,neighbors,load,variant,logistics,route,lock)));
function tally(variant,logistics,route,lock=0) {
    let switches=0, allThree=0, rider=0, finance=0, pivotal=0;
    for (const load of loads) {
        const strict = new Set();
        for (const others of profiles) {
            const choices=response(others,load,variant,logistics,route,lock);
            if(choices.length===1) strict.add(choices[0]);
        }
        if(strict.size>1) switches++;
        if(strict.size===3) allThree++;
        for (const [id,votes] of [[1,[1,1,1,0]],[2,[2,2,2,0]]]) {
            const max = response(votes,load,variant,logistics,route,lock);
            if (max.includes(id)) finance++; else rider++;
            if(response(votes.map((x,i)=>i===2?0:x),load,variant,logistics,route,lock).includes(id)) pivotal++;
        }
    }
    return {switches,allThree,rider,finance,pivotal};
}
console.log('5 seats, 81 profiles × 49 workloads. 98 assured project cases.');
for(const [name,variant] of Object.entries(variants)) {
    console.log(name,JSON.stringify(tally(variant,2,0)));
}
for(const extra of [0,2,5]) for(const route of [0,rules.RouteStep*rules.RouteMax/100]) {
    const t=tally(variants.mixed,extra,route);
    console.log({extra,route,...t});
    assert(t.rider>0 && t.finance>0 && t.pivotal>0 && t.switches>0);
}
for(const lock of [1,3,6]) {
    const t = tally(variants.mixed,2,0,lock);
    console.log('opportunity cost', lock, JSON.stringify(t));
    assert(t.allThree>0);
}
const example = [term,term];
for(const others of [[1,1,0,0],[1,1,1,0],[2,2,0,0],[2,2,2,0],[1,1,2,2]]) {
    const u = action.map((_,i)=>+utility(i,others,example,variants.mixed).toFixed(2));
    console.log('neighbors',others,'value',u,'best',best(u).map(k=>action[k]));
}
// Check vote threshold, with exactly two proposals and one vote each.
for (const n of [3,4,5,6]) for(let mask=0;mask<3**n;mask++){
    const ballots=Array.from({length:n},(_,i)=>Math.floor(mask/3**i)%3);
    const result=winner(ballots);
    const qualified=[1,2].filter(id=>ballots.filter(x=>x===id).length>=Math.floor(n/2)+1);
    assert.deepEqual(result?[result]:[],qualified);
}
// Each route has independent flows. Repeated delivery of one commodity
// in both directions does not increase the level.
function net(a,b) {
    const delta=a.map((n,i)=>n-b[i]);
    return Math.min(delta.reduce((v,n)=>v+Math.max(0,n),0),delta.reduce((v,n)=>v+Math.max(0,-n),0));
}
assert.equal(net([8,0],[8,0]),0);
assert.equal(net([8,0],[0,8]),8);
console.log('route progress',net([8,0],[0,8]));
console.log('council-model OK');
