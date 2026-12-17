// Offline evolutionary self-play using the same Godot C# simulation as a match.
// No external packages, network or access to the player's normal save folder.
import { spawn } from 'node:child_process'
import { readFileSync, mkdirSync, writeFileSync, existsSync } from 'node:fs'
import { resolve, join, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'
const root = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const flags = Object.fromEntries(process.argv.slice(2).map(t => {
  const [k,...v]=t.split('=')
  return [k.replace(/^--/,''),v.join('=')||true]
}))
if (!flags.editor || !flags.out) throw Error('Pass --editor=<Godot .NET console> --out=<new QA directory>')
const out=resolve(flags.out), editor=resolve(flags.editor)
const load=path=>JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''))
const save=(name,data)=>writeFileSync(join(out,name),JSON.stringify(data,null,2)+'\n')
const limit=Number(flags.limit||2850)
const jobs=Math.min(4,Math.max(1,Number(flags.jobs||3)))
const count=Number(flags.games||5)
const genCount=Number(flags.generations||1)
const initial=Number(flags.seed||0)
const ranges=[[12,14,16,18,20],[16,20,24,28,32],[16,20,24,28,32],[12,24,40,56,80],[14,20,26,32,38],[2,3,4,6,8],[960,1200,1440,1680,1980],[0,1],[0,1,2]]
const elite=load(join(root,'client','data','strategies.json'))
let pool=flags.pool?load(resolve(flags.pool)):elite
if(pool.length!==5 || pool.some(g=>g.length!==ranges.length || !g.every(Number.isInteger))) throw Error('Need five vectors of nine integer weights')
if(!Number.isInteger(count)|| count<1 || count>500 || !Number.isInteger(genCount) || genCount<1) throw Error('Invalid tournament size')
mkdirSync(out,{recursive:true})
if(existsSync(join(out,'run.json'))) throw Error('Choose a new output directory')
save('run.json',{count,initial,genCount,limit,ranges,flags:{...flags,editor:undefined,out:undefined,pool:undefined}})
let state=initial+101
function next(){state=(Math.imul(state,1664525)+1013904223)>>>0;return state/4294967296}
const pick=items=>items[Math.floor(next()*items.length)]
function spawnGame(match,worker) {
  const home=join(out,'profile-'+worker)
  mkdirSync(home,{recursive:true})
  const file=join(out,match.key+'.log')
  const args=['--headless','--path',join(root,'client'),'--log-file',file,'--','--verify-league','--self-play',
    '--layout='+match.seed,'--limit='+limit,'--race-shift='+match.shift,
    '--dna='+match.lineup.map(id=>pool[id].join(',')).join('_')]
  if(flags.long) args.push('--long-run')
  if(flags.inspect) args.push('--inspect-plots')
  if(flags.ablation) args.push('--ablation='+flags.ablation)
  return new Promise((ok,fail)=>{
    const child=spawn(editor,args,{cwd:root,windowsHide:true,
        env:{...process.env,APPDATA:home,XDG_DATA_HOME:home,DOTNET_CLI_TELEMETRY_OPTOUT:'1'},stdio:['ignore','pipe','pipe']})
    let text=''
    const add=b=>{text+=b.toString()}
    child.stdout.on('data',add);child.stderr.on('data',add)
    const timer=setTimeout(()=>child.kill(),260000)
    child.once('error',e=>{clearTimeout(timer);fail(e)})
    child.once('close',code=>{
      clearTimeout(timer)
      const metrics=text.match(/^METRICS (.+)$/m)?.[1]
      if(code!==0||!metrics||!text.includes('league: completed')||/^(SCRIPT )?ERROR:/m.test(text))
        return fail(Error(match.key+' failed '+code+'\n'+text.slice(-1450)))
      const result={...match,...JSON.parse(metrics)}
      save(match.key+'.json',result)
      console.log([match.key,'map='+result.seed,'win='+result.win,'mask='+result.mask,
        ...result.stats.map(s=>s.Finish || [s.Times.City||0,s.Made[10],s.Routes].join('/'))].join(' '))
      ok(result)
    })
  })
}
function fitness(r){
  const t=r.Times
  // Reward attained milestones, not unused resources. Finishing always
  // outranks partial progress. Ties share placement and victory credit.
  let p=(t.City?1:0)+(t.AlloyWorks||t.Toolworks?1:0)+(t.MachineWorks?1:0)
     +Math.min(8,r.Made[10])/8+(t.Capital?1:0)+Math.min(3,r.Routes)/3
  return r.Finish?10+(5400-r.Finish)/5400:p+(t.MachineWorks?(5400-t.MachineWorks)/10800:0)
}
function score(games){
  const rows=pool.map((genes,id)=>({id,genes,wins:0,points:0,completed:0}))
  for(const match of games){
    for(const [i,r] of match.stats.entries()){
      const rank=rows[match.lineup[i]]
      const wins=r.Finish && r.Finish===match.win?1/match.stats.filter(s=>s.Finish===match.win).length:0
      rank.wins+=wins
      rank.completed+=Number(r.Finish>0)
      const myScore=fitness(r)
      const ahead=match.stats.filter(t=>fitness(t)<myScore).length
      const equal=match.stats.filter(t=>fitness(t)===myScore).length-1
      rank.points+=ahead+equal/2+2*wins
    }
  }
  return rows.sort((a,b)=>b.points-a.points||b.wins-a.wins||a.id-b.id)
}
function evolve(rows){
  const [a,b]=rows.map(r=>r.genes)
  const children=[a,b]
  while(children.length<5){
    const child=a.map((g,i)=>next()<.5?g:b[i])
    const edits=1+Math.floor(next()*3)
    for(let j=0;j<edits;j++){
      const i=Math.floor(next()*ranges.length)
      child[i]=pick(ranges[i].filter(x=>x!==child[i]))
    }
    if(!children.some(row=>String(row)===String(child))) children.push(child)
  }
  return children
}
const summary=[]
for(let g=0;g<genCount;g++){
  const matches=Array.from({length:count},(_,i)=>({
    key:'g'+g+'-'+String(i).padStart(3,'0'),
    seed:initial+g*count+i,
    shift:(i+g)%3,
    lineup:[0,1,2,3,4].map(s=>flags.fixed?s:(s+i+g)%5)
  }))
  save('pool-'+g+'.json',pool)
  let ix=0
  const games=[]
  async function work(id){
    while(ix<matches.length) games.push(await spawnGame(matches[ix++],id))
  }
  await Promise.all(Array.from({length:jobs},(_,i)=>work(i)))
  games.sort((a,b)=>a.seed-b.seed)
  const ranking=score(games)
  summary.push({generation:g,ranking,results:games.map(({key,seed,shift,lineup,mask,win})=>({key,seed,shift,lineup,mask,win}))})
  save('summary.json',summary)
  console.log('generation',g,ranking.map(r=>r.id+':'+r.points+'/'+r.wins).join(' '))
  save('selected.json',ranking.map(r=>r.genes))
  if(g<genCount-1) pool=evolve(ranking)
}
