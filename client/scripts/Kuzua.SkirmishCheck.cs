using System;
using System.Linq;
using System.Collections.Generic;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // Mirror physical starting sides and list order separately. A tie is half
    // a point. These tests compare tactics, not the cost of replacing an army.
    private void VerifySkirmish()
    {
        _map=MapKind.Valley;
        _sites.Clear();
        _workers.Clear();
        _raidTargets.Clear();
        _shipments.Clear();
        _neighbors=null;
        _council=null;
        _sites.Add(new Site(SiteType.Warehouse,new Vector2(140,175)));
        _sites.Add(new Site(SiteType.Warehouse,new Vector2(1030,610)){Owner=2});
        PrepareRoutes();
        UnitJob[] jobs={UnitJob.Scout,UnitJob.Archer,UnitJob.Guard,UnitJob.Spear,UnitJob.Armor};
        int duels=0,ended=0,first=0,last=0,mutual=0,spearWins=0;
        foreach(int size in new[]{1,4})
        foreach(var attacker in jobs)
        {
            var cells=new List<string>();
            foreach(var defender in jobs)
            {
                int lost=0,won=0,tied=0;
                foreach(int gap in new[]{18,61,102,158})
                foreach(int side in new[]{-1,1})
                foreach(bool reverse in new[]{false,true})
                {
                    _workers.Clear();
                    void Place(long seat,UnitJob job,int dir)
                    {
                        for(int n=0;n<size;n++)
                        {
                            var at=new Vector2(590+dir*gap*.5f,365+(n-(size-1)*.5f)*18);
                            _workers.Add(new Worker(at){Owner=seat,Job=job,Health=Units[job].Health});
                        }
                    }
                    if(reverse) Place(2,defender,-side);
                    Place(1,attacker,side);
                    if(!reverse) Place(2,defender,-side);
                    var allies=_workers.Where(w=>w.Owner==1).ToArray();
                    var enemies=_workers.Where(w=>w.Owner==2).ToArray();
                    for(int tick=0;tick<360;tick++)
                    {
                        if(tick%3==0)
                        {
                            Focus(1,allies,enemies);
                            Focus(2,enemies,allies);
                        }
                        Simulate(.1);
                        if(!allies.Any(w=>w.Health>0) || !enemies.Any(w=>w.Health>0)) break;
                    }
                    duels++;
                    bool a=allies.Any(w=>w.Health>0),b=enemies.Any(w=>w.Health>0);
                    if(!a || !b) ended++;
                    if(a==b) tied++;
                    else if(a) won++;
                    else lost++;
                    if(attacker==UnitJob.Spear && defender==UnitJob.Armor && a && !b) spearWins++;
                    if(attacker!=defender) continue;
                    if(a==b) mutual++;
                    else if(a!=reverse) first++;
                    else last++;
                }
                cells.Add($"{won}/{lost}/{tied}");
            }
            GD.Print($"DUEL {size} {attacker} {string.Join(' ',cells)}");
        }
        GD.Print($"DUELS n={duels} resolved={ended} identicalFirst={first} identicalLast={last} identicalDraw={mutual} spearWins={spearWins}/32");
        Require(duels==800 && ended>duels*.97,"field encounters complete");
        Require(spearWins>=16,"spearmen counter armor in field encounters");
        void Focus(long owner,Worker[] side,Worker[] foe)
        {
            var group=side.Where(w=>w.Health>0).ToArray();
            if(group.Length==0) return;
            var victim=foe.Where(w=>w.Health>0 && Observes(owner,w.Position))
                .MinBy(w=>w.Health*3+Gap(group[0].Position,w.Position));
            if(victim!=null) CombatOrder(owner,"attack",0,victim.Position,group);
            else foreach(var w in group) w.MoveTarget=new Vector2(590,365);
        }
    }
}