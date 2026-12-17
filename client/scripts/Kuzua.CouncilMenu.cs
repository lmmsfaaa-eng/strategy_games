using System;
using System.Linq;
using System.Collections.Generic;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private Button _councilButton = null!, _tradeButton = null!;
    private Control? _councilSheet;
    private Action<Council>? _redrawCouncil;
    private double _nextCouncilRefresh;

    private static string Minutes(double seconds)
    {
        int total = Math.Max(0,(int)Math.Ceiling(seconds));
        return $"{total/60:00}:{total%60:00}";
    }

    private void SetupCouncilUi(HBoxContainer row)
    {
        _councilButton=Ui.Btn("Совет",OpenCouncil,"Общие проекты, итоги и доставленные грузы");
        _councilButton.Hide();
        row.AddChild(_councilButton);
        _tradeButton=Ui.Btn("Караваны",TradeWindow,"Отправить груз и посмотреть историю поставок");
        row.AddChild(_tradeButton);
    }

    private void UpdateCouncilUi(double dt)
    {
        _nextCouncilRefresh-=dt;
        if(_nextCouncilRefresh>0) return;
        _nextCouncilRefresh=.18;
        int arriving=_shipments.Count(s=>s.Partner==LocalOwner && s.Owner!=LocalOwner && !s.Returning);
        _tradeButton.Text=arriving>0 ? $"Караваны · {arriving}" : "Караваны";
        _tradeButton.ThemeTypeVariation=arriving>0 ? "Primary" : "";
        _councilButton.Visible=_council!=null;
        if(_council is not { } c || !_hud.Visible) { CloseCouncil(); return; }
        var effect=c.Result?.Winner ?? Project.None;
        string label=c.Voting ? "Голосование" : effect==Project.None ? "Совет" :
            (effect==Project.Road?"Тракт":"Гильдия")+$" +{ProjectPercent(effect,LocalOwner)}%";
        _councilButton.Text=$"{label} · {Minutes(c.Left)}";
        _councilButton.ThemeTypeVariation=c.Voting ? "Primary" : "";
        _redrawCouncil?.Invoke(c);
    }

    private void CloseCouncil()
    {
        _redrawCouncil=null;
        if (_councilSheet==null) return;
        _councilSheet.Hide();
        _councilSheet.QueueFree();
        _councilSheet=null;
    }

    private void OpenCouncil()
    {
        if (_council is not { } current || _councilSheet!=null || !_hud.Visible) return;
        CloseJournal();
        ClearTargetMode();
        ResetMouseCamera();
        _drag=null;
        var shade=new ColorRect { Color=new Color(.025f,.061f,.06f,.68f) };
        _councilSheet=shade;
        AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center=new CenterContainer();
        shade.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var clock=Ui.Lbl("",20,Ui.Gold,true);
        var title=Ui.Lbl("",25,Ui.Text,true);
        var hint=Ui.Lbl("",15,Ui.Dim);
        var heading=Ui.H(14,title,Ui.Spacer(),clock,Ui.Btn("Закрыть",CloseCouncil,"Esc"));
        var refresh=new List<Action<Council>>();
        static Color Tone(Project p) => p==Project.Road ? Ui.Favor : p==Project.Guild ? Ui.Gold : Ui.Dim;
        static string Short(Project p) => p==Project.Road ? "Тракт" : p==Project.Guild ? "Гильдия" : "—";
        PanelContainer Plan(Project id)
        {
            bool road=id==Project.Road;
            var fee=Contribution(id);
            int common=road ? Charter.RoadPublic : Charter.GuildPublic;
            int own=road ? Charter.RoadSponsor : Charter.GuildSponsor;
            var cost=Ui.Lbl("",14,Ui.Text,true);
            var icon=new TextureRect { Texture=GoodsPicture(fee.Good),StretchMode=TextureRect.StretchModeEnum.KeepCentered };
            var header=Ui.H(6,Ui.Lbl(ProjectName(id),19,Tone(id),true),Ui.Spacer(),icon,cost);
            var detail=Ui.Lbl(road ? "Скорость караванов" : "Скорость производства в цехах",14,Ui.Dim);
            var more=Ui.H(14,Ui.Lbl($"Без взноса +{common}%",16),Ui.Lbl($"Со взносом +{own}%",16,Tone(id),true));
            void Change()
            {
                if(_council is not { Voting:true } live || !Member(live.Members,LocalOwner)) return;
                var me=live.Votes[LocalOwner-1];
                var choice=me.Funded==id ? Project.None : id;
                Send("contribute",live.Round,(int)choice,Vector2.Zero);
                _nextCouncilRefresh=0;
            }
            var buttons=Ui.Btn("Внести",Change);
            buttons.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            buttons.CustomMinimumSize=new Vector2(0,36);
            var verdict=Ui.Lbl("",14,Tone(id),true);
            var card=Ui.Card(Ui.V(8,header,detail,more,buttons,verdict),16,
                Ui.Col(road?0x183831:0x373629),Tone(id).Darkened(.47f));
            card.CustomMinimumSize=new Vector2(403,0);
            card.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            refresh.Add(c=>{
                bool voting=c.Voting && Member(c.Members,LocalOwner);
                var vote=voting?c.Votes[LocalOwner-1]:new Ballot();
                bool paid=vote.Funded==id;
                cost.Text=$"{Goods[fee.Good]} ×{fee.Count}";
                buttons.Visible=voting;
                verdict.Visible=!voting;
                if(voting)
                {
                    buttons.Disabled=!paid && ContributionStore(LocalOwner,id)<0;
                    buttons.Text=paid ? "Вернуть вклад" : buttons.Disabled ? "Не хватает" : "Внести тайно";
                    buttons.TooltipText=buttons.Disabled ? $"Нужно {fee.Count} ед. на одном складе без резерва" :
                        paid ? "Снять резерв и воздержаться" : "Зарезервировать до подсчёта. Предыдущий вклад вернётся.";
                    buttons.ThemeTypeVariation=paid ? "Primary" : "";
                }
                else if(c.Result is { } result)
                {
                    int count=result.Votes.Count(v=>v.Funded==id);
                    verdict.Text=result.Winner==id ? $"Принят · {count} голосов · вам +{ProjectPercent(id,LocalOwner)}%" :
                        $"Не принят · голосов {count}";
                }
                else verdict.Text=ContributionStore(LocalOwner,id)>=0 ? "Взнос уже есть на складе" : "Подготовьте взнос на одном складе";
            });
            return card;
        }
        var projects=Ui.H(14,Plan(Project.Road),Plan(Project.Guild));
        var explanation=Ui.Wrap("",824,14,Ui.Text);
        bool previous=false;
        var report=Ui.Lbl("",17,Ui.Gold,true);
        var switchRound=Ui.Btn("",()=>{ previous=!previous; _nextCouncilRefresh=0; },variation:"Flat");
        var table=Ui.V(5);
        Label Field(string text,int width,Color color,bool bold=false)
        {
            var l=Ui.Lbl(text,14,color,bold);
            l.CustomMinimumSize=new Vector2(width,0);
            l.TextOverrunBehavior=TextServer.OverrunBehavior.TrimEllipsis;
            return l;
        }
        var names=Field("Держава",204,Ui.Dim);
        var statements=Field("От вас · рейсы",148,Ui.Dim);
        var contributions=Field("Выбор",144,Ui.Dim);
        var path=Field("Путь с вами",142,Ui.Dim);
        var history=Field("Вам · рейсы",140,Ui.Dim);
        table.AddChild(Ui.H(9,names,statements,contributions,path,history));
        table.AddChild(new HSeparator());
        for(int i=1;i<=LobbyCapacity;i++)
        {
            long seat=i;
            var name=Field("",204,seat==LocalOwner?Ui.Gold:Ui.Text,true);
            var sent=Field("",148,Ui.Dim);
            var vote=Field("",144,Ui.Dim);
            var route=Field("",142,Ui.Favor);
            var received=Field("",132,Ui.Dim);
            var row=Ui.H(9,name,sent,vote,route,received);
            table.AddChild(row);
            refresh.Add(c=>{
                var result=(!c.Voting || previous)?c.Result:null;
                row.Visible=Member(result?.Members??c.Members,seat);
                if(!row.Visible) return;
                var ballot=(result?.Votes??c.Votes)[seat-1];
                name.Text=PartyName(seat)+(seat==LocalOwner && _neighbors==null?" · вы":"");
                name.TooltipText=name.Text;
                var link=Link(LocalOwner,seat);
                sent.Text=seat==LocalOwner ? "—" : link.Sent(LocalOwner).ToString();
                received.Text=seat==LocalOwner ? "—" : link.Sent(seat).ToString();
                bool hidden=c.Voting && result==null && seat!=LocalOwner;
                vote.Text=hidden?"Скрыто":ballot.Funded==Project.None && (result!=null || c.Voting)?"Без взноса":Short(ballot.Funded);
                vote.AddThemeColorOverride("font_color",hidden?Ui.Dim:Tone(ballot.Funded));
                route.Text=seat==LocalOwner?"—":$"+{RouteBoost(seat,LocalOwner)}%";
            });
        }
        var goal=Ui.Wrap("",824,15,Ui.Good);
        var bottom=Ui.H(10,Ui.Btn("Караваны",()=>{CloseCouncil();TradeWindow();}),
            Ui.Btn(_peer==null?"Журнал":"Переговоры",()=>{CloseCouncil();OpenJournal(true);}),Ui.Spacer(),
            Ui.Lbl("Личный выбор раскрывается при подсчёте",13,Ui.Dim));
        var panel=Ui.Panel(22,Ui.Col(0x142722),Ui.PanelEdge,13);
        panel.AddChild(Ui.V(10,heading,hint,projects,explanation,new HSeparator(),
            Ui.H(8,report,Ui.Spacer(),switchRound),table,goal,new HSeparator(),bottom));
        center.AddChild(panel);
        _redrawCouncil=c=>{
            if(!c.Voting) previous=false;
            int needed=Majority(c.Members);
            title.Text=c.Voting ? $"Общие проекты   ·   Раунд {c.Round}" : "Общие проекты";
            clock.Text=(c.Voting ? "До подсчёта   " : "До голосования   ")+Minutes(c.Left);
            hint.Text=$"Нужно {needed} из {Nations(c.Members).Length} взносов за один проект. Эффект длится {Minutes(Charter.TermSeconds)}.";
            explanation.Text=c.Voting ?
                "Договоритесь голосом или в чате. До подсчёта можно изменить или снять вклад. Списываются только взносы за победивший проект." :
                "Каждая держава может поддержать один проект. Без большинства все сохраняют ресурсы. Общая выгода достанется даже тем, кто не заплатил. Участники получат больше.";
            switchRound.Visible=c.Voting && c.Result!=null;
            switchRound.Text=previous?"К голосованию":"Прошлый раунд";
            report.Text=(!c.Voting || previous) && c.Result is { } r ? $"Итоги раунда {r.Round}"+(r.Winner==Project.None?"   ·   Нет большинства":"") :
                "Участники";
            foreach(var update in refresh) update(c);
            goal.Text=ScenarioStatus();
            goal.Visible=goal.Text.Length>0;
        };
        _redrawCouncil(current);
    }
}
