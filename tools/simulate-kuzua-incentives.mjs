// Run with node tools/simulate-kuzua-incentives.mjs. Time is in seconds.
// A capital-stage exercise with inputs ready, not a simulation of the full RTS.
const jobs = {engine: 38, armor: 68, fuel: 24}; // armor job produces two pieces
const assembly = 52;
const minutes = seconds => +(seconds / 60).toFixed(2);

function simulate({lanes, transit, dispatch = 1, interruption = 0, count = 6}) {
    const free = Array(lanes).fill(0);
    const ready = Object.fromEntries(Object.keys(jobs).map(good => [good, []]));
    // Schedule complete kits in order of demand. One lane represents the
    // workers and supply needed to keep a terminal branch fed.
    for (let kit = 0; kit < count; kit++) {
        for (const [good, seconds] of Object.entries(jobs)) {
            const lane = lanes === 3 ? Object.keys(jobs).indexOf(good) : free.indexOf(Math.min(...free));
            free[lane] += seconds;
            ready[good].push(free[lane]);
        }
    }
    const finished = [];
    for (let kit = 0; kit < count; kit++) {
        const departure = Math.min(count - 1, Math.floor(kit / dispatch) * dispatch + dispatch - 1);
        const arrival = Math.max(...Object.entries(ready).map(([good, times]) =>
            times[departure] + transit + (good === "armor" && kit >= 1 ? interruption : 0)));
        finished.push(Math.max(finished.at(-1) ?? 0, arrival) + assembly);
    }
    return {first: minutes(finished[0]), last: minutes(finished.at(-1)),
        interval: minutes((finished.at(-1) - finished[0]) / (count - 1))};
}

console.table([
    {case: "Solo, 1 lane", ...simulate({lanes:1,transit:0})},
    {case: "Solo, 2 lanes", ...simulate({lanes:2,transit:0})},
    {case: "Solo, 3 lanes, three plants fed", ...simulate({lanes:3,transit:0})},
    ...[60,180,300].map(transit => ({
        case: `Partners, pipeline, ${transit/60} min`, ...simulate({lanes:3,transit})
    })),
    {case: "Partners, 5 min, batches of 3", ...simulate({lanes:3,transit:300,dispatch:3})},
    {case: "Partners, 5 min, armor delay 3 min", ...simulate({lanes:3,transit:300,interruption:180})}
]);
console.table([6,12,24].map(count => ({count,
    soloTwoLanes: simulate({lanes:2,transit:0,count}).last,
    tradeFiveMinutes: simulate({lanes:3,transit:300,count}).last
})));

// Dimensionless utility hypotheses for one trading relationship:
// mutual cooperation +4 each, one-sided betrayal +7/-4, fallback +1 each.
console.table([1,2,3,6].map(rounds => ({
    rounds, cooperation: 4*rounds, cheatNow: 7+(rounds-1), cheatLast: 4*(rounds-1)+7,
    oneShotCheatWithCollateral4: 7-4
})));
// Two players individually choose whether to mobilize at a narrow pass.
const economy = 8, militaryCost = 3, exposure = 6, leverage = 4, pactCost = 1;
console.table([
    {case:"Both invest in industry", A:economy, B:economy},
    {case:"A mobilizes", A:economy-militaryCost+leverage, B:economy-exposure},
    {case:"Both mobilize", A:economy-militaryCost, B:economy-militaryCost},
    {case:"Both agree to verifiable pullback", A:economy-pactCost, B:economy-pactCost}
]);
