using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

namespace IH.Client;

public partial class Kuzua
{
    // Shape of the legacy save field. Old bonuses are ignored on load.
    private sealed record Industry(int Level, int Credit);
    private sealed record Offer(int Id, int From, int To, int Give, int Count, int Want, int Price, int[]? Outgoing=null,int[]? Incoming=null,bool Public=false,bool Toll=false);
    private static int[] SingleLoad(int good,int count)
    {
        var load=new int[Goods.Length];
        if (good>=0 && good<load.Length) load[good]=count;
        return load;
    }
    private static int[] GoodsOut(Offer deal)=>deal.Outgoing??SingleLoad(deal.Give,deal.Count);
    private static int[] GoodsIn(Offer deal)=>deal.Incoming??SingleLoad(deal.Want,deal.Price);
    private static int[] LoadOf(Shipment cart)=>cart.Load??SingleLoad(cart.Good,cart.Amount);
    private static int[] Held(Shipment cart)=>cart.Reserve??SingleLoad(cart.Want,cart.Price);
    private static bool ValidLoad(int[]? load)=>load!=null && load.Length==Goods.Length && load.All(v=>v>=0 && v<=MaxCargo);
    private static string ListGoods(int[] load)=>string.Join(", ",load.Select((n,i)=>n>0?$"{Goods[i]} ×{n}":null).Where(x=>x!=null));
    private bool HasGoods(Site site,int[] load)=>!load.Where((n,i)=>n>FreeStock(site,i)).Any();
    private static void Transfer(Site site,int[] load,int direction)
    {
        for(int i=0;i<load.Length;i++) site.Stock[i]+=direction*load[i];
    }
    private bool HasMarket(long owner)=>_sites.Any(s=>s.Ready && s.Owner==owner && s.Type==SiteType.Market);
    private readonly List<Offer> _offers = new();
    private int _offerId;
    private Dictionary<int,int> _marketGoods = new();

    private int FreeStock(Site site, int good)
    {
        if (site.Type != SiteType.Warehouse) return site.Stock[good];
        int reserved = 0;
        foreach (var cargo in _shipments)
            if (cargo.Origin >= 0 && !cargo.Returning && _sites[cargo.Target] == site)
                reserved += cargo.Reserve?[good]??(cargo.Want==good?cargo.Price:0);
        return Math.Max(0,site.Stock[good] - reserved);
    }

    private static int StockMask(Site site)
    {
        int mask = 0;
        for (int i=0;i<Goods.Length;i++) if (site.Stock[i]>0) mask |= 1<<i;
        return mask;
    }

    private bool MarketOrder(long owner,string order,int a,int b,Vector2 goods,int count,int price,int[]? basket=null)
    {
        bool proposal = order is "offer" or "basket" or "listing" or "toll";
        if (!proposal && order is not ("accept" or "decline" or "deceive" or "withdraw")) return false;
        Offer deal;
        if (proposal)
        {
            int[]? outgoing=null,incoming=null;
            if (order is "basket" or "listing" or "toll")
            {
                if (basket==null || basket.Length!=2*Goods.Length) return true;
                outgoing=basket[..Goods.Length];
                incoming=basket[Goods.Length..];
                if (!ValidLoad(outgoing) || !ValidLoad(incoming) || outgoing.Sum()==0 ||
                    outgoing.Where((n,i)=>n>0 && incoming[i]>0).Any()) return true;
                int left=Array.FindIndex(outgoing,n=>n>0), right=Array.FindIndex(incoming,n=>n>0);
                if (right<0) right=(left+1)%Goods.Length;
                goods=new Vector2(left,right);
                count=outgoing[left]; price=incoming[right];
            }
            if(order is "listing" or "toll") b=a;
            if (a<0 || b<0 || a>=_sites.Count || b>=_sites.Count || _sites[a].Owner!=owner ||
                !goods.IsFinite() || goods.X<0 || goods.X>=Goods.Length || goods.Y<0 || goods.Y>=Goods.Length ||
                count<1 || count>MaxCargo || (_peer!=null && SiteIntel(owner,b)==null)) return true;
            int give=(int)goods.X, want=(int)goods.Y;
            if (give==want || _offers.Any(o=>o.From==a && o.To==b)) {
                NotifyShipment(owner,"Выберите разные товары и дождитесь ответа на прошлую заявку",Cue.Blocked);
                return true;
            }
            deal = new Offer(++_offerId,a,b,give,count,want,price,outgoing,incoming,order is "listing" or "toll",order=="toll");
        }
        else
        {
            var pending = _offers.Find(o => o.Id==a);
            if (pending==null) return true;
            deal=pending;
            if (order=="withdraw") {
                if (_sites[deal.From].Owner==owner) _offers.Remove(deal);
                return true;
            }
            if(deal.Public)
            {
                if(order!="accept" || b<0 || b>=_sites.Count || _sites[b].Owner!=owner ||
                    owner==_sites[deal.From].Owner ||
                    _peer!=null && SiteIntel(owner,deal.From)==null) return true;
                deal=deal with {To=b};
            }
            else if (_sites[deal.To].Owner!=owner) return true;
        }
        var source=_sites[deal.From];
        var target=_sites[deal.To];
        if(proposal && deal.Public)
        {
            if(!source.Ready || source.Type!=SiteType.Warehouse || !HasMarket(owner) ||
                deal.Price<=0 || _offers.Count>=80) return true;
            if(deal.Toll ? !ValidToll(deal,owner) : !HasGoods(source,GoodsOut(deal)))
            {
                NotifyShipment(owner,deal.Toll?"Нужен действующий цех, один готовый товар и достаточная оплата сырьём":"Недостаточно свободного груза",Cue.Blocked);
                return true;
            }
            _offers.Add(deal);
            NotifyShipment(owner,"Объявление опубликовано",Cue.Done);
            return true;
        }
        if(deal.Toll)
        {
            var inputs=GoodsIn(deal);
            if(!source.Ready || !target.Ready || target.Type!=SiteType.Warehouse ||
                !HasMarket(owner) || !HasMarket(source.Owner) || !ValidToll(deal,source.Owner) ||
                !HasGoods(target,inputs) || _shipments.Count>=80)
            {
                NotifyShipment(owner,"Заказ недоступен или на складе не хватает сырья",Cue.Blocked);
                return true;
            }
            Transfer(target,inputs,-1);
            _offers.RemoveAll(item=>item.Id==deal.Id);
            _shipments.Add(new Shipment(owner,deal.From,deal.Want,deal.Price,target.Position.X,target.Position.Y,
                _nextShipmentId++,Origin:deal.To,Want:deal.Give,Partner:source.Owner,Load:inputs,
                TollGood:deal.Give,TollCount:deal.Count));
            NotifyShipment(owner,"Сырьё выехало на переработку",Cue.Done);
            NotifyShipment(source.Owner,"Заказ на переработку принят",Cue.Done);
            return true;
        }
        if(proposal && order=="basket" && source.Owner==target.Owner)
        {
            var load=GoodsOut(deal);
            if(source==target || !source.Ready || !target.Ready ||
                source.Type!=SiteType.Warehouse || target.Type!=SiteType.Warehouse ||
                GoodsIn(deal).Any(n=>n>0) || !HasGoods(source,load) || _shipments.Count>=80)
            {
                NotifyShipment(owner,"Для перевозки нужны два своих склада и свободный груз",Cue.Blocked);
                return true;
            }
            Transfer(source,load,-1);
            _shipments.Add(new Shipment(owner,deal.To,deal.Give,deal.Count,source.Position.X,source.Position.Y,
                _nextShipmentId++,Origin:deal.From,Want:deal.Want,Partner:owner,Load:load,Gift:true));
            NotifyShipment(owner,"Перевозка между складами началась",Cue.Done);
            return true;
        }
        if (order=="decline") {
            _offers.Remove(deal);
            NotifyShipment(source.Owner,$"{PartyName(owner)} отклонил обмен");
            return true;
        }
        if (source.Owner==target.Owner || source.Type!=SiteType.Warehouse || target.Type!=SiteType.Warehouse ||
            !source.Ready || !target.Ready || !HasGoods(source,GoodsOut(deal))) {
            _offers.Remove(deal);
            NotifyShipment(owner,"Склад недоступен или груз уже потрачен",Cue.Blocked);
            return true;
        }
        if (!HasMarket(source.Owner) || !HasMarket(target.Owner))
        {
            NotifyShipment(owner,"Оба игрока должны построить рынок",Cue.Blocked);
            return true;
        }
        var outgoingLoad=GoodsOut(deal);
        var request=GoodsIn(deal);
        bool gift=request.Sum()==0;
        if (proposal && !gift)
        {
            if (deal.Price<1 || deal.Price>MaxCargo || _offers.Count>=80) {
                NotifyShipment(owner,"Заявка недоступна. Обновите рынок",Cue.Blocked);
                return true;
            }
            _offers.Add(deal);
            NotifyShipment(target.Owner,$"Рынок · {PartyName(owner)} предлагает {ListGoods(outgoingLoad)} за {ListGoods(request)}",Cue.Done);
            NotifyShipment(owner,"Предложение отправлено");
            return true;
        }
        if (_shipments.Count>=80 || (order=="accept" && !HasGoods(target,request))) {
            NotifyShipment(owner,"Недостаточно свободного товара или мест для каравана",Cue.Blocked);
            return true;
        }
        _offers.RemoveAll(item=>item.Id==deal.Id);
        Transfer(source,outgoingLoad,-1);
        _shipments.Add(new Shipment(source.Owner,deal.To,deal.Give,deal.Count,source.Position.X,source.Position.Y,
            _nextShipmentId++,Origin:deal.From,Want:deal.Want,Price:order=="accept"?deal.Price:0,Partner:target.Owner,Load:outgoingLoad,Reserve:order=="accept"?request:null,Gift:gift));
        if (gift) { NotifyShipment(owner,"Подарок отправлен",Cue.Done); return true; }
        NotifyShipment(source.Owner,"Обмен согласован · караван выехал",Cue.Done);
        NotifyShipment(owner,order=="accept"?"Встречный груз в резерве":"Караван вернётся пустым");
        return true;
    }

    private const int MaxCargo = 1000000;

    private bool ValidToll(Offer deal,long owner)
    {
        var supplies=GoodsIn(deal);
        if(deal.Count>Capacity || GoodsOut(deal).Count(n=>n>0)!=1) return false;
        return _sites.Any(site=>site.Owner==owner && site.Ready &&
            Recipes.TryGetValue(site.Type,out var recipe) && recipe.Output==deal.Give &&
            recipe.Input.All(input=>supplies[input.Good]>=input.Count*deal.Count));
    }
}
