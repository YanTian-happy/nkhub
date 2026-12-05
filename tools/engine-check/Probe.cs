// C# 端探针：读 web.json 的输入，用自研引擎算同一批格子，写 mine.json
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using NkHub;

class Probe
{
    static void Main(string[] args)
    {
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        string dir = @"F:\奶块中枢\tools\engine-check";
        var web = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(dir, "web.json"), System.Text.Encoding.UTF8));
        var cells = (System.Collections.ArrayList)web["cells"];
        var outList = new List<object>();
        foreach (var scObj in (System.Collections.ArrayList)web["scenarios"])
        {
            var sc = (Dictionary<string, object>)scObj;
            var inputs = (Dictionary<string, object>)sc["inputs"];
            var reg = FormulaEngine.Compute(inputs);
            var vals = new Dictionary<string, object>();
            foreach (var c in cells)
            {
                string k = Convert.ToString(c);
                vals[k] = reg.Get(k);
            }
            outList.Add(new { name = Convert.ToString(sc["name"]), values = vals });
        }
        File.WriteAllText(Path.Combine(dir, "mine.json"), js.Serialize(new { scenarios = outList }), new System.Text.UTF8Encoding(false));
        Console.WriteLine("C# 端结果已写出 mine.json");
    }
}
