using System;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal class Photo {
    int w,h;
    double[] pixels;
    object id;
    double time;
    ulong hash;
    static double R(double x){return Math.Round(x,6);}
    bool white=true;
    string PixelCheck {get{return white?"white-indeterminate":"nonwhite";}}
    static Photo Decode(Map row,bool inspectOnly,out string check){
        var image=Json.Get(row,"image") as Map;
        string data=image==null?null:Json.Get(image,"data") as string;
        if(data==null){check="unchecked";return null;}
        Photo photo;
        check="decode-error";
        try{photo=new Photo(data,inspectOnly);}
        catch(FormatException){return null;}
        catch(ArgumentException){return null;}
        if(!inspectOnly){
            photo.id=row["photo_id"];
            photo.time=Convert.ToDouble(Json.Get(row,"capture_time"));
        }
        check=photo.PixelCheck;
        return photo;
    }
    Photo(string encoded,bool inspectOnly){
        byte[] bytes=Convert.FromBase64String(encoded);
        using(var input=new MemoryStream(bytes))
        using(var bmp=new Bitmap(input)){
            w=bmp.Width;h=bmp.Height;
            if(!inspectOnly)pixels=new double[checked(w*h)];
            var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            try{
                var row=new byte[3*w];
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                    if(white && Array.Exists(row,c=>c!=255))white=false;
                    if(inspectOnly){
                        if(!white)break;
                        continue;
                    }
                    for(int x=0,i=0;x<w;x++,i+=3)
                        pixels[y*w+x]=0.2126*row[i+2]+0.7152*row[i+1]+0.0722*row[i];
                }
            }finally{bmp.UnlockBits(data);}
        }
    }
    internal static void InspectPreviews(string action,Map result){
        if(action!="get_photo_previews" && action!="get_photo_preview")return;
        IList rows=action=="get_photo_preview"?new[]{result}:Json.Get(result,"previews") as IList;
        if(rows==null)return;
        foreach(Map row in rows){
            if(row.ContainsKey("error"))continue;
            string check;
            Decode(row,true,out check);
            row["pixel_check"]=check;
        }
    }
    // Integrate each destination pixel over the source luminance grid.
    double[] Scale(int width,int height){
        double dx=(double)w/width,dy=(double)h/height;
        var a=new double[width*height];
        for(int j=0;j<height;j++)for(int i=0;i<width;i++){
            double left=i*dx,top=j*dy,right=Math.Min(w,left+dx),bottom=Math.Min(h,top+dy),sum=0;
            for(int y=(int)top;y<bottom;y++){
                double weight=Math.Min(bottom,y+1)-Math.Max(top,y);
                for(int x=(int)left;x<right;x++)
                    sum+=pixels[w*y+x]*weight*(Math.Min(right,x+1)-Math.Max(left,x));
            }
            a[j*width+i]=sum/(dx*dy);
        }
        return a;
    }
    object Stats(){
        var bins=new double[64]; double total=0,dark=0,bright=0,n=pixels.Length;
        foreach(double p in pixels){
            total+=p; bins[(int)p/4]++;
            if(p<=1)dark++;
            if(p>=254)bright++;
        }
        double factor=512.0/Math.Max(w,h);
        int width=Math.Max(3,(int)Math.Round(w*factor)),height=Math.Max(3,(int)Math.Round(h*factor));
        var a=Scale(width,height);
        double s=0,ss=0,k=0;
        for(int y=1;y<height-1;y++)for(int x=1;x<width-1;x++){
            int i=y*width+x;
            double v=a[i-1]+a[i+1]+a[i-width]+a[i+width]-4*a[i];
            s+=v;ss+=v*v;k++;
        }
        return new {photo_id=id,pixel_check=PixelCheck,width=w,height=h,histogram=bins.Select(b=>R(b/n)).ToArray(),
            mean_luminance=R(total/n),shadow_fraction=R(dark/n),highlight_fraction=R(bright/n),
            sharpness=R(ss/k-(s/k)*(s/k))};
    }
    static int Distance(ulong a,ulong b){
        int n=0;
        for(ulong d=a^b;d!=0;d&=d-1)n++;
        return n;
    }
    static Map Groups(Bridge lr,Map args,string catalog){
        double gap=Convert.ToDouble(Json.Get(args,"time_window_seconds")??5);
        int dist=Convert.ToInt32(Json.Get(args,"max_hamming_distance")??10);
        var groups=new List<List<Photo>>();
        var photos=new List<object>();var seen=new HashSet<string>();
        var remaining=new List<object>();var errors=new List<object>();
        var inputs=((IList)args["photo_ids"]).Cast<object>().ToList();
        // The plugin handler takes one photo per step; all steps go in one request.
        // The plugin stops starting steps after 25 s; those photos come back as remaining_ids.
        var steps=inputs.Select(id=>(object)new Map{{"action","find_duplicate_groups"},{"params",new Map{{"photo_ids",new[]{id}}}}}).ToList();
        var replies=lr.Batch(steps,true,25,catalog,25+lr.Seconds);
        for(int k=0;k<inputs.Count;k++){
            object input=inputs[k];
            if(k>=replies.Count){remaining.Add(input);continue;}
            var reply=(Map)replies[k];
            if(reply.ContainsKey("error")){errors.Add(new {photo_id=input,reason="find_duplicate_groups — "+reply["error"]});continue;}
            var response=(Map)reply["result"];
            if(!seen.Add(response["photo_id"].ToString()))continue;
            string check;
            var p=Decode(response,false,out check);
            if(p==null){errors.Add(new {photo_id=input,reason=check});continue;}
            var thumb=p.Scale(9,8);
            p.pixels=null;
            for(int j=0;j<8;j++)for(int i=0;i<8;i++)
                if(thumb[9*j+i]>thumb[9*j+i+1])p.hash|=1UL<<(j*8+i);
            photos.Add(new {photo_id=p.id,capture_time=p.time,pixel_check=check});
            var match=groups.FirstOrDefault(g=>g.All(q=>Math.Abs(p.time-q.time)<=gap&&Distance(p.hash,q.hash)<=dist));
            if(match==null){match=new List<Photo>();groups.Add(match);}
            match.Add(p);
        }
        return new Map{{"photos",photos},{"groups",groups.Where(g=>g.Count>1).Select(g=>new {photo_ids=g.Select(p=>p.id).ToArray()}).ToArray()},
            {"complete",remaining.Count==0},{"remaining_ids",remaining},{"unprocessed",errors},{"time_window_seconds",gap},{"max_hamming_distance",dist}};
    }
    // Actions finished in this process from plugin previews, not passed through as-is.
    internal static bool Local(string action){return action=="find_duplicate_groups"||action=="get_photo_stats";}
    internal static Map Run(Bridge lr,string action,Map args,string catalog=null){
        if(action=="find_duplicate_groups")return Groups(lr,args,catalog);
        if(action!="get_photo_stats"){
            var result=lr.Call(action,args,catalog);
            InspectPreviews(action,result);
            return result;
        }
        var rows=new List<object>();
        var pending=((IList)args["photo_ids"]).Cast<object>().ToArray();
        while(pending.Length>0){
            var batch=lr.Call("get_photo_previews",new {photo_ids=pending,size=512},catalog);
            foreach(Map item in (IList)batch["previews"]){
                if(item.ContainsKey("error"))rows.Add(new {photo_id=item["requested_id"],error=item["error"]});
                else{
                    string check;
                    var photo=Decode(item,false,out check);
                    if(photo==null)rows.Add(new {photo_id=item["photo_id"],error=check});
                    else rows.Add(photo.Stats());
                }
            }
            var rest=((IList)batch["remaining_ids"]).Cast<object>().ToArray();
            if(rest.Length>=pending.Length)throw new IOException("Preview request stalled");
            pending=rest;
        }
        return new Map{{"results",rows}};
    }
}
