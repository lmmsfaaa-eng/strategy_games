using System;
using System.Linq;
using System.IO;
using System.Text.Json;

namespace IH.Client;

public partial class Kuzua
{
    private sealed record Policy(int Crew,int Logs,int Stone,int Exposure,int Delay,int Keep,int SwitchAt,int Landmark,int ProjectBias)
    {
        public static Policy Read(int[] genes)
        {
            if(genes is not [>=12 and <=22,>=14 and <=40,>=14 and <=40,>=0 and <=150,
                >=12 and <=80,>=1 and <=12,>=600 and <=3600,0 or 1,>=0 and <=2])
                throw new InvalidDataException("Некорректные параметры советника");
            return new Policy(genes[0],genes[1],genes[2],genes[3],genes[4],genes[5],genes[6],genes[7],genes[8]);
        }
    }

    private static Policy[] ReadStrategies()
    {
        using var stream=typeof(Kuzua).Assembly.GetManifestResourceStream("Kuzua.Strategies")!;
        var rows=JsonSerializer.Deserialize<int[][]>(stream);
        if(rows is not {Length:5}) throw new InvalidDataException("Нет стратегий для пяти соседей");
        return rows.Select(Policy.Read).ToArray();
    }

    private static readonly Policy[] DefaultStrategies=ReadStrategies();
    private Policy[]? _trialStrategies;
    private bool IsComputer(long seat)=>seat is >=1 and <=5 && (seat>1 || _trialStrategies!=null);
    private Policy Strategy(int seat)=>(_trialStrategies??DefaultStrategies)[seat-1];
}
