using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

namespace IH.Client;

public partial class Kuzua
{
    private const int MaxCargo=1_000_000;
    private Dictionary<int,int> _marketGoods=new();

    private static int[] SingleLoad(int good,int count)
    {
        var load=new int[Goods.Length];
        if(good>=0 && good<load.Length) load[good]=count;
        return load;
    }
    private static int[] LoadOf(Shipment cart)=>cart.Load??SingleLoad(cart.Good,cart.Amount);
    private static bool ValidLoad(int[]? load)=>load!=null && load.Length==Goods.Length && load.All(v=>v>=0 && v<=MaxCargo);
    private static string ListGoods(int[] load)=>string.Join(", ",load.Select((n,i)=>n>0?$"{Goods[i]} ×{n}":null).Where(x=>x!=null));
    private bool HasGoods(Site site,int[] load)=>!load.Where((n,i)=>n>FreeStock(site,i)).Any();
    private static void Transfer(Site site,int[] load,int direction)
    {
        for(int i=0;i<load.Length;i++) site.Stock[i]+=direction*load[i];
    }

    private int FreeStock(Site site,int good)=>site.Type==SiteType.Warehouse ?
        Math.Max(0,site.Stock[good]-CouncilReserve(site,good)) : site.Stock[good];

    private bool HasMarket(long owner)=>_sites.Any(s=>s.Ready && s.Owner==owner && s.Type==SiteType.Market);

    private static int StockMask(Site site)
    {
        int mask=0;
        for(int i=0;i<Goods.Length;i++) if(site.Stock[i]>0) mask|=1<<i;
        return mask;
    }

    // One order, one sender, one physical load. No request, quoted price,
    // obligation or collection from the recipient exists on the wire.
    private void Dispatch(long owner,int from,int to,int[] load)
    {
        if(owner<1 || owner>LobbyCapacity || from<0 || to<0 || from>=_sites.Count ||
            to>=_sites.Count || from==to || !ValidLoad(load)) return;
        int first=Array.FindIndex(load,n=>n>0);
        if(first<0) return;
        var source=_sites[from];
        var target=_sites[to];
        if(source.Owner!=owner || !source.Ready || source.Type!=SiteType.Warehouse ||
            SiteIntel(owner,to) is not { Type:(int)SiteType.Warehouse, Ready:true }) return;
        if(!target.Ready || target.Type!=SiteType.Warehouse ||
            owner!=target.Owner && (!HasMarket(owner) || !HasMarket(target.Owner)))
        {
            NotifyShipment(owner,"Маршрут недоступен. Для отправки соседу нужны два действующих рынка.",Cue.Blocked);
            return;
        }
        if(_shipments.Count>=80 || !HasGoods(source,load))
        {
            NotifyShipment(owner,_shipments.Count>=80?"На карте уже 80 караванов.":"Не хватает свободного груза.",Cue.Blocked);
            return;
        }
        Transfer(source,load,-1);
        _shipments.Add(new Shipment(owner,to,first,load[first],source.Position.X,source.Position.Y,
            _nextShipmentId++,Origin:from,Partner:target.Owner,Load:(int[])load.Clone()));
        if(owner==target.Owner) NotifyShipment(owner,"Груз направляется на ваш склад",Cue.Done);
        else
        {
            NotifyShipment(owner,$"Караван отправлен · {PartyName(target.Owner)} · {ListGoods(load)}",Cue.Done);
            NotifyShipment(target.Owner,$"{PartyName(owner)} отправляет вам {ListGoods(load)}",Cue.Done);
        }
    }
}
