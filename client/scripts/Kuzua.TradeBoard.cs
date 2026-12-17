using System;
using System.Linq;
using System.Collections.Generic;

namespace IH.Client;

public partial class Kuzua
{
    // These are the NPC's preferences, visible to players on exactly the
    // same terms as to other NPCs. No quantities or prices leave the town.
    private int LocalSupply(Site home,int good)
    {
        int stock=FreeStock(home,good);
        foreach(var cart in _shipments)
            if(cart.Target>=0 && _sites[cart.Target]==home && cart.Amount>0)
                stock+=cart.Load?[good]??(cart.Good==good?cart.Amount:0);
        return stock;
    }

    private GoodsId[] Interests(int seat,Site home)
    {
        var wants=new List<(GoodsId Good,int Weight)>();
        bool city=home.Tier>=2;
        var first=FirstIndustry(seat);
        int native=ExtractedGood(HomeOre(seat));
        bool Works(SiteType type)=>_sites.Any(s=>s.Owner==seat && s.Type==type && s.Ready);
        void NeedMore(GoodsId g,int target,int weight)
        {
            int supply=LocalSupply(home,(int)g);
            if(supply<target) wants.Add((g,weight-10*supply/target));
        }
        if(city)
        {
            if(first==SiteType.Toolworks && native!=(int)GoodsId.Iron) NeedMore(GoodsId.Iron,12,Works(SiteType.Foundry)?86:110);
            if(native!=(int)GoodsId.Coal) NeedMore(GoodsId.Coal,9,70);
            if(native!=(int)GoodsId.Nickel && (first==SiteType.AlloyWorks || Works(SiteType.AlloyWorks) ||
                NeedsSecondLine(seat,home,GoodsId.Alloy,(int)_neighbors!.Clock)))
                NeedMore(GoodsId.Nickel,12,98);
            if(first==SiteType.Toolworks) NeedMore(GoodsId.Steel,8,Works(SiteType.Foundry)?75:98);
            NeedMore(GoodsId.Tools,first==SiteType.Toolworks?3:CapitalParts+3,first==SiteType.Toolworks?65:116);
            NeedMore(GoodsId.Alloy,first==SiteType.AlloyWorks?3:CapitalParts+3,first==SiteType.AlloyWorks?65:116);
            NeedMore(GoodsId.Bricks,24,64);
        }
        else NeedMore(GoodsId.Bricks,16,80);
        NeedMore(GoodsId.Logs,city?13:18,LocalSupply(home,0)<6?95:52);
        NeedMore(GoodsId.Stone,city?17:22,LocalSupply(home,1)<6?93:53);
        NeedMore(GoodsId.Boards,city?14:9,LocalSupply(home,2)<4?88:54);
        return wants.OrderByDescending(x=>x.Weight).Take(6).Select(x=>x.Good).ToArray();
    }

    private string MarketIntent(long owner)
    {
        if(_neighbors==null || owner is <2 or >5) return "";
        var home=_sites.FirstOrDefault(s=>s.Owner==owner && IsTradePost(s) && s.Ready);
        if(home==null || !HasMarket(owner)) return "У соседа пока нет действующего рынка.";
        var list=Interests((int)owner,home);
        return list.Length==0 ? "Сосед обеспечен сырьём." :
            "Соседу пригодятся  ·  "+string.Join("  ·  ",list.Select(g=>Goods[(int)g]));
    }
}
