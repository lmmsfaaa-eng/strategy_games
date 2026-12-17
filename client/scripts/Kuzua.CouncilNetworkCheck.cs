using System;
using System.Linq;
using System.Collections.Generic;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // Integration test only. A guest confirms what it actually received, before
    // and after tallying. The RPC never changes a vote or any match state.
    private HashSet<long>? _sealedViews, _openedViews;

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ConfirmCouncilView(bool disclosed)
    {
        if (_connectedSeats.TryGetValue(Multiplayer.GetRemoteSenderId(),out long seat))
            (disclosed ? _openedViews : _sealedViews)?.Add(seat);
    }

    private void VerifyCouncilNetwork()
    {
        static Project Deposit(long seat) => seat==5?Project.None:seat==4?Project.Guild:Project.Road;
        if(IsAuthority)
        {
            _sealedViews=new();
            _openedViews=new();
            foreach(var warehouse in _sites.Where(s=>s.Type==SiteType.Warehouse))
            {
                warehouse.Stock[1]=Charter.RoadStone;
                warehouse.Stock[2]=Charter.GuildBoards;
            }
            TickCouncil(Charter.FirstBallotSeconds);
        }
        int polls=0;
        bool sent=false,verified=false;
        void Failure(string why)
        {
            GD.PrintErr($"Council online failed for {LocalOwner}: {why}");
            GetTree().Quit(1);
        }
        void Poll()
        {
            if(++polls>170) { Failure($"timeout, sent={sent} verified={verified}"); return; }
            if(_council is {Voting:true,Round:1} c)
            {
                if(!sent)
                {
                    sent=true;
                    Send("contribute",1,(int)Deposit(LocalOwner),Vector2.Zero);
                }
                if(!IsAuthority && c.Votes.Where((v,i)=>i+1!=LocalOwner).Any(v=>v.Store!=-1 || v.Funded!=Project.None))
                { Failure("unsealed vote"); return; }
                if(!verified && Nations(c.Members).Length==5 && Nations(c.Members).All(s=>
                    (!IsAuthority && s!=LocalOwner || c.Votes[s-1].Funded==Deposit(s))))
                {
                    var depot=_sites.Single(s=>s.Owner==LocalOwner && s.Type==SiteType.Warehouse);
                    var good=LocalOwner==4 ? 2:1;
                    if(FreeStock(depot,good)!=(LocalOwner==5?Charter.RoadStone:0))
                    { Failure("private reserve"); return; }
                    verified=true;
                    if(!IsAuthority) RpcId(1,nameof(ConfirmCouncilView),false);
                }
                if(IsAuthority && verified && _sealedViews!.Count==4) TickCouncil(c.Left);
            }
            else if(_council is { Voting:false, Result:{ } result })
            {
                if(!verified || result.Winner!=Project.Road || !Nations(result.Members).All(s=>
                    result.Votes[s-1]==new Ballot(Deposit(s))) || ProjectPercent(Project.Road,LocalOwner)!=
                    (LocalOwner<=3?Charter.RoadSponsor:Charter.RoadPublic))
                { Failure("tally or reward mismatch"); return; }
                var mine=_sites.Single(s=>s.Owner==LocalOwner && s.Type==SiteType.Warehouse);
                if(mine.Stock[1]!=(LocalOwner<=3?0:Charter.RoadStone) || FreeStock(mine,2)!=Charter.GuildBoards)
                { Failure("wrong debit"); return; }
                if(!IsAuthority || _openedViews!.Count==4)
                {
                    GD.Print($"Council online seat={LocalOwner} private=True opened=True paid={LocalOwner<=3}");
                    if(!IsAuthority) RpcId(1,nameof(ConfirmCouncilView),true);
                    GetTree().CreateTimer(IsAuthority?.25:1.25).Timeout+=()=>GetTree().Quit(0);
                    return;
                }
            }
            GetTree().CreateTimer(.08).Timeout+=Poll;
        }
        Poll();
    }
}
