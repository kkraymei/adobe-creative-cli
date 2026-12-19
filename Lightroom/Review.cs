using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static partial class Cli {
    static int Review(Dictionary<string,string> opts,Bridge lr){
        string raw=Take(opts,"--ids");
        bool selected=Take(opts,"--selected")!=null;
        Check(selected!=(raw!=null),"--ids 或 --selected 二选一");
        int? count=null;
        if(opts.ContainsKey("--expect"))count=Number(Take(opts,"--expect"),1,100,"--expect");
        Check(!selected||count.HasValue,"选区分析需要 --expect 1..100");
        End(opts);
        string catalog=(string)lr.Call("get_catalog_info",new {})["path"];
        var ids=selected?Selected(lr,count):raw.Split(',').Select(x=>x.Trim()).ToList();
        Check(ids.Count<=100&&(!count.HasValue||ids.Count==count)&&ids.Distinct().Count()==ids.Count&&
            ids.All(s=>System.Text.RegularExpressions.Regex.IsMatch(s,@"^[1-9][0-9]*$")),"请核对 ID 和数量，最多 100 张");
        var rows=new List<Map>();var scores=new Dictionary<string,double>();
        for(int i=0;i<ids.Count;i+=20){
            var part=ids.Skip(i).Take(20).ToArray();
            var metadata=lr.Call("get_photo_metadata",new {photo_ids=part},catalog);
            var files=((IList)metadata["photos"]).Cast<Map>().ToDictionary(p=>p["id"].ToString(),p=>p["filename"]);
            var stats=Photo.Run(lr,"get_photo_stats",new Map{{"photo_ids",part}},catalog);
            foreach(object item in (IList)stats["results"]){
                var row=Json.Parse(Json.Encode(item));var key=row["photo_id"].ToString();
                if(files.ContainsKey(key))row["file"]=files[key];
                row.Remove("histogram");
                if(!row.ContainsKey("error")){
                    scores[key]=Convert.ToDouble(row["sharpness"]);
                    row["reviewHighlights"]=Convert.ToDouble(row["highlight_fraction"])>=0.02;
                    row["reviewShadows"]=Convert.ToDouble(row["shadow_fraction"])>=0.05;
                }
                rows.Add(row);
            }
        }
        var groups=Photo.Run(lr,"find_duplicate_groups",new Map{{"photo_ids",ids}},catalog);
        var candidates=new List<object>();
        foreach(object group in (IList)groups["groups"]){
            var set=((IList)Json.Parse(Json.Encode(group))["photo_ids"]).Cast<object>().Select(k=>k.ToString()).ToList();
            candidates.Add(new {ids=set,sharpestPreview=set.Where(scores.ContainsKey).OrderByDescending(k=>scores[k]).FirstOrDefault()});
        }
        bool complete=scores.Count==ids.Count&&true.Equals(groups["complete"])&&!NonEmpty(groups["unprocessed"]);
        Console.WriteLine(Json.Encode(new {complete,photos=rows,similar=candidates,unprocessed=groups["unprocessed"],remaining=groups["remaining_ids"]}));
        return complete?0:3;
    }
}
