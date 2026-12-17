using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace IH.Client;

public partial class Kuzua
{
    // Voluntary deliveries only. Immutable arrays are replaced on arrival,
    // so a snapshot never observes a half-updated pair of ledgers.
    private sealed record TradeLink(int A,int B,long[] SentA,long[] SentB,int TripsA=0,int TripsB=0,
        int Level=0,int Raids=0)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public int Trips => TripsA+TripsB;
        public int Sent(long owner)=>owner==A?TripsA:TripsB;
        public long[] Delivered(long owner)=>owner==A?SentA:SentB;
        public bool Includes(long seat)=>A==seat || B==seat;
    }

    private readonly List<TradeLink> _links=new();
    private TradeLink Link(long first,long second)
    {
        int a=(int)Math.Min(first,second),b=(int)Math.Max(first,second);
        return _links.Find(l=>l.A==a && l.B==b)??new TradeLink(a,b,new long[Goods.Length],new long[Goods.Length]);
    }

    private void KeepLink(TradeLink link)
    {
        int index=_links.FindIndex(l=>l.A==link.A && l.B==link.B);
        if(index<0) _links.Add(link);
        else _links[index]=link;
    }

    private static bool BetweenNations(Shipment cart)=>cart.Origin>=0 && cart.Partner>0 && cart.Partner!=cart.Owner;

    private static int CargoWeight(int g)=>(GoodsId)g switch
    {
        GoodsId.Logs or GoodsId.Stone or GoodsId.Iron or GoodsId.Nickel or GoodsId.Coal=>1,
        GoodsId.Boards or GoodsId.Bricks or GoodsId.Charcoal=>2,
        _=>4
    };

    // Cancel opposite flows of the same commodity before scoring. Moving
    // the same pile back and forth or splitting a wagon cannot level a road.
    private static (long Out,long In) RouteProgress(TradeLink link,long seat)
    {
        long outgoing=0,incoming=0;
        for(int i=0;i<Goods.Length;i++)
        {
            long delta=(link.SentA[i]-link.SentB[i])*CargoWeight(i);
            if(delta>0) outgoing+=delta;
            else incoming-=delta;
        }
        return seat==link.A?(outgoing,incoming):(incoming,outgoing);
    }

    private void RegisterAmbush(Shipment cart)
    {
        if(!BetweenNations(cart)) return;
        var link=Link(cart.Owner,cart.Partner);
        KeepLink(link with {Raids=link.Raids+1});
    }

    private void RegisterDelivery(Shipment cart)
    {
        if(!BetweenNations(cart) || cart.Returning || cart.Amount==0) return;
        var old=Link(cart.Owner,cart.Partner);
        var totals=(long[])old.Delivered(cart.Owner).Clone();
        var load=LoadOf(cart);
        if(_neighbors is { } game && cart.Partner<=5 && IsComputer(cart.Partner))
        {
            int id=(int)cart.Partner-1;
            var component=FirstIndustry(id+1)==SiteType.Toolworks?GoodsId.Alloy:GoodsId.Tools;
            if(load[(int)component]>0)
                game.Players[id]=game.Players[id] with {LastComponent=(int)game.Clock};
        }
        for(int i=0;i<load.Length;i++) totals[i]+=load[i];
        var link=cart.Owner==old.A ? old with {SentA=totals,TripsA=old.TripsA+1} :
            old with {SentB=totals,TripsB=old.TripsB+1};
        var (sent,received)=RouteProgress(link,cart.Owner);
        int level=Math.Max(old.Level,(int)Math.Min(Charter.RouteMax,Math.Min(sent,received)/Charter.MinBasket));
        KeepLink(link with {Level=level});
        if(level==old.Level) return;
        foreach(long seat in new[]{cart.Owner,cart.Partner})
        {
            long other=seat==cart.Owner ? cart.Partner:cart.Owner;
            NotifyShipment(seat,$"Путь с {PartyName(other)} · скорость караванов +{level*Charter.RouteStep}%",Cue.Done);
        }
    }

    private int RouteBoost(long owner,long other)=>
        _links.Count==0 || owner<=0 || other<=0 || owner==other?0:
        (_links.Find(l=>l.Includes(owner) && l.Includes(other))?.Level??0)*Charter.RouteStep;

    private float CartSpeed(Shipment cart,Worker[] escorts)
    {
        int extra=cart.Origin>=0 ? ProjectPercent(Project.Road,cart.Owner):0;
        if(BetweenNations(cart)) extra+=RouteBoost(cart.Owner,cart.Partner);
        float speed=CaravanSpeed*(1+extra*.01f);
        foreach(var guard in escorts)
            if(!guard.Aboard) speed=Math.Min(speed,Units[guard.Job].Speed*.95f);
        return speed;
    }

    private TradeLink[] LinkView(long peer)=>_links.Where(l=>l.Includes(peer)).ToArray();

    private static void ValidateLinks(TradeLink[]? data)
    {
        if(data==null) return;
        static bool Invalid(long[]? items)=>items==null || items.Length!=Goods.Length ||
            items.Any(n=>n is <0 or >10_000_000_000_000);
        if(data.Length>LobbyCapacity*(LobbyCapacity-1)/2 ||
            data.Any(l=>l==null || l.A<1 || l.B>LobbyCapacity || l.B<=l.A || l.Level<0 || l.Level>Charter.RouteMax ||
                Invalid(l.SentA) || Invalid(l.SentB) || l.TripsA is <0 or >10_000_000 ||
                l.TripsB is <0 or >10_000_000 || l.Raids is <0 or >10_000_000) ||
            data.Select(l=>(l.A,l.B)).Distinct().Count()!=data.Length)
            throw new InvalidDataException("Повреждена история перевозок");
    }
}
