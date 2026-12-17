using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void TradeWindow()
    {
        if(_lobbyWaiting || AwaitingWorld || GetChildren().OfType<AcceptDialog>().Any(d=>d.Visible)) return;
        var stores=_sites.Select((site,id)=>(site,id)).Where(x=>
            IsAuthority ? SiteIntel(LocalOwner,x.id) is { Type:(int)SiteType.Warehouse,Ready:true }
            : x.site.Ready && x.site.Type==SiteType.Warehouse && LocalKnowledge(x.site)!=SiteKnowledge.Hidden).ToArray();
        var mine=stores.Where(x=>x.site.Owner==LocalOwner).ToArray();
        if(mine.Length==0) { _network.Text="Нужен действующий склад"; return; }
        ResetMouseCamera();
        ClearTargetMode();
        _drag=null;
        var dialog=new AcceptDialog { Title="Караваны",OkButtonText="Закрыть" };
        var timer=new Timer {WaitTime=.55};
        void Close()
        {
            if(dialog.IsQueuedForDeletion()) return;
            timer.Stop();
            dialog.Hide();
            dialog.QueueFree();
        }
        dialog.Canceled+=Close;
        dialog.Confirmed+=Close;
        var from=new OptionButton();
        var to=new OptionButton();
        foreach(var (site,id) in mine)
            from.AddItem($"Склад · {site.Position.X:0}, {site.Position.Y:0}",id);
        foreach(var (site,id) in stores.Where(x=>x.site.Owner!=LocalOwner))
            to.AddItem(PartyName(site.Owner)+(LocalKnowledge(site)==SiteKnowledge.TradePost ?
                "" : $" · {site.Position.X:0}, {site.Position.Y:0}"),id);
        if(mine.Length>1)
            foreach(var (site,id) in mine)
                to.AddItem($"Свой склад · {site.Position.X:0}, {site.Position.Y:0}",id);
        if(to.ItemCount==0) { to.AddItem("Нет других складов"); to.Disabled=true; }

        static Label Cell(string text,int width,Color color)
        {
            var label=Ui.Lbl(text,14,color,true);
            label.CustomMinimumSize=new Vector2(width,0);
            label.HorizontalAlignment=HorizontalAlignment.Right;
            return label;
        }
        static Label Title(string name)
        {
            var label=Ui.Lbl(name,15,Ui.Text);
            label.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            label.TextOverrunBehavior=TextServer.OverrunBehavior.TrimEllipsis;
            label.TooltipText=name;
            return label;
        }
        TextureRect Icon(int good)=>new() {Texture=GoodsPicture(good),StretchMode=TextureRect.StretchModeEnum.KeepCentered};
        var left=Ui.V(4);
        var right=Ui.V(4);
        Control Column(string heading,OptionButton selector,VBoxContainer rows,HBoxContainer columns)
        {
            var list=new ScrollContainer { HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,
                SizeFlagsVertical=SizeFlags.ExpandFill,CustomMinimumSize=new Vector2(0,156) };
            rows.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            list.AddChild(rows);
            var column=Ui.V(8,Ui.Lbl(heading,19,Ui.Gold,true),selector,columns,list);
            column.SizeFlagsHorizontal=SizeFlags.ExpandFill;
            return column;
        }
        var columns=Ui.H(14,
            Column("Ваш груз",from,left,Ui.H(7,Ui.Lbl("Ресурс",14,Ui.Dim),Ui.Spacer(),Cell("Есть",60,Ui.Dim),Cell("Везти",74,Ui.Dim))),
            new VSeparator(),
            Column("Получатель",to,right,Ui.H(7,Ui.Lbl("Доставлено",14,Ui.Dim),Ui.Spacer(),Cell("От вас",75,Ui.Dim),Cell("Вам",70,Ui.Dim))));
        columns.SizeFlagsVertical=SizeFlags.ExpandFill;
        var route=Ui.Wrap("",800,14,Ui.Favor);
        var needs=Ui.Wrap("",800,14,Ui.Gold);
        var hint=Ui.Wrap("Договоритесь голосом или в чате. Ответный груз сосед отправляет сам. Пустая тележка вернётся домой.",800,14,Ui.Dim);
        var status=Ui.Wrap("",545,15,Ui.Text);
        status.MaxLinesVisible=2;
        status.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        var give=new int[Goods.Length];
        var fields=new Dictionary<int,(Label Number,LineEdit Edit,StyleBoxFlat Style)>();
        int Source()=>from.GetSelectedId();
        int Target()=>to.Disabled?-1:to.GetSelectedId();
        var send=Ui.Btn("Отправить караван",()=>{
            if (_lobbyWaiting || Target()<0) return;
            if (IsAuthority) ApplyOrder(LocalOwner,"dispatch",Source(),Target(),Vector2.Zero,0,give);
            else RpcId(1,nameof(ReceiveOrder),"dispatch",Source(),Target(),Vector2.Zero,0,give);
            Close();
        },variation:"Primary");
        send.CustomMinimumSize=new Vector2(215,42);
        var body=Ui.V(10,columns,new HSeparator(),route,needs,hint,new HSeparator(),Ui.H(16,status,send));
        body.CustomMinimumSize=new Vector2(820,Math.Clamp(Size.Y-195,400,525));
        dialog.AddChild(body);
        dialog.AddChild(timer);
        static void Clear(VBoxContainer rows)
        {
            foreach(var child in rows.GetChildren()) { rows.RemoveChild(child); child.QueueFree(); }
        }

        void Summary()
        {
            bool abroad=Target()>=0 && _sites[Target()].Owner!=LocalOwner;
            string? issue=Target()<0 ? "Нужен второй склад или сосед." :
                Target()==Source() ? "Выберите другой склад." :
                abroad && !HasMarket(LocalOwner) ? "Для отправки соседу постройте рынок." :
                !give.Any(n=>n>0) ? "Введите количество груза." :
                !HasGoods(_sites[Source()],give) ? "На складе уже не хватает груза." : null;
            send.Disabled=issue!=null;
            status.Text=issue??("К отправке · "+ListGoods(give));
            status.TooltipText=status.Text;
        }

        void InputRow(int good)
        {
            var number=Cell("",64,Ui.Gold);
            number.TooltipText="Свободно / всего на складе";
            var input=new LineEdit {Text=give[good].ToString(),MaxLength=7,SelectAllOnFocus=true,
                CustomMinimumSize=new Vector2(72,0),Alignment=HorizontalAlignment.Right};
            var style=new StyleBoxFlat {ContentMarginLeft=8,ContentMarginRight=5,ContentMarginTop=4,ContentMarginBottom=4,
                BorderColor=new Color("#f6c36b")};
            style.SetCornerRadiusAll(6);
            var panel=new PanelContainer();
            panel.AddThemeStyleboxOverride("panel",style);
            panel.AddChild(Ui.H(6,Icon(good),Title(Goods[good]),number,input));
            left.AddChild(panel);
            fields.Add(good,(number,input,style));
            void Change(string value)
            {
                int limit=Math.Min(FreeStock(_sites[Source()],good),MaxCargo);
                int n=int.TryParse(value,out int typed)?Math.Clamp(typed,0,limit):0;
                if(value!="" && value!=n.ToString()) { input.Text=n.ToString(); input.CaretColumn=input.Text.Length; }
                give[good]=n;
                style.BgColor=new Color(n==0?"#243533":"#66502d");
                style.SetBorderWidthAll(n==0?0:1);
                Summary();
            }
            input.TextChanged+=Change;
            input.FocusExited+=()=>input.Text=give[good].ToString();
            if(OS.GetCmdlineUserArgs().Contains("--capture-trade") && good is 0 or 2) input.Text=good==0?"4":"2";
            Change(input.Text);
        }
        (long Seat,int Trips,int Raids) drawn=(-1,-1,-1);
        void Refresh()
        {
            if(Source()<0 || Source()>=_sites.Count || !_sites[Source()].Ready || Target()>=_sites.Count || !_hud.Visible)
            { Close(); return; }
            var home=_sites[Source()];
            if(!fields.Keys.SequenceEqual(Enumerable.Range(0,Goods.Length).Where(g=>home.Stock[g]>0 || give[g]>0)))
            {
                Clear(left);
                fields.Clear();
                for(int g=0;g<Goods.Length;g++)
                    if(home.Stock[g]>0 || give[g]>0) InputRow(g);
                if(fields.Count==0) left.AddChild(Ui.Lbl("Склад пуст",15,Ui.Dim));
            }
            foreach(var (good,field) in fields)
            {
                int free=FreeStock(home,good);
                field.Number.Text=free==home.Stock[good]?free.ToString():$"{free}/{home.Stock[good]}";
                field.Edit.Editable=free>0 || give[good]>0;
                field.Number.AddThemeColorOverride("font_color",give[good]>free ? Ui.Bad:Ui.Gold);
            }
            long partner=Target()<0?0:_sites[Target()].Owner;
            bool abroad=partner>0 && partner!=LocalOwner;
            var link=Link(LocalOwner,partner);
            if(drawn!=(partner,link.Trips,link.Raids))
            {
                drawn=(partner,link.Trips,link.Raids);
                Clear(right);
                if(!abroad || link.Trips==0)
                    right.AddChild(Ui.Wrap(!abroad ? "Между своими складами можно возить грузы без рынка." :
                        "Поставок ещё нет. Начните с небольшой партии и посмотрите, что сосед отправит в ответ.",365,15,Ui.Dim));
                else for(int g=0;g<Goods.Length;g++)
                {
                    long sent=link.Delivered(LocalOwner)[g],got=link.Delivered(partner)[g];
                    if(sent+got==0) continue;
                    right.AddChild(Ui.Card(Ui.H(5,Icon(g),Title(Goods[g]),Cell(sent.ToString(),68,Ui.Gold),
                        Cell(got.ToString(),68,Ui.Favor)),8));
                }
            }
            route.Visible=hint.Visible=abroad;
            if(abroad)
            {
                int inFlight=_shipments.Count(c=>!c.Returning && BetweenNations(c) && link.Includes(c.Owner) && link.Includes(c.Partner));
                var (outbound,inbound)=RouteProgress(link,LocalOwner);
                long progress=Math.Min(outbound,inbound);
                string next=link.Level==Charter.RouteMax?"Путь развит полностью":
                    $"До ускорения +{Charter.RouteStep}% ещё {(link.Level+1)*Charter.MinBasket-progress} ед. взаимных поставок";
                route.Text=$"Путь +{RouteBoost(LocalOwner,partner)}%    ·    {next}    ·    В пути {inFlight}    ·    Ограблено {link.Raids}";
                route.TooltipText=$"Разные товары в обе стороны. Сырьё даёт 1 ед., доски, кирпичи и древесный уголь — 2, изделия — 4.\nВозврат того же товара вычитается. От вас {outbound}, вам {inbound}. Учитывается меньшее число.";
            }
            needs.Text=abroad?MarketIntent(partner):"";
            needs.Visible=needs.Text.Length>0;
            Summary();
        }
        from.ItemSelected+=_=>{ Array.Clear(give); fields.Clear(); Clear(left); Refresh(); };
        to.ItemSelected+=_=>Refresh();
        timer.Timeout+=Refresh;
        AddChild(dialog);
        Refresh();
        if(dialog.IsQueuedForDeletion()) return;
        dialog.PopupCentered();
        timer.Start();
    }
}
