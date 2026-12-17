using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private static readonly int[] UseValues={1,1,3,2,2,2,3,8,12,12,28,23,48,112,6,6};
    private static long CargoValue(long[] goods)
    {
        long total=0;
        for(int i=0;i<goods.Length;i++) total+=UseValues[i]*goods[i];
        return total;
    }

    // No acceptance, automatic return, price or promise. Give away only
    // local surplus. More can be risked once the other side has delivered.
    private Delegation NeighborTrade(int seat,Delegation plan,Site store,int now)
    {
        if((now+seat)%15==0)
            foreach(var cart in _shipments.Where(s=>s.Owner==seat && s.Waiting).ToArray())
                ApplyOrder(seat,"resumeCart",cart.Id,0,Vector2.Zero,0,Array.Empty<int>());
        if(now<plan.NextTrip || Strategy(seat).Exposure==0) return plan;
        var policy=Strategy(seat);
        var turn=plan.Turn;
        plan=plan with {Turn=turn+1,NextTrip=now+10};
        int best=int.MinValue;
        Site? target=null;
        int[]? goods=null;
        bool city=store.Tier>=2;
        var local=HomeOre(seat);
        var first=FirstIndustry(seat);
        var myNeeds=Interests(seat,store);
        foreach(var other in _sites.Where(s=>s.Owner!=seat && IsTradePost(s) && s.Ready && HasMarket(s.Owner)))
        {
            long peer=other.Owner;
            if(_shipments.Any(c=>c.Partner==peer && c.Owner==seat && !c.Returning)) continue;
            var link=Link(seat,peer);
            long[] received=link.Delivered(peer),sent=link.Delivered(seat);
            long credit=CargoValue(received)-CargoValue(sent);
            long budget=policy.Exposure+credit+(link.Level>0?policy.Exposure:0);
            if(budget<=0) continue;
            bool bot=IsComputer(peer);
            var needs=bot?Interests((int)peer,other):Array.Empty<GoodsId>();
            int route=link.Level==0 && RouteCount(seat)<3 ? 55 : 0;
            int priority=route+(int)Math.Clamp(credit*2,-24L,42L)+(int)((turn+peer*3)%5);
            void Supply(GoodsId type,int keep,int lot,int value)
            {
                int g=(int)type;
                int available=FreeStock(store,g)-keep;
                int amount=(int)Math.Min(lot,Math.Min(available,budget/UseValues[g]));
                if(amount<=0 || amount*CargoWeight(g)<(link.Level==0?Charter.MinBasket:2)) return;
                int rank=Array.IndexOf(needs,type);
                if(type is GoodsId.Tools or GoodsId.Alloy)
                {
                    int complement=(int)(type==GoodsId.Tools?GoodsId.Alloy:GoodsId.Tools);
                    // Bulk wood or stone can pay for normal goods, but a bot
                    // risks only a small first lot of its scarce capital input.
                    long componentCredit=received[complement]-sent[g];
                    if(bot && store.Tier<3) amount=(int)Math.Min(amount,Math.Max(0,2+componentCredit));
                    if(amount<=0 || amount*CargoWeight(g)<(link.Level==0?Charter.MinBasket:2)) return;
                    value+=(int)Math.Clamp(componentCredit*8,-30L,40L);
                }
                if(bot && rank<0 && link.Level>0) return;
                if(!bot && link.Level>0 && credit<=0) return;
                // Directing help where it is useful beats filling someone's
                // yard with redundant ore. Avoid mirroring their last export.
                int desire=rank<0 ? 0 : 60-5*rank;
                if(received[g]>0 && received[g]>=sent[g]) return;
                int score=priority+desire+value-(myNeeds.Contains(type)?20:0);
                if(score<=best) return;
                best=score;
                target=other;
                goods=SingleLoad(g,amount);
            }
            if(city)
            {
                if(local==SiteType.IronMine) Supply(GoodsId.Iron,7,6,86);
                if(local==SiteType.CoalMine) Supply(GoodsId.Coal,5,6,72);
                if(local==SiteType.NickelMine) Supply(GoodsId.Nickel,7,5,64);
                Supply(GoodsId.Tools,first==SiteType.Toolworks?policy.Keep:10,2,120);
                Supply(GoodsId.Alloy,first==SiteType.AlloyWorks?policy.Keep:10,2,120);
                Supply(GoodsId.Steel,7,1,90);
                Supply(GoodsId.Bricks,19,2,51);
            }
            Supply(GoodsId.Boards,city?15:7,2,38);
            Supply(GoodsId.Logs,city?13:10,5,seat%2==0?32:24);
            Supply(GoodsId.Stone,city?15:10,5,seat%2==0?24:32);
        }
        if(target==null || goods==null) return plan;
        ApplyOrder(seat,"dispatch",_sites.IndexOf(store),_sites.IndexOf(target),Vector2.Zero,0,goods);
        return plan with {NextTrip=now+policy.Delay+(turn*5+seat)%9};
    }
}
