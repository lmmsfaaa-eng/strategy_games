using System;
using System.Linq;
using System.Text.Json;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void SetupGarrisonChecks()
    {
        var args = OS.GetCmdlineUserArgs();
        void Check(string name, Action scenario)
        {
            if (!args.Contains("--verify-"+name)) return;
            GetTree().CreateTimer(.25).Timeout += () =>
            {
                try { scenario(); GD.Print($"{name}: completed"); QuitWithAudio(); }
                catch (Exception ex) { GD.PrintErr($"{name}: {ex}"); QuitWithAudio(1); }
            };
        }
        Check("council",VerifyCouncil);
        Check("relations",VerifyRelations);
        Check("neighbors",VerifyNeighbors);
        Check("league",VerifyLeague);
        Check("coal",VerifyCoal);
        Check("camera",VerifyCamera);
        Check("peoples",VerifyPeoples);
        Check("fog-memory",VerifyFogMemory);
        Check("frames",VerifyWorldPackets);
        Check("recruits",VerifyRecruits);
        Check("mines",VerifyMines);
        Check("defence",VerifyDefence);
        Check("skirmish",VerifySkirmish);
        if (args.Contains("--capture-builder"))
        {
            _selectedSite = _warehouse;
            Train(1,(int)UnitJob.Laborer,0);
            _warehouse.TrainingTime=10;
            GetTree().CreateTimer(1.2).Timeout += () => CaptureScreen("Kuzua-builder.png");
        }
    }

    private static void Require(bool ok, string title)
    {
        if (!ok) throw new InvalidOperationException(title);
        GD.Print("OK · "+title);
    }

    private void VerifyCamera()
    {
        _focus = new Vector2(500,370);
        var center = Size*.5f;
        Require(EdgeVector(center,Size)==Vector2.Zero && EdgeVector(new Vector2(-1,10),Size)==Vector2.Zero &&
            EdgeVector(Vector2.Zero,Size).Length()<=1.00001f, "no drift or diagonal speed boost");
        foreach (var edge in new[]{Vector2.Up,Vector2.Left,Vector2.Down,Vector2.Right})
        {
            var dir = EdgeVector(center+edge*center,Size);
            var start = _focus;
            MoveCamera(Vector2.Zero,dir,0,.1f);
            Require(dir.IsEqualApprox(edge) && Gap(start,_focus)>55, "edge "+edge);
        }
        var prior = _focus;
        var before = _orbit;
        MoveCamera(Vector2.Zero,Vector2.Zero,1,.5f);
        Require(_focus==prior && _orbit>before, "rotate without leaving the anchor");
        UpdateScene(0);
        var drag = new Vector2(120,-70);
        var world = ProjectDrag(-drag);
        void Middle(bool pressed) => GetViewport().PushInput(new InputEventMouseButton
        {
            Position = center, ButtonIndex = MouseButton.Middle, Pressed = pressed
        },true);
        Middle(true);
        GetViewport().PushInput(new InputEventMouseMotion { Position = center+drag, Relative = drag,
            ButtonMask = MouseButtonMask.Middle },true);
        Middle(false);
        Require(_panPointer==null && Gap(_focus,Wrap(prior+world))<.1f && !_selected.Any(),"drag at rotated angle");
        MoveCamera(Vector2.Zero,Vector2.Zero,-1,.5f);
        Require(Math.Abs(_orbit-before)<.001f,"reverse turn");
        OpenCatalog(false);
        Require(!CameraAvailable,"blocked behind build menu");
        CloseCatalog();
        _journal.Show();
        Require(!CameraAvailable,"blocked behind chat");
        _journal.Hide();
        OpenFrontMenu();
        Require(!CameraAvailable,"blocked behind main menu");
    }

    private void VerifyMines()
    {
        PrepareRoutes();
        var ore = new Site(SiteType.IronMine, new Vector2(735,355)) {Owner=0,Remaining=8};
        _sites.Add(ore);
        var store = new Site(SiteType.Warehouse, new Vector2(980,310)) {Owner=2};
        _sites.Add(store);
        var second = new Worker(Vector2.Zero) {Owner=2};
        _workers.Add(second);
        int mineId = _sites.IndexOf(ore);
        Worker[] group = { _workers[2],second,_workers[0] };
        for (int i=0; i<group.Length; i++)
        {
            var worker = group[i];
            worker.Position = MineStand(ore,_workers[0],i);
            ApplyOrder(worker.Owner,"order",mineId,worker==second?mineId+1:0,Vector2.Zero,0,new[]{_workers.IndexOf(worker)});
            Simulate(.1);
        }
        for (int i=0; i<7; i++) Simulate(.1);
        Require(ore.Miners.SequenceEqual(group) && group[0].Work>.7 && group.Skip(1).All(w=>w.Work==0) &&
            group.All(w=>w.Amount==0) && ore.Remaining==8,"one active miner, two different owners, no advance payout");
        var save = JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!;
        RestoreParty(save);
        ore = _sites[mineId];
        Require(ore.Miners.SequenceEqual(new[]{_workers[2],_workers[^1],_workers[0]}) &&
            ore.Miners[0].Work>.7,"FIFO and digging progress survive save");
        ApplyOrder(1,"stop",0,0,Vector2.Zero,0,new[]{2});
        Require(ore.Miners.Count==2 && ore.Miners[0].Owner==2 && ore.Miners[0].Work==0 && _workers[2].Work==0,
            "stop releases place and never transfers spent work");
        for (int i=0; i<100 && ore.Remaining==8; i++) Simulate(.1);
        Require(ore.Remaining==7 && _workers[^1].Amount==1 && _workers[0].Amount==0 &&
            ore.Miners.Single()==_workers[0],"one resource to first in line");
        for(int i=0;i<260 && _warehouse.Stock[(int)GoodsId.Iron]==0;i++) Simulate(.1);
        Require(_warehouse.Stock[(int)GoodsId.Iron]>0 && _sites[mineId+1].Stock[(int)GoodsId.Iron]>0,
            "both workers return with cargo");
        var warehouse2=new Site(SiteType.Warehouse,new Vector2(900,600));
        var shop=new Site(SiteType.Workshop,new Vector2(645,400));
        _sites.AddRange(new[]{warehouse2,shop});
        _warehouse.Stock[1]=0;
        shop.Stock[1]=7;
        _sites[mineId+1].Stock[1]=5;
        _warehouse.Stock[2]=2;
        shop.Stock[2]=6;
        warehouse2.Stock[2]=4;
        _workers[3].Cargo=1;
        _workers[3].Amount=2;
        UpdateFrontEnd();
        Require(!_resourceCards[1].Visible && _totals[2].Text=="6" && _resourceCards[2].Visible,
            "HUD excludes cargo, other nations, zero totals and factory buffers");
        var runner=_workers[3];
        runner.Position=new Vector2(650,300);
        var before=runner.Position;
        runner.MoveTarget=before+Vector2.Right*90;
        TickWorker(runner,3,.1);
        Require(Gap(before,runner.Position) is >0 and <=8.41f && Units[UnitJob.Scout].Speed==116 &&
            Units[UnitJob.Armor].Speed==65,"movement speed");
    }

    private void VerifyRecruits()
    {
        void Select(Site building)
        {
            _selected.Clear(); _selectedSite = building;
            UpdateCommands(0);
        }
        Select(_warehouse);
        Require(_hireBuilder.Visible && !_hireBuilder.Disabled && !_enlistMenu.Visible,"one direct warehouse button");
        _hireBuilder.EmitSignal(Button.SignalName.Pressed);
        _hireBuilder.EmitSignal(Button.SignalName.Pressed);
        _warehouse.Stock[2]=40;
        Train(1,(int)UnitJob.Scout,0);
        Require(_hireBuilder.Disabled && _hireClock.Visible && _warehouse.Recruits.Count==1 &&
            _warehouse.Stock[0]==2 && _warehouse.Stock[2]==40,"cooldown, no duplicate spend, scouts denied");
        for (int i=0;i<150;i++) Simulate(.1);
        RefreshRecruitment();
        Require(Mathf.IsEqualApprox(_hireProgress,.5f),"halfway through builder clock");
        var camp = new Site(SiteType.Barracks,new Vector2(640,420));
        var other = new Site(SiteType.Barracks,new Vector2(740,550));
        _sites.AddRange(new[]{camp,other,new Site(SiteType.Farm,new Vector2(320,280))});
        int id=_sites.IndexOf(camp);
        foreach (var site in new[]{camp,other}) Array.Fill(site.Stock,40);
        Select(camp);
        _enlistMenu.EmitSignal(Button.SignalName.Pressed);
        Require(!_hireBuilder.Visible && _choices.Count==2 && !_choices.ContainsKey((int)UnitJob.Guard) &&
            !_choices.ContainsKey((int)UnitJob.Laborer),"unavailable roles hidden");
        void Click(UnitJob job)=>_choices[(int)job].EmitSignal(Button.SignalName.Pressed);
        var panel=_catalog;
        Click(UnitJob.Archer); Click(UnitJob.Scout); Click(UnitJob.Archer);
        Train(1,(int)UnitJob.Spear,id);
        Train(2,(int)UnitJob.Archer,id);
        Require(_catalog==panel && panel!=null && _catalogQueue!.Slots.Count(b=>!b.Disabled && b.Icon!=null)==3 &&
            camp.Recruits.Count==3 && camp.Stock[2]==29 && other.Stock[2]==40 && other.Recruits.Count==0,
            "persistent visual queue, local spending and ownership checks");
        Simulate(1);
        _catalogQueue!.Slots[1].EmitSignal(Button.SignalName.Pressed);
        Require(camp.Recruits.SequenceEqual(new[]{UnitJob.Archer,UnitJob.Archer}) && camp.Stock[2]==32 &&
            camp.TrainingTime==1,"refund middle slot without resetting active order");
        for(int i=0;i<5;i++) Click(UnitJob.Scout);
        Require(camp.Recruits.Count==5 && _choices.Values.All(b=>b.Disabled),"five visible places");
        CloseCatalog();
        while(camp.Recruits.Count>0) CancelRecruit(1,id);
        _warehouse.Tier=2;
        Advance(1,id);
        Study(1,id,0);
        Train(1,(int)UnitJob.Archer,id);
        Require(camp.UpgradeLeft==22 && camp.Course==0 && camp.Recruits.Count==0 && camp.Stock[2]==36 &&
            camp.Stock[7]==38,"upgrade excludes recruitment and drills");
        for(int i=0;i<30;i++) Simulate(.1);
        RestoreParty(JsonSerializer.Deserialize<SavedGame>(JsonSerializer.Serialize(CaptureParty()))!);
        camp=_sites[id];
        Require(Math.Abs(camp.UpgradeLeft-19)<.0001,"upgrade persisted");
        for(int i=0;i<190;i++) Simulate(.1);
        Select(camp); OpenCatalog(true);
        Require(camp.Tier==2 && _sites[id+1].Tier==1 && _choices.Count==3 &&
            _choices.ContainsKey((int)UnitJob.Guard),"only selected barracks upgraded");
        CloseCatalog();
        Advance(1,id);
        Require(camp.UpgradeLeft==0,"capital required");
        _warehouse.Tier=3;
        Advance(1,id);
        for(int i=0;i<340;i++) Simulate(.1);
        OpenCatalog(true);
        Require(camp.Tier==3 && _choices.Count==5 && _choices.ContainsKey((int)UnitJob.Armor) &&
            _choices.ContainsKey((int)UnitJob.Spear),"top barracks roster");
        CloseCatalog();
        int builders = _workers.Count;
        int stock = _warehouse.Stock[0] = 12;
        Train(1,(int)UnitJob.Laborer,0);
        for(int i=0;i<299;i++) Simulate(.1);
        Require(_warehouse.Stock[0]==stock-6 && _workers.Count==builders,"no early hire at 29.9 seconds");
        Simulate(.1);
        Require(_warehouse.Recruits.Count==0 && _workers.Count==builders+1 && _workers[^1].Job==UnitJob.Laborer,
            "exact 30-second builder");
        var legacy = CaptureParty() with {Races=null};
        legacy.Sites[0] = legacy.Sites[0] with { Recruits=new[] {UnitJob.Laborer,UnitJob.Scout},TrainingTime=2 };
        RestoreParty(legacy with {Version=1});
        Require(_warehouse.Recruits.SequenceEqual(new[]{UnitJob.Laborer}) && _warehouse.Stock[2]==43 &&
            Math.Abs(_warehouse.TrainingTime-12)<.0001,"legacy queue refund and time migration");
    }

    private void VerifyDefence()
    {
        var worker = _workers[0];
        var enemy = new Worker(new Vector2(655,310)) {Owner=2,Job=UnitJob.Scout,Health=12};
        _workers.Add(enemy);
        worker.Position = new Vector2(638,310);
        worker.Source = worker.Destination = _warehouse;
        worker.Amount = 1;
        worker.Cargo = 0;
        enemy.Enemy = worker;
        Hurt(worker,6,2,enemy);
        Simulate(.1);
        Require(worker.Status=="Отбивается" && worker.Amount==1 && enemy.Health==5,"builder counterattack keeps cargo");
        RestoreParty(CaptureParty());
        worker = _workers[0]; enemy = _workers[^1];
        for(int i=0; i<100 && worker.Amount>0; i++) Simulate(.1);
        Require(enemy.Health==0 && worker.Health>0 && _warehouse.Stock[0]==9 && worker.Enemy==null,
            "saved builder returns to delivery");
        enemy.Health=52; enemy.Position=worker.Position+new Vector2(15,0);
        Hurt(worker,6,2,enemy);
        ApplyOrder(1,"move",0,0,new Vector2(731,420),0,new[]{0});
        Hurt(worker,6,2,enemy);
        Require(worker.MoveTarget!=null && worker.Enemy==null && worker.DefenceLeft==0,"player can retreat");
        ResetOrders(worker);
        var mine = _sites.First(s=>OreMine(s.Type));
        worker.Source = mine; worker.Destination = _warehouse;
        mine.Miners.Add(worker);
        Hurt(worker,200,2,enemy);
        Require(mine.Miners.Count==0 && worker.Health==0,"death releases the mine");

        var cost=ConstructionMaterials(SiteType.Watchtower);
        Require(cost.Single(c=>c.Good==(int)GoodsId.Boards).Count==2 &&
            cost.Single(c=>c.Good==(int)GoodsId.Stone).Count==3,"tower price");
        _map=MapKind.Valley;
        _workers.Clear(); _sites.Clear(); _sites.Add(_warehouse);
        var tower=new Site(SiteType.Watchtower,new Vector2(770,360));
        _sites.Add(tower);
        var passer=new Worker(new Vector2(800,350)){Owner=2,Job=UnitJob.Scout,Health=52};
        _workers.Add(passer);
        for(int i=0;i<50;i++) Simulate(.1);
        Require(passer.Health==52,"does not target peaceful travelers");
        foreach(var wave in new[]{(tier:1,job:UnitJob.Archer,count:4),(tier:2,job:UnitJob.Guard,count:4),
            (tier:3,job:UnitJob.Armor,count:3)})
        {
            bool defended=Wave(wave.tier,wave.job,wave.count);
            bool overwhelmed=!Wave(wave.tier,wave.job,wave.count*3);
            Require(defended && overwhelmed,$"tier {wave.tier} defends against a wave but can be overwhelmed");
        }

        ResetVisibility();
        RestoreParty(CaptureParty());
        Require(!_sites[1].Ready && _sites[1].Wear==Strength(SiteType.Watchtower),
            "save after destruction of a tier III tower");

        bool Wave(int tier,UnitJob job,int size)
        {
            tower.Tier=1; tower.Wear=0; tower.Ready=true; tower.Reload=0;
            _warehouse.Tier=tier;
            _workers.Clear();
            for (int i=0;i<size;i++)
                _workers.Add(new Worker(tower.Position+new Vector2(120,16*(i-(size-1)*.5f)))
                {Owner=2,Job=job,Health=Units[job].Health});
            ApplyOrder(2,"siege",1,0,tower.Position,0,Enumerable.Range(0,size).ToArray());
            Require(_workers.All(w=>w.Structure==tower),"siege accepted");
            int ticks=0;
            while (ticks++<700 && tower.Ready && _workers.Any(w=>w.Health>0)) Simulate(.1);
            int survivors=_workers.Count(w=>w.Health>0);
            GD.Print($"Wave: tier={tier}, role={job}, size={size}, towerHP={(tower.Ready?Strength(tower.Type,tier)-tower.Wear:0)}, survivors={survivors}, seconds={(ticks-1)*.1:0.0}");
            Require(ticks<700 && (tower.Ready?survivors==0:survivors>0),"wave resolves");
            return tower.Ready;
        }
    }
}
