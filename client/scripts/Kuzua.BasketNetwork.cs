using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

namespace IH.Client;

public partial class Kuzua
{
    private void VerifyBasketNetwork()
    {
        int partner=_sites.FindIndex(s=>s.Type==SiteType.Warehouse && s.Owner==2);
        if(IsAuthority)
        {
            _sites.Add(new Site(SiteType.Market,new Vector2(650,310)));
            _sites.Add(new Site(SiteType.Market,new Vector2(1540,290)){Owner=2});
            _warehouse.Stock[2]=5;
        }
        int tries=0;
        bool sent=false;
        void Poll()
        {
            if(++tries>100){GD.PrintErr($"Basket timeout · {LocalOwner}");GetTree().Quit(1);return;}
            if(IsAuthority && _offers.Count==1)
            {
                Send("accept",_offers.Single().Id,0,Vector2.Zero);
                if (_shipments.Count!=1) {GetTree().Quit(1);return;}
                GetTree().CreateTimer(.55).Timeout+=()=>{
                    for(int i=0;i<1600 && _shipments.Count!=0;i++) Simulate(.1);
                    bool ok=_sites[partner].Stock[2]==4 && _sites[partner].Stock[0]==6 &&
                        _warehouse.Stock[0]==10 && _warehouse.Stock[1]==4 && _warehouse.Stock[2]==1;
                    GD.Print($"Exchange five: basket={ok}");
                    GetTree().CreateTimer(1.2).Timeout+=()=>GetTree().Quit(ok?0:1);
                };
                return;
            }
            if(!IsAuthority)
            {
                if(LocalOwner!=2 && (_offers.Count!=0 || _shipments.Any(s=>s.Load!=null))) {GetTree().Quit(1);return;}
                if(LocalOwner==2 && !sent && HasMarket(2) && (_marketGoods.GetValueOrDefault(0)&4)!=0)
                {
                    int[] load=new int[Goods.Length*2];
                    load[0]=2;load[1]=1;load[Goods.Length+2]=4;
                    RpcId(1,nameof(ReceiveOrder),"basket",partner,0,Vector2.Zero,0,load);
                    sent=true;
                }
                if((_marketGoods.GetValueOrDefault(0)&4)!=0 && (LocalOwner!=2 || _sites[partner].Stock[2]==4))
                {
                    GD.Print($"Exchange guest {LocalOwner} received filtered view");
                    GetTree().CreateTimer(LocalOwner==2?.35:3).Timeout+=()=>GetTree().Quit(0);
                    return;
                }
            }
            GetTree().CreateTimer(.1).Timeout+=Poll;
        }
        Poll();
    }
}
