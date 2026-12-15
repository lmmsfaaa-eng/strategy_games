using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private float _orbit;
    private HBoxContainer _infrastructure=null!;
    private Button _useBuilding=null!, _resumeCart=null!, _recallCart=null!;
    private static int YardSize(Site site)=>180+site.Yard*100;
    private static int Room(Site site,int g)=>Math.Max(0,site.Type==SiteType.Warehouse && site.Ready
        ? YardSize(site)-site.Stock.Sum() : Capacity-site.Stock[g]);

    private static readonly CargoNeed[] OreExpansion =
        {Need(GoodsId.Boards,8),Need(GoodsId.Stone,6),Need(GoodsId.Tools,2)};

    private Site? MineExpansionDepot(long owner,Site mine)
    {
        if(!OreMine(mine.Type) || !mine.Ready || mine.Remaining<=0 || mine.Yard>0 || BaseStage(owner)<2)
            return null;
        return _sites.Where(site=>site.Type==SiteType.Warehouse && site.Ready && site.Owner==owner &&
                Gap(site.Position,mine.Position)<=225 &&
                OreExpansion.All(input=>FreeStock(site,input.Good)>=input.Count))
            .MinBy(site=>GapSquared(site.Position,mine.Position));
    }

    private string DepositInfo(Site site)
    {
        if (site.Remaining==0) return "Участок исчерпан";
        double rate=0;
        foreach(var worker in _workers.Where(w=>w.Source==site && w.Destination!=null && w.Health>0))
            rate+=1/(GatherSeconds(site)+2*Gap(site.Position,worker.Destination!.Position)/(112*TravelSpeed(site.Position)));
        if(OreMine(site.Type)) rate=Math.Min(rate,OreSlots(site)/OreSlotSeconds);
        string capacity=OreMine(site.Type)?$" · до {OreSlots(site)*60/OreSlotSeconds:F1} ед./мин":"";
        return $"Осталось {site.Remaining}{capacity} · "+(rate==0?"нет добычи":$"примерно {Math.Ceiling(site.Remaining/rate)} с до истощения");
    }

    private Control InfrastructureButtons()
    {
        _useBuilding=Ui.Btn("",()=>{
            if (_selectedSite is not {} s) return;
            if(s.Type==SiteType.Market) TradeWindow();
            else Send(s.Type==SiteType.Gate?"toggleGate":s.Type==SiteType.Assembly?"toggleAssembly":
                OreMine(s.Type)?"expandMine":"expandYard",_sites.IndexOf(s),0,Vector2.Zero);
        });
        _resumeCart=Ui.Btn("Продолжить",()=>Send("resumeCart",_selectedShipment,0,Vector2.Zero));
        _recallCart=Ui.Btn("Вернуть груз",()=>Send("recallCart",_selectedShipment,0,Vector2.Zero));
        _infrastructure=Ui.H(5,_useBuilding,_resumeCart,_recallCart);
        _infrastructure.Hide();
        return _infrastructure;
    }

    private void RefreshInfrastructure()
    {
        var s=_selectedSite;
        bool mine=s!=null && s.Ready && s.Remaining>0 && s.Yard==0 && OreMine(s.Type) &&
            LocalKnowledge(s)==SiteKnowledge.Seen;
        _useBuilding.Visible=mine || s!=null && s.Ready && s.Owner==LocalOwner &&
            (s.Type is SiteType.Gate or SiteType.Market or SiteType.Assembly || s.Type==SiteType.Warehouse && s.Yard<3);
        _useBuilding.Disabled=mine && MineExpansionDepot(LocalOwner,s!)==null;
        _useBuilding.TooltipText=mine?"Город и свой склад в пределах 225 ед. · "+Price(OreExpansion):"";
        if(_useBuilding.Visible) _useBuilding.Text=s!.Type switch {
            SiteType.Gate=>s.Open?"Закрыть ворота":"Открыть ворота",
            SiteType.Market=>"Открыть рынок",
            SiteType.Assembly=>s.Filter==(int)GoodsId.MachineParts?"Вернуть штатную сборку":"Сборка без двигателя",
            SiteType.IronMine or SiteType.CoalMine or SiteType.NickelMine=>"Расширить рудник +50%",
            _=>"Расширить двор +100 · 8 досок и 6 камня"
        };
        var cart=InspectedCaravan;
        _resumeCart.Visible=cart is {Origin:>=0} && cart.Owner==LocalOwner;
        _recallCart.Visible=_resumeCart.Visible && !cart!.Returning;
        _infrastructure.Visible=_useBuilding.Visible || _resumeCart.Visible;
    }

    private bool InfrastructureOrder(long owner,string order,int id,Vector2 point)
    {
        if(order=="expandMine")
        {
            if(id<0 || id>=_sites.Count || (_peer!=null && !Observes(owner,_sites[id].Position))) return true;
            var mine=_sites[id];
            if(MineExpansionDepot(owner,mine) is not { } depot)
            {
                NotifyShipment(owner,"Нужен город и материалы на своём складе рядом с рудником",Cue.Blocked);
                return true;
            }
            foreach(var input in OreExpansion) depot.Stock[input.Good]-=input.Count;
            mine.Yard=1;
            NotifyShipment(owner,"Рудник расширен · мощность +50%",Cue.Build);
            return true;
        }
        if(order is "toggleGate" or "expandYard" or "toggleAssembly")
        {
            if(id<0 || id>=_sites.Count) return true;
            var site=_sites[id];
            if(site.Owner!=owner || !site.Ready) return true;
            if(order=="toggleAssembly" && site.Type==SiteType.Assembly)
            {
                site.Filter=site.Filter==(int)GoodsId.MachineParts ? (int)GoodsId.Boards : (int)GoodsId.MachineParts;
                site.Progress=0;
            }
            if(order=="toggleGate" && site.Type==SiteType.Gate) site.Open=!site.Open;
            if(order=="expandYard" && site.Type==SiteType.Warehouse && site.Yard<3)
            {
                if (FreeStock(site,2)<8 || FreeStock(site,1)<6) NotifyShipment(owner,"Нужно 8 досок и 6 камня на этом складе",Cue.Blocked);
                else {site.Stock[2]-=8;site.Stock[1]-=6;site.Yard++;}
            }
            return true;
        }
        if (order is not ("resumeCart" or "recallCart" or "via")) return false;
        int index=_shipments.FindIndex(s=>s.Id==id && s.Origin>=0 && s.Owner==owner);
        if(index<0 || !point.IsFinite() || !new Rect2(Vector2.Zero,MapSize).HasPoint(point)) return true;
        var old=_shipments[index];
        if(old.Processing && order!="recallCart") return true;
        if(old.Returning && order=="recallCart") return true;
        var next=old with { Waiting=false,Via=order=="via"?Point.From(point):null };
        if(order=="recallCart")
        {
            next=next with { Target=old.Origin,Returning=true,Reserve=null,Price=0,Processing=false };
            NotifyShipment(old.Partner,"Партнёр отозвал караван. Резерв снят.");
        }
        ReplaceCart(index,next);
        return true;
    }
    private void ReplaceCart(int index,Shipment next)
    {
        var old=_shipments[index];
        _shipments[index]=next;
        foreach(var w in _workers.Where(w=>w.Escort==old)) w.Escort=next;
        for(int i=0;i<_raidTargets.Count;i++)
            if(_raidTargets[i].Target==old) _raidTargets[i]=(_raidTargets[i].Worker,next);
    }

    private const float WarehouseRadius = 72;
    private static float Footprint(Site s)=>s.Type switch {
        SiteType.Gate or SiteType.Wall=>18,
        SiteType.Warehouse=>WarehouseRadius,
        SiteType.Forest=>s.Remaining>0?32:0,
        SiteType.Tunnel=>0,
        _=>ExtractedGood(s.Type)>=0?0:35
    };
}
