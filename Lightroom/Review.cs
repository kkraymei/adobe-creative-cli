using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static partial class Cli {
    // 512 像素预览的拉普拉斯方差。实测正常照片 217 以上，近乎全灰的废片 0.5；默认只挡没有任何细节的画面，不评判轻微失焦。
    const int MinSharpness=5;
    static int Review(Dictionary<string,string> opts,Bridge lr){
        string raw=Take(opts,"--ids");
        bool selected=Take(opts,"--selected")!=null;
        Check(selected!=(raw!=null),"--ids 或 --selected 二选一");
        int? count=null;
        if(opts.ContainsKey("--expect"))count=Number(Take(opts,"--expect"),1,100,"--expect");
        Check(!selected||count.HasValue,"选区分析需要 --expect 1..100");
        double floor=MinSharpness;
        if(opts.ContainsKey("--min-sharpness"))floor=Number(Take(opts,"--min-sharpness"),0,100000,"--min-sharpness");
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
        var grouped=new HashSet<string>();var best=new HashSet<string>();
        foreach(object group in (IList)groups["groups"]){
            var set=((IList)Json.Parse(Json.Encode(group))["photo_ids"]).Cast<object>().Select(k=>k.ToString()).ToList();
            var sharpest=set.Where(scores.ContainsKey).OrderByDescending(k=>scores[k]).FirstOrDefault();
            grouped.UnionWith(set);
            if(sharpest!=null)best.Add(sharpest);
            candidates.Add(new {ids=set,sharpestPreview=sharpest});
        }
        bool complete=scores.Count==ids.Count&&true.Equals(groups["complete"])&&!NonEmpty(groups["unprocessed"]);
        // 选片建议：每组相似照片里预览最清晰的一张，加上不属于任何组的照片；按输入顺序，读不出预览的照片不入选。
        // pickIds 为逗号分隔，可直接交给 adobe lr rate/develop --ids。只是建议，不写入目录。
        // 低于清晰度下限的照片不入选，并在 rejected 里列出，不会悄悄消失。
        var suggested=ids.Where(k=>scores.ContainsKey(k)&&(best.Contains(k)||!grouped.Contains(k))).ToList();
        var picks=suggested.Where(k=>scores[k]>=floor).ToList();
        var rejected=suggested.Where(k=>scores[k]<floor).Select(k=>new {id=k,sharpness=scores[k],reason="below-min-sharpness"}).ToList();
        Console.WriteLine(Json.Encode(new {complete,photos=rows,similar=candidates,picks,pickIds=String.Join(",",picks),rejected,minSharpness=floor,unprocessed=groups["unprocessed"],remaining=groups["remaining_ids"]}));
        return complete?0:3;
    }
}
