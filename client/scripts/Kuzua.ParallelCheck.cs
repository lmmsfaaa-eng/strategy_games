using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    // Measures the late supply leg in Godot. Cities and factory inputs are
    // fixtures, while production, hauling, trading and assembly run normally.
    private void VerifyParallelSuppliers()
    {
        try
        {
            foreach(int owner in new[]{2,3,4}) AddBase(owner);
            var finalRecipe=Recipes[SiteType.Assembly];
            var assembler=Place(_warehouse,SiteType.Assembly);
            _warehouse.Tier=3;
            Place(_warehouse,SiteType.Market);
            var components=new[]{SiteType.EngineWorks,SiteType.ArmorWorks,SiteType.Fuelworks}
                .Select((type,index)=>
                {
                    var depot=_sites.First(s=>s.Owner==index+2 && s.Type==SiteType.Warehouse);
                    depot.Tier=2;
                    var plant=Place(depot,type);
                    Place(depot,SiteType.Market);
                    var recipe=Recipes[type];
                    int count=finalRecipe.Input.Single(input=>input.Good==recipe.Output).Count;
                    foreach(var input in recipe.Input) plant.Stock[input.Good]=input.Count*count;
                    var worker=_workers.FindIndex(w=>w.Owner==depot.Owner);
                    return (Depot:depot,Plant:plant,Worker:worker,Good:recipe.Output,Count:count);
                }).ToArray();
            PrepareRoutes();
            foreach(var component in components)
            {
                _workers[component.Worker].Position=WorkPoint(component.Plant,component.Worker);
                StartRoute(component.Plant,component.Depot,component.Worker);
            }
            _workers[0].Position=WorkPoint(assembler,0);
            StartRoute(_warehouse,assembler,0);
            var sent=new bool[components.Length];
            double elapsed=0;
            while(assembler.Stock[finalRecipe.Output]==0 && elapsed<900)
            {
                Simulate(.1);
                elapsed+=.1;
                for(int i=0;i<components.Length;i++)
                {
                    var item=components[i];
                    if(sent[i] || item.Depot.Stock[item.Good]<item.Count) continue;
                    var basket=new int[Goods.Length*2];
                    basket[item.Good]=item.Count;
                    ApplyOrder(item.Depot.Owner,"basket",_sites.IndexOf(item.Depot),0,Vector2.Zero,0,basket);
                    sent[i]=item.Depot.Stock[item.Good]==0;
                }
            }
            bool passed=sent.All(value=>value) && assembler.Stock[finalRecipe.Output]==1;
            GD.Print($"Parallel suppliers: sent={string.Join(',',sent)}, assembled={passed}, simulatedSeconds={elapsed:F1}");
            GetTree().Quit(passed?0:1);
        }
        catch(Exception error)
        {
            GD.PushError(error.Message);
            GetTree().Quit(1);
        }

        Site Place(Site baseSite,SiteType type)
        {
            var target=Enumerable.Range(1,4)
                .SelectMany(r=>Enumerable.Range(0,32)
                    .Select(i=>Wrap(baseSite.Position+Vector2.FromAngle(i*Mathf.Tau/32)*(115+40*r))))
                .First(point=>PlacementIssue(point,true,type)==null);
            var site=new Site(type,target){Owner=baseSite.Owner};
            _sites.Add(site);
            return site;
        }
        void StartRoute(Site from,Site to,int worker)
        {
            ApplyOrder(to.Owner,"order",_sites.IndexOf(from),_sites.IndexOf(to),Vector2.Zero,0,new[]{worker});
        }
    }
}
