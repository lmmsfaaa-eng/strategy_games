using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private sealed record CouncilRules(int FirstBallotSeconds, int VoteSeconds, int TermSeconds,
        int RoadStone, int RoadPublic, int RoadSponsor, int GuildBoards, int GuildPublic,
        int GuildSponsor, int RouteStep, int RouteMax, int MinBasket);
    private static readonly CouncilRules Charter = ReadCouncilRules();

    private static CouncilRules ReadCouncilRules()
    {
        using var file = typeof(Kuzua).Assembly.GetManifestResourceStream("Kuzua.Council")
            ?? throw new InvalidDataException("Нет правил совета");
        return JsonSerializer.Deserialize<CouncilRules>(file) ?? throw new InvalidDataException("Ошибка правил совета");
    }

    private enum Project { None, Road, Guild }
    private sealed record Ballot(Project Funded = Project.None, int Store = -1);
    private sealed record AssemblyResult(int Round, int Members, Project Winner, Ballot[] Votes);
    private sealed record Council(int Round, int Members, bool Voting, double Left, Ballot[] Votes, AssemblyResult? Result);
    private static Ballot[] BlankVotes() => Enumerable.Range(0,LobbyCapacity).Select(_=>new Ballot()).ToArray();
    private Council? _council;
    private static int SeatBit(long seat) => seat is >=1 and <=LobbyCapacity ? 1<<((int)seat-1) : 0;
    private static bool Member(int mask,long seat) => (mask & SeatBit(seat)) != 0;
    private static int Majority(int members) => System.Numerics.BitOperations.PopCount((uint)members)/2+1;
    private static long[] Nations(int members) => Enumerable.Range(1,LobbyCapacity).Where(s=>Member(members,s)).Select(s=>(long)s).ToArray();
    private int CouncilMembers()
    {
        int mask = 0;
        foreach (var site in _sites)
            if (site is {Type:SiteType.Warehouse, Ready:true}) mask |= SeatBit(site.Owner);
        return mask;
    }

    private static string ProjectName(Project id) => id switch
    {
        Project.Road => "Торговый тракт", Project.Guild => "Гильдия мастеров", _ => "Без взноса"
    };
    private static CargoNeed Contribution(Project id) => id switch
    {
        Project.Road => Need(GoodsId.Stone,Charter.RoadStone),
        Project.Guild => Need(GoodsId.Boards,Charter.GuildBoards),
        _ => new CargoNeed(-1,0)
    };

    private int CouncilReserve(Site store,int good)
    {
        if (_council is not {Voting:true} c || !Member(c.Members,store.Owner)) return 0;
        var vote=c.Votes[store.Owner-1];
        if (vote.Store<0 || vote.Store>=_sites.Count || _sites[vote.Store]!=store) return 0;
        var item=Contribution(vote.Funded);
        return good==item.Good ? item.Count : 0;
    }

    private int ContributionStore(long owner,Project id)
    {
        var cost=Contribution(id);
        int best=-1, supply=cost.Count-1;
        for(int i=0;i<_sites.Count;i++)
        {
            var store=_sites[i];
            if(store.Owner!=owner || store.Type!=SiteType.Warehouse || !store.Ready) continue;
            int available=FreeStock(store,cost.Good)+CouncilReserve(store,cost.Good);
            if(available>supply) { best=i; supply=available; }
        }
        return best;
    }

    // A contribution reserves only the player's own goods. Negotiations are verbal.
    private void Vote(long seat,int round,Project id)
    {
        if (_council is not {Voting:true} c || c.Round!=round || !Member(c.Members,seat) || !Enum.IsDefined(id)) return;
        var old=c.Votes[seat-1];
        int depot=id==Project.None ? -1 : ContributionStore(seat,id);
        if(id!=Project.None && depot==-1)
        {
            var fee=Contribution(id);
            NotifyShipment(seat,$"На одном складе нужно {Goods[fee.Good]} ×{fee.Count} без резерва",Cue.Blocked);
            return;
        }
        c.Votes[seat-1]=old with { Funded=id,Store=depot };
    }

    private void ReleaseContribution(Site site)
    {
        if (_council is not {Voting:true} c || site.Type!=SiteType.Warehouse || !Member(c.Members,site.Owner)) return;
        var old=c.Votes[site.Owner-1];
        if(old.Store<0 || _sites[old.Store]!=site) return;
        c.Votes[site.Owner-1]=old with {Store=-1,Funded=Project.None};
        NotifyShipment(site.Owner,"Склад разрушен. Для участия в проекте внесите вклад заново.",Cue.Blocked);
    }

    private void StartCouncil()
    {
        int mask=CouncilMembers();
        if (Nations(mask).Length<3 || _council!=null) return;
        _council=new Council(0,mask,false,Charter.FirstBallotSeconds,BlankVotes(),null);
    }

    private void TickCouncil(double dt)
    {
        if(_council is not { } c) return;
        double left=c.Left-dt;
        if(left>.000001) { _council=c with {Left=left}; return; }
        if (!c.Voting)
        {
            int mask=CouncilMembers();
            if(Nations(mask).Length<3)
            {
                _council=c with {Left=30,Members=mask,Result=null};
                return;
            }
            _council=new Council(c.Round+1,mask,true,Charter.VoteSeconds,BlankVotes(),c.Result);
            foreach(long seat in Nations(mask))
                NotifyShipment(seat,$"Общие проекты · на вклад {Charter.VoteSeconds} с. Нужно участников — {Majority(mask)}.",Cue.Done);
            return;
        }

        foreach(long seat in Nations(c.Members))
        {
            var ballot=c.Votes[seat-1];
            if(ballot.Store<0) continue;
            var fee=Contribution(ballot.Funded);
            var store=_sites[ballot.Store];
            if(!store.Ready || store.Stock[fee.Good]<fee.Count)
                c.Votes[seat-1]=ballot with {Funded=Project.None,Store=-1};
        }
        var threshold=Majority(c.Members);
        Project winner = c.Votes.Count(v=>v.Funded==Project.Road)>=threshold ? Project.Road :
            c.Votes.Count(v=>v.Funded==Project.Guild)>=threshold ? Project.Guild : Project.None;
        if(winner!=Project.None)
        {
            var fee=Contribution(winner);
            foreach(var vote in c.Votes.Where(v=>v.Funded==winner)) _sites[vote.Store].Stock[fee.Good]-=fee.Count;
        }
        var result=new AssemblyResult(c.Round,c.Members,winner,c.Votes.Select(v=>v with {Store=-1}).ToArray());
        _council=new Council(c.Round,c.Members,false,Charter.TermSeconds,BlankVotes(),result);
        foreach(long seat in Nations(c.Members))
        {
            string receipt = winner==Project.None ? "Нет большинства · все резервы сняты" :
                $"{ProjectName(winner)} · ваш бонус +{ProjectPercent(winner,seat)}% на {Charter.TermSeconds} с";
            NotifyShipment(seat,"Общие проекты · "+receipt,Cue.Delivery);
        }
    }

    private int ProjectPercent(Project id,long seat)
    {
        if (_council is not {Voting:false,Result:{ } result} || id==Project.None ||
            result.Winner!=id || !Member(result.Members,seat)) return 0;
        bool paid=result.Votes[seat-1].Funded==id;
        return id==Project.Road ? paid ? Charter.RoadSponsor : Charter.RoadPublic
            : paid ? Charter.GuildSponsor : Charter.GuildPublic;
    }

    private double ShopSpeed(long seat,SiteType type) =>
        (1+ProjectPercent(Project.Guild,seat)*.01)*MetalRate(seat,type);

    // Live game packets contain only the recipient's private deposit. Revealed
    // results have no warehouse indices. No vote counts leak during deliberation.
    private Council? CouncilView(long peer) => _council is not { } c ? null :
        c with {Votes=c.Votes.Select((v,i)=>i+1==peer?v:new Ballot()).ToArray()};

    private static void ValidateCouncil(Council? c,SavedSite[] sites)
    {
        if(c==null) return;
        const int limit=1<<LobbyCapacity;
        if(c.Round<0 || c.Members<0 || c.Members>=limit || !double.IsFinite(c.Left) || c.Left<0 ||
            c.Left>Math.Max(Charter.TermSeconds,Math.Max(Charter.FirstBallotSeconds,Charter.VoteSeconds)) ||
            c.Voting && (c.Round<1 || Nations(c.Members).Length<3) ||
            c.Votes is not {Length:LobbyCapacity} || c.Votes.Any(v=>!Valid(v)) ||
            c.Result is { } r && (r.Members<1 || r.Members>=limit || !Enum.IsDefined(r.Winner) ||
            r.Round!=(c.Voting?c.Round-1:c.Round) || r.Votes is not {Length:LobbyCapacity} ||
            r.Votes.Any(v=>!Valid(v) || v.Store!=-1)))
            throw new InvalidDataException("Повреждены данные совета");
        for(int i=0;i<c.Votes.Length;i++)
        {
            var v=c.Votes[i];
            if ((!c.Voting || !Member(c.Members,i+1)) && v!=new Ballot() ||
                (v.Funded==Project.None ? v.Store!=-1 :
                 v.Store<0 || v.Store>=sites.Length || sites[v.Store].Owner!=i+1 ||
                 sites[v.Store] is not {Ready:true,Type:SiteType.Warehouse} ||
                 sites[v.Store].Stock[Contribution(v.Funded).Good]<Contribution(v.Funded).Count))
                throw new InvalidDataException("Повреждён резерв совета");
        }
        if(c.Result is { } result)
        {
            int threshold=Majority(result.Members);
            Project expected=result.Votes.Count(v=>v.Funded==Project.Road)>=threshold?Project.Road:
                result.Votes.Count(v=>v.Funded==Project.Guild)>=threshold?Project.Guild:Project.None;
            if(result.Round<1 || expected!=result.Winner || Nations(result.Members).Length<3 ||
                result.Votes.Where((v,i)=>!Member(result.Members,i+1) && v!=new Ballot()).Any())
                throw new InvalidDataException("Недействительные итоги совета");
        }
        static bool Valid(Ballot? v) => v!=null && Enum.IsDefined(v.Funded);
    }
}
